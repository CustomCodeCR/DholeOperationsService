using System.Data;
using System.Text.Json;
using CustomCodeFramework.Messaging.Inbox;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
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
    private const string StartedEvent = "pricing.operations-review.started.v1";
    private const string ReceivedEvent = "pricing.operations-review.received.v1";
    private const string RecoveryConfirmed = "pricing.operations-review.recovery-confirmed.v1";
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
        OperationsCostRevisionReference.SavedCost[]? Costs = null, string? SavedSnapshotJson = null, long AmendmentVersion = 0, bool CommerciallyAccepted = false, string[]? Fields = null, bool DirectFieldDecision = false, OperationsQuoteComparison.Row[]? FieldEvidence = null, bool RequestAction = false, bool ReplayAcceptedReference = false);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var stream = config["Redis:Streams:Name"] ?? "dhole.operations.events";
        var group = "dhole-operations-pricing-review-resolutions";
        var consumer = config["Redis:PricingReview:ConsumerName"] ??
            "operations-pricing-review-worker";
        var dbRedis = redis.GetDatabase();
        RedisValue pendingCursor = "0-0", claimCursor = "0-0";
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
                    stream, group, consumer, pendingCursor, count:25);
                pendingCursor = pending.Length == 0 ? "0-0" : pending[^1].Id;
                var claimed = await dbRedis.StreamAutoClaimAsync(stream, group, consumer,
                    600_000, claimCursor, count:25);
                claimCursor = claimed.NextStartId;
                var fresh = await dbRedis.StreamReadGroupAsync(
                    stream, group, consumer, ">", count:25);
                foreach (var entry in pending.Concat(fresh).Concat(claimed.ClaimedEntries).DistinctBy(x => x.Id))
                {
                    var eventType = Field(entry, "message_type");
                    if (eventType is not (EventType or RevisionSavedEvent or StartedEvent or RecoveryEvent or ReceivedEvent or RecoveryConfirmed))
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
        if (string.IsNullOrWhiteSpace(payload) || payload.Length > 262144)
            throw new InvalidOperationException("Invalid Pricing review resolution payload.");
        using var doc = JsonDocument.Parse(payload);
        var decision = doc.RootElement.Deserialize<Decision>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web) {
                PropertyNameCaseInsensitive = true
            }) ?? throw new InvalidOperationException("Empty Pricing review decision.");
        if (payload.Length > 32768 && eventType != RevisionSavedEvent && !decision.DirectFieldDecision)
            throw new InvalidOperationException("Invalid Pricing review resolution payload.");
        var started = eventType == StartedEvent;
        var received = eventType == ReceivedEvent;
        var recovered = eventType == RecoveryConfirmed;
        if (decision.PricingReviewId == Guid.Empty ||
            decision.OperationsRequestId == Guid.Empty ||
            decision.CaseId == Guid.Empty || decision.CompanyId == Guid.Empty ||
            decision.ServiceId == Guid.Empty || decision.DecidedBy is null ||
            decision.DecidedBy == Guid.Empty || decision.Version < (started || received ? 1 : 2) ||
            (eventType switch
            {
                StartedEvent => decision.Status != "REVIEW_STARTED",
                ReceivedEvent => decision.Status != "RECEIVED",
                RecoveryConfirmed => decision.Status != "SUPERSEDED",
                _ => decision.Status is not ("NO_PRICE_CHANGE_REQUIRED" or "REVISION_REQUIRED" or "REJECTED" or
                    "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED" or "APPLY")
            }))
            throw new InvalidOperationException("Invalid Pricing decision or reviewer.");
        if (eventType == RevisionSavedEvent && (decision.Status != "REVISION_REQUIRED" ||
            decision.SavedRevision is null or < 2 || decision.Costs is null))
            throw new InvalidOperationException("Invalid saved operational revision.");

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, ct);
        await OperationsChecklistSynchronizer.LockAsync(db, decision.CaseId, ct);
        var caseKey = "operations-quote-discrepancy:" + decision.CaseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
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
        if (request is null || decision.OperationsRequestId == decision.ServiceId)
        {
            var discrepancy = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x =>
                x.Id == decision.OperationsRequestId && x.Id == decision.ServiceId &&
                x.CaseId == decision.CaseId, ct);
            if (discrepancy is null || discrepancy.QuoteId != decision.QuoteId ||
                discrepancy.AcceptedOptionId != decision.AcceptedOptionId)
                throw new InvalidOperationException("Pricing resolution cannot match a persisted discrepancy.");
            if (decision.AmendmentVersion > discrepancy.AmendmentVersion)
                throw new InvalidOperationException("Pricing decision references unknown amendment.");
            if (received)
            {
                if (discrepancy.PricingRequestId is null && discrepancy.Status == "PENDING_PRICING")
                    discrepancy.PricingRequestId = decision.PricingReviewId;
            }
            else if (recovered)
            {
                if (discrepancy.Status == "PENDING_PRICING" && discrepancy.LatestPricingVersion == 0 &&
                    discrepancy.AmendmentVersion == 0)
                {
                    discrepancy.Status = "SUPERSEDED";
                    discrepancy.ResolvedAtUtc = decision.DecidedAtUtc;
                    discrepancy.DecisionReason = decision.DecisionReason;
                    discrepancy.LatestPricingVersion = decision.Version;
                    discrepancy.PricingRequestId = decision.PricingReviewId;
                    await RecoverPickupAsync(operation, decision, db, discrepancy.Id, ct);
                    RecordRecovery(db, operation, decision);
                }
            }
            else if (eventType == RevisionSavedEvent)
            {
                // Commercial acceptance is immutable. Operations may have amended
                // the request while the client considered that exact revision.
                if (!decision.CommerciallyAccepted)
                    logger.LogInformation("Ignoring unapproved saved Pricing revision {EventId}", eventId);
                else
                    await ApplySavedRevisionAsync(db, operation, discrepancy, decision, ct);
            }
            else if (discrepancy.Status is "RESOLVED_MODIFIED" or "RESOLVED_NO_PRICE_CHANGE" or "REJECTED")
            {
                logger.LogInformation("Ignoring Pricing decision {EventId} for a terminal request", eventId);
            }
            else if (decision.AmendmentVersion < discrepancy.AmendmentVersion &&
                !(decision.DirectFieldDecision && (decision.Status == "APPLY" || decision.FieldEvidence is { Length: > 0 })))
            {
                logger.LogInformation("Ignoring superseded Pricing decision {EventId}", eventId);
                if (decision.Status == "APPLY")
                    EnqueueResult(db, discrepancy, decision, false,
                        "El trámite cambió. Revise los valores vigentes antes de reabrir la diferencia.", "APPLY");
            }
            else if (started)
            {
                if (discrepancy.Status == "PENDING_PRICING" && decision.Version >= discrepancy.LatestPricingVersion &&
                    operation.Status is not ("CANCELLED" or "COMPLETED"))
                {
                    discrepancy.Status = "REVIEWING";
                    discrepancy.PricingRequestId = decision.PricingReviewId;
                    operation.Version++;
                    operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy.Value,
                        "operations.pricing-review.started", new { status = "PENDING_PRICING" },
                        new { reviewId = discrepancy.Id, discrepancy.Status, discrepancy.AmendmentVersion });
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                        JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version,
                            costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(discrepancy.DifferencesJson) })));
                }
            }
            else if (decision.RequestAction && decision.Status == "CORRECTION_REQUESTED")
            {
                if (decision.Version > discrepancy.LatestPricingVersion && discrepancy.Status is "PENDING_PRICING" or "REVIEWING")
                    await ReturnRequestAsync(db, operation, discrepancy, decision, ct);
            }
            else if (decision.Status == "APPLY")
            {
                if (decision.Version > discrepancy.LatestPricingVersion)
                    await ReopenFieldsAsync(db, operation, discrepancy, decision, ct);
            }
            else if (decision.Fields is { Length: > 0 })
            {
                if (decision.Version > discrepancy.LatestPricingVersion)
                    await ApplyFieldDecisionAsync(db, operation, discrepancy, decision, ct);
            }
            else if (decision.Status is "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED" or "NO_PRICE_CHANGE_REQUIRED")
                throw new InvalidOperationException("Quote discrepancy decision requires selected fields.");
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
                    "operations.pricing-review.resolved", null, new { reviewId = discrepancy.Id, decision.Status, decision.Version, decision.DecisionReason });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.resolved.v1",
                    JsonSerializer.Serialize(new { caseId = operation.Id, reviewId = discrepancy.Id,
                        discrepancy.Status, version = operation.Version,
                        costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(discrepancy.DifferencesJson) })));
            }
        }
        else if (eventType is RevisionSavedEvent or StartedEvent or ReceivedEvent)
            throw new InvalidOperationException("Only a persisted quote discrepancy can reconcile a saved revision.");
        else if (request.QuoteId != decision.QuoteId || request.AcceptedOptionId != decision.AcceptedOptionId)
            throw new InvalidOperationException("Pricing resolution cannot match a persisted service review.");
        else if (recovered)
        {
            if (request.Status == "PENDING_PRICING" && request.LatestPricingVersion == 0 && request.Reason == LegacyExwReason)
            {
                await RecoverPickupAsync(operation, decision, db, request.Id, ct);
                RecordRecovery(db, operation, decision);
            }
        }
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
                    decision.Version, decision.DecidedAtUtc, decision.DecisionReason });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.pricing-review.resolved.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id,
                    reviewId = request.Id, request.Status, alertId = alert.Id,
                    alert.Severity, version = operation.Version })));
        }

        var approvedServicesChanged = db.ChangeTracker.Entries<OperationsCaseServiceLine>().Any(entry =>
            entry.Entity.CaseId == operation.Id && (entry.Property(x => x.RequiresPricingReview).IsModified ||
                entry.Property(x => x.ReviewStatus).IsModified &&
                entry.Entity.ReviewStatus is ("RESOLVED_NO_PRICE_CHANGE" or "RESOLVED_MODIFIED")));
        if (eventType != RevisionSavedEvent && approvedServicesChanged && operation.Status is not ("CANCELLED" or "COMPLETED") &&
            await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == operation.Id && r.State != "COMPLETED", ct) is { } route)
        {
            await db.SaveChangesAsync(ct);
            var resolver = scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
            var routing = await OperationsOpeningRouting.ResolveAsync(db, operation, resolver.ResolveRoutingLocationsAsync, ct,
                historical: true, resolveIncoterms: resolver.ResolveRoutingIncotermsAsync, modifiedServices: true);
            var eligibility = scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>();
            var routingError = await OperationsRoutingModification.ApplyAsync(db, operation, routing, decision.DecidedBy.Value, eligibility, ct);
            if (routingError is not null)
            {
                route.Fingerprint = "";
                route.Version++;
                OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy,
                    "operations.routing.modification.review-required", null, new { routingError, routing.Plan.ReviewReasons });
            }
            await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
        }

        if (operation.Status is not ("CANCELLED" or "COMPLETED") &&
            (eventType == EventType || (eventType == RevisionSavedEvent &&
                db.ChangeTracker.Entries<OperationsQuoteDiscrepancyReview>().Any(entry =>
                    entry.Entity.Id == decision.OperationsRequestId && entry.Entity.Status == "RESOLVED_MODIFIED" &&
                    entry.Property(x => x.Status).IsModified))) &&
            db.Entry(operation).Property(x => x.Version).IsModified)
        {
            // The same automatic handoff that reacts to departure can resume
            // when Pricing releases the last discrepancy.
            await db.SaveChangesAsync(ct);
            await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
            await db.SaveChangesAsync(ct);
            await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, decision.DecidedBy!.Value, ct);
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

    private static async Task ReturnRequestAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview review, Decision decision, CancellationToken ct)
    {
        var rows = JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        var reason = OperationsReviewCorrections.Prefix + " " + decision.DecisionReason;
        review.Status = "REVIEWING";
        review.DecisionReason = reason[..Math.Min(reason.Length, 2000)];
        review.LatestPricingVersion = decision.Version;
        review.PricingRequestId = decision.PricingReviewId;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
            OperationsReviewCorrections.DecisionAction, null, new { reviewId = review.Id, decision.Status,
                decision.Version, fields = rows.Select(row => row.Field), reason = review.DecisionReason,
                decision.DecidedBy, decision.DecidedAtUtc });
        var teamIds = rows.Select(row => row.Change?.TeamId).OfType<Guid>().Distinct().ToArray();
        var supervisors = await db.TeamMembers.AsNoTracking().Where(member => teamIds.Contains(member.TeamId) &&
            member.Team.IsActive && member.Team.CompanyId == operation.CompanyId && member.IsSupervisor)
            .Select(member => member.UserId).Distinct().ToArrayAsync(ct);
        foreach (var recipient in supervisors.Append(review.RequestedBy).Where(id => id != Guid.Empty).Distinct())
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(OperationsOutboxFactory.NotificationRequested,
                JsonSerializer.Serialize(new {
                    notificationType = "operations.pricing-review.returned", channel = "System", entityType = "OperationsCase",
                    entityId = operation.Id.ToString("D"), subject = $"Pricing devolvió la solicitud de {operation.Idtra}",
                    body = $"Revise la corrección solicitada en el expediente {operation.Idtra}.",
                    idempotencyKey = $"operations:pricing-review:returned:{review.Id:D}:{decision.Version}:{recipient:D}",
                    recipients = new[] { new { userId = recipient.ToString("D") } },
                    payload = new { caseId = operation.Id, route = $"/operations/cases/{operation.Id:D}" }
                })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version,
                costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(review.DifferencesJson) })));
    }

    private async Task ReopenFieldsAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview review, Decision decision, CancellationToken ct)
    {
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        var reopened = new List<object>();
        string? evidence = null;
        var reason = "La diferencia autorizada cambió. Revise los valores vigentes.";
        if (snapshot is not null && snapshot.QuoteId == review.QuoteId &&
            snapshot.AcceptedOptionId == review.AcceptedOptionId &&
            review.Status is "REVIEWING" or "PENDING_PRICING" && operation.Status is not ("CANCELLED" or "COMPLETED"))
        {
            var proposals = await db.CaseServiceLines.AsNoTracking().Where(line => line.CaseId == operation.Id &&
                line.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
            var incoterms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot.SnapshotJson);
            var comparison = OperationsQuoteComparison.Compare(operation, snapshot, proposals, incoterms);
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToArrayAsync(ct);
            comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
            var immutable = await IsManualSubmissionAsync(db, review, ct);
            if (immutable)
                comparison = OperationsQuoteComparison.BuildResult(snapshot, ReadSubmittedRows(review));
            var authorized = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
            var history = await db.CaseAuditEntries.AsNoTracking().Where(entry => entry.CaseId == operation.Id &&
                entry.ActionCode == OperationsDiscrepancyDecisions.AuthorizationAction && entry.AfterJson != null)
                .Select(entry => entry.AfterJson!).ToArrayAsync(ct);
            var previous = history.Select(json => JsonSerializer.Deserialize<OperationsDiscrepancyDecisions.Authorization>(json)!)
                .Where(item => item.QuoteId == review.QuoteId && item.AcceptedOptionId == review.AcceptedOptionId);
            var sourcedComparison = await OperationsDiscrepancyDecisions.WithSourcesAsync(db, operation.Id, comparison, ct);
            var captured = (decision.FieldEvidence ?? []).ToLookup(row => row.Field, StringComparer.Ordinal);
            var restored = sourcedComparison.Differences.Where(row => decision.Fields?.Contains(row.Field) == true &&
                (!captured.Contains(row.Field) || captured[row.Field].Any(item => OperationsDiscrepancyDecisions.SameValue(row, item))) &&
                authorized.Rows.Any(item => item.Field == row.Field && item.Status == "AUTHORIZED") &&
                previous.Any(item => OperationsDiscrepancyDecisions.SameValue(row, item.Row))).ToArray();
            foreach (var row in restored)
            {
                var sourced = row;
                OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
                    OperationsDiscrepancyDecisions.RevocationAction, null,
                    new OperationsDiscrepancyDecisions.Authorization(review.QuoteId, review.AcceptedOptionId, review.Id, sourced,
                        snapshot.CommercialRevision, review.AmendmentVersion, decision.Version));
                reopened.Add(new { sourced.Field, sourced.Label, sourced.Quoted, sourced.Current, sourced.Change,
                    outcome = "APPLY", decision.DecidedBy, decision.DecidedAtUtc, row = sourced });
            }
            if (restored.Length > 0)
            {
                reason = decision.DecisionReason!;
                if (!immutable)
                {
                    var pending = OperationsQuoteComparison.BuildResult(snapshot, authorized.Differences.Concat(restored).ToArray());
                    evidence = await RefreshEvidenceAsync(db, operation, review, snapshot, pending, decision.DecidedBy!.Value, ct);
                }
            }
        }
        review.LatestPricingVersion = decision.Version;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version,
                costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(review.DifferencesJson) })));
        EnqueueResult(db, review, decision, false, reason, "APPLY", evidence, reopened);
    }

    private async Task ApplyFieldDecisionAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview review, Decision decision, CancellationToken ct)
    {
        var rows = ReadSubmittedRows(review);
        var submittedFields = decision.Fields ?? [];
        var fields = submittedFields.ToHashSet(StringComparer.Ordinal);
        var submitted = decision.DirectFieldDecision && decision.FieldEvidence is { Length: > 0 }
            ? decision.FieldEvidence : rows.Where(row => fields.Contains(row.Field)).ToArray();
        if (decision.Status is not ("NO_PRICE_CHANGE_REQUIRED" or "PARTIAL_VALIDATION" or "CORRECTION_REQUESTED") ||
            fields.Count != submittedFields.Length || submitted.Length != fields.Count ||
            !fields.SetEquals(submitted.Select(row => row.Field)))
            throw new InvalidOperationException("Invalid selected discrepancy fields.");

        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        var reason = "La QUO vinculada o el estado del trámite cambió. Actualice la solicitud.";
        var closed = false;
        string? evidence = null;
        var resolutions = new List<object>();
        if (snapshot is not null && snapshot.QuoteId == review.QuoteId &&
            snapshot.AcceptedOptionId == review.AcceptedOptionId &&
            (decision.DirectFieldDecision || snapshot.CommercialRevision == review.CommercialRevision) &&
            operation.Status is not ("CANCELLED" or "COMPLETED") &&
            review.Status is "PENDING_PRICING" or "REVIEWING")
        {
            var proposals = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
            var incoterms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot.SnapshotJson);
            var comparison = OperationsQuoteComparison.Compare(operation, snapshot, proposals, incoterms);
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToArrayAsync(ct);
            comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
            comparison = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
            var requestedFields = rows.Select(row => row.Field).ToHashSet(StringComparer.Ordinal);
            var live = comparison.Differences.Where(row => requestedFields.Contains(row.Field)).ToArray();
            var unverified = rows.Where(row => !comparison.Rows.Any(current => current.Field == row.Field &&
                current.Status is "CHANGED" or "MATCH" or "AUTHORIZED" or "INFORMATIONAL")).ToArray();
            var selected = submitted;
            var correction = decision.Status == "CORRECTION_REQUESTED";
            var linkedPickup = await db.PricingReviewRequests.AnyAsync(x => x.Id == review.Id && x.CaseId == operation.Id, ct);
            var blocked = linkedPickup && !decision.DirectFieldDecision && !correction && selected.Any(x =>
                x.Field is "incoterm" or "pickupAddress" or "cost:pickup:unquoted" || x.Field.StartsWith("service:", StringComparison.Ordinal));
            OperationsQuoteComparison.Result? submittedReference = null;
            if (decision.DirectFieldDecision && snapshot.CommercialRevision != review.CommercialRevision &&
                await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, review.CommercialRevision) is { } historical)
            {
                var historicalTerms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, historical.SnapshotJson);
                submittedReference = OperationsQuoteComparison.Compare(operation, historical, proposals, historicalTerms);
            }
            var validFields = selected.Where(row => comparison.Rows.Any(current =>
                (current.Status == "CHANGED" || (decision.DirectFieldDecision && !correction &&
                    current.Status is "AUTHORIZED" or "INFORMATIONAL")) &&
                (OperationsDiscrepancyDecisions.SameValue(current, row) ||
                    (current.Field == row.Field && submittedReference?.Rows.Any(reference =>
                        OperationsDiscrepancyDecisions.SameValue(reference, row)) == true))))
                .Select(row => row.Field).ToHashSet(StringComparer.Ordinal);
            var immutable = await IsManualSubmissionAsync(db, review, ct);
            if (immutable)
            {
                validFields = selected.Where(row => rows.Any(original =>
                    OperationsDiscrepancyDecisions.SameValue(original, row))).Select(row => row.Field).ToHashSet(StringComparer.Ordinal);
                if (!decision.DirectFieldDecision && validFields.Count != selected.Length)
                    throw new InvalidOperationException("Pricing decision does not match the submitted evidence.");
                var remaining = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot,
                    OperationsQuoteComparison.BuildResult(snapshot, rows), ct);
                live = remaining.Differences.ToArray();
                unverified = [];
            }
            var stale = validFields.Count != selected.Length;
            reason = blocked ? "La recolecta requiere una revisión comercial aceptada o una corrección operativa."
                : stale ? "Los valores cambiaron. Se actualizaron las diferencias vigentes."
                : correction ? OperationsReviewCorrections.Prefix + " " + decision.DecisionReason
                : decision.DecisionReason!;
            if (reason.Length > 2000) reason = reason[..2000];
            if (!blocked && (!stale || decision.DirectFieldDecision))
            {
                comparison = await OperationsDiscrepancyDecisions.WithSourcesAsync(db, operation.Id, comparison, ct);
                var acceptedRows = immutable ? selected.Where(row => validFields.Contains(row.Field)) : comparison.Rows.Where(row => validFields.Contains(row.Field) &&
                    (row.Status is "CHANGED" or "AUTHORIZED" or "INFORMATIONAL"));
                foreach (var row in acceptedRows)
                {
                    if (!correction && row.Status == "CHANGED")
                        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy,
                            OperationsDiscrepancyDecisions.AuthorizationAction, null,
                            new OperationsDiscrepancyDecisions.Authorization(review.QuoteId, review.AcceptedOptionId, review.Id, row,
                                snapshot.CommercialRevision, review.AmendmentVersion, decision.Version));
                    resolutions.Add(new { row.Field, row.Label, row.Quoted, row.Current, row.Change,
                        outcome = decision.Status, decision.DecidedBy, decision.DecidedAtUtc, reason, row,
                        commercialRevision = snapshot.CommercialRevision });
                }
                if (!correction) live = live.Where(row => !validFields.Contains(row.Field)).ToArray();
            }
            live = live.Concat(unverified).ToArray();
            closed = !correction && live.Length == 0 && (!linkedPickup || decision.DirectFieldDecision) && !blocked;
            if (!immutable && (closed || live.Length > 0) && (!blocked || stale))
            {
                var pending = OperationsQuoteComparison.BuildResult(snapshot, live);
                if (closed || stale || snapshot.CommercialRevision != review.CommercialRevision ||
                    live.Length != rows.Length || live.Any(row => !rows.Any(previous =>
                        OperationsDiscrepancyDecisions.SameValue(row, previous))))
                    evidence = await RefreshEvidenceAsync(db, operation, review, snapshot, pending, decision.DecidedBy, ct);
            }
        }
        review.LatestPricingVersion = decision.Version;
        review.PricingRequestId = decision.PricingReviewId;
        review.Status = closed ? "RESOLVED_NO_PRICE_CHANGE" : "REVIEWING";
        review.ResolvedAtUtc = closed ? DateTimeOffset.UtcNow : null;
        review.DecisionReason = reason;
        if (closed)
            await SyncLinkedPickupReviewAsync(db, operation, review, decision, true, ct);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy,
            OperationsReviewCorrections.DecisionAction, null,
            new { reviewId = review.Id, decision.Status, decision.Version, fields, resolutions, reason,
                decision.DecidedBy, decision.DecidedAtUtc });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.resolved.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, reviewId = review.Id, review.Status, version = operation.Version,
                costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(review.DifferencesJson) })));
        EnqueueResult(db, review, decision, closed, reason, decision.Status, evidence, resolutions);
    }

    private static OperationsQuoteComparison.Row[] ReadSubmittedRows(OperationsQuoteDiscrepancyReview review) =>
        (JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [])
        .GroupBy(row => row.Field, StringComparer.Ordinal).Select(group => group.Last())
        .Where(row => row.Status == "CHANGED").ToArray();

    private static Task<bool> IsManualSubmissionAsync(OperationsDbContext db, OperationsQuoteDiscrepancyReview review, CancellationToken ct)
    {
        var marker = JsonSerializer.Serialize(new { reviewId = review.Id });
        return db.CaseAuditEntries.AnyAsync(entry => entry.CaseId == review.CaseId &&
            entry.ActionCode == "operations.pricing-review.submitted" && entry.AfterJson != null &&
            EF.Functions.JsonContains(entry.AfterJson, marker), ct);
    }

    private static async Task<string> RefreshEvidenceAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview review, OperationsAcceptedQuoteSnapshot snapshot,
        OperationsQuoteComparison.Result pending, Guid? actor, CancellationToken ct)
    {
        OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.pricing-review.amended",
            new { review.Id, review.AmendmentVersion, review.Fingerprint, review.DifferencesJson, review.CommercialRevision },
            new { review.Id, amendmentVersion = review.AmendmentVersion + 1, pending.Fingerprint, snapshot.CommercialRevision });
        review.AmendmentVersion++;
        review.AmendedAtUtc = DateTimeOffset.UtcNow;
        review.CommercialRevision = snapshot.CommercialRevision;
        // The legacy unique index also covers closed requests. Keep their historical fingerprint.
        if (!await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == operation.Id &&
            x.Id != review.Id && x.Fingerprint == pending.Fingerprint, ct)) review.Fingerprint = pending.Fingerprint;
        var enriched = await OperationsDiscrepancyDecisions.WithSourcesAsync(db, operation.Id, pending, ct);
        review.DifferencesJson = JsonSerializer.Serialize(enriched.Differences);
        return OperationsOutboxFactory.QuoteReviewEvidence(review, snapshot);
    }

    private static async Task RecoverPickupAsync(OperationsCase operation, Decision decision,
        OperationsDbContext db, Guid reviewId, CancellationToken ct)
    {
        var request = await db.PricingReviewRequests.SingleOrDefaultAsync(x => x.Id == reviewId &&
            x.CaseId == operation.Id && x.QuoteId == decision.QuoteId && x.AcceptedOptionId == decision.AcceptedOptionId &&
            x.Reason == LegacyExwReason && x.LatestPricingVersion == 0, ct);
        if (request is null) return;
        var service = await db.CaseServiceLines.SingleAsync(x => x.Id == request.ServiceLineId && x.CaseId == operation.Id, ct);
        var alert = await db.CommercialAlerts.SingleAsync(x => x.ServiceLineId == service.Id, ct);
        request.Status = "SUPERSEDED";
        request.ResolvedAtUtc = decision.DecidedAtUtc;
        request.LatestPricingVersion = decision.Version;
        request.PricingRequestId = decision.PricingReviewId;
        alert.Status = "RESOLVED";
        alert.ResolvedAtUtc = decision.DecidedAtUtc;
        service.Source = OperationsQuoteComparison.QuoteProposalSource;
        service.ReviewStatus = "PENDING_QUOTE";
    }

    private static void RecordRecovery(OperationsDbContext db, OperationsCase operation, Decision decision)
    {
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, null, "operations.pricing-review.automatic-recovered",
            new { reviewId = decision.OperationsRequestId, status = "PENDING_PRICING" },
            new { reviewId = decision.OperationsRequestId, decision.Status, decision.PricingReviewId, decision.DecisionReason });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version, commercialOnly = true })));
    }

    private async Task ApplySavedRevisionAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview discrepancy, Decision decision, CancellationToken ct)
    {
        var revision = decision.SavedRevision!.Value;
        // The browser callback, server save and legacy recovery may deliver the
        // same persisted revision with different review versions. Re-acknowledge
        // a verified match rather than leaving Pricing waiting on an older ACK.
        if (discrepancy.Status == "RESOLVED_MODIFIED" && discrepancy.ReconciledRevision == revision)
        {
            var accepted = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, revision);
            EnqueueResult(db, discrepancy, decision, true,
                discrepancy.DecisionReason ?? $"Tarifa modificada (revisión {revision}).",
                "RESOLVED_MODIFIED", OperationsOutboxFactory.QuoteReviewEvidence(discrepancy, accepted));
            return;
        }
        if (decision.Version <= discrepancy.LatestPricingVersion ||
            decision.AmendmentVersion > discrepancy.AmendmentVersion) return;
        if (discrepancy.Status is "RESOLVED_MODIFIED" or "RESOLVED_NO_PRICE_CHANGE" or "REJECTED") return;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot?.CommercialRevision > revision) return;
        if (snapshot?.CommercialRevision == revision && discrepancy.ReconciledRevision != revision &&
            discrepancy.CommercialRevision < revision)
        {
            var baseline = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, discrepancy.CommercialRevision);
            if (baseline is not null) snapshot = baseline;
        }
        var replay = snapshot?.CommercialRevision == revision;
        var allocation = snapshot is null ? new OperationsCostRevisionReference.Allocation(false, []) :
            await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
        var checks = snapshot is null ? [] : await allocation.Checks(db, snapshot).ToArrayAsync(ct);
        var proposals = await db.CaseServiceLines.Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
        var incoterms = await incotermCatalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot?.SnapshotJson, decision.SavedSnapshotJson);
        string? referenceJson = null;
        var reason = $"Revisión {revision} guardada; conciliación pendiente por diferencias o asignación no verificadas.";
        var reconciledCosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var matched = decision.CommerciallyAccepted && snapshot is not null && operation.Status is not ("CANCELLED" or "COMPLETED") &&
            !string.IsNullOrWhiteSpace(decision.SavedSnapshotJson) &&
            OperationsCostRevisionReference.TryBuildSavedSnapshot(operation, snapshot, discrepancy, revision,
                decision.Costs!, checks, decision.SavedSnapshotJson, out referenceJson, out reason,
                commerciallyAccepted: true, serviceProposals: proposals, incoterms: incoterms, reconciledCosts: reconciledCosts, replayAcceptedReference: replay);

        var immutable = await IsManualSubmissionAsync(db, discrepancy, ct);
        var savedCosts = reconciledCosts;
        var linkedPickup = await db.PricingReviewRequests.AnyAsync(x =>
            x.Id == discrepancy.Id && x.CaseId == operation.Id && x.ServiceLineId != discrepancy.Id, ct);
        var reconciled = new List<object>();
        string? evidence = null;
        var closed = false;
        if (matched && snapshot is not null)
        {
            if (discrepancy.ReconciledRevision.HasValue && discrepancy.ReconciledRevision < revision)
                OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy,
                    OperationsCostRevisionReference.ReferenceHistoryAction, null,
                    new OperationsCostRevisionReference.ReferenceHistory(discrepancy.QuoteId, discrepancy.AcceptedOptionId,
                        discrepancy.ReconciledRevision.Value, discrepancy.ReconciledSnapshotJson!));
            discrepancy.ReconciledRevision = revision;
            discrepancy.ReconciledSnapshotJson = referenceJson;
            var link = await db.CaseQuoteLinks.SingleOrDefaultAsync(x => x.CaseId == operation.Id && x.IsPrimary &&
                x.Status == "ACCEPTED" && x.QuoteId == discrepancy.QuoteId && x.QuoteOptionId == discrepancy.AcceptedOptionId, ct);
            if (link is not null && link.SnapshotVersion < revision) link.SnapshotVersion = revision;
            var submitted = ReadSubmittedRows(discrepancy);
            var requestedServices = submitted.Where(row => row.Field.StartsWith("service:", StringComparison.Ordinal))
                .Select(row => row.Field[8..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (OperationsQuoteComparison.TryReadQuotedServiceIds(referenceJson!, out var acceptedServices))
                foreach (var proposal in proposals.Where(x => x.PricingServiceId.HasValue).GroupBy(x => x.PricingServiceId)
                    .Select(x => x.OrderByDescending(y => y.CreatedAtUtc).First())
                    .Where(x => x.RequiresPricingReview && requestedServices.Contains(x.PricingServiceId!.Value.ToString("D")) &&
                        acceptedServices.Contains(x.PricingServiceId.Value) == !OperationsQuoteComparison.IsServiceRemoval(x)))
                {
                    proposal.RequiresPricingReview = false;
                    if (OperationsQuoteComparison.IsServiceRemoval(proposal))
                    {
                        proposal.ReviewStatus = OperationsQuoteComparison.QuoteRemovalResolved;
                        var removed = await db.CaseServiceLines.Where(x => x.CaseId == operation.Id &&
                            x.PricingServiceId == proposal.PricingServiceId && x.Id != proposal.Id && !x.RequiresPricingReview &&
                            x.ReviewStatus != OperationsQuoteComparison.QuoteRemovalResolved).ToArrayAsync(ct);
                        foreach (var service in removed) service.ReviewStatus = OperationsQuoteComparison.QuoteRemovalResolved;
                    }
                    else proposal.ReviewStatus = "RESOLVED_MODIFIED";
                }
            var newCosts = OperationsCommercialSnapshotReader.Costs(referenceJson, false)
                .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var oldCosts = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            var sameEquipment = OperationsCostRevisionReference.SameCostEquipment(snapshot.SnapshotJson, referenceJson!);
            var carried = replay ? new List<OperationsCostCheck>() :
                await allocation.Checks(db, snapshot, revision).ToListAsync(ct);
            foreach (var check in checks)
            {
                var lineId = savedCosts.GetValueOrDefault(check.LineId, check.LineId);
                if (replay && lineId != check.LineId && checks.Any(existing => existing.LineId == lineId))
                {
                    savedCosts.Remove(check.LineId);
                    carried.Add(check);
                    continue;
                }
                if (!replay && carried.Any(existing => existing.LineId == lineId))
                    continue;
                var previousLineId = check.LineId;
                var next = replay ? check : (OperationsCostCheck)db.Entry(check).CurrentValues.ToObject();
                if (!replay) next.Id = Guid.NewGuid();
                next.CommercialRevision = revision;
                next.LineId = lineId;
                if (newCosts.TryGetValue(lineId, out var newCost) && newCost.CostAmount is decimal amount &&
                    (savedCosts.ContainsKey(previousLineId) ||
                     (oldCosts.TryGetValue(check.LineId, out var oldCost) && check.Status is "MATCH" or "CHANGED" &&
                      check.QuotedAmount == oldCost.CostAmount && oldCost.Quantity == newCost.Quantity &&
                      (check.Status == "CHANGED" || oldCost.CostAmount == amount) &&
                      OperationsCostRevisionReference.SameCostIdentity(oldCost, newCost) &&
                      (sameEquipment || oldCost.ChargeBasis != "PerContainer") &&
                      string.Equals(check.CurrencyCode, newCost.CurrencyCode, StringComparison.OrdinalIgnoreCase))))
                {
                    next.QuotedAmount = amount;
                    var sameCurrency = string.Equals(next.CurrencyCode, newCost.CurrencyCode, StringComparison.OrdinalIgnoreCase);
                    next.Difference = sameCurrency ? next.ActualAmount - amount : 0;
                    next.Status = sameCurrency && next.Difference == 0 ? "MATCH" : "CHANGED";
                    if (savedCosts.ContainsKey(previousLineId) && next.Status == "MATCH")
                        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
                            OperationsCostRevisionReference.UpdatedLineAction,
                            new { LineId = previousLineId, check.QuotedAmount, check.ActualAmount, check.CurrencyCode, check.Reason },
                            new OperationsCostRevisionReference.UpdatedLine(lineId, revision, amount, check.StageId));
                }
                else if (check.Status != "ADDITIONAL" || newCosts.ContainsKey(lineId)) continue;
                carried.Add(next);
                if (!replay) db.Set<OperationsCostCheck>().Add(next);
            }
            foreach (var row in submitted.Where(row => row.Field.StartsWith("cost:", StringComparison.Ordinal) && row.CostValue is not null))
            {
                var priorLine = row.Field[5..];
                if (!savedCosts.TryGetValue(priorLine, out var lineId) || carried.Any(check => check.LineId == lineId) ||
                    !allocation.Includes(priorLine) || !newCosts.TryGetValue(lineId, out var cost) ||
                    cost.CostAmount != row.CostValue!.Actual || string.IsNullOrWhiteSpace(cost.CurrencyCode)) continue;
                var check = new OperationsCostCheck { CaseId = operation.Id, SnapshotId = snapshot.Id,
                    CommercialRevision = revision, LineId = lineId, Status = "MATCH",
                    CurrencyCode = cost.CurrencyCode, QuotedAmount = row.CostValue.Actual, ActualAmount = row.CostValue.Actual,
                    CheckedBy = decision.DecidedBy!.Value, CheckedAtUtc = decision.DecidedAtUtc!.Value };
                db.Set<OperationsCostCheck>().Add(check);
                carried.Add(check);
                OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy.Value,
                    OperationsCostRevisionReference.UpdatedLineAction, null,
                    new OperationsCostRevisionReference.UpdatedLine(lineId, revision, row.CostValue.Actual, null));
            }
            if (allocation.WholeQuote || allocation.LineIds.Length > 0)
            {
                // A revision may have advanced the reference before the check was carried.
                // Use the last actual check only when its original reference is still verifiable.
                var missing = submitted.Where(row => row.CostValue is not null &&
                    row.Field.StartsWith("cost:", StringComparison.Ordinal) && Guid.TryParse(row.Field[5..], out _) &&
                    allocation.Includes(row.Field[5..]))
                    .ToDictionary(row => row.Field[5..], row => row.CostValue!, StringComparer.OrdinalIgnoreCase);
                foreach (var check in carried.Concat(checks.Where(check => check.CommercialRevision == revision)))
                    missing.Remove(check.LineId);
                if (missing.Count > 0)
                {
                    var lineIds = missing.Keys.ToArray();
                    var publishedCosts = decision.Costs!.ToDictionary(cost => cost.LineId.ToString("D"), StringComparer.OrdinalIgnoreCase);
                    var historicalChecks = await db.Set<OperationsCostCheck>().AsNoTracking()
                        .Where(x => x.CaseId == operation.Id && x.SnapshotId == snapshot.Id &&
                            x.CommercialRevision < revision && lineIds.Contains(x.LineId))
                        .OrderByDescending(x => x.CheckedAtUtc).ThenByDescending(x => x.CommercialRevision).ToArrayAsync(ct);
                    foreach (var check in historicalChecks.DistinctBy(x => x.LineId))
                    {
                        if (!newCosts.TryGetValue(check.LineId, out var acceptedCost) || acceptedCost.CostAmount is not decimal amount ||
                            !publishedCosts.TryGetValue(check.LineId, out var published) ||
                            await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct, check.CommercialRevision) is not { } historical ||
                            !OperationsCostRevisionReference.MatchesHistoricalCostCheck(check, historical.SnapshotJson,
                                referenceJson!, acceptedCost, published, missing[check.LineId])) continue;
                        var next = (OperationsCostCheck)db.Entry(check).CurrentValues.ToObject();
                        next.Id = Guid.NewGuid();
                        next.CommercialRevision = revision;
                        next.QuotedAmount = amount;
                        next.Difference = 0;
                        next.CurrencyCode = acceptedCost.CurrencyCode!;
                        next.Status = "MATCH";
                        carried.Add(next);
                        db.Set<OperationsCostCheck>().Add(next);
                        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy,
                            OperationsCostRevisionReference.UpdatedLineAction,
                            new { check.LineId, check.CommercialRevision, check.QuotedAmount, check.ActualAmount },
                            new OperationsCostRevisionReference.UpdatedLine(next.LineId, revision, amount, check.StageId));
                    }
                }
            }
            var updated = new OperationsAcceptedQuoteSnapshot { Id = snapshot.Id, CaseId = snapshot.CaseId,
                QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
                CommercialRevision = revision, SnapshotJson = referenceJson! };
            var current = OperationsQuoteComparison.WithCostChecks(
                OperationsQuoteComparison.Compare(operation, updated, proposals, incoterms), updated, carried);
            current = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, updated, current, ct);
            var currentByField = current.Rows.ToLookup(row => row.Field, StringComparer.Ordinal);
            var pendingByField = current.Differences.GroupBy(x => x.Field, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
            var residual = new List<OperationsQuoteComparison.Row>();
            var publishedByLine = decision.Costs!.ToDictionary(cost => cost.LineId.ToString("D"), StringComparer.OrdinalIgnoreCase);
            foreach (var row in submitted)
            {
                var isCost = row.Field.StartsWith("cost:", StringComparison.Ordinal);
                var lineId = isCost ? savedCosts.GetValueOrDefault(row.Field[5..], row.Field[5..]) : null;
                var verified = isCost
                    ? lineId is not null && carried.Any(check =>
                        string.Equals(check.LineId, lineId, StringComparison.OrdinalIgnoreCase) &&
                        check.Status == "MATCH" && check.Difference == 0 &&
                        (row.CostValue is { } expected ? check.ActualAmount == expected.Actual :
                            savedCosts.ContainsKey(row.Field[5..])))
                    : currentByField[row.Field].Any(actual => actual.Status == "MATCH") ||
                        (row.Field.StartsWith("service:", StringComparison.Ordinal) &&
                         Guid.TryParse(row.Field[8..], out var serviceId) && acceptedServices.Contains(serviceId) == (row.Current is not null) &&
                         !pendingByField.ContainsKey(row.Field));
                if (immutable)
                    verified = isCost
                        ? lineId is not null && row.CostValue is { } expected &&
                            newCosts.TryGetValue(lineId, out var acceptedCost) && acceptedCost.CostAmount == expected.Actual &&
                            publishedByLine.TryGetValue(lineId, out var publishedCost) &&
                            OperationsCostRevisionReference.SameCurrency(expected.CurrencyCode, publishedCost)
                        : row.Field.StartsWith("service:", StringComparison.Ordinal)
                            ? Guid.TryParse(row.Field[8..], out var acceptedServiceId) && acceptedServices.Contains(acceptedServiceId) == (row.Current is not null)
                            : currentByField[row.Field].Any(actual => row.CatalogChange is { } requested
                                ? actual.CatalogChange?.OriginalId == requested.RequestedId ||
                                    actual.Status == "MATCH" && string.Equals(actual.Quoted, row.Current, StringComparison.OrdinalIgnoreCase)
                                : !string.IsNullOrWhiteSpace(row.Current) && string.Equals(actual.Quoted, row.Current, StringComparison.OrdinalIgnoreCase));
                if (row.Field.StartsWith("equipment-unit:", StringComparison.Ordinal))
                    verified = row.EquipmentAfter is { } expectedUnit
                        ? currentByField[row.Field].Any(actual => actual.EquipmentBefore is { } accepted &&
                            accepted.Id == expectedUnit.Id && accepted.EquipmentTypeId == expectedUnit.EquipmentTypeId &&
                            accepted.GrossKg == expectedUnit.GrossKg && accepted.Size == expectedUnit.Size)
                        : row.EquipmentBefore is not null && !currentByField[row.Field].Any(actual => actual.EquipmentBefore is not null);
                if (verified)
                    reconciled.Add(new { row.Field, row.Label, row.Quoted, row.Current, row.Change,
                        outcome = "RESOLVED_MODIFIED", decision.DecidedBy, decision.DecidedAtUtc, savedRevision = revision });
                else if (!currentByField[row.Field].Any(x => x.Status is "AUTHORIZED" or "INFORMATIONAL"))
                {
                    var pending = pendingByField.GetValueOrDefault(row.Field, row);
                    // An accepted revision cannot send edits that Operations has yet to submit.
                    residual.Add(!immutable || OperationsDiscrepancyDecisions.SameValue(pending with { Quoted = row.Quoted }, row)
                        ? pending : row);
                }
            }
            var requiresPickup = OperationsCostRevisionReference.RequiresPickup(operation);
            var pickupVerified = !linkedPickup || !residual.Any(x => x.Field is "incoterm" or "pickupAddress" or "cost:pickup:unquoted") &&
                (!requiresPickup || newCosts.Values.Any(OperationsCostRevisionReference.IsPickup) ||
                    current.Rows.Any(x => x.Field == "cost:pickup:unquoted" && x.Status == "AUTHORIZED"));
            closed = submitted.Length > 0 && residual.Count == 0 && pickupVerified;
            reason = closed ? $"Revisión {revision} conciliada con el IDTRA vigente."
                : $"Revisión {revision} sincronizada. Quedan diferencias por resolver.";
            if (residual.Count > 0 || !immutable && closed)
            {
                var remaining = OperationsQuoteComparison.BuildResult(updated, residual);
                evidence = !closed && discrepancy.CommercialRevision == revision &&
                    remaining.Fingerprint == discrepancy.Fingerprint
                    ? OperationsOutboxFactory.QuoteReviewEvidence(discrepancy, updated)
                    : await RefreshEvidenceAsync(db, operation, discrepancy, updated, remaining, decision.DecidedBy, ct);
            }
        }
        discrepancy.LatestPricingVersion = decision.Version;
        discrepancy.PricingRequestId = decision.PricingReviewId;
        discrepancy.DecisionReason = reason;
        discrepancy.Status = closed ? "RESOLVED_MODIFIED" : "REVIEWING";
        discrepancy.ResolvedAtUtc = closed ? DateTimeOffset.UtcNow : null;
        await SyncLinkedPickupReviewAsync(db, operation, discrepancy, decision, closed, ct);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, decision.DecidedBy!.Value,
            "operations.pricing-review.revision-reconciled", null,
            new { reviewId = discrepancy.Id, savedRevision = revision, matched, closed, decision.Version, reconciled });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.resolved.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, reviewId = discrepancy.Id,
                discrepancy.Status, version = operation.Version,
                costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(discrepancy.DifferencesJson), commercialOnly = true })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version,
                costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(discrepancy.DifferencesJson), commercialOnly = true })));
        EnqueueResult(db, discrepancy, decision, closed, reason, "RESOLVED_MODIFIED", evidence, reconciled);
    }

    private static async Task SyncLinkedPickupReviewAsync(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview discrepancy, Decision decision, bool matched, CancellationToken ct)
    {
        var consolidated = await db.CaseAuditEntries.AsNoTracking().Where(entry => entry.CaseId == operation.Id &&
            entry.ActionCode == OperationsReviewCorrections.PickupConsolidatedAction && entry.AfterJson != null)
            .Select(entry => entry.AfterJson!).ToArrayAsync(ct);
        var pickupIds = consolidated.Select(json => JsonSerializer.Deserialize<OperationsReviewCorrections.PickupConsolidation>(json)!)
            .Where(entry => entry.ReviewId == discrepancy.Id).Select(entry => entry.PickupRequestId).ToArray();
        var requests = await db.PricingReviewRequests.Where(x =>
            (x.Id == discrepancy.Id || pickupIds.Contains(x.Id)) && x.CaseId == operation.Id && x.ServiceLineId != discrepancy.Id &&
            x.QuoteId == discrepancy.QuoteId && x.AcceptedOptionId == discrepancy.AcceptedOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING") &&
            decision.Version > x.LatestPricingVersion).ToArrayAsync(ct);
        foreach (var serviceReview in requests)
        {
            var service = await db.CaseServiceLines.SingleAsync(x => x.Id == serviceReview.ServiceLineId &&
                x.CaseId == operation.Id, ct);
            var alert = await db.CommercialAlerts.SingleAsync(x => x.ServiceLineId == service.Id, ct);
            var terminal = matched || discrepancy.Status == "REJECTED";
            serviceReview.LatestPricingVersion = decision.Version;
            serviceReview.PricingRequestId = decision.PricingReviewId;
            serviceReview.Status = matched ? discrepancy.Status : discrepancy.Status == "REJECTED" ? "REJECTED" : "REVIEWING";
            serviceReview.ResolvedAtUtc = terminal ? discrepancy.ResolvedAtUtc : null;
            service.ReviewStatus = serviceReview.Status;
            if (matched) service.RequiresPricingReview = false;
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
    }

    private static void EnqueueResult(OperationsDbContext db, OperationsQuoteDiscrepancyReview review,
        Decision decision, bool matched, string reason, string? outcome = null, string? evidenceJson = null,
        IReadOnlyList<object>? resolutions = null)
    {
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.pricing-review.reconciled.v1",
            JsonSerializer.Serialize(new { decision.PricingReviewId, decision.OperationsRequestId,
                decision.CaseId, decision.CompanyId, review.QuoteId, review.AcceptedOptionId,
                decision.Version, savedRevision = decision.SavedRevision, matched, reason, outcome, evidenceJson, resolutions,
                directFieldDecision = decision.DirectFieldDecision,
                amendmentVersion = review.AmendmentVersion }),
            $"operations-review:{review.Id:D}:{decision.Version}"));
    }

}
