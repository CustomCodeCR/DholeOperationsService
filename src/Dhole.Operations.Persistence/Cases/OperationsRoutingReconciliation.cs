using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsRoutingReconciliation
{
    public const string AuditAction = "operations.routing.reconciled";

    public sealed record Owner(Guid? TeamId, string? Team, string? Department, Guid? OperatorId);
    public sealed record Row(Guid CaseId, string Idtra, long Version, Owner Before, Owner Expected, Owner After,
        string Finding, string Result, string[] Reasons, bool Changed);
    public static IQueryable<OperationsCase> Active(OperationsDbContext db) =>
        db.Cases.Where(c => c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA");

    public static async Task<Row?> ReconcileAsync(OperationsDbContext db, Guid id, Guid? actor, bool apply,
        Func<OperationsCase, CancellationToken, Task<OpeningRoutingPlan>> resolve,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, long? expectedVersion = null)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var key = "operations-collaboration:" + id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await Active(db).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (operation is null || expectedVersion.HasValue && operation.Version != expectedVersion) return null;

        var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == id, ct);
        var saved = await db.RoutingExecutionStages.Where(s => s.CaseId == id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        var legacy = await db.CaseStages.Where(s => s.CaseId == id &&
            s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS" &&
            s.Status != "SKIPPED" && s.Status != "CANCELLED").ToArrayAsync(ct);
        var legacyIds = legacy.Select(s => s.Id).ToArray();
        var assignments = await db.StageAssignments.AsNoTracking().Where(a => legacyIds.Contains(a.CaseStageId) &&
            a.ReleasedAtUtc == null).ToArrayAsync(ct);
        var executing = saved.Where(s => s.Status is "READY" or "IN_PROGRESS").ToArray();
        var legacyOwner = OperationsResponsibilityPolicy.Select(legacy.Select(l =>
            new OperationsResponsibilityPolicy.Stage(l.Id, l.DepartmentCode, l.Status, l.StartedAtUtc)));
        var stage = executing.FirstOrDefault() ?? (OperationsCaseStage?)saved.LastOrDefault(s => s.Status == "COMPLETED") ??
            legacy.FirstOrDefault(s => s.Id == legacyOwner);
        if (stage is null && legacy.Where(s => s.TeamId.HasValue || assignments.Any(a => a.CaseStageId == s.Id))
            .Take(2).ToArray() is [var only]) stage = only;
        var assignment = assignments.SingleOrDefault(a => a.CaseStageId == stage?.Id);
        var operatorId = stage is OperationsRoutingExecutionStage routed ? routed.AssigneeId : assignment?.UserId;
        var teamId = stage?.TeamId ?? assignment?.TeamId;
        var teamName = await db.Teams.AsNoTracking().Where(t => t.Id == teamId && t.CompanyId == operation.CompanyId)
            .Select(t => t.Name).SingleOrDefaultAsync(ct);
        var before = new Owner(teamId, teamName, stage?.DepartmentCode, operatorId);
        var planned = await resolve(operation, ct);
        var proposed = planned.Plan.Stages;
        var expectedStage = proposed.FirstOrDefault(p => stage is OperationsRoutingExecutionStage active &&
            p.Id == active.PlanStageId && p.Sequence == active.Sequence) ?? proposed.FirstOrDefault();
        var expected = new Owner(expectedStage?.TeamId, expectedStage?.TeamName, expectedStage?.Department, null);
        Row Result(string finding, string result, string[] reasons, bool changed = false, Owner? after = null) =>
            new(id, operation.Idtra, operation.Version, before, expected, after ?? before, finding, result, reasons, changed);

        if (planned.Plan.RequiresReview || expectedStage?.TeamId is null || planned.Commercial is null)
            return Result("DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES",
                planned.Plan.ReviewReasons.Length > 0 ? planned.Plan.ReviewReasons : ["ROUTING_NO_OPERATIONAL_STAGE"]);

        var savedPlan = route is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
        var structureMatches = saved.Length == proposed.Length && saved.Zip(proposed).All(pair =>
            pair.First.PlanStageId == pair.Second.Id && pair.First.Sequence == pair.Second.Sequence &&
            pair.First.Kind == pair.Second.Kind && pair.First.DepartmentCode == pair.Second.Department &&
            pair.First.TeamId == pair.Second.TeamId);
        var routeMatches = route is not null && structureMatches && legacy.Length == 0 &&
            savedPlan?.Segments.SequenceEqual(planned.Plan.Segments) == true &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct);
        var teamMatches = before.TeamId == expected.TeamId && before.Department == expected.Department &&
            (assignment is null || assignment.TeamId == expected.TeamId) &&
            !saved.Zip(proposed).Any(pair => pair.First.PlanStageId == pair.Second.Id &&
                (pair.First.TeamId != pair.Second.TeamId || pair.First.DepartmentCode != pair.Second.Department));

        bool operatorMatches;
        try
        {
            operatorMatches = operatorId is Guid user && teamMatches &&
                await db.TeamMembers.AnyAsync(m => m.TeamId == expected.TeamId && m.UserId == user &&
                    m.Team.IsActive && m.Team.CompanyId == operation.CompanyId && m.IsAvailable, ct) &&
                await eligibility.IsEligibleAsync(user, ct);
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Result("DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES", ["OPERATOR_ELIGIBILITY_UNAVAILABLE"]);
        }

        var expectedExecution = route?.State == "ACTIVE" && executing.Length == 1 ||
            route?.State == "COMPLETED" && saved.All(s => s.Status == "COMPLETED");
        var finding = stage is not null && !teamMatches ? "EQUIPO_INCORRECTO" :
            !routeMatches || !expectedExecution ? "RUTA_INCOMPLETA" :
            route!.State == "ACTIVE" && !operatorMatches ? "OPERATIVO_INCORRECTO" : "CORRECTO";
        if (finding == "CORRECTO") return Result(finding, finding, []);

        var preserveOperator = operatorMatches ? operatorId : null;
        if (preserveOperator.HasValue) expected = expected with { OperatorId = preserveOperator };
        var completed = saved.Any(s => s.Status == "COMPLETED");
        var editsOperator = routeMatches && route?.State == "ACTIVE" && executing.Length == 1 && teamMatches;
        if (await db.CaseStages.AnyAsync(s => s.CaseId == id && s.DepartmentCode == "APERTURAS" &&
            s.Status != "COMPLETED" && s.Status != "SKIPPED", ct))
            return Result(finding, "REVISION_POR_PROGRESO", ["OPENING_VALIDATION_INCOMPLETE"]);
        var review = legacy.Any(s => s.Status is not ("PENDING" or "WAITING_ARRIVAL" or "READY") ||
                s.StartedAtUtc.HasValue && s.Status != "READY" || s.CompletedAtUtc.HasValue) ||
            executing.Any(s => s.Status == "IN_PROGRESS") ||
            await OperationsRoutingExecutionStore.HasProgressAsync(db, id,
                legacy.Concat(saved.Where(s => !editsOperator || s.Status == "READY").Where(s => s.Status != "COMPLETED")).ToArray(), ct);
        if (review || executing.Length > 1 || route?.State == "COMPLETED" ||
            completed && (executing.Length != 1 || !OperationsRoutingExecutionPolicy.PrefixPreserved(saved, planned.Plan)))
            return Result(finding, "REVISION_POR_PROGRESO", [review ? "WORKSPACE_HAS_PROGRESS" : "EXECUTED_ROUTE_OR_OWNER_AMBIGUOUS"]);

        if (stage is OperationsRoutingExecutionStage current && current.AssigneeId.HasValue && !preserveOperator.HasValue)
        {
            var lastOwner = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseStageId == current.Id &&
                (a.ActionCode == "operations.routing.stage.assign" || a.ActionCode == AuditAction))
                .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.ActionCode).FirstOrDefaultAsync(ct);
            if (lastOwner == "operations.routing.stage.assign")
                return Result(finding, "REVISION_POR_PROGRESO", ["MANUAL_OPERATOR_REQUIRES_REVIEW"]);
        }

        if (legacy.Length != 0 && saved.Any(s => s.Status is "READY" or "IN_PROGRESS" or "COMPLETED"))
            return Result(finding, "REVISION_POR_PROGRESO", ["LEGACY_AND_DYNAMIC_BOTH_EXECUTING"]);
        if (route?.State == "ACTIVE" && savedPlan is not null && !savedPlan.Segments.SequenceEqual(planned.Plan.Segments))
            return Result(finding, "REVISION_POR_PROGRESO", ["PERSISTED_ITINERARY_DIFFERS"]);
        if (!apply) return Result(finding, finding, ["RECONCILIATION_REQUIRED"]);

        string? error;
        OperationsRoutingExecutionStage? owner = executing.SingleOrDefault();
        if (editsOperator)
        {
            var replacement = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, owner!, eligibility, ct);
            if (replacement is null)
                return Result(finding, finding, ["NO_ELIGIBLE_REPLACEMENT"]);
            owner!.AssigneeId = replacement;
            owner.Version++;
            route!.Version++;
            error = null;
        }
        else if (route?.State == "ACTIVE" && OperationsRoutingExecutionPolicy.PrefixPreserved(saved, planned.Plan) && owner is not null)
        {
            error = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, planned, actor, ct);
            if (error is null && !operatorMatches)
            {
                var replacement = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, owner, eligibility, ct);
                if (replacement is null) return Result(finding, finding, ["NO_ELIGIBLE_REPLACEMENT"]);
                owner.AssigneeId = replacement;
                owner.Version++;
            }
        }
        else
        {
            if (route?.State == "ACTIVE")
            {
                if (owner is not null)
                {
                    owner.Status = "SUPERSEDED";
                    owner.Version++;
                }
                route.State = "PREPARED";
                await db.SaveChangesAsync(ct);
            }
            // A changed active step starts at the first stage only if the earlier route never executed.
            var firstOperator = expectedStage.Id == proposed[0].Id ? preserveOperator : null;
            error = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, planned, actor, ct,
                eligibility, reconcile: true, preserveOperator: firstOperator);
            owner = error is null ? db.Set<OperationsRoutingExecutionStage>().Local.Single(s => s.CaseId == id && s.Status == "READY") : owner;
        }
        if (error is not null) return Result(finding, "REVISION_POR_PROGRESO", [error]);

        var actualStage = proposed.Single(p => p.Id == owner!.PlanStageId);
        var after = new Owner(owner!.TeamId, actualStage.TeamName, owner.DepartmentCode, owner.AssigneeId);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, id, owner.Id, actor, AuditAction, before,
            new { owner = after, finding, operation.Version, source = actor.HasValue ? "AUTHORIZED_RECONCILIATION" : "STAGING_RECONCILIATION" });
        if (route?.State == "ACTIVE" && executing.Contains(owner))
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = owner.Id, version = operation.Version, companyId = operation.CompanyId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result(finding, after.OperatorId.HasValue ? "CORRECTO" : "OPERATIVO_INCORRECTO",
            after.OperatorId.HasValue ? [] : ["AWAITING_ELIGIBLE_OPERATOR"], true, after);
    }
}
