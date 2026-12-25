using Dhole.Operations.Application.Cases;
using System.Text.Json.Nodes;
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
    public static async Task<Guid?> CurrentSnapshotAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct) =>
        (await ReadCurrentSnapshotAsync(db,operation,ct))?.Id;

    public static async Task<OperationsAcceptedQuoteSnapshot?> ReadCurrentSnapshotAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        var snapshots = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(s => s.CaseId == operation.Id &&
            s.QuoteId == operation.SourceQuoteId && s.AcceptedOptionId == operation.SourceQuoteOptionId &&
            db.CaseQuoteLinks.Any(q => q.CaseId == operation.Id && q.QuoteId == s.QuoteId &&
                q.QuoteOptionId == s.AcceptedOptionId && q.IsPrimary && q.Status == "ACCEPTED"))
            .OrderByDescending(s => s.CommercialRevision).Take(2).ToArrayAsync(ct);
        return snapshots.Length == 0 || snapshots.Length == 2 && snapshots[0].CommercialRevision == snapshots[1].CommercialRevision
            ? null : snapshots[0];
    }
    public static async Task<bool> CurrentAsync(OperationsDbContext db, OperationsCase operation, OperationsRoutingExecution route, CancellationToken ct)
    {
        if ((await CurrentSnapshotAsync(db,operation,ct) ?? Guid.Empty) != route.SnapshotId ||
            route.Fingerprint != OperationsRoutingExecutionPolicy.Fingerprint(operation,route.SnapshotId)) return false;
        var plan = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
        if (plan is null || plan.Stages is null || plan.RequiresReview) return false;
        var hubs = plan.Stages.Where(s=>s.HubServiceLineId.HasValue).Select(s=>s.HubServiceLineId!.Value).Distinct().ToArray();
        return hubs.Length == await db.CaseServiceLines.CountAsync(s=>s.CaseId==operation.Id && (!s.RequiresPricingReview ||
            s.ReviewStatus == "RESOLVED_NO_PRICE_CHANGE" || s.ReviewStatus == "RESOLVED_MODIFIED") && hubs.Contains(s.Id),ct);
    }
    public static async Task<bool> TeamsValidAsync(OperationsDbContext db, Guid company, IEnumerable<Guid> teamIds, CancellationToken ct)
    {
        var ids = teamIds.Distinct().ToArray();
        var teams = await db.Teams.AsNoTracking().Where(t => ids.Contains(t.Id) && t.CompanyId == company && t.IsActive).ToArrayAsync(ct);
        return teams.Length == ids.Length && teams.All(t => !OperationsOriginRouting.IsRetiredTeam(t.DepartmentCode,t.Name));
    }
    public static async Task<Guid?> AssignOperatorAsync(OperationsDbContext db, OperationsCase operation,
        OperationsRoutingExecutionStage stage, Guid actor, IOperationsAssignmentEligibility? eligibility, CancellationToken ct, Guid? preferOperator = null)
    {
        if (eligibility is null) return await RecordPendingOperatorAsync(db, stage, actor, "AUTH_UNAVAILABLE", ct);
        var key = operation.CompanyId.ToString("N") + ":routing-operators";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var members = (await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == stage.TeamId && m.IsAvailable &&
            !m.IsSupervisor && m.CapacityPoints > 0 && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId)
            .ToArrayAsync(ct)).Where(m => !OperationsTeamResponsibility.IsLeadership(m.RoleCode)).ToArray();
        var availablePreferred = preferOperator.HasValue && await db.TeamMembers.AnyAsync(m => m.TeamId == stage.TeamId &&
            m.UserId == preferOperator && m.IsAvailable && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId, ct);
        if (members.Length == 0 && !availablePreferred)
            return await RecordPendingOperatorAsync(db, stage, actor, "NO_AVAILABLE_MEMBER", ct);
        members = members.Where(m => m.UserId != preferOperator).ToArray();
        var users = members.Select(m => m.UserId).ToArray();
        var legacy = await db.StageAssignments.AsNoTracking().Where(a => a.ReleasedAtUtc == null && users.Contains(a.UserId) &&
            a.CaseStage.Case.CompanyId == operation.CompanyId && a.CaseStage.Case.Status != "CANCELLED" &&
            a.CaseStage.Case.Status != "COMPLETED" && a.CaseStage.Status != "COMPLETED" && a.CaseStage.Status != "SKIPPED")
            .GroupBy(a => a.UserId).Select(g => new { User = g.Key, Points = g.Sum(a => a.AssignedPoints) }).ToDictionaryAsync(x => x.User, x => x.Points, ct);
        var dynamicLoad = await (from owner in db.RoutingExecutionStages.AsNoTracking()
            join c in db.Cases.AsNoTracking() on owner.CaseId equals c.Id
            where owner.CaseId != operation.Id && (owner.State == "READY" || owner.State == "IN_PROGRESS") && owner.AssigneeId.HasValue &&
                users.Contains(owner.AssigneeId.Value) && c.CompanyId == operation.CompanyId &&
                c.Status != "CANCELLED" && c.Status != "COMPLETED"
            group c by owner.AssigneeId!.Value into pool
            select new { User = pool.Key, Points = pool.Sum(c => c.ComplexityPoints) }).ToDictionaryAsync(x => x.User, x => x.Points, ct);
        var candidates = members.Select(m => new AperturePoolMember(stage.TeamId, m.UserId, m.CapacityPoints,
            legacy.GetValueOrDefault(m.UserId) + dynamicLoad.GetValueOrDefault(m.UserId), 0)).ToList();
        try
        {
            if (availablePreferred && await eligibility.IsEligibleAsync(preferOperator!.Value, ct))
                return preferOperator;
            while (OperationsDualPoolScoring.SelectSingle(candidates, operation.ComplexityPoints) is { } candidate)
            {
                if (await eligibility.IsEligibleAsync(candidate.UserId, ct)) return candidate.UserId;
                candidates.Remove(candidate);
            }
        }
        catch (HttpRequestException) { return await RecordPendingOperatorAsync(db, stage, actor, "AUTH_UNAVAILABLE", ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return await RecordPendingOperatorAsync(db, stage, actor, "AUTH_UNAVAILABLE", ct); }
        return await RecordPendingOperatorAsync(db, stage, actor, "NO_AUTHORIZED_MEMBER", ct);
    }

    private const string AssignmentPendingAction = "operations.routing.operator.pending";

    public static async Task<string?> PendingOperatorReasonAsync(OperationsDbContext db, Guid caseId, Guid stageId, CancellationToken ct)
    {
        var stage = JsonSerializer.Serialize(new { routingStageId = stageId });
        var payload = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == caseId &&
            a.ActionCode == AssignmentPendingAction && a.AfterJson != null && EF.Functions.JsonContains(a.AfterJson, stage)).OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id)
            .Select(a => a.AfterJson).FirstOrDefaultAsync(ct);
        return payload is null ? null : JsonNode.Parse(payload)?["reason"]?.GetValue<string>();
    }

    private static async Task<Guid?> RecordPendingOperatorAsync(OperationsDbContext db, OperationsRoutingExecutionStage stage,
        Guid actor, string reason, CancellationToken ct)
    {
        if (await PendingOperatorReasonAsync(db, stage.CaseId, stage.Id, ct) != reason)
            OperationsAuditWriter.Case(db, stage.CaseId, null, actor, AssignmentPendingAction, null, new { routingStageId = stage.Id, stage.TeamId, reason });
        return null;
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
        var route = await db.RoutingExecutions.Where(r => r.CaseId == operation.Id).Select(r => r.State).SingleOrDefaultAsync(ct);
        var stages = await db.CaseStages.Where(s => s.CaseId == operation.Id).ToListAsync(ct);
        if (operation.Status is "CANCELLED" or "COMPLETED" ||
            !stages.Any(s => s.DepartmentCode == "DOCUMENTACION" && s.Status == "COMPLETED") ||
            stages.Any(s => s.DepartmentCode == "FINANZAS" || s.Status is not ("COMPLETED" or "SKIPPED"))) return;
        if (route is null
            ? !OperationsTransportOwnership.TransitSatisfied(operation, stages) ||
              !stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) == operation.DestinationCountryCode &&
                  s.Status == "COMPLETED")
            : route != "COMPLETED") return;
        if (await OperationsTransitCommercialGate.BlockerAsync(db, operation, new(AllCosts: true), ct) is not null) return;

        var finance = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "FINANZAS", Status = "PENDING" };
        db.CaseStages.Add(finance);
        OperationsAuditWriter.Case(db,operation.Id,finance.Id,actor,"operations.workflow.stage.queued",null,new {finance.DepartmentCode});
        await db.SaveChangesAsync(ct);
    }
}
