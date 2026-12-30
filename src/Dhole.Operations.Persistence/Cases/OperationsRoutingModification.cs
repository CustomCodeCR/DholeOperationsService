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
        OpeningRoutingPlan routing, Guid actor, IOperationsAssignmentEligibility eligibility, CancellationToken ct, bool planning = false,
        (Guid Before, Guid After)? polCorrection = null)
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
        var definitions = plan.Stages.ToArray();
        if (planning && definitions.FirstOrDefault() is { Kind: "ORIGIN" } origin &&
            sequential.FirstOrDefault() is { Kind: "ORIGIN" } existingOrigin &&
            JsonSerializer.Deserialize<DynamicRoutingStage>(existingOrigin.PlanJson) is { } oldOrigin &&
            oldOrigin.Country == origin.Country && oldOrigin.TeamId == origin.TeamId &&
            oldOrigin.Department == origin.Department && oldOrigin.Transport == origin.Transport && oldOrigin.Shipment == origin.Shipment &&
            (existingOrigin.Status != "COMPLETED" || oldOrigin.LocationId == origin.LocationId ||
                polCorrection == (oldOrigin.LocationId, origin.LocationId)))
        {
            definitions[0] = origin with { Id = existingOrigin.PlanStageId };
            for (var index = 1; index < definitions.Length; index++)
                if (definitions[index].PreviousStageId == origin.Id)
                    definitions[index] = definitions[index] with { PreviousStageId = existingOrigin.PlanStageId };
        }
        var fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, routing.SnapshotId);
        if (planning && route.Fingerprint == fingerprint && route.SnapshotId == routing.SnapshotId &&
            stages.Select(s => s.PlanStageId).SequenceEqual(definitions.Select(d => d.Id)) &&
            JsonNode.DeepEquals(JsonNode.Parse(route.PlanJson), JsonSerializer.SerializeToNode(plan with { Stages = definitions })))
            return null;
        var proposedSequence = definitions.Where(s => s.Kind != OperationsDynamicRoutingPlan.Transversal).ToArray();
        if (sequential.Skip(completed.Length).Any(s => s.Status == "COMPLETED") || proposedSequence.Length < completed.Length)
            return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
        for (var index = 0; index < completed.Length; index++)
        {
            var row = completed[index];
            var old = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!;
            var next = proposedSequence[index];
            if (row.PlanStageId != next.Id || row.Sequence != next.Sequence || old.Transport != next.Transport ||
                old.Shipment != next.Shipment || old.HubServiceLineId != next.HubServiceLineId)
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            definitions[next.Sequence - 1] = old.Kind == "ORIGIN" && polCorrection == (old.LocationId, next.LocationId)
                ? old with { LocationId = next.LocationId, LocationLabel = next.LocationLabel } : old;
        }

        var active = sequential.SingleOrDefault(s => s.Status is "READY" or "IN_PROGRESS");
        var pending = stages.Except(completed).ToArray();
        var nextId = proposedSequence.ElementAtOrDefault(completed.Length)?.Id;
        var retained = new Dictionary<Guid, OperationsRoutingExecutionStage>();
        foreach (var row in pending)
        {
            var definition = definitions.FirstOrDefault(d => d.Id == row.PlanStageId);
            if (planning && definition is null && row is { Kind: "TRANSIT", Status: "PENDING" } &&
                JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson) is { } oldTransit)
                definition = definitions.SingleOrDefault(d => d.Kind == OperationsDynamicRoutingPlan.Transversal &&
                    d.LocationId == oldTransit.LocationId && d.TeamId == oldTransit.TeamId && d.Transport == oldTransit.Transport &&
                    stages.All(s => s.PlanStageId != d.Id));
            if (planning && definition is null && row is { Kind: "DESTINATION", Status: "PENDING" } &&
                JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson) is { } oldEntry)
                definition = definitions.SingleOrDefault(d => d.Kind == "HUB" && d.LocationRole == "POE" &&
                    d.LocationId == oldEntry.LocationId && d.LegId == oldEntry.LegId &&
                    d.TeamId == row.TeamId && d.Department == row.DepartmentCode &&
                    stages.All(s => s.PlanStageId != d.Id));
            var isActive = route.State == "ACTIVE" && definition?.Id == nextId;
            if (row.Kind == OperationsDynamicRoutingPlan.Transversal && row.Status != "PENDING" &&
                (definition is null || !planning && definition.Sequence != row.Sequence || definition.TeamId != row.TeamId ||
                    definition.Department != row.DepartmentCode))
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            if (row == active && definition is null &&
                ReadChecks(row).Any(c => c.ActualAt.HasValue))
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            if (definition is not null && (planning || row.Sequence == definition.Sequence) && row.TeamId == definition.TeamId &&
                row.DepartmentCode == definition.Department && (row != active || isActive))
                retained.Add(definition.Id, row);
        }
        var protectedLegs = stages
            .Where(s => s.Status == "COMPLETED" || s.Kind == OperationsDynamicRoutingPlan.Transversal && s.Status == "IN_PROGRESS" ||
                ReadChecks(s).Any(c => c.ActualAt.HasValue))
            .Select(s => JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)?.LegId).OfType<Guid>().ToHashSet();
        var firstSegment = previousPlan.Segments.FirstOrDefault();
        if (!previousPlan.Segments.Where(s => protectedLegs.Contains(s.Id))
            .Select(s => s == firstSegment && polCorrection is { } correction && s.FromLocationId == correction.Before
                ? s with { FromLocationId = correction.After } : s)
            .SequenceEqual(plan.Segments.Where(s => protectedLegs.Contains(s.Id))))
            return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";

        object Describe(OperationsRoutingExecutionStage stage) =>
            new { stage.Id, stage.PlanStageId, stage.Sequence, stage.Kind, stage.DepartmentCode, stage.TeamId, stage.AssigneeId, stage.Status };
        var before = stages.Select(Describe).ToArray();
        var retired = pending.Where(s => !retained.ContainsValue(s)).ToArray();
        foreach (var row in retired) { row.Status = "SUPERSEDED"; row.Version++; }
        var moved = retained.Where(pair => pair.Value.Sequence != definitions.Single(d => d.Id == pair.Key).Sequence)
            .ToDictionary(pair => pair.Value, pair => pair.Value.Status);
        // Release occupied sequence slots before moving retained instances or inserting new ones.
        foreach (var row in moved.Keys) row.Status = "SUPERSEDED";
        if (retired.Length > 0 || moved.Count > 0) await db.SaveChangesAsync(ct);
        foreach (var (row, status) in moved) row.Status = status;

        var changedTeams = retired.Select(s => s.TeamId).OfType<Guid>().ToHashSet();
        var now = DateTimeOffset.UtcNow;
        var live = new List<OperationsRoutingExecutionStage>(completed);
        for (var index = 0; index < definitions.Length; index++)
        {
            var definition = definitions[index];
            if (completed.SingleOrDefault(s => s.PlanStageId == definition.Id) is { } executed)
            {
                var detailsJson = JsonSerializer.Serialize(definition);
                if (executed.PlanJson != detailsJson && definition.Kind == "ORIGIN" && polCorrection is not null)
                {
                    executed.PlanJson = detailsJson;
                    executed.Version++;
                }
                continue;
            }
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
                definition = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)! with { Sequence = definition.Sequence };
                definitions[index] = definition;
            }
            var details = JsonSerializer.Serialize(definition);
            var checks = row.Kind == OperationsDynamicRoutingPlan.Transversal && row.Status != "PENDING" && !added
                ? row.ChecklistJson : JsonSerializer.Serialize(OperationsRoutingExecutionPolicy.ReconcileChecklist(ReadChecks(row),
                OperationsRoutingExecutionPolicy.Checklist(definition, routing.Commercial, routing.Services)));
            var changed = added || moved.ContainsKey(row) || row.PlanStageId != definition.Id || !JsonNode.DeepEquals(JsonNode.Parse(row.PlanJson), JsonNode.Parse(details)) ||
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
                if (assignee is null || !planning)
                    row.AssigneeId = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, row, eligibility, ct,
                        assignee ?? active?.AssigneeId);
                changed |= row.AssigneeId != assignee;
            }
            if (changed)
            {
                row.PlanStageId = definition.Id;
                row.Sequence = definition.Sequence;
                row.Kind = definition.Kind;
                row.PlanJson = details;
                row.ChecklistJson = checks;
                if (!added) row.Version++;
                changedTeams.Add(row.TeamId!.Value);
            }
            live.Add(row);
        }

        if (route.State == "ACTIVE" && live.All(s => s.Status == "COMPLETED" || s.Kind == OperationsDynamicRoutingPlan.Transversal)) route.State = "COMPLETED";
        plan = plan with { Stages = definitions, ParticipatingTeamIds = definitions.Select(d => d.TeamId!.Value).Distinct().ToArray() };
        var planJson = JsonSerializer.Serialize(plan);
        if (changedTeams.Count == 0 && route.Fingerprint == fingerprint &&
            JsonNode.DeepEquals(JsonNode.Parse(route.PlanJson), JsonNode.Parse(planJson))) return null;
        route.PlanJson = planJson;
        route.Fingerprint = fingerprint;
        route.SnapshotId = routing.SnapshotId;
        route.Version++;
        OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.routing.modification.applied",
            new { stages = before, previousPlan.Segments },
            new { stages = live.Select(Describe).ToArray(), plan.Segments, plan.OpeningWarnings, route.Version });
        await NotifyAsync(db, operation, route.Version, changedTeams, live.Concat(retired), eligibility, ct);
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id })));
        if (!planning)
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
