using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;

namespace Dhole.Operations.Workers.Services;

public sealed class OperationsAnalyticsBackfillWorker(IServiceScopeFactory scopes,IConfiguration config,
    ILogger<OperationsAnalyticsBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            var delay=TimeSpan.FromSeconds(30);
            if(config.GetValue<bool>("Analytics:Backfill:Enabled") &&
                config.GetValue<bool>(OperationsAnalyticsCaseEvent.EnableKey))
            {
                if(Guid.TryParse(config["Analytics:Backfill:CompanyId"],out var company) && company!=Guid.Empty &&
                    Guid.TryParse(config["Analytics:Backfill:RunId"],out var run) && run!=Guid.Empty)
                {
                    try
                    {
                        await using var scope=scopes.CreateAsyncScope();
                        var db=scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                        var result=await OperationsAnalyticsBackfillStore.QueuePageAsync(db,company,run,100,ct);
                        if(!result.ScanFinished)
                        {
                            logger.LogInformation("Analytics case baseline page queued {Queued}; rejected {Rejected}",result.Queued,result.Rejected);
                            delay=TimeSpan.FromSeconds(2);
                        }
                    }
                    catch(OperationCanceledException) when(ct.IsCancellationRequested){break;}
                    catch(Exception ex)
                    {
                        logger.LogWarning("Analytics case baseline retry ({FailureType})",ex.GetType().Name);
                    }
                }
                else logger.LogWarning("Analytics case baseline disabled: explicit company and run are required.");
            }
            await Task.Delay(delay,ct);
        }
    }
}
