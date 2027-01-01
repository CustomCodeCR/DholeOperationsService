using Dhole.Operations.Application.Cases;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        OperationsRoutingExecutionStage stage, IOperationsAssignmentEligibility? eligibility, CancellationToken ct, Guid? preferOperator = null)
    {
        if (eligibility is null) return await RecordPendingOperatorAsync(db, stage, "AUTH_UNAVAILABLE", ct);
        var key = operation.CompanyId.ToString("N") + ":routing-operators";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var members = (await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == stage.TeamId && m.IsAvailable &&
            !m.IsSupervisor && m.CapacityPoints > 0 && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId)
            .ToArrayAsync(ct)).Where(m => !OperationsTeamResponsibility.IsLeadership(m.RoleCode)).ToArray();
        var availablePreferred = preferOperator.HasValue && await db.TeamMembers.AnyAsync(m => m.TeamId == stage.TeamId &&
            m.UserId == preferOperator && m.IsAvailable && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId, ct);
        if (members.Length == 0 && !availablePreferred)
            return await RecordPendingOperatorAsync(db, stage, "NO_AVAILABLE_MEMBER", ct);
        members = members.Where(m => m.UserId != preferOperator).ToArray();
        var users = members.Select(m => m.UserId).ToArray();
        var legacy = await db.StageAssignments.AsNoTracking().Where(a => a.ReleasedAtUtc == null && users.Contains(a.UserId) &&
            a.CaseStage.Case.CompanyId == operation.CompanyId && a.CaseStage.Case.Status != "CANCELLED" &&
            a.CaseStage.Case.Status != "COMPLETED" && a.CaseStage.Status != "COMPLETED" && a.CaseStage.Status != "SKIPPED")
            .GroupBy(a => a.UserId).Select(g => new { User = g.Key, Points = g.Sum(a => a.AssignedPoints) }).ToDictionaryAsync(x => x.User, x => x.Points, ct);
        var dynamicLoad = await (from owner in db.RoutingExecutionStages.AsNoTracking()
            join c in db.Cases.AsNoTracking() on owner.CaseId equals c.Id
            where owner.CaseId != operation.Id && (owner.Status == "READY" || owner.Status == "IN_PROGRESS") && owner.AssigneeId.HasValue &&
                users.Contains(owner.AssigneeId.Value) && c.CompanyId == operation.CompanyId &&
                c.Status != "CANCELLED" && c.Status != "COMPLETED"
            group c by owner.AssigneeId!.Value into pool
            select new { User = pool.Key, Points = pool.Sum(c => c.ComplexityPoints) }).ToDictionaryAsync(x => x.User, x => x.Points, ct);
        var candidates = members.Select(m => new AperturePoolMember(stage.TeamId!.Value, m.UserId, m.CapacityPoints,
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
        catch (HttpRequestException) { return await RecordPendingOperatorAsync(db, stage, "AUTH_UNAVAILABLE", ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return await RecordPendingOperatorAsync(db, stage, "AUTH_UNAVAILABLE", ct); }
        return await RecordPendingOperatorAsync(db, stage, "NO_AUTHORIZED_MEMBER", ct);
    }

    private const string AssignmentPendingAction = "operations.routing.operator.pending";

    public static async Task<string?> PendingOperatorReasonAsync(OperationsDbContext db, Guid caseId, Guid stageId, CancellationToken ct)
    {
        var payload = db.CaseAuditEntries.Local.LastOrDefault(a => a.CaseId == caseId &&
            a.CaseStageId == stageId && a.ActionCode == AssignmentPendingAction)?.AfterJson ??
            await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == caseId && a.CaseStageId == stageId &&
            a.ActionCode == AssignmentPendingAction).OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id)
            .Select(a => a.AfterJson).FirstOrDefaultAsync(ct);
        return payload is null ? null : JsonNode.Parse(payload)?["reason"]?.GetValue<string>();
    }

    private static async Task<Guid?> RecordPendingOperatorAsync(OperationsDbContext db, OperationsRoutingExecutionStage stage,
        string reason, CancellationToken ct)
    {
        if (await PendingOperatorReasonAsync(db, stage.CaseId, stage.Id, ct) != reason)
            OperationsAuditWriter.Case(db, stage.CaseId, stage.Id, null, AssignmentPendingAction, null, new { stage.TeamId, reason });
        return null;
    }

    public static (string Department, string Team)? StageCoverage(
        OperationsCase operation, DynamicRoutingPlan plan, DynamicRoutingStage stage)
    {
        if (stage.Kind is ("DESTINATION" or OperationsDynamicRoutingPlan.Transversal) &&
            plan.Stages is [{ Kind: "ORIGIN" }, { Kind: OperationsDynamicRoutingPlan.Transversal, LegId: not null }, { Kind: "DESTINATION" }])
            return null; // The Regional team owns stages in separate functional departments.
        if (stage.Kind == "DESTINATION" && OperationsDestinationCommonPolicy.RegionalCountry(stage.Country) &&
            stage.Department == OperationsItineraryPolicy.DestinationDepartment(stage.Country) &&
            plan.Segments.Any(s => s.Provisional && s.ToLocationId == stage.LocationId))
            return null; // Pending onward planning already has local destination ownership.
        if (stage.Kind is ("HUB" or "DESTINATION") && stage.Department == "COORDINACION_ORIGEN" &&
            stage.TeamName == OperationsOriginRouting.CentralAmericaTeam && plan.Stages.Any(s => s.Kind == "HUB" && s.LocationRole == "POE"))
            return (stage.Department, OperationsOriginRouting.CentralAmericaTeam);
        var leg = stage.LegId is Guid legId ? plan.Segments.FirstOrDefault(l => l.Id == legId) : null;
        if (stage.Kind == "ORIGIN") leg = plan.Segments.FirstOrDefault(l => l.FromLocationId == stage.LocationId);
        var from = leg?.FromCountry ?? operation.OriginCountryCode;
        var to = leg?.ToCountry ?? operation.DestinationCountryCode;
        var destination = plan.Segments.LastOrDefault()?.ToCountry ?? operation.DestinationCountryCode ?? to;
        var roadExportOrigin = stage.Kind == "ORIGIN" &&
            OperationsOriginRouting.IsCostaRicaRoadExport(operation.ModalityCode, stage.Country, destination);
        return OperationsOriginRouting.StageCoverage(stage.Kind, roadExportOrigin ? operation.ModalityCode : stage.Shipment,
            stage.Country, from, roadExportOrigin ? destination : to);
    }

    public static async Task RepairCoverageAsync(OperationsDbContext db, Guid caseId,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, bool roadOwnershipOnly = false,
        Guid? requiredOriginOperator = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OperationsChecklistSynchronizer.LockAsync(db, caseId, ct);
        var operation = await OperationsRoutingReconciliation.Active(db).SingleOrDefaultAsync(c => c.Id == caseId, ct);
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == caseId &&
            (r.State == "ACTIVE" || r.State == "PREPARED"), ct);
        if (operation is null || route is null || !roadOwnershipOnly && !await CurrentAsync(db, operation, route, ct)) return;
        var plan = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
        if (plan is null) return;
        if (roadOwnershipOnly && (operation.ModalityCode is not ("FTL" or "LTL") || plan.CaseId != caseId ||
            !plan.Stages.Any(s => s.Country == "CR"))) return;
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == caseId &&
            (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS" ||
             roadOwnershipOnly && (s.Status == "WAITING_ARRIVAL" || s.Status == "COMPLETED" && s.Kind == "ORIGIN")))
            .ToArrayAsync(ct);
        var teams = await db.Teams.AsNoTracking().Include(t => t.Members).Where(t => t.CompanyId == operation.CompanyId &&
            t.IsActive).ToArrayAsync(ct);
        var definitions = plan.Stages.ToArray();
        var changed = false;
        foreach (var row in stages)
        {
            var index = Array.FindIndex(definitions, s => s.Id == row.PlanStageId && s.Kind == row.Kind && s.Sequence == row.Sequence);
            if (index < 0) continue;
            var definition = definitions[index];
            if (roadOwnershipOnly && !(definition.Kind == "ORIGIN" && definition.Country == "CR" ||
                definition.Kind is ("DESTINATION" or "REGIONAL") && definition.Country is ("CR" or "PA") ||
                definition.Kind == "HUB" && definition.Country == "PA")) continue;
            var required = definition is { Kind: "ORIGIN", Country: "CR" } ? requiredOriginOperator : null;
            if (requiredOriginOperator.HasValue && !required.HasValue) continue;
            var needsOperator = row.Status is "READY" or "IN_PROGRESS" ||
                roadOwnershipOnly && row.Kind == "ORIGIN" && row.Status == "COMPLETED" && row.AssigneeId.HasValue;
            if (required.HasValue && !needsOperator) return;
            if (StageCoverage(operation, plan, definition) is not { } coverage ||
                coverage.Department != "COORDINACION_ORIGEN" && row.DepartmentCode == coverage.Department &&
                    teams.Any(t => t.Id == row.TeamId && t.DepartmentCode == coverage.Department) &&
                    row.TeamId == definition.TeamId && (!needsOperator || row.AssigneeId.HasValue) ||
                teams.Where(t => t.DepartmentCode == coverage.Department && t.Name == coverage.Team).Take(2).ToArray()
                    is not [var team] || row.TeamId == team.Id && row.DepartmentCode == coverage.Department &&
                    definition.TeamId == team.Id && definition.Department == coverage.Department &&
                    (!roadOwnershipOnly || !needsOperator || row.AssigneeId is Guid current &&
                        team.Members.Any(m => m.UserId == current) && (!required.HasValue || current == required))) continue;
            if (required is Guid candidate && (coverage.Team != OperationsOriginRouting.CentralAmericaTeam ||
                !team.Members.Any(m => m.UserId == candidate && m.IsAvailable) ||
                !await eligibility.IsEligibleAsync(candidate, ct)))
                throw new InvalidOperationException("The requested operator is not eligible in the Regional pool.");

            var before = new { row.TeamId, row.DepartmentCode, row.AssigneeId };
            row.TeamId = team.Id;
            row.DepartmentCode = coverage.Department;
            if (needsOperator)
            {
                // This command repairs the requested case with its verified Regional operator.
                row.AssigneeId = required ?? await AssignOperatorAsync(db, operation, row, eligibility, ct, before.AssigneeId);
                if (row.AssigneeId is null && (roadOwnershipOnly ||
                    await PendingOperatorReasonAsync(db, caseId, row.Id, ct) == "AUTH_UNAVAILABLE"))
                    return;
            }
            foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == row.Id &&
                (t.Status == "PENDING" || t.Status == "IN_PROGRESS") &&
                (t.OwnerTeamId == null || t.OwnerTeamId == before.TeamId)).ToArrayAsync(ct))
            {
                if (task.OwnerTeamId.HasValue) task.OwnerTeamId = team.Id;
                if (task.AssignedUserId.HasValue && !team.Members.Any(m => m.UserId == task.AssignedUserId))
                    task.AssignedUserId = null;
                task.Version++;
                task.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
            row.Version++;
            definitions[index] = definition with { Department = row.DepartmentCode, TeamId = team.Id, TeamName = team.Name };
            OperationsAuditWriter.Case(db, caseId, row.Id, null, "operations.routing.coverage.repaired",
                before, new { row.TeamId, row.DepartmentCode, row.AssigneeId });
            if (row.AssigneeId is Guid assignee && assignee != before.AssigneeId)
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowAssignedNotification(
                    caseId, operation.Idtra, row.DepartmentCode, row.Id, assignee));
            changed = true;
        }
        if (!changed) return;

        for (var index = 0; index < definitions.Length; index++)
        {
            var stage = definitions[index];
            definitions[index] = stage with
            {
                RequiresTeamTransfer = index > 0 && definitions[index - 1].TeamId != stage.TeamId
            };
            if (stages.SingleOrDefault(s => s.PlanStageId == stage.Id) is { } row &&
                !JsonNode.DeepEquals(JsonNode.Parse(row.PlanJson), JsonSerializer.SerializeToNode(definitions[index])))
            {
                row.PlanJson = JsonSerializer.Serialize(definitions[index]);
                if (row.Version == db.Entry(row).Property(s => s.Version).OriginalValue) row.Version++;
            }
        }
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        route.Version++;
        route.PlanJson = JsonSerializer.Serialize(plan with { CaseVersion = operation.Version, Stages = definitions,
            ParticipatingTeamIds = definitions.Select(s => s.TeamId).OfType<Guid>().Distinct().ToArray() });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, companyId = operation.CompanyId })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
            JsonSerializer.Serialize(new { caseId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task RetryOperatorAsync(OperationsDbContext db, Guid caseId, IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OperationsChecklistSynchronizer.LockAsync(db, caseId, ct);
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == caseId && r.State == "ACTIVE", ct);
        var stage = await db.RoutingExecutionStages.SingleOrDefaultAsync(s => s.CaseId == caseId && s.Kind != OperationsDynamicRoutingPlan.Transversal &&
            (s.Status == "READY" || s.Status == "IN_PROGRESS") && s.AssigneeId == null, ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == caseId && c.Status != "CANCELLED" && c.Status != "COMPLETED", ct);
        if (route is null || stage is null || operation is null || !await CurrentAsync(db, operation, route, ct)) return;
        stage.AssigneeId = await AssignOperatorAsync(db, operation, stage, eligibility, ct);
        if (!db.ChangeTracker.HasChanges()) return;
        stage.Version++;
        route.Version++;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (stage.AssigneeId.HasValue)
            OperationsAuditWriter.Case(db, caseId, stage.Id, operation.CreatedBy, "operations.routing.operator.recovered", null,
                new { routingStageId = stage.Id, stage.TeamId, stage.AssigneeId, source = "DISPATCH_POOL" });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, companyId = operation.CompanyId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    public static void AddStages(OperationsDbContext db, OperationsCase operation, IEnumerable<DynamicRoutingStage> stages,
        QuotedRoutingScope commercial, OperationsChecklistPolicy.Service[] services)
    {
        foreach (var stage in stages)
            db.Set<OperationsCaseStage>().Add(new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = stage.Id,
                Sequence = stage.Sequence, DepartmentCode= stage.Department, Kind = stage.Kind, TeamId = stage.TeamId!.Value,
                PlanJson = JsonSerializer.Serialize(stage),
                ChecklistJson = JsonSerializer.Serialize(OperationsRoutingExecutionPolicy.Checklist(stage, commercial, services)) });
    }

    public static async Task<string?> StartOpeningAsync(OperationsDbContext db, OperationsCase operation,
        OpeningRoutingPlan routing, Guid? actor, CancellationToken ct, IOperationsAssignmentEligibility? eligibility = null,
        bool reconcile = false, Guid? preserveOperator = null)
    {
        routing = routing with { Plan = routing.Plan.ForInitialTransfer() };
        var (blocker, legacy, assignments, preferred) =
            await InspectOpeningAsync(db, operation, routing, ct, reconcile, preserveOperator);
        if (blocker is not null) return blocker;
        foreach (var stage in legacy)
        {
            var previousStatus = stage.Status;
            foreach (var assignment in assignments.Where(a => a.CaseStageId == stage.Id))
                assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
            stage.Status = "SKIPPED";
            stage.Version++;
            OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.routing.recovered.legacy-stage",
                new { status = previousStatus, stage.TeamId, assignmentIds = assignments.Where(a => a.CaseStageId == stage.Id).Select(a => a.Id) },
                new { stage.Status, replacementTeamId = routing.Plan.Stages[0].TeamId });
        }
        var error = await SaveOpeningPlanAsync(db, operation, routing, actor, ct, reconcile: true);
        if (error is not null) return error;
        // An unchanged prepared plan can return without flushing the legacy state.
        await db.SaveChangesAsync(ct);
        return await ActivateAsync(db, operation, actor, ct, eligibility, preferred);
    }

    public static async Task<string?> OpeningBlockerAsync(OperationsDbContext db, OperationsCase operation,
        OpeningRoutingPlan routing, CancellationToken ct) =>
        (await InspectOpeningAsync(db, operation, routing, ct, false, null)).Blocker;

    private static async Task<(string? Blocker, OperationsCaseStage[] Stages,
        OperationsStageAssignment[] Assignments, Guid? Preferred)> InspectOpeningAsync(
        OperationsDbContext db, OperationsCase operation, OpeningRoutingPlan routing,
        CancellationToken ct, bool reconcile, Guid? preserveOperator)
    {
        if (routing.Plan.RequiresReview || routing.Commercial is null ||
            routing.Plan.Stages.FirstOrDefault(s => s.Kind != OperationsDynamicRoutingPlan.Transversal)?.TeamId is not Guid receiver)
            return ("ROUTING_PLAN_REVIEW_REQUIRED", [], [], null);
        if (!await TeamsValidAsync(db, operation.CompanyId, routing.Plan.ParticipatingTeamIds, ct))
            return ("ROUTING_TEAM_REVIEW_REQUIRED", [], [], null);
        if (await db.RoutingExecutions.AnyAsync(r => r.CaseId == operation.Id && r.State != "PREPARED", ct))
            return ("ROUTING_LEGACY_PROGRESS_REVIEW_REQUIRED", [], [], null);
        var future = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == operation.Id &&
            s.Status == "PENDING").ToArrayAsync(ct);
        foreach (var row in future)
        {
            var definition = routing.Plan.Stages.SingleOrDefault(p => p.Id == row.PlanStageId);
            if ((definition is null || row.Sequence != definition.Sequence || row.Kind != definition.Kind ||
                row.DepartmentCode != definition.Department || row.TeamId != definition.TeamId ||
                !ChecklistMatches(row, definition, routing)) && await HasProgressAsync(db, operation.Id, [row], ct))
                return ("ROUTING_FUTURE_STAGE_EVIDENCE:" + row.Id, [], [], null);
        }
        var legacy = await db.CaseStages.Where(s => s.CaseId == operation.Id &&
            s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS" &&
            s.Status != "SKIPPED" && s.Status != "CANCELLED").ToArrayAsync(ct);
        var legacyIds = legacy.Select(s => s.Id).ToArray();
        var assignments = await db.StageAssignments.Where(a => legacyIds.Contains(a.CaseStageId) && a.ReleasedAtUtc == null).ToArrayAsync(ct);
        if (!reconcile && assignments.Where(a => a.TeamId == receiver).Select(a => a.UserId).Distinct().ToArray() is [var existing] &&
            await db.TeamMembers.AnyAsync(m => m.TeamId == receiver && m.UserId == existing && m.IsAvailable, ct))
            preserveOperator = existing;
        var preservedStageIds = assignments.Where(a => a.UserId == preserveOperator && a.TeamId == receiver)
            .Select(a => (Guid?)a.CaseStageId).ToArray();
        if (legacy.Any(s => s.Status is not ("PENDING" or "WAITING_ARRIVAL" or "READY") ||
                s.StartedAtUtc.HasValue && (!reconcile || s.Status != "READY") || s.CompletedAtUtc.HasValue) ||
            !reconcile && (assignments.Any(a => a.UserId != preserveOperator && routing.Plan.ParticipatingTeamIds.Contains(a.TeamId)) ||
                await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId.HasValue && legacyIds.Contains(a.CaseStageId.Value) &&
                    !preservedStageIds.Contains(a.CaseStageId) &&
                    (a.ActionCode.Contains("manually") || a.ActionCode.Contains("manual") && a.ActionCode.Contains("assign")), ct)) ||
            reconcile && await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId.HasValue && legacyIds.Contains(a.CaseStageId.Value) &&
                (a.ActionCode.Contains("manual") && a.ActionCode.Contains("assign")) &&
                !preservedStageIds.Contains(a.CaseStageId), ct) ||
            await HasProgressAsync(db, operation.Id, legacy, ct, ignorePristineSkippedRules: true))
            return ("ROUTING_LEGACY_PROGRESS_REVIEW_REQUIRED", legacy, assignments, preserveOperator);
        foreach (var assignment in assignments)
        {
            if (preserveOperator == assignment.UserId && assignment.TeamId == receiver) continue;
            var evidence = JsonSerializer.Serialize(new { assignment.TeamId, assignment.UserId });
            if (!await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId == assignment.CaseStageId &&
                a.OccurredAtUtc >= assignment.AssignedAtUtc && a.ActionCode == "operations.stage.assigned" &&
                a.AfterJson != null && EF.Functions.JsonContains(a.AfterJson, evidence), ct))
                return ("ROUTING_LEGACY_ASSIGNMENT_REVIEW_REQUIRED", legacy, assignments, preserveOperator);
        }
        return (null, legacy, assignments, preserveOperator);
    }

    internal static async Task<bool> HasProgressAsync(OperationsDbContext db, Guid caseId,
        IReadOnlyCollection<OperationsCaseStage> stages, CancellationToken ct, bool ignorePristineSkippedRules = false)
    {
        var ids = stages.Select(s => s.Id).ToArray();
        if (ids.Length == 0) return false;
        return stages.Any(s => s.ManagementValidationPending || s.TransitTrackingJson != null || s.DestinationCommonJson != null ||
                s is OperationsRoutingExecutionStage routing &&
                (JsonSerializer.Deserialize<RoutingExecutionCheck[]>(routing.ChecklistJson) ?? []).Any(c => c.CompletedBy.HasValue)) ||
            await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId.HasValue && ids.Contains(a.CaseStageId.Value) &&
                (a.ActionCode == "operations.origin.weight.confirmed" || a.ActionCode == "operations.origin.planning.updated"), ct) ||
            await db.OriginProgress.AnyAsync(p => ids.Contains(p.CaseStageId) &&
                (p.Version > 1 || p.ActualDepartureAtUtc.HasValue || p.EvidenceStorageFileId.HasValue), ct) ||
            await db.CaseTasks.AnyAsync(t => t.CaseStageId.HasValue && ids.Contains(t.CaseStageId.Value) &&
                (t.RuleCode == null || t.Status != "PENDING" || t.AssignedUserId.HasValue) &&
                !(ignorePristineSkippedRules && t.RuleCode != null && t.Status == "SKIPPED" &&
                    t.CreatedBy == Guid.Empty && t.CompletedAtUtc == null && t.CompletedBy == null &&
                    t.AssignedUserId == null && (t.Details == null || t.Details == "")), ct) ||
            await db.CaseMilestones.AnyAsync(m => m.CaseStageId.HasValue && ids.Contains(m.CaseStageId.Value) && m.ActualAtUtc.HasValue, ct) ||
            await db.Documents.AnyAsync(d => d.CaseId == caseId && d.OwnerStageId.HasValue && ids.Contains(d.OwnerStageId.Value), ct) ||
            await db.InternalNotes.AnyAsync(n => n.CaseId == caseId && n.CaseStageId.HasValue && ids.Contains(n.CaseStageId.Value), ct) ||
            await db.ItineraryLegs.AnyAsync(l => l.CaseId == caseId && l.Status != "CANCELLED" &&
                (ids.Contains(l.TransitStageId) || l.DestinationStageId.HasValue && ids.Contains(l.DestinationStageId.Value)) &&
                (l.ActualDepartureAtUtc.HasValue || l.ActualArrivalAtUtc.HasValue || l.DestinationExecutionJson != null ||
                 l.DestinationDraftJson != null), ct);
    }

    internal static bool ChecklistMatches(OperationsRoutingExecutionStage stage, DynamicRoutingStage planned, OpeningRoutingPlan routing) =>
        ChecklistMatches(JsonSerializer.Deserialize<RoutingExecutionCheck[]>(stage.ChecklistJson) ?? [],
            OperationsRoutingExecutionPolicy.Checklist(planned, routing.Commercial!, routing.Services));

    private static bool ChecklistMatches(RoutingExecutionCheck[] saved, RoutingExecutionCheck[] expected)
    {
        var requirements = expected.Where(c => !OperationsChecklistPolicy.IsRecoveredOriginRule(c.Code))
            .Select(c => (c.Code, c.Blocking, c.TransitionOnly, c.RequiresActual)).ToHashSet();
        return requirements.IsSubsetOf(saved.Select(c => (c.Code, c.Blocking, c.TransitionOnly, c.RequiresActual))) &&
            saved.All(c => OperationsChecklistPolicy.IsRetiredRule(c.Code) || OperationsChecklistPolicy.IsRecoveredOriginRule(c.Code) || c.CompletedBy.HasValue || requirements.Contains((c.Code, c.Blocking, c.TransitionOnly, c.RequiresActual)));
    }

    public static async Task<string?> SaveOpeningPlanAsync(OperationsDbContext db, OperationsCase operation,
        OpeningRoutingPlan routing, Guid? actor, CancellationToken ct, bool reconcile = false)
    {
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == operation.Id, ct);
        var plan = routing.Plan.ForPlanning() with { CaseId = operation.Id, CaseVersion = operation.Version };
        var materialize = !plan.RequiresReview && plan.Stages.Length > 0 && routing.Commercial is not null;
        var prior = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED").ToArrayAsync(ct);
        if (route?.State == "COMPLETED") return "ROUTING_ALREADY_COMPLETED";
        if (route?.State == "ACTIVE")
        {
            if (!materialize || !OperationsRoutingExecutionPolicy.PrefixPreserved(prior, plan, reconcile))
                return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            if (!reconcile && JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson) is { } previousPlan)
            {
                var operatedLegs = prior.Where(s => s.Status is "READY" or "IN_PROGRESS" or "COMPLETED")
                    .Select(s => JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)?.LegId).OfType<Guid>().ToHashSet();
                if (!previousPlan.Segments.Where(s => operatedLegs.Contains(s.Id))
                    .SequenceEqual(plan.Segments.Where(s => operatedLegs.Contains(s.Id))))
                    return "ROUTING_EXECUTED_PREFIX_IMMUTABLE";
            }
            foreach (var ready in prior.Where(s => s.Status is "READY" or "IN_PROGRESS"))
            {
                var proposed = plan.Stages.Single(s => s.Id == ready.PlanStageId);
                var previous = JsonSerializer.Deserialize<RoutingExecutionCheck[]>(ready.ChecklistJson) ?? [];
                var current = OperationsRoutingExecutionPolicy.Checklist(proposed, routing.Commercial!, routing.Services);
                if (ChecklistMatches(previous, current)) continue;
                if (!reconcile) return "ROUTING_ACTIVE_CHECKLIST_REVIEW_REQUIRED";
                var evidence = previous.Where(c => c.CompletedBy.HasValue).ToDictionary(c => c.Code);
                if (current.Any(c => evidence.TryGetValue(c.Code, out var earlier) &&
                    (earlier.TransitionOnly != c.TransitionOnly || c.RequiresActual && !earlier.ActualAt.HasValue)))
                    return "ROUTING_ACTIVE_CHECKLIST_EVIDENCE_CONFLICT:" + ready.Id;
                ready.ChecklistJson = JsonSerializer.Serialize(current.Select(c =>
                    evidence.GetValueOrDefault(c.Code) is { } earlier ? c with { Evidence = earlier.Evidence,
                        CompletedBy = earlier.CompletedBy, CompletedAt = earlier.CompletedAt, ActualAt = earlier.ActualAt } : c)
                    .Concat(evidence.Values.Where(c => !current.Any(n => n.Code == c.Code))));
            }
        }
        var retainedPending = new HashSet<Guid>();
        if (reconcile)
        {
            foreach (var row in prior.Where(s => s.Status == "PENDING"))
            {
                var definition = plan.Stages.SingleOrDefault(p => p.Id == row.PlanStageId);
                if (materialize && definition is not null && row.Sequence == definition.Sequence && row.Kind == definition.Kind &&
                    row.DepartmentCode == definition.Department && row.TeamId == definition.TeamId &&
                    ChecklistMatches(row, definition, routing))
                {
                    retainedPending.Add(row.PlanStageId);
                    var details = JsonSerializer.Serialize(definition);
                    if (!JsonNode.DeepEquals(JsonNode.Parse(row.PlanJson), JsonNode.Parse(details)))
                    {
                        row.PlanJson = details;
                        row.Version++;
                    }
                }
                else if (await HasProgressAsync(db, operation.Id, [row], ct))
                    return "ROUTING_FUTURE_STAGE_EVIDENCE:" + row.Id;
            }
        }
        if (route is null)
        {
            route = new OperationsRoutingExecution { CaseId = operation.Id };
            db.RoutingExecutions.Add(route);
        }
        else
        {
            var previous = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
            var planUnchanged = previous is not null &&
                JsonNode.DeepEquals(JsonSerializer.SerializeToNode(previous with { CaseVersion = plan.CaseVersion }), JsonSerializer.SerializeToNode(plan));
            var pendingChecksUnchanged = prior.Where(row => row.Status == "PENDING").All(row =>
                materialize && plan.Stages.FirstOrDefault(s => s.Id == row.PlanStageId) is { } planned &&
                JsonNode.DeepEquals(JsonNode.Parse(row.ChecklistJson),
                    JsonSerializer.SerializeToNode(OperationsRoutingExecutionPolicy.Checklist(planned, routing.Commercial!, routing.Services))));
            if (route.Fingerprint == OperationsRoutingExecutionPolicy.Fingerprint(operation, routing.SnapshotId) &&
                planUnchanged && pendingChecksUnchanged && (!materialize ||
                    prior.Length == plan.Stages.Length && prior.All(row => plan.Stages.Any(p =>
                        p.Id == row.PlanStageId && p.Sequence == row.Sequence && p.TeamId == row.TeamId &&
                        p.Department == row.DepartmentCode && p.Kind == row.Kind)))) return null;

            // Release live sequence slots while retaining every superseded stage.
            foreach (var row in prior.Where(s => s.Status == "PENDING" && !retainedPending.Contains(s.PlanStageId))) { row.Status = "SUPERSEDED"; row.Version++; }
            await db.SaveChangesAsync(ct);
            route.Version++;
        }
        route.SnapshotId = routing.SnapshotId;
        route.Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, routing.SnapshotId);
        route.PlanJson = JsonSerializer.Serialize(plan);
        if (materialize)
            AddStages(db, operation, plan.Stages.Where(p => !retainedPending.Contains(p.Id) && !prior.Any(s =>
                s.Status is ("READY" or "IN_PROGRESS" or "COMPLETED") && s.PlanStageId == p.Id)), routing.Commercial!, routing.Services);
        OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.routing.plan.prepared", null,
            new { route.Version, route.State, plan.ReviewReasons, plan.OpeningWarnings });
        await db.SaveChangesAsync(ct);
        return null;
    }

    public static async Task<string?> ActivateAsync(OperationsDbContext db, OperationsCase operation, Guid? actor, CancellationToken ct,
        IOperationsAssignmentEligibility? eligibility = null, Guid? preserveOperator = null)
    {
        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == operation.Id,ct);
        if (route is null || route.State != "PREPARED") return "ROUTING_PLAN_NOT_PREPARED";
        if (!await CurrentAsync(db,operation,route,ct)) return "ROUTING_PLAN_REVIEW_REQUIRED";
        if (await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id && s.DepartmentCode != "APERTURAS" &&
            s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS" && s.Status != "SKIPPED" && s.Status != "CANCELLED",ct)) return "ROUTING_LEGACY_EXECUTION_EXISTS";
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        var first = stages.FirstOrDefault(s => s.Kind != OperationsDynamicRoutingPlan.Transversal);
        if (first is null || stages.Any(s => s.Status != "PENDING") ||
            !await TeamsValidAsync(db,operation.CompanyId,stages.Select(s=>s.TeamId!.Value),ct)) return "ROUTING_TEAM_REVIEW_REQUIRED";
        var now = DateTimeOffset.UtcNow;
        first.Status = "READY"; first.StartedAtUtc = now; first.Version++;
        first.AssigneeId = await AssignOperatorAsync(db, operation, first, eligibility, ct, preserveOperator);
        // External freight has no Origin handoff to activate transit monitoring.
        if (first.Kind != "ORIGIN")
            foreach (var monitoring in stages.TakeWhile(s => s.Id != first.Id))
            {
                monitoring.Status = "READY";
                monitoring.StartedAtUtc = now;
                monitoring.Version++;
                monitoring.AssigneeId = await AssignOperatorAsync(db, operation, monitoring, eligibility, ct);
            }
        route.State = "ACTIVE"; route.Version++;
        OperationsAuditWriter.Case(db,operation.Id,null,actor,"operations.routing.activated",null,
            new { routingStageId = first.Id,first.TeamId,first.AssigneeId, assignmentPending = first.AssigneeId is null, route.Version });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version+1, companyId = operation.CompanyId })));
        return null;
    }
    public static async Task StartTransversalTransitAsync(OperationsDbContext db, OperationsRoutingExecutionStage origin,
        DateTimeOffset departure, CancellationToken ct)
    {
        var candidates = await db.RoutingExecutionStages.Where(s => s.CaseId == origin.CaseId &&
            s.Kind == OperationsDynamicRoutingPlan.Transversal && s.Status == "PENDING").ToArrayAsync(ct);
        foreach (var stage in candidates)
        {
            if (JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson) is not { LegId: not null } plan) continue;
            stage.Status = "IN_PROGRESS";
            stage.StartedAtUtc = departure;
            if (stage.TeamId == origin.TeamId) stage.AssigneeId ??= origin.AssigneeId;
            stage.PlanJson = JsonSerializer.Serialize(plan with { ActualStart = departure });
            stage.Version++;
        }
    }

    public static async Task<Guid?> QueueFinanceAsync(OperationsDbContext db, OperationsCase operation, Guid actor, CancellationToken ct)
    {
        var route = await db.RoutingExecutions.Where(r => r.CaseId == operation.Id).Select(r => r.State).SingleOrDefaultAsync(ct);
        var stages = await db.CaseStages.Where(s => s.CaseId == operation.Id).ToListAsync(ct);
        if (operation.Status is "CANCELLED" or "COMPLETED" ||
            !stages.Any(s => s.DepartmentCode == "DOCUMENTACION" && s.Status == "COMPLETED") ||
            stages.Any(s => s.DepartmentCode == "FINANZAS" || s.Status is not ("COMPLETED" or "SKIPPED" or "CANCELLED"))) return null;
        if (route is null
            ? !OperationsTransportOwnership.TransitSatisfied(operation, stages) ||
              !stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) == operation.DestinationCountryCode &&
                  s.Status == "COMPLETED")
            : route != "COMPLETED") return null;
        if (await OperationsTransitCommercialGate.BlockerAsync(db, operation, new(AllCosts: true), ct) is not null) return null;

        var finance = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "FINANZAS", Status = "PENDING" };
        db.Set<OperationsCaseStage>().Add(finance);
        OperationsAuditWriter.Case(db,operation.Id,finance.Id,actor,"operations.workflow.stage.queued",null,new {finance.DepartmentCode});
        await db.SaveChangesAsync(ct);
        return finance.Id;
    }
}
