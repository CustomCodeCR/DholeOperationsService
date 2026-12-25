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
        string Action, string? RuleCode = null, string? Evidence = null, DateTimeOffset? ActualAt = null, Guid? UserId = null);
    private static bool Has(HttpContext http,string scope) => OperationsCaseAccess.HasScope(http.User,scope);
    internal static async Task<bool> CanPlanAsync(HttpContext http, OperationsDbContext db, OperationsCase operation,
        OperationsCaseAccess access,CancellationToken ct)
    {
        if (await OperationsWorkflow2027Endpoints.CanPlanAsync(http,db,operation,ct)) return true;
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null || !await access.CanReadAsync(operation.Id,http.User,ct)) return false;
        if (await access.IsCaseLeadershipAsync(operation.Id,http.User,ct)) return operation.Status is not ("CANCELLED" or "COMPLETED");
        var active = await db.RoutingExecutionStages.AsNoTracking().SingleOrDefaultAsync(s=>s.CaseId==operation.Id && s.State=="READY",ct);
        if(active is not null && await CanStageAsync(http,db,access,operation,active,true,ct)) return true;
        return operation.Status == "PENDING_VALIDATION" && Has(http,"operations.aperture.validation.review") &&
            await db.ApertureValidations.AnyAsync(v => v.CaseStage.CaseId == operation.Id && v.Status == "PENDING" &&
                v.UserId == actor && db.TeamMembers.Any(m => m.UserId == actor && m.TeamId == v.TeamId &&
                    m.Team.CompanyId == operation.CompanyId && m.Team.IsActive),ct);
    }
    internal static async Task<IResult> PrepareAsync(OperationsDbContext db, OperationsCase operation,
        DynamicRoutingPlan plan, Guid snapshotId, QuotedRoutingScope commercial, Guid actor, CancellationToken ct)
    {
        if (plan.RequiresReview || plan.Stages.Length == 0 || plan.Stages.Any(s=>s.TeamId is null))
            return Results.Conflict(new { code="ROUTING_PLAN_REVIEW_REQUIRED",plan.ReviewReasons });
        try
        {
            // Same lock as aperture approval, checklist, other route mutations and legacy transfers.
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
            await OperationsStageChecklistGate.LockAsync(db,operation.Id,ct);
            var current = await db.Cases.SingleAsync(c=>c.Id==operation.Id,ct);
            if (current.Version != plan.CaseVersion || await OperationsRoutingExecutionStore.CurrentSnapshotAsync(db,current,ct) != snapshotId)
                return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
            if (current.Status is "CANCELLED" or "COMPLETED") return Results.Conflict(new {code="ROUTING_CASE_CLOSED"});
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db,current.CompanyId,plan.Stages.Select(s=>s.TeamId!.Value),ct))
                return Results.Conflict(new {code="ROUTING_TEAM_REVIEW_REQUIRED"});
            var route = await db.RoutingExecutions.SingleOrDefaultAsync(r=>r.CaseId==current.Id,ct);
            if (route is null)
            {
                if (current.Status is not ("DRAFT" or "PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS") ||
                    await db.CaseStages.AnyAsync(s=>s.CaseId==current.Id && s.DepartmentCode!="APERTURAS" && s.DepartmentCode!="DOCUMENTACION",ct))
                    return Results.Conflict(new {code="ROUTING_LEGACY_EXECUTION_EXISTS"});
                route = new OperationsRoutingExecution { CaseId=current.Id };
                db.RoutingExecutions.Add(route);
            }
            else if (route.State == "COMPLETED") return Results.Conflict(new {code="ROUTING_ALREADY_COMPLETED"});
            var prior = await db.RoutingExecutionStages.Where(s=>s.CaseId==current.Id && s.State!="SUPERSEDED").ToArrayAsync(ct);
            if (!OperationsRoutingExecutionPolicy.PrefixPreserved(prior,plan))
                return Results.Conflict(new {code="ROUTING_EXECUTED_PREFIX_IMMUTABLE"});
            // Retain prior executed/current rows and all superseded future history. Flush the suffix
            // state changes first to release only the live sequence index within this transaction.
            foreach (var s in prior.Where(s=>s.State=="PENDING")) { s.State="SUPERSEDED"; s.Version++; }
            await db.SaveChangesAsync(ct);
            var serviceRows = await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==current.Id && !s.RequiresPricingReview)
                .Select(s=>new OperationsChecklistPolicy.Service(s.ServiceCode,s.ServiceName)).ToArrayAsync(ct);
            foreach (var live in prior.Where(s=>s.State=="READY"))
            {
                var proposed = plan.Stages.Single(s=>s.Id==live.PlanStageId);
                var newChecks = OperationsRoutingExecutionPolicy.Checklist(proposed,commercial,serviceRows);
                if (!newChecks.Select(c=>c.Code).ToHashSet().SetEquals(ReadChecks(live).Select(c=>c.Code)))
                    return Results.Conflict(new {code="ROUTING_ACTIVE_CHECKLIST_REVIEW_REQUIRED"});
            }
            foreach (var proposed in plan.Stages.Where(p=>!prior.Any(s=>s.State is ("COMPLETED" or "READY") && s.PlanStageId==p.Id)))
                db.RoutingExecutionStages.Add(new OperationsRoutingExecutionStage { CaseId=current.Id,PlanStageId=proposed.Id,
                    Sequence=proposed.Sequence,Department=proposed.Department,Kind=proposed.Kind,TeamId=proposed.TeamId!.Value,
                    PlanJson=JsonSerializer.Serialize(proposed),ChecklistJson=JsonSerializer.Serialize(
                        OperationsRoutingExecutionPolicy.Checklist(proposed,commercial,serviceRows)) });
            route.SnapshotId=snapshotId; route.Fingerprint=OperationsRoutingExecutionPolicy.Fingerprint(current,snapshotId);
            route.PlanJson=JsonSerializer.Serialize(plan); route.Version++;
            OperationsAuditWriter.Case(db,current.Id,null,actor,"operations.routing.plan.prepared",null,
                new { route.Version,route.State,stageIds=plan.Stages.Select(s=>s.Id).ToArray() });
            await OperationsWorkflow2027Endpoints.Changed(db,current,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new {caseId=current.Id,caseVersion=current.Version,routeVersion=route.Version,route.State});
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        catch (PostgresException e) when(e.SqlState is "40001" or "40P01") { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
        catch (DbUpdateException e) when(e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
        { return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"}); }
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
            var stages=await db.RoutingExecutionStages.AsNoTracking().Where(s=>s.CaseId==id).OrderBy(s=>s.Sequence).ToArrayAsync(ct);
            var visible=new List<OperationsRoutingExecutionStage>();
            foreach(var s in stages) if(await CanStageAsync(http,db,access,operation,s,false,ct)) visible.Add(s);
            return Results.Ok(new {caseId=id,caseVersion=operation.Version,route.State,route.Version,
                requiresReview=!await OperationsRoutingExecutionStore.CurrentAsync(db,operation,route,ct),
                stages=visible.Select(s=>new {s.Id,s.PlanStageId,s.Sequence,s.Kind,s.Department,s.TeamId,s.AssigneeId,s.State,s.Version,
                    s.StartedAtUtc,s.CompletedAtUtc,plan=JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson),
                    checklist=ReadChecks(s)})});
        });
        api.MapPost("/cases/{id:guid}/routing-execution/stages/{stageId:guid}/command",CommandAsync);
    }
    private static RoutingExecutionCheck[] ReadChecks(OperationsRoutingExecutionStage stage) =>
        JsonSerializer.Deserialize<RoutingExecutionCheck[]>(stage.ChecklistJson) ?? [];
    internal static async Task<bool> CanStageAsync(HttpContext http,OperationsDbContext db,OperationsCaseAccess access,
        OperationsCase operation,OperationsRoutingExecutionStage stage,bool write,CancellationToken ct)
    {
        var actor=OperationsCaseAccess.UserId(http.User);
        if(actor is null || !await access.CanReadAsync(operation.Id,http.User,ct)) return false;
        var dept=stage.Department;
        var country=OperationsItineraryPolicy.DestinationCountry(dept);
        var update=write?"update":"read";
        var allowed=dept=="COORDINACION_ORIGEN" ? Has(http,"operations.origin."+update) :
            dept=="TRANSITO" ? Has(http,"operations.transit."+update) :
            country is not null && Has(http,"operations.destination."+update) &&
                (Has(http,"operations.destination.all") || Has(http,"operations.destination."+country.ToLowerInvariant()));
        if(!allowed) return false;
        if(OperationsCaseAccess.IsSystemAdministrator(http.User) || await access.IsCaseLeadershipAsync(operation.Id,http.User,ct)) return true;
        if(stage.State is "PENDING" or "SUPERSEDED") return false;
        return await db.TeamMembers.AnyAsync(m=>m.TeamId==stage.TeamId && m.UserId==actor &&
            m.Team.IsActive && m.Team.CompanyId==operation.CompanyId && (m.IsSupervisor || stage.AssigneeId==actor),ct);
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
            await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
            await OperationsStageChecklistGate.LockAsync(db,id,ct);
            var operation=await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
            var route=await db.RoutingExecutions.SingleOrDefaultAsync(r=>r.CaseId==id,ct);
            var stage=await db.RoutingExecutionStages.SingleOrDefaultAsync(s=>s.CaseId==id && s.Id==stageId,ct);
            if(operation is null || route is null || stage is null) return Results.NotFound();
            if(!await CanStageAsync(http,db,access,operation,stage,true,ct)) return Results.Forbid();
            if(input.Action=="CHECK" && !Has(http,"dhole.operations.collaboration.complete-task") ||
                input.Action=="ADVANCE" && (!Has(http,"operations.workflow.transfer") ||
                    stage.Kind=="ORIGIN" && !Has(http,"dhole.operations.origin.transfer"))) return Results.Forbid();
            if(input.Action=="ADVANCE" && stage.TransferRequestId==input.RequestId)
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,duplicate=true});
            if(input.Action=="CHECK" && ReadChecks(stage).Any(c=>c.Code==input.RuleCode && c.CompletedBy==actor &&
                c.Evidence==input.Evidence?.Trim() && c.ActualAt==input.ActualAt))
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,duplicate=true});
            if(operation.Status is "CANCELLED" or "COMPLETED" || route.State!="ACTIVE" || stage.State!="READY")
                return Results.Conflict(new {code="ROUTING_STAGE_NOT_ACTIVE"});
            if(operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
            if(!await OperationsRoutingExecutionStore.CurrentAsync(db,operation,route,ct) ||
                !await OperationsRoutingExecutionStore.TeamsValidAsync(db,operation.CompanyId,[stage.TeamId],ct))
                return Results.Conflict(new {code="ROUTING_PLAN_REVIEW_REQUIRED"});
            var checks=ReadChecks(stage);
            var now=DateTimeOffset.UtcNow;
            if(input.Action=="ASSIGN")
            {
                if(!Has(http,"operations.assignment.manage") || input.UserId is not Guid user ||
                    !await db.TeamMembers.AnyAsync(m=>m.TeamId==stage.TeamId && m.UserId==user && m.IsAvailable && m.Team.IsActive &&
                        m.Team.CompanyId==operation.CompanyId,ct)) return Results.Forbid();
                if(!await access.IsCaseLeadershipAsync(id,http.User,ct) && !OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                    !await db.TeamMembers.AnyAsync(m=>m.TeamId==stage.TeamId && m.UserId==actor && m.IsSupervisor,ct)) return Results.Forbid();
                stage.AssigneeId=user;
            }
            else if(input.Action=="CHECK")
            {
                var index=Array.FindIndex(checks,c=>c.Code==input.RuleCode);
                if(index<0 || checks[index].TransitionOnly || string.IsNullOrWhiteSpace(input.Evidence) ||
                    checks[index].RequiresActual && (input.ActualAt is null || input.ActualAt>now))
                    return Results.BadRequest(new {code="ROUTING_CHECKLIST_EVIDENCE_REQUIRED"});
                if(checks[index].CompletedBy is not null) return Results.Conflict(new {code="ROUTING_CHECK_ALREADY_COMPLETED"});
                checks[index]=checks[index] with { Evidence=input.Evidence.Trim(),CompletedBy=actor,CompletedAt=now,ActualAt=input.ActualAt };
                stage.ChecklistJson=JsonSerializer.Serialize(checks);
            }
            else
            {
                var last = !await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == id &&
                    s.Sequence > stage.Sequence && s.State == "PENDING", ct);
                var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation,
                    new(stage.Id, AllCosts: last), ct);
                if (commercial is not null) return Results.Conflict(new { code = commercial });
                var pending=OperationsRoutingExecutionPolicy.Pending(checks);
                if(pending.Length>0) return Results.Conflict(new {code="OPERATIONS_STAGE_CHECKLIST_INCOMPLETE",pendingCodes=pending});
                var next=await db.RoutingExecutionStages.SingleOrDefaultAsync(s=>s.CaseId==id && s.Sequence==stage.Sequence+1 && s.State=="PENDING",ct);
                if(next is null && await db.RoutingExecutionStages.AnyAsync(s=>s.CaseId==id && s.Sequence>stage.Sequence && s.State=="PENDING",ct))
                    return Results.Conflict(new {code="ROUTING_SEQUENCE_INVALID"});
                if(next is not null && !await OperationsRoutingExecutionStore.TeamsValidAsync(db,operation.CompanyId,[next.TeamId],ct))
                    return Results.Conflict(new {code="ROUTING_TEAM_REVIEW_REQUIRED"});
                checks=checks.Select(c=>c.TransitionOnly ? c with {CompletedBy=actor,CompletedAt=now,Evidence="TRANSFER_COMMITTED"} : c).ToArray();
                stage.ChecklistJson=JsonSerializer.Serialize(checks);
                stage.TransferRequestId=input.RequestId; stage.State="COMPLETED"; stage.CompletedAtUtc=now;
                operation.Status="ACTIVE";
                if(next is not null)
                {
                    next.State="READY"; next.StartedAtUtc=now; next.Version++;
                    next.AssigneeId=next.TeamId==stage.TeamId && stage.AssigneeId.HasValue &&
                        await db.TeamMembers.AnyAsync(m=>m.TeamId==next.TeamId && m.UserId==stage.AssigneeId && m.IsAvailable,ct)
                        ? stage.AssigneeId : await OperationsRoutingExecutionStore.SingleAvailableAsync(db,next.TeamId,ct);
                }
                else route.State="COMPLETED";
                await db.SaveChangesAsync(ct);
                if(next is null) await OperationsRoutingExecutionStore.QueueFinanceAsync(db,operation,actor.Value,ct);
            }
            stage.Version++; route.Version++;
            OperationsAuditWriter.Case(db,id,null,actor.Value,"operations.routing.stage."+input.Action.ToLowerInvariant(),null,
                new {routingStageId=stage.Id,stage.PlanStageId,stage.TeamId,stage.AssigneeId,stage.State,input.RequestId,input.RuleCode,stage.Version});
            await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new {caseId=id,caseVersion=operation.Version,stageVersion=stage.Version,stage.State,routeState=route.State});
        }
        catch(DbUpdateConcurrencyException){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        catch(PostgresException e) when(e.SqlState is "40001" or "40P01"){return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        catch(DbUpdateException e) when(e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
        {return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
    }
}
