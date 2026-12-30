using System.Text.Json;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Runs under the existing quote-option transaction lock after saving case/link changes.
/// A database sequence orders snapshots; it is never used to allocate an IDTRA.</summary>
public static class OperationsQuoteBindingSnapshot
{
    // Called with the case link lock held. Reuse the original request and actor.
    public static async Task EnqueuePendingReplayAsync(OperationsDbContext db, OperationsCaseQuoteLink link,
        OperationsCase operation, string attempt, CancellationToken ct)
    {
        var correlation = $"operations-quote-replay:{link.Id:N}:{attempt}";
        if (await db.OutboxMessages.AnyAsync(o => o.CorrelationId == correlation, ct))
            return;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.quote-link.requested.v1",
            JsonSerializer.Serialize(new { requestId = link.Id, caseId = operation.Id,
                operation.AccountId, operation.CompanyId, rateId = link.QuoteOptionId,
                requestedBy = link.LinkedBy, operation.Idtra, ModalityCode = OperationsPricingIdtraMode.ForCase(operation),
                existingIdtras = Array.Empty<string>(), individual = true,
                reconcile = link.Status == "PENDING_LINK", confirmationReplayId = Guid.NewGuid() }), correlation));
        await db.SaveChangesAsync(ct);
    }

    public static async Task EnqueueAsync(OperationsDbContext db, Guid rateId, Guid companyId,
        Guid accountId, Guid actorId, int expectedCount, bool allowAutoEnqueue, CancellationToken ct, string? correlationOverride = null, bool individual = false, Guid[]? accountReferences = null)
    {
        var pending = await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l =>
            l.QuoteOptionId == rateId && l.Case.CompanyId == companyId &&
            (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" ||
             l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK"), ct);
        var references = accountReferences ?? [accountId];
        var links = await db.Cases.AsNoTracking().Where(c => c.CompanyId == companyId &&
            (individual || references.Contains(c.AccountId)) && c.SourceQuoteOptionId == rateId &&
            db.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.QuoteOptionId == rateId &&
                l.QuoteId == c.SourceQuoteId && l.IsPrimary && l.Status == "ACCEPTED"))
            .OrderBy(c => c.SequenceNumber).Select(c => new { caseId = c.Id, idtra = c.Idtra })
            .ToArrayAsync(ct);
        var complete = !pending && (links.Length == 0 || links.Length >= expectedCount);
        var version = (await db.Database.SqlQueryRaw<long>(
            "SELECT nextval('operations.quote_binding_version') AS \"Value\"").ToArrayAsync(ct)).Single();
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.quote-binding.confirmed.v1",
            JsonSerializer.Serialize(new { rateId, companyId, accountId, actorId, version,
                complete, individual, allowAutoEnqueue = allowAutoEnqueue && complete, links }),
            correlationOverride ?? "operations-quote-binding:" + rateId.ToString("D")));
    }
}
