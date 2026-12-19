using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>
/// Team-aware Aperturas overview. The server applies the same case authorization as
/// the validation queue before counting or returning any record.
/// </summary>
public static class OperationsDashboardEndpoints
{
    public static IEndpointRouteBuilder MapOperationsDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/operations/dashboard", async (
            Guid? teamId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.dashboard.view")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.case.read"))
                return Results.Forbid();

            var isAdmin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var canReview = OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.review");
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!isAdmin && company is null) return Results.Forbid();

            var activeMemberships = db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor.Value &&
                m.Team.IsActive && m.Team.CompanyId == company);
            var readAll = isAdmin || OperationsCaseAccess.HasGlobalCaseAccess(http.User) || (OperationsCaseAccess.HasScope(http.User, "operations.case.read-all") &&
                await activeMemberships.AnyAsync(m => m.RoleCode == "LOGISTICS_MANAGER" || m.RoleCode == "OPERATIONS_HEAD", ct));
            var readOrigin = OperationsCaseAccess.HasScope(http.User, "operations.origin.read-all") &&
                await activeMemberships.AnyAsync(m => m.RoleCode == "ORIGIN_SUPERVISOR" && m.Team.DepartmentCode == "COORDINACION_ORIGEN", ct);
            var teamQuery = db.Teams.AsNoTracking();
            if (!isAdmin) teamQuery = teamQuery.Where(t => t.CompanyId == company);
            if (!readAll)
                teamQuery = teamQuery.Where(t => t.IsActive && (t.Members.Any(m => m.UserId == actor.Value) ||
                    (readOrigin && t.DepartmentCode == "COORDINACION_ORIGEN")));

            var teams = await teamQuery.OrderBy(t => t.DepartmentCode).ThenBy(t => t.Name)
                .Select(t => new
                {
                    t.Id, t.Name, t.DepartmentCode, t.IsActive,
                    IsSupervisor = t.Members.Any(m => m.UserId == actor.Value && m.IsSupervisor)
                }).ToArrayAsync(ct);

            // A forged teamId must never expose another team's cases or aggregate counts.
            if (teamId.HasValue && !teams.Any(t => t.Id == teamId.Value))
                return Results.Forbid();

            var query = access.FilterVisibleCases(db.Cases.AsNoTracking().Where(c => c.Status != "CANCELLED"), http.User, company, teamId, includeDocumentation: true);

            var documentaryView = teamId.HasValue
                ? teams.Any(t => t.Id == teamId.Value && t.DepartmentCode == "DOCUMENTACION")
                : !readAll && teams.Length > 0 && teams.All(t => t.DepartmentCode == "DOCUMENTACION");

            var total = await query.CountAsync(ct);
            var manual = await query.CountAsync(c => c.ApertureType == "MANUAL", ct);
            var automatic = await query.CountAsync(c => c.ApertureType == "AUTOMATIC", ct);
            var awaitingAssignment = documentaryView
                ? await query.CountAsync(c => c.Status != "COMPLETED" && c.Status != "CANCELLED" &&
                    (!c.Stages.Any(s => s.DepartmentCode == "DOCUMENTACION") ||
                     c.Stages.Any(s => s.DepartmentCode == "DOCUMENTACION" &&
                         (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                         !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null))), ct)
                : await query.CountAsync(c =>
                    (c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA") &&
                    c.Stages.Any(s => s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" &&
                        (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null)), ct);
            var inReview = await query.CountAsync(c =>
                db.ApertureValidations.Any(v =>
                    v.CaseStage.CaseId == c.Id && v.Status == "PENDING" &&
                    v.CaseStage.Status == "PENDING_VALIDATION"), ct);
            var approved = await query.CountAsync(c =>
                db.ApertureValidations.Count(v =>
                    v.CaseStage.CaseId == c.Id && v.Status == "APPROVED") >= 1, ct);

            var rawItems = await query
                .OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                .Take(30)
                .Select(c => new
                {
                    c.Id, c.Idtra, c.ModalityCode, c.Status, c.Priority,
                    c.ApertureType, c.SourceQuoteId,
                    c.CreatedAtUtc,
                    Stages = c.Stages.Select(s => new { s.Id, s.DepartmentCode, s.Status, s.StartedAtUtc, s.TeamId }).ToArray(),
                    CanReview = canReview && c.ApertureType == "AUTOMATIC" && db.ApertureValidations.Any(v =>
                        v.CaseStage.CaseId == c.Id && v.UserId == actor.Value &&
                        v.Status == "PENDING" && v.CaseStage.Status == "PENDING_VALIDATION" &&
                        !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot)),
                    ApprovedReviews = db.ApertureValidations.Count(v =>
                        v.CaseStage.CaseId == c.Id && v.Status == "APPROVED"),
                    PendingReviews = db.ApertureValidations.Count(v =>
                        v.CaseStage.CaseId == c.Id && v.Status == "PENDING")
                }).ToArrayAsync(ct);

            var items = rawItems.Select(c =>
            {
                var currentStageId = documentaryView
                    ? c.Stages.Where(s => s.DepartmentCode == "DOCUMENTACION").Select(s => (Guid?)s.Id).SingleOrDefault()
                    : OperationsResponsibilityPolicy.Select(c.Stages.Select(s =>
                        new OperationsResponsibilityPolicy.Stage(s.Id, s.DepartmentCode, s.Status, s.StartedAtUtc)));
                var stage = c.Stages.FirstOrDefault(s => s.Id == currentStageId);
                return new { c.Id, c.Idtra, c.ModalityCode,
                    Status = documentaryView ? stage?.Status ?? "DOCUMENTATION_STAGE_MISSING" : c.Status,
                    c.Priority, c.ApertureType, c.SourceQuoteId,
                    c.CreatedAtUtc, CurrentStageId = currentStageId, TeamId = stage?.TeamId,
                    DepartmentCode = documentaryView ? "DOCUMENTACION" : stage?.DepartmentCode,
                    CanReview = !documentaryView && c.CanReview,
                    ApprovedReviews = documentaryView ? 0 : c.ApprovedReviews,
                    PendingReviews = documentaryView ? 0 : c.PendingReviews };
            }).ToArray();

            object? documentStats = null;
            if (documentaryView && OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view"))
            {
                var authorizedCaseIds = query.Select(c => c.Id);
                var docs = db.Documents.AsNoTracking().Where(d => d.AccessClass == OperationsDocumentPolicy.Operational &&
                    d.OwnerStage != null && d.OwnerStage.CaseId == d.CaseId && d.Status != "REMOVED" &&
                    (authorizedCaseIds.Contains(d.CaseId) || db.DocumentCaseLinks.Any(l => l.DocumentId == d.Id &&
                        l.Case.CompanyId == d.Case.CompanyId && authorizedCaseIds.Contains(l.CaseId))));
                var docTasks = db.CaseTasks.AsNoTracking().Where(t => authorizedCaseIds.Contains(t.CaseId) &&
                    t.RuleCode != null && t.RuleCode.StartsWith("DOC_2027_") &&
                    t.Status != "CANCELLED" && t.Status != "SKIPPED");
                var openCases = query.Where(c => c.Status != "COMPLETED" && c.Status != "CLOSED");
                var pending = docTasks.Where(t => t.Status != "COMPLETED");
                var generalCodes = new[] { "DOC_2027_DRAFT_REVIEW", "DOC_2027_RELEASE", "DOC_2027_TRACEABILITY", "DOC_2027_DIGITAL_FILE", "DOC_2027_COORDINATION", "DOC_2027_STATUS" };
                var generationCodes = new[] { "DOC_2027_SEA_DRAFT", "DOC_2027_SEA_ORIGINAL", "DOC_2027_AIR_DRAFT", "DOC_2027_ROAD_ORIGINAL" };
                var masterCodes = new[] { "SEA_WAYBILL", "EXTERNAL_ORIGINAL_MAWB" };
                var childCodes = new[] { "TELEX_RELEASE", "EXTERNAL_ORIGINAL_HBL", "EXTERNAL_ORIGINAL_HAWB" };
                var facts = await openCases.Select(c => new {
                    c.Id,
                    maritime = c.ModalityCode == "FCL" || c.ModalityCode == "LCL" ||
                        db.ItineraryLegs.Any(l => l.CaseId == c.Id && l.Status != "CANCELLED" && l.TransportCode == "MARITIME"),
                    air = c.ModalityCode == "AIR" || c.ModalityCode == "AIRCONSOL" ||
                        db.ItineraryLegs.Any(l => l.CaseId == c.Id && l.Status != "CANCELLED" && l.TransportCode == "AIR"),
                    receivedTypes = docs.Where(d => d.Status != "ANNULLED" && d.Versions.Any(v => v.RemovedAtUtc == null) && (masterCodes.Contains(d.DocumentTypeCode) || childCodes.Contains(d.DocumentTypeCode)) &&
                        (d.CaseId == c.Id || db.DocumentCaseLinks.Any(l => l.DocumentId == d.Id && l.CaseId == c.Id && l.Case.CompanyId == d.Case.CompanyId)))
                        .Select(d => d.DocumentTypeCode).ToArray(),
                    hasTasks = docTasks.Any(t => t.CaseId == c.Id),
                    hasPending = pending.Any(t => t.CaseId == c.Id),
                    hasGeneralPending = pending.Any(t => t.CaseId == c.Id && generalCodes.Contains(t.RuleCode!))
                }).ToArrayAsync(ct);
                bool MasterPending(string[] types, bool maritime, bool air) => maritime && !types.Contains("SEA_WAYBILL") || air && !types.Contains("EXTERNAL_ORIGINAL_MAWB");
                bool ChildPending(string[] types, bool maritime, bool air) => maritime && !types.Contains("TELEX_RELEASE") && !types.Contains("EXTERNAL_ORIGINAL_HBL") || air && !types.Contains("EXTERNAL_ORIGINAL_HAWB");
                documentStats = new {
                    pendingCases = facts.Count(c => !c.hasTasks || c.hasPending || MasterPending(c.receivedTypes, c.maritime, c.air) || ChildPending(c.receivedTypes, c.maritime, c.air)),
                    masterPending = facts.Count(c => MasterPending(c.receivedTypes, c.maritime, c.air)),
                    childPending = facts.Count(c => ChildPending(c.receivedTypes, c.maritime, c.air)),
                    generalPending = facts.Count(c => c.hasGeneralPending || !c.hasTasks),
                    received = await docs.CountAsync(ct),
                    pendingReview = await docs.CountAsync(d => d.Status == "PENDING_REVIEW" || d.Status == "CHANGES_REQUIRED", ct),
                    approved = await docs.CountAsync(d => d.Status == "APPROVED", ct),
                    rejected = await docs.CountAsync(d => d.Status == "REJECTED", ct),
                    pendingGeneration = await pending.CountAsync(t => generationCodes.Contains(t.RuleCode!), ct),
                    overdue = await pending.CountAsync(t => t.DueAtUtc != null && t.DueAtUtc < DateTimeOffset.UtcNow, ct),
                    completedCases = facts.Count(c => c.hasTasks && !c.hasPending && !MasterPending(c.receivedTypes, c.maritime, c.air) && !ChildPending(c.receivedTypes, c.maritime, c.air))
                };
            }

            return Results.Ok(new
            {
                teams,
                stats = new { total, manual, automatic, awaitingAssignment, inReview, approved },
                documentStats,
                items
            });
        }).RequireAuthorization();

        return app;
    }
}
