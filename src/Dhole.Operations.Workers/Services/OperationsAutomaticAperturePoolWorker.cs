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
                    ids = await db.CaseStages.AsNoTracking()
                        .Where(s => s.DepartmentCode == "APERTURAS" &&
                            (s.Status == "PENDING" || s.Status == "PENDING_VALIDATION") &&
                            s.Case.Status == "PENDING_VALIDATION" && s.Case.ApertureType == "AUTOMATIC" &&
                            (!db.ApertureValidations.Any(v => v.CaseStageId == s.Id) ||
                             (db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.Status == "APPROVED") &&
                              !db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.Status == "REJECTED")) ||
                             db.ApertureValidations.Count(v => v.CaseStageId == s.Id && v.Status == "PENDING" &&
                                 v.ReviewedAtUtc == null && v.Comment == null) == 2))
                        .OrderBy(s => s.Case.CreatedAtUtc).ThenBy(s => s.Id)
                        .Select(s => s.CaseId).ToArrayAsync(stoppingToken);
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
                    catch (HttpRequestException) { throw; } // retry whole cycle on Auth failure, fail closed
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
