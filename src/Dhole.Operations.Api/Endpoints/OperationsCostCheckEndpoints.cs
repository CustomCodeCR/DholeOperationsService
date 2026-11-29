using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCostCheckEndpoints
{
    public sealed record CheckInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        string Status, decimal? ActualAmount, string? Reason);

    private static bool HasRead(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "operations.cost.read");
    private static bool HasWrite(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "operations.cost.validate");

    internal static async Task<bool> Unambiguous(OperationsDbContext db, OperationsCase operation,
        OperationsAcceptedQuoteSnapshot snapshot, CancellationToken ct) =>
        operation.SourceQuoteId == snapshot.QuoteId && operation.SourceQuoteOptionId == snapshot.AcceptedOptionId &&
        !operation.ModalityCode.Equals("MULTIMODAL", StringComparison.OrdinalIgnoreCase) &&
        OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra) &&
        !await db.Cases.AsNoTracking().AnyAsync(c => c.Id != operation.Id &&
            (c.SourceQuoteId == snapshot.QuoteId || c.SourceQuoteOptionId == snapshot.AcceptedOptionId), ct) &&
        !await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l => l.CaseId != operation.Id &&
            (l.QuoteId == snapshot.QuoteId || l.QuoteOptionId == snapshot.AcceptedOptionId), ct);

    internal static async Task<Dictionary<string, Guid>> EditableAreas(OperationsDbContext db, OperationsCase operation,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>();
        if (!HasWrite(http) || operation.Status is "CANCELLED" or "COMPLETED") return result;
        var country = operation.DestinationCountryCode?.Trim().ToUpperInvariant();
        var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
        var destination = country is "CR" or "PA" or "NI" or "HN" or "SV" or "GT" or "US"
            ? OperationsItineraryPolicy.DestinationDepartment(country) : null;
        var teams = await OperationsCollaborationEndpoints.Permissions(operation.Id, http, access, db, ct);
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == operation.Id &&
            s.Status != "SKIPPED" && s.Status != "COMPLETED").ToArrayAsync(ct);
        foreach (var stage in stages)
        {
            var area = stage.DepartmentCode == "COORDINACION_ORIGEN" ? "ORIGIN" :
                destination is not null && stage.DepartmentCode == destination ? "DESTINATION" : null;
            if (area is null) continue;
            if (area == "DESTINATION" && !admin &&
                !(OperationsCaseAccess.HasScope(http.User, "operations.destination.read") &&
                  (OperationsCaseAccess.HasScope(http.User, "operations.destination.all") ||
                   OperationsCaseAccess.HasScope(http.User, "operations.destination." + country!.ToLowerInvariant())))) continue;
            if (!admin && !teams.Any(t => t.CanManage && t.StageIds.Contains(stage.Id)) &&
                !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) continue;
            // Multiple eligible stages are ambiguous rather than silently choosing one.
            if (stages.Count(s => s.DepartmentCode == stage.DepartmentCode) == 1)
                result[area] = stage.Id;
        }
        return result;
    }

    private static bool ValidLine(OperationsCommercialSnapshotReader.SnapshotCost row) =>
        Guid.TryParse(row.Id, out var id) && id != Guid.Empty && row.CostAmount is >= 0m &&
        row.Quantity is > 0m && !string.IsNullOrWhiteSpace(row.CurrencyCode) &&
        !string.IsNullOrWhiteSpace(row.ChargeBasis);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{id:guid}/commercial/cost-checks", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!HasRead(http) || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(s => s.CaseId == id)
                .OrderByDescending(s => s.CommercialRevision).FirstOrDefaultAsync(ct);
            if (snapshot is null) return Results.Ok(new { caseId = id, state = "NO_SNAPSHOT", items = Array.Empty<object>() });
            var eligible = await Unambiguous(db, operation, snapshot, ct);
            var allCosts = eligible && await access.CanValidateAllCostsAsync(id, http.User, ct);
            var areas = eligible && !allCosts ? await EditableAreas(db, operation, http, access, ct) : new Dictionary<string, Guid>();
            var checks = await db.Set<OperationsCostCheck>().AsNoTracking().Where(x => x.CaseId == id &&
                x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision).ToDictionaryAsync(x => x.LineId, ct);
            var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false);
            var items = lines.GroupBy(x => x.Id).Where(g => g.Count() == 1).Select(g => g.Single()).Select(row =>
            {
                checks.TryGetValue(row.Id, out var check);
                var area = OperationsCostOwnership.Area(row.CostDetailType);
                return new { lineId = row.Id, area, canValidate = ValidLine(row) && (allCosts || (area is not null && areas.ContainsKey(area))),
                    status = check?.Status ?? "PENDING", actualAmount = check?.ActualAmount,
                    difference = check?.Difference, reason = check?.Reason, checkedAtUtc = check?.CheckedAtUtc };
            }).ToArray();
            return Results.Ok(new { caseId = id, snapshotId = snapshot.Id, snapshot.CommercialRevision,
                state = eligible ? "AVAILABLE" : "ALLOCATION_REVIEW_REQUIRED", items });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/{lineId:guid}", async (Guid id, Guid lineId,
            CheckInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(s => s.CaseId == id)
                .OrderByDescending(s => s.CommercialRevision).FirstOrDefaultAsync(ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision ||
                !await Unambiguous(db, operation, snapshot, ct))
                return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
            var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .Where(row => Guid.TryParse(row.Id, out var parsed) && parsed == lineId).ToArray();
            if (lines.Length != 1 || !ValidLine(lines[0])) return Results.BadRequest(new { code = "OPERATIONS_COST_LINE_INVALID" });
            var row = lines[0];
            var area = OperationsCostOwnership.Area(row.CostDetailType);
            var allCosts = await access.CanValidateAllCostsAsync(id, http.User, ct);
            Guid? stageId = null;
            if (!allCosts)
            {
                var areas = await EditableAreas(db, operation, http, access, ct);
                if (area is null || !areas.TryGetValue(area, out var assignedStageId)) return Results.Forbid();
                stageId = assignedStageId;
            }
            if (input.Status is not ("MATCH" or "CHANGED")) return Results.BadRequest(new { code = "OPERATIONS_COST_STATUS_INVALID" });
            var amount = input.Status == "MATCH" ? row.CostAmount : input.ActualAmount;
            var baseline = new OperationsCostReconciliation.Baseline(row.CostAmount, row.CurrencyCode, row.ChargeBasis, row.Quantity);
            var request = new OperationsCostReconciliation.Input(input.Status, amount, row.CurrencyCode, row.ChargeBasis, row.Quantity, input.Reason);
            if (!OperationsCostReconciliation.TryEvaluate(baseline, request, out var evaluated, out var error) || evaluated is null)
                return Results.BadRequest(new { code = error });
            var reason = input.Status == "CHANGED" ? input.Reason?.Trim() : null;
            var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.SnapshotId == snapshot.Id &&
                x.CommercialRevision == snapshot.CommercialRevision && x.LineId == row.Id, ct);
            if (check is not null && check.Status == evaluated.Status && check.ActualAmount == evaluated.ActualAmount && check.Reason == reason)
                return Results.Ok(new { operation.Version, duplicate = true });
            if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            var before = check is null ? null : new { check.Status, check.ActualAmount, check.Difference, check.Reason };
            if (check is null)
            {
                check = new OperationsCostCheck { CaseId = id, SnapshotId = snapshot.Id,
                    CommercialRevision = snapshot.CommercialRevision, LineId = row.Id };
                db.Set<OperationsCostCheck>().Add(check);
            }
            check.StageId = stageId; check.Status = evaluated.Status; check.CurrencyCode = row.CurrencyCode!;
            check.QuotedAmount = row.CostAmount!.Value; check.ActualAmount = evaluated.ActualAmount!.Value;
            check.Difference = evaluated.Difference!.Value; check.Reason = reason;
            check.CheckedBy = actor.Value; check.CheckedAtUtc = DateTimeOffset.UtcNow;
            operation.Version++; operation.UpdatedAtUtc = check.CheckedAtUtc;
            OperationsAuditWriter.Case(db, id, stageId, actor.Value, "operations.cost.checked", before,
                new { snapshotId = snapshot.Id, snapshot.CommercialRevision, area, caseWideLeadership = allCosts, check.LineId, check.Status, check.CurrencyCode,
                    check.QuotedAmount, check.ActualAmount, check.Difference, check.Reason });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Results.Conflict(new { code = "OPERATIONS_COST_CONCURRENT_UPDATE" }); }
            return Results.Ok(new { operation.Version, duplicate = false });
        });
    }
}
