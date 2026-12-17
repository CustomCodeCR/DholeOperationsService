using System.Data;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Workers.Services;

/// <summary>Recover only the Operations projection for historical QUOs. This does
/// not create a case, enqueue a new Dynamics job or resend an ambiguous job.</summary>
public sealed class OperationsHistoricalQuoteBindingWorker(
    IServiceScopeFactory scopes, IConfiguration config, ILogger<OperationsHistoricalQuoteBindingWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!config.GetValue("OperationsQuoteBindingBackfill:Enabled", true)) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scan = scopes.CreateScope();
                var source = scan.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var items = await source.CaseQuoteLinks.AsNoTracking()
                    .Where(l => l.QuoteOptionId.HasValue && l.QuoteOptionId.Value != Guid.Empty && l.LinkedBy != Guid.Empty &&
                        (l.Status == "ACCEPTED" || l.Status == "REPLACED_OPERATIONAL" || l.Status == "UNLINKED_OPERATIONAL") &&
                        !source.OutboxMessages.Any(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                            o.CorrelationId == "operations-quote-binding:" + l.QuoteOptionId.Value.ToString()))
                    .Select(l => new { rateId = l.QuoteOptionId!.Value, l.Case.CompanyId, l.Case.AccountId, actorId = l.LinkedBy })
                    .Distinct().OrderBy(l => l.rateId).Take(100).ToArrayAsync(ct);
                foreach (var item in items.DistinctBy(i => i.rateId))
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var optionKey = "accepted-quote-option:" + item.rateId.ToString("N");
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
                    var correlation = "operations-quote-binding:" + item.rateId.ToString("D");
                    if (!await db.OutboxMessages.AnyAsync(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                        o.CorrelationId == correlation, ct))
                    {
                        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, item.rateId, item.CompanyId,
                            item.AccountId, item.actorId, 1, false, ct);
                        await db.SaveChangesAsync(ct);
                    }
                    await tx.CommitAsync(ct);
                }
                await Task.Delay(items.Length == 100 ? TimeSpan.FromSeconds(5) : TimeSpan.FromMinutes(5), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Historical QUO binding projection backfill failed; retrying.");
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
            }
        }
    }
}
