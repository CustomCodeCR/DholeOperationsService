using Dhole.Operations.Infrastructure;
using System.Diagnostics;
using Dhole.Operations.Persistence.Cases;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>
/// Commercial review belongs to Pricing. Operations stores request state and
/// displays an explicit yellow warning, never changes an accepted QUO price.
/// </summary>
public static class OperationsCommercialReviewEndpoints
{
    public sealed record AddServiceRequest(
        Guid IdempotencyKey, string ServiceCode, string ServiceName, string Reason,
        Guid? CatalogServiceId = null, long? ExpectedVersion = null, bool QuoteProposal = false,
        QuoteProposalItem?[]? QuoteProposalItems = null, Guid? StageId = null, Guid? ExpectedQuoteOptionId = null);

    public sealed record QuoteProposalItem(Guid CatalogServiceId, Guid IdempotencyKey, bool Remove = false);

    public sealed record LinkQuoteRequest(Guid RateId, long ExpectedVersion, bool ForAcceptance = false, string? ExpectedPreviousIdtra = null, bool OperationalChange = false, Guid? ExpectedPreviousCaseId = null, bool Unlink = false, bool Individual = false, bool Reconcile = false);

    public sealed record RequestDiscrepancyReview(long ExpectedVersion, string Fingerprint, string? Comment, Guid? ReviewId = null, bool CostOnly = false, Guid? ExpectedRateId = null, long? LegacyRecoveryPricingVersion = null, long? ExpectedAmendmentVersion = null, bool RespondToCorrection = false);

    // A reservation is not authority to publish a Dynamics quote. Only an
    // accepted primary link corroborated by the case's source option qualifies.
    // While a replacement/unlink is in-flight, refuse the old and new targets.
    public static IQueryable<OperationsCase> ConfirmedQuoteIdtraCandidates(
        OperationsDbContext db, IQueryable<OperationsCase> candidates, Guid rateId, Guid companyId)
        => candidates.Where(c => c.CompanyId == companyId &&
            c.SourceQuoteOptionId == rateId &&
            db.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.QuoteOptionId == rateId &&
                l.QuoteId == c.SourceQuoteId && l.IsPrimary && l.Status == "ACCEPTED") &&
            !db.CaseQuoteLinks.Any(l => l.Case.CompanyId == companyId && l.QuoteOptionId == rateId &&
                (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" ||
                 l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK" || l.Status == "PENDING_INDIVIDUAL_UNLINK")));

    private static async Task<bool> CanRepairPrimaryAsync(OperationsDbContext db, OperationsCase operation,
        Guid rateId, CancellationToken ct) =>
        !await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == operation.Id && l.IsPrimary, ct) &&
        await db.AcceptedQuoteSnapshots.AnyAsync(s => s.CaseId == operation.Id &&
            s.QuoteId == operation.SourceQuoteId && s.AcceptedOptionId == rateId, ct);

    public static IEndpointRouteBuilder MapOperationsCommercialReviewEndpoints(
        this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();

        // Minimal tenant-scoped candidate projection, without exposing the Operations dashboard.
        api.MapGet("/pricing/idtra-candidates", async (Guid accountId, string modality, string? q, Guid? rateId, bool? currentOnly, bool? confirmedOnly, bool? verify, bool? manage,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, OperationsAccountIdentityClient crm,
            ILoggerFactory loggerFactory, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.IsPricingActor(http.User) ||
                !OperationsCaseAccess.HasScope(http.User, "pricing.idtra.search") ||
                OperationsCaseAccess.UserId(http.User) is null) return Results.Forbid();
            if (accountId == Guid.Empty || string.IsNullOrWhiteSpace(modality) || modality.Length > 30 || q is { Length: > 120 })
                return Results.BadRequest();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (company is null) return Results.Forbid();
            var mode = OperationsPricingIdtraMode.Canonical(modality);
            var tenantCases = db.Cases.AsNoTracking().Where(c => c.CompanyId == company.Value);
            if ((verify == true || manage == true) && !OperationsCaseAccess.CanLinkQuote(http.User))
                return Results.Forbid();
            var identity = await crm.ResolveAsync(accountId, Guid.Empty, ct);
            if (identity.Reason is { } reason)
                return Results.Json(new { code = reason }, statusCode: reason == "CRM_IDENTITY_UNAVAILABLE" ? 503 : 409);
            var accountReferences = identity.References;
            if (verify == true)
            {
                if (!rateId.HasValue || rateId == Guid.Empty || q is null ||
                    !OperationsCaseStore.TryPricingIdtraSearchNumber(q, out var number))
                    return Results.BadRequest(new { code = "IDTRA_REFERENCE_INVALID" });
                var match = await tenantCases.SingleOrDefaultAsync(c => c.SequenceNumber == number, ct);
                if (match is null) return Results.Ok(new { state = "IDTRA_NOT_FOUND" });
                var caseIdentity = match.AccountId == accountId ? identity : await crm.ResolveAsync(match.AccountId, Guid.Empty, ct);
                var identityFailure = caseIdentity.Reason ??
                    (caseIdentity.AccountId == identity.AccountId ? null : "QUOTE_CUSTOMER_MISMATCH");
                var state = identityFailure ?? (

                    OperationsPricingIdtraMode.ForCase(match) != mode ? "QUOTE_MODALITY_MISMATCH" :
                    match.SourceQuoteOptionId == rateId &&
                        await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == match.Id && l.QuoteId == match.SourceQuoteId &&
                            l.QuoteOptionId == rateId && l.IsPrimary && l.Status == "ACCEPTED", ct) ? "ACCEPTED" :
                    match.SourceQuoteId.HasValue ?
                        (match.SourceQuoteOptionId == rateId ?
                            (await CanRepairPrimaryAsync(db, match, rateId.Value, ct) ? "IDTRA_REPAIRABLE" : "IDTRA_BINDING_INCONSISTENT") :
                            "IDTRA_ALREADY_LINKED") :
                    await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == match.Id && l.QuoteOptionId == rateId &&
                        (l.Status == "UNLINKED_INDIVIDUAL" || l.Status == "UNLINKED_OPERATIONAL" || l.Status == "REPLACED_OPERATIONAL"), ct)
                        ? "IDTRA_PREVIOUSLY_UNLINKED" :
                    await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == match.Id &&
                        (l.Status == "PENDING_INDIVIDUAL_UNLINK" || l.Status == "PENDING_REPLACEMENT" ||
                            (l.Status == "PENDING_LINK" || l.Status == "PENDING_ACCEPTED_LINK") && l.QuoteOptionId != rateId ||
                            l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK"), ct) ? "QUOTE_LINK_IN_PROGRESS" :
                    match.Status is "CANCELLED" or "COMPLETED" ||
                    await db.AcceptedQuoteSnapshots.AnyAsync(x => x.CaseId == match.Id && x.AcceptedOptionId != rateId, ct)
                        ? "IDTRA_NOT_AVAILABLE" : "IDTRA_UNLINKED");
                var snapshotName = OperationsCargoMeasurements.Parse(match.OpeningDataJson)["clientName"]?.ToString();
                var identityStatus = identityFailure ?? (match.AccountId != identity.AccountId || accountId != identity.AccountId
                    ? "CRM_LEGACY_REFERENCE_VERIFIED"
                    : string.Equals(snapshotName, identity.AccountName, StringComparison.Ordinal)
                        ? "CRM_CANONICAL_MATCH" : "CRM_CUSTOMER_SNAPSHOT_STALE");
                var traceId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier;
                loggerFactory.CreateLogger("Dhole.Operations.PricingIdtra").LogInformation(
                    "IDTRA verification {TraceId}: RateId {RateId}, CaseId {CaseId}, PricingAccountId {PricingAccountId}, OperationsAccountId {OperationsAccountId}, PricingCanonical {PricingCanonical}, OperationsCanonical {OperationsCanonical}, identity {IdentityStatus}, result {State}",
                    traceId, rateId, match.Id, accountId, match.AccountId, identity.AccountId, caseIdentity.AccountId, identityStatus, state);
                if (state == "CRM_IDENTITY_UNAVAILABLE")
                    return Results.Json(new { code = state, traceId }, statusCode: 503);
                return state is "ACCEPTED" or "IDTRA_UNLINKED" or "IDTRA_REPAIRABLE"
                    ? Results.Ok(new { state, identityStatus, traceId, candidate = new { match.Id, match.Idtra, match.ModalityCode, match.Version } })
                    : Results.Ok(new { state, identityStatus, traceId });
            }
            var accountCases = tenantCases.Where(c => accountReferences.Contains(c.AccountId));
            var exactNumber = 0L;
            var exactSearch = !string.IsNullOrWhiteSpace(q) && OperationsCaseStore.TryPricingIdtraSearchNumber(q, out exactNumber);
            var candidates = exactSearch ? accountCases : OperationsPricingIdtraMode.Filter(accountCases, mode);
            if (confirmedOnly == true)
            {
                if (!rateId.HasValue || rateId == Guid.Empty) return Results.BadRequest();
                candidates = ConfirmedQuoteIdtraCandidates(db, candidates, rateId.Value, company.Value);
            }
            else if (currentOnly == true)
            {
                if (!rateId.HasValue || rateId == Guid.Empty) return Results.BadRequest();
                candidates = accountCases.Where(c => c.SourceQuoteOptionId == rateId ||
                    db.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.QuoteOptionId == rateId &&
                        (l.Status == "PENDING_LINK" || l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_INDIVIDUAL_UNLINK" ||
                         manage == true && (l.Status == "UNLINKED_INDIVIDUAL" || l.Status == "UNLINKED_OPERATIONAL"))));
            }
            else
                candidates = candidates.Where(c =>
                    (rateId.HasValue && (c.SourceQuoteOptionId == rateId || db.CaseQuoteLinks.Any(l =>
                         l.CaseId == c.Id && l.QuoteOptionId == rateId && l.Status == "PENDING_LINK"))) ||
                    (!c.SourceQuoteId.HasValue && c.Status != "CANCELLED" && c.Status != "COMPLETED" &&

                     !db.CaseQuoteLinks.Any(l => l.CaseId == c.Id &&
                         (l.Status == "PENDING_LINK" || l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK")) &&
                     !db.AcceptedQuoteSnapshots.Any(x => x.CaseId == c.Id && x.AcceptedOptionId != rateId)));
            if (!string.IsNullOrWhiteSpace(q))
            {
                if (exactSearch)
                {
                    var match = await candidates.SingleOrDefaultAsync(c => c.SequenceNumber == exactNumber, ct);
                    candidates = match is not null && OperationsPricingIdtraMode.ForCase(match) == mode
                        ? candidates.Where(c => c.Id == match.Id) : candidates.Where(c => false);
                }
                else
                {
                    var pattern = Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.Pattern(q.Trim());
                    candidates = candidates.Where(c => EF.Functions.ILike(c.Idtra, pattern, @"\"));
                }
            }
            var ordered = candidates.OrderByDescending(c => c.SequenceNumber);
            var results = currentOnly == true ? ordered : ordered.Take(50);
            return Results.Ok(await results.Select(c => new { c.Id, c.Idtra, c.ModalityCode, c.Version, c.ApertureType,
                c.Status,
                DepartmentCode = manage == true ? c.Stages.Where(s => s.Status == "IN_PROGRESS" || s.Status == "READY")
                    .OrderByDescending(s => s.Status == "IN_PROGRESS").ThenByDescending(s => s.StartedAtUtc)
                    .ThenBy(s => s.Id).Select(s => s.DepartmentCode).FirstOrDefault() : null,
                Confirmed = rateId.HasValue && c.SourceQuoteOptionId == rateId && db.CaseQuoteLinks.Any(l =>
                    l.CaseId == c.Id && l.QuoteId == c.SourceQuoteId && l.QuoteOptionId == rateId && l.IsPrimary && l.Status == "ACCEPTED"),
                Detached = manage == true && c.SourceQuoteOptionId != rateId && db.CaseQuoteLinks.Any(l =>
                    l.CaseId == c.Id && l.QuoteOptionId == rateId && (l.Status == "UNLINKED_INDIVIDUAL" || l.Status == "UNLINKED_OPERATIONAL")),
                LinkPending = rateId.HasValue && db.CaseQuoteLinks.Any(l =>
                    l.QuoteOptionId == rateId && ((manage == true && l.CaseId == c.Id && (l.Status == "PENDING_ACCEPTED_LINK" ||
                    l.Status == "PENDING_LINK" || l.Status == "PENDING_INDIVIDUAL_UNLINK")) || (l.Case.CompanyId == c.CompanyId && (l.Status == "PENDING_OPERATIONAL" ||
                    l.Status == "PENDING_OPERATIONAL_UNLINK" || l.Status == "PENDING_REPLACEMENT")))) }).ToArrayAsync(ct));
        });

        // Poll the durable request rather than treating a 202 as acceptance.
        api.MapGet("/pricing/quote-links/{requestId:guid}", async (Guid requestId, Guid rateId,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.IsPricingActor(http.User) || !OperationsCaseAccess.HasScope(http.User, "pricing.idtra.search") ||
                !OperationsCaseAccess.CanLinkQuote(http.User) || OperationsCaseAccess.UserId(http.User) is null)
                return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (company is null) return Results.Forbid();
            var link = await db.CaseQuoteLinks.AsNoTracking().Where(l => l.Id == requestId &&
                l.QuoteOptionId == rateId && l.Case.CompanyId == company.Value)
                .Select(l => new { l.Id, l.CaseId, l.Status }).SingleOrDefaultAsync(ct);
            if (link is null) return Results.NotFound();
            string? reason = null;
            if (link.Status == "LINK_REJECTED")
            {
                // The worker already persists this exact request/reason in the immutable audit.
                // Return only the reason code, never the full audit or another case's payload.
                var marker = JsonSerializer.Serialize(new { requestId });
                var auditJson = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == link.CaseId &&
                    a.ActionCode == "operations.quote-link.rejected" && a.AfterJson != null &&
                    EF.Functions.JsonContains(a.AfterJson, marker))
                    .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.AfterJson).FirstOrDefaultAsync(ct);
                if (auditJson is not null)
                {
                    using var audit = JsonDocument.Parse(auditJson);
                    if (audit.RootElement.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String)
                        reason = value.GetString();
                }
            }
            return Results.Ok(new { link.Id, link.Status, reason });
        });

        // The same command is used by both modules; no client-side dual write.
        api.MapPost("/cases/{caseId:guid}/quote-links", async (
            Guid caseId, LinkQuoteRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.CanLinkQuote(http.User)) return Results.Forbid();
            var previousIdtra = input.ExpectedPreviousIdtra?.Trim();
            if (input.RateId == Guid.Empty || (previousIdtra is not null &&
                (!input.ForAcceptance || previousIdtra.Length is < 1 or > 100 || previousIdtra.Contains(',') || previousIdtra.Contains(';'))))
                return Results.BadRequest(new { code = "QUOTE_IDTRA_REPLACEMENT_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            // The accepted-event consumer takes this same option lock before choosing an IDTRA.
            var optionKey = "accepted-quote-option:" + input.RateId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
            var key = "operations-quote-link:" + caseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (company is null || operation.CompanyId != company.Value) return Results.Forbid();
            var individual = input.Individual || (!input.OperationalChange && !input.ForAcceptance);
            if (individual)
            {
                if (input.ForAcceptance || previousIdtra is not null || input.Unlink && input.Reconcile)
                    return Results.BadRequest();
                if (input.Unlink && !OperationsCaseAccess.HasScope(http.User, "operations.quo.unlink"))
                    return Results.Forbid();
                if (await db.CaseQuoteLinks.AnyAsync(l => l.QuoteOptionId == input.RateId && l.Case.CompanyId != operation.CompanyId &&
                    (l.Status == "ACCEPTED" || l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_LINK" ||
                     l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL"), ct))
                    return Results.Conflict(new { code = "QUOTE_COMPANY_MISMATCH" });
                var pendingStatus = input.Unlink ? "PENDING_INDIVIDUAL_UNLINK" : "PENDING_ACCEPTED_LINK";
                var outstanding = await db.CaseQuoteLinks.FirstOrDefaultAsync(l => l.CaseId == caseId &&
                    (l.Status == "PENDING_LINK" || l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_INDIVIDUAL_UNLINK" ||
                     l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK"), ct);
                if (outstanding is not null)
                {
                    if (outstanding.QuoteOptionId != input.RateId ||
                        outstanding.Status != pendingStatus && !(input.Reconcile && outstanding.Status == "PENDING_LINK"))
                        return Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });
                    if (!input.Unlink)
                    {
                        if (operation.Status is "CANCELLED" or "COMPLETED" ||
                            operation.SourceQuoteId.HasValue && operation.SourceQuoteOptionId != input.RateId)
                            return Results.Conflict(new { code = "IDTRA_NOT_AVAILABLE" });
                        var window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300;
                        await OperationsQuoteBindingSnapshot.EnqueuePendingReplayAsync(db, outstanding, operation, $"manual:{window}", ct);
                        await tx.CommitAsync(ct);
                        return Results.Accepted($"/api/operations/cases/{caseId}/workspace",
                            new { requestId = outstanding.Id, status = outstanding.Status, duplicate = true });
                    }
                    return Results.Ok(new { requestId = outstanding.Id, status = outstanding.Status, duplicate = true });
                }
                if (await db.CaseQuoteLinks.AnyAsync(l => l.Case.CompanyId == operation.CompanyId && l.QuoteOptionId == input.RateId &&
                    (l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK"), ct))
                    return Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });
                if (operation.SourceQuoteId.HasValue && operation.SourceQuoteOptionId != input.RateId)
                    return Results.Conflict(new { code = "IDTRA_ALREADY_LINKED" });
                if (operation.SourceQuoteOptionId == input.RateId)
                {
                    var confirmed = await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == caseId && l.QuoteId == operation.SourceQuoteId &&
                        l.QuoteOptionId == input.RateId && l.IsPrimary && l.Status == "ACCEPTED", ct);
                    if (!confirmed && (!input.Reconcile || !await CanRepairPrimaryAsync(db, operation, input.RateId, ct)))
                        return Results.Conflict(new { code = "IDTRA_BINDING_INCONSISTENT" });
                    if (confirmed && !input.Unlink)
                    {
                        if (input.Reconcile)
                        {
                            var window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300;
                            var correlation = $"operations-quote-binding:{input.RateId:D}:verify:{window}";
                            if (!await db.OutboxMessages.AnyAsync(o => o.EventName == "operations.quote-binding.confirmed.v1" &&
                                o.CorrelationId == correlation, ct))
                            {
                                await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.RateId, operation.CompanyId,
                                    operation.AccountId, actor.Value, 0, false, ct, correlation, individual: true);
                                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.quote-link.reconciled", null, new { input.RateId });
                                await db.SaveChangesAsync(ct);
                            }
                            await tx.CommitAsync(ct);
                        }
                        return Results.Ok(new { status = "ACCEPTED", duplicate = true });
                    }
                }
                else if (input.Unlink)
                    return Results.Ok(new { status = "UNLINK_CONFIRMED", duplicate = true });
                else if (operation.Status is "CANCELLED" or "COMPLETED" ||
                    await db.AcceptedQuoteSnapshots.AnyAsync(x => x.CaseId == caseId && x.AcceptedOptionId != input.RateId, ct))
                    return Results.Conflict(new { code = "IDTRA_NOT_AVAILABLE" });

                if (operation.Version != input.ExpectedVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var individualLink = new OperationsCaseQuoteLink {
                    CaseId = caseId, QuoteId = operation.SourceQuoteId ?? input.RateId, QuoteOptionId = input.RateId,
                    LinkedBy = actor.Value, Status = pendingStatus
                };
                db.CaseQuoteLinks.Add(individualLink);
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.quote-link.requested", null,
                    new { requestId = individualLink.Id, input.RateId, operation.Idtra, input.Unlink, input.Reconcile });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.quote-link.requested.v1",
                    JsonSerializer.Serialize(new { requestId = individualLink.Id, caseId, operation.AccountId, operation.CompanyId,
                        rateId = input.RateId, requestedBy = actor.Value, operation.Idtra, ModalityCode = OperationsPricingIdtraMode.ForCase(operation),
                        existingIdtras = Array.Empty<string>(), individual = true, unlink = input.Unlink, reconcile = input.Reconcile,
                        traceId = Activity.Current?.TraceId.ToString() ?? http.TraceIdentifier })));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId, version = operation.Version })));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Accepted($"/api/operations/cases/{caseId}/workspace", new { requestId = individualLink.Id, status = individualLink.Status, duplicate = false });
            }
            if (input.OperationalChange)
            {
                if (input.Unlink && !OperationsCaseAccess.HasScope(http.User, "operations.quo.unlink") ||
                    !input.Unlink && input.ExpectedPreviousCaseId.HasValue && input.ExpectedPreviousCaseId != caseId && !OperationsCaseAccess.HasScope(http.User, "operations.quo.replace"))
                    return Results.Forbid();
                // The same option lock serializes acceptance, reservation, rebind and unlink.
                var active = await db.Cases.AsNoTracking().Where(c => c.CompanyId == operation.CompanyId &&
                    (c.SourceQuoteOptionId == input.RateId || db.CaseQuoteLinks.Any(l => l.CaseId == c.Id &&
                        l.QuoteOptionId == input.RateId && l.Status == "PENDING_LINK")))
                    .Take(2).ToArrayAsync(ct);
                if (active.Length > 1 || active.SingleOrDefault()?.Id != input.ExpectedPreviousCaseId)
                    return Results.Conflict(new { code = "QUOTE_IDTRA_REPLACEMENT_CONFLICT" });
                if (active.Any(c => c.AccountId != operation.AccountId || OperationsPricingIdtraMode.ForCase(c) != OperationsPricingIdtraMode.ForCase(operation)))
                    return Results.Conflict(new { code = "QUOTE_IDTRA_REPLACEMENT_CONFLICT" });
                if (input.Unlink ? input.ExpectedPreviousCaseId != caseId : operation.SourceQuoteId.HasValue && operation.SourceQuoteOptionId != input.RateId)
                    return Results.Conflict(new { code = "IDTRA_ALREADY_LINKED" });
                var outstanding = await db.CaseQuoteLinks.AsNoTracking()
                    .Where(l => (l.CaseId == caseId || (l.Case.CompanyId == operation.CompanyId && l.QuoteOptionId == input.RateId)) &&
                         (l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_INDIVIDUAL_UNLINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK" ||
                         (l.Status == "PENDING_LINK" && l.QuoteOptionId != input.RateId)))
                    .FirstOrDefaultAsync(ct);
                if (outstanding is not null)
                {
                    // Retries of the exact request must not create another Outbox event.
                    if (outstanding.CaseId == caseId && outstanding.QuoteOptionId == input.RateId &&
                        outstanding.Status == (input.Unlink ? "PENDING_OPERATIONAL_UNLINK" : "PENDING_OPERATIONAL"))
                        return Results.Ok(new { requestId = outstanding.Id, status = outstanding.Status, duplicate = true });
                    return Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });
                }
                // A legacy PENDING_LINK is not a Pricing operational override. Request
                // confirmation again using a NEW request id; never report it accepted.
                if (!input.Unlink && operation.SourceQuoteOptionId == input.RateId)
                    return Results.Ok(new { status = "ACCEPTED", duplicate = true });
                if (!input.Unlink && (operation.Status is "CANCELLED" or "COMPLETED" ||
                    await db.AcceptedQuoteSnapshots.AnyAsync(x => x.CaseId == caseId && x.AcceptedOptionId != input.RateId, ct)))
                    return Results.Conflict(new { code = "IDTRA_NOT_AVAILABLE" });
                if (operation.Version != input.ExpectedVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var change = new OperationsCaseQuoteLink {
                    CaseId = caseId, QuoteId = input.RateId, QuoteOptionId = input.RateId, LinkedBy = actor.Value,
                    IsPrimary = false, Status = input.Unlink ? "PENDING_OPERATIONAL_UNLINK" : "PENDING_OPERATIONAL"
                };
                db.CaseQuoteLinks.Add(change);
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.quote-link.operational-requested", null,
                    new { requestId = change.Id, input.RateId, input.ExpectedPreviousCaseId, input.Unlink });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.quote-link.requested.v1",
                    JsonSerializer.Serialize(new { requestId = change.Id, caseId, operation.AccountId, operation.CompanyId,
                        rateId = input.RateId, requestedBy = actor.Value, operation.Idtra, ModalityCode = OperationsPricingIdtraMode.ForCase(operation), existingIdtras = Array.Empty<string>(),
                        operationalChange = true, expectedPreviousCaseId = input.ExpectedPreviousCaseId, unlink = input.Unlink })));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId, version = operation.Version })));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Accepted($"/api/operations/cases/{caseId}/workspace", new { requestId = change.Id, status = change.Status, duplicate = false });
            }
            if (input.Unlink) return Results.BadRequest();
            if (operation.Status is "CANCELLED" or "COMPLETED")
                return Results.Conflict(new { code = "MANUAL_ACTIVE_IDTRA_REQUIRED" });
            if (operation.SourceQuoteOptionId == input.RateId)
                return Results.Ok(new { status = "ACCEPTED", duplicate = true });
            if (operation.SourceQuoteId.HasValue)
                return Results.Conflict(new { code = "IDTRA_ALREADY_LINKED" });
            if (await db.AcceptedQuoteSnapshots.AnyAsync(x => x.CaseId == caseId && x.AcceptedOptionId != input.RateId, ct))
                return Results.Conflict(new { code = "IDTRA_NOT_AVAILABLE" });
            var pending = await db.CaseQuoteLinks.SingleOrDefaultAsync(x => x.CaseId == caseId && (x.Status == "PENDING_ACCEPTED_LINK" || x.Status == "PENDING_INDIVIDUAL_UNLINK" || x.Status == "PENDING_LINK" || x.Status == "PENDING_REPLACEMENT" || x.Status == "PENDING_OPERATIONAL" || x.Status == "PENDING_OPERATIONAL_UNLINK"), ct);
            if (pending is not null)
                return pending.QuoteOptionId == input.RateId
                    ? Results.Ok(new { requestId = pending.Id, status = pending.Status, duplicate = true })
                    : Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            var otherPending = await db.CaseQuoteLinks.AsNoTracking()
                .Where(x => x.CaseId != caseId && x.QuoteOptionId == input.RateId &&
                    (x.Status == "PENDING_LINK" || x.Status == "PENDING_REPLACEMENT" || x.Status == "PENDING_OPERATIONAL" || x.Status == "PENDING_OPERATIONAL_UNLINK"))
                .Select(x => new { x.Status, x.Case.Idtra, x.Case.CompanyId, x.Case.AccountId })
                .Take(2).ToArrayAsync(ct);
            // Keep the old reservation until Pricing confirms the compare-and-set.
            // A rejected replacement must not silently release the previous IDTRA.
            if (otherPending.Length > 0 && (previousIdtra is null || otherPending.Length != 1 ||
                otherPending[0].Status != "PENDING_LINK" ||
                otherPending[0].CompanyId != operation.CompanyId || otherPending[0].AccountId != operation.AccountId ||
                !string.Equals(otherPending[0].Idtra, previousIdtra, StringComparison.OrdinalIgnoreCase)))
                return Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });
            // An already linked option must be reused, not assigned another case through acceptance.
            if (input.ForAcceptance && await db.Cases.AsNoTracking().AnyAsync(x => x.SourceQuoteOptionId == input.RateId &&
                x.Id != caseId && x.CompanyId == operation.CompanyId, ct))
                return Results.Conflict(new { code = "QUOTE_ALREADY_LINKED" });
            var siblings = await db.Cases.AsNoTracking().Where(x => x.SourceQuoteOptionId == input.RateId &&
                x.CompanyId == operation.CompanyId && x.AccountId == operation.AccountId)
                .Select(x => x.Idtra).Distinct().Take(30).ToArrayAsync(ct);
            var link = new OperationsCaseQuoteLink
            {
                CaseId = caseId, QuoteId = input.RateId, QuoteOptionId = input.RateId,
                IsPrimary = false, Status = previousIdtra is null ? "PENDING_LINK" : "PENDING_REPLACEMENT", LinkedBy = actor.Value
            };
            db.CaseQuoteLinks.Add(link);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.quote-link.requested", null,
                new { requestId = link.Id, input.RateId, operation.Idtra, expectedPreviousIdtra = previousIdtra });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.quote-link.requested.v1",
                JsonSerializer.Serialize(new { requestId = link.Id, caseId, operation.AccountId, operation.CompanyId,
                    rateId = input.RateId, requestedBy = actor.Value, operation.Idtra, ModalityCode = OperationsPricingIdtraMode.ForCase(operation), existingIdtras = siblings, expectedPreviousIdtra = previousIdtra })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            await tx.CommitAsync(ct);
            return Results.Accepted($"/api/operations/cases/{caseId}/workspace", new { requestId = link.Id, status = link.Status, duplicate = false });
        });

        api.MapGet("/cases/{caseId:guid}/commercial/comparison", async (
            Guid caseId, bool? costOnly, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            if (costOnly == true && !OperationsCaseAccess.HasScope(http.User, "operations.cost.read")) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct);
            var fullComparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct);
            var costComparison = OperationsQuoteComparison.CostsOnly(fullComparison, snapshot);
            var comparison = costOnly == true ? costComparison : fullComparison;
            var historyRows = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == caseId)
                .OrderByDescending(x => x.RequestedAtUtc).Take(50).ToArrayAsync(ct);
            var relationalReview = OperationsRelationalRead.Enabled(configuration,"Review");
            if (relationalReview)
                foreach (var row in historyRows)
                    row.DifferencesJson = (await OperationsRelationalRead.ReviewAsync(db,caseId,row.Id,row.LatestPricingVersion,row.DifferencesJson,true,ct)).Payload ?? row.DifferencesJson;
            var history = historyRows.Select(x => new { x.Id, x.Fingerprint, x.Status, x.Reason, x.RequestedAtUtc, x.ResolvedAtUtc,
                    x.DecisionReason, x.CommercialRevision, x.DifferencesJson, x.ReconciledRevision }).ToArray();
            // The historical payload may contain operational cost amounts. A case-read
            // grant alone does not confer the independent commercial-cost permission.
            if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read"))
                history = history.Where(x => !ContainsCostChanges(x.DifferencesJson)).ToArray();
            var current = history.FirstOrDefault(x => x.Fingerprint == comparison.Fingerprint &&
                x.Status is "PENDING_PRICING" or "REVIEWING");
            // A new operational fingerprint does not close an existing request.
            // Query active requests independently of the bounded, permission-filtered history.
            // Only lifecycle metadata is exposed here, never another user's cost evidence.
            var openRequest = snapshot is null ? null : await db.QuoteDiscrepancyReviews.AsNoTracking()
                .Where(x => x.CaseId == caseId && x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                    (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))
                .OrderByDescending(x => x.RequestedAtUtc)
                .FirstOrDefaultAsync(ct);
            if (relationalReview && openRequest is not null)
                openRequest.DifferencesJson = (await OperationsRelationalRead.ReviewAsync(db,caseId,openRequest.Id,openRequest.LatestPricingVersion,openRequest.DifferencesJson,true,ct)).Payload ?? openRequest.DifferencesJson;
            var openCostOnly = openRequest is not null && OperationsQuoteComparison.IsCostOnlyDifferences(openRequest.DifferencesJson);
            var canReadCosts = OperationsCaseAccess.HasScope(http.User, "operations.cost.read");
            var correction = openRequest is null ? null : await OperationsReviewCorrections.PendingAsync(db, openRequest, ct);
            if (correction?.Fields.Any(IsCostField) == true && !canReadCosts) correction = null;
            var sentRows = openRequest is null ? [] : ReviewRows(openRequest);
            var comparableSentRows = sentRows.Where(x => canReadCosts || !IsCostField(x.Field)).ToArray();
            var openReview = openRequest is null ? null : new { openRequest.Id, openRequest.Status, openRequest.RequestedAtUtc,
                openRequest.AmendmentVersion, correction,
                rows = comparableSentRows,
                openRequest.CommercialRevision, costOnly = openCostOnly,
                decisionReason = openRequest.DecisionReason?.StartsWith("Corrección solicitada por Pricing.", StringComparison.Ordinal) == true &&
                    (OperationsCaseAccess.HasScope(http.User, "operations.cost.read") || !ContainsCostChanges(openRequest.DifferencesJson))
                    ? openRequest.DecisionReason : null,
                matchesCurrentComparison = snapshot is not null && OperationsQuoteComparison.BuildResult(snapshot, comparableSentRows.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray()).Fingerprint ==
                    OperationsQuoteComparison.BuildResult(snapshot, fullComparison.Differences.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray()).Fingerprint };
            if (openReview is { matchesCurrentComparison: true } && current is null &&
                (costOnly != true || openCostOnly))
                current = history.FirstOrDefault(x => x.Id == openReview.Id);
            var canRequest = await CanRequestDiscrepancyAsync(operation, http, access, db, ct);
            var severity = OperationsQuoteComparison.Severity(comparison, openRequest?.Status ?? current?.Status, CostThreshold(configuration));
            var activeAlerts = await db.CommercialAlerts.AsNoTracking().Where(x => x.CaseId == caseId &&
                x.Status != "RESOLVED" && x.Severity != "GREEN").Select(x => x.Severity).ToArrayAsync(ct);
            var pendingServices = await db.CaseServiceLines.AsNoTracking().CountAsync(x =>
                x.CaseId == caseId && x.RequiresPricingReview, ct);
            var pendingServiceReview = snapshot is not null && await HasActiveServiceReviewAsync(db, snapshot, ct);
            var pricingPending = openRequest is not null || pendingServiceReview;
            var draftRows = OperationsQuoteComparison.PendingDraft(comparison, comparableSentRows)
                .Where(row => correction is null || !correction.Fields.Contains(row.Field)).ToArray();
            var costPermissionRequired = !canReadCosts && canRequest && openRequest is null && !pendingServiceReview && draftRows.Length > 0 &&
                (await CompareAuthorizedAsync(operation, snapshot, http, db, ct, includeCosts: true)).Differences.Any(x => IsCostField(x.Field));
            var canRetryDelivery = openRequest is not null &&
                await FailedDelivery(db, openRequest.Id).AnyAsync(ct);
            return Results.Ok(new {
                comparison.HasSnapshot, comparison.Fingerprint, comparison.Rows, operation.Version,
                pricingPending, pendingServices, canRetryDelivery, pendingServiceReview, costPermissionRequired,
                draft = draftRows.Length == 0 || snapshot is null ? null : new
                {
                    operation.Idtra, snapshot.QuoteId, snapshot.AcceptedOptionId, snapshot.CommercialRevision, rows = draftRows
                },
                commercialReady = await OperationsTransitCommercialGate.IsReadyAsync(db, operation, ct),
                costOnlyFingerprint = costComparison.Fingerprint,
                severity = activeAlerts.Contains("RED") ? "RED" : pricingPending && severity is ("GREEN" or "UNKNOWN") ? "YELLOW" : severity,
                requiresFullRequotation = OperationsQuoteComparison.RequiresFullRequotation(
                    comparison with { Rows = draftRows }, CostThreshold(configuration)),
                currentReview = current, openReview, history, canRequest,
                costReferenceRevision = snapshot?.CommercialRevision,
                lastReconciledReview = history.FirstOrDefault(x => x.Status == "RESOLVED_MODIFIED" &&
                    x.ReconciledRevision == snapshot?.CommercialRevision)
            });
        });

        api.MapPost("/cases/{caseId:guid}/commercial/comparison/review", async (
            Guid caseId, RequestDiscrepancyReview input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, OperationsAssignedUserLabels labels, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(input.Fingerprint) || input.Fingerprint.Length != 64 ||
                (input.Comment?.Trim().Length ?? 0) > 300)
                return Results.BadRequest(new { code = "OPERATIONS_DISCREPANCY_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var key = "operations-quote-discrepancy:" + caseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            if (!await CanRequestDiscrepancyAsync(operation, http, access, db, ct)) return Results.Forbid();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct);
            // The common Pricing endpoint binds the request to the exact linked QUO.
            // Validate here, after case access, against the authoritative snapshot.
            // Existing Operations clients can omit ExpectedRateId during rollout.
            if (input.ExpectedRateId is Guid expectedRateId &&
                !MatchesModificationQuote(expectedRateId, operation.SourceQuoteOptionId, snapshot?.AcceptedOptionId))
                return Results.Conflict(new { code = "OPERATIONS_REVIEW_QUOTE_MISMATCH" });
            if (input is { ReviewId: null, RespondToCorrection: false, LegacyRecoveryPricingVersion: null })
            {
                var marker = JsonSerializer.Serialize(new { expectedVersion = input.ExpectedVersion, fingerprint = input.Fingerprint,
                    requestedBy = actor.Value, costOnly = input.CostOnly, acceptedOptionId = snapshot?.AcceptedOptionId });
                var receipt = await db.CaseAuditEntries.AsNoTracking()
                    .Where(x => x.CaseId == caseId && x.ActionCode == "operations.pricing-review.submitted" &&
                        x.AfterJson != null && EF.Functions.JsonContains(x.AfterJson, marker))
                    .Select(x => x.AfterJson).FirstOrDefaultAsync(ct);
                if (receipt is not null)
                {
                    using var sent = JsonDocument.Parse(receipt);
                    var submittedReviewId = sent.RootElement.GetProperty("reviewId").GetGuid();
                    var status = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.Id == submittedReviewId)
                        .Select(x => x.Status).SingleAsync(ct);
                    return Results.Ok(new { reviewId = submittedReviewId, status, duplicate = true });
                }
            }
            var comparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct);
            if (input.CostOnly)
            {
                if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read")) return Results.Forbid();
                comparison = OperationsQuoteComparison.CostsOnly(comparison, snapshot);
            }
            if (snapshot is null || input.Fingerprint != comparison.Fingerprint)
                return Results.Conflict(new { code = "OPERATIONS_DISCREPANCY_CHANGED" });
            // Explicit recovery from the authorized current comparison. Pricing
            // verifies its reservation and forwards the persisted business version.
            // A service-only legacy row is upgraded in place; never add a second request.
            if (input.LegacyRecoveryPricingVersion is long recoveryVersion)
            {
                if (recoveryVersion < 1 || input.ReviewId is not Guid legacyReviewId || input.CostOnly ||
                    input.ExpectedRateId is null || operation.Version != input.ExpectedVersion)
                    return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_STALE" });
                if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read") ||
                    !await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct))
                    return Results.Forbid();
                var recoveryKey = "operations-pricing-review:" + legacyReviewId.ToString("N");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({recoveryKey}, 0));", ct);
                var legacy = await db.PricingReviewRequests.SingleOrDefaultAsync(x => x.Id == legacyReviewId &&
                    x.CaseId == caseId && x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                    x.Reason == "Servicio de recolección requerido por cambio operativo a EXW." &&
                    x.Status == "PENDING_PRICING" && x.LatestPricingVersion == 0, ct);
                if (legacy is null)
                    return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_IDENTITY_UNAVAILABLE" });
                var pickup = await db.CaseServiceLines.AsNoTracking().SingleOrDefaultAsync(x => x.Id == legacy.ServiceLineId &&
                    x.CaseId == caseId && x.Source == "OPERATIONS_ADDED", ct);
                if (pickup is null || !OperationsOpeningDraftPolicy.IsPickupService(pickup.ServiceCode, pickup.ServiceName))
                    return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_PICKUP_UNAVAILABLE" });
                var existingRecovery = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x => x.Id == legacyReviewId &&
                    x.CaseId == caseId, ct);
                if (existingRecovery is not null)
                {
                    if (existingRecovery.Status != "PENDING_PRICING" ||
                        existingRecovery.RequestedBy != legacy.RequestedBy ||
                        !OperationsQuoteComparison.CanReplayHistoricalEvidence(operation, existingRecovery, snapshot))
                        return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_REFERENCE_CHANGED" });
                    db.OutboxMessages.Add(OperationsOutboxFactory.CreateRecoveredExwReview(operation, existingRecovery, snapshot,
                        pickup.Id, pickup.ServiceCode.Trim().ToUpperInvariant(), recoveryVersion));
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { reviewId = existingRecovery.Id, existingRecovery.Status, duplicate = true });
                }
                var another = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == caseId &&
                    x.CommercialRevision == snapshot.CommercialRevision &&
                    (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING" || x.Fingerprint == comparison.Fingerprint))
                    .Select(x => new { x.Id }).FirstOrDefaultAsync(ct);
                if (another is not null)
                    return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN", openReviewId = another.Id });
                var recovered = OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison,
                    legacy.Id, legacy.RequestedBy, legacy.RequestedAtUtc, CostThreshold(configuration));
                if (recovered is null)
                    return Results.Conflict(new { code = "OPERATIONS_LEGACY_RECOVERY_COMPARISON_INCOMPLETE" });
                const string note = ". Recuperación explícita de la comparación vigente del trámite.";
                if (recovered.Reason.Length + note.Length <= 2000) recovered.Reason += note;
                db.QuoteDiscrepancyReviews.Add(recovered);
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateRecoveredExwReview(operation, recovered, snapshot,
                    pickup.Id, pickup.ServiceCode.Trim().ToUpperInvariant(), recoveryVersion));
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.exw-recovered",
                    null, new { reviewId = recovered.Id, recovered.CommercialRevision, recovered.Fingerprint });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId, version = operation.Version })));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Ok(new { reviewId = recovered.Id, recovered.Status, duplicate = false });
            }

            // A stale caller may not reopen another review while this linked QUO has an active request.
            var activeId = await db.QuoteDiscrepancyReviews.AsNoTracking()
                .Where(x => x.CaseId == caseId && x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                    (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))
                .OrderBy(x => x.RequestedAtUtc).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
            if (input.RespondToCorrection && input.ReviewId.HasValue && activeId.HasValue && input.ReviewId != activeId)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (input.RespondToCorrection) activeId ??= input.ReviewId;
            if (activeId is Guid reviewId)
            {
                var canReadCosts = OperationsCaseAccess.HasScope(http.User, "operations.cost.read");
                var reviewKey = "operations-pricing-review:" + reviewId.ToString("N");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({reviewKey}, 0));", ct);
                var amended = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x =>
                    x.Id == reviewId && x.CaseId == caseId &&
                    x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId, ct);
                if (input.RespondToCorrection && amended?.Status == "RESOLVED_NO_PRICE_CHANGE" &&
                    input.ExpectedAmendmentVersion == amended.AmendmentVersion - 1 &&
                    !comparison.Differences.Any() && ReviewRows(amended).Length == 0)
                    return Results.Ok(new { reviewId, amended.Status, duplicate = true });
                if (amended is null || amended.Status is not ("PENDING_PRICING" or "REVIEWING"))
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var previousRows = ReviewRows(amended);
                var correction = await OperationsReviewCorrections.PendingAsync(db, amended, ct);
                var pending = OperationsQuoteComparison.PendingDraft(comparison, previousRows, input.RespondToCorrection)
                    .Where(row => input.CostOnly ? IsCostField(row.Field) : canReadCosts || !IsCostField(row.Field))
                    .Where(row => correction is null || input.RespondToCorrection == correction.Fields.Contains(row.Field))
                    .ToArray();
                if (!input.RespondToCorrection && pending.Length == 0)
                    return Results.Ok(new { reviewId, amended.Status, duplicate = true });
                var fields = pending.Select(row => row.Field).ToHashSet(StringComparer.Ordinal);
                var submittedRows = WithSubmissionReason(OperationsQuoteComparison.BuildResult(snapshot, pending), actor.Value, input.Comment);
                var newRows = previousRows.Where(row => !fields.Contains(row.Field)).Concat(submittedRows)
                    .OrderBy(row => row.Field, StringComparer.Ordinal).ToArray();
                bool EquipmentEvidence(string field) => field is "weightValue" or "equipment" or "cargoOverweightUnits" ||
                    OperationsQuoteComparison.IsIndividualEquipment(field);
                if (pending.Any(row => EquipmentEvidence(row.Field)))
                {
                    var projection = comparison.Rows.FirstOrDefault(row => row.EquipmentWeightDraft is not null);
                    var target = Array.FindIndex(newRows, row => row.Field == projection?.Field);
                    if (target < 0) target = Array.FindIndex(newRows, row => EquipmentEvidence(row.Field));
                    for (var index = 0; index < newRows.Length; index++)
                        newRows[index] = newRows[index] with { EquipmentWeightDraft = index == target ? projection?.EquipmentWeightDraft : null };
                }
                if (newRows.Any(x => IsCostField(x.Field)))
                {
                    var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
                    if (newRows.Any(row => IsCostField(row.Field) && !allocation.Includes(row.Field[5..])))
                        return Results.Conflict(new { code = "OPERATIONS_COST_SNAPSHOT_OR_ALLOCATION_INVALID" });
                }
                var merged = OperationsQuoteComparison.BuildResult(snapshot, newRows);
                var previous = OperationsQuoteComparison.BuildResult(snapshot, previousRows.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray());
                if (correction is null && merged.Fingerprint == previous.Fingerprint && amended.Status is "PENDING_PRICING" or "REVIEWING")
                    return Results.Ok(new { reviewId, amended.Status, duplicate = true });
                if (operation.Version != input.ExpectedVersion || input.ExpectedAmendmentVersion is long expected && expected != amended.AmendmentVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                if (correction is not null && input.RespondToCorrection && (string.IsNullOrWhiteSpace(input.Comment) ||
                    !canReadCosts && correction.Fields.Any(IsCostField)))
                    return Results.Conflict(new { code = "OPERATIONS_REVIEW_CORRECTION_RESPONSE_REQUIRED" });
                if (correction is null && input.RespondToCorrection)
                    return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
                var corrected = newRows.Length == 0;
                if (corrected && previousRows.Any(row => !comparison.Rows.Any(current =>
                    current.Field == row.Field && current.Status is "MATCH" or "AUTHORIZED")))
                    return Results.Conflict(new { code = "OPERATIONS_DISCREPANCY_CHANGED" });
                comparison = merged;
                var hasHistoricalFingerprint = await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == caseId && x.Id != reviewId &&
                    x.Fingerprint == comparison.Fingerprint, ct);
                var rows = newRows;
                var fullReview = OperationsQuoteComparison.RequiresFullRequotation(comparison, CostThreshold(configuration));
                var updatedReason = (fullReview ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
                    string.Join("; ", rows.Select(x => x.Label + ": " + x.Quoted + " → " + x.Current)) +
                    (string.IsNullOrWhiteSpace(input.Comment) ? "" : ". Observación: " + input.Comment.Trim());
                if (updatedReason.Length > 2000)
                    updatedReason = $"{rows.Length} diferencias verificadas. Consulte evidencia completa. " + input.Comment?.Trim();
                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.amended",
                    new { reviewId, amended.AmendmentVersion, amended.Fingerprint, amended.DifferencesJson, amended.Reason, amended.Status },
                    new { reviewId, amendmentVersion = amended.AmendmentVersion + 1, comparison.Fingerprint, rows, reason = updatedReason });
                if (!input.RespondToCorrection)
                {
                    await CaptureRequesterAsync(amended, operation.CompanyId, actor.Value, http, db, labels, DateTimeOffset.UtcNow, ct);
                    OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.submitted", null,
                        new { reviewId, expectedVersion = input.ExpectedVersion, fingerprint = input.Fingerprint,
                            requestedBy = actor.Value, costOnly = input.CostOnly, acceptedOptionId = snapshot.AcceptedOptionId,
                            amended.SubmittedBy, amended.SubmittedByName, amended.SubmittedByTeam, amended.SubmittedAtUtc });
                }
                amended.CommercialRevision = snapshot.CommercialRevision;
                amended.AmendmentVersion++;
                amended.AmendedAtUtc = DateTimeOffset.UtcNow;
                if (!hasHistoricalFingerprint) amended.Fingerprint = comparison.Fingerprint;
                amended.DifferencesJson = JsonSerializer.Serialize(rows);
                amended.Reason = updatedReason;
                amended.Status = corrected ? "RESOLVED_NO_PRICE_CHANGE" :
                    input.RespondToCorrection ? "PENDING_PRICING" : amended.Status;
                amended.ResolvedAtUtc = corrected ? amended.AmendedAtUtc : null;
                if (correction is null || input.RespondToCorrection) amended.DecisionReason = null;
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                if (OperationsOutboxFactory.QuoteReviewEvidence(amended, snapshot).Length > 262144)
                    return Results.BadRequest(new { code = "OPERATIONS_REVIEW_EVIDENCE_TOO_LARGE" });
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, amended, snapshot,
                    manualSubmission: true, respondsToCorrection: input.RespondToCorrection));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
                    JsonSerializer.Serialize(new { caseId, reviewRequestId = reviewId, severity = fullReview ? "RED" : "YELLOW", version = operation.Version,
                        costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(amended.DifferencesJson), commercialOnly = true })));
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                await tx.CommitAsync(ct);
                return Results.Ok(new { reviewId, amended.Status, duplicate = false });
            }
            if (input.RespondToCorrection)
                return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
            var existing = await db.QuoteDiscrepancyReviews.AsNoTracking().FirstOrDefaultAsync(x =>
                x.CaseId == caseId && x.Fingerprint == comparison.Fingerprint, ct);
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read") &&
                (await CompareAuthorizedAsync(operation, snapshot, http, db, ct, includeCosts: true)).Differences.Any(x => IsCostField(x.Field)))
                return Results.Forbid();
            if (!comparison.Differences.Any())
                return Results.Conflict(new { code = "OPERATIONS_DISCREPANCY_CHANGED" });
            var changes = WithSubmissionReason(comparison, actor.Value, input.Comment);
            var full = OperationsQuoteComparison.RequiresFullRequotation(comparison, CostThreshold(configuration));
            var reason = (full ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") + string.Join("; ",
                changes.Select(x => x.Label + ": " + x.Quoted + " → " + x.Current)) +
                (string.IsNullOrWhiteSpace(input.Comment) ? "" : ". Observación: " + input.Comment.Trim());
            // The existing Pricing contract allows 2000 characters. Never silently truncate evidence.
            if (reason.Length > 2000)
                reason = $"{changes.Length} diferencias verificadas. Consulte evidencia completa. " + input.Comment?.Trim();
            var review = new OperationsQuoteDiscrepancyReview {
                CaseId = caseId, QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
                CommercialRevision = snapshot.CommercialRevision, Fingerprint = comparison.Fingerprint,
                DifferencesJson = JsonSerializer.Serialize(changes), Reason = reason, RequestedBy = actor.Value
            };
            if (OperationsOutboxFactory.QuoteReviewEvidence(review, snapshot).Length > 262144)
                return Results.BadRequest(new { code = "OPERATIONS_REVIEW_EVIDENCE_TOO_LARGE" });
            if (await HasActiveServiceReviewAsync(db, snapshot, ct))
                return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN" });
            if (existing is not null) AssignRecurringFingerprint(review);
            await CaptureRequesterAsync(review, operation.CompanyId, actor.Value, http, db, labels, review.RequestedAtUtc, ct);
            db.QuoteDiscrepancyReviews.Add(review);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.submitted", null,
                new { reviewId = review.Id, review.CommercialRevision, changes, expectedVersion = input.ExpectedVersion,
                    fingerprint = input.Fingerprint, requestedBy = actor.Value, costOnly = input.CostOnly,
                    acceptedOptionId = snapshot.AcceptedOptionId,
                    review.SubmittedBy, review.SubmittedByName, review.SubmittedByTeam, review.SubmittedAtUtc });
            // ServiceId is a legacy transport correlation field in Pricing's v1 contract.
            // For QUOTE_DISCREPANCY use the review ID, never create a fictional service.
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review, snapshot, manualSubmission: true));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
                JsonSerializer.Serialize(new { caseId, reviewRequestId = review.Id, severity = full ? "RED" : "YELLOW", version = operation.Version, costOnly = input.CostOnly, commercialOnly = true })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            await tx.CommitAsync(ct);
            return Results.Ok(new { reviewId = review.Id, review.Status, duplicate = false });
        });

        // Retry delivery, not the business request. Pricing's immutable request UUID
        // deduplicates the replay even if the original was already consumed.
        api.MapPost("/cases/{caseId:guid}/commercial/comparison/review/{reviewId:guid}/retry", async (
            Guid caseId, Guid reviewId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var key = "operations-quote-discrepancy:" + caseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            if (!await CanRequestDiscrepancyAsync(operation, http, access, db, ct) ||
                !OperationsCaseAccess.HasScope(http.User, "operations.cost.read")) return Results.Forbid();
            var review = await db.QuoteDiscrepancyReviews.AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == reviewId && x.CaseId == caseId, ct);
            if (review is null) return Results.NotFound();
            if (review.Status is not ("PENDING_PRICING" or "REVIEWING")) return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
            var failed = await FailedDelivery(db, reviewId).OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (failed is null)
                return Results.Conflict(new { code = "OPERATIONS_REVIEW_DELIVERY_NOT_FAILED" });
            var deliveryKey = "operations-outbox:" + failed.EventId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({deliveryKey}, 0));", ct);
            await db.Entry(failed).ReloadAsync(ct);
            if (failed.Status != CustomCodeFramework.Messaging.Outbox.OutboxMessageStatus.Pending || failed.ErrorMessage is null)
                return Results.Ok(new { reviewId, status = "ALREADY_QUEUED", duplicate = true });
            failed.ErrorMessage = null;
            failed.RetryCount = 0;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.delivery-retried", null,
                new { reviewId });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { reviewId, status = "QUEUED", duplicate = false });
        });

        api.MapGet("/cases/{caseId:guid}/services-and-reviews", async (
            Guid caseId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!await access.CanReadAsync(caseId, http.User, ct))
                return Results.Forbid();
            var services = await db.CaseServiceLines.AsNoTracking()
                .Where(x => x.CaseId == caseId).OrderBy(x => x.CreatedAtUtc)
                .Select(x => new { x.Id, x.ServiceCode, x.ServiceName, x.Source,
                    x.RequiresPricingReview, x.ReviewStatus, x.PricingServiceId })
                .ToArrayAsync(ct);
            var alerts = await db.CommercialAlerts.AsNoTracking()
                .Where(x => x.CaseId == caseId)
                .OrderByDescending(x => x.CreatedAtUtc)
                .Select(x => new { x.Id, x.ServiceLineId, x.Code, x.Severity,
                    x.Status, x.CreatedAtUtc, x.ResolvedAtUtc })
                .ToArrayAsync(ct);
            var reviews = await db.PricingReviewRequests.AsNoTracking()
                .Where(x => x.CaseId == caseId)
                .OrderByDescending(x => x.RequestedAtUtc)
                .Select(x => new { x.Id, x.ServiceLineId, x.QuoteId,
                    x.AcceptedOptionId, x.Reason, x.Status, x.RequestedAtUtc,
                    x.ResolvedAtUtc })
                .ToArrayAsync(ct);
            return Results.Ok(new { services, alerts, reviews });
        });

        api.MapPost("/cases/{caseId:guid}/services", async (
            Guid caseId, AddServiceRequest input,
            HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, OperationsOpeningCatalogValidator catalog, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            if (await db.Cases.AnyAsync(x => x.Id == caseId && x.SourceQuoteId.HasValue && x.SourceQuoteOptionId.HasValue, ct) &&
                await OperationsCostRevisionReference.LoadAsync(db, caseId, ct) is not null)
            {
                if (!await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
                if (!input.QuoteProposal && !input.CatalogServiceId.HasValue)
                    return Results.BadRequest(new { code = "OPERATIONS_SERVICE_REFERENCE_UNVERIFIED" });
                input = input with { QuoteProposal = true };
            }
            if (input.QuoteProposal)
                return await AddQuoteServiceProposalAsync(caseId, input, actor.Value, http, access, db, catalog, ct);
            if (input.CatalogServiceId.HasValue)
            {
                if (!await OperationsCaseWorkspaceEndpoints.CanEditApertureAsync(caseId, actor.Value, http, access, db, ct))
                    return Results.Forbid();
                if (!input.ExpectedVersion.HasValue) return Results.BadRequest(new { code = "OPERATIONS_CASE_VERSION_REQUIRED" });
                var verified = await catalog.ValidateOriginReferenceAsync("service", input.CatalogServiceId.Value,
                    http.Request.Headers.Authorization.ToString(), ct);
                if (verified.ErrorCode is not null) return Results.Json(new { code = verified.ErrorCode }, statusCode: verified.StatusCode);
                if (string.IsNullOrWhiteSpace(verified.Code) || string.IsNullOrWhiteSpace(verified.Label))
                    return Results.BadRequest(new { code = "OPERATIONS_ADDED_SERVICE_INVALID" });
                input = input with { ServiceCode = verified.Code, ServiceName = verified.Label };
            }
            else if (!(OperationsCaseAccess.HasScope(http.User, "operations.case.update") ||
                       OperationsCaseAccess.HasScope(http.User, "operations.origin.update") ||
                       OperationsCaseAccess.HasScope(http.User, "operations.aperture.update")) ||
                     !await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            if (input.IdempotencyKey == Guid.Empty ||
                string.IsNullOrWhiteSpace(input.ServiceCode) ||
                input.ServiceCode.Length > 60 ||
                !input.ServiceCode.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') ||
                string.IsNullOrWhiteSpace(input.ServiceName) ||
                input.ServiceName.Length > 200 ||
                string.IsNullOrWhiteSpace(input.Reason) ||
                input.Reason.Trim().Length is < 10 or > 2000)
                return Results.BadRequest(new { code = "OPERATIONS_ADDED_SERVICE_INVALID" });

            await using var tx = await db.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, ct);
            // Acquire the lock before reading the current case/version.
            var lockKey = "operations-added-service:" + caseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == caseId, ct);
            if (operation is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED")
                return Results.Conflict(new { code = "OPERATIONS_CASE_NOT_EDITABLE" });
            var existing = await db.CaseServiceLines.AsNoTracking()
                .Where(x => x.CaseId == caseId &&
                    x.IdempotencyKey == input.IdempotencyKey &&
                    x.Source == "OPERATIONS_ADDED")
                .Select(x => new { x.Id, x.ServiceCode, x.ReviewStatus })
                .SingleOrDefaultAsync(ct);
            if (existing is not null)
            {
                var review = await db.PricingReviewRequests.AsNoTracking()
                    .Where(x => x.ServiceLineId == existing.Id)
                    .Select(x => new { x.Id, x.Status }).SingleOrDefaultAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {
                    serviceId = existing.Id, existing.ServiceCode,
                    reviewId = review?.Id, Status = review?.Status ?? existing.ReviewStatus, severity = "YELLOW",
                    duplicate = true, version = operation.Version
                });
            }
            if (input.CatalogServiceId.HasValue)
            {
                if (operation.Status is not ("DRAFT" or "PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS"))
                    return Results.Conflict(new { code = "OPERATIONS_CASE_ALREADY_VALIDATED" });
                if (operation.Version != input.ExpectedVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
                var canonicalCode = input.ServiceCode.Trim().ToUpperInvariant();
                if (await db.CaseServiceLines.AnyAsync(x => x.CaseId == caseId &&
                    (x.PricingServiceId == input.CatalogServiceId || x.ServiceCode.ToUpper() == canonicalCode), ct))
                    return Results.Conflict(new { code = "OPERATIONS_SERVICE_ALREADY_REGISTERED" });
                var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
                AppendOpeningService(opening, input.CatalogServiceId.Value, input.ServiceCode, input.ServiceName);
                operation.OpeningDataJson = opening.ToJsonString();
            }

            var service = new OperationsCaseServiceLine
            {
                CaseId = caseId, IdempotencyKey = input.IdempotencyKey, PricingServiceId = input.CatalogServiceId,
                ServiceCode = input.ServiceCode.Trim().ToUpperInvariant(),
                ServiceName = input.ServiceName.Trim(), CreatedBy = actor.Value,
                Source = "OPERATIONS_ADDED", RequiresPricingReview = true,
                ReviewStatus = "PENDING_QUOTE"
            };
            db.CaseServiceLines.Add(service);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.service.added", null,
                new { serviceId = service.Id, service.ServiceCode, reason = input.Reason.Trim() });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            }
            await tx.CommitAsync(ct);
            return Results.Created($"/api/operations/cases/{caseId}/services-and-reviews",
                new { serviceId = service.Id, reviewStatus = service.ReviewStatus, duplicate = false, version = operation.Version });
        });

        return app;
    }

    // One command and one transaction for all selected catalog services. Old single-service
    // clients keep their existing payload and response; each row retains its stable retry key.
    public static bool TryGetQuoteProposalItems(AddServiceRequest input, out QuoteProposalItem[] items)
    {
        items = [];
        if (!input.ExpectedVersion.HasValue || string.IsNullOrWhiteSpace(input.Reason) ||
            input.Reason.Trim().Length is < 10 or > 300) return false;
        if (input.QuoteProposalItems is null)
        {
            if (input.CatalogServiceId is not Guid serviceId || serviceId == Guid.Empty ||
                input.IdempotencyKey == Guid.Empty) return false;
            items = [new(serviceId, input.IdempotencyKey)];
            return true;
        }
        if (input.CatalogServiceId.HasValue || input.QuoteProposalItems.Length is < 1 or > 50 ||
            input.QuoteProposalItems.Any(x => x is null || x.CatalogServiceId == Guid.Empty || x.IdempotencyKey == Guid.Empty))
            return false;
        var selected = input.QuoteProposalItems.OfType<QuoteProposalItem>().ToArray();
        if (selected.Select(x => x.CatalogServiceId).Distinct().Count() != selected.Length ||
            selected.Select(x => x.IdempotencyKey).Distinct().Count() != selected.Length) return false;
        items = selected;
        return true;
    }

    private static async Task<IResult> AddQuoteServiceProposalAsync(Guid caseId, AddServiceRequest input, Guid actor,
        HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
        OperationsOpeningCatalogValidator catalog, CancellationToken ct)
    {
        if (!TryGetQuoteProposalItems(input, out var items))
            return Results.BadRequest(new { code = "OPERATIONS_ADDED_SERVICE_INVALID" });
        if (!await access.CanReadAsync(caseId, http.User, ct) ||
            !OperationsCaseAccess.HasScope(http.User, "operations.cost.read")) return Results.Forbid();
        var verifiedItems = new List<(QuoteProposalItem Item, string Code, string Label)>();
        foreach (var item in items)
        {
            var verified = await catalog.ValidateOriginReferenceAsync("service", item.CatalogServiceId,
                http.Request.Headers.Authorization.ToString(), ct);
            if (verified.ErrorCode is not null)
                return Results.Json(new { code = verified.ErrorCode }, statusCode: verified.StatusCode);
            if (string.IsNullOrWhiteSpace(verified.Code) || verified.Code.Length > 60 ||
                string.IsNullOrWhiteSpace(verified.Label) || verified.Label.Length > 200)
                return Results.BadRequest(new { code = "OPERATIONS_ADDED_SERVICE_INVALID" });
            verifiedItems.Add((item, verified.Code.Trim().ToUpperInvariant(), verified.Label.Trim()));
        }
        if (verifiedItems.Select(x => x.Code).Distinct().Count() != items.Length)
            return Results.Conflict(new { code = "OPERATIONS_SERVICE_ALREADY_REGISTERED" });

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var key = "operations-quote-discrepancy:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == caseId, ct);
        if (operation is null) return Results.NotFound();
        if (!await CanRequestDiscrepancyAsync(operation, http, access, db, ct)) return Results.Forbid();
        if (input.ExpectedQuoteOptionId is Guid expected && operation.SourceQuoteOptionId != expected)
            return Results.Conflict(new { code = "OPERATIONS_REVIEW_QUOTE_MISMATCH" });
        var keys = items.Select(x => (Guid?)x.IdempotencyKey).ToArray();
        var duplicates = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == caseId &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource &&
            keys.Contains(x.IdempotencyKey)).ToArrayAsync(ct);
        if (duplicates.Length > 0)
        {
            if (duplicates.Length != items.Length || !items.All(item => duplicates.Any(x =>
                x.IdempotencyKey == item.IdempotencyKey && x.PricingServiceId == item.CatalogServiceId &&
                item.Remove == OperationsQuoteComparison.IsServiceRemoval(x))))
                return Results.Conflict(new { code = "OPERATIONS_SERVICE_ALREADY_REGISTERED" });
            var existingIds = items.Select(item => duplicates.Single(x => x.IdempotencyKey == item.IdempotencyKey).Id).ToArray();
            return Results.Ok(new { serviceId = existingIds[0], serviceIds = existingIds, version = operation.Version, duplicate = true });
        }
        if (operation.Version != input.ExpectedVersion)
            return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct);
        if (snapshot is null || !OperationsQuoteComparison.TryReadQuotedServiceIds(snapshot.SnapshotJson, out var quotedIds))
            return Results.Conflict(new { code = "OPERATIONS_SERVICE_REFERENCE_UNVERIFIED" });
        var catalogIds = items.Select(x => (Guid?)x.CatalogServiceId).ToArray();
        var recentProposals = (await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == caseId &&
            catalogIds.Contains(x.PricingServiceId) && x.Source == OperationsQuoteComparison.QuoteProposalSource)
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).ToArrayAsync(ct))
            .DistinctBy(x => x.PricingServiceId).ToDictionary(x => x.PricingServiceId!.Value);
        bool Included(Guid id) => recentProposals.TryGetValue(id, out var proposal)
            ? !OperationsQuoteComparison.IsServiceRemoval(proposal) : quotedIds.Contains(id);
        if (items.Any(x => Included(x.CatalogServiceId) != x.Remove))
            return Results.Conflict(new { code = "OPERATIONS_SERVICE_ALREADY_REGISTERED" });
        OperationsCaseStage? stage = null;
        if (input.StageId is Guid stageId)
        {
            stage = await db.Set<OperationsCaseStage>().AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == caseId && x.Id == stageId, ct);
            if (stage is null || !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) return Results.Forbid();
        }
        else
        {
            var candidates = await db.CaseStages.AsNoTracking().Where(x => x.CaseId == caseId &&
                db.StageAssignments.Any(a => a.CaseStageId == x.Id && a.TeamId == x.TeamId && a.UserId == actor && a.ReleasedAtUtc == null))
                .Take(2).ToArrayAsync(ct);
            if (candidates is [var assigned] && await access.CanEditAssignedStageAsync(assigned.Id, http.User, ct))
                stage = assigned;
        }
        var proposals = verifiedItems.Select(verified => new OperationsCaseServiceLine
        {
            CaseId = caseId, PricingServiceId = verified.Item.CatalogServiceId, IdempotencyKey = verified.Item.IdempotencyKey,
            ServiceCode = verified.Code, ServiceName = verified.Label, CreatedBy = actor,
            Source = OperationsQuoteComparison.QuoteProposalSource, RequiresPricingReview = true,
            ReviewStatus = verified.Item.Remove ? OperationsQuoteComparison.QuoteRemovalPending : "PENDING_QUOTE"
        }).ToArray();
        db.CaseServiceLines.AddRange(proposals);
        if (input.CatalogServiceId.HasValue && !items[0].Remove)
        {
            var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
            AppendOpeningService(opening, items[0].CatalogServiceId, verifiedItems[0].Code, verifiedItems[0].Label);
            operation.OpeningDataJson = opening.ToJsonString();
        }
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        foreach (var proposal in proposals)
            await OperationsDiscrepancyDecisions.RecordServiceProposalAsync(db, proposal, stage, http.User, input.Reason.Trim(), ct);
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, commercialOnly = true })));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
        await tx.CommitAsync(ct);
        return Results.Ok(new { serviceId = proposals[0].Id, serviceIds = proposals.Select(x => x.Id).ToArray(), version = operation.Version, duplicate = false });
    }

    public static void AppendOpeningService(JsonObject opening, Guid id, string code, string label)
    {
        var services = opening["services"] as JsonArray;
        if (services is null) { services = []; opening["services"] = services; }
        var idText = id.ToString("D");
        if (!services.Any(x => x is JsonValue value && value.TryGetValue<string>(out var text) &&
            string.Equals(text, idText, StringComparison.OrdinalIgnoreCase)))
            services.Add(idText);
        var selections = opening["serviceSelections"] as JsonArray;
        if (selections is null) { selections = []; opening["serviceSelections"] = selections; }
        if (!selections.OfType<JsonObject>().Any(x => string.Equals(x["id"]?.ToString(), idText, StringComparison.OrdinalIgnoreCase)))
            selections.Add(new JsonObject { ["id"] = idText, ["code"] = code, ["label"] = label });
    }

    // Origin has already authorized and validated the catalog pickup. Reuse the exact
    // comparison, permissions and transaction lock used by the commercial review command.
    // The existing unique index includes history. A recurring difference gets its own request identity.
    private static void AssignRecurringFingerprint(OperationsQuoteDiscrepancyReview review) =>
        review.Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(review.Fingerprint + review.Id.ToString("N"))));

    public static bool MatchesModificationQuote(Guid expectedRateId, Guid? linkedRateId, Guid? acceptedRateId) =>
        expectedRateId != Guid.Empty && linkedRateId == expectedRateId && acceptedRateId == expectedRateId;

    private static int CostThreshold(IConfiguration configuration) =>
        int.TryParse(configuration["Operations:CommercialReview:ChangedCostThreshold"], out var value) && value > 0 ? value : 6;

    private static OperationsQuoteComparison.Row[] WithSubmissionReason(OperationsQuoteComparison.Result comparison, Guid actor, string? reason) =>
        comparison.Differences.Select(row => row.Change is { Reason: null } source && source.ActorId == actor &&
            !string.IsNullOrWhiteSpace(reason) ? row with { Change = source with { Reason = reason.Trim() } } : row).ToArray();

    private static IQueryable<CustomCodeFramework.Messaging.Outbox.OutboxMessage> FailedDelivery(OperationsDbContext db, Guid reviewId)
    {
        var correlation = reviewId.ToString("D");
        return db.OutboxMessages.Where(x => x.EventName == "operations.pricing-review.requested.v1" &&
            x.CorrelationId == correlation && x.Status == CustomCodeFramework.Messaging.Outbox.OutboxMessageStatus.Pending &&
            x.ErrorMessage != null);
    }

    private static bool IsCostField(string field) => field.StartsWith("cost:", StringComparison.Ordinal);

    private static OperationsQuoteComparison.Row[] ReviewRows(OperationsQuoteDiscrepancyReview review) =>
        JsonSerializer.Deserialize<OperationsQuoteComparison.Row[]>(review.DifferencesJson,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? [];

    private static bool ContainsCostChanges(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.EnumerateArray().Any(row =>
                row.ValueKind != JsonValueKind.Object || ((row.TryGetProperty("Field", out var field) || row.TryGetProperty("field", out field)) &&
                field.ValueKind == JsonValueKind.String && field.GetString()!.StartsWith("cost:", StringComparison.Ordinal)));
        }
        catch (JsonException) { return true; } // do not expose malformed legacy evidence
    }

    private static async Task<OperationsQuoteComparison.Result> CompareAuthorizedAsync(OperationsCase operation,
        OperationsAcceptedQuoteSnapshot? snapshot, HttpContext http, OperationsDbContext db, CancellationToken ct,
        IReadOnlyDictionary<string, string>? resolvedIncoterms = null, bool includeCosts = false)
    {
        var proposals = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
        var incoterms = resolvedIncoterms ?? await http.RequestServices.GetRequiredService<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>()
            .ResolveAsync(ct, operation.OpeningDataJson, snapshot?.SnapshotJson);
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, proposals, incoterms);
        if (snapshot is not null && (includeCosts || OperationsCaseAccess.HasScope(http.User, "operations.cost.read")))
        {
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToArrayAsync(ct);
            comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
        }
        comparison = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
        return await OperationsDiscrepancyDecisions.WithSourcesAsync(db, operation.Id, comparison, ct);
    }

    private static Task<bool> HasActiveServiceReviewAsync(OperationsDbContext db,
        OperationsAcceptedQuoteSnapshot snapshot, CancellationToken ct) =>
        db.PricingReviewRequests.AsNoTracking().AnyAsync(x => x.CaseId == snapshot.CaseId && x.QuoteId == snapshot.QuoteId &&
            x.AcceptedOptionId == snapshot.AcceptedOptionId && (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct);

    private static async Task CaptureRequesterAsync(OperationsQuoteDiscrepancyReview review, Guid companyId,
        Guid actor, HttpContext http, OperationsDbContext db, OperationsAssignedUserLabels labels,
        DateTimeOffset submittedAtUtc, CancellationToken ct)
    {
        if (review.SubmittedBy.HasValue) return;

        var name = http.User.FindFirst("full_name")?.Value.Trim();
        if (string.IsNullOrWhiteSpace(name))
            name = (await labels.ReadDocumentActorsAsync([actor], ct)).GetValueOrDefault(actor)?.Trim();

        var memberships = db.TeamMembers.AsNoTracking().Where(m =>
            m.UserId == actor && m.Team.CompanyId == companyId && m.Team.IsActive);
        var caseTeams = db.CaseStages.Where(s => s.CaseId == review.CaseId &&
            s.Status != "COMPLETED" && s.Status != "SKIPPED").Select(s => s.TeamId);
        var teams = await memberships.Where(m => caseTeams.Contains(m.TeamId))
            .Select(m => m.Team.Name).Distinct().OrderBy(x => x).ToArrayAsync(ct);
        if (teams.Length == 0)
            teams = await memberships.Select(m => m.Team.Name).Distinct().OrderBy(x => x).ToArrayAsync(ct);

        review.SubmittedBy = actor;
        review.SubmittedByName = string.IsNullOrWhiteSpace(name) ? null : name;
        review.SubmittedByTeam = teams.Length == 0 ? null : string.Join(" / ", teams);
        review.SubmittedAtUtc = submittedAtUtc;
    }

    private static async Task<bool> CanRequestDiscrepancyAsync(OperationsCase operation, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (operation.Status is "CANCELLED" or "COMPLETED" || operation.SourceQuoteId is null) return false;
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null) return false;
        if (await access.CanValidateAllCostsAsync(operation.Id, http.User, ct)) return true;
        if (OperationsCaseAccess.HasScope(http.User, "operations.cost.validate") &&
            ((await OperationsCostAccess.LoadAsync(db, operation, http, access, ct)).Stages.Any(x => x.CanValidate) ||
             (await OperationsCostCheckEndpoints.EditableAreas(db, operation, http, access, ct)).Count > 0)) return true;
        if (!(OperationsCaseAccess.HasScope(http.User, "operations.case.update") ||
            OperationsCaseAccess.HasScope(http.User, "operations.origin.update") ||
            OperationsCaseAccess.HasScope(http.User, "operations.aperture.update"))) return false;
        if (OperationsCaseAccess.IsSystemAdministrator(http.User)) return true;
        return await db.CaseStages.AsNoTracking().AnyAsync(s => s.CaseId == operation.Id &&
            s.Status != "COMPLETED" && s.Status != "SKIPPED" &&
            (db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.UserId == actor.Value && a.ReleasedAtUtc == null) ||
             db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.UserId == actor.Value && v.Status == "PENDING") ||
             db.TeamMembers.Any(m => m.TeamId == s.TeamId && m.UserId == actor.Value && m.IsSupervisor && m.IsAvailable)), ct);
    }
}
