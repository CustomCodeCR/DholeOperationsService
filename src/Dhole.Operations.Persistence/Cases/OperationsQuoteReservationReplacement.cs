using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Called only after an authenticated Pricing reservation/acceptance event under the QUO option lock.</summary>
public static class OperationsQuoteReservationReplacement
{
    public static async Task ConfirmAsync(OperationsDbContext db, OperationsCaseQuoteLink replacement, CancellationToken ct)
    {
        if (replacement.Status != "PENDING_REPLACEMENT") return;
        var target = await db.Cases.SingleAsync(c => c.Id == replacement.CaseId, ct);
        var previous = await db.CaseQuoteLinks.Include(l => l.Case)
            .Where(l => l.QuoteOptionId == replacement.QuoteOptionId && l.Id != replacement.Id &&
                l.Status == "PENDING_LINK").ToArrayAsync(ct);
        if (previous.Length > 1 || previous.Any(l => l.Case.CompanyId != target.CompanyId ||
            l.Case.AccountId != target.AccountId || l.Case.SourceQuoteId.HasValue))
            throw new InvalidOperationException("Replacement would release an incompatible or confirmed reservation.");
        foreach (var prior in previous)
        {
            prior.Status = "REPLACED";
            prior.Case.Version++;
            prior.Case.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, prior.CaseId, null, replacement.LinkedBy,
                "operations.quote-link.replaced", null, new { previousRequestId = prior.Id, replacementRequestId = replacement.Id,
                    replacement.QuoteOptionId, previousIdtra = prior.Case.Idtra, newIdtra = target.Idtra });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = prior.CaseId, version = prior.Case.Version })));
        }
        replacement.Status = "PENDING_LINK";
        target.Version++;
        target.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, target.Id, null, replacement.LinkedBy, "operations.quote-link.replacement-reserved",
            null, new { requestId = replacement.Id, replacement.QuoteOptionId, target.Idtra });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = target.Id, version = target.Version })));
    }

    // The caller holds the quote-option lock. Preserve old snapshots and cost rows;
    // only close the relationship and clear the current source pointers.
    public static async Task ConfirmOperationalAsync(OperationsDbContext db, OperationsCaseQuoteLink change, bool unlink, CancellationToken ct, bool individual = false)
    {
        var expected = individual ? "PENDING_INDIVIDUAL_UNLINK" : unlink ? "PENDING_OPERATIONAL_UNLINK" : "PENDING_OPERATIONAL";
        if (change.Status != expected) return;
        var target = await db.Cases.SingleAsync(c => c.Id == change.CaseId, ct);
        var previous = await db.Cases.Where(c => c.CompanyId == target.CompanyId &&
            (!individual || c.Id == target.Id) &&
            (c.SourceQuoteOptionId == change.QuoteOptionId || !individual && db.CaseQuoteLinks.Any(l => l.CaseId == c.Id &&
                l.QuoteOptionId == change.QuoteOptionId && l.Status == "PENDING_LINK"))).ToArrayAsync(ct);
        if (previous.Length > 1 || previous.Any(c => c.AccountId != target.AccountId || OperationsPricingIdtraMode.ForCase(c) != OperationsPricingIdtraMode.ForCase(target)) ||
            (unlink && (previous.Length != 1 || previous[0].Id != target.Id)))
            throw new InvalidOperationException("Operational quote relationship changed during confirmation.");
        foreach (var prior in previous)
        {
            var wasAccepted = prior.SourceQuoteOptionId == change.QuoteOptionId;
            var status = individual ? "UNLINKED_INDIVIDUAL" : unlink ? (wasAccepted ? "UNLINKED_OPERATIONAL" : "UNLINKED_RESERVATION") :
                (wasAccepted ? "REPLACED_OPERATIONAL" : "REPLACED");
            var priorLinks = await db.CaseQuoteLinks.Where(l => l.CaseId == prior.Id &&
                l.QuoteOptionId == change.QuoteOptionId && l.Id != change.Id &&
                (l.Status == "ACCEPTED" || l.Status == "LINKED" || l.Status == "PENDING_LINK")).ToArrayAsync(ct);
            foreach (var link in priorLinks) { link.Status = status; link.IsPrimary = false; }
            if (wasAccepted)
            {
                prior.SourceQuoteId = null;
                prior.SourceQuoteOptionId = null;
            }
            if (prior.Id != target.Id)
            {
                prior.Version++;
                prior.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
            OperationsAuditWriter.Case(db, prior.Id, null, change.LinkedBy, "operations.quote-link.operational-released", null,
                new { requestId = change.Id, change.QuoteOptionId, prior.Idtra, status });
            if (prior.Id != target.Id)
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = prior.Id, version = prior.Version })));
        }
        change.Status = unlink ? "UNLINK_CONFIRMED" : "PENDING_LINK";
        target.Version++;
        target.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, target.Id, null, change.LinkedBy, "operations.quote-link.operational-confirmed", null,
            new { requestId = change.Id, change.QuoteOptionId, target.Idtra, unlink });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = target.Id, version = target.Version })));
    }
}
