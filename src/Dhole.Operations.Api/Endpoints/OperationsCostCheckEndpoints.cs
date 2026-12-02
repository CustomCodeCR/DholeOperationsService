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

    public sealed record PickupCostInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        decimal Amount, string CurrencyCode, string Reason, bool PendingCost = false,
        Guid? AdditionalId = null, string? Name = null, string? Section = null, string? ChargeBasis = null, Guid? CatalogItemId = null, string? DetailType = null);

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
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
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
                var area = OperationsCostRevisionReference.IsPickup(row) ? "ORIGIN" : OperationsCostOwnership.Area(row.CostDetailType);
                return new { lineId = row.Id, area, canValidate = ValidLine(row) && (allCosts || (area is not null && areas.ContainsKey(area))),
                    status = check?.Status ?? "PENDING", actualAmount = check?.ActualAmount,
                    difference = check?.Difference, reason = check?.Reason, checkedAtUtc = check?.CheckedAtUtc };
            }).ToArray();
            checks.TryGetValue(OperationsCostRevisionReference.UnquotedPickupLine, out var pickup);
            var canAddPickup = eligible && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED") &&
                OperationsCostRevisionReference.RequiresPickup(operation) && !lines.Any(OperationsCostRevisionReference.IsPickup) &&
                (allCosts || areas.ContainsKey("ORIGIN"));
            var additional = OperationsCostRevisionReference.AdditionalKinds.Select(kind =>
            {
                checks.TryGetValue(OperationsCostRevisionReference.AdditionalId(kind), out var check);
                var canEdit = eligible && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED") &&
                    OperationsCostRevisionReference.RequiresAdditional(operation, kind) &&
                    !lines.Any(row => OperationsCostRevisionReference.MatchesAdditional(kind, row)) &&
                    (allCosts || areas.ContainsKey(OperationsCostRevisionReference.AdditionalArea(kind)));
                return new { kind, label = OperationsCostRevisionReference.AdditionalLabel(kind), canEdit,
                    amount = check?.Status == "ADDITIONAL_PENDING" ? (decimal?)null : check?.ActualAmount, currencyCode = check?.Status == "ADDITIONAL_PENDING" ? null : check?.CurrencyCode, reason = check?.Reason, pendingCost = check?.Status == "ADDITIONAL_PENDING" };
            }).Where(row => row.canEdit || row.amount.HasValue || row.pendingCost).ToArray();
            var allowedSections = OperationsCostRevisionReference.ManualSections.Where(section => eligible && HasWrite(http) &&
                operation.Status is not ("CANCELLED" or "COMPLETED") && (allCosts || areas.ContainsKey(OperationsCostRevisionReference.ManualArea(section)))).ToArray();
            var requestedCharges = checks.Values.Where(OperationsCostRevisionReference.IsGenericAdditional).Select(check => new {
                id = check.LineId, name = check.AdditionalName, section = check.AdditionalSection, chargeBasis = check.AdditionalChargeBasis,
                catalogItemId = check.AdditionalCatalogItemId, detailType = check.AdditionalDetailType,
                canEdit = allowedSections.Contains(check.AdditionalSection), pendingCost = check.Status == "ADDITIONAL_PENDING",
                amount = check.Status == "ADDITIONAL_PENDING" ? (decimal?)null : check.ActualAmount,
                currencyCode = check.Status == "ADDITIONAL_PENDING" ? null : check.CurrencyCode, check.Reason
            }).ToArray();
            return Results.Ok(new { caseId = id, snapshotId = snapshot.Id, snapshot.CommercialRevision,
                state = eligible ? "AVAILABLE" : "ALLOCATION_REVIEW_REQUIRED", items, canAddPickup, additional,
                allowedSections, manualChargeBases = OperationsCostRevisionReference.ManualChargeBases, requestedCharges,
                pickup = pickup is null || pickup.Status != "ADDITIONAL" ? null : new { amount = pickup.ActualAmount, pickup.CurrencyCode, pickup.Reason } });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/pickup", async (Guid id, PickupCostInput input, string? kind,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            kind ??= "pickup";
            var generic = kind == "custom";
            var name = input.Name?.Trim();
            var section = input.Section?.Trim();
            var chargeBasis = input.ChargeBasis?.Trim();
            var detailType = input.DetailType?.Trim();
            if (generic ? (input.AdditionalId is null || input.AdditionalId == Guid.Empty ||
                string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl) ||
                !OperationsCostRevisionReference.ManualSections.Contains(section ?? "") ||
                !OperationsCostRevisionReference.ManualChargeBases.Contains(chargeBasis ?? "") ||
                input.CatalogItemId is null || input.CatalogItemId == Guid.Empty ||
                !OperationsCostRevisionReference.CatalogSectionAllowed(detailType ?? "", section ?? "")) :
                !OperationsCostRevisionReference.AdditionalKinds.Contains(kind))
                return Results.BadRequest(new { code = "OPERATIONS_ADDITIONAL_COST_KIND_INVALID" });
            var additionalId = generic ? input.AdditionalId!.Value.ToString("D") : OperationsCostRevisionReference.AdditionalId(kind);
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct))
                return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision ||
                !await Unambiguous(db, operation, snapshot, ct) || operation.Status is "CANCELLED" or "COMPLETED" ||
                (!generic && (!OperationsCostRevisionReference.RequiresAdditional(operation, kind) ||
                OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(row => OperationsCostRevisionReference.MatchesAdditional(kind, row)))))
                return Results.Conflict(new { code = "OPERATIONS_PICKUP_COST_NOT_ELIGIBLE" });
            var allCosts = await access.CanValidateAllCostsAsync(id, http.User, ct);
            Guid? stageId = null;
            if (!allCosts)
            {
                var areas = await EditableAreas(db, operation, http, access, ct);
                if (!areas.TryGetValue(generic ? OperationsCostRevisionReference.ManualArea(section!) : OperationsCostRevisionReference.AdditionalArea(kind), out var origin)) return Results.Forbid();
                stageId = origin;
            }
            var currency = input.PendingCost ? "PENDING" : input.CurrencyCode?.Trim().ToUpperInvariant();
            var reason = input.Reason?.Trim();
            var status = input.PendingCost ? "ADDITIONAL_PENDING" : "ADDITIONAL";
            if ((!input.PendingCost && (currency is not { Length: 3 } || !currency.All(c => c is >= 'A' and <= 'Z') ||
                input.Amount <= 0 || input.Amount > 1000000000m)) || (input.PendingCost && input.Amount != 0) ||
                string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
                return Results.BadRequest(new { code = "OPERATIONS_PICKUP_COST_INVALID" });
            var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.SnapshotId == snapshot.Id &&
                x.CommercialRevision == snapshot.CommercialRevision && x.LineId == additionalId, ct);
            if (generic)
            {
                // Never reinterpret an accepted line or transfer an existing charge to another department.
                if (check is not null && (!OperationsCostRevisionReference.IsGenericAdditional(check) || check.AdditionalSection != section))
                    return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_ID_CONFLICT" });
                if (OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(row =>
                    row.Id == additionalId || (string.Equals(row.Description?.Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                    row.CostDetailType == detailType &&
                    row.ChargeBasis == chargeBasis)))
                    return Results.Conflict(new { code = "OPERATIONS_EXISTING_COST_USE_VALIDATION" });
            }
            if (check is not null && check.Status == status && check.ActualAmount == input.Amount && check.CurrencyCode == currency && check.Reason == reason &&
                (!generic || (check.AdditionalName == name && check.AdditionalChargeBasis == chargeBasis &&
                    check.AdditionalCatalogItemId == input.CatalogItemId && check.AdditionalDetailType == detailType)))
                return Results.Ok(new { operation.Version, duplicate = true });
            if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (check is null)
            {
                check = new OperationsCostCheck { CaseId = id, SnapshotId = snapshot.Id, CommercialRevision = snapshot.CommercialRevision,
                    LineId = additionalId };
                db.Set<OperationsCostCheck>().Add(check);
            }
            if (generic) { check.AdditionalName = name; check.AdditionalSection = section; check.AdditionalChargeBasis = chargeBasis;
                check.AdditionalCatalogItemId = input.CatalogItemId; check.AdditionalDetailType = detailType; }
            check.StageId = stageId; check.Status = status; check.CurrencyCode = currency!;
            check.QuotedAmount = 0; check.ActualAmount = input.Amount; check.Difference = input.Amount;
            check.Reason = reason; check.CheckedBy = actor.Value; check.CheckedAtUtc = DateTimeOffset.UtcNow;
            operation.Version++; operation.UpdatedAtUtc = check.CheckedAtUtc;
            OperationsAuditWriter.Case(db, id, stageId, actor.Value, "operations.additional-cost.recorded", null,
                new { snapshotId = snapshot.Id, snapshot.CommercialRevision, kind, check.LineId, check.AdditionalName, check.AdditionalSection, check.AdditionalChargeBasis, check.AdditionalCatalogItemId, check.AdditionalDetailType, check.ActualAmount, check.CurrencyCode, check.Reason });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Results.Conflict(new { code = "OPERATIONS_COST_CONCURRENT_UPDATE" }); }
            return Results.Ok(new { operation.Version, duplicate = false });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/{lineId:guid}", async (Guid id, Guid lineId,
            CheckInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision ||
                !await Unambiguous(db, operation, snapshot, ct))
                return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
            var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .Where(row => Guid.TryParse(row.Id, out var parsed) && parsed == lineId).ToArray();
            if (lines.Length != 1 || !ValidLine(lines[0])) return Results.BadRequest(new { code = "OPERATIONS_COST_LINE_INVALID" });
            var row = lines[0];
            var area = OperationsCostRevisionReference.IsPickup(row) ? "ORIGIN" : OperationsCostOwnership.Area(row.CostDetailType);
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
