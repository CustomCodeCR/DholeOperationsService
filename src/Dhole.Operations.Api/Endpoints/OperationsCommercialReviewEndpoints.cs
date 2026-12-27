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

    public sealed record LinkQuoteRequest(Guid RateId, long ExpectedVersion, bool ForAcceptance = false, string? ExpectedPreviousIdtra = null, bool OperationalChange = false, Guid? ExpectedPreviousCaseId = null, bool Unlink = false);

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
                 l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK")));

    public static IEndpointRouteBuilder MapOperationsCommercialReviewEndpoints(
        this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();

        // Minimal tenant-scoped candidate projection, without exposing the Operations dashboard.
        api.MapGet("/pricing/idtra-candidates", async (Guid accountId, string modality, string? q, Guid? rateId, bool? currentOnly, bool? confirmedOnly,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.IsPricingActor(http.User) ||
                !OperationsCaseAccess.HasScope(http.User, "pricing.idtra.search") ||
                OperationsCaseAccess.UserId(http.User) is null) return Results.Forbid();
            if (accountId == Guid.Empty || string.IsNullOrWhiteSpace(modality) || modality.Length > 30 || q is { Length: > 120 })
                return Results.BadRequest();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (company is null) return Results.Forbid();
            var mode = OperationsPricingIdtraMode.Canonical(modality);
            var candidates = OperationsPricingIdtraMode.Filter(db.Cases.AsNoTracking().Where(c =>
                c.CompanyId == company.Value && c.AccountId == accountId), mode);
            if (confirmedOnly == true)
            {
                if (!rateId.HasValue || rateId == Guid.Empty) return Results.BadRequest();
                candidates = ConfirmedQuoteIdtraCandidates(db, candidates, rateId.Value, company.Value);
            }
            else if (currentOnly == true)
            {
                if (!rateId.HasValue || rateId == Guid.Empty) return Results.BadRequest();
                candidates = candidates.Where(c => c.SourceQuoteOptionId == rateId ||
                    db.CaseQuoteLinks.Any(l => l.CaseId == c.Id && l.QuoteOptionId == rateId && l.Status == "PENDING_LINK"));
            }
            else
                candidates = candidates.Where(c =>
                    (rateId.HasValue && (c.SourceQuoteOptionId == rateId || db.CaseQuoteLinks.Any(l =>
                         l.CaseId == c.Id && l.QuoteOptionId == rateId && l.Status == "PENDING_LINK"))) ||
                    (!c.SourceQuoteId.HasValue && c.Status != "CANCELLED" && c.Status != "COMPLETED" &&

                     !db.CaseQuoteLinks.Any(l => l.CaseId == c.Id &&
                         (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK")) &&
                     !db.AcceptedQuoteSnapshots.Any(x => x.CaseId == c.Id && x.AcceptedOptionId != rateId)));
            if (!string.IsNullOrWhiteSpace(q))
            {
                if (Dhole.Operations.Persistence.Cases.OperationsCaseStore.TryPricingIdtraSearchNumber(q, out var sequenceNumber))
                    candidates = candidates.Where(c => c.SequenceNumber == sequenceNumber);
                else
                {
                    var pattern = Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.Pattern(q.Trim());
                    candidates = candidates.Where(c => EF.Functions.ILike(c.Idtra, pattern, @"\"));
                }
            }
            return Results.Ok(await candidates.OrderByDescending(c => c.SequenceNumber).Take(50)
                .Select(c => new { c.Id, c.Idtra, c.ModalityCode, c.Version,
                    LinkPending = rateId.HasValue && db.CaseQuoteLinks.Any(l => l.Case.CompanyId == c.CompanyId &&
                        l.QuoteOptionId == rateId && (l.Status == "PENDING_OPERATIONAL" ||
                        l.Status == "PENDING_OPERATIONAL_UNLINK" || l.Status == "PENDING_REPLACEMENT")) }).ToArrayAsync(ct));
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
                         (l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL" || l.Status == "PENDING_OPERATIONAL_UNLINK" ||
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
            var pending = await db.CaseQuoteLinks.SingleOrDefaultAsync(x => x.CaseId == caseId && (x.Status == "PENDING_LINK" || x.Status == "PENDING_REPLACEMENT" || x.Status == "PENDING_OPERATIONAL" || x.Status == "PENDING_OPERATIONAL_UNLINK"), ct);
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
            var pendingServiceReview = await OperationsTransitCommercialGate.HasLegacyReviewAsync(db, caseId, ct);
            var pricingPending = openRequest is not null || pendingServiceReview || pendingServices > 0;
            return Results.Ok(new {
                comparison.HasSnapshot, comparison.Fingerprint, comparison.Rows, operation.Version,
                pricingPending, pendingServices,
                commercialReady = await OperationsTransitCommercialGate.IsReadyAsync(db, operation, ct),
                costOnlyFingerprint = costComparison.Fingerprint,
                severity = activeAlerts.Contains("RED") ? "RED" : pricingPending && severity is ("GREEN" or "UNKNOWN") ? "YELLOW" : severity,
                requiresFullRequotation = OperationsQuoteComparison.RequiresFullRequotation(comparison, CostThreshold(configuration)),
                currentReview = current, openReview, history, canRequest,
                costReferenceRevision = snapshot?.CommercialRevision,
                lastReconciledReview = history.FirstOrDefault(x => x.Status == "RESOLVED_MODIFIED" &&
                    x.ReconciledRevision == snapshot?.CommercialRevision)
            });
        });

        api.MapPost("/cases/{caseId:guid}/commercial/comparison/review", async (
            Guid caseId, RequestDiscrepancyReview input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(input.Fingerprint) || input.Fingerprint.Length != 64 ||
                (input.ReviewId is null && string.IsNullOrWhiteSpace(input.Comment)) || (input.Comment?.Trim().Length ?? 0) > 300)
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
            var comparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct);
            if (input.CostOnly)
            {
                if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read")) return Results.Forbid();
                comparison = OperationsQuoteComparison.CostsOnly(comparison, snapshot);
            }
            if (snapshot is null || (!comparison.Differences.Any() && !input.RespondToCorrection) || input.Fingerprint != comparison.Fingerprint)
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
            if (activeId.HasValue && input.ReviewId.HasValue && input.ReviewId != activeId)
                return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN", openReviewId = activeId });
            if (!activeId.HasValue && input.ReviewId.HasValue && !input.RespondToCorrection)
                return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
            activeId ??= input.ReviewId;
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
                    return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
                var previousRows = ReviewRows(amended);
                var correction = await OperationsReviewCorrections.PendingAsync(db, amended, ct);
                var newRows = comparison.Differences.ToArray();
                if (input.CostOnly || !canReadCosts)
                    newRows = newRows.Concat(previousRows.Where(x => input.CostOnly ? !IsCostField(x.Field) : IsCostField(x.Field))).ToArray();
                newRows = newRows.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray();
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
                if (correction is not null && (!input.RespondToCorrection || string.IsNullOrWhiteSpace(input.Comment) ||
                    !canReadCosts && correction.Fields.Any(IsCostField)))
                    return Results.Conflict(new { code = "OPERATIONS_REVIEW_CORRECTION_RESPONSE_REQUIRED" });
                if (correction is null && input.RespondToCorrection)
                    return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
                var corrected = correction is not null && newRows.Length == 0;
                if (corrected && previousRows.Any(row => !comparison.Rows.Any(current =>
                    current.Field == row.Field && current.Status is "MATCH" or "AUTHORIZED")))
                    return Results.Conflict(new { code = "OPERATIONS_DISCREPANCY_CHANGED" });
                comparison = merged;
                var hasHistoricalFingerprint = await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == caseId && x.Id != reviewId &&
                    x.Fingerprint == comparison.Fingerprint, ct);
                var rows = WithSubmissionReason(comparison, actor.Value, input.Comment);
                var fullReview = OperationsQuoteComparison.RequiresFullRequotation(comparison, CostThreshold(configuration));
                var updatedReason = (fullReview ? "Recotización integral requerida: " : "Diferencias entre QUO aceptada y trámite: ") +
                    string.Join("; ", rows.Select(x => x.Label + ": " + x.Quoted + " → " + x.Current)) +
                    (string.IsNullOrWhiteSpace(input.Comment) ? "" : ". Observación: " + input.Comment.Trim());
                if (updatedReason.Length > 2000)
                    updatedReason = $"{rows.Length} diferencias verificadas. Consulte evidencia completa. " + input.Comment?.Trim();
                OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.amended",
                    new { reviewId, amended.AmendmentVersion, amended.Fingerprint, amended.DifferencesJson, amended.Reason, amended.Status },
                    new { reviewId, amendmentVersion = amended.AmendmentVersion + 1, comparison.Fingerprint, rows, reason = updatedReason });
                amended.CommercialRevision = snapshot.CommercialRevision;
                amended.AmendmentVersion++;
                amended.AmendedAtUtc = DateTimeOffset.UtcNow;
                if (!hasHistoricalFingerprint) amended.Fingerprint = comparison.Fingerprint;
                amended.DifferencesJson = JsonSerializer.Serialize(rows);
                amended.Reason = updatedReason;
                amended.Status = corrected ? "RESOLVED_NO_PRICE_CHANGE" : "PENDING_PRICING";
                amended.ResolvedAtUtc = corrected ? amended.AmendedAtUtc : null;
                amended.DecisionReason = null;
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, amended, snapshot));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
                    JsonSerializer.Serialize(new { caseId, reviewRequestId = reviewId, severity = fullReview ? "RED" : "YELLOW", version = operation.Version,
                        costOnly = OperationsQuoteComparison.IsCostOnlyDifferences(amended.DifferencesJson) })));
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
            // Only the explicit amendment command may update the existing request.
            var openReview = await db.QuoteDiscrepancyReviews.AsNoTracking()
                .Where(x => x.CaseId == caseId && x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                    (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))
                .OrderByDescending(x => x.RequestedAtUtc)
                .Select(x => new { x.Id, x.Status, x.RequestedAtUtc, x.CommercialRevision })
                .FirstOrDefaultAsync(ct);
            if (openReview is not null)
                return Results.Conflict(new { code = "OPERATIONS_PRICING_REVIEW_ALREADY_OPEN", openReview });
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
            if (existing is not null) AssignRecurringFingerprint(review);
            db.QuoteDiscrepancyReviews.Add(review);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value, "operations.pricing-review.requested", null,
                new { reviewId = review.Id, review.CommercialRevision, changes });
            // ServiceId is a legacy transport correlation field in Pricing's v1 contract.
            // For QUOTE_DISCREPANCY use the review ID, never create a fictional service.
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review, snapshot));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
                JsonSerializer.Serialize(new { caseId, reviewRequestId = review.Id, severity = full ? "RED" : "YELLOW", version = operation.Version, costOnly = input.CostOnly })));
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
            if (review.Status != "PENDING_PRICING") return Results.Conflict(new { code = "OPERATIONS_REVIEW_NOT_PENDING" });
            var reviewKey = review.Id.ToString("D");
            // Canonical review events carry the stable business UUID as correlation ID.
            // Avoid substring searches on serialized payloads (including jsonb formatting).
            var events = db.OutboxMessages.Where(x => x.EventName == "operations.pricing-review.requested.v1" &&
                x.CorrelationId == reviewKey);
            var cutoff = DateTime.UtcNow.AddMinutes(-1);
            if (await events.AnyAsync(x => x.Status == CustomCodeFramework.Messaging.Outbox.OutboxMessageStatus.Pending ||
                x.CreatedAtUtc >= cutoff, ct))
                return Results.Ok(new { reviewId, status = "ALREADY_QUEUED", duplicate = true });
            var originalPayload = await events.AsNoTracking().OrderByDescending(x => x.CreatedAtUtc)
                .Select(x => x.PayloadJson).FirstOrDefaultAsync(ct);
            var originalSnapshot = await OperationsCostRevisionReference.LoadAsync(db, caseId, ct, review.CommercialRevision);
            if (originalSnapshot?.QuoteId != review.QuoteId || originalSnapshot?.AcceptedOptionId != review.AcceptedOptionId)
                originalSnapshot = null;
            var replay = OperationsOutboxFactory.ReplayQuoteDiscrepancyReview(operation, review, originalSnapshot, originalPayload);
            db.OutboxMessages.Add(replay);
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
                    .Select(x => new { x.Id, x.Status }).SingleAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {
                    serviceId = existing.Id, existing.ServiceCode,
                    reviewId = review.Id, review.Status, severity = "YELLOW",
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
                ReviewStatus = "PENDING_PRICING"
            };
            var alert = new OperationsCommercialAlert
            {
                CaseId = caseId, ServiceLineId = service.Id,
                Code = "UNQUOTED_SERVICE", Severity = "YELLOW",
                Status = "PENDING_PRICING", CreatedBy = actor.Value
            };
            var reviewRequest = new OperationsPricingReviewRequest
            {
                CaseId = caseId, ServiceLineId = service.Id,
                QuoteId = operation.SourceQuoteId,
                AcceptedOptionId = operation.SourceQuoteOptionId,
                Reason = input.Reason.Trim(), RequestedBy = actor.Value
            };
            db.CaseServiceLines.Add(service);
            db.CommercialAlerts.Add(alert);
            db.PricingReviewRequests.Add(reviewRequest);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, caseId, null, actor.Value,
                "operations.pricing-review.requested", null,
                new { serviceId = service.Id, alertId = alert.Id,
                    reviewId = reviewRequest.Id, service.ServiceCode });
            // Separate durable signals: commercial request goes to Pricing's
            // own stream; user-facing realtime includes IDs/versions only.
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.pricing-review.requested.v1",
                JsonSerializer.Serialize(new {
                    caseId, operation.Idtra, operation.CompanyId,
                    reviewRequestId = reviewRequest.Id,
                    serviceId = service.Id, service.ServiceCode,
                    reviewRequest.Reason, requestedBy = actor.Value,
                    requestedAtUtc = reviewRequest.RequestedAtUtc,
                    quoteId = operation.SourceQuoteId,
                    acceptedOptionId = operation.SourceQuoteOptionId
                })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(
                "operations.discrepancy.detected.v1",
                JsonSerializer.Serialize(new {
                    caseId, alertId = alert.Id, reviewRequestId = reviewRequest.Id,
                    severity = "YELLOW", version = operation.Version
                })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            }
            await tx.CommitAsync(ct);
            return Results.Created($"/api/operations/cases/{caseId}/services-and-reviews",
                new { serviceId = service.Id, reviewId = reviewRequest.Id,
                    alertId = alert.Id, severity = alert.Severity,
                    reviewStatus = reviewRequest.Status, duplicate = false, version = operation.Version });
        });

        return app;
    }

    // A service proposal belongs to the existing consolidated QUO review, not
    // to the legacy per-service decision flow. The accepted snapshot is untouched.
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
        if (items.Any(x => quotedIds.Contains(x.CatalogServiceId) != x.Remove) ||
            await db.CaseServiceLines.AnyAsync(x => x.CaseId == caseId && catalogIds.Contains(x.PricingServiceId) &&
                x.RequiresPricingReview, ct))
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
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        foreach (var proposal in proposals)
            await OperationsDiscrepancyDecisions.RecordServiceProposalAsync(db, proposal, stage, http.User, input.Reason.Trim(), ct);
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, commercialOnly = true })));
        try
        {
            await db.SaveChangesAsync(ct);
            await QueueCommercialChangesAsync(db, operation, actor, http, ct);
            await db.SaveChangesAsync(ct);
        }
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
    internal static async Task<bool> TryQueueExwCommercialReviewAsync(OperationsCase operation,
        OperationsPricingReviewRequest serviceReview, HttpContext http, OperationsCaseAccess access,
        OperationsDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (operation.SourceQuoteId is null || operation.SourceQuoteOptionId is null ||
            !await CanRequestDiscrepancyAsync(operation, http, access, db, ct)) return false;
        var key = "operations-quote-discrepancy:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null || !await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct)) return false;
        var comparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct);
        var review = OperationsQuoteComparison.CreateExwPickupReview(operation, snapshot, comparison,
            serviceReview.Id, serviceReview.RequestedBy, serviceReview.RequestedAtUtc, CostThreshold(configuration));
        var linked = await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.Id == serviceReview.Id &&
            x.CaseId == operation.Id && x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct);
        if (review is null) return linked;
        var queued = await QueueOperationalChangeAsync(db, operation, snapshot, review, http.User, ct);
        if (queued is null)
        {
            queued = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x => x.CaseId == operation.Id &&
                x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
                x.CommercialRevision == snapshot.CommercialRevision && x.Fingerprint == review.Fingerprint &&
                (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct);
            if (queued is null) return linked;
        }
        OperationsReviewCorrections.ConsolidatePickup(db, operation, queued, serviceReview, snapshot,
            serviceReview.RequestedBy, alreadyPublished: false);
        review = queued;
        OperationsAuditWriter.Case(db, operation.Id, null, review.RequestedBy, "operations.pricing-review.exw-routed",
            null, new { reviewId = review.Id, review.CommercialRevision, review.Fingerprint });
        return true;
    }

    // Called by the authorized case edit, before reassignment removes the actor's
    // stage access. Preserve the accepted QUO and use the ordinary discrepancy
    // command's durable business identity and lock, never a second Pricing API.
    internal static async Task TryQueueRouteCommercialReviewAsync(OperationsCase operation,
        string previousOpeningJson, string previousModality, Guid actor, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, IConfiguration configuration, CancellationToken ct, long? eventVersion = null)
    {
        if (operation.SourceQuoteId is null || operation.SourceQuoteOptionId is null ||
            !(await CanRequestDiscrepancyAsync(operation, http, access, db, ct) ||
                await access.CanEditGeneralCaseAsync(operation.Id, http.User, ct))) return;
        var key = "operations-quote-discrepancy:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null) return;

        IReadOnlyDictionary<string, string> incoterms;
        try
        {
            incoterms = await http.RequestServices.GetRequiredService<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>()
                .ResolveAsync(ct, previousOpeningJson, operation.OpeningDataJson, snapshot.SnapshotJson);
        }
        catch (global::Grpc.Core.RpcException ex) when (!ct.IsCancellationRequested)
        {
            // Route identities and literal terms are still verifiable. A Config
            // outage must not block saving the case or manufacture an Incoterm.
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OperationsCommercialReview")
                .LogWarning(ex, "Incoterm lookup unavailable for route review {CaseId}", operation.Id);
            incoterms = new Dictionary<string, string>();
        }
        var previousOperation = new OperationsCase { Id = operation.Id, ApertureType = operation.ApertureType,
            ModalityCode = previousModality, OpeningDataJson = previousOpeningJson };
        var previous = OperationsQuoteComparison.Compare(previousOperation, snapshot, incoterms: incoterms);
        var current = await CompareAuthorizedAsync(operation, snapshot, http, db, ct, incoterms);
        var review = OperationsQuoteComparison.CreateRouteEditReview(operation, snapshot, previous, current, actor,
            CostThreshold(configuration));
        if (review is null) return;
        var queued = await QueueOperationalChangeAsync(db, operation, snapshot, review, http.User, ct);
        if (queued is null) return;
        review = queued;
        OperationsAuditWriter.Case(db, operation.Id, null, actor, "operations.pricing-review.route-edit-requested",
            null, new { reviewId = review.Id, review.CommercialRevision, review.Fingerprint });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, reviewRequestId = review.Id,
                severity = OperationsQuoteComparison.RequiresFullRequotation(current, CostThreshold(configuration)) ? "RED" : "YELLOW",
                version = eventVersion ?? operation.Version + 1 })));
    }

    // Reuse the same durable quote-discrepancy queue and identity. Do not edit
    // an accepted quotation or replace an existing open request.
    internal static async Task QueueCustomerChangeReviewAsync(OperationsCase operation, Guid actor,
        string reason, HttpContext http, OperationsDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        if (operation.SourceQuoteId is null) return;
        var key = "operations-quote-discrepancy:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null)
        {
            // Legacy quote reference remains intact; no fictional snapshot or pricing request.
            OperationsAuditWriter.Case(db, operation.Id, null, actor,
                "operations.pricing-review.customer-reference-unavailable", null, new { operation.SourceQuoteId });
            return;
        }
        await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor, "APERTURAS", null, null, http.User, ct);
        OperationsQuoteComparison.Result comparison;
        try { comparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct); }
        catch (global::Grpc.Core.RpcException) when (!ct.IsCancellationRequested)
        { comparison = OperationsQuoteComparison.Compare(operation, snapshot); }
        var changes = comparison.Differences.ToArray();
        if (!changes.Any(x => x.Field is "crmAccountId" or "crmDivisionId")) return;
        var review = new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
            CommercialRevision = snapshot.CommercialRevision, Fingerprint = comparison.Fingerprint,
            DifferencesJson = JsonSerializer.Serialize(changes), Reason = "Cambio de cliente/división: " + reason,
            RequestedBy = actor
        };
        var queued = await QueueOperationalChangeAsync(db, operation, snapshot, review, http.User, ct);
        if (queued is null) return;
        review = queued;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version, reviewRequestId = review.Id, severity = "RED" })));
    }

    internal static async Task QueueCommercialChangesAsync(OperationsDbContext db, OperationsCase operation,
        Guid actor, HttpContext http, CancellationToken ct, bool costOnly = false)
    {
        if (operation.Status is "CANCELLED" or "COMPLETED" or "CLOSED" ||
            operation.SourceQuoteId is null || operation.SourceQuoteOptionId is null) return;
        var key = "operations-quote-discrepancy:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var active = await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == operation.Id &&
            x.QuoteId == operation.SourceQuoteId && x.AcceptedOptionId == operation.SourceQuoteOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct);
        if (!active && !await CanRequestDiscrepancyAsync(operation, http,
            http.RequestServices.GetRequiredService<OperationsCaseAccess>(), db, ct)) return;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null) return;
        OperationsQuoteComparison.Result comparison;
        try { comparison = await CompareAuthorizedAsync(operation, snapshot, http, db, ct); }
        catch (global::Grpc.Core.RpcException ex) when (!ct.IsCancellationRequested)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OperationsCommercialReview")
                .LogWarning(ex, "Unable to prepare commercial amendment for {CaseId}", operation.Id);
            return;
        }
        if (costOnly && !active)
            comparison = OperationsQuoteComparison.BuildResult(snapshot,
                comparison.Rows.Where(row => IsCostField(row.Field)).ToArray());
        if (!comparison.Differences.Any() || (!active &&
            !OperationsDiscrepancyDecisions.HasChangesInUnitOfWork(db, operation.Id, comparison))) return;
        var candidate = new OperationsQuoteDiscrepancyReview {
            CaseId = operation.Id, QuoteId = snapshot.QuoteId, AcceptedOptionId = snapshot.AcceptedOptionId,
            CommercialRevision = snapshot.CommercialRevision, Fingerprint = comparison.Fingerprint,
            DifferencesJson = JsonSerializer.Serialize(comparison.Differences),
            Reason = (OperationsQuoteComparison.RequiresFullRequotation(comparison) ? "Recotización integral requerida: " : "") +
                "Cambios operativos verificados en el expediente.",
            RequestedBy = actor
        };
        var updated = await QueueOperationalChangeAsync(db, operation, snapshot, candidate, http.User, ct);
        if (updated is not null)
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.discrepancy.detected.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id, reviewRequestId = updated.Id, version = operation.Version,
                    costOnly = costOnly || OperationsQuoteComparison.IsCostOnlyDifferences(updated.DifferencesJson), commercialOnly = true })));
    }

    // The existing unique index includes history. A recurring difference gets its own request identity.
    private static void AssignRecurringFingerprint(OperationsQuoteDiscrepancyReview review) =>
        review.Fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(review.Fingerprint + review.Id.ToString("N"))));

    private static async Task<OperationsQuoteDiscrepancyReview?> QueueOperationalChangeAsync(OperationsDbContext db,
        OperationsCase operation, OperationsAcceptedQuoteSnapshot snapshot, OperationsQuoteDiscrepancyReview candidate,
        System.Security.Claims.ClaimsPrincipal principal, CancellationToken ct)
    {
        var active = db.QuoteDiscrepancyReviews.Local.FirstOrDefault(x => x.CaseId == operation.Id &&
            x.QuoteId == snapshot.QuoteId && x.AcceptedOptionId == snapshot.AcceptedOptionId &&
            x.Status is "PENDING_PRICING" or "REVIEWING") ??
            await db.QuoteDiscrepancyReviews.Where(x => x.CaseId == operation.Id && x.QuoteId == snapshot.QuoteId &&
                x.AcceptedOptionId == snapshot.AcceptedOptionId && (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"))
                .OrderBy(x => x.RequestedAtUtc).FirstOrDefaultAsync(ct);
        if (active is not null)
        {
            if (active.DecisionReason?.StartsWith(OperationsReviewCorrections.Prefix, StringComparison.Ordinal) == true)
                return null;
            var previous = ReviewRows(active);
            var proposed = ReviewRows(candidate).AsEnumerable();
            if (!OperationsCaseAccess.HasScope(principal, "operations.cost.read"))
                proposed = proposed.Where(x => !IsCostField(x.Field)).Concat(previous.Where(x => IsCostField(x.Field)));
            else if (previous.Any(x => IsCostField(x.Field)))
            {
                var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
                proposed = proposed.Concat(previous.Where(x => IsCostField(x.Field) && !allocation.Includes(x.Field[5..])));
            }
            var rows = proposed.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray();
            var merged = OperationsQuoteComparison.BuildResult(snapshot, rows);
            if (merged.Fingerprint == OperationsQuoteComparison.BuildResult(snapshot,
                previous.OrderBy(x => x.Field, StringComparer.Ordinal).ToArray()).Fingerprint &&
                rows.All(row => previous.Any(old => old.Field == row.Field &&
                    JsonSerializer.Serialize(old.EquipmentWeightDraft) == JsonSerializer.Serialize(row.EquipmentWeightDraft) &&
                    JsonSerializer.Serialize(old.CargoDraft) == JsonSerializer.Serialize(row.CargoDraft)))) return null;
            candidate.Fingerprint = merged.Fingerprint;
            candidate.DifferencesJson = JsonSerializer.Serialize(rows);
        }
        var prior = await db.QuoteDiscrepancyReviews.SingleOrDefaultAsync(x =>
            x.CaseId == operation.Id && x.Fingerprint == candidate.Fingerprint, ct);
        if (active is null)
        {
            if (prior is not null) AssignRecurringFingerprint(candidate);
            active = candidate;
            db.QuoteDiscrepancyReviews.Add(active);
        }
        else
        {
            OperationsAuditWriter.Case(db, operation.Id, null, candidate.RequestedBy, "operations.pricing-review.amended",
                new { active.Id, active.AmendmentVersion, active.Fingerprint, active.DifferencesJson, active.Reason, active.Status },
                new { active.Id, amendmentVersion = active.AmendmentVersion + 1, candidate.Fingerprint, candidate.DifferencesJson });
            active.CommercialRevision = candidate.CommercialRevision;
            active.AmendmentVersion++;
            active.AmendedAtUtc = DateTimeOffset.UtcNow;
            if (prior is null || prior.Id == active.Id) active.Fingerprint = candidate.Fingerprint;
            active.DifferencesJson = candidate.DifferencesJson;
            active.Reason = candidate.Reason;
            active.Status = "PENDING_PRICING";
            active.ResolvedAtUtc = null;
            active.DecisionReason = null;
        }
        db.OutboxMessages.Add(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, active, snapshot));
        return active;
    }

    public static bool MatchesModificationQuote(Guid expectedRateId, Guid? linkedRateId, Guid? acceptedRateId) =>
        expectedRateId != Guid.Empty && linkedRateId == expectedRateId && acceptedRateId == expectedRateId;

    private static int CostThreshold(IConfiguration configuration) =>
        int.TryParse(configuration["Operations:CommercialReview:ChangedCostThreshold"], out var value) && value > 0 ? value : 6;

    private static OperationsQuoteComparison.Row[] WithSubmissionReason(OperationsQuoteComparison.Result comparison, Guid actor, string? reason) =>
        comparison.Differences.Select(row => row.Change is { Reason: null } source && source.ActorId == actor &&
            !string.IsNullOrWhiteSpace(reason) ? row with { Change = source with { Reason = reason.Trim() } } : row).ToArray();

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
        IReadOnlyDictionary<string, string>? resolvedIncoterms = null)
    {
        var proposals = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.Source == OperationsQuoteComparison.QuoteProposalSource).ToArrayAsync(ct);
        var incoterms = resolvedIncoterms ?? await http.RequestServices.GetRequiredService<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>()
            .ResolveAsync(ct, operation.OpeningDataJson, snapshot?.SnapshotJson);
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, proposals, incoterms);
        if (snapshot is not null && OperationsCaseAccess.HasScope(http.User, "operations.cost.read"))
        {
            var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, snapshot, ct);
            var checks = await allocation.Checks(db, snapshot).AsNoTracking().ToArrayAsync(ct);
            comparison = OperationsQuoteComparison.WithCostChecks(comparison, snapshot, checks);
        }
        comparison = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct);
        return await OperationsDiscrepancyDecisions.WithSourcesAsync(db, operation.Id, comparison, ct);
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
