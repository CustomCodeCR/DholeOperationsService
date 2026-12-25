using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

/// <summary>Uses accepted commercial evidence and the reconciled revision, never an unverified QUO identifier.</summary>
public static class OperationsTransitCommercialGate
{
    public static async Task<bool> CanTransferAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct) =>
        !db.BlockOperationalTransferForCommercialReview || await IsReadyAsync(db, operation, ct);

    public static async Task<bool> IsReadyAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        if (operation.SourceQuoteId is null || operation.SourceQuoteOptionId is null) return false;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null || snapshot.CommercialRevision < 1 || snapshot.QuoteId != operation.SourceQuoteId ||
            snapshot.AcceptedOptionId != operation.SourceQuoteOptionId) return false;
        if (!await db.CaseQuoteLinks.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id && x.IsPrimary &&
            x.Status == "ACCEPTED" && x.QuoteId == snapshot.QuoteId && x.QuoteOptionId == snapshot.AcceptedOptionId &&
            x.SnapshotVersion > 0 && x.SnapshotVersion <= snapshot.CommercialRevision, ct)) return false;
        if (await db.PricingReviewRequests.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id &&
                x.Status != "RESOLVED_NO_PRICE_CHANGE" && x.Status != "RESOLVED_MODIFIED", ct) ||
            await db.CommercialAlerts.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id && x.Status != "RESOLVED", ct) ||
            await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id &&
                (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct)) return false;
        var proposals = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, proposals);
        if (!comparison.HasSnapshot) return false;
        var checks = await db.Set<OperationsCostCheck>().AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision).ToArrayAsync(ct);
        comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
        if (!comparison.Differences.Any()) return true;
        var pending = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
        if (!pending.Differences.Any()) return true;
        if (await db.CaseAuditEntries.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id &&
            x.ActionCode == OperationsDiscrepancyDecisions.AuthorizationAction, ct)) return false;
        return await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id &&
            x.CommercialRevision == snapshot.CommercialRevision && x.Fingerprint == comparison.Fingerprint &&
            x.Status == "RESOLVED_NO_PRICE_CHANGE", ct);
    }
}
