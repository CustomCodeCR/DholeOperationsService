using System.Data;
using System.Text.Json;
using CustomCodeFramework.Messaging.Inbox;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dhole.Operations.Workers.Services;

/// <summary>
/// Pricing owns the commercial decision; Operations safely reconciles a
/// signed-off review status without changing the original quote, cost or sale.
/// A separate consumer group prevents a failure from blocking Operations'
/// own realtime events.
/// </summary>
public sealed class OperationsPricingReviewResolutionInboxWorker(
    IServiceScopeFactory scopeFactory,
    IConnectionMultiplexer redis, IConfiguration config,
    ILogger<OperationsPricingReviewResolutionInboxWorker> logger,
    Dhole.Operations.Infrastructure.OperationsIncotermCatalog incotermCatalog) : BackgroundService
{
    private const string EventType = "pricing.operations-review.resolved.v1";
    private const string RevisionSavedEvent = "pricing.operations-review.revision-saved.v1";
    private const string RecoveryEvent = "pricing.operations-review.recovery-requested.v1";
    private const string LegacyExwReason = "Servicio de recolección requerido por cambio operativo a EXW.";
    private sealed record RecoveryRequest(
        Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId, Guid CompanyId,
        Guid ServiceId, string ServiceCode, Guid? QuoteId, Guid? AcceptedOptionId,
        Guid RequestedBy, DateTimeOffset RequestedAtUtc, long ExpectedVersion, Guid RequestedByPricing);
    private sealed record Decision(
        Guid PricingReviewId, Guid OperationsRequestId, Guid CaseId, Guid CompanyId,
        Guid ServiceId, Guid? QuoteId, Guid? AcceptedOptionId,
        string Status, Guid? DecidedBy, DateTimeOffset? DecidedAtUtc,
        string? DecisionReason, long Version, int? SavedRevision = null,
        OperationsCostRevisionReference.SavedCost[]? Costs = null, string? SavedSnapshotJson = null, long AmendmentVersion = 0, bool CommerciallyAccepted = false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var stream = config["Redis:Streams:Name"] ?? "dhole.operations.events";
        var group = "dhole-operations-pricing-review-resolutions";
        var consumer = config["Redis:PricingReview:ConsumerName"] ??
            "operations-pricing-review-worker";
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
                catch (RedisServerException error) when (
                    error.Message.Contains("BUSYGROUP", StringComparison.OrdinalIgnoreCase)) { }

                var pending = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, "0-0", count:25);
                var fresh = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, ">", count:25);
                foreach (var entry in pending.Concat(fresh).DistinctBy(x => x.Id))
                {
                    var eventType = Field(entry, "message_type");
                    if (eventType is not (EventType or RevisionSavedEvent or RecoveryEvent))
                    {
                        await dbRedis.StreamAcknowledgeAsync(stream, group, entry.Id);
                        continue;
                    }
                    var eventIdText = Field(entry, "header:event_id");
                    if (string.IsNullOrWhiteSpace(eventIdText))
                        eventIdText = Field(entry, "header:message_id");
                    if (!Guid.TryParse(eventIdText, out var eventId) ||
                        eventId == Guid.Empty ||
                        Field(entry, "header:source_service") != "DholePricingService")
                    {
                        logger.LogError("Review resolution event at {EntryId} has invalid identity", entry.Id);
                        continue;
                    }
                    try
                    {
                        if (eventType == RecoveryEvent)
                            await ApplyRecoveryAsync(eventId, Field(entry, "payload_json"), stoppingToken);
                        else
                            await ApplyAsync(eventId, eventType, Field(entry, "payload_json"), stoppingToken);
                        await dbRedis.StreamAcknowledgeAsync(stream, group, entry.Id);
                    }
                    catch (OperationCanceledException) when(stoppingToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception error)
                    {
                        logger.LogError(error,
                            "Unapplied Pricing review result {EventId}; pending for replay",
                            eventId);
                    }
                }
            }
            catch (OperationCanceledException) when(stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                logger.LogError(error, "Operations Pricing review recovery cycle failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private static string Field(StreamEntry entry, string key) =>
        entry.Values.FirstOrDefault(x => x.Name == key).Value.ToString() ?? "";

    private async Task ApplyRecoveryAsync(Guid eventId, string payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 8192)
            throw new InvalidOperationException("Invalid EXW recovery payload.");
        var request = JsonSerializer.Deserialize<RecoveryRequest>(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("Empty EXW recovery request.");
        var canonicalReplay = request.ServiceCode == "QUOTE_DISCREPANCY";
        if (request.PricingReviewId == Guid.Empty || request.OperationsRequestId == Guid.Empty ||
            request.CaseId == Guid.Empty || request.CompanyId == Guid.Empty || request.ServiceId == Guid.Empty ||
            (canonicalReplay != (request.ServiceId == request.OperationsRequestId)) || request.RequestedBy == Guid.Empty ||
            request.RequestedByPricing == Guid.Empty || request.ExpectedVersion < 1 ||
            request.QuoteId is null || request.AcceptedOptionId is null || string.IsNullOrWhiteSpace(request.ServiceCode))
            throw new InvalidOperationException("Invalid EXW recovery identity.");

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Same lock order as the explicit comparison/amendment command.
        var caseKey = "operations-quote-discrepancy:" + request.CaseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
        var reviewKey = "operations-pricing-review:" + request.OperationsRequestId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reviewKey}, 0));", ct);
        if (await db.InboxMessages.AnyAsync(x => x.ConsumerService == "operations-pricing-review" && x.EventId == eventId, ct))
        {
            await tx.CommitAsync(ct);
            return;
        }

        var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == request.CaseId &&
            x.CompanyId == request.CompanyId && x.SourceQuoteId == request.QuoteId &&
            x.SourceQuoteOptionId == request.AcceptedOptionId, ct);
        var serviceReview = await db.PricingReviewRequests.SingleOrDefaultAsync(x => x.Id == request.OperationsRequestId &&
            x.CaseId == request.CaseId && x.ServiceLineId == request.ServiceId &&
            x.QuoteId == request.QuoteId && x.AcceptedOptionId == request.AcceptedOptionId &&
            x.RequestedBy == request.RequestedBy && x.Reason == LegacyExwReason, ct);
        var service = await db.CaseServiceLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == request.ServiceId &&
            x.CaseId == request.CaseId && x.ServiceCode.ToUpper() == request.ServiceCode.ToUpper() && x.Source == "OPERATIONS_ADDED", ct);
        var queued = false;
        if (canonicalReplay && operation is not null)
        {
            // Replay the existing request, not a fresh comparison of mutable case
            // fields. Old Pricing rows may lack EvidenceJson even when Operations
            // still has the immutable original differences.
            var original = await db.QuoteDiscrepancyReviews.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == request.OperationsRequestId && x.CaseId == operation.Id &&
                x.QuoteId == request.QuoteId && x.AcceptedOptionId == request.AcceptedOptionId &&
                x.RequestedBy == request.RequestedBy, ct);
            if (original is not null && original.Status is ("PENDING_PRICING" or "REVIEWING"))
            {
                var historical = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, original.CommercialRevision);
                if (OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, original, historical))
                {
                    db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, original, historical));
                    queued = true;
                }
            }
        }
        else if (!canonicalReplay && operation is not null && operation.Status is not ("CANCELLED" or "COMPLETED") &&
            serviceReview is not null && service is not null && serviceReview.Status == "PENDING_PRICING" &&
            serviceReview.LatestPricingVersion == 0 &&
            Dhole.Operations.Domain.Services.OperationsOpeningDraftPolicy.IsPickupService(service.ServiceCode, service.ServiceName))
        {
            var existing = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x =>
                x.Id == serviceReview.Id && x.CaseId == operation.Id, ct);
            if (existing is not null && existing.Status == "PENDING_PRICING" &&
                existing.QuoteId == request.QuoteId && existing.AcceptedOptionId == request.AcceptedOptionId &&
                existing.RequestedBy == serviceReview.RequestedBy)
            {
                // Replay only the already persisted canonical evidence, not a mutable current case.
                var historical = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, existing.CommercialRevision);
                if (historical is not null && historical.QuoteId == existing.QuoteId && historical.AcceptedOptionId == existing.AcceptedOptionId)
                {
                    db.OutboxMessages.Add(OperationsOutboxFactory.CreateRecoveredExwReview(operation, existing, historical,
                        request.ServiceId, request.ServiceCode, request.ExpectedVersion));
                    queued = true;
                }
            }
            else if (existing is null)
            {
                var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
                if (snapshot is not null && await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct))
                {
                    var checks = await db.Set<OperationsCostCheck>().AsNoTracking().Where(x => x.CaseId == operation.Id &&
                        x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision).ToArrayAsync(ct);
                    var proposals = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                        x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
                    var incoterms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot.SnapshotJson);
                    var comparison = OperationsQuoteComparison.WithCostChecks(
                        OperationsQuoteComparison.Compare(operation, snapshot, proposals, incoterms), snapshot, checks);
                    var threshold = int.TryParse(config["Operations:CommercialReview:ChangedCostThreshold"], out var configured) &&
                        configured > 0 ? configured : 6;
                    var review = OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison,
                        serviceReview.Id, serviceReview.RequestedBy, serviceReview.RequestedAtUtc, threshold);
                    if (review is not null && !await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == operation.Id &&
                        (x.Fingerprint == review.Fingerprint || (x.CommercialRevision == review.CommercialRevision &&
                            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))), ct))
                    {
                        // This is the verified CURRENT comparison, not a fabricated historical request.
                        const string recoveredNote = ". Recuperación: diferencias verificadas al abrir la solicitud histórica.";
                        if (review.Reason.Length + recoveredNote.Length <= 2000) review.Reason += recoveredNote;
                        db.QuoteDiscrepancyReviews.Add(review);
                        db.OutboxMessages.Add(OperationsOutboxFactory.CreateRecoveredExwReview(operation, review, snapshot,
                            request.ServiceId, request.ServiceCode, request.ExpectedVersion));
                        operation.Version++;
                        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        OperationsAuditWriter.Case(db, operation.Id, null, request.RequestedByPricing,
                            "operations.pricing-review.exw-recovered", null,
                            new { reviewId = review.Id, request.PricingReviewId, review.CommercialRevision, review.Fingerprint });
                        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version })));
                        queued = true;
                    }
                }
            }
        }
        if (!queued) logger.LogWarning("Pricing request {ReviewId} cannot be recovered from verified evidence; retain the original request.", request.OperationsRequestId);
        var receipt = new InboxMessage
        {
            EventId = eventId, EventType = RecoveryEvent, EventName = RecoveryEvent,
            ConsumerService = "operations-pricing-review", SourceService = "DholePricingService",
            Status = InboxMessageStatus.Processed, CreatedAtUtc = DateTime.UtcNow, ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue = "{}";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ApplyAsync(Guid eventId, string eventType, string payload, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > (eventType == RevisionSavedEvent ? 262144 : 32768))
            throw new InvalidOperationException("Invalid Pricing review resolution payload.");
        using var doc = JsonDocument.Parse(payload);
        var decision = doc.RootElement.Deserialize<Decision>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web) {
                PropertyNameCaseInsensitive = true
            }) ?? throw new InvalidOperationException("Empty Pricing review decision.");
        if (decision.PricingReviewId == Guid.Empty ||
            decision.OperationsRequestId == Guid.Empty ||
            decision.CaseId == Guid.Empty || decision.CompanyId == Guid.Empty ||
            decision.ServiceId == Guid.Empty || decision.DecidedBy is null ||
            decision.DecidedBy == Guid.Empty || decision.Version < 2 ||
            decision.Status is not (
                "NO_PRICE_CHANGE_REQUIRED" or "REVISION_REQUIRED" or "REJECTED"))
            throw new InvalidOperationException("Invalid Pricing decision or reviewer.");
        if (eventType == RevisionSavedEvent && (decision.Status != "REVISION_REQUIRED" ||
            decision.SavedRevision is null or < 2 || decision.Costs is null || decision.Costs.Length == 0))
            throw new InvalidOperationException("Invalid saved operational revision.");

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, ct);
        var key = "operations-pricing-review:" + decision.OperationsRequestId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        if (await db.InboxMessages.AnyAsync(x =>
            x.ConsumerService == "operations-pricing-review" &&
            x.EventId == eventId, ct))
        {
            await tx.CommitAsync(ct);
            return;
        }

        var request = await db.PricingReviewRequests.SingleOrDefaultAsync(x =>
            x.Id == decision.OperationsRequestId &&
            x.CaseId == decision.CaseId &&
            x.ServiceLineId == decision.ServiceId, ct);
        var operation = await db.Cases.SingleOrDefaultAsync(x =>
            x.Id == decision.CaseId && x.CompanyId == decision.CompanyId, ct);
        if (operation is null) throw new InvalidOperationException("Pricing resolution cannot match Operations case.");
        if (request is null)
        {
            var discrepancy = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x =>
                x.Id == decision.OperationsRequestId && x.Id == decision.ServiceId &&
                x.CaseId == decision.CaseId, ct);
            if (discrepancy is null || discrepancy.QuoteId != decision.QuoteId ||
                discrepancy.AcceptedOptionId != decision.AcceptedOptionId)
                throw new InvalidOperationException("Pricing resolution cannot match a persisted discrepancy.");
            if (decision.AmendmentVersion > discrepancy.AmendmentVersion)
                throw new InvalidOperationException("Pricing decision references unknown amendment.");
            if (decision.AmendmentVersion < discrepancy.AmendmentVersion)
            {
                logger.LogInformation("Ignoring superseded Pricing decision {EventId}", eventId);
            }
            else if (eventType == RevisionSavedEvent)
            {
                // Older producers sent a draft on save. Acknowledge the transport,
                // not the commercial decision; Pricing will publish after acceptance.
                if (!decision.CommerciallyAccepted)
                    logger.LogInformation("Ignoring unapproved saved Pricing revision {EventId}", eventId);
                else
                    await ApplySavedRevisionAsync(db, operation, discrepancy, decision, ct);
            }
            else if (decision.Version > discrepancy.LatestPricingVersion && discrepancy.Status != "RESOLVED_MODIFIED")
            {
                discrepancy.LatestPricingVersion = decision.Version;
                discrepancy.PricingRequestId = decision.PricingReviewId;
                discrepancy.Status = decision.Status == "NO_PRICE_CHANGE_REQUIRED" ? "RESOLVED_NO_PRICE_CHANGE" :
                    decision.Status == "REVISION_REQUIRED" ? "REVIEWING" : "REJECTED";
                discrepancy.ResolvedAtUtc = decision.Status == "REVISION_REQUIRED" ? null : decision.DecidedAtUtc;
                discrepancy.DecisionReason = decision.DecisionReason;
                await SyncLinkedPickupReviewAsync(db, operation, discrepancy, decision, false, ct);
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy.Value,
                    "operations.pricing-review.resolved", null, new { reviewId = discrepancy.Id, decision.Status, decision.Version });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.resolved.v1",
                    JsonSerializer.Serialize(new { caseId = operation.Id, reviewId = discrepancy.Id,
                        discrepancy.Status, version = operation.Version })));
            }
        }
        else if (eventType == RevisionSavedEvent)
            throw new InvalidOperationException("Only a persisted quote discrepancy can reconcile a saved revision.");
        else if (request.QuoteId != decision.QuoteId || request.AcceptedOptionId != decision.AcceptedOptionId)
            throw new InvalidOperationException("Pricing resolution cannot match a persisted service review.");
        else if (decision.Version > request.LatestPricingVersion)
        {
            var service = await db.CaseServiceLines.SingleAsync(x =>
                x.Id == decision.ServiceId && x.CaseId == decision.CaseId, ct);
            var alert = await db.CommercialAlerts.SingleAsync(x =>
                x.ServiceLineId == service.Id, ct);
            request.LatestPricingVersion = decision.Version;
            request.PricingRequestId = decision.PricingReviewId;
            request.Status = decision.Status == "NO_PRICE_CHANGE_REQUIRED"
                ? "RESOLVED_NO_PRICE_CHANGE"
                : decision.Status == "REVISION_REQUIRED" ? "REVIEWING" : "REJECTED";
            request.ResolvedAtUtc = decision.Status == "REVISION_REQUIRED"
                ? null : decision.DecidedAtUtc;
            service.ReviewStatus = request.Status;
            alert.Status = decision.Status == "NO_PRICE_CHANGE_REQUIRED"
                ? "RESOLVED" : decision.Status == "REVISION_REQUIRED"
                    ? "PENDING_PRICING" : "PENDING_ACTION";
            if (decision.Status == "NO_PRICE_CHANGE_REQUIRED")
            {
                alert.Severity = "GREEN";
                alert.ResolvedAtUtc = decision.DecidedAtUtc;
            }
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy.Value,
                "operations.pricing-review.resolved", null,
                new { reviewId = request.Id, decision.Status,
                    decision.Version, decision.DecidedAtUtc });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.pricing-review.resolved.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id,
                    reviewId = request.Id, request.Status, alertId = alert.Id,
                    alert.Severity, version = operation.Version })));
        }

        var receipt = new InboxMessage
        {
            EventId = eventId, EventType = eventType, EventName = eventType,
            ConsumerService = "operations-pricing-review",
            SourceService = "DholePricingService", Status = InboxMessageStatus.Processed,
            CreatedAtUtc = DateTime.UtcNow, ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue = "{}";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ApplySavedRevisionAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview discrepancy, Decision decision, CancellationToken ct)
    {
        if (decision.Version < discrepancy.LatestPricingVersion) return;
        var revision = decision.SavedRevision!.Value;
        // The browser callback, server save and legacy recovery may deliver the
        // same persisted revision with different review versions. Re-acknowledge
        // a verified match rather than leaving Pricing waiting on an older ACK.
        if (discrepancy.Status == "RESOLVED_MODIFIED" && discrepancy.ReconciledRevision == revision)
        {
            EnqueueResult(db, discrepancy, decision, true,
                discrepancy.DecisionReason ?? $"Tarifa modificada (revisión {revision}).");
            return;
        }
        if (decision.Version == discrepancy.LatestPricingVersion &&
            (discrepancy.Status == "RESOLVED_MODIFIED" || string.IsNullOrWhiteSpace(decision.SavedSnapshotJson)))
        {
            // A requeued handoff with a new EventId returns the already committed
            // result without duplicating checks, history or case updates.
            EnqueueResult(db, discrepancy, decision, discrepancy.Status == "RESOLVED_MODIFIED" &&
                discrepancy.ReconciledRevision == revision, discrepancy.DecisionReason ?? "Conciliación pendiente.");
            return;
        }
        if (discrepancy.Status is "RESOLVED_MODIFIED" or "RESOLVED_NO_PRICE_CHANGE" or "REJECTED") return;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        var checks = snapshot is null ? Array.Empty<OperationsCostCheck>() :
            await db.Set<OperationsCostCheck>().AsNoTracking().Where(x => x.CaseId == operation.Id &&
                x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision).ToArrayAsync(ct);
        var proposals = await db.CaseServiceLines.Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
        var incoterms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot?.SnapshotJson, decision.SavedSnapshotJson);
        string? referenceJson = null;
        var reason = $"Revisión {revision} guardada; conciliación pendiente por diferencias o asignación no verificadas.";
        var matched = decision.CommerciallyAccepted && snapshot is not null && operation.Status is not ("CANCELLED" or "COMPLETED") &&
            await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct) &&
            !string.IsNullOrWhiteSpace(decision.SavedSnapshotJson) &&
            OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, discrepancy, revision,
                decision.Costs!, checks, decision.SavedSnapshotJson, out referenceJson, out reason,
                commerciallyAccepted: true, serviceProposals: proposals, incoterms: incoterms);

        // A linked automatic EXW request requires verified pickup in the accepted costs.
        var linkedPickup = await db.PricingReviewRequests.AnyAsync(x =>
            x.Id == discrepancy.Id && x.CaseId == operation.Id && x.ServiceLineId != discrepancy.Id, ct);
        if (matched && linkedPickup &&
            !OperationsCommercialSnapshotReader.Costs(referenceJson, false).Any(OperationsCostRevisionReference.IsPickup))
        {
            matched = false;
            reason = "La revisión aceptada no contiene un costo de recolecta verificable.";
        }

        discrepancy.LatestPricingVersion = decision.Version;
        discrepancy.PricingRequestId = decision.PricingReviewId;
        discrepancy.DecisionReason = reason;
        discrepancy.Status = matched ? "RESOLVED_MODIFIED" : "REVIEWING";
        discrepancy.ResolvedAtUtc = matched ? DateTimeOffset.UtcNow : null;
        if (matched && snapshot is not null)
        {
            discrepancy.ReconciledRevision = revision;
            discrepancy.ReconciledSnapshotJson = referenceJson;
            if (OperationsQuoteComparison.TryReadQuotedServiceIds(referenceJson!, out var acceptedServices))
                foreach (var proposal in proposals.Where(x => x.PricingServiceId.HasValue && acceptedServices.Contains(x.PricingServiceId.Value)))
                {
                    proposal.RequiresPricingReview = false;
                    proposal.ReviewStatus = "RESOLVED_MODIFIED";
                }
            var newCosts = OperationsCommercialSnapshotReader.Costs(referenceJson, false)
                .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var oldCosts = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            foreach (var check in checks)
            {
                if (check.LineId == OperationsCostRevisionReference.UnquotedPickupLine && check.Status == "ADDITIONAL")
                {
                    var pickup = newCosts.Values.Where(OperationsCostRevisionReference.IsPickup)
                        .Where(x => !oldCosts.ContainsKey(x.Id) && x.CostAmount == check.ActualAmount).ToArray();
                    if (pickup.Length == 1)
                        db.Set<OperationsCostCheck>().Add(new OperationsCostCheck {
                            CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = revision,
                            LineId = pickup[0].Id, StageId = check.StageId, Status = "MATCH",
                            CurrencyCode = pickup[0].CurrencyCode!, QuotedAmount = check.ActualAmount,
                            ActualAmount = check.ActualAmount, Difference = 0m,
                            CheckedBy = check.CheckedBy, CheckedAtUtc = check.CheckedAtUtc
                        });
                    continue;
                }
                if (check.Status is not ("MATCH" or "CHANGED") ||
                    !oldCosts.TryGetValue(check.LineId, out var oldCost) ||
                    !newCosts.TryGetValue(check.LineId, out var newCost) ||
                    check.QuotedAmount != oldCost.CostAmount ||
                    check.Difference != check.ActualAmount - check.QuotedAmount ||
                    check.ActualAmount != newCost.CostAmount ||
                    !string.Equals(check.CurrencyCode, oldCost.CurrencyCode, StringComparison.OrdinalIgnoreCase)) continue;
                // Keep the old independent validation untouched and project a new
                // exact match bound to the new cost-reference revision.
                db.Set<OperationsCostCheck>().Add(new OperationsCostCheck {
                    CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = revision,
                    LineId = check.LineId, StageId = check.StageId, Status = "MATCH",
                    CurrencyCode = newCost.CurrencyCode!, QuotedAmount = check.ActualAmount,
                    ActualAmount = check.ActualAmount, Difference = 0m,
                    CheckedBy = check.CheckedBy, CheckedAtUtc = check.CheckedAtUtc
                });
            }
        }
        await SyncLinkedPickupReviewAsync(db, operation, discrepancy, decision, matched, ct);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
            "operations.pricing-review.revision-reconciled", null,
            new { reviewId = discrepancy.Id, savedRevision = revision, matched, decision.Version });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.resolved.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, reviewId = discrepancy.Id,
                discrepancy.Status, version = operation.Version })));
        EnqueueResult(db, discrepancy, decision, matched, reason);
    }

    private static async Task SyncLinkedPickupReviewAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview discrepancy, Decision decision, bool matched, CancellationToken ct)
    {
        var serviceReview = await db.PricingReviewRequests.SingleOrDefaultAsync(x =>
            x.Id == discrepancy.Id && x.CaseId == operation.Id && x.ServiceLineId != discrepancy.Id &&
            x.QuoteId == discrepancy.QuoteId && x.AcceptedOptionId == discrepancy.AcceptedOptionId, ct);
        if (serviceReview is null || decision.Version <= serviceReview.LatestPricingVersion) return;
        var service = await db.CaseServiceLines.SingleAsync(x => x.Id == serviceReview.ServiceLineId &&
            x.CaseId == operation.Id, ct);
        var alert = await db.CommercialAlerts.SingleAsync(x => x.ServiceLineId == service.Id, ct);
        var terminal = matched || discrepancy.Status == "REJECTED";
        serviceReview.LatestPricingVersion = decision.Version;
        serviceReview.PricingRequestId = decision.PricingReviewId;
        serviceReview.Status = matched ? "RESOLVED_MODIFIED" : discrepancy.Status == "REJECTED" ? "REJECTED" : "REVIEWING";
        serviceReview.ResolvedAtUtc = terminal ? discrepancy.ResolvedAtUtc : null;
        service.ReviewStatus = serviceReview.Status;
        alert.Status = matched ? "RESOLVED" : terminal ? "PENDING_ACTION" : "PENDING_PRICING";
        if (matched)
        {
            alert.Severity = "GREEN";
            alert.ResolvedAtUtc = discrepancy.ResolvedAtUtc;
        }
        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
            "operations.pricing-review.exw-service-reconciled", null,
            new { reviewId = discrepancy.Id, serviceId = service.Id, serviceReview.Status, decision.Version });
    }

    private static void EnqueueResult(OperationsDbContext db, OperationsQuoteDiscrepancyReview review,
        Decision decision, bool matched, string reason)
    {
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.reconciled.v1",
            JsonSerializer.Serialize(new { decision.PricingReviewId, decision.OperationsRequestId,
                decision.CaseId, decision.CompanyId, review.QuoteId, review.AcceptedOptionId,
                decision.Version, savedRevision = decision.SavedRevision, matched, reason }),
            $"operations-review:{review.Id:D}:{decision.Version}"));
    }

}
