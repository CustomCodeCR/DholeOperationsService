using Dhole.Operations.Application.Cases;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsRoutingExecutionEndpoints
{
    public sealed record StageCommand(long ExpectedCaseVersion, long ExpectedStageVersion, Guid RequestId,
        string Action, string? RuleCode = null, string? Evidence = null, DateTimeOffset? ActualAt = null, Guid? UserId = null, bool Completed = true);
    private static bool Has(HttpContext http,string scope) => OperationsCaseAccess.HasScope(http.User,scope);
    internal static async Task<bool> CanPlanAsync(HttpContext http, OperationsDbContext db, OperationsCase operation,
        OperationsCaseAccess access,CancellationToken ct)
    {
        if (await OperationsWorkflow2027Endpoints.CanPlanAsync(http,db,operation,ct)) return true;
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null || !await access.CanReadAsync(operation.Id,http.User,ct)) return false;
        if (await access.IsCaseLeadershipAsync(operation.Id,http.User,ct)) return operation.Status is not ("CANCELLED" or "COMPLETED");
        var active = await db.RoutingExecutionStages.AsNoTracking().SingleOrDefaultAsync(s=>s.CaseId==operation.Id && s.Kind!=OperationsDynamicRoutingPlan.Transversal && (s.Status=="READY" || s.Status=="IN_PROGRESS"),ct);
        if(active is not null && await access.CanAccessRoutingStageAsync(active,http.User,true,ct)) return true;
        return operation.Status == "PENDING_VALIDATION" && Has(http,"operations.aperture.validation.review") &&
            await db.ApertureValidations.AnyAsync(v => v.CaseStage.CaseId == operation.Id && v.Status == "PENDING" &&
                v.UserId == actor && db.TeamMembers.Any(m => m.UserId == actor && m.TeamId == v.TeamId &&
                    m.Team.CompanyId == operation.CompanyId && m.Team.IsActive),ct);
    }
    internal static async Task<IResult> PrepareAsync(OperationsDbContext db, OperationsCase operation,
        DynamicRoutingPlan plan, Guid snapshotId, QuotedRoutingScope commercial, Guid actor,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, OperationsChecklistPolicy.Service[]? resolvedServices = null)
    {
        if (plan.RequiresReview || plan.Stages.Length == 0 || plan.Stages.Any(s=>s.TeamId is null))
            return Results.Conflict(new { code="ROUTING_PLAN_REVIEW_REQUIRED",plan.ReviewReasons });
        try
        {
            // Same lock as aperture approval, checklist, other route mutations and legacy transfers.
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
            await OperationsStageChecklistGate.LockAsync(db,operation.Id,ct);
            var current = await db.Cases.SingleAsync(c=>c.Id==operation.Id,ct);
            if (current.Version != plan.CaseVersion || (await OperationsRoutingExecutionStore.CurrentSnapshotAsync(db,current,ct) ?? Guid.Empty) != snapshotId)
                return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
            if (current.Status is "CANCELLED" or "COMPLETED") return Results.Conflict(new {code="ROUTING_CASE_CLOSED"});
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db,current.CompanyId,plan.Stages.Select(s=>s.TeamId!.Value),ct))
                return Results.Conflict(new {code="ROUTING_TEAM_REVIEW_REQUIRED"});
            if (!await OperationsRoutingExecutionStore.HasPlanAsync(db, current.Id, ct) &&
                (current.Status is not ("DRAFT" or "PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS") ||
                 await db.CaseStages.AnyAsync(s => s.CaseId == current.Id && s.DepartmentCode != "APERTURAS" &&
                     s.DepartmentCode != "DOCUMENTACION", ct)))
                return Results.Conflict(new { code = "ROUTING_LEGACY_EXECUTION_EXISTS" });
            var services = resolvedServices ?? await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == current.Id && !s.RequiresPricingReview)
                .Select(s => new OperationsChecklistPolicy.Service(s.ServiceCode, s.ServiceName)).ToArrayAsync(ct);
            var openingWasValidated = (current.Status is "OPEN" or "ACTIVE" or "APERTURA_VALIDADA") &&
                await db.CaseStages.AnyAsync(s => s.CaseId == current.Id && s.DepartmentCode == "APERTURAS" &&
                    (s.Status == "COMPLETED" || s.Status == "SKIPPED"), ct);
            var opening = new OpeningRoutingPlan(plan, commercial, services, snapshotId);
            var error = openingWasValidated && !await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, current.Id, ct)
                ? await OperationsRoutingExecutionStore.StartOpeningAsync(db, current, opening, actor, ct, eligibility)
                : await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, current, opening, actor, ct);
            if (error is not null) return Results.Conflict(new { code = error });
            var route = await db.RoutingExecutions.SingleAsync(r => r.CaseId == current.Id, ct);
            await OperationsWorkflow2027Endpoints.Changed(db,current,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new {caseId=current.Id,caseVersion=current.Version,routeVersion=route.Version,route.State});
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        catch (PostgresException e) when(e.SqlState is "40001" or "40P01") { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        catch (DbUpdateException e) when(e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
        { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
    }
    internal sealed record NavigationStage(OperationsRoutingExecutionStage Stage, bool CanReadWorkspace, bool CanEdit)
    {
        public string Tab => Stage.Kind switch
        {
            "ORIGIN" => "COORDINACION_ORIGEN",
            "DESTINATION" or "HUB" => "DESTINO",
            _ => "TRANSITO"
        };
    }

    internal static async Task<NavigationStage[]> ReadNavigationAsync(Guid caseId, OperationsDbContext db,
        OperationsCaseAccess access, HttpContext http, CancellationToken ct)
    {
        var result = new List<NavigationStage>();
        var stages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            s.Status != "SUPERSEDED" && s.Status != "SKIPPED").OrderBy(s => s.Sequence).ToArrayAsync(ct);
        foreach (var stage in stages)
        {
            var canRead = await access.CanAccessRoutingStageAsync(stage, http.User, false, ct);
            if (!canRead && !await access.CanAccessRoutingStageAsync(stage, http.User, false, ct, navigationOnly: true)) continue;
            result.Add(new(stage, canRead, canRead && await access.CanAccessRoutingStageAsync(stage, http.User, true, ct)));
        }
        return result.ToArray();
    }

    internal static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/cases/{id:guid}/routing-execution",async (Guid id,HttpContext http,OperationsDbContext db,OperationsCaseAccess access,CancellationToken ct)=>
        {
            if (!Has(http,"dhole.operations.itinerary.view") || !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            var operation=await db.Cases.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id,ct);
            var route=await db.RoutingExecutions.AsNoTracking().SingleOrDefaultAsync(r=>r.CaseId==id,ct);
            if (operation is null || route is null) return Results.NotFound();
            http.Response.Headers.CacheControl="private, no-store";
            var stages = await ReadNavigationAsync(id, db, access, http, ct);
            var visible = new List<object>();
            var requiresReview = !await OperationsRoutingExecutionStore.CurrentAsync(db,operation,route,ct);
            OperationsDestinationCommonEndpoints.CaseData? destination = null;
            foreach (var (stage, canReadWorkspace, canEdit) in stages)
            {
                if (canReadWorkspace && stage.Kind is ("DESTINATION" or "HUB") && stage.Status != "COMPLETED")
                    destination ??= await OperationsDestinationCommonEndpoints.ReadData(db, id, ct);
                var checks = canReadWorkspace ? await ChecksWithOperationalEvidenceAsync(db, operation, stage, ct) : [];
                if (canReadWorkspace && destination is not null)
                    checks = WithDestinationChecks(operation, stage, checks, destination);
                var executable = canEdit && (route.State == "ACTIVE" || stage.Kind == OperationsDynamicRoutingPlan.Transversal && route.State == "COMPLETED") && !requiresReview && stage.TeamId is Guid team &&
                    await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, [team], ct);
                var canAssign = executable && await CanAssignAsync(db, stage, http, access, ct);
                var canTransfer = executable && CanTransfer(http, stage);
                string[] blockers = canTransfer ? await TransferBlockersAsync(db, operation, route, stage, checks, ct) : [];
                Guid[]? assignmentOptions = null;
                if (canAssign)
                {
                    var eligibility = http.RequestServices.GetService<IOperationsAssignmentEligibility>();
                    try
                    {
                        if (eligibility is not null)
                        {
                            var candidates = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == stage.TeamId && m.IsAvailable)
                                .Select(m => m.UserId).ToArrayAsync(ct);
                            var eligible = new List<Guid>();
                            foreach (var user in candidates)
                                if (await eligibility.IsEligibleAsync(user, ct)) eligible.Add(user);
                            assignmentOptions = eligible.ToArray();
                        }
                    }
                    catch (HttpRequestException) { }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }
                visible.Add(new { stage.Id, stage.PlanStageId, stage.Sequence, stage.Kind,
                    department = stage.DepartmentCode, stage.TeamId, stage.AssigneeId, state = stage.Kind == OperationsDynamicRoutingPlan.Transversal && route.State == "ACTIVE" &&
                        JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson)?.LegId is null ? "TRANSVERSAL" : stage.Status, stage.Version,
                    stage.StartedAtUtc, stage.CompletedAtUtc,
                    assignmentPendingReason = stage.AssigneeId is null && stage.Status is ("READY" or "IN_PROGRESS")
                        ? await OperationsRoutingExecutionStore.PendingOperatorReasonAsync(db, id, stage.Id, ct) : null,
                    plan = JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson),
                    canReadWorkspace, canEdit, canAssign, assignmentOptions, canTransfer, transferBlockers = blockers,
                    canCheck = executable && Has(http,"dhole.operations.collaboration.complete-task"), checklist = checks });
            }
            return Results.Ok(new {caseId=id,caseVersion=operation.Version,route.State,route.Version,requiresReview, stages=visible});
        });
        api.MapPost("/cases/{id:guid}/routing-execution/stages/{stageId:guid}/command",CommandAsync);
    }
    internal static RoutingExecutionCheck[] ReadChecks(OperationsRoutingExecutionStage stage) =>
        StoredChecks(stage).Where(check => !OperationsChecklistPolicy.IsRetiredRule(check.Code))
            .Select(check => OperationsChecklistPolicy.IsRecoveredOriginRule(check.Code)
                ? check with { Blocking = false } : check).ToArray();
    private static RoutingExecutionCheck[] StoredChecks(OperationsRoutingExecutionStage stage) =>
        JsonSerializer.Deserialize<RoutingExecutionCheck[]>(stage.ChecklistJson) ?? [];
    private static void SaveChecks(OperationsRoutingExecutionStage stage, RoutingExecutionCheck[] checks) =>
        stage.ChecklistJson = JsonSerializer.Serialize(checks.Concat(StoredChecks(stage)
            .Where(check => OperationsChecklistPolicy.IsRetiredRule(check.Code))));
    private static bool CanTransfer(HttpContext http, OperationsRoutingExecutionStage stage) =>
        stage.Kind != OperationsDynamicRoutingPlan.Transversal && Has(http, "operations.workflow.transfer") &&
        (stage.Kind != "ORIGIN" || Has(http, "dhole.operations.origin.transfer"));

    private static async Task<bool> CanAssignAsync(OperationsDbContext db, OperationsRoutingExecutionStage stage,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        return actor.HasValue && Has(http, "operations.assignment.manage") &&
            (OperationsCaseAccess.IsSystemAdministrator(http.User) || await access.IsCaseLeadershipAsync(stage.CaseId, http.User, ct) ||
             await db.TeamMembers.AnyAsync(m => m.TeamId == stage.TeamId && m.UserId == actor && m.IsSupervisor, ct));
    }

    private static async Task<RoutingExecutionCheck[]> ChecksWithOperationalEvidenceAsync(
        OperationsDbContext db, OperationsCase operation, OperationsRoutingExecutionStage stage, CancellationToken ct)
    {
        var checks = ReadChecks(stage);
        if (stage.Status is not ("READY" or "IN_PROGRESS")) return checks;
        var pending = checks.Where(c => !c.TransitionOnly && !c.CompletedBy.HasValue)
            .Select(c => c.Code).ToArray();
        var completedTasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == stage.CaseId &&
            t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) &&
            t.RuleCode != null && pending.Contains(t.RuleCode) && t.Status == "COMPLETED" && t.CompletedAtUtc.HasValue)
            .OrderByDescending(t => t.CompletedAtUtc).ThenBy(t => t.Id).ToArrayAsync(ct);
        var tasks = completedTasks.DistinctBy(t => t.RuleCode).ToDictionary(t => t.RuleCode!);
        var plan = JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson);
        var now = DateTimeOffset.UtcNow;
        var arrival = plan?.LegId is Guid legId && stage.Kind is ("TRANSIT" or "REGIONAL" or OperationsDynamicRoutingPlan.Transversal)
            ? await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == stage.CaseId && l.Id == legId &&
                l.Status == "COMPLETED" && l.ActualArrivalAtUtc <= now).Select(l => l.ActualArrivalAtUtc).SingleOrDefaultAsync(ct)
            : null;
        var originFacts = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (stage.DepartmentCode == "COORDINACION_ORIGEN")
        {
            var opening = OperationsCargoDetail.OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson, operation.ModalityCode);
            var modality = plan?.Shipment ?? operation.ModalityCode;
            var maritime = OperationsMaritimeChecklistPolicy.Applies(modality, opening);
            var air = OperationsAirChecklistPolicy.Applies(modality, opening);
            var road = OperationsFtlChecklistPolicy.Applies(modality, opening);
            var automatic = checks.Where(check => !check.TransitionOnly && (maritime
                ? OperationsMaritimeChecklistPolicy.FactAutomatic(check.Code, modality, opening)
                : air ? OperationsAirChecklistPolicy.FactAutomatic(check.Code)
                : road && (OperationsFtlChecklistPolicy.CoordinationAutomatic(check.Code) ||
                    check.Code == "ORIGIN_2027_PREALERT"))).ToArray();
            if (automatic.Length > 0)
            {
                var documents = await db.Documents.AsNoTracking().Where(document => document.CaseId == stage.CaseId &&
                    document.Status != "REMOVED" && document.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
                OperationsChecklistPolicy.Service[] services = [];
                if (air)
                {
                    services = await db.CaseServiceLines.AsNoTracking().Where(line => line.CaseId == stage.CaseId)
                        .Select(line => new OperationsChecklistPolicy.Service(line.ServiceCode, line.ServiceName)).ToArrayAsync(ct);
                    var legs = await db.ItineraryLegs.AsNoTracking().Where(leg => leg.CaseId == stage.CaseId && leg.Status != "CANCELLED").ToArrayAsync(ct);
                    OperationsAirChecklistPolicy.FillItineraryDates(opening, legs);
                }
                var shippingOrder = OperationsFclChecklistPolicy.HasShippingOrder(documents, stage.Id);
                var departure = road
                    ? await db.OriginProgress.AsNoTracking().SingleOrDefaultAsync(p => p.CaseStageId == stage.Id, ct)
                    : null;
                var roadDeparted = road && (OperationsFclChecklistPolicy.DepartureConfirmed(departure, now) ||
                    plan?.LegId is Guid originLeg && await db.ItineraryLegs.AsNoTracking().AnyAsync(
                        leg => leg.Id == originLeg && leg.CaseId == stage.CaseId && leg.ActualDepartureAtUtc <= now, ct));
                var roadPrealert = road && automatic.Any(c => c.Code == "ORIGIN_2027_PREALERT") &&
                    await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseStageId == stage.Id &&
                        (a.ActionCode == "operations.origin.prealert.queued" ||
                         a.ActionCode == "operations.origin.prealert.dispatch.registered"), ct);
                foreach (var check in automatic)
                    originFacts[check.Code] = maritime
                        ? OperationsMaritimeChecklistPolicy.CurrentFacts(check.Code, modality, opening, now, shippingOrder)
                        : air ? OperationsAirChecklistPolicy.CurrentFacts(check.Code, opening, documents, services)
                        : check.Code switch
                        {
                            "ORIGIN_DEPARTURE" => roadDeparted && OperationsFtlChecklistPolicy.DepartureCommandReady(modality, opening),
                            "ORIGIN_2027_PREALERT" => roadPrealert,
                            _ => OperationsFtlChecklistPolicy.CurrentFacts(check.Code, opening, documents)
                        };
            }
        }
        return checks.Select(check =>
        {
            if (originFacts.TryGetValue(check.Code, out var complete))
                return OperationsChecklistPolicy.IsRecoveredOriginRule(check.Code) && check.CompletedBy.HasValue &&
                    check.CompletedBy != Guid.Empty ? check with { Automatic = true } :
                check with { Automatic = true, Evidence = null,
                    CompletedBy = complete ? check.CompletedBy ?? tasks.GetValueOrDefault(check.Code)?.CompletedBy ?? Guid.Empty : null,
                    CompletedAt = complete ? check.CompletedAt ?? tasks.GetValueOrDefault(check.Code)?.CompletedAtUtc : null };
            if (check.CompletedBy.HasValue) return check;
            if (check.Code is ("ROUTE_ARRIVAL" or "TRANSIT_TRACKING") && arrival.HasValue)
                return check with { Automatic = true, CompletedBy = Guid.Empty, CompletedAt = arrival,
                    ActualAt = check.RequiresActual ? arrival : null, Evidence = "ITINERARY_ACTUAL_ARRIVAL" };
            if (check.Code == "ROUTE_ARRIVAL" && stage.Kind != OperationsDynamicRoutingPlan.Transversal)
                return check with { Automatic = true };
            return tasks.TryGetValue(check.Code, out var task)
                ? check with { Automatic = task.CompletionSource == "AUTOMATIC", CompletedBy = task.CompletedBy ?? Guid.Empty, CompletedAt = task.CompletedAtUtc,
                    Evidence = "OPERATIONAL_CHECKLIST:" + task.Id.ToString("D") }
                : check;
        }).ToArray();
    }

    private static RoutingExecutionCheck[] WithDestinationChecks(OperationsCase operation,
        OperationsRoutingExecutionStage stage, RoutingExecutionCheck[] checks, OperationsDestinationCommonEndpoints.CaseData data)
    {
        if (stage.Kind is not ("DESTINATION" or "HUB") || stage.Status == "COMPLETED") return checks;
        var facts = OperationsDestinationCommonPolicy.StageChecks(operation, stage, data.Legs, data.Services,
            data.Stages, data.Documents, data.Tasks, DateTimeOffset.UtcNow);
        if (facts.Length == 0) return checks;
        var active = OperationsStageChecklistPolicy.IsActive(stage.Status);
        var delivery = checks.FirstOrDefault(check => check.Code is "DELIVERY" or "DESTINATION_FTL_TER_12");
        var generated = facts.Where(fact => fact.Code != "DES-12").Select(fact =>
        {
            var previous = fact.Code == "DES-08" ? delivery : null;
            var done = active && fact.Complete;
            return new RoutingExecutionCheck(previous?.Code ?? fact.Code, fact.Title, true, false, false,
                Evidence: done ? previous?.Evidence : null,
                CompletedBy: done ? previous?.CompletedBy ?? Guid.Empty : null,
                CompletedAt: done ? previous?.CompletedAt : null, Automatic: true);
        });
        var validation = facts.FirstOrDefault(fact => fact.Code == "DES-12");
        return generated.Concat(checks.Where(check => !check.Automatic &&
                (check != delivery || check.CompletedBy.HasValue)).Select(check =>
            check.Code == OperationsRoutingExecutionPolicy.LocalExecution && validation is not null
                ? check with { Title = validation.Title, CompletedBy = validation.Complete ? check.CompletedBy : null,
                    CompletedAt = validation.Complete ? check.CompletedAt : null,
                    Evidence = validation.Complete ? check.Evidence : null }
                : check)).DistinctBy(check => check.Code).ToArray();
    }

    private static async Task<string[]> TransferBlockersAsync(OperationsDbContext db, OperationsCase operation, OperationsRoutingExecution route,
        OperationsRoutingExecutionStage stage, RoutingExecutionCheck[] checks, CancellationToken ct)
    {
        if (JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson)?.OpeningWarnings is { Length: > 0 } warnings)
            return warnings;
        var last = !await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == operation.Id &&
            s.Sequence > stage.Sequence && s.Status == "PENDING" && s.Kind != OperationsDynamicRoutingPlan.Transversal, ct);
        var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation,
            new(stage.Id, AllCosts: last), ct);
        if (commercial is not null) return [commercial];
        if (stage.ManagementValidationPending) return ["OPERATIONS_MANAGEMENT_VALIDATION_PENDING"];
        var manual = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == operation.Id && t.RuleCode == null &&
            (t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) ||
             t.CaseStageId == null && t.OwnerTeamId == stage.TeamId)).ToArrayAsync(ct);
        return OperationsRoutingExecutionPolicy.Pending(checks).Concat(OperationsStageChecklistPolicy.Pending([], manual)).ToArray();
    }

    public static async Task<IResult> CommandAsync(Guid id,Guid stageId,StageCommand input,HttpContext http,
        OperationsDbContext db,OperationsCaseAccess access,CancellationToken ct)
    {
        var actor=OperationsCaseAccess.UserId(http.User);
        if(actor is null || !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
        if(input.RequestId==Guid.Empty || input.Action is not ("CHECK" or "ASSIGN" or "ADVANCE") ||
            input.Evidence?.Length>2000 || input.RuleCode?.Length>150) return Results.BadRequest();
        try
        {
            // Read the winning command's versions after acquiring the case lock.
            await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted,ct);
            await OperationsStageChecklistGate.LockAsync(db,id,ct);
            var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
            var route=await db.RoutingExecutions.SingleOrDefaultAsync(r=>r.CaseId==id,ct);
            var stage=await db.RoutingExecutionStages.SingleOrDefaultAsync(s=>s.CaseId==id && s.Id==stageId,ct);
            if(operation is null || route is null || stage is null) return Results.NotFound();
            if(!await access.CanAccessRoutingStageAsync(stage,http.User,false,ct)) return Results.Forbid();
            if(input.Action=="CHECK" && !Has(http,"dhole.operations.collaboration.complete-task") ||
                input.Action=="ADVANCE" && !CanTransfer(http,stage)) return Results.Forbid();
            if(input.Action=="ADVANCE" && stage.TransferRequestId==input.RequestId)
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,duplicate=true});
            if(input.Action=="CHECK" && input.Completed && ReadChecks(stage).Any(c=>c.Code==input.RuleCode && c.CompletedBy==actor &&
                c.Evidence==input.Evidence?.Trim() && c.ActualAt==input.ActualAt))
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,duplicate=true});
            if(operation.Status is "CANCELLED" or "COMPLETED" ||
                (route.State != "ACTIVE" && !(route.State == "COMPLETED" && stage.Kind == OperationsDynamicRoutingPlan.Transversal)) || stage.Status is not ("READY" or "IN_PROGRESS"))
                return Results.Conflict(new {code="ROUTING_STAGE_NOT_ACTIVE"});
            if(!await access.CanAccessRoutingStageAsync(stage,http.User,true,ct)) return Results.Forbid();
            if(operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
            if(!await OperationsRoutingExecutionStore.CurrentAsync(db,operation,route,ct) ||
                (stage.TeamId is not Guid stageTeam || !await OperationsRoutingExecutionStore.TeamsValidAsync(db,operation.CompanyId,[stageTeam],ct)))
                return Results.Conflict(new {code="ROUTING_PLAN_REVIEW_REQUIRED"});
            var checks=ReadChecks(stage);
            RoutingExecutionCheck? previousCheck = null;
            var now=DateTimeOffset.UtcNow;
            if(input.Action=="ASSIGN")
            {
                if(!await CanAssignAsync(db,stage,http,access,ct) || input.UserId is not Guid user ||
                    !await db.TeamMembers.AnyAsync(m=>m.TeamId==stage.TeamId && m.UserId==user && m.IsAvailable && m.Team.IsActive &&
                        m.Team.CompanyId==operation.CompanyId,ct)) return Results.Forbid();
                var eligibility = http.RequestServices.GetService<IOperationsAssignmentEligibility>();
                if (eligibility is null || !await eligibility.IsEligibleAsync(user, ct))
                    return Results.Conflict(new { code = "OPERATIONS_OPERATOR_INELIGIBLE" });
                if (stage.AssigneeId == user)
                    return Results.Ok(new { caseId = id, caseVersion = operation.Version, stageVersion = stage.Version, duplicate = true });
                stage.AssigneeId=user;
            }
            else if(input.Action=="CHECK")
            {
                var effective = await ChecksWithOperationalEvidenceAsync(db, operation, stage, ct);
                var index=Array.FindIndex(checks,c=>c.Code==input.RuleCode);
                var airDocuments = input.RuleCode == OperationsAirChecklistPolicy.DocumentReview &&
                    stage.DepartmentCode == "COORDINACION_ORIGEN" &&
                    OperationsAirChecklistPolicy.Applies(operation.ModalityCode, OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson)));
                if(index<0 || effective.Any(check => check.Code == input.RuleCode && check.Automatic) || checks[index].TransitionOnly || checks[index].Code == OperationsRoutingExecutionPolicy.LocalExecution ||
                    stage.Kind is ("HUB" or "DESTINATION") && checks[index].Code is ("DELIVERY" or "DESTINATION_FTL_TER_12") ||
                    input.Completed && !airDocuments && (string.IsNullOrWhiteSpace(input.Evidence) ||
                    checks[index].RequiresActual && (input.ActualAt is null || input.ActualAt>now)))
                    return Results.BadRequest(new {code="ROUTING_CHECKLIST_EVIDENCE_REQUIRED"});
                if (input.Completed && effective[index].CompletedBy is not null)
                    return Results.Conflict(new {code="ROUTING_CHECK_ALREADY_COMPLETED"});
                if (!input.Completed && (checks[index].CompletedBy is null || checks[index].CompletedBy == Guid.Empty))
                    return Results.Conflict(new {code="ROUTING_CHECK_NOT_MANUALLY_COMPLETED"});
                if (stage.Kind == OperationsDynamicRoutingPlan.Transversal && checks[index].Code == "ROUTE_ARRIVAL")
                {
                    var plan = JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson)!;
                    if (input.Completed && input.ActualAt < plan.ActualStart)
                        return Results.BadRequest(new { code = "OPERATIONS_ARRIVAL_BEFORE_DEPARTURE" });
                    stage.PlanJson = JsonSerializer.Serialize(plan with { ActualEnd = input.Completed ? input.ActualAt : null });
                }
                previousCheck = checks[index];
                checks[index] = input.Completed
                    ? checks[index] with { Evidence=airDocuments ? null : input.Evidence!.Trim(),CompletedBy=actor,CompletedAt=now,ActualAt=airDocuments ? null : input.ActualAt }
                    : checks[index] with { Evidence=null,CompletedBy=null,CompletedAt=null,ActualAt=null };
                SaveChecks(stage, checks);
                if (!airDocuments) stage.Status = "IN_PROGRESS";
            }
            else
            {
                checks = await ChecksWithOperationalEvidenceAsync(db, operation, stage, ct);
                if (stage.Kind is "DESTINATION" or "HUB")
                    checks = WithDestinationChecks(operation, stage, checks,
                        await OperationsDestinationCommonEndpoints.ReadData(db, id, ct));
                var pending = await TransferBlockersAsync(db, operation, route, stage, checks, ct);
                if (pending.Length > 0)
                    return pending[0] is OperationsTransitCommercialGate.CommercialPending or OperationsTransitCommercialGate.CostsPending or
                        OperationsTransitCommercialGate.CostAssignmentRequired or "OPERATIONS_MANAGEMENT_VALIDATION_PENDING"
                        ? Results.Conflict(new { code = pending[0] })
                        : Results.Conflict(new { code = "OPERATIONS_STAGE_CHECKLIST_INCOMPLETE", pendingCodes = pending });
                var next = await db.RoutingExecutionStages.Where(s => s.CaseId == id && s.Sequence > stage.Sequence &&
                    s.Status != "SUPERSEDED" && s.Kind != OperationsDynamicRoutingPlan.Transversal)
                    .OrderBy(s => s.Sequence).FirstOrDefaultAsync(ct);
                if (next is not null && next.Status != "PENDING")
                    return Results.Conflict(new {code="ROUTING_SEQUENCE_INVALID"});
                if(next is not null && (next.TeamId is not Guid nextTeam ||
                    !await OperationsRoutingExecutionStore.TeamsValidAsync(db,operation.CompanyId,[nextTeam],ct)))
                    return Results.Conflict(new {code="ROUTING_TEAM_REVIEW_REQUIRED"});
                checks=checks.Select(c=>c.TransitionOnly ? c with {CompletedBy=actor,CompletedAt=now,Evidence="TRANSFER_COMMITTED"} : c).ToArray();
                SaveChecks(stage, checks);
                stage.TransferRequestId=input.RequestId; stage.Status="COMPLETED"; stage.CompletedAtUtc=now;
                operation.Status="ACTIVE";
                if(next is not null)
                {
                    next.Status="READY"; next.StartedAtUtc=now; next.Version++;
                    var eligibility = http.RequestServices.GetService<IOperationsAssignmentEligibility>();
                    var previousOperator = next.AssigneeId ?? (next.TeamId == stage.TeamId ? stage.AssigneeId : null);
                    next.AssigneeId = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, next, eligibility, ct, previousOperator);
                }
                else route.State="COMPLETED";
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                if (next is null && await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, actor.Value, ct) is Guid finance)
                    await http.RequestServices.GetRequiredService<AssignStageHandler>().HandleAsync(new(id, finance, actor.Value), ct);
            }
            stage.Version++; route.Version++;
            OperationsAuditWriter.Case(db,id,stage.Id,actor.Value,"operations.routing.stage."+input.Action.ToLowerInvariant(),previousCheck,
                new {routingStageId=stage.Id,stage.PlanStageId,stage.TeamId,stage.AssigneeId,stage.Status,input.RequestId,input.RuleCode,stage.Version,
                    check = input.Action == "CHECK" ? checks.FirstOrDefault(check => check.Code == input.RuleCode) : null });
            await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,state=stage.Status,routeState=route.State});
        }
        catch(HttpRequestException){return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);}
        catch(OperationCanceledException) when (!ct.IsCancellationRequested){return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);}
        catch(DbUpdateConcurrencyException){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        catch(PostgresException e) when(e.SqlState is "40001" or "40P01"){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        catch(DbUpdateException e) when(e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
        {return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
    }
}
