using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Every handoff uses the same transaction lock as checklist mutations and reconciliation.</summary>
internal static class OperationsStageChecklistGate
{
    internal const string OpeningReviewRule = "OPENING_REVIEW";

    internal static Task LockAsync(OperationsDbContext db, Guid caseId, CancellationToken ct) =>
        OperationsChecklistSynchronizer.LockAsync(db, caseId, ct);

    internal static bool IsOpeningReviewStage(OperationsCase operation, OperationsCaseStage stage) =>
        stage.CaseId == operation.Id && stage.DepartmentCode == "APERTURAS" &&
        stage.Status == "PENDING_VALIDATION" && operation.Status == "PENDING_VALIDATION";

    internal static Task<string[]> OpeningPendingAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage stage, CancellationToken ct) => IsOpeningReviewStage(operation, stage)
        ? PendingAsync(db, operation, stage, OpeningReviewRule, ct)
        : Task.FromResult<string[]>(["APERTURE_REVIEW_CLOSED"]);

    internal static async Task<string[]> PendingAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage stage, string? transitionRule, CancellationToken ct)
    {
        if (stage.TeamId is null) return ["TEAM_NOT_ASSIGNED"];
        var serviceEntities = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id).ToArrayAsync(ct);
        var services = serviceEntities.Select(s=>new OperationsChecklistPolicy.Service(s.ServiceCode,s.ServiceName)).ToArray();
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED").ToArrayAsync(ct);
        var transports = OperationsPanamaHandoffPolicy.ChecklistTransports(stage.DepartmentCode, legs);
        var assignedTeam = await db.Teams.AsNoTracking().Where(t => t.Id == stage.TeamId && t.CompanyId == operation.CompanyId).Select(t => t.Name).SingleOrDefaultAsync(ct);
        var rules = OperationsChecklistPolicy.Rules(stage.DepartmentCode, operation.ModalityCode,
            operation.DestinationCountryCode, operation.OpeningDataJson, services, operation.OriginCountryCode, transports, assignedTeam);
        if (stage.DepartmentCode == "APERTURAS" && rules.Length == 0) return ["OPENING_CHECKLIST_INITIALIZATION_REQUIRED"];
        OperationsDestinationCommonPolicy.Check[] destinationChecks=[];
        if(OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not null)
        {
            var stages=await db.CaseStages.AsNoTracking().Where(s=>s.CaseId==operation.Id).ToArrayAsync(ct);
            var docs=await db.Documents.AsNoTracking().Where(d=>d.Status != "REMOVED" && d.CaseId==operation.Id && d.AccessClass==OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
            var allTasks=await db.CaseTasks.AsNoTracking().Where(t=>t.CaseId==operation.Id).ToArrayAsync(ct);
            destinationChecks=OperationsDestinationCommonPolicy.StageChecks(operation,stage,legs,serviceEntities,stages,docs,allTasks,DateTimeOffset.UtcNow);
            rules=rules.Concat(destinationChecks.Select(c=>new OperationsChecklistPolicy.Rule(c.Code,c.Title))).ToArray();
        }
        var tasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == operation.Id &&
            (t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) ||
             t.CaseStageId == null && t.OwnerTeamId == stage.TeamId)).ToArrayAsync(ct);
        var pending = OperationsStageChecklistPolicy.Pending(rules, tasks, transitionRule);
        if (stage.DepartmentCode == "APERTURAS") return pending;
        if (stage.DepartmentCode == "TRANSITO" && rules.Any(r => r.Code == "TRANSIT_2027_ORIGIN_REVIEW"))
        {
            // Gate and tracking read the same persisted confirmation; a stale derived row cannot override it.
            var current = OperationsTransitTrackingPolicy.ReviewIsCurrent(TransitTracking.Read(stage.TransitTrackingJson).OriginReview, operation);
            pending = pending.Where(code => code != "TRANSIT_2027_ORIGIN_REVIEW")
                .Concat(current ? Array.Empty<string>() : new[] { "TRANSIT_2027_ORIGIN_REVIEW" }).ToArray();
        }
        pending=pending.Concat(destinationChecks.Where(c=>!c.Complete).Select(c=>c.Code)).Distinct(StringComparer.Ordinal).ToArray();
        var opening = OperationsCargoDetail.OperationalFacts(operation.Id,operation.OpeningDataJson,operation.CargoDetailJson,operation.ModalityCode);
        if (stage.DepartmentCode == "COORDINACION_ORIGEN" && OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening))
        {
            var fclDocuments = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == operation.Id && d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
            var hasShippingOrder = OperationsFclChecklistPolicy.HasShippingOrder(fclDocuments, stage.Id);
            var departureConfirmed = OperationsFclChecklistPolicy.DepartureConfirmed(await db.OriginProgress.AsNoTracking().SingleOrDefaultAsync(p => p.CaseStageId == stage.Id, ct), DateTimeOffset.UtcNow);
            var prealert = await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && x.ActionCode == "operations.origin.prealert.queued", ct);
            var transferred = await db.CaseAuditEntries.AnyAsync(x => x.CaseStageId == stage.Id && (x.ActionCode == "operations.origin.fcl.transferred" || x.ActionCode == "operations.origin.lcl.transferred"), ct);
            return pending.Concat(rules.Where(r => OperationsMaritimeChecklistPolicy.FactAutomatic(r.Code, operation.ModalityCode, opening) &&
                !OperationsMaritimeChecklistPolicy.CurrentFacts(r.Code, operation.ModalityCode, opening, DateTimeOffset.UtcNow, hasShippingOrder, departureConfirmed, prealert, transferred)).Select(r => r.Code)).Distinct(StringComparer.Ordinal).ToArray();
        }
        if (stage.DepartmentCode == "COORDINACION_ORIGEN" && OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening))
        {
            var airDocuments = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == operation.Id && d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
            OperationsAirChecklistPolicy.FillItineraryDates(opening, legs);
            return pending.Where(code => !OperationsAirChecklistPolicy.FactAutomatic(code))
                .Concat(rules.Where(r => !OperationsAirChecklistPolicy.CurrentFacts(r.Code, opening, airDocuments, services) ||
                (OperationsAirChecklistPolicy.NeedsEvidence(r.Code) && !tasks.Any(t => t.RuleCode == r.Code && !string.IsNullOrWhiteSpace(t.Details))))
                .Select(r => r.Code)).Distinct(StringComparer.Ordinal).ToArray();
        }
        if (!OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening)) return pending;
        var documents = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == operation.Id && d.OwnerStageId == stage.Id &&
            d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
        return pending.Concat(rules.Where(r => OperationsChecklistPolicy.IsBlockingRule(r.Code) && (!OperationsFtlChecklistPolicy.CurrentFacts(r.Code, opening, documents) ||
            (OperationsFtlChecklistPolicy.NeedsEvidence(r.Code) && !tasks.Any(t => t.RuleCode == r.Code && !string.IsNullOrWhiteSpace(t.Details)))))
            .Select(r => r.Code)).Distinct(StringComparer.Ordinal).ToArray();
    }

    // Reconcile persisted evidence before deciding. The enclosing transaction commits
    // generated completions and the handoff together; rejection rolls everything back.
    internal static async Task<IResult?> CheckAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage stage, Guid actor, string? transitionRule, CancellationToken ct, bool allowAutomaticHandoff = true,
        Guid? currentSegment = null)
    {
        if (stage.DepartmentCode is not ("APERTURAS" or "DOCUMENTACION" or "FINANZAS") &&
            await OperationsRoutingExecutionStore.HasPlanAsync(db,operation.Id,ct))
            return Results.Conflict(new {code="ROUTING_USE_DYNAMIC_EXECUTION"});
        await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct, allowHandoff: allowAutomaticHandoff);
        await db.SaveChangesAsync(ct);
        var pending = await PendingAsync(db, operation, stage, transitionRule, ct);
        if (pending.Length != 0)
            return Results.Conflict(new { code = "OPERATIONS_STAGE_CHECKLIST_INCOMPLETE", stageId = stage.Id, pendingCount = pending.Length, pendingCodes = pending });
        if (stage.DepartmentCode is not ("APERTURAS" or "DOCUMENTACION"))
        {
            var final = stage.DepartmentCode == "FINANZAS" ||
                (OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not null &&
                 (currentSegment is Guid legId
                    ? await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id && l.Id == legId &&
                        l.DestinationStageId == stage.Id && l.DestinationKind == "FINAL", ct)
                    : OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) == operation.DestinationCountryCode));
            var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation,
                new(stage.Id, currentSegment, AllCosts: final), ct, closing: stage.DepartmentCode == "FINANZAS");
            if (commercial is not null) return Results.Conflict(new { code = commercial });
        }
        if (transitionRule is not null)
        {
            var tasks = await db.CaseTasks.Where(t => t.CaseId == operation.Id && t.CaseStageId == stage.Id &&
                (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId) && t.RuleCode == transitionRule &&
                (t.Status == "PENDING" || t.Status == "IN_PROGRESS")).ToArrayAsync(ct);
            foreach (var task in tasks)
            {
                task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = DateTimeOffset.UtcNow;
                task.CompletionSource = "AUTOMATIC"; task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++;
                OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.checklist.automatically-completed",
                    null, new { task.Id, transitionRule, task.CompletedAtUtc });
            }
        }
        return null;
    }
}
