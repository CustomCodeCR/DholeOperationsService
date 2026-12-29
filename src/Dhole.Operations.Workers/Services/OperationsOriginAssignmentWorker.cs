using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

/// <summary>
/// Durable reconciliation of the validated Aperturas -> Origen handoff.
/// The API attempts the assignment immediately, while this worker recovers
/// crashes and pool changes without duplicating a stage or an assignment.
/// A missing eligible team leaves the stage pending for supervisor action.
/// </summary>
public sealed class OperationsOriginAssignmentWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<OperationsOriginAssignmentWorker> logger, IConfiguration configuration) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var roadRecoveryAt = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                if (DateTimeOffset.UtcNow >= roadRecoveryAt)
                {
                    await OperationsRoadOwnershipRecovery.RunAsync(scopeFactory, logger, stoppingToken);
                    roadRecoveryAt = DateTimeOffset.UtcNow.AddMinutes(5);
                }
                if (configuration.GetValue<bool>("OperationsRoutingExecution:Enabled"))
                {
                    var plans = await db.RoutingExecutions.AsNoTracking()
                        .Where(r => (r.State == "ACTIVE" || r.State == "PREPARED") && db.Cases.Any(c => c.Id == r.CaseId &&
                            (c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA")))
                        .Select(r => new { r.CaseId, r.PlanJson }).ToArrayAsync(stoppingToken);
                    foreach (var plan in plans)
                    {
                        try
                        {
                            var saved = JsonSerializer.Deserialize<DynamicRoutingPlan>(plan.PlanJson);
                            if (saved is null || !saved.Stages.Any(s => s.Kind is "ORIGIN" or "DESTINATION" or "HUB" or "REGIONAL")) continue;
                            using var repair = scopeFactory.CreateScope();
                            await OperationsRoutingExecutionStore.RepairCoverageAsync(repair.ServiceProvider.GetRequiredService<OperationsDbContext>(),
                                plan.CaseId, repair.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { logger.LogWarning(error, "Unable to reconcile route ownership for case {CaseId}", plan.CaseId); }
                    }
                    var unstaffed = await db.RoutingExecutionStages.AsNoTracking().Where(s =>
                        s.Kind != OperationsDynamicRoutingPlan.Transversal &&
                        (s.Status == "READY" || s.Status == "IN_PROGRESS") && s.AssigneeId == null && db.Cases.Any(c => c.Id == s.CaseId &&
                            c.Status != "CANCELLED" && c.Status != "COMPLETED"))
                        .OrderBy(s => s.StartedAtUtc).Select(s => s.CaseId).ToArrayAsync(stoppingToken);
                    foreach (var caseId in unstaffed)
                    {
                        try
                        {
                            using var dispatch = scopeFactory.CreateScope();
                            await OperationsRoutingExecutionStore.RetryOperatorAsync(dispatch.ServiceProvider.GetRequiredService<OperationsDbContext>(),
                                caseId, dispatch.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), stoppingToken);
                        }
                        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                        { logger.LogWarning(error, "Unable to recover routing assignment for case {CaseId}", caseId); }
                    }
                }
                // Retired Origin/Transit coverage is never a valid operational responsibility.
                var obsoleteTeams = (await db.Teams.AsNoTracking().Where(t => t.DepartmentCode == "COORDINACION_ORIGEN")
                    .Select(t => new { t.Id, t.DepartmentCode, t.Name }).ToArrayAsync(stoppingToken))
                    .Where(t => OperationsOriginRouting.IsLegacyTransitTeam(t.DepartmentCode, t.Name)).Select(t => t.Id).ToArray();
                if (obsoleteTeams.Length > 0)
                {
                    var obsoleteStages = await db.CaseStages.AsNoTracking().Where(s =>
                        s.DepartmentCode == "COORDINACION_ORIGEN" && (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        s.Case.Status != "COMPLETED" && s.Case.Status != "CANCELLED" &&
                        ((s.TeamId.HasValue && obsoleteTeams.Contains(s.TeamId.Value)) ||
                         db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null && obsoleteTeams.Contains(a.TeamId))))
                        .Select(s => s.Id).ToArrayAsync(stoppingToken);
                    foreach (var stageId in obsoleteStages)
                    {
                        try
                        {
                            using var repairScope = scopeFactory.CreateScope();
                            await OperationsLegacyTransitOriginRepair.RepairAsync(
                                repairScope.ServiceProvider.GetRequiredService<OperationsDbContext>(), stageId, stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { logger.LogWarning(error, "Unable to repair obsolete Origin coverage for stage {StageId}", stageId); }
                    }
                }
                var recovery = await OperationsOriginAssignmentRecovery.Candidates(db)
                    .Select(s => new { s.Id, s.CaseId, s.Case.CreatedBy, AuditActor = db.CaseAuditEntries
                        .Where(a => a.CaseId == s.CaseId && a.ActorUserId != null && a.ActorUserId != Guid.Empty &&
                            (a.ActionCode == "operations.aperture.validation.reviewed" || a.ActionCode == "operations.aperture.validation.policy-reconciled"))
                        .OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id).Select(a => a.ActorUserId).FirstOrDefault(),
                        Actor = db.ApertureValidations
                        .Where(v => v.CaseStage.CaseId == s.CaseId && v.CaseStage.DepartmentCode == "APERTURAS" &&
                            v.CaseStage.Status == "COMPLETED" && v.Status == "APPROVED" && v.UserId != Guid.Empty)
                        .OrderByDescending(v => v.ReviewedAtUtc).ThenBy(v => v.Id).Select(v => v.UserId).FirstOrDefault() })
                    .ToArrayAsync(stoppingToken);
                foreach (var stage in recovery)
                {
                    var actor = stage.Actor != Guid.Empty ? stage.Actor : stage.AuditActor ?? stage.CreatedBy;
                    if (actor == Guid.Empty) continue;
                    try
                    {
                        using var repairScope = scopeFactory.CreateScope();
                        await repairScope.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                            new AssignStageCommand(stage.CaseId, stage.Id, actor, RecoverValidatedOrigin: true), stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { logger.LogWarning(error, "Unable to reconcile current operational assignment for {CaseId}", stage.CaseId); }
                }

                var recoveryIds = recovery.Select(r => r.Id).ToArray();
                var candidates = await db.CaseStages.AsNoTracking()
                    .Where(stage => stage.DepartmentCode == "COORDINACION_ORIGEN"
                        && stage.Status == "PENDING"
                        && (stage.Case.Status == "APERTURA_VALIDADA" ||
                            (stage.Case.ApertureType == "MANUAL" && stage.Case.Status == "OPEN")) &&
                        (stage.Case.ApertureType != "AUTOMATIC" ||
                         !db.StageAssignments.Any(a => a.CaseStageId == stage.Id)) &&
                        !recoveryIds.Contains(stage.Id))
                    .OrderBy(stage => stage.StartedAtUtc)
                    .ThenBy(stage => stage.Id)
                    .Select(stage => new { stage.Id, stage.CaseId, stage.Case.ApertureType, stage.Case.CreatedBy })
                    .ToArrayAsync(stoppingToken);

                foreach (var stage in candidates)
                {
                    // The final validator is the actual author of the transition.
                    // Do not fabricate a shared Operations user for the worker.
                    var actor = stage.ApertureType == "MANUAL" ? stage.CreatedBy : await db.ApertureValidations.AsNoTracking()
                        .Where(validation =>
                            validation.CaseStage.CaseId == stage.CaseId
                            && validation.Status == "APPROVED")
                        .OrderByDescending(validation => validation.ReviewedAtUtc)
                        .Select(validation => validation.UserId)
                        .FirstOrDefaultAsync(stoppingToken);
                    if (actor == Guid.Empty) continue;
                    try
                    {
                        // PostgreSQL advisory locking and the partial unique
                        // index on the active stage assignment ensure idempotence.
                        using var assignmentScope = scopeFactory.CreateScope();
                        var caseAssigner = assignmentScope.ServiceProvider.GetRequiredService<AssignStageHandler>();
                        await caseAssigner.HandleAsync(
                            new AssignStageCommand(stage.CaseId, stage.Id, actor),
                            stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        logger.LogError(error,
                            "Unable to reconcile Origin pool for case {CaseId}", stage.CaseId);
                    }
                }

                // Historical recovery is explicitly opt-in; audit candidates in preview
                // without changing closed cases, manual ownership or waiting stages.
                var incompleteLandOrigin = await db.CaseStages.AsNoTracking()
                    .Where(stage => stage.DepartmentCode == "COORDINACION_ORIGEN" &&
                        (stage.Status == "PENDING" || stage.Status == "READY" || stage.Status == "IN_PROGRESS") &&
                        (stage.Case.Status == "ACTIVE" || stage.Case.Status == "OPEN" || stage.Case.Status == "APERTURA_VALIDADA") &&
                        (stage.Case.ModalityCode == "FTL" || stage.Case.ModalityCode == "LTL") &&
                        stage.TeamId == null &&
                        !db.StageAssignments.Any(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null) &&
                        (stage.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status == "COMPLETED") ||
                         stage.Case.ApertureType == "MANUAL" && !stage.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS")))
                    .Select(stage => new { stage.CaseId, StageId = stage.Id, stage.Case.CreatedBy }).ToArrayAsync(stoppingToken);
                if (configuration.GetValue<bool>("OperationsHistoricalRecovery:Apply"))
                {
                    foreach (var item in incompleteLandOrigin)
                    {
                        if (item.CreatedBy == Guid.Empty) continue;
                        try
                        {
                            using var repairScope = scopeFactory.CreateScope();
                            await repairScope.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                                new AssignStageCommand(item.CaseId, item.StageId, item.CreatedBy), stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { logger.LogWarning(error, "Historical Origin recovery failed for {CaseId}", item.CaseId); }
                    }
                }
                else if (incompleteLandOrigin.Length > 0)
                    logger.LogDebug("Historical Origin recovery dry-run: {Count} unassigned land stages", incompleteLandOrigin.Length);

                // Reuse assignment transactions for legacy owners without migrating their stage identities.
                var legacyStages = await db.CaseStages.AsNoTracking()
                    .Where(s => (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        (s.Case.Status == "ACTIVE" || s.Case.Status == "OPEN" || s.Case.Status == "APERTURA_VALIDADA") &&
                        !db.RoutingExecutions.Any(r => r.CaseId == s.CaseId) &&
                        (s.DepartmentCode == "COORDINACION_ORIGEN" || s.DepartmentCode == "PANAMA" ||
                         s.DepartmentCode == "COSTA_RICA" || s.DepartmentCode.StartsWith("DESTINO_") ||
                         s.DepartmentCode == "TRANSITO" && (s.Case.ModalityCode == "FTL" || s.Case.ModalityCode == "LTL")) &&
                        (s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status == "COMPLETED") ||
                         s.Case.ApertureType == "MANUAL" && !s.Case.Stages.Any(a =>
                             a.DepartmentCode == "APERTURAS" && a.Status != "SKIPPED")))
                    .Select(s => new { s.Id, s.CaseId, s.DepartmentCode, s.TeamId, s.Case.CreatedBy, s.Case.ModalityCode,
                        s.Case.OriginCountryCode, s.Case.DestinationCountryCode,
                        Team = db.Teams.Where(t => t.Id == s.TeamId && t.IsActive).Select(t => t.Name).FirstOrDefault(),
                        Assigned = db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null &&
                            a.TeamId == s.TeamId && db.TeamMembers.Any(m => m.TeamId == a.TeamId && m.UserId == a.UserId)) })
                    .ToArrayAsync(stoppingToken);
                foreach (var stage in legacyStages)
                {
                    var isOrigin = stage.DepartmentCode == "COORDINACION_ORIGEN";
                    var country = isOrigin ? stage.OriginCountryCode : OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode);
                    var coverage = OperationsOriginRouting.StageCoverage(isOrigin ? "ORIGIN" : "DESTINATION",
                        stage.ModalityCode, country, stage.OriginCountryCode, stage.DestinationCountryCode);
                    var regionalTransit = stage.DepartmentCode == "TRANSITO" && OperationsOriginRouting.IsRegionalRoad(
                        stage.ModalityCode, stage.OriginCountryCode, stage.DestinationCountryCode);
                    if (coverage is null && !regionalTransit && !(isOrigin && stage.OriginCountryCode is (null or "CR") &&
                        stage.ModalityCode is ("FTL" or "LTL"))) continue;
                    if (stage.Assigned && stage.Team == (coverage?.Team ?? OperationsOriginRouting.CentralAmericaTeam)) continue;
                    try
                    {
                        using var repair = scopeFactory.CreateScope();
                        await repair.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                            new AssignStageCommand(stage.CaseId, stage.Id, stage.CreatedBy, RepairRegionalRoad: true), stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { logger.LogWarning(error, "Unable to reconcile legacy ownership for case {CaseId}", stage.CaseId); }
                }

                // Repair historical confirmed departures before processing the Transit pool.
                // A short, targeted retry uses the same collaboration lock and persisted facts
                // as the API; the broad checklist backfill is not on the critical path.
                var confirmedOrigins = await (from progress in db.OriginProgress.AsNoTracking()
                    join stage in db.CaseStages.AsNoTracking() on progress.CaseStageId equals stage.Id
                    where stage.DepartmentCode == "COORDINACION_ORIGEN" && stage.TeamId != null &&
                        (stage.Status == "READY" || stage.Status == "IN_PROGRESS" ||
                         (stage.Status == "COMPLETED" &&
                          db.CaseAuditEntries.Any(a => a.CaseStageId == stage.Id && a.ActionCode == "operations.origin.prealert.dispatch.registered") &&
                          !db.CaseAuditEntries.Any(a => a.CaseStageId == stage.Id && a.ActionCode == "operations.origin.prealert.queued"))) &&
                        stage.Case.Status != "CANCELLED" && stage.Case.Status != "COMPLETED" &&
                        progress.ActualDepartureAtUtc != null && progress.DepartureEventId != null
                    select stage.CaseId).Distinct().ToArrayAsync(stoppingToken);
                foreach (var caseId in confirmedOrigins)
                {
                    try
                    {
                        using var repairScope = scopeFactory.CreateScope();
                        var repair = repairScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                        await using var tx = await repair.Database.BeginTransactionAsync(stoppingToken);
                        await OperationsChecklistSynchronizer.ReconcileAsync(repair, caseId, stoppingToken);
                        await repair.SaveChangesAsync(stoppingToken);
                        await tx.CommitAsync(stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        logger.LogWarning(error, "Unable to reconcile confirmed Origin for case {CaseId}", caseId);
                    }
                }

                // Recover confirmed Panama arrivals that were left under Transit by the old workflow.
                if (configuration.GetValue<bool>("OperationsWorkflow2027:Enabled") &&
                    configuration.GetValue<bool>("OperationsItinerary:Enabled"))
                {
                    var panamaCases = await (from leg in db.ItineraryLegs.AsNoTracking()
                        join stage in db.CaseStages.AsNoTracking() on leg.TransitStageId equals stage.Id
                        where leg.TransportCode == "MARITIME" && leg.ToCountryCode == "PA" &&
                            leg.DestinationKind == "ENTRY_TRANSFER" && leg.Status == "COMPLETED" && leg.ActualArrivalAtUtc != null &&
                            stage.DepartmentCode == "TRANSITO" && (stage.Status == "PENDING" || stage.Status == "READY" || stage.Status == "IN_PROGRESS" ||
                                (stage.Status == "COMPLETED" &&
                                    (db.CaseStages.Any(receiver => receiver.Id == leg.DestinationStageId && receiver.Status == "WAITING_ARRIVAL") ||
                                     db.CaseTasks.Any(task => task.CaseStageId == stage.Id && task.RuleCode == "TRANSIT_2027_DESTINATION_HANDOVER" &&
                                        (task.Status == "PENDING" || task.Status == "IN_PROGRESS"))))) &&
                            stage.Case.Status != "COMPLETED" && stage.Case.Status != "CANCELLED"
                        select leg.CaseId).Distinct().ToArrayAsync(stoppingToken);
                    foreach (var id in panamaCases)
                    {
                        try
                        {
                            using var repairScope = scopeFactory.CreateScope();
                            await OperationsPanamaHandoff.RepairAsync(repairScope.ServiceProvider.GetRequiredService<OperationsDbContext>(), id, stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { logger.LogWarning(error, "Unable to reconcile Panama handoff for {CaseId}", id); }
                    }
                }

                // Repair already assigned direct land/air cases before the maritime pool runs.
                var historical = await db.CaseStages.AsNoTracking()
                    .Where(s => s.DepartmentCode == "TRANSITO" && (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        s.Case.Status != "CANCELLED" && s.Case.Status != "COMPLETED")
                    .Select(s => s.Case).ToArrayAsync(stoppingToken);
                foreach (var operation in historical)
                {
                    try
                    {
                        if (OperationsTransportOwnership.Transport(operation) is not ("ROAD" or "AIR")) continue;
                        using var repairScope = scopeFactory.CreateScope();
                        var repair = repairScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                        await OperationsDirectOwnershipRepair.RepairAsync(repair, operation.Id, stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { logger.LogWarning(error, "Unable to repair direct tracking ownership for {CaseId}", operation.Id); }
                }
                var recovered = await (from audit in db.CaseAuditEntries.AsNoTracking()
                    join stage in db.CaseStages.AsNoTracking() on audit.CaseStageId equals (Guid?)stage.Id
                    where (audit.ActionCode == OperationsTransportOwnership.Reassigned ||
                        audit.ActionCode == "operations.origin.route.reassignment.queued") && audit.ActorUserId != null &&
                        stage.DepartmentCode == "COORDINACION_ORIGEN" && stage.Status == "PENDING" &&
                        stage.Case.Status != "CANCELLED" && stage.Case.Status != "COMPLETED"
                    orderby audit.OccurredAtUtc descending
                    select new { stage.CaseId, StageId = stage.Id, Actor = audit.ActorUserId!.Value }).ToArrayAsync(stoppingToken);
                foreach (var item in recovered.DistinctBy(x => x.StageId))
                {
                    try
                    {
                        using var assignmentScope = scopeFactory.CreateScope();
                        await assignmentScope.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                            new AssignStageCommand(item.CaseId, item.StageId, item.Actor), stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    { logger.LogWarning(error, "Unable to assign responsible direct tracking team for {CaseId}", item.CaseId); }
                }

                // Only durable receipts from the opt-in transfer command qualify.
                // Reuse the same assignment handler, advisory pool lock and retry.
                var pendingTransit = await (from transfer in db.OriginTransfers.AsNoTracking()
                    join stage in db.CaseStages.AsNoTracking() on transfer.TransitStageId equals stage.Id
                    where stage.CaseId == transfer.CaseId && stage.DepartmentCode == "TRANSITO" &&
                        stage.Status == "PENDING" && stage.Case.Status == "ACTIVE"
                    orderby transfer.TransferredAtUtc, transfer.Id
                    select new { transfer.CaseId, StageId = stage.Id, transfer.ActorUserId }).ToArrayAsync(stoppingToken);
                var automaticFclTransit = await (from entry in db.CaseAuditEntries.AsNoTracking()
                    join stage in db.CaseStages.AsNoTracking() on entry.CaseStageId equals (Guid?)stage.Id
                    where entry.CaseId == stage.CaseId && (entry.ActionCode == "operations.origin.fcl.transit.queued" || entry.ActionCode == "operations.origin.lcl.transit.queued" || entry.ActionCode == "operations.origin.road.transit.queued" || entry.ActionCode == "operations.origin.air.transit.queued") && entry.ActorUserId != null &&
                        stage.DepartmentCode == "TRANSITO" && stage.Status == "PENDING" && stage.Case.Status == "ACTIVE"
                    select new { stage.CaseId, StageId = stage.Id, ActorUserId = entry.ActorUserId!.Value }).ToArrayAsync(stoppingToken);
                foreach (var stage in pendingTransit.Concat(automaticFclTransit).DistinctBy(x => x.StageId))
                {
                    try
                    {
                        using var assignmentScope = scopeFactory.CreateScope();
                        var caseAssigner = assignmentScope.ServiceProvider.GetRequiredService<AssignStageHandler>();
                        await caseAssigner.HandleAsync(new AssignStageCommand(stage.CaseId, stage.StageId, stage.ActorUserId),
                            stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        logger.LogError(error, "Unable to reconcile Transit pool for case {CaseId}", stage.CaseId);
                    }
                }
                if (configuration.GetValue<bool>("OperationsWorkflow2027:Enabled"))
                {
                    // Documentation is transversal from opening, independent of itinerary/arrival.
                    // Serialize the backfill with workflow preparation and publish a durable invalidation.
                    var missingDocumentation = await db.Cases.AsNoTracking().Where(c =>
                        (c.Status == "PENDING_VALIDATION" || c.Status == "APERTURA_REQUIERE_CAMBIOS" || c.Status == "APERTURA_VALIDADA" || c.Status == "OPEN" || c.Status == "ACTIVE" || c.Status == "DRAFT") &&
                        !c.Stages.Any(s => s.DepartmentCode == "DOCUMENTACION"))
                        .Select(c => c.Id).ToArrayAsync(stoppingToken);
                    foreach (var id in missingDocumentation)
                    {
                        try
                        {
                            using var repairScope = scopeFactory.CreateScope();
                            var repair = repairScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                            await using var tx = await repair.Database.BeginTransactionAsync(stoppingToken);
                            var key = "operations-collaboration:" + id.ToString("N");
                            await repair.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", stoppingToken);
                            var workflowKey = "operations-workflow-2027:" + id.ToString("N");
                            await repair.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({workflowKey}, 0));", stoppingToken);
                            var operation = await repair.Cases.SingleOrDefaultAsync(c => c.Id == id, stoppingToken);
                            if (operation is null || operation.Status is "CANCELLED" or "COMPLETED" ||
                                await repair.CaseStages.AnyAsync(s => s.CaseId == id && s.DepartmentCode == "DOCUMENTACION", stoppingToken)) continue;
                            var stage = new OperationsCaseStage { CaseId = id, DepartmentCode = "DOCUMENTACION", Status = "PENDING" };
                            repair.Set<OperationsCaseStage>().Add(stage);
                            operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                            OperationsAuditWriter.Case(repair, id, stage.Id, operation.CreatedBy, "operations.workflow.stage.queued", null, new { stage.DepartmentCode, stage.Status });
                            repair.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id, version = operation.Version })));
                            await repair.SaveChangesAsync(stoppingToken);
                            await OperationsChecklistSynchronizer.ReconcileAsync(repair, id, stoppingToken);
                            await repair.SaveChangesAsync(stoppingToken);
                            await tx.CommitAsync(stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { logger.LogWarning(error, "Unable to prepare documentary checklist for {CaseId}", id); }
                    }
                    // Only stages with a durable queue receipt from the workflow API or documentary preparation.
                    // Select stages rather than audit rows. An old unstaffed pool must not
                    // consume the first 500 receipts indefinitely and starve later stages.
                    // Recover active stages only when they have a durable queue receipt.
                    var queued = await db.CaseStages.AsNoTracking()
                        .Where(stage => (stage.Status == "PENDING" || stage.Status == "READY" || stage.Status == "IN_PROGRESS") &&
                            (stage.Case.Status == "ACTIVE" || stage.Case.Status == "APERTURA_VALIDADA" || stage.Case.Status == "OPEN" ||
                             stage.DepartmentCode == "DOCUMENTACION" && (stage.Case.Status == "PENDING_VALIDATION" || stage.Case.Status == "APERTURA_REQUIERE_CAMBIOS" || stage.Case.Status == "DRAFT")) &&
                            !db.StageAssignments.Any(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null))
                        .Select(stage => new {
                            stage.CaseId, StageId = stage.Id,
                            Actor = db.CaseAuditEntries.AsNoTracking()
                                .Where(entry => entry.CaseId == stage.CaseId && entry.CaseStageId == stage.Id &&
                                    entry.ActionCode == "operations.workflow.stage.queued" && entry.ActorUserId != null)
                                .OrderByDescending(entry => entry.OccurredAtUtc).ThenByDescending(entry => entry.Id)
                                .Select(entry => entry.ActorUserId).FirstOrDefault()
                        })
                        .Where(item => item.Actor != null && item.Actor != Guid.Empty)
                        .OrderBy(item => item.StageId).ToArrayAsync(stoppingToken);
                    foreach (var item in queued)
                    {
                        try
                        {
                            using var assignmentScope = scopeFactory.CreateScope();
                            await assignmentScope.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                                new AssignStageCommand(item.CaseId, item.StageId, item.Actor!.Value), stoppingToken);
                        }
                        catch (Exception error) when (error is not OperationCanceledException)
                        {
                            logger.LogError(error, "Unable to reconcile workflow stage {StageId}", item.StageId);
                        }
                    }
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(error, "Origin assignment reconciliation cycle failed");
            }

            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}
