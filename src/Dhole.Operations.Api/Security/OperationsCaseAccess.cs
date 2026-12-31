using System.Security.Claims;
using Dhole.Operations.Persistence;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Security;

/// <summary>Every REST and SignalR read passes through the same case authorization predicate.</summary>
public sealed class OperationsCaseAccess(OperationsDbContext db)
{
    public static Guid? UserId(ClaimsPrincipal user)
    {
        var value = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value;
        return Guid.TryParse(value, out var id) ? id : null;
    }

    public static Guid? CompanyId(ClaimsPrincipal user)
    {
        var value = user.FindFirst("company_id")?.Value ?? user.FindFirst("companyId")?.Value
            ?? user.FindFirst("tenant_id")?.Value;
        return Guid.TryParse(value, out var id) ? id : null;
    }

    public static bool IsSystemAdministrator(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        (user.IsInRole("SuperAdmin") || user.IsInRole("SuperUsuario") ||
         user.IsInRole("SuperUser") ||
         user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
             .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
             .Any(role => role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
                          role.Equals("SuperUsuario", StringComparison.OrdinalIgnoreCase) ||
                          role.Equals("SuperUser", StringComparison.OrdinalIgnoreCase)));

    public static bool HasScope(ClaimsPrincipal user, string scope) =>
        user.Identity?.IsAuthenticated == true &&
        (IsSystemAdministrator(user) || HasGrantedScope(user, scope));

    internal static bool CanViewQuoteFinancialDetail(ClaimsPrincipal user) =>
        HasScope(user, "operations.case.read") &&
        (HasScope(user, "dhole.operations.quotes.view-financial-detail") ||
            (HasScope(user, "dhole.operations.costs.view") &&
             HasScope(user, "operations.cost.read") &&
             HasScope(user, "operations.finance.manage")));

    private static bool HasGrantedScope(ClaimsPrincipal user, string scope) =>
        user.Claims.Where(x => x.Type is "scope" or "scp" or "scopes")
            .SelectMany(x => x.Value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))
            .Contains(scope, StringComparer.OrdinalIgnoreCase);

    // This is deliberately NOT an administrator alias. Require both the signed
    // business role and its explicit grant; a regular team supervisor cannot elevate.
    public static bool HasGlobalCaseAccess(ClaimsPrincipal user) =>
        HasScope(user, "operations.case.edit-all") &&
        user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
            .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(role => role is "Jefe Operaciones" or "Jefe de Operaciones" or "Supervisor Operaciones" or "Supervisor Operativo");

    // Protected Origin data is distinct from broad case/team editing. A signed
    // supervisor or manager role must not inherit correction authority.
    public static bool HasTransferredOriginCorrectionRole(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
            .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(role => role.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase) ||
                         role is "Jefe Operaciones" or "Jefe de Operaciones");

    public static bool CanCancelCase(ClaimsPrincipal user) =>
        UserId(user).HasValue && HasScope(user, "operations.cases.cancel") && HasOperationsCaseManagementRole(user);

    public static bool CanManageUrgency(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && UserId(user).HasValue &&
        (IsSystemAdministrator(user) || user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
            .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(role => role.Equals("Jefe Operaciones", StringComparison.OrdinalIgnoreCase) ||
                         role.Equals("Supervisor Operaciones", StringComparison.OrdinalIgnoreCase))) &&
        !user.Claims.Any(c => c.Type is "impersonator_id" or "impersonator_user_id" or "impersonation");

    public static bool MatchesUrgencyCompany(ClaimsPrincipal user, Guid caseCompanyId) =>
        CompanyId(user) is not { } company || company == Guid.Empty || company == caseCompanyId;

    private static bool HasOperationsCaseManagementRole(ClaimsPrincipal user) =>
        IsSystemAdministrator(user) || user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
            .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(role => role is "Jefe Operaciones" or "Jefe de Operaciones" or "Supervisor Operaciones" or "Supervisor Operativo");

    public static bool IsPricingActor(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true &&
        (IsSystemAdministrator(user) || user.IsInRole("Pricing") ||
         user.Claims.Where(c => c.Type is ClaimTypes.Role or "role" or "roles")
             .SelectMany(c => c.Value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
             .Any(role => role.Equals("Pricing", StringComparison.OrdinalIgnoreCase)));

    public static bool CanLinkQuote(ClaimsPrincipal user) =>
        IsPricingActor(user) && HasScope(user, "operations.pricing.quote.link") &&
        HasScope(user, "pricing.idtra.link");

    // Legacy team management retains its original permissions.
    public static bool HasTeamPermission(ClaimsPrincipal user, string scope) =>
        HasScope(user, scope) || HasScope(user, "operations.team.manage");

    /// <summary>
    /// Auth currently issues internal-user JWTs without a company identifier.
    /// Accept such a context only when the Operations database has precisely one
    /// company; never turn a missing company claim into multi-tenant access.
    /// </summary>
    public async Task<Guid?> ResolveCompanyIdAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var claimed = CompanyId(user);
        if (claimed.HasValue && claimed.Value != Guid.Empty) return claimed;
        var known = await db.Teams.AsNoTracking().Select(x => x.CompanyId)
            .Union(db.Cases.AsNoTracking().Select(x => x.CompanyId))
            .Distinct().Take(2).ToArrayAsync(ct);
        return OperationsCompanyBootstrapSelector.ResolveExisting(claimed, known);
    }

    // One SQL predicate for list, counts, direct REST reads and SignalR joins.
    // An ordinary member needs BOTH the current team membership and a personal
    // assignment. Only a supervisor of that same team can see its other cases.
    public IQueryable<OperationsCase> FilterVisibleCases(IQueryable<OperationsCase> query,
        ClaimsPrincipal user, Guid? company, Guid? teamId = null, string? department = null, bool includeDocumentation = false)
    {
        var actor = UserId(user);
        if (actor is null || !HasScope(user, "operations.case.read"))
            return query.Where(c => false);
        var admin = IsSystemAdministrator(user);
        if (!admin)
        {
            if (company is null) return query.Where(c => false);
            query = query.Where(c => c.CompanyId == company.Value);
        }
        if (!admin && (HasScope(user, "operations.case.read-all") || HasGlobalCaseAccess(user)))
        {
            // Team/department parameters are optional search filters, not ACLs.
            // An explicit global read grant does not confer operational leadership or write access.
            // Company filtering above remains mandatory for every non-admin reader.
            if (teamId is null && department is null) return query;
            return query.Where(c =>
                db.RoutingExecutionStages.Any(s=>s.CaseId==c.Id && s.Status!="SUPERSEDED" &&
                    (!teamId.HasValue || s.TeamId==teamId) && (department==null || s.DepartmentCode==department)) ||
                db.CaseStages.Any(s => s.CaseId == c.Id && (!teamId.HasValue || s.TeamId == teamId) &&
                    (department == null || s.DepartmentCode == department)) ||
                (department == null && db.CaseTeamAssociations.Any(a => a.CaseId == c.Id &&
                    a.ReleasedAtUtc == null && a.TeamId == teamId)));
        }
        if (admin && teamId is null && department is null) return query;
        var allScope = !admin && HasScope(user, "operations.case.read-all");
        var originScope = !admin && HasScope(user, "operations.origin.read-all");
        // Scope claims alone are insufficient: active role membership and company
        // must still match in SQL, including during token refresh/revocation.
        var documentScope = includeDocumentation && HasScope(user, "operations.document.manage") &&
            (department == null || department == "DOCUMENTACION");
        return query.Where(c =>
            db.RoutingExecutionStages.Any(s=>s.CaseId==c.Id && ((s.Status=="READY" || s.Status=="IN_PROGRESS") && c.Status!="CANCELLED" && c.Status!="COMPLETED" ||
                    s.Status=="COMPLETED" || c.Status=="CANCELLED" && s.Status=="READY" ||
                    s.Status=="PENDING" && c.Status!="CANCELLED" && c.Status!="COMPLETED" &&
                    db.RoutingExecutions.Any(r => r.CaseId == c.Id && r.State == "ACTIVE")) &&
                (!teamId.HasValue || s.TeamId==teamId) && (department==null || s.DepartmentCode==department) &&
                (admin || db.TeamMembers.Any(m=>m.TeamId==s.TeamId && m.UserId==actor.Value && m.Team.IsActive &&
                    m.Team.CompanyId==c.CompanyId && (m.IsSupervisor || s.AssigneeId==actor.Value || s.Kind==OperationsDynamicRoutingPlan.Transversal)))) ||
            (c.Status == "CANCELLED" && db.CaseStages.Any(s => s.CaseId == c.Id &&
                (!teamId.HasValue || s.TeamId == teamId) && (department == null || s.DepartmentCode == department) &&
                s.TeamId.HasValue && db.TeamMembers.Any(m => m.UserId == actor.Value && m.TeamId == s.TeamId &&
                    m.Team.IsActive && m.Team.CompanyId == c.CompanyId &&
                    (m.IsSupervisor || db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.UserId == actor.Value && a.TeamId == m.TeamId) ||
                     db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.UserId == actor.Value && v.TeamId == m.TeamId))))) ||
            (department == null && c.Status != "CANCELLED" && c.Status != "COMPLETED" &&
                db.CaseTeamAssociations.Any(a => a.CaseId == c.Id && a.ReleasedAtUtc == null &&
                    a.Team.IsActive && a.Team.CompanyId == c.CompanyId && (!teamId.HasValue || a.TeamId == teamId) &&
                    (admin || allScope && db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                        m.Team.CompanyId == c.CompanyId && (m.RoleCode == OperationsTeamResponsibility.LogisticsManager ||
                        m.RoleCode == OperationsTeamResponsibility.OperationsHead)) ||
                    db.TeamMembers.Any(m => m.TeamId == a.TeamId && m.UserId == actor.Value &&
                        (m.IsSupervisor || a.UserId == actor.Value))))) ||
            (documentScope && (admin
                ? db.Teams.Any(t => t.CompanyId == c.CompanyId && t.IsActive && t.DepartmentCode == "DOCUMENTACION" &&
                    (!teamId.HasValue || t.Id == teamId))
                : db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                    m.Team.CompanyId == c.CompanyId && m.Team.DepartmentCode == "DOCUMENTACION" &&
                    (!teamId.HasValue || m.TeamId == teamId)))) ||
            (allScope && db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                m.Team.CompanyId == c.CompanyId &&
                (m.RoleCode == OperationsTeamResponsibility.LogisticsManager || m.RoleCode == OperationsTeamResponsibility.OperationsHead)) &&
                ((!teamId.HasValue && department == null) || db.CaseStages.Any(s => s.CaseId == c.Id &&
                    (!teamId.HasValue || s.TeamId == teamId) && (department == null || s.DepartmentCode == department)))) ||
            (c.Status != "CANCELLED" && c.Status != "COMPLETED" &&
            db.CaseStages.Any(s => s.CaseId == c.Id && (admin || s.DepartmentCode != "DOCUMENTACION") && s.Status != "COMPLETED" && s.Status != "SKIPPED" &&
                (!teamId.HasValue || s.TeamId == teamId) &&
                (department == null || s.DepartmentCode == department) &&
                (admin || (originScope && s.DepartmentCode == "COORDINACION_ORIGEN" &&
                    db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                        m.Team.CompanyId == c.CompanyId && m.Team.DepartmentCode == "COORDINACION_ORIGEN" &&
                        m.RoleCode == OperationsTeamResponsibility.OriginSupervisor)) || (s.TeamId.HasValue &&
                    db.TeamMembers.Any(m => m.TeamId == s.TeamId.Value &&
                        m.UserId == actor.Value && m.Team.IsActive &&
                        (m.IsSupervisor ||
                         ((s.DepartmentCode != "APERTURAS" || c.ApertureType != "AUTOMATIC") &&
                          db.StageAssignments.Any(a => a.CaseStageId == s.Id &&
                             a.TeamId == m.TeamId && a.UserId == actor.Value && a.ReleasedAtUtc == null)) ||
                         (s.DepartmentCode == "APERTURAS" &&
                          db.ApertureValidations.Any(v => v.CaseStageId == s.Id &&
                             v.TeamId == m.TeamId && v.UserId == actor.Value &&
                             ((s.Status == "PENDING_VALIDATION" && v.Status == "PENDING" &&
                               !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot)) ||
                              (s.Status == "CHANGES_REQUIRED" && v.Status == "REJECTED")))))))))));
    }

    public async Task<bool> CanReadAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var company = IsSystemAdministrator(user) ? null : await ResolveCompanyIdAsync(user, ct);
        return await FilterVisibleCases(db.Cases.AsNoTracking().Where(c => c.Id == caseId),
            user, company).AnyAsync(ct);
    }

    /// <summary>
    /// Core case navigation is part of an explicit global read grant. This is not
    /// a general scope alias: department, finance, documents and writes retain
    /// their own checks. Every path still verifies the company/resource ACL.
    /// </summary>
    public async Task<bool> CanReadCaseNavigationAsync(Guid caseId, ClaimsPrincipal user,
        string endpointScope, CancellationToken ct)
    {
        if (endpointScope is not ("dhole.operations.cases.view-detail" or
            "dhole.operations.cases.view-tabs" or "dhole.operations.cases.view-tabs-v2" or
            "dhole.operations.cases.view-workspace")) return false;
        if (HasScope(user, endpointScope))
            return await CanReadDocumentAsync(caseId, user, ct);
        return HasScope(user, "operations.case.read") &&
            HasScope(user, "operations.case.read-all") &&
            await CanReadAsync(caseId, user, ct);
    }

    /// <summary>General case edits require an explicit write grant and real operational responsibility.
    /// Supporting-team visibility alone does not authorize changing a case or its departments.</summary>
    public async Task<bool> CanEditGeneralCaseAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !(HasScope(user, "operations.case.edit-general") || HasScope(user, "operations.case.update")) ||
            !await CanReadAsync(caseId, user, ct)) return false;
        var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (operation is null || operation.Status is ("CANCELLED" or "COMPLETED")) return false;
        if (IsSystemAdministrator(user)) return true;
        if (await IsCaseLeadershipAsync(caseId, user, ct)) return true;
        var activeStageIds = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            (s.Status == "READY" || s.Status == "IN_PROGRESS"))
            .Select(s => s.Id).ToArrayAsync(ct);
        foreach (var stageId in activeStageIds)
            if (await CanEditAssignedStageAsync(stageId, user, ct)) return true;
        return false;
    }

    public async Task<bool> IsCaseLeadershipAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !await CanReadAsync(caseId, user, ct)) return false;
        if (IsSystemAdministrator(user) || HasGlobalCaseAccess(user)) return true;
        return HasScope(user, "operations.case.read-all") && await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId &&
            db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == c.CompanyId &&
                (m.RoleCode == OperationsTeamResponsibility.LogisticsManager || m.RoleCode == OperationsTeamResponsibility.OperationsHead)), ct);
    }

    public async Task<bool> CanManageCaseTeamsAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
        => HasScope(user, "operations.assignment.manage") && await CanEditGeneralCaseAsync(caseId, user, ct);

    // Documentary access is deliberately opt-in: never use it for cost, commercial
    // or stage-specific operational endpoints.
    public async Task<bool> CanReadDocumentAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var company = IsSystemAdministrator(user) ? null : await ResolveCompanyIdAsync(user, ct);
        return await FilterVisibleCases(db.Cases.AsNoTracking().Where(c => c.Id == caseId),
            user, company, includeDocumentation: true).AnyAsync(ct);
    }

    public async Task<bool> IsDocumentationMemberAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (!actor.HasValue || !HasScope(user, "operations.document.manage") ||
            !HasScope(user, "operations.case.read")) return false;
        var company = await ResolveCompanyIdAsync(user, ct);
        if (!company.HasValue) return false;
        if (HasGlobalCaseAccess(user))
            return await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId && c.CompanyId == company, ct);
        return await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId && c.CompanyId == company &&
            db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                m.Team.CompanyId == c.CompanyId && m.Team.DepartmentCode == "DOCUMENTACION"), ct);
    }

    public async Task<bool> CanWorkDocumentationAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
        => (IsSystemAdministrator(user) || await IsDocumentationMemberAsync(caseId, user, ct)) &&
            await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId && c.Status != "CANCELLED" && c.Status != "COMPLETED", ct);

    /// <summary>Exact resource ACL for stage-private data. Case list/read-all is not a stage grant.
    /// Completed stages remain readable by their actual team/assignee; no new write permission.</summary>
    public async Task<bool> CanReadStageInstanceAsync(Guid caseId, Guid stageId, ClaimsPrincipal user, CancellationToken ct)
    {
        var routing = await db.RoutingExecutionStages.AsNoTracking()
            .SingleOrDefaultAsync(s => s.CaseId == caseId && s.Id == stageId, ct);
        if (routing is not null) return await CanAccessRoutingStageAsync(routing, user, false, ct);
        var company = IsSystemAdministrator(user) ? null : await ResolveCompanyIdAsync(user, ct);
        return await FilterReadableStageInstances(user, company).AnyAsync(s => s.CaseId == caseId && s.Id == stageId, ct);
    }

    internal async Task<bool> CanAccessRoutingStageAsync(OperationsRoutingExecutionStage stage,
        ClaimsPrincipal user, bool write, CancellationToken ct, bool navigationOnly = false)
    {
        var actor = UserId(user);
        if (actor is null || stage.Status == "SUPERSEDED") return false;
        var country = OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode);
        var prefix = stage.DepartmentCode switch
        {
            "COORDINACION_ORIGEN" => "operations.origin.",
            "TRANSITO" => "operations.transit.",
            _ => "operations.destination."
        };
        if (!HasScope(user, prefix + (write ? "update" : "read")) ||
            (prefix == "operations.destination." && (country is null ||
                !HasScope(user, "operations.destination.all") &&
                !HasScope(user, "operations.destination." + country.ToLowerInvariant())))) return false;
        if (write && (stage.Status is not ("READY" or "IN_PROGRESS") ||
            !await db.Cases.AnyAsync(c => c.Id == stage.CaseId && c.Status != "COMPLETED" && c.Status != "CANCELLED" && c.Status != "CLOSED", ct)))
            return false;
        if (!await CanReadAsync(stage.CaseId, user, ct)) return false;
        if (await IsCaseLeadershipAsync(stage.CaseId, user, ct)) return true;
        return await db.TeamMembers.AnyAsync(m => m.TeamId == stage.TeamId &&
            m.UserId == actor && m.Team.IsActive && db.Cases.Any(c => c.Id == stage.CaseId && c.CompanyId == m.Team.CompanyId) &&
            (m.IsSupervisor && (!write || m.IsAvailable) ||
             !write && stage.Status == "PENDING" && (navigationOnly || stage.Kind == OperationsDynamicRoutingPlan.Transversal) &&
             db.RoutingExecutions.Any(r => r.CaseId == stage.CaseId && r.State == "ACTIVE") ||
             stage.Status != "PENDING" && stage.AssigneeId == actor), ct);
    }

    internal IQueryable<OperationsCaseStage> FilterReadableStageInstances(ClaimsPrincipal user, Guid? company)
    {
        var actor = UserId(user);
        var stages = db.CaseStages.AsNoTracking();
        if (!actor.HasValue || !HasScope(user, "operations.case.read")) return stages.Where(s => false);

        var visibleCases = FilterVisibleCases(db.Cases, user, company);
        var documentCases = FilterVisibleCases(db.Cases, user, company, includeDocumentation: true);
        stages = stages.Where(s => s.Status != "SKIPPED" && (s.DepartmentCode == "DOCUMENTACION"
            ? documentCases.Any(c => c.Id == s.CaseId)
            : visibleCases.Any(c => c.Id == s.CaseId)));
        if (IsSystemAdministrator(user)) return stages;

        var global = HasGlobalCaseAccess(user);
        var readAll = HasScope(user, "operations.case.read-all");
        var originReadAll = HasScope(user, "operations.origin.read-all");
        var documentManage = HasScope(user, "operations.document.manage");
        var memberships = db.TeamMembers.Where(m => m.UserId == actor.Value && m.Team.IsActive);
        return stages.Where(s =>
            ((global || (readAll && memberships.Any(m => m.Team.CompanyId == s.Case.CompanyId &&
                (m.RoleCode == OperationsTeamResponsibility.LogisticsManager ||
                 m.RoleCode == OperationsTeamResponsibility.OperationsHead)))) && visibleCases.Any(c => c.Id == s.CaseId)) ||
            (s.TeamId != null && (
                (s.DepartmentCode == "COORDINACION_ORIGEN" && originReadAll &&
                    memberships.Any(m => m.Team.CompanyId == s.Case.CompanyId && m.Team.DepartmentCode == "COORDINACION_ORIGEN" &&
                        m.RoleCode == OperationsTeamResponsibility.OriginSupervisor)) ||
                memberships.Any(m => m.TeamId == s.TeamId && m.Team.CompanyId == s.Case.CompanyId &&
                    (m.IsSupervisor ||
                     (s.DepartmentCode == "DOCUMENTACION" && documentManage &&
                        (global || memberships.Any(d => d.Team.CompanyId == s.Case.CompanyId && d.Team.DepartmentCode == "DOCUMENTACION"))) ||
                     (s.DepartmentCode == "APERTURAS" && db.ApertureValidations.Any(v =>
                        v.CaseStageId == s.Id && v.TeamId == s.TeamId && v.UserId == actor.Value)) ||
                     db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.TeamId == s.TeamId &&
                        a.UserId == actor.Value && (s.Status == "COMPLETED" || s.Status == "CANCELLED" || a.ReleasedAtUtc == null)))))));
    }

    /// <summary>Tracking history is readable after the responsible stage completes.
    /// This never grants case-wide access, changes assignment, or authorizes a write.</summary>
    public async Task<bool> CanReadTrackingStageAsync(Guid caseId, string department, ClaimsPrincipal user, CancellationToken ct)
    {
        if ((department is not ("COORDINACION_ORIGEN" or "TRANSITO") &&
                OperationsItineraryPolicy.DestinationCountry(department) is null) ||
            !await CanReadAsync(caseId, user, ct)) return false;
        var actor = UserId(user);
        if (actor is null) return false;
        var admin = IsSystemAdministrator(user);
        var cases = db.Cases.AsNoTracking().Where(c => c.Id == caseId);
        var stages = db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            s.DepartmentCode == department && s.Status != "SKIPPED");
        if (!await stages.AnyAsync(ct)) return false;
        if (admin || await IsCaseLeadershipAsync(caseId, user, ct)) return true;
        // Visibility of the case list never grants access to another stage's tracking.
        if (department == "COORDINACION_ORIGEN" && HasScope(user, "operations.origin.read-all") &&
            await cases.AnyAsync(c => db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                m.Team.CompanyId == c.CompanyId && m.Team.DepartmentCode == department &&
                m.RoleCode == OperationsTeamResponsibility.OriginSupervisor), ct)) return true;

        // Current assignment for active stages; historical responsibility for completed stages.
        return await stages.AnyAsync(s => (s.Status == "COMPLETED" || s.Status == "READY" || s.Status == "IN_PROGRESS") && s.TeamId.HasValue &&
            db.TeamMembers.Any(m => m.TeamId == s.TeamId.Value && m.UserId == actor.Value &&
                m.Team.IsActive && m.Team.CompanyId == s.Case.CompanyId &&
                (m.Team.DepartmentCode == s.DepartmentCode ||
                    (m.Team.DepartmentCode == "COORDINACION_ORIGEN" && m.Team.Name == OperationsOriginRouting.CentralAmericaTeam &&
                     (s.DepartmentCode == "DESTINO_GT" || s.DepartmentCode == "DESTINO_SV" ||
                      s.DepartmentCode == "DESTINO_HN" || s.DepartmentCode == "DESTINO_NI" ||
                      s.DepartmentCode == "DESTINO_BZ" || s.DepartmentCode == "DESTINO_CO" ||
                      s.DepartmentCode == "DESTINO_CW" || s.DepartmentCode == "COSTA_RICA" ||
                      s.DepartmentCode == "DESTINO_CR" || s.DepartmentCode == "TRANSITO" &&
                      (s.Case.ModalityCode == "FTL" || s.Case.ModalityCode == "LTL") &&
                     s.Case.OriginCountryCode != s.Case.DestinationCountryCode &&
                     (s.Case.OriginCountryCode == "CR" || s.Case.OriginCountryCode == "GT" || s.Case.OriginCountryCode == "HN" ||
                      s.Case.OriginCountryCode == "SV" || s.Case.OriginCountryCode == "NI" || s.Case.OriginCountryCode == "BZ") &&
                     (s.Case.DestinationCountryCode == "CR" || s.Case.DestinationCountryCode == "GT" || s.Case.DestinationCountryCode == "HN" ||
                      s.Case.DestinationCountryCode == "SV" || s.Case.DestinationCountryCode == "NI" || s.Case.DestinationCountryCode == "BZ") &&
                     !db.ItineraryLegs.Any(l => l.CaseId == s.CaseId && l.Status != "CANCELLED" &&
                        (l.FromCountryCode == "PA" || l.ToCountryCode == "PA" || l.TransportCode != "ROAD"))))) &&
                (m.IsSupervisor || db.StageAssignments.Any(a => a.CaseStageId == s.Id &&
                    a.TeamId == m.TeamId && a.UserId == actor.Value &&
                    (s.Status == "COMPLETED" || a.ReleasedAtUtc == null)))), ct);
    }

    /// <summary>Case-wide cost reconciliation is a leadership responsibility, not a stage assignment.
    /// Keep tenant, active membership, explicit action scope and open-case checks.</summary>
    public async Task<bool> CanValidateAllCostsAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !HasScope(user, "operations.cost.read") ||
            !HasScope(user, "operations.cost.validate") || !await CanReadAsync(caseId, user, ct))
            return false;
        var admin = IsSystemAdministrator(user);
        return await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId &&
            c.Status != "CANCELLED" && c.Status != "COMPLETED" &&
            (admin || db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive &&
                m.Team.CompanyId == c.CompanyId &&
                (m.RoleCode == OperationsTeamResponsibility.LogisticsManager ||
                 m.RoleCode == OperationsTeamResponsibility.OperationsHead))), ct);
    }

    /// <summary>Checks the current stage/team and membership in one SQL query.
    /// An old assignment alone never grants edit access. Callers must separately
    /// enforce the action scope and permitted workflow status.</summary>
    public async Task<bool> CanConfirmOriginDepartureAsync(Guid stageId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !HasScope(user, "operations.origin.departure.confirm")) return false;
        if (await CanEditAssignedStageAsync(stageId, user, ct))
            return await db.StageInstances.AsNoTracking().AnyAsync(s => s.Id == stageId &&
                s.DepartmentCode == "COORDINACION_ORIGEN" && (s.Status == "READY" || s.Status == "IN_PROGRESS"), ct);
        // Only explicit, active company-wide leadership memberships qualify. This grants
        // departure confirmation, not general edits or cross-company access.
        var company = await ResolveCompanyIdAsync(user, ct);
        if (company is null) return false;
        var visible = FilterVisibleCases(db.Cases.AsNoTracking(), user, company, department: "COORDINACION_ORIGEN");
        return await db.CaseStages.AsNoTracking().AnyAsync(s => s.Id == stageId &&
            s.DepartmentCode == "COORDINACION_ORIGEN" && (s.Status == "READY" || s.Status == "IN_PROGRESS") &&
            visible.Any(c => c.Id == s.CaseId && c.Status != "COMPLETED" && c.Status != "CANCELLED") &&
            db.TeamMembers.Any(m => m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == company.Value &&
                (m.RoleCode == OperationsTeamResponsibility.OperationsHead || m.RoleCode == OperationsTeamResponsibility.LogisticsManager ||
                 (m.RoleCode == OperationsTeamResponsibility.OriginSupervisor && m.Team.DepartmentCode == "COORDINACION_ORIGEN"))), ct);
    }

    public Task<bool> CanEditAssignedStageAsync(Guid stageId, ClaimsPrincipal user, CancellationToken ct) =>
        CanActOnAssignedStageAsync(stageId, user, false, ct);

    internal Task<bool> CanPlanAssignedStageAsync(Guid stageId, ClaimsPrincipal user, CancellationToken ct) =>
        CanActOnAssignedStageAsync(stageId, user, true, ct);

    private async Task<bool> CanActOnAssignedStageAsync(Guid stageId, ClaimsPrincipal user, bool planning, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !HasScope(user, "operations.case.read")) return false;
        var routing = await db.RoutingExecutionStages.AsNoTracking().SingleOrDefaultAsync(s => s.Id == stageId, ct);
        if (routing is not null) return await CanAccessRoutingStageAsync(routing, user, true, ct);
        var admin = IsSystemAdministrator(user);
        var company = admin ? null : await ResolveCompanyIdAsync(user, ct);
        if (!admin && company is null) return false;

        var visible = FilterVisibleCases(db.Cases.AsNoTracking(), user, company);
        var mayReviewAperture = HasScope(user, "operations.aperture.validation.review");
        var global = HasGlobalCaseAccess(user);
        return await db.CaseStages.AsNoTracking().AnyAsync(s =>
            s.Id == stageId && (s.Status == "READY" || s.Status == "IN_PROGRESS" ||
                s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED" ||
                planning && (s.Status == "PENDING" || s.Status == "WAITING_ARRIVAL")) &&
            (s.DepartmentCode == "APERTURAS" || s.DepartmentCode == "DOCUMENTACION" || s.DepartmentCode == "FINANZAS" ||
                !db.RoutingExecutions.Any(r => r.CaseId == s.CaseId && r.State != "PREPARED")) &&
            visible.Any(c => c.Id == s.CaseId && c.Status != "CANCELLED" && c.Status != "COMPLETED") &&
            (admin || global || (s.TeamId.HasValue && db.TeamMembers.Any(m =>
                m.TeamId == s.TeamId.Value && m.UserId == actor.Value &&
                m.Team.IsActive && m.Team.CompanyId == s.Case.CompanyId &&
                (m.Team.DepartmentCode == s.DepartmentCode ||
                    (m.Team.DepartmentCode == "COORDINACION_ORIGEN" && m.Team.Name == OperationsOriginRouting.CentralAmericaTeam &&
                     (s.DepartmentCode == "DESTINO_GT" || s.DepartmentCode == "DESTINO_SV" ||
                      s.DepartmentCode == "DESTINO_HN" || s.DepartmentCode == "DESTINO_NI" ||
                      s.DepartmentCode == "DESTINO_BZ" || s.DepartmentCode == "DESTINO_CO" ||
                      s.DepartmentCode == "DESTINO_CW" || s.DepartmentCode == "COSTA_RICA" ||
                      s.DepartmentCode == "DESTINO_CR" || s.DepartmentCode == "TRANSITO" &&
                      (s.Case.ModalityCode == "FTL" || s.Case.ModalityCode == "LTL") &&
                     s.Case.OriginCountryCode != s.Case.DestinationCountryCode &&
                     (s.Case.OriginCountryCode == "CR" || s.Case.OriginCountryCode == "GT" || s.Case.OriginCountryCode == "HN" ||
                      s.Case.OriginCountryCode == "SV" || s.Case.OriginCountryCode == "NI" || s.Case.OriginCountryCode == "BZ") &&
                     (s.Case.DestinationCountryCode == "CR" || s.Case.DestinationCountryCode == "GT" || s.Case.DestinationCountryCode == "HN" ||
                      s.Case.DestinationCountryCode == "SV" || s.Case.DestinationCountryCode == "NI" || s.Case.DestinationCountryCode == "BZ") &&
                     !db.ItineraryLegs.Any(l => l.CaseId == s.CaseId && l.Status != "CANCELLED" &&
                        (l.FromCountryCode == "PA" || l.ToCountryCode == "PA" || l.TransportCode != "ROAD"))))) &&
                ((m.IsSupervisor && m.IsAvailable) || db.StageAssignments.Any(a =>
                    a.CaseStageId == s.Id && a.TeamId == m.TeamId &&
                    a.UserId == actor.Value && a.ReleasedAtUtc == null) ||
                  (mayReviewAperture && s.DepartmentCode == "APERTURAS" &&
                   s.Case.Status == "PENDING_VALIDATION" &&
                   s.Status == "PENDING_VALIDATION" &&
                   db.ApertureValidations.Any(v => v.CaseStageId == s.Id && v.TeamId == m.TeamId &&
                       v.UserId == actor.Value && v.Status == "PENDING" &&
                       !db.ApertureValidations.Any(previous => previous.CaseStageId == s.Id &&
                           previous.Status == "PENDING" && previous.Slot < v.Slot))))))), ct);
    }

    // Legacy notes have no owner team column; they belong exclusively to Origin.
    // A personal stage assignment is not a leadership authorization.
    public async Task<bool> CanAccessLegacyOriginNotesAsync(Guid caseId, ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = UserId(user);
        if (actor is null || !await CanReadAsync(caseId, user, ct)) return false;
        var origin = db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status != "SKIPPED");
        if (IsSystemAdministrator(user) || HasGlobalCaseAccess(user)) return await origin.AnyAsync(ct);
        return await origin.AnyAsync(s => db.TeamMembers.Any(m =>
            m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == s.Case.CompanyId &&
            (m.RoleCode == OperationsTeamResponsibility.LogisticsManager ||
             m.RoleCode == OperationsTeamResponsibility.OperationsHead ||
             (m.RoleCode == OperationsTeamResponsibility.OriginSupervisor &&
              m.Team.DepartmentCode == "COORDINACION_ORIGEN") ||
             (m.RoleCode == OperationsTeamResponsibility.LegacyTeamSupervisor &&
              m.TeamId == s.TeamId && m.Team.DepartmentCode == "COORDINACION_ORIGEN"))), ct);
    }

    public async Task<Guid[]> AccessibleCaseIdsAsync(Guid[] caseIds, ClaimsPrincipal user, CancellationToken ct)
    {
        var company = IsSystemAdministrator(user) ? null : await ResolveCompanyIdAsync(user, ct);
        return await FilterVisibleCases(db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id)),
            user, company, includeDocumentation: true).Select(c => c.Id).ToArrayAsync(ct);
    }
}
