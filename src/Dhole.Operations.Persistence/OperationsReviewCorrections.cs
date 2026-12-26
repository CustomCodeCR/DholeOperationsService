using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

public static class OperationsReviewCorrections
{
    public const string DecisionAction = "operations.pricing-review.field-decision";
    public const string Prefix = "Corrección solicitada por Pricing.";
    public sealed record Decision(Guid ReviewId, string Status, long Version, string[] Fields,
        string Reason, Guid? DecidedBy = null, DateTimeOffset? DecidedAtUtc = null);

    public static async Task<Decision?> PendingAsync(OperationsDbContext db, OperationsQuoteDiscrepancyReview review, CancellationToken ct)
    {
        if (review.Status != "REVIEWING" || review.DecisionReason?.StartsWith(Prefix, StringComparison.Ordinal) != true)
            return null;
        var entries = await db.CaseAuditEntries.AsNoTracking().Where(x => x.CaseId == review.CaseId &&
            x.ActionCode == DecisionAction && x.AfterJson != null).OrderByDescending(x => x.OccurredAtUtc)
            .Select(x => x.AfterJson!).ToArrayAsync(ct);
        return entries.Select(x => JsonSerializer.Deserialize<Decision>(x, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .FirstOrDefault(x => x?.ReviewId == review.Id && x.Version == review.LatestPricingVersion &&
                x.Status == "CORRECTION_REQUESTED");
    }

    public const string PickupConsolidatedAction = "operations.pricing-review.pickup-consolidated";
    public sealed record PickupConsolidation(Guid ReviewId, Guid PickupRequestId);

    public static void ConsolidatePickup(OperationsDbContext db, OperationsCase operation,
        OperationsQuoteDiscrepancyReview canonical, OperationsPricingReviewRequest pickup,
        OperationsAcceptedQuoteSnapshot snapshot, Guid actor, bool alreadyPublished)
    {
        if (canonical.Id == pickup.Id || pickup.Status != "PENDING_PRICING" ||
            pickup.CaseId != operation.Id || canonical.CaseId != operation.Id ||
            pickup.QuoteId != canonical.QuoteId || pickup.AcceptedOptionId != canonical.AcceptedOptionId) return;
        pickup.Status = "SUPERSEDED";
        pickup.ResolvedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, actor, PickupConsolidatedAction,
            new { pickup.Id, pickup.Reason, pickup.RequestedBy, pickup.RequestedAtUtc },
            new PickupConsolidation(canonical.Id, pickup.Id));
        if (alreadyPublished)
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, canonical, snapshot, pickup.Id));
    }

    public static bool CanCorrectCost(Decision? pending, string lineId) =>
        pending?.Fields.Contains("cost:" + lineId, StringComparer.OrdinalIgnoreCase) == true;
}
