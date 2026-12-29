using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsRoutingModification
{
    // Call under the case lock, in the same transaction as the operational edit.
    public static async Task<string?> ApplyAsync(OperationsDbContext db, OperationsCase operation,
        OpeningRoutingPlan routing, Guid actor, IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == operation.Id, ct);
        if (route is null) return null;
        if (route.State == "COMPLETED") return "ROUTING_ALREADY_COMPLETED";
        var plan = routing.Plan with { CaseVersion = operation.Version };
        if (plan.RequiresReview || routing.Commercial is null || plan.Stages.Length == 0 ||
            !await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, plan.ParticipatingTeamIds, ct))
            return "ROUTING_PLAN_REVIEW_REQUIRED";

        var previousPlan = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson)!;
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        var sequential = stages.Where(s => s.Kind != OperationsDynamicRoutingPlan.Transversal).ToArray();
        var completed = sequential.TakeWhile(s => s.Status == "COMPLETED").ToArray();
        var proposedSequence = plan.Stages.Where(s => s.Kind != OperationsDynamicRoutingPlan.Transversal).ToArray();
        if (sequential.Skip(completed.Length).Any(s => s.Status == "COMPLETED") || proposedSequence.Length < completed.Length)
            return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
        var definitions = plan.Stages.ToArray();
        for (var index = 0; index < completed.Length; index++)
        {
            var row = completed[index];
            var old = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!;
            var next = proposedSequence[index];
            if (row.PlanStageId != next.Id || row.Sequence != next.Sequence || old.Transport != next.Transport ||
                old.Shipment != next.Shipment || old.HubServiceLineId != next.HubServiceLineId)
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            definitions[next.Sequence - 1] = old;
        }

        var active = sequential.SingleOrDefault(s => s.Status is "READY" or "IN_PROGRESS");
        var pending = stages.Except(completed).ToArray();
        var nextId = proposedSequence.ElementAtOrDefault(completed.Length)?.Id;
        var retained = new Dictionary<Guid, OperationsRoutingExecutionStage>();
        foreach (var row in pending)
        {
            var definition = definitions.FirstOrDefault(d => d.Id == row.PlanStageId);
            var isActive = route.State == "ACTIVE" && definition?.Id == nextId;
            if (row.Kind == OperationsDynamicRoutingPlan.Transversal && row.Status != "PENDING" &&
                (definition is null || definition.Sequence != row.Sequence || definition.TeamId != row.TeamId ||
                    definition.Department != row.DepartmentCode))
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            if (row == active && definition is null &&
                ReadChecks(row).Any(c => c.ActualAt.HasValue))
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            if (definition is not null && row.Sequence == definition.Sequence && row.TeamId == definition.TeamId &&
                row.DepartmentCode == definition.Department && (row != active || isActive))
                retained.Add(row.PlanStageId, row);
        }
        var protectedLegs = stages
            .Where(s => s.Status == "COMPLETED" || s.Kind == OperationsDynamicRoutingPlan.Transversal && s.Status == "IN_PROGRESS" ||
                ReadChecks(s).Any(c => c.ActualAt.HasValue))
            .Select(s => JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)?.LegId).OfType<Guid>().ToHashSet();
        if (!previousPlan.Segments.Where(s => protectedLegs.Contains(s.Id))
            .SequenceEqual(plan.Segments.Where(s => protectedLegs.Contains(s.Id))))
            return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";

        object Describe(OperationsRoutingExecutionStage stage) =>
            new { stage.Id, stage.PlanStageId, stage.Sequence, stage.Kind, stage.DepartmentCode, stage.TeamId, stage.AssigneeId, stage.Status };
        var before = stages.Select(Describe).ToArray();
        var retired = pending.Where(s => !retained.ContainsKey(s.PlanStageId)).ToArray();
        foreach (var row in retired) { row.Status = "SUPERSEDED"; row.Version++; }
        if (retired.Length > 0) await db.SaveChangesAsync(ct);

        var changedTeams = retired.Select(s => s.TeamId).OfType<Guid>().ToHashSet();
        var now = DateTimeOffset.UtcNow;
        var live = new List<OperationsRoutingExecutionStage>(completed);
        for (var index = 0; index < definitions.Length; index++)
        {
            var definition = definitions[index];
            if (completed.Any(s => s.PlanStageId == definition.Id)) continue;
            var previous = definitions.Take(index).LastOrDefault(s => s.Kind != OperationsDynamicRoutingPlan.Transversal);
            if (definition.Kind != OperationsDynamicRoutingPlan.Transversal)
                definition = definition with { PreviousStageId = previous?.Id,
                    RequiresTeamTransfer = previous is not null && previous.TeamId != definition.TeamId };
            definitions[index] = definition;
            var added = !retained.TryGetValue(definition.Id, out var row);
            if (row is null)
            {
                row = new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = definition.Id,
                    Sequence = definition.Sequence, Kind = definition.Kind, DepartmentCode = definition.Department,
                    TeamId = definition.TeamId };
                db.Set<OperationsCaseStage>().Add(row);
            }
            if (!added && row.Kind == OperationsDynamicRoutingPlan.Transversal && row.Status != "PENDING")
            {
                definitions[index] = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!;
                live.Add(row);
                continue;
            }
            var details = JsonSerializer.Serialize(definition);
            var checks = JsonSerializer.Serialize(OperationsRoutingExecutionPolicy.ReconcileChecklist(ReadChecks(row),
                OperationsRoutingExecutionPolicy.Checklist(definition, routing.Commercial, routing.Services)));
            var changed = added || !JsonNode.DeepEquals(JsonNode.Parse(row.PlanJson), JsonNode.Parse(details)) ||
                !JsonNode.DeepEquals(JsonNode.Parse(row.ChecklistJson), JsonNode.Parse(checks));

            if (route.State == "ACTIVE" && definition.Id == nextId)
            {
                var assignee = row.AssigneeId;
                if (row != active)
                {
                    row.Status = "READY";
                    row.StartedAtUtc = now;
                    changed = true;
                }
                row.AssigneeId = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, row, eligibility, ct,
                        assignee ?? active?.AssigneeId);
                changed |= row.AssigneeId != assignee;
            }
            if (changed)
            {
                row.PlanJson = details;
                row.ChecklistJson = checks;
                if (!added) row.Version++;
                changedTeams.Add(row.TeamId!.Value);
            }
            live.Add(row);
        }

        if (route.State == "ACTIVE" && live.All(s => s.Status == "COMPLETED" || s.Kind == OperationsDynamicRoutingPlan.Transversal)) route.State = "COMPLETED";
        plan = plan with { Stages = definitions, ParticipatingTeamIds = definitions.Select(d => d.TeamId!.Value).Distinct().ToArray() };
        route.PlanJson = JsonSerializer.Serialize(plan);
        route.Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, routing.SnapshotId);
        route.SnapshotId = routing.SnapshotId;
        route.Version++;
        OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.routing.modification.applied",
            new { stages = before, previousPlan.Segments },
            new { stages = live.Select(Describe).ToArray(), plan.Segments, route.Version });
        await NotifyAsync(db, operation, route.Version, changedTeams, live.Concat(retired), eligibility, ct);
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, operation.CompanyId, version = operation.Version })));
        await db.SaveChangesAsync(ct);
        if (route.State == "COMPLETED") await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, actor, ct);
        return null;
    }

    private static RoutingExecutionCheck[] ReadChecks(OperationsRoutingExecutionStage stage) =>
        JsonSerializer.Deserialize<RoutingExecutionCheck[]>(stage.ChecklistJson) ?? [];

    private static async Task NotifyAsync(OperationsDbContext db, OperationsCase operation, long routeVersion,
        HashSet<Guid> changedTeams, IEnumerable<OperationsRoutingExecutionStage> stages,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        var supervisors = await db.TeamMembers.AsNoTracking().Where(m => changedTeams.Contains(m.TeamId) &&
            m.Team.IsActive && m.Team.CompanyId == operation.CompanyId)
            .Select(m => new { m.UserId, m.IsSupervisor, m.RoleCode }).ToArrayAsync(ct);
        var recipients = supervisors.Where(m => m.IsSupervisor || OperationsTeamResponsibility.IsLeadership(m.RoleCode))
            .Select(m => m.UserId).Concat(stages.Where(s => s.TeamId.HasValue && changedTeams.Contains(s.TeamId.Value))
                .Select(s => s.AssigneeId).OfType<Guid>()).Distinct();
        foreach (var user in recipients)
        {
            bool eligible;
            try { eligible = await eligibility.IsEligibleAsync(user, ct); }
            catch (HttpRequestException) { continue; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { continue; }
            if (eligible)
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateRoutingChangedNotification(operation.Id, operation.Idtra, routeVersion, user));
        }
    }
}
