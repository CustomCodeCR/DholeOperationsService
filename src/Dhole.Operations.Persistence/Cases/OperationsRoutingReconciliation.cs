using System.Data;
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
    public const string RegionalDirectStageSplit = "REGIONAL_DIRECT_STAGE_SPLIT";
    public const string AuditAction = "operations.routing.reconciled";
    public const string HistoricalAuditAction = "operations.routing.historical-plan-recorded";

    public static async Task<DynamicRoutingPlan?> ReadHistoricalPlanAsync(OperationsDbContext db, Guid caseId, CancellationToken ct)
    {
        var json = await db.CaseAuditEntries.AsNoTracking().Where(e => e.CaseId == caseId && e.ActionCode == HistoricalAuditAction)
            .OrderByDescending(e => e.OccurredAtUtc).ThenByDescending(e => e.Id)
            .Select(e => e.AfterJson).FirstOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(json);
    }

    private static bool SameStage(DynamicRoutingStage left, DynamicRoutingStage right) =>
        (left.Id, left.Sequence, left.Kind, left.Department, left.TeamId, left.LocationId, left.Country, left.LocationRole) ==
        (right.Id, right.Sequence, right.Kind, right.Department, right.TeamId, right.LocationId, right.Country, right.LocationRole) &&
        (left.LegId, left.Transport, left.Shipment, left.PreviousStageId, left.RequiresTeamTransfer, left.HubServiceLineId) ==
        (right.LegId, right.Transport, right.Shipment, right.PreviousStageId, right.RequiresTeamTransfer, right.HubServiceLineId);

    internal static bool SamePlan(DynamicRoutingPlan? stored, DynamicRoutingPlan expected) =>
        stored is not null && stored.NormalizedPodId == expected.NormalizedPodId &&
        stored.Segments.SequenceEqual(expected.Segments) &&
        stored.ReviewReasons.SequenceEqual(expected.ReviewReasons) &&
        stored.OpeningWarnings.SequenceEqual(expected.OpeningWarnings) &&
        stored.Stages.Length == expected.Stages.Length &&
        stored.Stages.Zip(expected.Stages).All(pair => SameStage(pair.First, pair.Second));

    public sealed record Owner(Guid? TeamId, string? Team, string? Department, Guid? OperatorId);
    public sealed record Row(Guid CaseId, string Idtra, long Version, Owner Before, Owner Expected, Owner After,
        string Finding, string Result, string[] Reasons, bool Changed)
    {
        public string? ApertureType { get; init; }
        public string? CaseStatus { get; init; }
        public bool WithQuote { get; init; }
        public bool HasPlan { get; init; }
        public RoutingInput? VerifiedItinerary { get; init; }
        public DynamicRoutingPlan? ProposedPlan { get; init; }
        public DynamicRoutingPlan? PersistedPlan { get; init; }
        public string? Modality { get; init; }
        public string? Incoterm { get; init; }
        public RoutingScopePoint? Pol { get; init; }
        public RoutingScopePoint? Poe { get; init; }
        public RoutingScopePoint? Pod { get; init; }
        public RoutingScopePoint? PreviousPod { get; init; }
        public bool HasLegacyStages { get; init; }
        public OperationsLegacyRoutingCorrection.Correction? DataCorrection { get; init; }
        public Guid[]? SupersededLegacyStages { get; init; }

        public string? ResolutionAction => Result switch
        {
            "CORRECTO" or "HISTORICO_CONSERVADO" => null,
            _ when Reasons.Contains("OPENING_VALIDATION_INCOMPLETE") => "COMPLETE_OPENING_VALIDATION",
            _ when Reasons.Contains("OPERATOR_ELIGIBILITY_UNAVAILABLE") || Reasons.Contains("AUTH_UNAVAILABLE") => "RETRY_AUTHORIZATION",
            _ when Reasons.Contains("CONCURRENT_CASE_UPDATE") => "RERUN_DIAGNOSTIC",
            "DATOS_INSUFICIENTES" or "APERTURA_PENDIENTE" => "REVIEW_OPENING_AND_ROUTE",
            "OPERATIVO_INCORRECTO" => "REVIEW_TEAM_AVAILABILITY_AND_PERMISSIONS",
            _ => "REVIEW_ROUTE_AND_OPERATIONAL_HISTORY"
        };
    }
    public static IQueryable<OperationsCase> Active(OperationsDbContext db) =>
        db.Cases.Where(c => c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA");

    public static async Task<Row?> ReconcileHistoricalAsync(OperationsDbContext db, Guid id, bool apply,
        Func<OperationsCase, CancellationToken, Task<OpeningRoutingPlan>> resolve, CancellationToken ct, long expectedVersion, bool physical = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            apply ? IsolationLevel.ReadCommitted : IsolationLevel.RepeatableRead, ct);
        if (apply)
            await OperationsChecklistSynchronizer.LockAsync(db, id, ct);
        else
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);

        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id && c.Version == expectedVersion &&
            (c.Status == "COMPLETED" || c.Status == "CANCELLED" || c.Status == "CLOSED"), ct);
        if (operation is null) return null;

        var owner = new Owner(null, null, null, null);
        var routing = await resolve(operation, ct);
        var plan = routing.Plan.ForPlanning();
        var previous = await ReadHistoricalPlanAsync(db, id, ct);
        if (previous is null)
        {
            var stored = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == id)
                .Select(r => r.PlanJson).SingleOrDefaultAsync(ct);
            previous = stored is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(stored);
        }
        Row Result(string status, string[] reasons, bool changed = false) =>
            new(id, operation.Idtra, operation.Version, owner, owner, owner,
                changed ? "RUTA_HISTORICA_INCOMPLETA" : status, status, reasons, changed)
            {
                ProposedPlan = plan, PersistedPlan = changed ? plan : previous,
                Incoterm = routing.Commercial?.Incoterm, Pol = routing.Commercial?.Pol,
                Poe = routing.Commercial?.Poe, Pod = routing.Commercial?.Pod
            };
        if (plan.RequiresReview || plan.OpeningWarnings.Length > 0 || plan.Stages.Length == 0)
            return Result("REVISION_HISTORICA_PENDIENTE",
                plan.ReviewReasons.Length + plan.OpeningWarnings.Length == 0
                    ? ["ROUTING_NO_OPERATIONAL_STAGE"] : [.. plan.ReviewReasons, .. plan.OpeningWarnings]);
        if (physical)
        {
            var route = await db.RoutingExecutions.SingleOrDefaultAsync(r => r.CaseId == id, ct);
            var stored = route is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
            var instances = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == id && s.Status != "SUPERSEDED")
                .OrderBy(s => s.Sequence).ToArrayAsync(ct);
            previous = stored;
            if (SamePlan(stored, plan) && instances.Select(s => (s.PlanStageId, s.Sequence))
                .SequenceEqual(plan.Stages.Select(s => (s.Id, s.Sequence))))
                return Result("HISTORICO_CONSERVADO", []);
            if (operation.Status == "CANCELLED")
                return Result("REVISION_HISTORICA_PENDIENTE", ["CANCELLED_AGGREGATE_IMMUTABLE"]);
            if (route is not null || instances.Length != 0 || routing.Commercial is null ||
                await db.CaseStages.AnyAsync(s => s.CaseId == id && s.Status != "SKIPPED" &&
                    s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" && s.DepartmentCode != "FINANZAS", ct))
                return Result("REVISION_HISTORICA_PENDIENTE", ["TERMINAL_EXECUTION_EVIDENCE_REQUIRES_MAPPING"]);
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, plan.ParticipatingTeamIds, ct))
                return Result("REVISION_HISTORICA_PENDIENTE", ["ROUTING_TEAM_REVIEW_REQUIRED"]);
            if (!apply) return Result("RUTA_HISTORICA_INCOMPLETA", ["TERMINAL_PHYSICAL_PLAN_RECOVERY"]);

            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            var error = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, null, ct, reconcile: true);
            if (error is not null) return Result("REVISION_HISTORICA_PENDIENTE", [error]);
            var created = await db.RoutingExecutions.SingleAsync(r => r.CaseId == id, ct);
            created.State = "COMPLETED";
            OperationsAuditWriter.Case(db, id, null, null, AuditAction, null,
                new { operation.Version, plan.Stages, migration = OperationsLegacyRoutingCorrection.AuditAction });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result("HISTORICO_CONSERVADO", [], true) with { Finding = "PLAN_HISTORICO_MATERIALIZADO" };
        }
        if (SamePlan(previous, plan))
            return Result("HISTORICO_CONSERVADO", []);
        if (!apply) return Result("RUTA_HISTORICA_INCOMPLETA", ["HISTORICAL_PLAN_RECOVERY"]);

        // Terminal aggregates retain their original case and execution rows, including the cancellation guard.
        OperationsAuditWriter.Case(db, id, null, null, HistoricalAuditAction, previous, plan);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result("HISTORICO_CONSERVADO", [], true);
    }

    public static async Task<Row?> ReconcileAsync(OperationsDbContext db, Guid id, Guid? actor, bool apply,
        Func<OperationsCase, CancellationToken, Task<OpeningRoutingPlan>> resolve,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, long? expectedVersion = null, bool destinationOnly = false, bool missingInstancesOnly = false, bool production = false,
        bool preserveResponsible = false)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(
            apply ? IsolationLevel.ReadCommitted : IsolationLevel.RepeatableRead, ct);
        if (apply)
            await OperationsChecklistSynchronizer.LockAsync(db, id, ct);
        else
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        var operation = await (missingInstancesOnly
            ? db.Cases.Where(c => c.Status == "PENDING_VALIDATION" || c.Status == "ACTIVE" ||
                c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA")
            : Active(db)).SingleOrDefaultAsync(c => c.Id == id, ct);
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
        var executing = saved.Where(s => s.Kind != OperationsDynamicRoutingPlan.Transversal &&
            s.Status is ("READY" or "IN_PROGRESS")).ToArray();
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
        planned = planned with { Plan = planned.Plan.ForPlanning() };
        var proposed = planned.Plan.Stages;
        var sequential = proposed.Where(p => p.Kind != OperationsDynamicRoutingPlan.Transversal).ToArray();
        var expectedStage = sequential.FirstOrDefault(p => stage is OperationsRoutingExecutionStage active &&
            p.Id == active.PlanStageId && p.Sequence == active.Sequence) ??
            sequential.Skip(legacy.Count(s => s.Status == "COMPLETED")).FirstOrDefault() ?? sequential.FirstOrDefault();
        var expected = new Owner(expectedStage?.TeamId, expectedStage?.TeamName, expectedStage?.Department, null);
        var savedPlan = route is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
        Row Result(string finding, string result, string[] reasons, bool changed = false, Owner? after = null) =>
            new(id, operation.Idtra, operation.Version, before, expected, after ?? before, finding, result, reasons, changed)
            {
                ProposedPlan = production && !apply ? planned.Plan : null,
                PersistedPlan = production && !apply ? savedPlan : null,
                Incoterm = planned.Commercial?.Incoterm, Pol = planned.Commercial?.Pol,
                Poe = planned.Commercial?.Poe, Pod = planned.Commercial?.Pod, HasLegacyStages = legacy.Length > 0
            };

        if (planned.Commercial is { Incoterm: "CIF" } commercial &&
            planned.Plan.OpeningWarnings.Contains("SERVICE_LOCATION_UNRESOLVED") &&
            (commercial.ExternalCifImport || planned.Plan.OpeningWarnings.Contains("ONWARD_SCOPE_UNRESOLVED")))
            return Result("DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES", ["CONTRACTED_RECEPTION_LOCATION_UNRESOLVED"]);

        if (planned.Plan.RequiresReview || expectedStage?.TeamId is null || planned.Commercial is null)
            return Result("DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES",
                planned.Plan.ReviewReasons.Length > 0 ? planned.Plan.ReviewReasons : ["ROUTING_NO_OPERATIONAL_STAGE"]);

        if (!destinationOnly && legacy.Length == 0 && route is { State: "ACTIVE" or "PREPARED" or "COMPLETED" } &&
            savedPlan is { Segments: [{ Provisional: false } beforeSegment] } &&
            planned.Plan is { NormalizedPodId: not null, Segments: [{ Provisional: false } afterSegment] } &&
            beforeSegment == afterSegment && savedPlan.Stages.Length == saved.Length &&
            proposed.Any(p => p.Kind == OperationsDynamicRoutingPlan.Transversal && p.LegId == afterSegment.Id) &&
            saved.Length <= proposed.Length && (route.State != "COMPLETED" || saved.Length == proposed.Length) && executing.Length <= 1 &&
            saved.Zip(proposed).All(pair => savedPlan.Stages.SingleOrDefault(p => p.Id == pair.First.PlanStageId) is { } old &&
                pair.First.Sequence == pair.Second.Sequence && pair.First.TeamId == pair.Second.TeamId &&
                old.LocationId == pair.Second.LocationId && old.LegId == pair.Second.LegId &&
                (old.Kind == pair.Second.Kind && pair.First.DepartmentCode == pair.Second.Department ||
                 old.Kind is ("TRANSIT" or "REGIONAL") && pair.Second.Kind == OperationsDynamicRoutingPlan.Transversal)) &&
            proposed.Skip(saved.Length).All(p => p.Kind == "DESTINATION") &&
            (!SamePlan(savedPlan, planned.Plan) || saved.Length != proposed.Length ||
                saved.Zip(proposed).Any(pair => pair.First.PlanStageId != pair.Second.Id ||
                    !OperationsRoutingExecutionStore.ChecklistMatches(pair.First, pair.Second, planned))) &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct))
        {
            const string directFinding = "RUTA_INCOMPLETA";
            if (!apply) return Result(directFinding, directFinding, ["DIRECT_MODE_PLAN_RECOVERY"]);
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, planned.Plan.ParticipatingTeamIds, ct))
                return Result(directFinding, "REVISION_POR_PROGRESO", ["ROUTING_TEAM_REVIEW_REQUIRED"]);

            var updatedChecklists = new Dictionary<Guid, string>();
            foreach (var (row, definition) in saved.Zip(proposed))
            {
                if (OperationsRoutingExecutionStore.ChecklistMatches(row, definition, planned)) continue;
                var previousChecks = (JsonSerializer.Deserialize<RoutingExecutionCheck[]>(row.ChecklistJson) ?? []).Distinct().ToArray();
                var currentChecks = OperationsRoutingExecutionPolicy.Checklist(definition, planned.Commercial, planned.Services);
                if (previousChecks.Any(check => check.CompletedBy.HasValue && currentChecks.Any(current =>
                    current.Code == check.Code && (current.TransitionOnly != check.TransitionOnly ||
                        current.RequiresActual && !check.ActualAt.HasValue))))
                    return Result(directFinding, "REVISION_POR_PROGRESO", ["ROUTING_ACTIVE_CHECKLIST_EVIDENCE_CONFLICT:" + row.Id]);
                updatedChecklists[row.Id] = JsonSerializer.Serialize(
                    OperationsRoutingExecutionPolicy.ReconcileChecklist(previousChecks, currentChecks));
            }

            var definitions = proposed.ToArray();
            foreach (var (row, definition) in saved.Zip(proposed))
            {
                var priorDefinition = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!;
                var revised = definition with
                {
                    ActualStart = priorDefinition.ActualStart ?? definition.ActualStart,
                    ActualEnd = priorDefinition.ActualEnd ?? definition.ActualEnd,
                    EstimatedStart = priorDefinition.EstimatedStart ?? definition.EstimatedStart,
                    EstimatedEnd = priorDefinition.EstimatedEnd ?? definition.EstimatedEnd,
                    EstimatedStartOffsetMinutes = priorDefinition.EstimatedStartOffsetMinutes ?? definition.EstimatedStartOffsetMinutes,
                    EstimatedEndOffsetMinutes = priorDefinition.EstimatedEndOffsetMinutes ?? definition.EstimatedEndOffsetMinutes
                };
                if (updatedChecklists.TryGetValue(row.Id, out var checklist)) row.ChecklistJson = checklist;
                row.Kind = revised.Kind;
                row.DepartmentCode = revised.Department;
                row.PlanStageId = revised.Id;
                row.PlanJson = JsonSerializer.Serialize(revised);
                row.Version++;
                definitions[revised.Sequence - 1] = revised;
            }
            OperationsRoutingExecutionStore.AddStages(db, operation, definitions.Skip(saved.Length), planned.Commercial, planned.Services);
            if (route.State == "ACTIVE" && executing.All(row => row.Kind == OperationsDynamicRoutingPlan.Transversal) &&
                saved.All(row => row.Kind == OperationsDynamicRoutingPlan.Transversal || row.Status == "COMPLETED"))
            {
                var next = db.Set<OperationsRoutingExecutionStage>().Local
                    .FirstOrDefault(row => row.CaseId == id && row.Kind == "DESTINATION" && row.Status == "PENDING");
                if (next is not null)
                {
                    next.Status = "READY";
                    next.StartedAtUtc ??= DateTimeOffset.UtcNow;
                    next.Version++;
                    next.AssigneeId ??= await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, next, eligibility, ct);
                }
            }
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            route.Version++;
            route.PlanJson = JsonSerializer.Serialize(planned.Plan with { CaseVersion = operation.Version, Stages = definitions });
            OperationsAuditWriter.Case(db, id, stage?.Id, actor, AuditAction, savedPlan,
                new { finding = directFinding, reason = "DIRECT_MODE_PLAN_RECOVERY", operation.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(directFinding, "CORRECTO", [], true);
        }
        if (!destinationOnly && legacy.Length == 0 &&
            route?.State is ("ACTIVE" or "PREPARED") &&
            saved is [{ Kind: "REGIONAL" or "ORIGIN", Sequence: 1, Status: "READY" or "IN_PROGRESS" or "PENDING" } regional] &&
            savedPlan?.Stages is [var previous] &&
            proposed is [{ Kind: "ORIGIN" } origin, { Kind: OperationsDynamicRoutingPlan.Transversal } transit,
                { Kind: "DESTINATION" } destination] &&
            previous.Id == regional.PlanStageId && previous.Kind == regional.Kind &&
            (previous.Kind == "REGIONAL" && previous.LegId == transit.LegId ||
             previous.Kind == "ORIGIN" && previous.LegId is null && previous.LocationId == origin.LocationId) &&
            regional.TeamId == origin.TeamId && regional.DepartmentCode == origin.Department &&
            savedPlan.Segments is [var savedSegment] && planned.Plan.Segments is [{ Provisional: false } verifiedSegment] &&
            (savedSegment with { Provisional = false }) == verifiedSegment &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct))
        {
            const string splitFinding = "RUTA_INCOMPLETA";
            if (!apply) return Result(splitFinding, splitFinding, [RegionalDirectStageSplit]);
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, planned.Plan.ParticipatingTeamIds, ct))
                return Result(splitFinding, "REVISION_POR_PROGRESO", ["ROUTING_TEAM_REVIEW_REQUIRED"]);

            var oldDefinition = JsonSerializer.Deserialize<DynamicRoutingStage>(regional.PlanJson)!;
            var oldChecks = JsonSerializer.Deserialize<RoutingExecutionCheck[]>(regional.ChecklistJson) ?? [];
            var originChecks = OperationsRoutingExecutionPolicy.Checklist(origin, planned.Commercial, planned.Services);
            var transitChecks = OperationsRoutingExecutionPolicy.Checklist(transit, planned.Commercial, planned.Services);
            var departure = await db.OriginProgress.Where(p => p.CaseStageId == regional.Id)
                .Select(p => p.ActualDepartureAtUtc).SingleOrDefaultAsync(ct) ?? oldDefinition.ActualStart ?? transit.ActualStart;
            transit = transit with
            {
                ActualStart = departure, ActualEnd = oldDefinition.ActualEnd ?? transit.ActualEnd,
                EstimatedStart = oldDefinition.EstimatedStart ?? transit.EstimatedStart,
                EstimatedEnd = oldDefinition.EstimatedEnd ?? transit.EstimatedEnd,
                EstimatedStartOffsetMinutes = oldDefinition.EstimatedStartOffsetMinutes ?? transit.EstimatedStartOffsetMinutes,
                EstimatedEndOffsetMinutes = oldDefinition.EstimatedEndOffsetMinutes ?? transit.EstimatedEndOffsetMinutes
            };

            // Keep the original row so documents, assignments, tasks and audit entries retain their foreign keys.
            regional.Kind = origin.Kind;
            regional.PlanStageId = origin.Id;
            regional.PlanJson = JsonSerializer.Serialize(origin);
            regional.ChecklistJson = JsonSerializer.Serialize(OperationsRoutingExecutionPolicy.ReconcileChecklist(
                oldChecks.Where(c => originChecks.Any(n => n.Code == c.Code)).ToArray(), originChecks)
                .Concat(oldChecks.Where(c => !originChecks.Any(n => n.Code == c.Code))
                    .Select(c => c with { Blocking = false })));
            regional.Version++;
            db.Set<OperationsCaseStage>().Add(new OperationsRoutingExecutionStage
            {
                CaseId = id, PlanStageId = transit.Id, Sequence = transit.Sequence, DepartmentCode = transit.Department,
                Kind = transit.Kind, TeamId = transit.TeamId, AssigneeId = regional.AssigneeId,
                Status = departure.HasValue ? "IN_PROGRESS" : "PENDING", StartedAtUtc = departure,
                PlanJson = JsonSerializer.Serialize(transit),
                ChecklistJson = JsonSerializer.Serialize(OperationsRoutingExecutionPolicy.ReconcileChecklist(
                    oldChecks.Where(c => transitChecks.Any(n => n.Code == c.Code)).ToArray(), transitChecks)),
                TransitTrackingJson = regional.TransitTrackingJson
            });
            OperationsRoutingExecutionStore.AddStages(db, operation, [destination], planned.Commercial, planned.Services);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            route.Version++;
            route.PlanJson = JsonSerializer.Serialize(planned.Plan with { CaseVersion = operation.Version, Stages = [origin, transit, destination] });
            OperationsAuditWriter.Case(db, id, regional.Id, actor, AuditAction, previous,
                new { finding = splitFinding, reason = RegionalDirectStageSplit, operation.Version, origin.Id, transitId = transit.Id, destinationId = destination.Id });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(splitFinding, "CORRECTO", [], true, before);
        }
        if (!missingInstancesOnly && legacy.Length == 0 && route is not null &&
            SamePlan(savedPlan, planned.Plan) &&
            proposed is [{ Kind: "ORIGIN" }, { Kind: OperationsDynamicRoutingPlan.Transversal, LegId: not null }, { Kind: "DESTINATION" }] &&
            saved.Length == proposed.Length && saved.Zip(proposed).All(pair =>
                pair.First.PlanStageId == pair.Second.Id && pair.First.Sequence == pair.Second.Sequence &&
                pair.First.Kind == pair.Second.Kind && pair.First.TeamId == pair.Second.TeamId &&
                pair.First.DepartmentCode == pair.Second.Department &&
                OperationsRoutingExecutionStore.ChecklistMatches(pair.First, pair.Second, planned)) &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct))
            return Result("CORRECTO", "CORRECTO", []);
        if (missingInstancesOnly && operation.Status == "PENDING_VALIDATION" &&
            (route is null || route.State == "PREPARED") &&
            (!SamePlan(savedPlan, planned.Plan) || saved.Length != proposed.Length) &&
            saved.All(row => row.Status == "PENDING" && row.AssigneeId == null))
        {
            const string openingFinding = "RUTA_INCOMPLETA";
            if (!apply) return Result(openingFinding, openingFinding, ["OPENING_PLAN_RECOVERY", .. savedPlan?.ReviewReasons ?? []]);
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, planned.Plan.ParticipatingTeamIds, ct))
                return Result(openingFinding, "REVISION_POR_PROGRESO", ["ROUTING_TEAM_REVIEW_REQUIRED"]);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            var preparationError = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, planned, actor, ct, reconcile: true);
            if (preparationError is not null) return Result(openingFinding, "REVISION_POR_PROGRESO", [preparationError]);
            OperationsAuditWriter.Case(db, id, null, actor, AuditAction, null,
                new { finding = openingFinding, reason = "OPENING_PLAN_RECOVERED", operation.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(openingFinding, "CORRECTO", [], true, expected);
        }
        var missing = proposed.Where(p => !saved.Any(s => s.PlanStageId == p.Id)).ToArray();
        var lastStarted = saved.Where(s => s.Status != "PENDING").Select(s => s.Sequence).DefaultIfEmpty(0).Max();
        var preservedPlan = savedPlan is not null &&
            savedPlan.Segments.All(segment => planned.Plan.Segments.Contains(segment)) &&
            savedPlan.Stages.All(old => proposed.Any(next => SameStage(old, next)));
        var verifiedRows = saved.All(row => JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson) is { } definition &&
            proposed.Any(p => SameStage(definition, p) && p.Sequence == row.Sequence &&
                p.TeamId == row.TeamId && p.Kind == row.Kind && p.Department == row.DepartmentCode));
        var mayExtend = savedPlan is not null &&
            (savedPlan.Segments.SequenceEqual(planned.Plan.Segments) ||
                savedPlan.OpeningWarnings.Length > 0 && savedPlan.Stages.Length == 1 && missingInstancesOnly) &&
            (savedPlan.Stages.Length == proposed.Length || savedPlan.OpeningWarnings.Length > 0 && missingInstancesOnly ||
                missing.All(p => p.Kind == OperationsDynamicRoutingPlan.Transversal) && missingInstancesOnly ||
                missing is [{ Kind: "DESTINATION" }] && !saved.Any(s => s.Kind is "DESTINATION" or "HUB"));
        if (legacy.Length == 0 && route?.State is "ACTIVE" or "PREPARED" &&
            (route.State == "PREPARED" ? lastStarted == 0 : executing.Length == 1) &&
            missing.Length > 0 && (!destinationOnly || missing is [{ Kind: "DESTINATION" }]) &&
            missing.All(p => p.Sequence > lastStarted && p.TeamId.HasValue) &&
            preservedPlan && verifiedRows && mayExtend &&
            route.Fingerprint == OperationsRoutingExecutionPolicy.Fingerprint(operation, route.SnapshotId))
        {
            const string recoveryFinding = "RUTA_INCOMPLETA";
            if (!apply) return Result(recoveryFinding, recoveryFinding, ["MISSING_PLANNED_INSTANCES"]);
            if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, missing.Select(p => p.TeamId!.Value), ct))
                return Result(recoveryFinding, "REVISION_POR_PROGRESO", ["ROUTING_TEAM_REVIEW_REQUIRED"]);
            OperationsRoutingExecutionStore.AddStages(db, operation, missing, planned.Commercial, planned.Services);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            route.Version++;
            route.SnapshotId = planned.SnapshotId;
            route.Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, planned.SnapshotId);
            route.PlanJson = JsonSerializer.Serialize(planned.Plan with { CaseVersion = operation.Version,
                Stages = proposed.Select(p => savedPlan!.Stages.FirstOrDefault(old => old.Id == p.Id) ?? p).ToArray() });
            OperationsAuditWriter.Case(db, id, stage?.Id, actor, AuditAction, null,
                new { finding = recoveryFinding, addedStages = missing.Select(p => p.Id), operation.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Result(recoveryFinding, "CORRECTO", [], true);
        }
        var adoptLegacy = missingInstancesOnly && route is null && saved.Length == 0 &&
            legacy.Length > 0 && stage?.Status is "READY" or "IN_PROGRESS";
        if (missingInstancesOnly && !adoptLegacy)
            return missing.Length == 0 && SamePlan(savedPlan, planned.Plan) && verifiedRows ? Result("CORRECTO", "CORRECTO", []) :
                Result("RUTA_INCOMPLETA", "REVISION_POR_PROGRESO", ["ROUTING_INSTANCE_RECOVERY_AMBIGUOUS"]);
        if (destinationOnly) return saved.Any(row => row.Kind == "DESTINATION")
            ? Result("CORRECTO", "CORRECTO", []) : Result("FUERA_DE_ALCANCE", "FUERA_DE_ALCANCE", []);
        var structureMatches = saved.Length == proposed.Length && saved.Zip(proposed).All(pair =>
            pair.First.PlanStageId == pair.Second.Id && pair.First.Sequence == pair.Second.Sequence &&
            pair.First.Kind == pair.Second.Kind && (pair.First.Status == "COMPLETED" ||
                pair.First.DepartmentCode == pair.Second.Department && pair.First.TeamId == pair.Second.TeamId &&
                OperationsRoutingExecutionStore.ChecklistMatches(pair.First, pair.Second, planned)));
        if (production && route?.State == "ACTIVE" && executing.Length == 1 && structureMatches &&
            legacy.Length > 0 && SamePlan(savedPlan, planned.Plan) &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct))
        {
            var originDefinition = proposed.SingleOrDefault(p => p.Kind == "ORIGIN" && p.LocationRole == "POL");
            if (originDefinition is not null && originDefinition.TeamId.HasValue && legacy is [var duplicate] &&
                duplicate.DepartmentCode == originDefinition.Department && duplicate.TeamId == originDefinition.TeamId &&
                duplicate.Status == "PENDING" && duplicate.StartedAtUtc is null && duplicate.CompletedAtUtc is null &&
                assignments.Length == 0 &&
                !await db.StageAssignments.AnyAsync(r => r.CaseStageId == duplicate.Id, ct) &&
                !await db.ItineraryLegs.AnyAsync(r => r.TransitStageId == duplicate.Id || r.DestinationStageId == duplicate.Id, ct) &&
                !await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId == duplicate.Id &&
                    a.ActionCode != "operations.workflow.stage.queued", ct) &&
                !await OperationsRoutingExecutionStore.HasProgressAsync(db, id, [duplicate], ct))
            {
                const string duplicateFinding = "ETAPA_LEGACY_DUPLICADA";
                if (!apply) return Result(duplicateFinding, duplicateFinding, ["PRISTINE_LEGACY_DUPLICATE"]);
                var replacement = saved.Single(s => s.PlanStageId == originDefinition.Id);
                duplicate.Status = "SKIPPED";
                duplicate.Version++;
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, id, duplicate.Id, actor, AuditAction,
                    new { duplicate.Id, status = "PENDING" },
                    new { operation.Version, duplicate.Status, replacementStageId = replacement.Id });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version, companyId = operation.CompanyId })));
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return Result(duplicateFinding, "CORRECTO", [], true) with { SupersededLegacyStages = [duplicate.Id] };
            }
        }
        var routeMatches = route is not null && structureMatches && legacy.Length == 0 &&
            SamePlan(savedPlan, planned.Plan) &&
            await OperationsRoutingExecutionStore.CurrentAsync(db, operation, route, ct);
        var teamMatches = before.TeamId == expected.TeamId && before.Department == expected.Department &&
            (assignment is null || assignment.TeamId == expected.TeamId) &&
            !saved.Zip(proposed).Any(pair => pair.First.Status != "COMPLETED" && pair.First.PlanStageId == pair.Second.Id &&
                (pair.First.TeamId != pair.Second.TeamId || pair.First.DepartmentCode != pair.Second.Department));

        bool operatorMatches;
        try
        {
            operatorMatches = operatorId is Guid user &&
                await db.TeamMembers.AnyAsync(m => m.TeamId == expected.TeamId && m.UserId == user &&
                    m.Team.IsActive && m.Team.CompanyId == operation.CompanyId && m.IsAvailable, ct) &&
                await eligibility.IsEligibleAsync(user, ct);
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Result("DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES", ["OPERATOR_ELIGIBILITY_UNAVAILABLE"]);
        }

        if (preserveResponsible && operatorId.HasValue && !operatorMatches)
            return Result("EQUIPO_INCORRECTO", "REVISION_POR_PROGRESO", ["EXISTING_RESPONSIBILITY_REVIEW"]);

        var expectedExecution = route?.State == "ACTIVE" && executing.Length == 1 ||
            route?.State == "COMPLETED" && saved.All(s => s.Status == "COMPLETED");
        var finding = stage is not null && !teamMatches ? "EQUIPO_INCORRECTO" :
            !routeMatches || !expectedExecution ? "RUTA_INCOMPLETA" :
            route!.State == "ACTIVE" && !operatorMatches ? "OPERATIVO_INCORRECTO" : "CORRECTO";
        if (finding == "CORRECTO") return Result(finding, finding, planned.Plan.OpeningWarnings);

        var preserveOperator = operatorMatches ? operatorId : null;
        if (preserveOperator.HasValue) expected = expected with { OperatorId = preserveOperator };
        var editsOperator = routeMatches && route?.State == "ACTIVE" && executing.Length == 1 && teamMatches;
        if (await db.CaseStages.AnyAsync(s => s.CaseId == id && s.DepartmentCode == "APERTURAS" &&
            s.Status != "COMPLETED" && s.Status != "SKIPPED", ct))
            return Result(finding, "REVISION_POR_PROGRESO", ["OPENING_VALIDATION_INCOMPLETE"]);

        if (executing.Length > 1 || route?.State == "COMPLETED")
            return Result(finding, "REVISION_POR_PROGRESO", ["ACTIVE_STAGE_OR_CLOSED_ROUTE_CONFLICT"]);
        if (legacy.Length != 0 && saved.Any(s => s.Status is "READY" or "IN_PROGRESS" or "COMPLETED"))
            return Result(finding, "REVISION_POR_PROGRESO", ["LEGACY_AND_DYNAMIC_BOTH_EXECUTING"]);

        var owner = executing.SingleOrDefault();
        var prefixPreserved = route?.State == "ACTIVE" && owner is not null &&
            OperationsRoutingExecutionPolicy.PrefixPreserved(saved, planned.Plan, reconcile: true);
        if (owner is not null && !editsOperator && (!prefixPreserved || owner.DepartmentCode != expected.Department) &&
            (owner.Status == "IN_PROGRESS" || await OperationsRoutingExecutionStore.HasProgressAsync(db, id, [owner], ct)))
            return Result(finding, "REVISION_POR_PROGRESO", ["ACTIVE_WORKSPACE_ROUTE_OR_DEPARTMENT_CONFLICT:" + owner.Id]);
        if (!prefixPreserved && saved.Any(s => s.Status == "COMPLETED"))
            return Result(finding, "REVISION_POR_PROGRESO", ["COMPLETED_ROUTE_PREFIX_DIFFERS"]);

        // Already operated segments must still exist in the same order. A verified suffix can change.
        if (prefixPreserved && savedPlan is not null)
        {
            var operated = saved.Where(s => s.Status == "COMPLETED" || s.Id == owner!.Id)
                .Select(s => JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)?.LegId).OfType<Guid>().ToHashSet();
            if (!savedPlan.Segments.Where(s => operated.Contains(s.Id)).SequenceEqual(planned.Plan.Segments.Where(s => operated.Contains(s.Id))))
                return Result(finding, "REVISION_POR_PROGRESO", ["OPERATED_ITINERARY_SEGMENT_DIFFERS"]);
        }
        if (!apply)
        {
            var pendingReason = editsOperator && owner?.AssigneeId is null
                ? await OperationsRoutingExecutionStore.PendingOperatorReasonAsync(db, id, owner!.Id, ct) : null;
            return Result(finding, finding, pendingReason is null
                ? ["RECONCILIATION_REQUIRED"] : ["RECONCILIATION_REQUIRED", pendingReason]);
        }

        string? error;
        var adopted = false;
        if (editsOperator)
        {
            var replacement = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, owner!, eligibility, ct);
            if (replacement is null && owner!.AssigneeId is null && !db.ChangeTracker.HasChanges())
                return Result(finding, finding, [await OperationsRoutingExecutionStore.PendingOperatorReasonAsync(db, id, owner.Id, ct)
                    ?? "AWAITING_ELIGIBLE_OPERATOR"]);
            if (replacement is null && owner!.AssigneeId.HasValue &&
                await OperationsRoutingExecutionStore.PendingOperatorReasonAsync(db, id, owner.Id, ct) == "AUTH_UNAVAILABLE")
                return Result(finding, "DATOS_INSUFICIENTES", ["OPERATOR_ELIGIBILITY_UNAVAILABLE"]);
            owner!.AssigneeId = replacement;
            owner.Version++;
            route!.Version++;
            error = null;
        }
        else if (prefixPreserved && owner is not null)
        {
            error = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, planned, actor, ct, reconcile: true);
            if (error is null)
            {
                owner.TeamId = expected.TeamId;
                owner.DepartmentCode = expected.Department!;
                owner.PlanJson = JsonSerializer.Serialize(expectedStage);
                if (!operatorMatches)
                    owner.AssigneeId = await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, owner, eligibility, ct);
                owner.Version++;
            }
        }
        else if (adoptLegacy || preserveResponsible && stage is not OperationsRoutingExecutionStage &&
            stage?.Status is ("READY" or "IN_PROGRESS") || route is null && saved.Length == 0 &&
            legacy is [{ DepartmentCode: "COORDINACION_ORIGEN" }] &&
            proposed is [{ Kind: "ORIGIN" }, { Kind: OperationsDynamicRoutingPlan.Transversal }, { Kind: "DESTINATION" }] ||
            legacy.Any(s => s.Status is "IN_PROGRESS" or "COMPLETED" || s.CompletedAtUtc.HasValue) ||
            await OperationsRoutingExecutionStore.HasProgressAsync(db, id, legacy, ct))
        {
            (owner, error) = await AdoptLegacyAsync(db, operation, planned, route, legacy, stage, actor, eligibility, ct, preserveOwners: adoptLegacy || preserveResponsible);
            adopted = error is null;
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
            var firstOperator = expectedStage.Id == sequential[0].Id ? preserveOperator : null;
            error = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, planned, actor, ct,
                eligibility, reconcile: true, preserveOperator: firstOperator);
            owner = error is null ? db.Set<OperationsRoutingExecutionStage>().Local.Single(s => s.CaseId == id &&
                s.Kind != OperationsDynamicRoutingPlan.Transversal && s.Status == "READY") : owner;
        }
        if (error is not null) return Result(finding, "REVISION_POR_PROGRESO", [error]);

        if (preserveResponsible && (operatorId.HasValue && owner?.AssigneeId != operatorId ||
            teamId.HasValue && owner?.TeamId != teamId))
            return Result(finding, "REVISION_POR_PROGRESO", ["EXISTING_RESPONSIBILITY_REVIEW"]);

        var actualStage = proposed.Single(p => p.Id == owner!.PlanStageId);
        var after = new Owner(owner!.TeamId, actualStage.TeamName, owner.DepartmentCode, owner.AssigneeId);
        expected = new(actualStage.TeamId, actualStage.TeamName, actualStage.Department, owner.AssigneeId);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, id, owner.Id, actor, AuditAction, before,
            new { owner = after, finding, operation.Version, source = production ? "PRODUCTION_RECONCILIATION" : actor.HasValue ? "AUTHORIZED_RECONCILIATION" : "STAGING_RECONCILIATION" });
        if (prefixPreserved || editsOperator || adopted)
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = owner.Id, version = operation.Version, companyId = operation.CompanyId })));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Result(finding, after.OperatorId.HasValue ? "CORRECTO" : "OPERATIVO_INCORRECTO",
            after.OperatorId.HasValue ? [] : ["AWAITING_ELIGIBLE_OPERATOR"], true, after);
    }

    private static async Task<(OperationsRoutingExecutionStage? Owner, string? Error)> AdoptLegacyAsync(
        OperationsDbContext db, OperationsCase operation, OpeningRoutingPlan routing, OperationsRoutingExecution? route,
        OperationsCaseStage[] legacy, OperationsCaseStage? current, Guid? actor,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct, bool preserveOwners)
    {
        var proposed = routing.Plan.Stages;
        if (route?.State is not (null or "PREPARED"))
            return (null, "LEGACY_AND_DYNAMIC_BOTH_EXECUTING");
        if (current is null || current.Status is not ("READY" or "IN_PROGRESS"))
            return (null, "LEGACY_CURRENT_WORKSPACE_UNVERIFIED");
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED").ToArrayAsync(ct);
        var panama = OperationsPanamaHandoffPolicy.Route(legs);
        var regionalHub = OperationsRegionalHubPolicy.IsRoute(legs, routing.Commercial!.ShipmentMode);
        var now = DateTimeOffset.UtcNow;
        Guid LegOwner(OperationsItineraryLeg leg) => OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(leg, legs, regionalHub, now);
        var directRegional = legs.Length == 0 && proposed is
            [{ Kind: "ORIGIN" }, { Kind: OperationsDynamicRoutingPlan.Transversal, LegId: not null }, { Kind: "DESTINATION" }] &&
            routing.Plan.Segments is [{ Transport: "ROAD", Provisional: false }] &&
            routing.Commercial.Pol.Id != Guid.Empty;
        var singleSegment = legs.Length == 0 && routing.Plan.Segments is [{ Provisional: false } segment] &&
            proposed.All(stage => stage.Kind != "HUB") ? segment : null;
        var mapped = new Dictionary<int, (OperationsCaseStage Legacy, DynamicRoutingStage Stage, string Checklist, string? Destination, string Status)>();
        var skipped = new List<OperationsCaseStage>();
        foreach (var row in legacy)
        {
            var used = row.Id == current.Id || row.Status == "COMPLETED";
            var ownsLeg = legs.Where(l => LegOwner(l) == row.Id || l.DestinationStageId == row.Id).ToArray();
            var matches = proposed.Where(p =>
                p.Kind is ("TRANSIT" or "REGIONAL" or OperationsDynamicRoutingPlan.Transversal) && ownsLeg.Any(l => LegOwner(l) == row.Id && l.Id == p.LegId) ||
                p.Kind is ("HUB" or "DESTINATION") && ownsLeg.Any(l => l.DestinationStageId == row.Id && l.Id == p.LegId) ||
                singleSegment is not null && p.LegId == singleSegment.Id &&
                    (p.Kind == "TRANSIT" || p.Kind == "DESTINATION" && p.LocationId == singleSegment.ToLocationId) ||
                p.Kind == "ORIGIN" && row.DepartmentCode == p.Department && ownsLeg.Length == 0 &&
                    (p.LocationRole == "POL" || p.LocationId == routing.Commercial!.Pol.Id || directRegional && row.Id == current.Id)
            ).Where(p => p.Department == row.DepartmentCode).ToArray();
            if (!used && (row.Status is not ("PENDING" or "WAITING_ARRIVAL") || row.StartedAtUtc.HasValue || row.CompletedAtUtc.HasValue))
                return (null, "LEGACY_CONCURRENT_OR_FINISHED_WORKSPACE:" + row.Id);
            if (!used && matches.Length == 0)
            {
                if (ownsLeg.Length != 0 || await OperationsRoutingExecutionStore.HasProgressAsync(db, operation.Id, [row], ct))
                    return (null, "LEGACY_FUTURE_WORKSPACE_HAS_EVIDENCE:" + row.Id);
                skipped.Add(row);
                continue;
            }
            if (matches is not [var match] || ownsLeg.Any(l => l.Id != match.LegId &&
                    !(match.Kind == "HUB" && panama?.Road.Id == l.Id && panama.Entry.Id == match.LegId &&
                      LegOwner(l) == row.Id && routing.Plan.Segments.Any(s => s.Id == l.Id))) ||
                mapped.ContainsKey(match.Sequence))
                return (null, "LEGACY_WORKSPACE_PHYSICAL_IDENTITY_CONFLICT:" + row.Id);
            if (row.Status == "COMPLETED" && !row.TeamId.HasValue)
                return (null, "LEGACY_COMPLETED_WORKSPACE_TEAM_MISSING:" + row.Id);

            var checks = OperationsRoutingExecutionPolicy.Checklist(match, routing.Commercial!, routing.Services);
            var done = await db.CaseTasks.AsNoTracking().Where(t => t.CaseStageId == row.Id && t.RuleCode != null &&
                t.Status == "COMPLETED" && t.CompletedBy != null && t.CompletedAtUtc != null).ToArrayAsync(ct);
            for (var i = 0; i < checks.Length; i++)
            {
                var check = checks[i];
                var task = done.Where(t => t.RuleCode == check.Code).OrderByDescending(t => t.CompletedAtUtc).FirstOrDefault();
                if (task is not null && !check.RequiresActual)
                    checks[i] = check with { CompletedBy = task.CompletedBy, CompletedAt = task.CompletedAtUtc, Evidence = task.Id.ToString() };
            }
            var destination = row.DestinationCommonJson;
            if (destination is not null)
            {
                var saved = OperationsDestinationCommonPolicy.Read(destination);
                if (match.Kind is not ("HUB" or "DESTINATION") || saved.Count > 1 ||
                    saved.Count == 1 && !saved.ContainsKey(match.LegId?.ToString("D") ?? "legacy") &&
                    !(singleSegment?.Id == match.LegId && saved.ContainsKey("legacy")))
                    return (null, "LEGACY_DESTINATION_SCOPE_CONFLICT:" + row.Id);
                if (saved.Values.SingleOrDefault() is { } progress)
                    destination = OperationsDestinationCommonPolicy.Serialize(new() { ["routing"] = progress });
            }
            mapped.Add(match.Sequence, (row, match, JsonSerializer.Serialize(checks), destination, used ? row.Status : "PENDING"));
        }
        var executed = mapped.Where(x => x.Value.Status != "PENDING").Select(x => x.Key).Order().ToArray();
        if (!executed.SequenceEqual(Enumerable.Range(1, executed.Length)) ||
            !mapped.TryGetValue(executed.Length, out var active) || active.Legacy.Id != current.Id)
            return (null, "LEGACY_EXECUTED_PREFIX_DIFFERS:" + current.Id);

        var ids = legacy.Select(s => s.Id).ToArray();
        var assignments = await db.StageAssignments.Where(a => ids.Contains(a.CaseStageId) && a.ReleasedAtUtc == null).ToArrayAsync(ct);
        if (preserveOwners && mapped.Values.Any(value => value.Status != "COMPLETED" &&
            (value.Legacy.TeamId is Guid team && team != value.Stage.TeamId ||
             assignments.Any(a => a.CaseStageId == value.Legacy.Id && a.TeamId != value.Stage.TeamId))))
            return (null, "LEGACY_WORKSPACE_TEAM_CONFLICT");
        if (assignments.Any(a => skipped.Any(s => s.Id == a.CaseStageId)))
            return (null, "LEGACY_FUTURE_ASSIGNMENT_REQUIRES_REVIEW");
        if (!await OperationsRoutingExecutionStore.TeamsValidAsync(db, operation.CompanyId, routing.Plan.ParticipatingTeamIds, ct))
            return (null, "ROUTING_TEAM_REVIEW_REQUIRED");

        if (route is not null)
        {
            foreach (var pending in await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status == "PENDING").ToArrayAsync(ct))
            {
                if (await OperationsRoutingExecutionStore.HasProgressAsync(db, operation.Id, [pending], ct))
                    return (null, "ROUTING_FUTURE_STAGE_EVIDENCE:" + pending.Id);
                pending.Status = "SUPERSEDED"; pending.Version++;
            }
        }
        foreach (var row in skipped) { row.Status = "SKIPPED"; row.Version++; }
        foreach (var assignment in assignments) assignment.ReleasedAtUtc = now;
        await db.SaveChangesAsync(ct);

        foreach (var (row, match, checklist, destination, status) in mapped.Values)
        {
            var previous = assignments.SingleOrDefault(a => a.CaseStageId == row.Id);
            var team = row.Status == "COMPLETED" ? row.TeamId : match.TeamId;
            var assignee = previous?.UserId;
            if (!preserveOwners && status != "COMPLETED" && assignee is Guid user && (
                !await db.TeamMembers.AnyAsync(m => m.TeamId == team && m.UserId == user && m.IsAvailable, ct) ||
                !await eligibility.IsEligibleAsync(user, ct))) assignee = null;
            var planJson = JsonSerializer.Serialize(match);
            // The discriminator changes in place so every stage-owned FK retains the original identity.
            var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE operations.operations_case_stages
                SET is_routing_stage = true, plan_stage_id = {match.Id}, sequence = {match.Sequence},
                    kind = {match.Kind}, team_id = {team}, assignee_id = {assignee}, status = {status},
                    plan_json = CAST({planJson} AS jsonb), checklist_json = CAST({checklist} AS jsonb),
                    destination_common_json = CAST({destination} AS jsonb), version = version + 1
                WHERE id = {row.Id} AND version = {row.Version} AND NOT is_routing_stage
                """, ct);
            if (updated != 1) throw new DbUpdateConcurrencyException();
            db.Entry(row).State = EntityState.Detached;
            OperationsAuditWriter.Case(db, operation.Id, row.Id, actor, "operations.routing.recovered.legacy-stage",
                new { row.DepartmentCode, row.TeamId, row.Status, userId = previous?.UserId },
                new { match.Id, match.Sequence, match.Kind, team });
        }
        var error = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, actor, ct, reconcile: true);
        if (error is not null) return (null, error);
        route ??= await db.RoutingExecutions.SingleAsync(s => s.CaseId == operation.Id, ct);
        var owner = await db.RoutingExecutionStages.SingleAsync(s => s.Id == current.Id, ct);
        owner.AssigneeId ??= await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, owner, eligibility, ct);
        var departure = await db.OriginProgress.Where(p => p.CaseStageId == owner.Id)
            .Select(p => p.ActualDepartureAtUtc).SingleOrDefaultAsync(ct);
        if (owner.Kind == "ORIGIN" && departure.HasValue)
            await OperationsRoutingExecutionStore.StartTransversalTransitAsync(db, owner, departure.Value, ct);
        if (owner.Kind == OperationsDynamicRoutingPlan.Transversal)
        {
            // Keep the historical tracking row and activate the first local responsibility.
            var next = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id &&
                s.Kind != OperationsDynamicRoutingPlan.Transversal && s.Status == "PENDING")
                .OrderBy(s => s.Sequence).FirstOrDefaultAsync(ct);
            if (next is null) return (null, "ROUTING_NO_OPERATIONAL_STAGE");
            next.Status = "READY";
            next.StartedAtUtc = now;
            next.Version++;
            next.AssigneeId ??= await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, next, eligibility, ct);
            owner = next;
        }
        route.State = "ACTIVE"; route.Version++;
        return (owner, null);
    }
}
