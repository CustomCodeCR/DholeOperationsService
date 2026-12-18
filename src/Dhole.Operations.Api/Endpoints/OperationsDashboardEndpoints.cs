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

            return Results.Ok(new
            {
                teams,
                stats = new { total, manual, automatic, awaitingAssignment, inReview, approved },
                items
            });
        }).RequireAuthorization();

        return app;
    }
}
