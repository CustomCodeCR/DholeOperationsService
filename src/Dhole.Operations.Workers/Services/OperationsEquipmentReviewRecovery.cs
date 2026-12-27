using System.Data;
using System.Text.Json;
using Dhole.Operations.Infrastructure;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

internal static class OperationsEquipmentReviewRecovery
{
    internal static async Task RunAsync(IServiceProvider services, Guid caseId, Guid pricingReviewId, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var caseKey = "operations-quote-discrepancy:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
        var reviewId = await db.QuoteDiscrepancyReviews.Where(row => row.CaseId == caseId && row.PricingRequestId == pricingReviewId)
            .Select(row => row.Id).SingleAsync(ct);
        var reviewKey = "operations-pricing-review:" + reviewId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reviewKey}, 0));", ct);

        var review = await db.QuoteDiscrepancyReviews.SingleAsync(row => row.Id == reviewId, ct);
        var operation = await db.Cases.SingleAsync(row => row.Id == caseId, ct);
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct);
        if (snapshot is null || snapshot.QuoteId != review.QuoteId || snapshot.AcceptedOptionId != review.AcceptedOptionId ||
            snapshot.CommercialRevision != review.CommercialRevision ||
            operation.Status is "CANCELLED" or "COMPLETED" || review.Status is not ("PENDING_PRICING" or "REVIEWING"))
            throw new InvalidOperationException("The requested equipment review is no longer active against its accepted reference.");

        const string action = "operations.pricing-review.equipment-weights-recovered";
        if (await db.CaseAuditEntries.AnyAsync(row => row.CaseId == caseId && row.ActionCode == action &&
            row.AfterJson != null && EF.Functions.JsonContains(row.AfterJson, JsonSerializer.Serialize(new { reviewId })), ct))
        {
            var recorded = JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
            WriteReceipt(review.AmendmentVersion, recorded);
            return;
        }
        var catalog = scope.ServiceProvider.GetRequiredService<OperationsIncotermCatalog>();
        var incoterms = await catalog.ResolveAsync(ct, operation.OpeningDataJson, snapshot.SnapshotJson);
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, incoterms: incoterms);
        var previous = JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];
        var weights = OperationsQuoteComparison.PendingDraft(comparison, previous)
            .Where(row => row.Field.StartsWith("equipment-unit:", StringComparison.Ordinal) && row.Status == "CHANGED")
            .ToArray();
        if (weights.Length == 0 || !weights.Any(row => row.EquipmentAfter?.GrossKg > 0))
            throw new InvalidOperationException("No new equipment weights could be recovered from persisted cargo.");
        var projection = comparison.Rows.FirstOrDefault(row => row.EquipmentWeightDraft is not null)?.EquipmentWeightDraft;
        if (projection is null || weights.Any(row => row.EquipmentAfter is { EquipmentTypeId: null }))
            throw new InvalidOperationException("The persisted equipment cannot be mapped to the Pricing catalog.");

        var fields = weights.Select(row => row.Field).ToHashSet();
        var rows = previous.Where(row => !fields.Contains(row.Field)).Select(row => row with { EquipmentWeightDraft = null })
            .Concat(weights.Select((row, index) => row with { EquipmentWeightDraft = index == 0 ? projection : null })).ToArray();
        var merged = OperationsQuoteComparison.BuildResult(snapshot, rows);
        OperationsAuditWriter.Case(db, caseId, null, null, action,
            new { review.AmendmentVersion, review.Fingerprint, review.DifferencesJson },
            new { reviewId, amendmentVersion = review.AmendmentVersion + 1, fields, preserved = previous.Length });
        if (!await db.QuoteDiscrepancyReviews.AnyAsync(row => row.CaseId == caseId && row.Id != reviewId && row.Fingerprint == merged.Fingerprint, ct))
            review.Fingerprint = merged.Fingerprint;
        review.AmendmentVersion++;
        review.AmendedAtUtc = DateTimeOffset.UtcNow;
        review.DifferencesJson = JsonSerializer.Serialize(rows);
        if (OperationsOutboxFactory.QuoteReviewEvidence(review, snapshot).Length > 262144)
            throw new InvalidOperationException("Equipment review evidence exceeds the existing message limit.");
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review, snapshot, preserveWork: true));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, commercialOnly = true })));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        WriteReceipt(review.AmendmentVersion, rows);
    }

    private static void WriteReceipt(long amendment, OperationsQuoteComparison.Row[] rows) =>
        Console.WriteLine(JsonSerializer.Serialize(new {
            amendment,
            weights = rows.Where(row => row.Field.StartsWith("equipment-unit:", StringComparison.Ordinal) && row.EquipmentAfter?.GrossKg > 0)
                .ToDictionary(row => row.EquipmentAfter!.Id, row => row.EquipmentAfter!.GrossKg)
        }));
}
