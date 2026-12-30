using Dhole.Operations.Infrastructure;
using System.Data;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Persistence.Cases;
using CustomCodeFramework.Messaging.Inbox;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dhole.Operations.Workers.Services;

/// <summary>
/// Consume only definitively accepted Pricing QUOs from their own durable
/// stream. Operations persists Inbox + unique IDTRA + commercial snapshot in
/// one PostgreSQL transaction, then acknowledges Redis. Never fabricate CRM
/// accounts, executives, company IDs, commercial options or client acceptances.
/// </summary>
public sealed class OperationsPricingAcceptanceInboxWorker(
    IServiceScopeFactory scopes,
    IHttpClientFactory clients,
    IConnectionMultiplexer redis,
    IConfiguration config,
    ILogger<OperationsPricingAcceptanceInboxWorker> logger) : BackgroundService
{
    private const string EventName = "pricing.quote.accepted.v1";
    private sealed record CrmAcceptedAccount(
        Guid AccountId, string AccountName, Guid ExecutiveUserId,
        string? ExecutiveName, bool InstitutionalExecutive);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var stream = config["Redis:PricingAcceptance:StreamName"] ?? "dhole.pricing.events";
        var group = config["Redis:PricingAcceptance:ConsumerGroup"] ??
            "dhole-operations-pricing-acceptance";
        var consumer = config["Redis:PricingAcceptance:ConsumerName"] ??
            "operations-pricing-acceptance";
        var dbRedis = redis.GetDatabase();
        RedisKey retryKey = stream + ":" + group + ":retry";
        RedisKey quarantine = stream + ":" + group + ":quarantine";
        RedisKey replayMarkers = stream + ":" + group + ":quarantine:replay";
        RedisKey replayCursor = stream + ":" + group + ":quarantine:auto-cursor:v7138";
        var nextRecoveryAt = DateTimeOffset.MinValue;
        RedisValue pendingCursor = "0-0";
        RedisValue claimCursor = "0-0";

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                try
                {
                    await dbRedis.StreamCreateConsumerGroupAsync(
                        stream, group, "0-0", createStream: true);
                }
                catch (RedisServerException exception) when (
                    exception.Message.Contains("BUSYGROUP", StringComparison.OrdinalIgnoreCase)) { }

                // Bounded automatic recovery of already quarantined transient CRM failures.
                // The Lua marker + publication are atomic and original evidence is retained.
                if (DateTimeOffset.UtcNow >= nextRecoveryAt)
                {
                    nextRecoveryAt = DateTimeOffset.UtcNow.AddMinutes(1);
                    var replayed = await ReplayTransientQuarantineAsync(dbRedis, stream, quarantine, replayMarkers, replayCursor, group);
                    if (replayed > 0) logger.LogInformation("Requeued {Count} transient Pricing acceptance quarantine entries", replayed);
                }
                // Existing pending events AND new events are read on every cycle,
                // so one malformed older payload cannot block newer work.
                var pending = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, pendingCursor, count:20);
                pendingCursor = pending.Length == 0 ? "0-0" : pending[^1].Id;
                // Recover abandoned consumer entries as well as this consumer's own PEL.
                var claimed = await dbRedis.StreamAutoClaimAsync(stream, group, consumer,
                    600_000, claimCursor, count: 20);
                claimCursor = claimed.NextStartId;
                var fresh = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, ">", count:20);
                foreach (var entry in pending.Concat(fresh).Concat(claimed.ClaimedEntries).DistinctBy(x => x.Id))
                {
                    var retryField = entry.Id.ToString();
                    var next = await dbRedis.HashGetAsync(retryKey, retryField + ":next");
                    if (long.TryParse(next.ToString(), out var nextAttempt) &&
                        nextAttempt > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) continue;
                    var type = Field(entry, "message_type");
                    if (string.IsNullOrWhiteSpace(type)) type = Field(entry, "type");
                    if (type is not (EventName or "pricing.quote.linked.v1" or "pricing.quote-link.rejected.v1" or "pricing.quote-link.reserved.v1" or "pricing.quote-link.unlinked.v1"))
                    {
                        await dbRedis.StreamAcknowledgeAsync(stream, group, entry.Id);
                        continue;
                    }

                    if (Field(entry, "header:source_service") != "DholePricingService")
                    {
                        logger.LogError(
                            "Unexpected source for Pricing acceptance at {RedisEntry}",
                            entry.Id);
                        await QuarantineAsync(dbRedis, stream, group, quarantine, retryKey, entry,
                            "INVALID_SOURCE", 0);
                        continue;
                    }
                    var eventIdText = Field(entry, "header:event_id");
                    if (string.IsNullOrWhiteSpace(eventIdText))
                        eventIdText = Field(entry, "header:message_id");
                    if (string.IsNullOrWhiteSpace(eventIdText))
                        eventIdText = Field(entry, "id");
                    if (!Guid.TryParse(eventIdText, out var eventId) ||
                        eventId == Guid.Empty)
                    {
                        logger.LogError("Pricing stream acceptance lacks a durable event ID at {RedisEntry}",
                            entry.Id);
                        await QuarantineAsync(dbRedis, stream, group, quarantine, retryKey, entry,
                            "INVALID_EVENT_ID", 0);
                        continue;
                    }
                    var payload = Field(entry, "payload_json");
                    if (string.IsNullOrWhiteSpace(payload)) payload = Field(entry, "data");
                    try
                    {
                        if (type == "pricing.quote-link.rejected.v1") await ConsumeRejectionAsync(eventId, payload, stoppingToken);
                        else if (type is "pricing.quote-link.reserved.v1" or "pricing.quote-link.unlinked.v1") await ConsumeReservationAsync(eventId, payload, stoppingToken, type == "pricing.quote-link.unlinked.v1");
                        else await ConsumeAcceptanceAsync(eventId, payload, type == "pricing.quote.linked.v1", stoppingToken);
                        await dbRedis.StreamAcknowledgeAsync(stream, group, entry.Id);
                        await dbRedis.HashDeleteAsync(retryKey, [retryField + ":attempt", retryField + ":next"]);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        var reason = error switch
                        {
                            CrmAcceptanceException crm => crm.Reason,
                            JsonException => "INVALID_PAYLOAD",
                            DbUpdateConcurrencyException => "DATABASE_CONCURRENCY",
                            HttpRequestException => "DEPENDENCY_TRANSPORT_UNAVAILABLE",
                            System.Data.Common.DbException { IsTransient: true } => "DATABASE_TRANSIENT",
                            DbUpdateException { InnerException: System.Data.Common.DbException { IsTransient: true } } => "DATABASE_TRANSIENT",
                            _ => "PROCESSING_FAILURE"
                        };
                        var permanent = error is JsonException ||
                            error is CrmAcceptanceException { Permanent: true };
                        var attempts = await dbRedis.HashIncrementAsync(retryKey, retryField + ":attempt");
                        // Known temporary CRM failures stay pending with capped backoff;
                        // never strand them merely because an outage lasted eight attempts.
                        var transientDependency = error is CrmAcceptanceException { Permanent: false } ||
                            reason is "DEPENDENCY_TRANSPORT_UNAVAILABLE" or "DATABASE_TRANSIENT" or "DATABASE_CONCURRENCY";
                        if (permanent || (attempts >= 8 && !transientDependency))
                        {
                            await QuarantineAsync(dbRedis, stream, group, quarantine, retryKey, entry, reason, attempts);
                            logger.LogWarning(error, "Pricing event {EventId} quarantined: {Reason}, attempt {Attempt}",
                                eventId, reason, attempts);
                        }
                        else
                        {
                            var delay = Math.Min(900, 15 * (1 << (int)Math.Clamp(attempts - 1, 0, 6)));
                            await dbRedis.HashSetAsync(retryKey, retryField + ":next",
                                DateTimeOffset.UtcNow.AddSeconds(delay).ToUnixTimeSeconds());
                            logger.LogError(error, "Pricing event {EventId} retained: {Reason}, attempt {Attempt}, backoff {Delay}s",
                                eventId, reason, attempts, delay);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Pricing acceptance Inbox poll failed; retrying pending events");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private sealed class CrmAcceptanceException(string reason, bool permanent) : Exception(reason)
    {
        public string Reason { get; } = reason;
        public bool Permanent { get; } = permanent;
    }

    // Redis persists the original ordered field pairs before acknowledging the PEL.
    // Both writes occur in the same script; missing/trimmed entries fail closed.
    // Quarantine is a separate, untrimmed stream, not part of the normal consumer loop.
    private static async Task QuarantineAsync(IDatabase db, RedisKey stream, RedisValue group,
        RedisKey quarantine, RedisKey retryKey, StreamEntry entry, string reason, long attempts)
    {
        const string script = """
            local pending = redis.call('XPENDING', KEYS[1], ARGV[1], ARGV[2], ARGV[2], 1)
            if #pending == 0 then return 0 end
            local source = redis.call('XRANGE', KEYS[1], ARGV[2], ARGV[2], 'COUNT', 1)
            if #source ~= 1 then return redis.error_reply('Source entry missing; acknowledgement refused') end
            redis.call('XADD', KEYS[2], '*',
                'source_stream', KEYS[1], 'source_group', ARGV[1], 'source_id', ARGV[2],
                'reason', ARGV[3], 'attempts', ARGV[4],
                'original_fields_json', cjson.encode(source[1][2]))
            redis.call('XACK', KEYS[1], ARGV[1], ARGV[2])
            redis.call('HDEL', KEYS[3], ARGV[2] .. ':attempt', ARGV[2] .. ':next')
            return 1
            """;
        await db.ScriptEvaluateAsync(script, [stream, quarantine, retryKey],
            [group, entry.Id, reason, attempts]);
    }

    private static async Task<long> ReplayTransientQuarantineAsync(IDatabase db, RedisKey stream,
        RedisKey quarantine, RedisKey markers, RedisKey cursor, RedisValue group)
    {
        const string replayScript = """
            local last = redis.call('GET', KEYS[4])
            local rows = redis.call('XRANGE', KEYS[2], last and '(' .. last or '-', '+', 'COUNT', 25)
            local count = 0
            for _, row in ipairs(rows) do
                local data = {}
                for i=1,#row[2],2 do data[row[2][i]] = row[2][i+1] end
                local transient = data.reason == 'CRM_HTTP_503' or data.reason == 'CRM_HTTP_502'
                    or data.reason == 'CRM_HTTP_504' or data.reason == 'CRM_HTTP_500'
                    or data.reason == 'CRM_HTTP_408' or data.reason == 'CRM_HTTP_429'
                    or data.reason == 'CRM_AUTH_READER_UNAVAILABLE' or data.reason == 'CRM_AUTH_EXECUTIVE_UNAVAILABLE'
                    or data.reason == 'CRM_ACCEPTANCE_READER_NOT_PROVISIONED'
                    or data.reason == 'CRM_ACCEPTANCE_CREDENTIAL_NOT_DISTINCT'
                    or data.reason == 'CRM_EXECUTIVE_INACTIVE'
                if transient and data.source_stream == KEYS[1] and data.source_group == ARGV[1]
                    and not redis.call('HGET', KEYS[3], row[1]) and data.original_fields_json then
                    local ok, original = pcall(cjson.decode, data.original_fields_json)
                    if ok and type(original) == 'table' and #original > 0 and #original % 2 == 0 then
                        local source = {}
                        for i=1,#original,2 do source[original[i]] = original[i+1] end
                        local eventId = source['header:event_id'] or source['header:message_id'] or source.id
                        local eventType = source.message_type or source.type
                        if source['header:source_service'] == 'DholePricingService' and eventId and
                            string.match(eventId, '^%x%x%x%x%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%-%x%x%x%x%x%x%x%x%x%x%x%x$')
                            and (eventType == 'pricing.quote.accepted.v1' or eventType == 'pricing.quote.linked.v1'
                            or eventType == 'pricing.quote-link.rejected.v1' or eventType == 'pricing.quote-link.reserved.v1'
                            or eventType == 'pricing.quote-link.unlinked.v1')
                            and (data.reason ~= 'CRM_EXECUTIVE_INACTIVE' or
                                not redis.call('HGET', KEYS[3], 'executive-recovery:' .. string.lower(eventId))) then
                            local newId = redis.call('XADD', KEYS[1], '*', unpack(original))
                            redis.call('HSET', KEYS[3], row[1], newId)
                            if data.reason == 'CRM_EXECUTIVE_INACTIVE' then
                                redis.call('HSET', KEYS[3], 'executive-recovery:' .. string.lower(eventId), newId)
                            end
                            count = count + 1
                        end
                    end
                end
            end
            if #rows > 0 then redis.call('SET', KEYS[4], rows[#rows][1]) end
            return count
            """;
        return (long)await db.ScriptEvaluateAsync(replayScript, [stream, quarantine, markers, cursor], [group]);
    }

    private static string Field(StreamEntry entry, string key) =>
        entry.Values.FirstOrDefault(x => x.Name == key).Value.ToString() ?? "";

    private async Task ConsumeAcceptanceAsync(Guid eventId, string payload, bool linked, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 1_000_000)
            throw new InvalidOperationException("Invalid Pricing accepted quote payload.");
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Pricing event is not an object.");
        var quoteId = ReadGuid(root, "quoteId");
        var optionId = ReadGuid(root, "acceptedOptionId");
        var manualId = ReadGuid(root, "manualCaseId");
        var requestId = ReadGuid(root, "quoteLinkRequestId");
        if (linked && (ReadInt(root, "schemaVersion") != 1 || manualId == Guid.Empty || requestId == Guid.Empty))
            throw new JsonException("Pricing link confirmation has an invalid schema, case or request ID.");
        var accountId = ReadGuid(root, "crmAccountId");
        var leadId = ReadGuid(root, "crmLeadId");
        var actorId = ReadGuid(root, "acceptedByUserId");
        if (actorId == Guid.Empty && !string.IsNullOrWhiteSpace(ReadString(root, "historicalIdtra")))
            actorId = ReadGuid(root, "historicalSourceActorId");
        var version = ReadInt(root, "commercialRevision");
        var quoteNumber = ReadString(root, "quoteNumber");
        var mode = ReadString(root, "shipmentMode");
        var acceptedAt = ReadString(root, "acceptedAtUtc");
        if (quoteId == Guid.Empty || optionId == Guid.Empty ||
            ReadGuid(root, "rateId") != optionId ||
            actorId == Guid.Empty || version <= 0 ||
            string.IsNullOrWhiteSpace(quoteNumber) || string.IsNullOrWhiteSpace(mode) ||
            !DateTimeOffset.TryParse(acceptedAt,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out var acceptedAtUtc))
            throw new InvalidOperationException(
                "Definitive quote acceptance is missing client identity, option, actor or revision.");

        using var scope = scopes.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        // A committed receipt is authoritative on Redis redelivery, even when CRM
        // is temporarily unavailable or the account has since changed.
        if (await operations.InboxMessages.AsNoTracking().AnyAsync(x =>
            x.ConsumerService == "operations-pricing-quote" && x.EventId == eventId &&
            x.Status == InboxMessageStatus.Processed, ct)) return;

        var crm = scope.ServiceProvider.GetRequiredService<OperationsAccountIdentityClient>();
        var identity = await crm.ResolveAsync(accountId, leadId, ct);
        if (identity.Reason is { } reason)
            throw new CrmAcceptanceException(reason, reason != "CRM_IDENTITY_UNAVAILABLE");
        accountId = identity.AccountId;
        var accountReferences = identity.References;
        var knownCompanies = await operations.Teams.AsNoTracking()
            .Select(t => t.CompanyId)
            .Union(operations.Cases.AsNoTracking().Select(c => c.CompanyId))
            .Distinct().Take(3).ToArrayAsync(ct);

        var configured = config["PricingAcceptance:CompanyId"];
        Guid companyId;
        var individual = false;
        if (manualId != Guid.Empty)
        {
            var link = await operations.CaseQuoteLinks.AsNoTracking()
                .Where(l => l.Id == requestId && l.CaseId == manualId && l.QuoteOptionId == optionId &&
                    accountReferences.Contains(l.Case.AccountId))
                .Select(l => new { l.Case.CompanyId, l.Status }).SingleOrDefaultAsync(ct);
            companyId = link?.CompanyId ?? throw new CrmAcceptanceException("QUOTE_LINK_CASE_OR_ACCOUNT_MISMATCH", true);
            individual = link.Status == "PENDING_ACCEPTED_LINK" ||
                link.Status == "PENDING_LINK" && root.TryGetProperty("confirmationReplay", out var replay) &&
                replay.ValueKind == JsonValueKind.True;
        }
        else if (Guid.TryParse(configured, out var explicitCompany) &&
            explicitCompany != Guid.Empty &&
            (knownCompanies.Length == 0 || knownCompanies.Contains(explicitCompany)))
            companyId = explicitCompany;
        else if (string.IsNullOrWhiteSpace(configured) &&
            knownCompanies.Length == 1 && knownCompanies[0] != Guid.Empty)
            companyId = knownCompanies[0];
        else
            throw new InvalidOperationException(
                "Pricing acceptance cannot resolve a unique verified Operations company.");

        CrmAcceptedAccount? account = null;
        if (!individual)
        {
            try { account = await ResolveCrmAccountAsync(accountId, actorId, ct); }
            catch (HttpRequestException) { throw new CrmAcceptanceException("CRM_TRANSPORT_UNAVAILABLE", false); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new CrmAcceptanceException("CRM_TIMEOUT", false); }
        }
        var store = scope.ServiceProvider.GetRequiredService<IOperationsCaseStore>();
        var result = await store.CreateAcceptedQuoteAsync(new CreateAcceptedQuoteCaseCommand(
            companyId, accountId, account?.ExecutiveUserId ?? Guid.Empty, actorId,
            quoteId, optionId, quoteNumber, version, acceptedAtUtc,
            eventId, payload, mode, account?.InstitutionalExecutive ?? false, account?.ExecutiveName, accountReferences, individual), ct);
        logger.LogInformation("Pricing event {EventId}: quotation {QuoteId}, rate {RateId}, request {RequestId}, case {CaseId}, IDTRA {Idtra}, existing {Existing}",
            eventId, quoteId, optionId, requestId, result.Id, result.Idtra, result.Existing);
    }

    private async Task ConsumeRejectionAsync(Guid eventId, string payload, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var caseId = ReadGuid(root, "caseId");
        var requestId = ReadGuid(root, "quoteLinkRequestId");
        var rateId = ReadGuid(root, "rateId");
        var reason = ReadString(root, "reason");
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var optionKey = "accepted-quote-option:" + rateId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
        var key = "operations-quote-link:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        if (await db.InboxMessages.AnyAsync(x => x.ConsumerService == "operations-pricing-quote" && x.EventId == eventId, ct))
        { await tx.CommitAsync(ct); return; }
        var link = await db.CaseQuoteLinks.SingleAsync(x => x.Id == requestId && x.CaseId == caseId && x.QuoteOptionId == rateId, ct);
        if (link.Status is "PENDING_LINK" or "PENDING_REPLACEMENT" or "PENDING_OPERATIONAL" or "PENDING_OPERATIONAL_UNLINK" or
            "PENDING_ACCEPTED_LINK" or "PENDING_INDIVIDUAL_UNLINK")
        {
            var operation = await db.Cases.SingleAsync(x => x.Id == caseId, ct);
            link.Status = "LINK_REJECTED";
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, link.LinkedBy, "operations.quote-link.rejected", null, new { requestId, reason });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId, version = operation.Version })));
        }
        var receipt = new InboxMessage {
            EventId = eventId, EventType = "pricing.quote-link.rejected.v1", EventName = "pricing.quote-link.rejected.v1",
            ConsumerService = "operations-pricing-quote", SourceService = "DholePricingService", Status = InboxMessageStatus.Processed,
            CreatedAtUtc = DateTime.UtcNow, ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue = "{}";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ConsumeReservationAsync(Guid eventId, string payload, CancellationToken ct, bool unlink = false)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        var caseId = ReadGuid(root, "caseId");
        var requestId = ReadGuid(root, "quoteLinkRequestId");
        var rateId = ReadGuid(root, "rateId");
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var optionKey = "accepted-quote-option:" + rateId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
        var caseKey = "operations-quote-link:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
        if (await db.InboxMessages.AnyAsync(x => x.ConsumerService == "operations-pricing-quote" && x.EventId == eventId, ct))
        { await tx.CommitAsync(ct); return; }
        var link = await db.CaseQuoteLinks.SingleAsync(x => x.Id == requestId && x.CaseId == caseId && x.QuoteOptionId == rateId, ct);
        if (link.Status == "PENDING_REPLACEMENT")
            await OperationsQuoteReservationReplacement.ConfirmAsync(db, link, ct);
        var individual = unlink && link.Status == "PENDING_INDIVIDUAL_UNLINK" &&
            root.TryGetProperty("individual", out var kind) && kind.ValueKind == JsonValueKind.True;
        if (individual)
            await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, link, true, ct, individual: true);
        else if (link.Status is "PENDING_OPERATIONAL" or "PENDING_OPERATIONAL_UNLINK")
            await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, link, unlink, ct);
        var eventName = unlink ? "pricing.quote-link.unlinked.v1" : "pricing.quote-link.reserved.v1";
        var receipt = new InboxMessage {
            EventId = eventId, EventType = eventName, EventName = eventName,
            ConsumerService = "operations-pricing-quote", SourceService = "DholePricingService", Status = InboxMessageStatus.Processed,
            CreatedAtUtc = DateTime.UtcNow, ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue = "{}";
        await db.SaveChangesAsync(ct);
        if (!unlink && link.Status == "ACCEPTED")
        {
            await tx.CommitAsync(ct);
            return;
        }
        var target = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, ct);
        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, rateId, target.CompanyId,
            target.AccountId, link.LinkedBy, 1, false, ct, individual: individual);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task<CrmAcceptedAccount> ResolveCrmAccountAsync(
        Guid accountId, Guid acceptedBy, CancellationToken ct)
    {
        var baseAddress = config["Crm:OperationsAcceptance:BaseAddress"];
        var serviceKey = config["Crm:OperationsAcceptance:ProjectionKey"];
        if (string.IsNullOrWhiteSpace(serviceKey))
            serviceKey = config["Crm:OperationsAcceptance:InternalServiceKey"];
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrWhiteSpace(baseUri.UserInfo) ||
            string.IsNullOrWhiteSpace(serviceKey))
            throw new InvalidOperationException(
                "CRM Operations acceptance contract is not configured; no IDTRA created.");

        var resource = $"api/internal/crm/operations/accounts/{accountId:D}";
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(new Uri(baseUri.ToString().TrimEnd('/') + "/"), resource));
        request.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", serviceKey);
        request.Headers.TryAddWithoutValidation("X-Dhole-Accepted-By", acceptedBy.ToString("D"));
        using var response = await clients.CreateClient("crm-pricing-acceptance")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new CrmAcceptanceException("CRM_AUTHORIZATION_" + (int)response.StatusCode, true);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new CrmAcceptanceException("CRM_ACCOUNT_NOT_FOUND", true);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var reason = "CRM_IDENTITY_CONFLICT";
            try
            {
                using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (error.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var code = ReadString(error.RootElement, "code");
                    if (code is "CRM_ACCOUNT_NAME_AMBIGUOUS" or "CRM_EXECUTIVE_UNASSIGNED" or "CRM_EXECUTIVE_INACTIVE")
                        reason = code;
                }
            }
            catch (JsonException) { }
            throw new CrmAcceptanceException(reason, true);
        }
        if (!response.IsSuccessStatusCode)
        {
            var reason = "CRM_HTTP_" + (int)response.StatusCode;
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                try
                {
                    using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    if (error.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        var code = ReadString(error.RootElement, "code");
                        if (code is "CRM_ACCEPTANCE_CREDENTIAL_NOT_DISTINCT" or "CRM_ACCEPTANCE_READER_NOT_PROVISIONED" or
                            "CRM_AUTH_READER_UNAVAILABLE" or "CRM_AUTH_EXECUTIVE_UNAVAILABLE")
                            reason = code;
                    }
                }
                catch (JsonException) { }
            }
            throw new CrmAcceptanceException(reason, (int)response.StatusCode is >= 400 and < 500 &&
                response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests));
        }

        var account = await response.Content.ReadFromJsonAsync<CrmAcceptedAccount>(
            cancellationToken: ct);
        return account is not null && account.AccountId != Guid.Empty &&
               (accountId == Guid.Empty || account.AccountId == accountId)
            ? account : throw new InvalidOperationException("CRM returned an invalid account.");
    }

    private static Guid ReadGuid(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        Guid.TryParse(value.GetString(), out var guid)
            ? guid : Guid.Empty;
    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
    private static int ReadInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var version) ? version : 0;
}
