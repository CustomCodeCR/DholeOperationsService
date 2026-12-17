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
}
