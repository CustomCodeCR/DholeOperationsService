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
            if (configuration.GetValue<bool>("OperationsChecklist:Enabled"))
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    var ids = await db.Cases.AsNoTracking().Where(c => c.Status != "CANCELLED" && c.Status != "COMPLETED" &&
                        c.Stages.Any(s => (s.TeamId != null || s.DepartmentCode == "DOCUMENTACION") && s.Status != "SKIPPED")).Select(c => c.Id).ToArrayAsync(ct);
                    foreach (var id in ids)
                    {
                        try
                        {
                            using var itemScope = scopes.CreateScope();
                            var item = itemScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                            await using var tx = await item.Database.BeginTransactionAsync(ct);
                            await OperationsChecklistSynchronizer.ReconcileAsync(item,id,ct);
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
}
