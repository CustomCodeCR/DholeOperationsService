using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCostCheckEndpoints
{
    private const string CheckedAction = "operations.cost.checked";
    private sealed record CheckedLine(Guid SnapshotId, int CommercialRevision, string LineId, string Status, decimal ActualAmount, string? ActorName);

    public sealed record AdditionalCostInput(string Description, string SupplierName, string Area,
        string ChargeBasis, decimal Quantity, decimal UnitCost, string CurrencyCode, Guid? SourceCostId = null, string? CostDetailType = null);
    public sealed record CheckInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        string Status, decimal? ActualAmount, string? Reason, AdditionalCostInput? Additional = null, string? SupplierName = null, string? RequestedCurrency = null);

    public sealed record PickupCostInput(long ExpectedVersion, Guid SnapshotId, int CommercialRevision,
        decimal Amount, string CurrencyCode, string Reason);

    private static bool HasRead(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "operations.cost.read");
    private static bool HasWrite(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "operations.cost.validate");

    internal static async Task<Dictionary<string, Guid>> EditableAreas(OperationsDbContext db, OperationsCase operation,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
        => AreasFor((await OperationsCostAccess.LoadAsync(db, operation, http, access, ct)).Stages);

    private static Dictionary<string, Guid> AreasFor(IEnumerable<OperationsCostResponsibility.Stage> stages) =>
        stages.Where(x => x.Active && x.CanValidate && x.Kind != "HUB")
            .GroupBy(x => x.Kind == "REGIONAL" ? "TRANSIT" : x.Kind)
            .Select(group => (Area: group.Key, Stages: group.Select(s => s.Id).Distinct().ToArray()))
            .Where(x => x.Stages.Length == 1).ToDictionary(x => x.Area, x => x.Stages[0]);

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{id:guid}/commercial/cost-checks", async (Guid id, string? lineIds, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!HasRead(http) || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null) return Results.Ok(new { caseId = id, version = operation.Version, state = "NO_SNAPSHOT", items = Array.Empty<object>() });
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            var canAssign = allocation.UnassignedLineIds is { Length: > 0 } &&
                await access.CanValidateAllCostsAsync(id, http.User, ct);
            var route = await OperationsCostAccess.LoadAsync(db, operation, http, access, ct);
            var areas = allocation.WholeQuote ? AreasFor(route.Stages) : new Dictionary<string, Guid>();
            var selected = lineIds?.Split(',').ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (selected is not null && (selected.Count > 100 || selected.Any(key => !Guid.TryParse(key, out _))))
                return Results.BadRequest(new { code = "OPERATIONS_COST_LINE_INVALID" });
            var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToDictionaryAsync(x => x.LineId, ct);
            var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false);
            var reviews = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == id &&
                x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                (x.CommercialRevision == snapshot.CommercialRevision || x.ReconciledRevision == snapshot.CommercialRevision))
                .OrderByDescending(x => x.RequestedAtUtc).ToArrayAsync(ct);
            var checkedHistory = await db.CaseAuditEntries.AsNoTracking().Where(x => x.CaseId == id &&
                x.ActionCode == CheckedAction && x.AfterJson != null).OrderByDescending(x => x.OccurredAtUtc)
                .Select(x => x.AfterJson!).ToArrayAsync(ct);
            var checkedLines = checkedHistory.Select(x => JsonSerializer.Deserialize<CheckedLine>(x,
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!).Where(x =>
                    x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision).ToLookup(x => x.LineId);
            var updated = await db.CaseAuditEntries.AsNoTracking().Where(x => x.CaseId == id &&
                x.ActionCode == OperationsCostRevisionReference.UpdatedLineAction && x.AfterJson != null)
                .Select(x => x.AfterJson!).ToArrayAsync(ct);
            var updatedLines = updated.Select(x => JsonSerializer.Deserialize<OperationsCostRevisionReference.UpdatedLine>(x)!)
                .Where(x => x.CommercialRevision == snapshot.CommercialRevision).Select(x => x.LineId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var comparison = OperationsQuoteComparison.WithCostChecks(
                OperationsQuoteComparison.BuildResult(snapshot, []), snapshot, checks.Values.ToArray());
            var approved = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
            var authorized = approved.Rows.Where(x => x.Status == "AUTHORIZED").Select(x => x.Field).ToHashSet();
            var corrections = new Dictionary<Guid, OperationsReviewCorrections.Decision?>();
            foreach (var review in reviews.Where(x => x.Status == "REVIEWING"))
                corrections[review.Id] = await OperationsReviewCorrections.PendingAsync(db, review, ct);
            var evidence = reviews.Select(x => (Review: x, Rows: ReadEvidence(x))).ToArray();
            var items = lines.GroupBy(x => x.Id).Where(g => g.Count() == 1).Select(g => g.Single())
                .Where(row => selected == null || selected.Contains(row.Id)).Select(row =>
            {
                checks.TryGetValue(row.Id, out var check);
                var assignment = OperationsCostResponsibility.Resolve(row, route.Stages, route.Segments, out var ambiguous);
                var stage = assignment?.Stage;
                var review = check is null ? null : evidence.FirstOrDefault(x => x.Rows.Any(r =>
                    r.Field == "cost:" + row.Id && r.CostValue is { } value &&
                    check.Status == "CHANGED" && value.Quoted == check.QuotedAmount && value.Actual == check.ActualAmount)).Review;
                var acceptedDifference = authorized.Contains("cost:" + row.Id);
                var state = check?.Status switch
                {
                    "MATCH" => updatedLines.Contains(row.Id) ? "UPDATED" : "MATCH",
                    "CHANGED" when acceptedDifference => "MATCH",
                    "CHANGED" when review?.Status == "REVIEWING" => "IN_REVIEW",
                    "CHANGED" when review?.Status == "PENDING_PRICING" => "SENT_TO_PRICING",
                    "CHANGED" => "CHANGED",
                    _ => "PENDING"
                };
                var history = checkedLines[row.Id];
                var confirmed = check?.Status == "MATCH" || acceptedDifference ? check?.ActualAmount :
                    history.FirstOrDefault(x => x.Status == "MATCH")?.ActualAmount;
                var allocated = allocation.Includes(row.Id);
                return new { lineId = row.Id, allocated, canAssign = canAssign && allocation.CanAssign(row.Id) &&
                    OperationsCostResponsibility.ValidLine(row), area = OperationsCostResponsibility.Area(row), ambiguous, stageKind = stage?.Kind, stageId = stage?.Id, country = stage?.Country,
                    teamId = stage?.TeamId, team = stage?.Team, segmentId = assignment?.SegmentId, segment = assignment?.Segment,
                    serviceId = assignment?.ServiceId, service = assignment?.Service ?? row.ServiceName ?? row.CostDetailType,
                    canValidate = allocated && OperationsCostResponsibility.ValidLine(row) && stage?.CanValidate == true &&
                        (state is not ("IN_REVIEW" or "SENT_TO_PRICING") ||
                         review is not null && OperationsReviewCorrections.CanCorrectCost(corrections.GetValueOrDefault(review.Id), row.Id)),
                    status = state, actualAmount = check?.ActualAmount,
                    confirmedAmount = confirmed,
                    requestedAmount = check?.Status == "CHANGED" ? check.ActualAmount : (decimal?)null,
                    difference = SameCurrency(check?.CurrencyCode, row.CurrencyCode) ? check?.Difference : null,
                    requestedCurrency = check?.Status == "CHANGED" ? check.CurrencyCode : null,
                    reason = check?.Reason, supplierName = check?.ExtraSupplierName,
                    checkedBy = check?.CheckedBy, checkedAtUtc = check?.CheckedAtUtc,
                    actorName = history.FirstOrDefault()?.ActorName };
            }).ToArray();
            checks.TryGetValue(OperationsCostRevisionReference.UnquotedPickupLine, out var pickup);
            var canAddPickup = allocation.WholeQuote && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED") &&
                OperationsCostRevisionReference.RequiresPickup(operation) && !lines.Any(OperationsCostRevisionReference.IsPickup) &&
                areas.ContainsKey("ORIGIN");
            var additionalAreas = allocation.WholeQuote && HasWrite(http) && operation.Status is not ("CANCELLED" or "COMPLETED")
                ? areas.Keys.OrderBy(x => x).ToArray() : Array.Empty<string>();
            var additionalCosts = checks.Values.Where(x => x.Status == "ADDITIONAL" && x.ExtraDescription != null &&
                (selected == null || selected.Contains(x.LineId)))
                .OrderBy(x => x.CheckedAtUtc).Select(x => new { lineId = x.LineId, description = x.ExtraDescription,
                    supplierName = x.ExtraSupplierName, area = x.ExtraArea, chargeBasis = x.ExtraChargeBasis,
                    quantity = x.ExtraQuantity, unitCost = x.ExtraUnitCost, amount = x.ActualAmount, x.CurrencyCode,
                    sourceCostId = x.ExtraSourceCostId, costDetailType = x.ExtraCostDetailType,
                    x.Reason, x.CheckedAtUtc, canEdit = x.ExtraArea != null && areas.TryGetValue(x.ExtraArea, out var owner) &&
                        (!x.StageId.HasValue || x.StageId == owner) }).ToArray();
            return Results.Ok(new { caseId = id, operation.Version, snapshotId = snapshot.Id, snapshot.CommercialRevision,
                state = !allocation.HasMissingAssignments || allocation.LineIds.Length > 0 ? "AVAILABLE" : "ALLOCATION_REVIEW_REQUIRED", items, canAddPickup, additionalAreas, additionalCosts,
                pickup = pickup is null ? null : new { amount = pickup.ActualAmount, pickup.CurrencyCode, pickup.Reason } });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/pickup", async (Guid id, PickupCostInput input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct))
                return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision ||
                !(await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct)).WholeQuote || operation.Status is "CANCELLED" or "COMPLETED" ||
                !OperationsCostRevisionReference.RequiresPickup(operation) ||
                OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false).Any(OperationsCostRevisionReference.IsPickup))
                return Results.Conflict(new { code = "OPERATIONS_PICKUP_COST_NOT_ELIGIBLE" });
            var areas = await EditableAreas(db, operation, http, access, ct);
            if (!areas.TryGetValue("ORIGIN", out var stageId)) return Results.Forbid();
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
            var auditStage = await db.CaseStages.AnyAsync(s => s.Id == stageId && s.CaseId == id, ct) ? stageId : (Guid?)null;
            OperationsAuditWriter.Case(db, id, auditStage, actor.Value, "operations.pickup-cost.recorded", null,
                new { snapshotId = snapshot.Id, snapshot.CommercialRevision, check.ActualAmount, check.CurrencyCode, check.Reason });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, costOnly = true })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException) { return Results.Conflict(new { code = "OPERATIONS_COST_CONCURRENT_UPDATE" }); }
            await tx.CommitAsync(ct);
            return Results.Ok(new { operation.Version, duplicate = false });
        });

        api.MapPut("/cases/{id:guid}/commercial/cost-checks/{lineId:guid}", async (Guid id, Guid lineId,
            CheckInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !HasRead(http) || !HasWrite(http) || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var caseLock = "operations-quote-discrepancy:" + id.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseLock}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null || snapshot.Id != input.SnapshotId || snapshot.CommercialRevision != input.CommercialRevision)
                return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            if (input.Status == "ADDITIONAL")
            {
                if (!allocation.WholeQuote) return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
                if (input.SupplierName is not null) return Results.BadRequest(new { code = "OPERATIONS_ADDITIONAL_COST_INVALID" });
                var result = await SaveAdditional(id, lineId, input, operation, snapshot, actor.Value, http, access, db, ct);
                if (result is IStatusCodeHttpResult { StatusCode: 200 }) await tx.CommitAsync(ct);
                return result;
            }
            if (input.Additional is not null) return Results.BadRequest(new { code = "OPERATIONS_COST_STATUS_INVALID" });
            var lines = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .Where(row => Guid.TryParse(row.Id, out var parsed) && parsed == lineId).ToArray();
            if (lines.Length != 1 || !OperationsCostResponsibility.ValidLine(lines[0])) return Results.BadRequest(new { code = "OPERATIONS_COST_LINE_INVALID" });
            var row = lines[0];
            if (input.Status == "ASSIGN_IDTRA")
            {
                if (!await access.CanValidateAllCostsAsync(id, http.User, ct)) return Results.Forbid();
                var assignmentReason = input.Reason?.Trim();
                if (string.IsNullOrWhiteSpace(assignmentReason) || assignmentReason.Length > 2000 ||
                    input.ActualAmount is not null || input.RequestedCurrency is not null || input.SupplierName is not null)
                    return Results.BadRequest(new { code = "OPERATIONS_COST_ASSIGNMENT_REASON_REQUIRED" });
                var ownershipKey = $"operations-cost:{snapshot.AcceptedOptionId:N}:{lineId:N}";
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({ownershipKey}, 0));", ct);
                allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
                if (allocation.Includes(row.Id)) return Results.Ok(new { operation.Version, duplicate = true });
                if (!allocation.CanAssign(row.Id)) return Results.Conflict(new { code = "OPERATIONS_COST_ALREADY_ASSIGNED" });
                if (operation.Version != input.ExpectedVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var normalized = lineId.ToString("D");
                if (await db.Set<OperationsCostCheck>().AnyAsync(check => check.CaseId != id &&
                    check.LineId.ToLower() == normalized && db.AcceptedQuoteSnapshots.Any(source => source.Id == check.SnapshotId &&
                        source.QuoteId == snapshot.QuoteId && source.AcceptedOptionId == snapshot.AcceptedOptionId), ct))
                    return Results.Conflict(new { code = "OPERATIONS_COST_ALREADY_ASSIGNED" });
                OperationsAuditWriter.Case(db, id, null, actor.Value, OperationsCostRevisionReference.AllocationAction, null,
                    new OperationsCostRevisionReference.AssignedLine(snapshot.QuoteId, snapshot.AcceptedOptionId, lineId, assignmentReason));
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version, costOnly = true })));
                var relatedCases = await db.Cases.AsNoTracking().Where(c => c.Id != id &&
                    c.CompanyId == operation.CompanyId && c.AccountId == operation.AccountId &&
                    c.SourceQuoteId == snapshot.QuoteId && c.SourceQuoteOptionId == snapshot.AcceptedOptionId)
                    .Select(c => c.Id).ToArrayAsync(ct);
                foreach (var relatedCase in relatedCases)
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                        JsonSerializer.Serialize(new { caseId = relatedCase, costOnly = true })));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Ok(new { operation.Version, duplicate = false });
            }
            if (!allocation.Includes(row.Id)) return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
            var route = await OperationsCostAccess.LoadAsync(db, operation, http, access, ct);
            var assignment = OperationsCostResponsibility.Resolve(row, route.Stages, route.Segments);
            if (assignment is null || !assignment.Stage.CanValidate) return Results.Forbid();
            var stageId = assignment.Stage.Id;
            if (input.Status is not ("MATCH" or "CHANGED")) return Results.BadRequest(new { code = "OPERATIONS_COST_STATUS_INVALID" });
            if (!allocation.WholeQuote)
            {
                var ownershipKey = $"operations-cost:{snapshot.AcceptedOptionId:N}:{lineId:N}";
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({ownershipKey}, 0));", ct);
                var normalized = lineId.ToString("D");
                if (await db.Set<OperationsCostCheck>().AsNoTracking().AnyAsync(check => check.CaseId != id &&
                    check.CommercialRevision == snapshot.CommercialRevision && check.LineId.ToLower() == normalized &&
                    db.AcceptedQuoteSnapshots.Any(source => source.Id == check.SnapshotId && source.QuoteId == snapshot.QuoteId &&
                        source.AcceptedOptionId == snapshot.AcceptedOptionId), ct))
                    return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
            }
            var amount = input.Status == "MATCH" ? row.CostAmount : input.ActualAmount;
            var baseline = new OperationsCostReconciliation.Baseline(row.CostAmount, row.CurrencyCode, row.ChargeBasis, row.Quantity);
            var currency = input.RequestedCurrency?.Trim().ToUpperInvariant() ?? row.CurrencyCode!;
            if (!SameCurrency(currency, row.CurrencyCode))
            {
                if (input.Status != "CHANGED" || currency is not { Length: 3 } || !currency.All(c => c is >= 'A' and <= 'Z'))
                    return Results.BadRequest(new { code = "OPERATIONS_COST_CURRENCY_INVALID" });
                var catalog = http.RequestServices.GetService<OperationsDestinationCatalog>();
                var options = catalog is null ? null :
                    await catalog.OptionsAsync("currency", "", http.Request.Headers.Authorization.ToString(), ct);
                if (options is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                if (!options.Any(option => SameCurrency(option.Label, currency)))
                    return Results.BadRequest(new { code = "OPERATIONS_COST_CURRENCY_INVALID" });
            }
            var request = new OperationsCostReconciliation.Input(input.Status, amount, currency, row.ChargeBasis, row.Quantity, input.Reason);
            if (!OperationsCostReconciliation.TryEvaluate(baseline, request, out var evaluated, out var error) || evaluated is null)
                return Results.BadRequest(new { code = error });
            var reason = input.Status == "CHANGED" ? input.Reason?.Trim() : null;
            var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.SnapshotId == snapshot.Id &&
                x.CommercialRevision == snapshot.CommercialRevision && x.LineId == row.Id, ct);
            // Keep the existing supplier column and preserve values from clients that omit the field.
            var supplier = input.SupplierName?.Trim() ?? check?.ExtraSupplierName;
            if (supplier?.Length > 200) return Results.BadRequest(new { code = "OPERATIONS_COST_SUPPLIER_INVALID" });
            if (supplier == "") supplier = null;
            if (check is not null && check.Status == evaluated.Status && check.ActualAmount == evaluated.ActualAmount &&
                SameCurrency(check.CurrencyCode, currency) && check.Reason == reason && check.ExtraSupplierName == supplier)
                return Results.Ok(new { operation.Version, duplicate = true });
            if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            var activeEvidence = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == id &&
                x.CommercialRevision == snapshot.CommercialRevision && (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))
                .ToArrayAsync(ct);
            foreach (var review in activeEvidence.Where(x => ReadEvidence(x).Any(r => r.Field == "cost:" + row.Id)))
                if (!OperationsReviewCorrections.CanCorrectCost(await OperationsReviewCorrections.PendingAsync(db, review, ct), row.Id))
                    return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN" });
            var before = check is null
                ? new { Status = "PENDING", ActualAmount = row.CostAmount, Difference = (decimal?)null, Reason = (string?)null, SupplierName = (string?)null }
                : new { check.Status, ActualAmount = (decimal?)check.ActualAmount, Difference = (decimal?)check.Difference, check.Reason, SupplierName = check.ExtraSupplierName };
            if (check is null)
            {
                check = new OperationsCostCheck { CaseId = id, SnapshotId = snapshot.Id,
                    CommercialRevision = snapshot.CommercialRevision, LineId = row.Id };
                db.Set<OperationsCostCheck>().Add(check);
            }
            check.StageId = stageId; check.Status = evaluated.Status; check.CurrencyCode = currency;
            check.QuotedAmount = row.CostAmount!.Value; check.ActualAmount = evaluated.ActualAmount!.Value;
            check.Difference = evaluated.Difference ?? 0m; check.Reason = reason; check.ExtraSupplierName = supplier;
            check.CheckedBy = actor.Value; check.CheckedAtUtc = DateTimeOffset.UtcNow;
            OperationsDiscrepancyDecisions.RecordCostChange(db, check, http.User, assignment.Stage.TeamId, assignment.Stage.Kind,
                assignment.Stage.Country, assignment.Segment, assignment.Service, assignment.Stage.Team);
            operation.Version++; operation.UpdatedAtUtc = check.CheckedAtUtc;
            var auditStage = await db.Set<OperationsCaseStage>().AnyAsync(x => x.CaseId == id && x.Id == stageId, ct)
                ? stageId : (Guid?)null;
            OperationsAuditWriter.Case(db, id, auditStage, actor.Value, CheckedAction, before,
                new { snapshotId = snapshot.Id, snapshot.CommercialRevision, area = assignment.Stage.Kind, stageId, actorName = OperationsDiscrepancyDecisions.ActorName(http.User), assignment.Stage.TeamId, assignment.Stage.Country, assignment.SegmentId, assignment.ServiceId, check.LineId, check.Status, check.CurrencyCode,
                    check.QuotedAmount, check.ActualAmount, check.Difference, check.Reason, SupplierName = supplier });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, costOnly = true })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsCommercialReviewEndpoints.QueueCommercialChangesAsync(db, operation, actor.Value, http, ct, costOnly: true);
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
                await db.SaveChangesAsync(ct);
                await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, actor.Value, ct);
                await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, http, db, ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            await tx.CommitAsync(ct);
            return Results.Ok(new { operation.Version, duplicate = false });
        });
    }

    private static bool SameCurrency(string? first, string? second) =>
        string.Equals(first?.Trim(), second?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static OperationsQuoteComparison.Row[] ReadEvidence(OperationsQuoteDiscrepancyReview review)
    {
        try { return JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? []; }
        catch (JsonException) { return []; }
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
        var areas = await EditableAreas(db, operation, http, access, ct);
        if (!areas.TryGetValue(area, out var stageId)) return Results.Forbid();
        var key = lineId.ToString("D");
        var check = await db.Set<OperationsCostCheck>().SingleOrDefaultAsync(x => x.CaseId == caseId &&
            x.SnapshotId == snapshot.Id && x.CommercialRevision == snapshot.CommercialRevision && x.LineId == key, ct);
        if (check is not null && (check.Status != "ADDITIONAL" || check.ExtraDescription is null || check.ExtraArea != area ||
            check.StageId.HasValue && check.StageId != stageId))
            return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_ID_COLLISION" });
        if (check is not null && (check.ExtraSourceCostId != extra.SourceCostId || check.ExtraCostDetailType != extra.CostDetailType))
            return Results.Conflict(new { code = "OPERATIONS_ADDITIONAL_COST_CATALOG_IMMUTABLE" });
        if (check is not null && check.ExtraDescription == description && check.ExtraSupplierName == supplier &&
            check.ExtraChargeBasis == basis && check.ExtraQuantity == extra.Quantity && check.ExtraUnitCost == extra.UnitCost &&
            check.CurrencyCode == currency && check.Reason == reason)
            return Results.Ok(new { operation.Version, duplicate = true });
        if (operation.Version != input.ExpectedVersion)
            return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
        var active = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == caseId &&
            x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING")).ToArrayAsync(ct);
        foreach (var review in active.Where(x => ReadEvidence(x).Any(r => r.Field == "cost:" + key)))
            if (!OperationsReviewCorrections.CanCorrectCost(await OperationsReviewCorrections.PendingAsync(db, review, ct), key))
                return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN" });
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
        var auditStage = await db.CaseStages.AnyAsync(s => s.Id == stageId && s.CaseId == caseId, ct) ? stageId : (Guid?)null;
        OperationsAuditWriter.Case(db, caseId, auditStage, actor, "operations.additional-cost.recorded", before,
            new { snapshotId = snapshot.Id, snapshot.CommercialRevision, check.LineId, check.ExtraDescription, check.ExtraSupplierName,
                check.ExtraArea, check.ExtraChargeBasis, check.ExtraQuantity, check.ExtraUnitCost, check.CurrencyCode,
                check.ExtraSourceCostId, check.ExtraCostDetailType,
                check.ActualAmount, check.Reason });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, costOnly = true })));
        try
        {
            await db.SaveChangesAsync(ct);
            await OperationsCommercialReviewEndpoints.QueueCommercialChangesAsync(db, operation, actor, http, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) { return Results.Conflict(new { code = "OPERATIONS_COST_CONCURRENT_UPDATE" }); }
        return Results.Ok(new { operation.Version, duplicate = false });
    }
}
