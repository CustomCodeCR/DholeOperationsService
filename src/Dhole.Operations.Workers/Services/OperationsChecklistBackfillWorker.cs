using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Workers.Services;

/// <summary>Backfills active assigned cases and repairs missed invalidations.
/// The durable event consumer handles subsequent changes immediately.</summary>
public sealed class OperationsChecklistBackfillWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<OperationsChecklistBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await RecoverDocumentaryStagesAsync(ct);
            await RecoverDestinationStagesAsync(ct);
            await RecoverRoutingInstancesAsync(ct);
            if (configuration.GetValue("OperationsChecklist:Enabled", true))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    var ids = await db.Cases.AsNoTracking().Where(c => c.Status != "CANCELLED" && c.Status != "COMPLETED" &&
                        (c.Stages.Any(s => (s.TeamId != null || s.DepartmentCode == "DOCUMENTACION" || s.DepartmentCode == "APERTURAS") && s.Status != "SKIPPED") ||
                         db.RoutingExecutionStages.Any(s => s.CaseId == c.Id && s.DepartmentCode == "COORDINACION_ORIGEN" &&
                            (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS")))).Select(c => c.Id).ToArrayAsync(ct);
                    foreach (var id in ids)
                    {
                        try
                        {
                            using var itemScope = scopes.CreateScope();
                            var item = itemScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                            await using var tx = await item.Database.BeginTransactionAsync(ct);
                            await OperationsChecklistSynchronizer.ReconcileAsync(item, id, ct, allowHandoff: false);
                            await item.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested)
                        { logger.LogWarning("Checklist reconciliation failed for case {CaseId} ({ErrorType})",id,ex.GetType().Name); }
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                { logger.LogWarning("Checklist reconciliation cycle failed ({ErrorType})",ex.GetType().Name); }
            }
            await Task.Delay(TimeSpan.FromMinutes(5),ct);
        }
    }
    private async Task RecoverRoutingInstancesAsync(CancellationToken ct)
    {
        try
        {
            using var scan = scopes.CreateScope();
            var db = scan.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var routes = await (from operation in db.Cases.AsNoTracking()
                join execution in db.RoutingExecutions.AsNoTracking() on operation.Id equals execution.CaseId into executions
                from route in executions.DefaultIfEmpty()
                where operation.Status == "PENDING_VALIDATION" && (route == null || route.State == "PREPARED") ||
                    (route == null || route.State == "PREPARED" || route.State == "ACTIVE") &&
                    (operation.Status == "ACTIVE" || operation.Status == "OPEN" || operation.Status == "APERTURA_VALIDADA") &&
                    (route != null || operation.Stages.Any(s => s.DepartmentCode == "APERTURAS" && s.Status == "COMPLETED"))
                orderby operation.Idtra == "IDTRA13138" || operation.Idtra == "IDTRA13140" descending
                select new { CaseId = operation.Id,
                    PlanJson = route == null ? null : route.PlanJson, operation.Version, operation.Status,
                    Count = db.RoutingExecutionStages.Count(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED") })
                .ToArrayAsync(ct);
            foreach (var route in routes)
            {
                try
                {
                    var plan = route.PlanJson is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson);
                    var openingBlocked = route.Status == "PENDING_VALIDATION" &&
                        (plan is null || plan.RequiresReview || route.Count == 0);
                    var truncated = plan is { Stages.Length: 1, OpeningWarnings.Length: > 0 };
                    var missingTransversal = plan is { Stages.Length: > 1 } &&
                        plan.Stages.Any(s => s.Kind == "HUB" && s.Country == "PA") &&
                        !plan.Stages.Any(s => s.Kind == OperationsDynamicRoutingPlan.Transversal);
                    if (!openingBlocked && plan is not null && !truncated && !missingTransversal &&
                        (plan.RequiresReview || route.Count >= plan.Stages.Length)) continue;
                    using var item = scopes.CreateScope();
                    var resolver = item.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>();
                    var context = item.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    var result = await OperationsRoutingReconciliation.ReconcileAsync(context, route.CaseId, null, true,
                        (operation, token) => OperationsOpeningRouting.ResolveAsync(context, operation,
                            resolver.ResolveRoutingLocationsAsync, token, historical: true,
                            resolveIncoterms: resolver.ResolveRoutingIncotermsAsync),
                        item.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), ct, route.Version,
                        missingInstancesOnly: true);
                    if (result is { Changed: false, Reasons.Length: > 0 })
                        logger.LogWarning("Routing instances pending for case {CaseId}: {Reasons}", route.CaseId, string.Join(", ", result.Reasons));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                { logger.LogWarning(ex, "Unable to recover routing instances for case {CaseId}", route.CaseId); }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        { logger.LogWarning(ex, "Routing instance recovery scan failed"); }
    }

    private async Task RecoverDestinationStagesAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var target = Guid.TryParse(configuration["OperationsDestinationRecovery:CaseId"], out var targetId) ? targetId : (Guid?)null;
            var ids = await db.Cases.AsNoTracking().Where(c => c.Status != "CANCELLED" &&
                c.Status != "COMPLETED" && c.Status != "CLOSED" && c.DestinationCountryCode != null &&
                (!target.HasValue || c.Id == target.Value)).Select(c => c.Id).ToArrayAsync(ct);
            var apply = configuration.GetValue("OperationsDestinationRecovery:Apply", true);
            var missing = 0;
            foreach (var id in ids)
            {
                try
                {
                    using var itemScope = scopes.CreateScope();
                    var item = itemScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await item.Database.BeginTransactionAsync(ct);
                    var count = await OperationsDestinationPlanning.ReconcileAsync(item, id, apply, ct);
                    if (apply) { await item.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
                    missing += count;
                    if (count > 0) logger.LogInformation("Destination recovery {Mode}: case {CaseId}, {Count} missing rows", apply ? "apply" : "dry-run", id, count);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    logger.LogWarning(error, "Destination recovery failed for case {CaseId}", id);
                }
            }
            logger.LogInformation("Destination recovery {Mode}: {Count} missing stage/checklist rows", apply ? "apply" : "dry-run", missing);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { logger.LogWarning(error, "Destination recovery scan failed"); }
    }

    private async Task RecoverDocumentaryStagesAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var candidates = await db.Cases.AsNoTracking()
                .Where(c => c.Status != "COMPLETED" && c.Status != "CANCELLED" && c.Status != "CLOSED" &&
                    !c.Stages.Any(s => s.DepartmentCode == "DOCUMENTACION"))
                .Select(c => c.Id).ToArrayAsync(ct);
            if (candidates.Length == 0) return;
            if (!configuration.GetValue<bool>("OperationsHistoricalRecovery:Apply"))
            {
                logger.LogDebug("Documentary recovery dry-run: {Count} cases without persisted stage", candidates.Length);
                return;
            }
            if (!Guid.TryParse(configuration["OperationsHistoricalRecovery:ActorUserId"], out var actor) ||
                actor == Guid.Empty ||
                await scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>().GetRecipientAsync(actor, ct) is null)
            {
                logger.LogWarning("Documentary recovery requires a verified active audit actor; no changes made");
                return;
            }

            foreach (var caseId in candidates)
            {
                try
                {
                    using var itemScope = scopes.CreateScope();
                    var item = itemScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await item.Database.BeginTransactionAsync(ct);
                    var key = "operations-collaboration:" + caseId.ToString("N");
                    await item.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                    var operation = await item.Cases.SingleOrDefaultAsync(c => c.Id == caseId &&
                        c.Status != "COMPLETED" && c.Status != "CANCELLED" && c.Status != "CLOSED", ct);
                    if (operation is null || await item.CaseStages.AnyAsync(s =>
                        s.CaseId == caseId && s.DepartmentCode == "DOCUMENTACION", ct)) continue;
                    // Restore only missing parallel documentary ownership. Existing
                    // stages (including manually assigned ones) and primary status are untouched.
                    var stage = new OperationsCaseStage { CaseId = caseId, DepartmentCode = "DOCUMENTACION", Status = "PENDING" };
                    item.Set<OperationsCaseStage>().Add(stage);
                    operation.Version++;
                    operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    OperationsAuditWriter.Case(item, caseId, stage.Id, actor, "operations.workflow.stage.queued",
                        null, new { stage.DepartmentCode, stage.Status, source = "historical-documentary-recovery" });
                    item.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                        JsonSerializer.Serialize(new { caseId, stageId = stage.Id, version = operation.Version })));
                    await item.SaveChangesAsync(ct);
                    await OperationsChecklistSynchronizer.ReconcileAsync(item, caseId, ct, documentationOnly: true);
                    await item.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    logger.LogInformation("Recovered missing documentary stage for case {CaseId}", caseId);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                { logger.LogWarning(error, "Documentary recovery failed for case {CaseId}", caseId); }
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { logger.LogWarning(error, "Documentary recovery scan failed"); }
    }
}
