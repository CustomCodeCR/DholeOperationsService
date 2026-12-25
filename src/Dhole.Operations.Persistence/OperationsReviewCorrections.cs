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

    public static bool CanCorrectCost(Decision? pending, string lineId) =>
        pending?.Fields.Contains("cost:" + lineId, StringComparer.OrdinalIgnoreCase) == true;
}
