using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Independent human attestations over the same current case revision.
/// The activation gate remains closed until the destination and financial workflow is validated.</summary>
public static class OperationsClosureEndpoints
{
    public sealed record FinancialStatusRequest(long ExpectedCaseVersion, string StatusCode, string Evidence);
    public sealed record ApprovalRequest(Guid RequestId, long ExpectedCaseVersion, string Kind, string[] Checks, string Evidence);
    private sealed record Readiness(string[] Blockers, string Fingerprint);

    public static IEndpointRouteBuilder MapOperationsClosureEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        api.MapGet("/cases/{id:guid}/closure", async (Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !await SameCompany(http, access, operation, ct)) return Results.Forbid();
            var operational = await MayApprove(http, db, operation, "OPERATIONAL", ct);
            var financial = await MayApprove(http, db, operation, "FINANCIAL", ct);
            if (!operational && !financial && !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var readiness = await Evaluate(db, operation, ct);
            var approvals = await db.ClosureApprovals.AsNoTracking().Where(x => x.CaseId == id)
                .OrderByDescending(x => x.ApprovedAtCaseVersion).ToArrayAsync(ct);
            var closed = operation.Status == "COMPLETED";
            bool IsCurrent(string kind) => approvals.Any(a => a.Kind == kind &&
                (closed ? a.ApprovedAtCaseVersion >= approvals.Max(x=>x.ApprovedAtCaseVersion) - 1 :
                    a.ApprovedAtCaseVersion == operation.Version && a.Fingerprint == readiness.Fingerprint));
            var enabled = config.GetValue<bool>("OperationsClosure:Enabled");
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = id, caseVersion = operation.Version, enabled, closed,
                financialStatusCode = financial || OperationsCaseAccess.HasGlobalCaseAccess(http.User) || OperationsCaseAccess.IsSystemAdministrator(http.User) ? operation.FinancialStatusCode : null,
                canRecordFinancialStatus = financial && operation.Status != "CANCELLED",
                blockers = readiness.Blockers, operationalApproved = IsCurrent("OPERATIONAL"),
                financialApproved = IsCurrent("FINANCIAL"), canApproveOperational = enabled && operational && !closed,
                canApproveFinancial = enabled && financial && !closed });
        });
        // Finance progress is independent of the logistics case/stage lifecycle.
        // The existing finance head approval grant supplies the authorization.
        api.MapPost("/cases/{id:guid}/financial-status", async (Guid id, FinancialStatusRequest input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.ExpectedCaseVersion < 1 || string.IsNullOrWhiteSpace(input.Evidence) || input.Evidence.Length > 2000)
                return Results.BadRequest(new {code="OPERATIONS_FINANCIAL_STATUS_EVIDENCE_REQUIRED"});
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
                if(operation is null || !await SameCompany(http,access,operation,ct) ||
                    !await MayApprove(http,db,operation,"FINANCIAL",ct)) return Results.Forbid();
                if(operation.FinancialStatusCode==input.StatusCode)
                    return Results.Ok(new {caseId=id,caseVersion=operation.Version,financialStatusCode=operation.FinancialStatusCode,duplicate=true});
                if(operation.Version!=input.ExpectedCaseVersion) return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                if(!OperationsOperationalProgressPolicy.CanRecordFinance(operation.FinancialStatusCode,input.StatusCode,operation.Status))
                    return Results.Conflict(new {code="OPERATIONS_FINANCIAL_STATUS_TRANSITION_INVALID"});
                var previous=operation.FinancialStatusCode;
                operation.FinancialStatusCode=input.StatusCode;
                var stage=await db.CaseStages.AsNoTracking().FirstOrDefaultAsync(s=>s.CaseId==id && s.DepartmentCode=="FINANZAS",ct);
                OperationsAuditWriter.Case(db,id,stage?.Id,actor.Value,"operations.financial-status.changed",
                    new {state=previous},new {state=input.StatusCode,operation.Idtra,teamId=stage?.TeamId,evidence=input.Evidence.Trim(),operationVersion=operation.Version+1});
                await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,caseVersion=operation.Version,financialStatusCode=operation.FinancialStatusCode,duplicate=false});
            }
            catch(DbUpdateConcurrencyException) {return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
            catch(PostgresException e) when(e.SqlState is "40001" or "40P01") {return Results.Conflict(new {code="OPERATIONS_CLOSURE_RETRY_REQUIRED"});}
        });
        api.MapPost("/cases/{id:guid}/closure/approvals", async (Guid id, ApprovalRequest input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!config.GetValue<bool>("OperationsClosure:Enabled"))
                return Results.Conflict(new { code = "OPERATIONS_CLOSURE_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.RequestId == Guid.Empty || input.ExpectedCaseVersion < 1 ||
                !OperationsClosurePolicy.ValidAttestation(input.Kind, input.Checks, input.Evidence))
                return Results.BadRequest(new { code = "OPERATIONS_CLOSURE_ATTESTATION_INVALID" });

            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var key = "operations-closure:" + id.ToString("N");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                if (operation is null || !await SameCompany(http, access, operation, ct) ||
                    !await MayApprove(http, db, operation, input.Kind, ct)) return Results.Forbid();
                var checklist = JsonSerializer.Serialize(OperationsClosurePolicy.RequiredChecks(input.Kind));
                var replay = await db.ClosureApprovals.AsNoTracking().SingleOrDefaultAsync(x => x.RequestId == input.RequestId, ct);
                if (replay is not null)
                    return replay.CaseId == id && replay.ApprovedBy == actor.Value && replay.Kind == input.Kind &&
                        replay.ExpectedCaseVersion == input.ExpectedCaseVersion && replay.Evidence == input.Evidence.Trim()
                        ? Results.Ok(new { caseId = id, caseVersion = operation.Version, closed = operation.Status == "COMPLETED", duplicate = true })
                        : Results.Conflict(new { code = "OPERATIONS_CLOSURE_REQUEST_CONFLICT" });
                if (operation.Version != input.ExpectedCaseVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var finance = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == id && s.DepartmentCode == "FINANZAS", ct);
                if (finance is not null && finance.Status != "COMPLETED")
                {
                    var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, finance, actor.Value, null, ct);
                    if (checklistBlocked is not null) return checklistBlocked;
                }
                var readiness = await Evaluate(db, operation, ct);
                if (readiness.Blockers.Length != 0)
                    return Results.Conflict(new { code = "OPERATIONS_CLOSURE_BLOCKED", blockers = readiness.Blockers });
                var other = input.Kind == "OPERATIONAL" ? "FINANCIAL" : "OPERATIONAL";
                var prior = await db.ClosureApprovals.AsNoTracking().Where(a => a.CaseId == id && a.Kind == other)
                    .OrderByDescending(a => a.ApprovedAtCaseVersion).FirstOrDefaultAsync(ct);
                if (prior is not null && prior.ApprovedAtCaseVersion == operation.Version && prior.ApprovedBy == actor.Value)
                    return Results.Conflict(new { code = "OPERATIONS_CLOSURE_REQUIRES_DISTINCT_APPROVERS" });
                var finalize = OperationsClosurePolicy.CanFinalize(prior, input.Kind, actor.Value, operation.Version, readiness.Fingerprint);
                // A revoked leadership membership cannot authorize the final close.
                if (finalize && !await HasMembership(db, operation.CompanyId, prior!.ApprovedBy, other, ct))
                    return Results.Conflict(new { code = "OPERATIONS_CLOSURE_PREVIOUS_APPROVAL_REVOKED" });
                var now = DateTimeOffset.UtcNow;
                operation.Version++; operation.UpdatedAtUtc = now;
                var receipt = new OperationsClosureApproval { RequestId = input.RequestId, CaseId = id,
                    Kind = input.Kind, ApprovedBy = actor.Value, ExpectedCaseVersion = input.ExpectedCaseVersion,
                    ApprovedAtCaseVersion = operation.Version, ChecklistJson = checklist, Evidence = input.Evidence.Trim(),
                    Fingerprint = readiness.Fingerprint, ApprovedAtUtc = now };
                db.ClosureApprovals.Add(receipt);
                if (finalize)
                {
                    var financeStage = await db.CaseStages.SingleAsync(s => s.CaseId == id && s.DepartmentCode == "FINANZAS", ct);
                    if (financeStage.Status != "COMPLETED")
                    {
                        financeStage.Status = "COMPLETED"; financeStage.CompletedAtUtc = now; financeStage.Version++;
                    }
                    foreach (var assignment in await db.StageAssignments.Where(x => x.CaseStageId == financeStage.Id && x.ReleasedAtUtc == null).ToListAsync(ct))
                        assignment.ReleasedAtUtc = now;
                    operation.Status = "COMPLETED";
                    var previousFinancialStatus = operation.FinancialStatusCode;
                    operation.FinancialStatusCode = "FIN_SETTLED";
                    OperationsAuditWriter.Case(db,id,financeStage.Id,actor.Value,"operations.financial-status.changed",
                        new {state=previousFinancialStatus},new {state=operation.FinancialStatusCode,operation.Idtra,financeStage.TeamId,evidence="dual closure approval",operationVersion=operation.Version});
                }
                OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.closure.approved", null,
                    new { receipt.RequestId, receipt.Kind, receipt.ChecklistJson, receipt.Fingerprint, receipt.ApprovedAtCaseVersion });
                if (finalize)
                    OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.case.closed", null,
                        new { operationalAndFinancial = true, otherApproval = prior!.RequestId, approval = receipt.RequestId });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version, status = operation.Status })));
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, closed = finalize, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
            { return Results.Conflict(new { code = "OPERATIONS_CLOSURE_RETRY_REQUIRED" }); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01")
            { return Results.Conflict(new { code = "OPERATIONS_CLOSURE_RETRY_REQUIRED" }); }
        });
        return app;
    }

    private static async Task<bool> SameCompany(HttpContext http, OperationsCaseAccess access, OperationsCase operation, CancellationToken ct) =>
        OperationsCaseAccess.UserId(http.User).HasValue && OperationsCaseAccess.HasScope(http.User, "operations.case.read") &&
        (OperationsCaseAccess.IsSystemAdministrator(http.User) || await access.ResolveCompanyIdAsync(http.User, ct) == operation.CompanyId);

    private static Task<bool> HasMembership(OperationsDbContext db, Guid company, Guid actor, string kind, CancellationToken ct) =>
        db.TeamMembers.AsNoTracking().AnyAsync(m => m.UserId == actor && m.Team.IsActive && m.Team.CompanyId == company &&
            (kind == "OPERATIONAL" && m.RoleCode == OperationsTeamResponsibility.OperationsHead && m.Team.DepartmentCode != "FINANZAS" ||
             kind == "FINANCIAL" && m.RoleCode == OperationsTeamResponsibility.FinanceHead && m.Team.DepartmentCode == "FINANZAS"), ct);

    internal static async Task<bool> MayApprove(HttpContext http, OperationsDbContext db, OperationsCase operation, string kind, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        return actor.HasValue && kind is ("OPERATIONAL" or "FINANCIAL") &&
            OperationsCaseAccess.HasScope(http.User, "operations.closure." + kind.ToLowerInvariant() + ".approve") &&
            await HasMembership(db, operation.CompanyId, actor.Value, kind, ct);
    }

    private static async Task<Readiness> Evaluate(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        var id = operation.Id;
        var fullStages=await db.CaseStages.AsNoTracking().Where(x=>x.CaseId==id).OrderBy(x=>x.Id).ToArrayAsync(ct);
        var stages=fullStages.Select(x=>new {x.Id,x.DepartmentCode,x.Status,x.Version}).ToArray();
        var legs = await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == id && x.Status != "CANCELLED").OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.Version, x.DestinationKind, x.ToCountryCode, x.DestinationStageId, x.ActualDepartureAtUtc, x.ActualArrivalAtUtc, x.DestinationExecutionJson }).ToArrayAsync(ct);
        var docs = await db.Documents.AsNoTracking().Where(x => x.Status != "REMOVED" && x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.Version, x.OwnerStageId }).ToArrayAsync(ct);
        var tasks = await db.CaseTasks.AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.Version }).ToArrayAsync(ct);
        var reviews = await db.PricingReviewRequests.AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.LatestPricingVersion, x.ResolvedAtUtc }).ToArrayAsync(ct);
        var discrepancies = await db.QuoteDiscrepancyReviews.AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.LatestPricingVersion, x.AmendmentVersion, x.ResolvedAtUtc }).ToArrayAsync(ct);
        var alerts = await db.CommercialAlerts.AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.ResolvedAtUtc }).ToArrayAsync(ct);
        var links = await db.CaseQuoteLinks.AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.SnapshotVersion }).ToArrayAsync(ct);
        var costs = await db.Set<OperationsCostCheck>().AsNoTracking().Where(x => x.CaseId == id).OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.Status, x.CheckedAtUtc, x.CommercialRevision, x.QuotedAmount, x.ActualAmount }).ToArrayAsync(ct);
        var activeAssignments = await db.StageAssignments.AsNoTracking().Where(x => x.CaseStage.CaseId == id && x.ReleasedAtUtc == null)
            .OrderBy(x => x.Id).Select(x => new { x.Id, x.CaseStage.DepartmentCode, x.UserId }).ToArrayAsync(ct);
        var route = await db.RoutingExecutions.AsNoTracking().Where(x => x.CaseId == id && x.State != "PREPARED")
            .Select(x => new { x.State, x.Version }).SingleOrDefaultAsync(ct);
        var routingStages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == id)
            .OrderBy(s => s.Sequence).ThenBy(s => s.Id).Select(s => new { s.Id, s.Sequence, s.Kind, s.Version,
                Status = s.Status }).ToArrayAsync(ct);
        var dynamicComplete = route?.State == "COMPLETED" && routingStages.Any(s => s.Status == "COMPLETED") &&
            routingStages.All(s => s.Status is "COMPLETED" or "SUPERSEDED" or "SKIPPED");
        var blockers = new List<string>();
        if (operation.Status != "ACTIVE") blockers.Add("CASE_NOT_ACTIVE");
        if (stages.Any(s => s.DepartmentCode != "FINANZAS" && s.Status is not ("COMPLETED" or "SKIPPED")) ||
            (route is null ? !stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED") ||
              !OperationsTransportOwnership.TransitSatisfied(operation,fullStages) : !dynamicComplete) ||
            !stages.Any(s => s.DepartmentCode == "DOCUMENTACION" && s.Status == "COMPLETED") ||
            activeAssignments.Any(a => a.DepartmentCode != "FINANZAS"))
            blockers.Add("OPERATIONAL_STAGES_INCOMPLETE");
        var directDestinationComplete=false;
        if(legs.Length==0 && !string.IsNullOrWhiteSpace(operation.DestinationCountryCode))
        {
            var finalStage=fullStages.SingleOrDefault(s=>s.Status=="COMPLETED" && OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode)==operation.DestinationCountryCode);
            if(finalStage is not null)
            {
                var serviceEntities=await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct);
                var operationalDocs=await db.Documents.AsNoTracking().Where(d=>d.Status != "REMOVED" && d.CaseId==id && d.AccessClass==OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
                var allTasks=await db.CaseTasks.AsNoTracking().Where(t=>t.CaseId==id).ToArrayAsync(ct);
                var checks=OperationsDestinationCommonPolicy.StageChecks(operation,finalStage,[],serviceEntities,fullStages,operationalDocs,allTasks,DateTimeOffset.UtcNow);
                directDestinationComplete=OperationsTransportOwnership.TransitSatisfied(operation,fullStages) && checks.Length>0 && checks.All(c=>c.Complete);
            }
        }
        if (!dynamicComplete && !directDestinationComplete && (legs.Length == 0 || legs.Any(l => l.Status != "COMPLETED" || l.ActualDepartureAtUtc == null ||
            l.ActualArrivalAtUtc == null || l.ActualArrivalAtUtc < l.ActualDepartureAtUtc ||
            (l.DestinationKind != "NONE" && l.DestinationExecutionJson == null)) ||
            !legs.Any(l => l.DestinationKind == "FINAL" && l.ToCountryCode == operation.DestinationCountryCode &&
                stages.Any(s => s.Id == l.DestinationStageId && s.Status == "COMPLETED" &&
                    s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(l.ToCountryCode)))))
            blockers.Add("DESTINATION_OR_ITINERARY_INCOMPLETE");
        if (docs.Length == 0 || docs.Any(d => d.Status != "APPROVED" || d.OwnerStageId == null))
            blockers.Add("DOCUMENTATION_INCOMPLETE");
        if (tasks.Any(t => t.Status is not ("COMPLETED" or "SKIPPED" or "CANCELLED"))) blockers.Add("TASKS_INCOMPLETE");
        var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation, new(AllCosts: true), ct, closing: true);
        if (commercial == OperationsTransitCommercialGate.CommercialPending ||
            reviews.Any(r => r.ResolvedAtUtc == null || r.Status is "PENDING_PRICING" or "REVIEWING" or "REJECTED") ||
            discrepancies.Any(r => r.Status is "PENDING_PRICING" or "REVIEWING" or "REJECTED") ||
            alerts.Any(a => a.ResolvedAtUtc == null) || links.Any(l => l.Status == "PENDING_LINK"))
            blockers.Add("COMMERCIAL_REVIEW_INCOMPLETE");
        if (commercial is OperationsTransitCommercialGate.CostsPending or OperationsTransitCommercialGate.CostAssignmentRequired)
            blockers.Add(commercial);
        if (!stages.Any(s => s.DepartmentCode == "FINANZAS" && s.Status is ("READY" or "IN_PROGRESS" or "COMPLETED")))
            blockers.Add("FINANCIAL_STAGE_NOT_READY");
        // The fingerprint never leaves the API except in an internal audit receipt.
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { stages, legs, docs, tasks, reviews, discrepancies, alerts, links, costs, activeAssignments, route, routingStages }))));
        return new(blockers.ToArray(), fingerprint);
    }
}
