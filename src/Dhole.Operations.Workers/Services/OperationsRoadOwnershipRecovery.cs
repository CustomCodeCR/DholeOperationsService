using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

internal static class OperationsRoadOwnershipRecovery
{
    public static async Task RunAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        using var read = scopes.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var cases = await OperationsRoutingReconciliation.Active(db).AsNoTracking()
            .Where(c => c.ModalityCode == "FTL" || c.ModalityCode == "LTL")
            .Select(c => new { c.Id, c.CreatedBy,
                Plan = db.RoutingExecutions.Any(r => r.CaseId == c.Id && (r.State == "ACTIVE" || r.State == "PREPARED")),
                Stages = c.Stages.Where(s => !(s is Dhole.Operations.Domain.Models.OperationsRoutingExecutionStage) &&
                    (s.DepartmentCode == "COORDINACION_ORIGEN" &&
                     (s.TeamId != null || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                     (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "COMPLETED") ||
                     (s.DepartmentCode == "PANAMA" || s.DepartmentCode == "COSTA_RICA" || s.DepartmentCode == "DESTINO_CR") &&
                     (s.Status == "WAITING_ARRIVAL" || s.Status == "READY" || s.Status == "IN_PROGRESS")))
                    .Select(s => new { s.Id, s.DepartmentCode, s.Status }).ToArray()
            }).ToArrayAsync(ct);
        foreach (var operation in cases)
        {
            try
            {
                if (operation.Plan)
                {
                    using var route = scopes.CreateScope();
                    await OperationsRoutingExecutionStore.RepairCoverageAsync(
                        route.ServiceProvider.GetRequiredService<OperationsDbContext>(), operation.Id,
                        route.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), ct, roadOwnershipOnly: true);
                }
                foreach (var stage in operation.Stages)
                {
                    using var repair = scopes.CreateScope();
                    await repair.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(
                        new AssignStageCommand(operation.Id, stage.Id, operation.CreatedBy,
                            RepairRegionalOrigin: stage.DepartmentCode == "COORDINACION_ORIGEN",
                            RepairRegionalRoad: stage.DepartmentCode != "COORDINACION_ORIGEN"), ct);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning(error, "Road ownership recovery failed for case {CaseId}", operation.Id);
            }
        }
    }
}
