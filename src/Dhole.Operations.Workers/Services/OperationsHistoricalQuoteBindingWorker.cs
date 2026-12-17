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
        // Opt-in targeted replay; dry-run by default, never auto-publishes.
        var targets = config.GetSection("OperationsQuoteBindingBackfill:RateIds").GetChildren()
            .Select(x => Guid.TryParse(x.Value, out var id) ? id : Guid.Empty).ToArray();
        if (targets.Any(x => x == Guid.Empty) || targets.Length > 100)
        {
            logger.LogError("Invalid OperationsQuoteBindingBackfill RateIds; no reconciliation performed.");
            return;
        }
        var targeted = targets.Length > 0;
        var apply = config.GetValue("OperationsQuoteBindingBackfill:ApplyTargetedReplay", false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scan = scopes.CreateScope();
                var source = scan.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var query = source.CaseQuoteLinks.AsNoTracking()
                    .Where(l => l.QuoteOptionId.HasValue && l.QuoteOptionId.Value != Guid.Empty && l.LinkedBy != Guid.Empty &&
                        (l.Status == "ACCEPTED" || l.Status == "REPLACED_OPERATIONAL" || l.Status == "UNLINKED_OPERATIONAL") &&
                        (targeted ? targets.Contains(l.QuoteOptionId.Value) :
                            !source.OutboxMessages.Any(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                            o.CorrelationId == "operations-quote-binding:" + l.QuoteOptionId.Value.ToString())))
                    .Select(l => new { rateId = l.QuoteOptionId!.Value, l.Case.CompanyId, l.Case.AccountId, actorId = l.LinkedBy })
                    .Distinct().OrderBy(l => l.rateId);
                var items = await (targeted ? query.AsQueryable() : query.Take(100)).ToArrayAsync(ct);
                foreach (var group in items.GroupBy(i => i.rateId))
                {
                    if (group.Select(i => new { i.CompanyId, i.AccountId }).Distinct().Count() != 1)
                    {
                        logger.LogWarning("Ambiguous tenant/account for Operations rate {RateId}; skipped.", group.Key);
                        continue;
                    }
                    var item = group.First();
                    if (targeted && !apply)
                    {
                        var confirmed = await source.Cases.AsNoTracking().Where(c => c.CompanyId == item.CompanyId &&
                            c.AccountId == item.AccountId && c.SourceQuoteOptionId == item.rateId &&
                            source.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.QuoteOptionId == item.rateId &&
                                l.QuoteId == c.SourceQuoteId && l.IsPrimary && l.Status == "ACCEPTED"))
                            .OrderBy(c => c.SequenceNumber).Select(c => c.Idtra).Take(31).ToArrayAsync(ct);
                        var pending = await source.CaseQuoteLinks.AsNoTracking().AnyAsync(l =>
                            l.QuoteOptionId == item.rateId && l.Case.CompanyId == item.CompanyId &&
                            (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" ||
                             l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK"), ct);
                        logger.LogInformation("Dry-run Operations binding {RateId}: confirmed={Idtras}, pending={Pending}; no writes.",
                            item.rateId, string.Join(", ", confirmed), pending);
                        continue;
                    }
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var optionKey = "accepted-quote-option:" + item.rateId.ToString("N");
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
                    var correlation = "operations-quote-binding:" + item.rateId.ToString("D") + (targeted ? ":replay-7121" : "");
                    if (!await db.OutboxMessages.AnyAsync(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                        o.CorrelationId == correlation, ct))
                    {
                        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, item.rateId, item.CompanyId,
                            item.AccountId, item.actorId, 1, false, ct, correlation);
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
