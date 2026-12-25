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
    public sealed record AdditionalCostInput(string Description, string SupplierName, string Area,
        string ChargeBasis, decimal Quantity, decimal UnitCost, string CurrencyCode, Guid? SourceCostId = null, string? CostDetailType = null);
    public sealed record CheckInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        string Status, decimal? ActualAmount, string? Reason, AdditionalCostInput? Additional = null);

    public sealed record PickupCostInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        decimal Amount, string CurrencyCode, string Reason);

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
        var routing = await db.RoutingExecutionStages.AsNoTracking().SingleOrDefaultAsync(s =>
            s.CaseId == operation.Id && (s.Status == "READY" || s.Status == "IN_PROGRESS"), ct);
        if (routing is not null)
        {
            if (!await access.CanAccessRoutingStageAsync(routing, http.User, true, ct)) return result;
            var area = routing.Kind switch
            {
                "ORIGIN" => "ORIGIN",
                "TRANSIT" or "REGIONAL" => "TRANSIT",
                "DESTINATION" => "DESTINATION",
                _ => null
            };
            if (area is not null) result[area] = routing.Id;
            return result;
        }
        foreach (var stage in stages)
        {
            var area = stage.DepartmentCode == "COORDINACION_ORIGEN" ? "ORIGIN" :
                stage.DepartmentCode == "TRANSITO" && stage.Status is ("READY" or "IN_PROGRESS") ? "TRANSIT" :
                destination is not null && stage.DepartmentCode == destination ? "DESTINATION" : null;
            if (area is null) continue;
            if (area == "TRANSIT" && !admin &&
                !(OperationsCaseAccess.HasScope(http.User, "operations.transit.read") &&
                  OperationsCaseAccess.HasScope(http.User, "operations.transit.update"))) continue;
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

    private static bool TryLineStage(OperationsCommercialSnapshotReader.SnapshotCost row, string? area,
        Dictionary<string, Guid> areas, out Guid stageId)
    {
        stageId = Guid.Empty;
        if (area is not null && areas.TryGetValue(area, out stageId)) return true;
        // Only freight may be revalidated in Transit. Origin agent/pickup costs
        // and destination services retain their existing ownership.
        return row.CostDetailType?.Trim().ToUpperInvariant() is ("FREIGHT" or "FLETE") &&
            areas.TryGetValue("TRANSIT", out stageId);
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
                return new { lineId = row.Id, area, canValidate = ValidLine(row) && (allCosts || TryLineStage(row, area, areas, out _)),
                    status = check?.Status ?? "PENDING", actualAmount = check?.ActualAmount,
                    difference = check?.Difference, reason = check?.Reason, checkedAtUtc = check?.CheckedAtUtc };
            }).ToArray();
            checks.TryGetValue(OperationsCostRevisionReference.UnquotedPickupLine, out var pickup);
            var canAddPickup = eligible && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED") &&
                OperationsCostRevisionReference.RequiresPickup(operation) && !lines.Any(OperationsCostRevisionReference.IsPickup) &&
                (allCosts || areas.ContainsKey("ORIGIN"));
            var additionalAreas = eligible && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED")
                ? (allCosts ? new[] { "ORIGIN", "TRANSIT", "DESTINATION" } : areas.Keys.OrderBy(x => x).ToArray()) : Array.Empty<string>();
            var additionalCosts = checks.Values.Where(x => x.Status == "ADDITIONAL" && x.ExtraDescription != null)
                .OrderBy(x => x.CheckedAtUtc).Select(x => new { lineId = x.LineId, description = x.ExtraDescription,
                    supplierName = x.ExtraSupplierName, area = x.ExtraArea, chargeBasis = x.ExtraChargeBasis,
                    quantity = x.ExtraQuantity, unitCost = x.ExtraUnitCost, amount = x.ActualAmount, x.CurrencyCode,
                    sourceCostId = x.ExtraSourceCostId, costDetailType = x.ExtraCostDetailType,
                    x.Reason, x.CheckedAtUtc, canEdit = x.ExtraArea != null && additionalAreas.Contains(x.ExtraArea) }).ToArray();
            return Results.Ok(new { caseId = id, snapshotId = snapshot.Id, snapshot.CommercialRevision,
                state = eligible ? "AVAILABLE" : "ALLOCATION_REVIEW_REQUIRED", items, canAddPickup, additionalAreas, additionalCosts,
                pickup = pickup is null ? null : new { amount = pickup.ActualAmount, pickup.CurrencyCode, pickup.Reason } });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/pickup", async (Guid id, PickupCostInput input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct))
                return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision ||
                !await Unambiguous(db, operation, snapshot, ct) || operation.Status is "CANCELLED" or "COMPLETED" ||
                !OperationsCostRevisionReference.RequiresPickup(operation) ||
                OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(OperationsCostRevisionReference.IsPickup))
                return Results.Conflict(new { code = "OPERATIONS_PICKUP_COST_NOT_ELIGIBLE" });
            var allCosts = await access.CanValidateAllCostsAsync(id, http.User, ct);
            Guid? stageId = null;
            if (!allCosts)
            {
                var areas = await EditableAreas(db, operation, http, access, ct);
                if (!areas.TryGetValue("ORIGIN", out var origin)) return Results.Forbid();
                stageId = origin;
            }
            var currency = input.CurrencyCode?.Trim().ToUpperInvariant();
            var reason = input.Reason?.Trim();
            if (currency is not { Length: 3 } || !currency.All(c => c is >= 'A' and <= 'Z') ||
                input.Amount <= 0 || input.Amount > 1000000000m || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
                return Results.BadRequest(new { code = "OPERATIONS_PICKUP_COST_INVALID" });
            var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.SnapshotId == snapshot.Id &&
                x.CommercialRevision == snapshot.CommercialRevision && x.LineId == OperationsCostRevisionReference.UnquotedPickupLine, ct);
            if (check is not null && check.ActualAmount == input.Amount && check.CurrencyCode == currency && check.Reason == reason)
                return Results.Ok(new { operation.Version, duplicate = true });
            if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.CaseId == id &&
                x.CommercialRevision == snapshot.CommercialRevision && (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct))
                return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN" });
            if (check is null)
            {
                check = new OperationsCostCheck { CaseId = id, SnapshotId = snapshot.Id, CommercialRevision = snapshot.CommercialRevision,
                    LineId = OperationsCostRevisionReference.UnquotedPickupLine };
                db.Set<OperationsCostCheck>().Add(check);
            }
            check.StageId = stageId; check.Status = "ADDITIONAL"; check.CurrencyCode = currency;
            check.QuotedAmount = 0; check.ActualAmount = input.Amount; check.Difference = input.Amount;
            check.Reason = reason; check.CheckedBy = actor.Value; check.CheckedAtUtc = DateTimeOffset.UtcNow;
            OperationsDiscrepancyDecisions.RecordCostChange(db, check, http.User);
            operation.Version++; operation.UpdatedAtUtc = check.CheckedAtUtc;
            OperationsAuditWriter.Case(db, id, stageId, actor.Value, "operations.pickup-cost.recorded", null,
                new { snapshotId = snapshot.Id, snapshot.CommercialRevision, check.ActualAmount, check.CurrencyCode, check.Reason });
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
            if (input.Status == "ADDITIONAL")
                return await SaveAdditional(id, lineId, input, operation, snapshot, actor.Value, http, access, db, ct);
            if (input.Additional is not null) return Results.BadRequest(new { code = "OPERATIONS_COST_STATUS_INVALID" });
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
                if (!TryLineStage(row, area, areas, out var assignedStageId)) return Results.Forbid();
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
            OperationsDiscrepancyDecisions.RecordCostChange(db, check, http.User);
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

    // An additional line is an independent, idempotent cost-validation command.
    private static async Task<IResult> SaveAdditional(Guid caseId, Guid lineId, CheckInput input,
        OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot, Guid actor, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        var extra = input.Additional;
        if (extra is null || lineId == Guid.Empty || input.ActualAmount is not null ||
            operation.Status is "CANCELLED" or "COMPLETED")
            return Results.BadRequest(new { code = "OPERATIONS_ADDITIONAL_COST_INVALID" });
        var description = extra.Description?.Trim();
        var supplier = extra.SupplierName?.Trim();
        var area = extra.Area?.Trim().ToUpperInvariant();
        var basis = extra.ChargeBasis?.Trim();
        var currency = extra.CurrencyCode?.Trim().ToUpperInvariant();
        var reason = input.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(description) || description.Length > 200 ||
            string.IsNullOrWhiteSpace(supplier) || supplier.Length > 200 ||
            area is not ("ORIGIN" or "TRANSIT" or "DESTINATION") ||
            basis is not ("PerShipment" or "PerContainer" or "PerDocument" or "PerDay" or "PerHour" or "PerUnit" or "PerPackage" or "PerKg" or "PerCbm" or "PerTruck" or "PerTrip" or "PerService" or "PerTeu" or "PerPickup" or "PerChargeableCbm" or "PerCft" or "PerChargeableCft" or "PerLb" or "Per100Kg" or "PerTon" or "PerPallet") ||
            extra.SourceCostId == Guid.Empty ||
            (extra.CostDetailType is not null && extra.CostDetailType is not ("Freight" or "AgentCharge" or "OriginCharge" or "DestinationCharge" or "PortCharge" or "CustomsCharge" or "InlandTransport" or "Documentation" or "Insurance" or "Other")) ||
            currency is not { Length: 3 } || !currency.All(c => c is >= 'A' and <= 'Z') ||
            extra.Quantity <= 0 || extra.Quantity > 1000000000m || extra.UnitCost <= 0 || extra.UnitCost > 1000000000m ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 300)
            return Results.BadRequest(new { code = "OPERATIONS_ADDITIONAL_COST_INVALID" });
        var total = extra.Quantity * extra.UnitCost;
        if (total > 1000000000m || decimal.Round(total, 4) != total)
            return Results.BadRequest(new { code = "OPERATIONS_ADDITIONAL_COST_INVALID" });
        if (OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
            .Any(x => Guid.TryParse(x.Id, out var acceptedId) && acceptedId == lineId))
            return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_ID_COLLISION" });
        var allCosts = await access.CanValidateAllCostsAsync(caseId, http.User, ct);
        Guid? stageId = null;
        if (!allCosts)
        {
            var areas = await EditableAreas(db, operation, http, access, ct);
            if (!areas.TryGetValue(area, out var assignedStage)) return Results.Forbid();
            stageId = assignedStage;
        }
        var key = lineId.ToString("D");
        var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.CaseId == caseId &&
            x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision && x.LineId == key, ct);
        if (check is not null && (check.Status != "ADDITIONAL" || check.ExtraDescription is null || check.ExtraArea != area))
            return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_ID_COLLISION" });
        if (check is not null && (check.ExtraSourceCostId != extra.SourceCostId || check.ExtraCostDetailType != extra.CostDetailType))
            return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_CATALOG_IMMUTABLE" });
        if (check is not null && check.ExtraDescription == description && check.ExtraSupplierName == supplier &&
            check.ExtraChargeBasis == basis && check.ExtraQuantity == extra.Quantity && check.ExtraUnitCost == extra.UnitCost &&
            check.CurrencyCode == currency && check.Reason == reason)
            return Results.Ok(new { operation.Version, duplicate = true });
        if (operation.Version != input.ExpectedVersion)
            return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
        var before = check is null ? null : new { check.ExtraDescription, check.ExtraSupplierName, check.ExtraArea,
            check.ExtraChargeBasis, check.ExtraQuantity, check.ExtraUnitCost, check.CurrencyCode, check.ActualAmount, check.Reason };
        if (check is null)
        {
            check = new OperationsCostCheck { CaseId = caseId, SnapshotId = snapshot.Id,
                CommercialRevision = snapshot.CommercialRevision, LineId = key };
            db.Set<OperationsCostCheck>().Add(check);
        }
        check.StageId = stageId; check.Status = "ADDITIONAL"; check.CurrencyCode = currency;
        check.QuotedAmount = 0; check.ActualAmount = total; check.Difference = total;
        check.ExtraDescription = description; check.ExtraSupplierName = supplier; check.ExtraArea = area;
        check.ExtraChargeBasis = basis; check.ExtraQuantity = extra.Quantity; check.ExtraUnitCost = extra.UnitCost;
        check.ExtraSourceCostId = extra.SourceCostId; check.ExtraCostDetailType = extra.CostDetailType;
        check.Reason = reason; check.CheckedBy = actor; check.CheckedAtUtc = DateTimeOffset.UtcNow;
        OperationsDiscrepancyDecisions.RecordCostChange(db, check, http.User);
        operation.Version++; operation.UpdatedAtUtc = check.CheckedAtUtc;
        OperationsAuditWriter.Case(db, caseId, stageId, actor, "operations.additional-cost.recorded", before,
            new { snapshotId = snapshot.Id, snapshot.CommercialRevision, check.LineId, check.ExtraDescription, check.ExtraSupplierName,
                check.ExtraArea, check.ExtraChargeBasis, check.ExtraQuantity, check.ExtraUnitCost, check.CurrencyCode,
                check.ExtraSourceCostId, check.ExtraCostDetailType,
                check.ActualAmount, check.Reason });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version })));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return Results.Conflict(new { code = "OPERATIONS_COST_CONCURRENT_UPDATE" }); }
        return Results.Ok(new { operation.Version, duplicate = false });
    }
}
