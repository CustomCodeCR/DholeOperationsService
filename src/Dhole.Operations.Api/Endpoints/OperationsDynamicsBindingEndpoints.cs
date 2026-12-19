using System.Data;
using Dhole.Operations.Application.Cases;
using System.Security.Cryptography;
using System.Text;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Private Pricing-to-Operations capability; never accepts a user bearer as service authority.</summary>
public static class OperationsDynamicsBindingEndpoints
{
    public sealed record BindingLink(Guid CaseId, string Idtra, string? Team = null,
        string[]? TeamEmails = null, DateTimeOffset? OpenedAtUtc = null,
        string[]? Instructions = null, bool Linked = false);
    public sealed record BindingResult(Guid RateId, Guid AccountId, string State, BindingLink[] Links);
    public sealed record BindingRequest(Guid AccountId, string? ProjectedIdtras, long ProjectionVersion, bool IncludeOpeningDetails = false);

    public static IEndpointRouteBuilder MapOperationsDynamicsBindingEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/internal/operations/dynamics-binding/{rateId:guid}", ResolveAsync)
            .AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    public static bool Authorized(string? expected, string? supplied)
        => !string.IsNullOrWhiteSpace(expected) && expected.Length >= 32 &&
           !string.IsNullOrWhiteSpace(supplied) &&
           CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(supplied));

    private static async Task<IResult> ResolveAsync(Guid rateId, BindingRequest input, HttpContext http,
        IConfiguration config, OperationsDbContext db, IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        if (!Authorized(config["PricingDynamicsBinding:InternalServiceKey"],
            http.Request.Headers["X-Dhole-Pricing-Binding-Key"].ToString()))
            return Results.StatusCode(403);
        if (rateId == Guid.Empty || input.AccountId == Guid.Empty || input.ProjectionVersion < 0 ||
            input.ProjectedIdtras is { Length: > 2000 }) return Results.BadRequest();

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var optionKey = "accepted-quote-option:" + rateId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
        var related = db.CaseQuoteLinks.AsNoTracking().Where(l => l.QuoteOptionId == rateId);
        var identities = await related.Select(l => new { l.Case.CompanyId, l.Case.AccountId })
            .Union(db.Cases.Where(c => c.SourceQuoteOptionId == rateId).Select(c => new { c.CompanyId, c.AccountId }))
            .Distinct().Take(2).ToArrayAsync(ct);
        if (identities.Length == 0)
            return Results.Ok(new BindingResult(rateId, input.AccountId, "Missing", []));
        if (identities.Length != 1 || identities[0].AccountId != input.AccountId || identities[0].CompanyId == Guid.Empty)
            return Results.Ok(new BindingResult(rateId, input.AccountId, "Inconsistent", []));
        var company = identities[0].CompanyId;
        if (await related.AnyAsync(l => l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" ||
            l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK", ct))
            return Results.Ok(new BindingResult(rateId, input.AccountId, "Pending", []));
        var links = await OperationsCommercialReviewEndpoints.ConfirmedQuoteIdtraCandidates(db,
            db.Cases.AsNoTracking().Where(c => c.AccountId == input.AccountId), rateId, company)
            .OrderBy(c => c.SequenceNumber).Select(c => new BindingLink(c.Id, c.Idtra)).Take(31).ToArrayAsync(ct);
        var confirmedCaseIds = links.Select(l => l.CaseId).ToArray();
        // A dangling source reference or a supposedly accepted primary link not
        // corroborated by the case is inconsistent, not proof of an unlink.
        if (links.Length > 30 || links.Any(l => l.CaseId == Guid.Empty || string.IsNullOrWhiteSpace(l.Idtra)) ||
            await db.Cases.AnyAsync(c => c.SourceQuoteOptionId == rateId && !confirmedCaseIds.Contains(c.Id), ct) ||
            await related.AnyAsync(l => l.IsPrimary && l.Status == "ACCEPTED" && !confirmedCaseIds.Contains(l.CaseId), ct))
            return Results.Ok(new BindingResult(rateId, input.AccountId, "Inconsistent", []));

        var actual = links.Length == 0 ? null : string.Join(", ", links.Select(l => l.Idtra.Trim()));
        // The read-side caller may have missed an event. Recover via the same ordered,
        // transactional outbox, never by changing an Operations case or dispatching Dynamics.
        if (!string.Equals(actual, input.ProjectedIdtras, StringComparison.Ordinal))
        {
            var actor = await related.Where(l => l.LinkedBy != Guid.Empty)
                .OrderByDescending(l => l.LinkedAtUtc).Select(l => l.LinkedBy).FirstOrDefaultAsync(ct);
            if (actor != Guid.Empty)
            {
                // At most one replay for this stale projection in a five minute window.
                // An unconsumed/lost replay can be recovered in the next window.
                var window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300;
                var correlation = $"operations-quote-binding:{rateId:D}:live:{input.ProjectionVersion}:{window}";
                if (!await db.OutboxMessages.AnyAsync(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                    o.CorrelationId == correlation, ct))
                {
                    await OperationsQuoteBindingSnapshot.EnqueueAsync(db, rateId, company, input.AccountId,
                        actor, links.Length, false, ct, correlation);
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        // Optional notification projection; Dynamics callers keep their existing contract.
        if (input.IncludeOpeningDetails)
        {
            for (var i = 0; i < links.Length; i++)
            {
                var link = links[i];
                var operation = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == link.CaseId, ct);
                var stage = await db.CaseStages.AsNoTracking()
                    .Where(s => s.CaseId == link.CaseId && s.TeamId != null && s.DepartmentCode != "DOCUMENTACION" && s.Status != "SKIPPED" && s.Status != "CANCELLED")
                    .OrderBy(s => s.StartedAtUtc == null).ThenBy(s => s.StartedAtUtc).ThenBy(s => s.DepartmentCode == "APERTURAS" ? 0 : 1).ThenBy(s => s.Id)
                    .FirstOrDefaultAsync(ct);
                var team = stage?.TeamId is Guid teamId
                    ? await db.Teams.AsNoTracking().Include(t => t.Members)
                        .SingleOrDefaultAsync(t => t.Id == teamId && t.IsActive && t.CompanyId == company, ct)
                    : null;
                var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (team is not null)
                    foreach (var member in team.Members)
                    {
                        var recipient = await eligibility.GetRecipientAsync(member.UserId, ct);
                        if (System.Net.Mail.MailAddress.TryCreate(recipient?.Email, out var address))
                            emails.Add(address.Address);
                    }
                var instructions = await db.SpecialInstructions.AsNoTracking()
                    .Where(x => x.CaseId == link.CaseId && x.DeletedAtUtc == null)
                    .OrderBy(x => x.CreatedAtUtc).Select(x => x.Body).Distinct().ToArrayAsync(ct);
                links[i] = link with { Team = team?.Name, TeamEmails = emails.ToArray(),
                    OpenedAtUtc = operation.CreatedAtUtc, Instructions = instructions,
                    Linked = operation.ApertureType == "MANUAL" };
            }
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new BindingResult(rateId, input.AccountId, links.Length > 0 ? "Confirmed" : "Missing", links));
    }
}
