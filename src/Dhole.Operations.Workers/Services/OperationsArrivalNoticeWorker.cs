using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

public sealed class OperationsArrivalNoticeWorker(IServiceScopeFactory scopes, ILogger<OperationsArrivalNoticeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var ids = await db.CaseStages.AsNoTracking().Where(s => s.DepartmentCode == "TRANSITO" &&
                    (s.Status == "READY" || s.Status == "IN_PROGRESS") && s.Case.Status != "COMPLETED" && s.Case.Status != "CANCELLED")
                    .Select(s => s.CaseId).Distinct().ToArrayAsync(ct);
                foreach (var id in ids)
                {
                    try
                    {
                        using var item = scopes.CreateScope();
                        await OperationsArrivalNoticeReminder.QueueAsync(item.ServiceProvider.GetRequiredService<OperationsDbContext>(), id, DateTimeOffset.UtcNow, ct);
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested)
                    { logger.LogWarning(error, "Arrival notice reminder retry for {CaseId}", id); }
                }
            }
            catch (Exception error) when (!ct.IsCancellationRequested)
            { logger.LogWarning(error, "Arrival notice reminder scan failed"); }
            await Task.Delay(TimeSpan.FromMinutes(15), ct);
        }
    }
}
