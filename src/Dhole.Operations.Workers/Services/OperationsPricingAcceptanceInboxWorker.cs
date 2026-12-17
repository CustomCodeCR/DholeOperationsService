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
            Environment.MachineName;
        RedisValue recoveryCursor = "0-0";
        var dbRedis = redis.GetDatabase();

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

                // Existing pending events AND new events are read on every cycle,
                // so one malformed older payload cannot block newer work.
                // Scan the entire pending list, including messages owned by a previous worker.
                // Idle delay prevents a permanently failing entry from starving succeeding entries.
                var claimed = await dbRedis.StreamAutoClaimAsync(stream, group, consumer, 60000,
                    recoveryCursor, count:20);
                recoveryCursor = claimed.NextStartId;
                var fresh = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, ">", count:20);
                foreach (var entry in claimed.ClaimedEntries.Concat(fresh).DistinctBy(x => x.Id))
                {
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
                        // Do not acknowledge a forged or malformed commercial
                        // acceptance. Verified Pricing must re-publish it.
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
                        // Retain pending for a repaired producer; never create
                        // an operation with a newly fabricated random event ID.
                        continue;
                    }
                    var payload = Field(entry, "payload_json");
                    if (string.IsNullOrWhiteSpace(payload)) payload = Field(entry, "data");
                    try
                    {
                        if (type == "pricing.quote-link.rejected.v1") await ConsumeRejectionAsync(eventId, payload, stoppingToken);
                        else if (type is "pricing.quote-link.reserved.v1" or "pricing.quote-link.unlinked.v1") await ConsumeReservationAsync(eventId, payload, stoppingToken, type == "pricing.quote-link.unlinked.v1");
                        else await ConsumeAcceptanceAsync(eventId, payload, stoppingToken);
                        await dbRedis.StreamAcknowledgeAsync(stream, group, entry.Id);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        logger.LogError(error,
                            "Accepted Pricing event {EventId} at Redis entry {EntryId} not committed. Pending Redis message retained",
                            eventId, entry.Id);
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

    private static string Field(StreamEntry entry, string key) =>
        entry.Values.FirstOrDefault(x => x.Name == key).Value.ToString() ?? "";

    private async Task ConsumeAcceptanceAsync(Guid eventId, string payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 1_000_000)
            throw new InvalidOperationException("Invalid Pricing accepted quote payload.");
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Pricing event is not an object.");
        var quoteId = ReadGuid(root, "quoteId");
        var optionId = ReadGuid(root, "acceptedOptionId");
        var accountId = ReadGuid(root, "crmAccountId");
        var clientName = ReadString(root, "clientName");
        var actorId = ReadGuid(root, "acceptedByUserId");
        if (actorId == Guid.Empty && !string.IsNullOrWhiteSpace(ReadString(root, "historicalIdtra")))
            actorId = ReadGuid(root, "historicalSourceActorId");
        var version = ReadInt(root, "commercialRevision");
        var quoteNumber = ReadString(root, "quoteNumber");
        var mode = ReadString(root, "shipmentMode");
        var acceptedAt = ReadString(root, "acceptedAtUtc");
        if (quoteId == Guid.Empty || optionId == Guid.Empty ||
            ReadGuid(root, "rateId") != optionId ||
            (accountId == Guid.Empty && string.IsNullOrWhiteSpace(clientName)) ||
            actorId == Guid.Empty || version <= 0 ||
            string.IsNullOrWhiteSpace(quoteNumber) || string.IsNullOrWhiteSpace(mode) ||
            !DateTimeOffset.TryParse(acceptedAt,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,
                out var acceptedAtUtc))
            throw new InvalidOperationException(
                "Definitive quote acceptance is missing client identity, option, actor or revision.");

        // Prefer the immutable CRM account GUID from Pricing. For historical
        // name-only quotes, ask CRM for a unique exact active account instead
        // of fabricating IDs or silently dropping the accepted quote.
        var account = await ResolveCrmAccountAsync(accountId, clientName, actorId, ct);
        if (account.AccountId == Guid.Empty ||
            (accountId != Guid.Empty && account.AccountId != accountId) ||
            account.ExecutiveUserId == Guid.Empty)
            throw new InvalidOperationException("CRM account identity mismatch.");
        accountId = account.AccountId;

        using var scope = scopes.CreateScope();
        var operations = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var knownCompanies = await operations.Teams.AsNoTracking()
            .Select(t => t.CompanyId)
            .Union(operations.Cases.AsNoTracking().Select(c => c.CompanyId))
            .Distinct().Take(3).ToArrayAsync(ct);

        var configured = config["PricingAcceptance:CompanyId"];
        Guid companyId;
        var manualId = ReadGuid(root, "manualCaseId");
        if (manualId != Guid.Empty)
        {
            var company = await operations.Cases.AsNoTracking().Where(x => x.Id == manualId && x.AccountId == accountId && x.ApertureType == "MANUAL").Select(x => (Guid?)x.CompanyId).SingleOrDefaultAsync(ct);
            companyId = company ?? throw new InvalidOperationException("Manual quote link company does not match.");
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

        var store = scope.ServiceProvider.GetRequiredService<IOperationsCaseStore>();
        var result = await store.CreateAcceptedQuoteAsync(new CreateAcceptedQuoteCaseCommand(
            companyId, accountId, account.ExecutiveUserId, actorId,
            quoteId, optionId, quoteNumber, version, acceptedAtUtc,
            eventId, payload, mode), ct);
        logger.LogInformation("Accepted quotation {QuoteId} linked to {Idtra}, duplicate={Duplicate}",
            quoteId, result.Idtra, result.Existing);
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
        if (link.Status is "PENDING_LINK" or "PENDING_REPLACEMENT" or "PENDING_OPERATIONAL" or "PENDING_OPERATIONAL_UNLINK")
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
        if (await db.InboxMessages.AnyAsync(x => x.ConsumerService == "operations-pricing-quote" && x.EventId == eventId, ct))
        { await tx.CommitAsync(ct); return; }
        var link = await db.CaseQuoteLinks.SingleAsync(x => x.Id == requestId && x.CaseId == caseId && x.QuoteOptionId == rateId, ct);
        if (link.Status == "PENDING_REPLACEMENT")
            await OperationsQuoteReservationReplacement.ConfirmAsync(db, link, ct);
        if (link.Status is "PENDING_OPERATIONAL" or "PENDING_OPERATIONAL_UNLINK")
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
        var target = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, ct);
        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, rateId, target.CompanyId,
            target.AccountId, link.LinkedBy, 1, false, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task<CrmAcceptedAccount> ResolveCrmAccountAsync(
        Guid accountId, string clientName, Guid acceptedBy, CancellationToken ct)
    {
        var baseAddress = config["Crm:OperationsAcceptance:BaseAddress"];
        var serviceKey = config["Crm:OperationsAcceptance:ProjectionKey"];
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrWhiteSpace(baseUri.UserInfo) ||
            string.IsNullOrWhiteSpace(serviceKey))
            throw new InvalidOperationException(
                "CRM Operations acceptance contract is not configured; no IDTRA created.");

        var resource = accountId != Guid.Empty
            ? $"api/internal/crm/operations/accounts/{accountId:D}"
            : "api/internal/crm/operations/accounts/by-name?name=" +
                Uri.EscapeDataString(clientName.Trim());
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(new Uri(baseUri.ToString().TrimEnd('/') + "/"), resource));
        request.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", serviceKey);
        request.Headers.TryAddWithoutValidation("X-Dhole-Accepted-By", acceptedBy.ToString("D"));
        using var response = await clients.CreateClient("crm-pricing-acceptance")
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            // Log only known business conflict codes, never CRM response bodies or credentials.
            string code = "CRM_ACCOUNT_CONFLICT";
            try
            {
                using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var reported = ReadString(problem.RootElement, "code");
                if (reported is "CRM_EXECUTIVE_UNASSIGNED" or "CRM_EXECUTIVE_INACTIVE" or "CRM_ACCOUNT_NAME_AMBIGUOUS")
                    code = reported;
            }
            catch (JsonException) { }
            throw new InvalidOperationException($"CRM acceptance conflict: {code} (HTTP 409).");
        }
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"CRM acceptance projection rejected (HTTP {(int)response.StatusCode}).");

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
