using Dhole.Operations.Infrastructure;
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
                if (!targeted)
                {
                    var cutoff = DateTimeOffset.UtcNow.AddMinutes(-5);
                    var pending = await source.CaseQuoteLinks.AsNoTracking().Where(l =>
                        (l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_LINK") &&
                        l.QuoteOptionId.HasValue && l.LinkedBy != Guid.Empty && l.LinkedAtUtc < cutoff &&
                        l.Case.Status != "CANCELLED" && l.Case.Status != "COMPLETED" &&
                        (!l.Case.SourceQuoteId.HasValue || l.Case.SourceQuoteOptionId == l.QuoteOptionId) &&
                        !source.OutboxMessages.Any(o => o.CorrelationId == "operations-quote-replay:" + l.Id.ToString().Replace("-", "") + ":auto"))
                        .OrderBy(l => l.LinkedAtUtc).ThenBy(l => l.Id)
                        .Select(l => new { l.Id, l.CaseId }).Take(100).ToArrayAsync(ct);
                    foreach (var item in pending)
                    {
                        using var replayScope = scopes.CreateScope();
                        var db = replayScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                        await using var tx = await db.Database.BeginTransactionAsync(ct);
                        var key = "operations-quote-link:" + item.CaseId.ToString("N");
                        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                        var link = await db.CaseQuoteLinks.Include(l => l.Case).SingleOrDefaultAsync(l => l.Id == item.Id &&
                            (l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_LINK") &&
                            l.Case.Status != "CANCELLED" && l.Case.Status != "COMPLETED" &&
                            (!l.Case.SourceQuoteId.HasValue || l.Case.SourceQuoteOptionId == l.QuoteOptionId), ct);
                        if (link is not null)
                            await OperationsQuoteBindingSnapshot.EnqueuePendingReplayAsync(db, link, link.Case, "auto", ct);
                        await tx.CommitAsync(ct);
                    }
                }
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
                    var item = group.First();
                    if (group.Any(row => row.CompanyId != item.CompanyId) ||
                        (!targeted && group.Any(row => row.AccountId != item.AccountId)))
                    {
                        logger.LogWarning("Ambiguous tenant/account for Operations rate {RateId}; skipped.", group.Key);
                        continue;
                    }

                    var accountId = item.AccountId;
                    Guid[]? references = null;
                    if (targeted)
                    {
                        var crm = scan.ServiceProvider.GetRequiredService<OperationsAccountIdentityClient>();
                        var resolved = new List<OperationsAccountIdentityClient.Resolution>();
                        foreach (var reference in group.Select(row => row.AccountId).Distinct())
                        {
                            var identity = await crm.ResolveAsync(reference, Guid.Empty, ct);
                            resolved.Add(identity);
                            logger.LogInformation("Historical QUO binding {RateId}: OperationsAccountId {OperationsAccountId}, canonical {AccountId}, resolution {Reason}",
                                item.rateId, reference, identity.AccountId, identity.Reason ??
                                    (reference == identity.AccountId ? "CRM_CANONICAL_MATCH" : "CRM_LEGACY_REFERENCE_VERIFIED"));
                        }
                        if (resolved.Any(identity => identity.Reason is not null))
                            continue;
                        if (resolved.Any(identity => identity.AccountId != resolved[0].AccountId))
                        {
                            logger.LogWarning("Historical QUO binding {RateId}: {Reason}", item.rateId, "QUOTE_CUSTOMER_MISMATCH");
                            continue;
                        }
                        accountId = resolved[0].AccountId;
                        references = resolved[0].References;
                        if (!apply)
                        {
                            var confirmed = await source.Cases.AsNoTracking().Where(c => c.CompanyId == item.CompanyId &&
                                c.SourceQuoteOptionId == item.rateId && source.CaseQuoteLinks.Any(l =>
                                    l.CaseId == c.Id && l.QuoteOptionId == item.rateId &&
                                    l.QuoteId == c.SourceQuoteId && l.IsPrimary && l.Status == "ACCEPTED"))
                                .OrderBy(c => c.SequenceNumber).Select(c => c.Idtra).Take(31).ToArrayAsync(ct);
                            logger.LogInformation("Dry-run Operations binding {RateId}: confirmed {Idtras}; no writes.",
                                item.rateId, string.Join(", ", confirmed));
                            continue;
                        }
                    }
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    var optionKey = "accepted-quote-option:" + item.rateId.ToString("N");
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
                    if (references is not null && await db.Cases.AsNoTracking().AnyAsync(c =>
                        c.CompanyId == item.CompanyId && c.SourceQuoteOptionId == item.rateId &&
                        !references.Contains(c.AccountId), ct))
                        continue;
                    var correlation = "operations-quote-binding:" + item.rateId.ToString("D") + (targeted ? ":crm-replay" : "");
                    if (!await db.OutboxMessages.AnyAsync(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                        o.CorrelationId == correlation, ct))
                    {
                        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, item.rateId, item.CompanyId,
                            accountId, item.actorId, 1, false, ct, correlation, individual: targeted, accountReferences: references);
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
