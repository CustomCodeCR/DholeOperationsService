using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

public static class OperationsTransitCommercialGate
{
    public const string CommercialPending = "OPERATIONS_COMMERCIAL_REVIEW_REQUIRED";
    public const string CostsPending = "OPERATIONS_STAGE_COSTS_PENDING";
    public const string CostAssignmentRequired = "OPERATIONS_COST_ASSIGNMENT_REQUIRED";

    public sealed record Boundary(Guid? StageId = null, Guid? SegmentId = null, bool AllCosts = false, bool LegacyDirect = false);

    public static async Task<bool> CanTransferAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct) =>
        await BlockerAsync(db, operation, new(), ct) is null;

    public static async Task<bool> IsReadyAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct) =>
        operation.SourceQuoteId.HasValue && await EvaluateAsync(db, operation, new(), true, ct) is null;

    public static Task<string?> BlockerAsync(OperationsDbContext db, OperationsCase operation, Boundary boundary,
        CancellationToken ct, bool closing = false) =>
        EvaluateAsync(db, operation, boundary, closing || db.BlockOperationalTransferForCommercialReview, ct);

    public static bool IsDue(OperationsCostResponsibility.Stage stage, long through, bool allCosts) =>
        allCosts || stage.Order <= through;

    private static async Task<string?> EvaluateAsync(OperationsDbContext db, OperationsCase operation, Boundary boundary,
        bool checkCommercial, CancellationToken ct)
    {
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null || snapshot.CommercialRevision < 1)
        {
            if (!checkCommercial) return null;
            var unquoted = operation.SourceQuoteId is null && operation.SourceQuoteOptionId is null &&
                !await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == operation.Id && l.IsPrimary &&
                    (l.Status == "ACCEPTED" || l.Status == "LINKED"), ct);
            var manual = operation.ApertureType == "MANUAL" &&
                await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "APERTURAS" &&
                    (s.Status == "COMPLETED" || s.Status == "SKIPPED"), ct);
            return unquoted && (manual || boundary.LegacyDirect) && !await HasLegacyReviewAsync(db, operation.Id, ct) &&
                !await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == operation.Id &&
                    (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct) ? null : CommercialPending;
        }
        if (checkCommercial && !await db.CaseQuoteLinks.AsNoTracking().AnyAsync(x => x.CaseId == operation.Id &&
            x.IsPrimary && x.Status == "ACCEPTED" && x.QuoteId == snapshot.QuoteId &&
            x.QuoteOptionId == snapshot.AcceptedOptionId && x.SnapshotVersion > 0 &&
            x.SnapshotVersion <= snapshot.CommercialRevision, ct)) return CommercialPending;

        var route = await OperationsCostResponsibility.LoadAsync(db, operation, ct);
        var candidates = route.Stages.Where(s => boundary.StageId is Guid id ? s.Id == id : s.Kind == "ORIGIN");
        if (boundary.SegmentId is Guid segment && candidates.Any(s => s.SegmentId == segment))
            candidates = candidates.Where(s => s.SegmentId == segment);
        var through = candidates.Select(s => s.Order).DefaultIfEmpty(0).Max();
        var due = route.Stages.Where(s => IsDue(s, through, boundary.AllCosts)).ToArray();
        var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
        if (boundary.AllCosts && allocation.HasMissingAssignments) return CostAssignmentRequired;
        var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
            .Where(x => (allocation.HasMissingAssignments || allocation.Includes(x.Id)) && OperationsCostResponsibility.ValidLine(x))
            .ToLookup(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var assignments = lines.Where(x => x.Count() == 1)
            .ToDictionary(x => x.Key, x => OperationsCostResponsibility.Resolve(x.Single(), route.Stages, route.Segments),
                StringComparer.OrdinalIgnoreCase);
        var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToArrayAsync(ct);
        var checksById = checks.ToLookup(x => x.LineId, StringComparer.OrdinalIgnoreCase);
        var proposals = checkCommercial ? await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct) : [];
        var comparison = checkCommercial ? OperationsQuoteComparison.Compare(operation, snapshot, proposals) :
            OperationsQuoteComparison.BuildResult(snapshot, []);
        if (!comparison.HasSnapshot) return CommercialPending;
        comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
        var pending = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
        var settled = pending.Rows.Where(r => r.Status is "MATCH" or "AUTHORIZED")
            .Select(r => r.Field).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Legacy decisions predate per-field receipts. Reuse only an exact confirmed comparison.
        var historicalAuthorization = checkCommercial && pending.Differences.Any() &&
            await IsHistoricalAuthorizationAsync(db, snapshot, comparison.Fingerprint, ct);
        if (historicalAuthorization) settled.UnionWith(comparison.Differences.Select(x => x.Field));

        bool CostDue(string lineId)
        {
            if (assignments.TryGetValue(lineId, out var assignment) && assignment is not null)
                return IsDue(assignment.Stage, through, boundary.AllCosts);
            var check = checksById[lineId].FirstOrDefault();
            return boundary.AllCosts || (check?.StageId is Guid stage ? due.Any(s => s.Id == stage) :
                check?.ExtraArea is string area ? due.Any(s => s.Kind == area) :
                lineId == OperationsCostRevisionReference.UnquotedPickupLine);
        }
        if (assignments.Any(x => x.Value is not null && CostDue(x.Key) && !settled.Contains("cost:" + x.Key)))
            return CostsPending;
        if (checks.Any(x => x.Status == "ADDITIONAL" && CostDue(x.LineId) && !settled.Contains("cost:" + x.LineId)))
            return CostsPending;
        // Explicitly scoped operational lines must be traceable before Finance.
        if (boundary.AllCosts && lines.Any(x => x.Any(line => line.ServiceId.HasValue || line.LocationId.HasValue ||
            line.FromLocationId.HasValue || line.ToLocationId.HasValue || !string.IsNullOrWhiteSpace(line.PortRole) ||
            line.CostDetailType is "Freight" or "OriginCharge" or "DestinationCharge" or "InlandTransport" or "AgentCharge") &&
            assignments.GetValueOrDefault(x.Key)?.Stage.TeamId is null && !settled.Contains("cost:" + x.Key)))
            return CostAssignmentRequired;
        if (!checkCommercial) return null;

        if (await HasLegacyReviewAsync(db, operation.Id, ct)) return CommercialPending;
        var reviews = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING")).Select(x => x.DifferencesJson).ToArrayAsync(ct);
        bool FieldDue(string field) => field.StartsWith("cost:", StringComparison.Ordinal) ? CostDue(field[5..]) :
            field != "destinationAddress" || boundary.AllCosts;
        if (reviews.Any(json => boundary.AllCosts || (JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(json) ?? [])
            .Any(row => FieldDue(row.Field) && !settled.Contains(row.Field)))) return CommercialPending;
        if (!pending.Differences.Any(row => FieldDue(row.Field))) return null;
        return historicalAuthorization ? null : CommercialPending;
    }

    private static async Task<bool> IsHistoricalAuthorizationAsync(OperationsDbContext db,
        OperationsAcceptedQuoteSnapshot snapshot, string fingerprint, CancellationToken ct) =>
        await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.CaseId == snapshot.CaseId &&
            x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
            x.CommercialRevision == snapshot.CommercialRevision && x.Fingerprint == fingerprint &&
            x.Status == "RESOLVED_NO_PRICE_CHANGE", ct) &&
        !await db.CaseAuditEntries.AsNoTracking().AnyAsync(x => x.CaseId == snapshot.CaseId &&
            x.ActionCode == OperationsDiscrepancyDecisions.AuthorizationAction, ct);

    public static async Task<bool> HasLegacyReviewAsync(OperationsDbContext db, Guid caseId, CancellationToken ct) =>
        await db.PricingReviewRequests.AsNoTracking().AnyAsync(x => x.CaseId == caseId &&
            x.Status != "RESOLVED_NO_PRICE_CHANGE" && x.Status != "RESOLVED_MODIFIED" && x.Status != "SUPERSEDED", ct) ||
        await db.CommercialAlerts.AsNoTracking().AnyAsync(x => x.CaseId == caseId && x.Status != "RESOLVED", ct);
}
