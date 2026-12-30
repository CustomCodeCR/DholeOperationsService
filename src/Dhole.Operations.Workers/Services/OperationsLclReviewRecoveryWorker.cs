using System.Text.Json;
using Dhole.Operations.Infrastructure;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

internal sealed class OperationsLclReviewRecoveryWorker(
    IServiceScopeFactory scopes, ILogger<OperationsLclReviewRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var candidates = await db.QuoteDiscrepancyReviews.AsNoTracking()
                    .Where(review => (review.Status == "PENDING_PRICING" || review.Status == "REVIEWING") &&
                        EF.Functions.JsonContains(review.DifferencesJson, """[{"Field":"volumeValue"}]"""))
                    .Select(review => new { review.Id, review.CaseId }).ToArrayAsync(ct);
                foreach (var candidate in candidates)
                {
                    try { await ReconcileAsync(candidate.Id, candidate.CaseId, ct); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        logger.LogWarning(error, "LCL evidence recovery remains pending for Operations review {ReviewId}.", candidate.Id);
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Could not scan active Operations LCL reviews.");
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task ReconcileAsync(Guid reviewId, Guid caseId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var caseKey = "operations-quote-discrepancy:" + caseId.ToString("N");
        var reviewKey = "operations-pricing-review:" + reviewId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reviewKey}, 0));", ct);
        var review = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(row => row.Id == reviewId && row.CaseId == caseId, ct);
        var operation = await db.Cases.SingleOrDefaultAsync(row => row.Id == caseId, ct);
        if (review?.Status is not ("PENDING_PRICING" or "REVIEWING") || operation is null ||
            operation.Status is "CANCELLED" or "COMPLETED" ||
            operation.SourceQuoteId != review.QuoteId || operation.SourceQuoteOptionId != review.AcceptedOptionId) return;

        var previous = JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson, JsonSerializerOptions.Web) ?? [];
        var submittedVolume = previous.LastOrDefault(row => row.Field == "volumeValue" && row.Status == "CHANGED");
        if (submittedVolume is null) return;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct, review.CommercialRevision);
        if (snapshot is null || snapshot.QuoteId != review.QuoteId || snapshot.AcceptedOptionId != review.AcceptedOptionId ||
            snapshot.CommercialRevision != review.CommercialRevision) return;
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        var physical = comparison.Rows.SingleOrDefault(row => row.Field == "volumeValue" && row.Status == "CHANGED");
        if (physical?.CargoVolumes?.ReservedExtraCbm is null ||
            !OperationsDiscrepancyDecisions.SameValue(physical, submittedVolume)) return;

        var submittedCharge = previous.LastOrDefault(row => row.Field == "cargoChargeableCbm");
        var currentCharge = comparison.Differences.SingleOrDefault(row => row.Field == "cargoChargeableCbm");
        // A backfill cannot submit a manual commercial change on behalf of Operations.
        if (currentCharge is not null && (submittedCharge is null ||
            !OperationsDiscrepancyDecisions.SameValue(currentCharge, submittedCharge))) return;
        if (submittedCharge?.MeasurementManual == true && currentCharge is null &&
            !OperationsDiscrepancyDecisions.SameValue(submittedCharge, submittedCharge with
            { Current = submittedCharge.Quoted, MeasurementValue = null })) return;

        var submittedWeight = previous.LastOrDefault(row => row.Field == "weightValue" && row.Status == "CHANGED");
        var currentWeight = comparison.Differences.SingleOrDefault(row => row.Field == "weightValue");
        if (submittedWeight is not null && (currentWeight is null ||
            !OperationsDiscrepancyDecisions.SameValue(currentWeight, submittedWeight))) return;
        if (submittedWeight is null && currentWeight is not null) return;

        var updatedVolume = submittedVolume with { MeasurementValue = physical.MeasurementValue,
            MeasurementManual = submittedVolume.MeasurementManual ?? physical.MeasurementManual, CargoVolumes = physical.CargoVolumes };
        if (updatedVolume == submittedVolume &&
            (submittedCharge is null || currentCharge is not null && submittedCharge.MeasurementManual == currentCharge.MeasurementManual)) return;
        var updated = previous.Where(row => row.Field != "cargoChargeableCbm" || currentCharge is not null)
            .Select(row => row.Field == "volumeValue" ? updatedVolume :
                row.Field == "cargoChargeableCbm" ? row with { MeasurementManual = currentCharge!.MeasurementManual,
                    MeasurementValue = currentCharge.MeasurementValue, CargoVolumes = null } :
                row.CargoVolumes is not null ? row with { CargoVolumes = null } : row).ToArray();
        var fingerprint = OperationsQuoteComparison.BuildResult(snapshot, updated).Fingerprint;
        OperationsAuditWriter.Case(db, caseId, null, null, "operations.pricing-review.lcl-volume-reconciled",
            new { review.AmendmentVersion, review.Fingerprint, review.DifferencesJson },
            new { reviewId, amendmentVersion = review.AmendmentVersion + 1, physical.CargoVolumes });
        if (!await db.QuoteDiscrepancyReviews.AnyAsync(row => row.CaseId == caseId && row.Id != reviewId && row.Fingerprint == fingerprint, ct))
            review.Fingerprint = fingerprint;
        review.AmendmentVersion++;
        review.AmendedAtUtc = DateTimeOffset.UtcNow;
        review.DifferencesJson = JsonSerializer.Serialize(updated);
        if (OperationsOutboxFactory.QuoteReviewEvidence(review, snapshot).Length > 262144)
            throw new InvalidOperationException("LCL review evidence exceeds the existing message limit.");
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review, snapshot, preserveWork: true));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, commercialOnly = true })));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Reconciled Operations LCL review {ReviewId}, amendment {Amendment}.", reviewId, review.AmendmentVersion);
    }
}
