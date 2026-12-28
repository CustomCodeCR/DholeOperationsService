using Dhole.Operations.Application.Cases;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

/// <summary>Reconciles every pending opening, including previously imported IDTRAs.
/// Failed or ineligible cases stay pending and cannot starve later cases.</summary>
public sealed class OperationsAutomaticAperturePoolWorker(IServiceScopeFactory scopes,
    ILogger<OperationsAutomaticAperturePoolWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                Guid[] ids;
                using (var scan = scopes.CreateScope())
                {
                    var db = scan.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    ids = await db.Cases.AsNoTracking()
                        .Where(c => (c.Status == "PENDING_VALIDATION" ||
                            c.ApertureType == "MANUAL" && (c.Status == "DRAFT" || c.Status == "OPEN")) &&
                            !db.RoutingExecutions.Any(r => r.CaseId == c.Id && r.State != "PREPARED") &&
                            !db.CaseStages.Any(s => s.CaseId == c.Id && s.DepartmentCode == "APERTURAS" &&
                                (s.Status == "COMPLETED" || s.Status == "CANCELLED" || s.Status == "CHANGES_REQUIRED" ||
                                 s.Status == "PENDING_VALIDATION" && s.TeamId != null && s.StartedAtUtc != null &&
                                 db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.Status == "PENDING") &&
                                 !db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.Status == "APPROVED"))))
                        .OrderByDescending(c => c.Idtra == "IDTRA13137").ThenBy(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                        .Select(c => c.Id).ToArrayAsync(stoppingToken);
                }
                var assigned = 0;
                foreach (var id in ids)
                {
                    using var scope = scopes.CreateScope();
                    try
                    {
                        if (await OperationsAutomaticAperturePool.TryAssignAsync(
                            scope.ServiceProvider.GetRequiredService<OperationsDbContext>(), id,
                            scope.ServiceProvider.GetRequiredService<IOperationsAssignmentEligibility>(), stoppingToken,
                            scope.ServiceProvider.GetRequiredService<IOperationsRouteCountryResolver>()))
                            assigned++;
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                    catch (Exception ex) { logger.LogError(ex, "Automatic Aperturas assignment failed for {CaseId}", id); }
                }
                if (ids.Length > 0)
                    logger.LogInformation("Automatic Aperturas pool: pending={Pending}, assigned={Assigned}, remaining={Remaining}", ids.Length, assigned, ids.Length - assigned);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Automatic Aperturas pool cycle failed; will retry"); }
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }
}
