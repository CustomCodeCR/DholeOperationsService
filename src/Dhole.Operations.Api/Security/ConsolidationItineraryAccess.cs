using System.Security.Claims;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Security;

/// <summary>Edit is company-wide; other actions retain the route/team boundary.</summary>
internal sealed class ConsolidationItineraryAccess(ClaimsPrincipal user, Guid company, bool global, IReadOnlyCollection<string> teams, bool sameCompany = true)
{
    internal const string View = "dhole.operations.consolidation-itineraries.view";
    internal const string Create = "dhole.operations.consolidation-itineraries.create";
    internal const string Edit = "dhole.operations.consolidation-itineraries.edit";
    internal const string Link = "dhole.operations.consolidation-itineraries.link-case";
    internal const string ViewCases = "dhole.operations.consolidation-itineraries.view-cases";

    internal static bool HasAction(ClaimsPrincipal user, string action) =>
        OperationsCaseAccess.UserId(user).HasValue &&
        OperationsCaseAccess.HasScope(user, action) &&
        (action is not (Link or ViewCases) || OperationsCaseAccess.HasScope(user, "operations.case.read"));

    internal static async Task<ConsolidationItineraryAccess> LoadAsync(
        ClaimsPrincipal user, OperationsDbContext db, Guid company, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(user);
        var admin = OperationsCaseAccess.IsSystemAdministrator(user);
        var sameCompany = admin || await new OperationsCaseAccess(db).ResolveCompanyIdAsync(user, ct) == company;
        var memberships = await db.TeamMembers.AsNoTracking().Where(m => actor.HasValue && sameCompany &&
            m.UserId == actor && m.Team.IsActive && m.Team.CompanyId == company)
            .Select(m => new { m.Team.Name, m.Team.DepartmentCode, m.RoleCode }).ToArrayAsync(ct);
        var global = sameCompany && (admin || OperationsCaseAccess.HasGlobalCaseAccess(user) ||
            memberships.Any(m => m.RoleCode == OperationsTeamResponsibility.OperationsHead));
        var teams = memberships.Where(m => m.DepartmentCode == "COORDINACION_ORIGEN" &&
            !OperationsOriginRouting.IsRetiredTeam(m.DepartmentCode, m.Name)).Select(m => m.Name).ToArray();
        return new(user, company, global, teams, sameCompany);
    }

    internal bool CanCreate => HasAction(user, Create) && (global || teams.Any(IsRouteOwner));
    internal bool HasGlobalResourceAccess => global;
    // Pricing calendars are shared global resources. This grant edits only their date contract.
    internal bool AllowsPricingEdit(Guid? ownerCompany) => sameCompany && HasAction(user, Edit) &&
        (!ownerCompany.HasValue || ownerCompany == company || OperationsCaseAccess.IsSystemAdministrator(user));

    internal bool AllowsPricing(string action, string? origin, string? destination) =>
        Allows(action, company, "LCL", origin, destination);

    internal bool Allows(string action, Guid companyId, string modality, string? origin, string? destination) =>
        sameCompany && (companyId == company || OperationsCaseAccess.IsSystemAdministrator(user)) && HasAction(user, action) &&
        (action == Edit || global || (Owner(modality, origin, destination) is string owner && teams.Contains(owner, StringComparer.OrdinalIgnoreCase)));

    private static string? Owner(string modality, string? origin, string? destination) =>
        OperationsOriginRouting.TeamName2027(modality,
            OperationsOriginRouting.Country(origin, origin), OperationsOriginRouting.Country(destination, destination));

    private static bool IsRouteOwner(string name) =>
        name == OperationsOriginRouting.FclTeam || name == OperationsOriginRouting.LclAirTeam ||
        name == OperationsOriginRouting.CentralAmericaTeam || name == OperationsOriginRouting.CostaRicaOriginTeam ||
        name == OperationsOriginRouting.PanamaOriginTeam || name == OperationsOriginRouting.UnitedStatesTeam;
}
