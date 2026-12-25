using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsRoutingExecutionStore
{
    public static Task<bool> OwnsExecutionAsync(OperationsDbContext db, Guid caseId, CancellationToken ct) =>
        db.RoutingExecutions.AnyAsync(r => r.CaseId == caseId && r.State != "PREPARED",ct);
    public static Task<bool> HasPlanAsync(OperationsDbContext db, Guid caseId, CancellationToken ct) =>
        db.RoutingExecutions.AnyAsync(r => r.CaseId == caseId,ct);
    public static async Task<Guid?> CurrentSnapshotAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        var snapshots = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(s => s.CaseId == operation.Id &&
            s.QuoteId == operation.SourceQuoteId && s.AcceptedOptionId == operation.SourceQuoteOptionId &&
            db.CaseQuoteLinks.Any(q => q.CaseId == operation.Id && q.QuoteId == s.QuoteId &&
                q.QuoteOptionId == s.AcceptedOptionId && q.IsPrimary && q.Status == "ACCEPTED"))
            .OrderByDescending(s => s.CommercialRevision).Select(s => new { s.Id,s.CommercialRevision }).Take(2).ToArrayAsync(ct);
        return snapshots.Length == 0 || snapshots.Length == 2 && snapshots[0].CommercialRevision == snapshots[1].CommercialRevision
            ? null : snapshots[0].Id;
    }
    public static async Task<bool> CurrentAsync(OperationsDbContext db, OperationsCase operation, OperationsRoutingExecution route, CancellationToken ct)
    {
        if (await CurrentSnapshotAsync(db,operation,ct) != route.SnapshotId ||
            route.Fingerprint != OperationsRoutingExecutionPolicy.Fingerprint(operation,route.SnapshotId)) return false;
        var plan = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
        if (plan is null || plan.Stages is null) return false;
        var hubs = plan.Stages.Where(s=>s.HubServiceLineId.HasValue).Select(s=>s.HubServiceLineId!.Value).Distinct().ToArray();
        return hubs.Length == await db.CaseServiceLines.CountAsync(s=>s.CaseId==operation.Id && !s.RequiresPricingReview && hubs.Contains(s.Id),ct);
    }
    public static async Task<bool> TeamsValidAsync(OperationsDbContext db, Guid company, IEnumerable<Guid> teamIds, CancellationToken ct)
    {
        var ids = teamIds.Distinct().ToArray();
        var teams = await db.Teams.AsNoTracking().Where(t => ids.Contains(t.Id) && t.CompanyId == company && t.IsActive).ToArrayAsync(ct);
        return teams.Length == ids.Length && teams.All(t => !OperationsOriginRouting.IsRetiredTeam(t.DepartmentCode,t.Name));
    }
    public static async Task<Guid?> SingleAvailableAsync(OperationsDbContext db, Guid team, CancellationToken ct)
    {
        var users = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == team && m.IsAvailable && !m.IsSupervisor)
            .Select(m => m.UserId).Distinct().Take(2).ToArrayAsync(ct);
        return users.Length == 1 ? users[0] : null;
    }
    public static async Task<string?> ActivateAsync(OperationsDbContext db, OperationsCase operation, Guid actor, CancellationToken ct)
    {
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == operation.Id,ct);
        if (route is null || route.State != "PREPARED") return "ROUTING_PLAN_NOT_PREPARED";
        if (!await CurrentAsync(db,operation,route,ct)) return "ROUTING_PLAN_REVIEW_REQUIRED";
        if (await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id && s.DepartmentCode != "APERTURAS" &&
            s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS",ct)) return "ROUTING_LEGACY_EXECUTION_EXISTS";
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.State != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        if (stages.Length == 0 || stages.Any(s => s.State != "PENDING") ||
            !await TeamsValidAsync(db,operation.CompanyId,stages.Select(s=>s.TeamId),ct)) return "ROUTING_TEAM_REVIEW_REQUIRED";
        var first = stages[0]; first.State = "READY"; first.StartedAtUtc = DateTimeOffset.UtcNow; first.Version++;
        first.AssigneeId = await SingleAvailableAsync(db,first.TeamId,ct);
        route.State = "ACTIVE"; route.Version++;
        OperationsAuditWriter.Case(db,operation.Id,null,actor,"operations.routing.activated",null,
            new { routingStageId = first.Id,first.TeamId,first.AssigneeId,route.Version });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version+1, companyId = operation.CompanyId })));
        return null;
    }
    public static async Task QueueFinanceAsync(OperationsDbContext db, OperationsCase operation, Guid actor, CancellationToken ct)
    {
        if (!await db.RoutingExecutions.AnyAsync(r => r.CaseId == operation.Id && r.State == "COMPLETED",ct)) return;
        var stages = await db.CaseStages.Where(s => s.CaseId == operation.Id).ToListAsync(ct);
        if (!stages.Any(s => s.DepartmentCode == "DOCUMENTACION" && s.Status == "COMPLETED") ||
            stages.Any(s => s.DepartmentCode == "FINANZAS" || s.Status is not ("COMPLETED" or "SKIPPED"))) return;
        var finance = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "FINANZAS", Status = "PENDING" };
        db.CaseStages.Add(finance);
        OperationsAuditWriter.Case(db,operation.Id,finance.Id,actor,"operations.workflow.stage.queued",null,new {finance.DepartmentCode});
    }
}
