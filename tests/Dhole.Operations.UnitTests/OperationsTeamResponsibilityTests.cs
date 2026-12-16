using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsTeamResponsibilityTests
{
    [TestMethod]
    public void LegacyMembershipRemainsTeamScopedAndLeadershipDoesNotEnterPool()
    {
        Assert.AreEqual("TEAM_SUPERVISOR", OperationsTeamResponsibility.Resolve(null, true));
        Assert.AreEqual("OPERATIONS_HEAD", OperationsTeamResponsibility.Resolve(null, false, "OPERATIONS_HEAD"));
        Assert.IsFalse(OperationsTeamResponsibility.Available("OPERATIONS_HEAD", true));
        Assert.IsTrue(OperationsTeamResponsibility.Available("OPERATOR", true));
        Assert.IsFalse(OperationsTeamResponsibility.IsValid("ORIGIN_SUPERVISOR", "APERTURAS"));
        Assert.IsTrue(OperationsTeamResponsibility.IsValid("ORIGIN_SUPERVISOR", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsTeamResponsibility.IsValid("UNRECOGNIZED", "APERTURAS"));
    }

    [TestMethod]
    public void RegionalCountryPoolsRemainSeparateAndMexicoReusesExistingTeams()
    {
        foreach (var (department, country) in new[] { ("DESTINO_CO", "co"), ("DESTINO_CW", "cw") })
        {
            Assert.IsTrue(OperationsTeamCatalogEndpoints.StandardTeams.Any(x => x.Department == department));
            var scopes = OperationsTeamCatalogEndpoints.OperatorScopes(department);
            CollectionAssert.Contains(scopes, "operations.destination." + country);
            CollectionAssert.DoesNotContain(scopes, "operations.destination.all");
            Assert.IsTrue(OperationsTeamResponsibility.IsValid("OPERATIONS_HEAD", department));
        }
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN", OperationsOriginRouting.FclTeam), "operations.land.manage");
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam), "operations.land.manage");
        Assert.AreEqual("CW", OperationsOriginRouting.Country(null, "Willemstad, Curazao"));
        Assert.AreEqual("CW", OperationsItineraryPolicy.DestinationCountry("DESTINO_CW"));
    }

    [TestMethod]
    public void RegionalOriginCanManageLandWithoutGlobalCaseAccess()
    {
        var scopes = OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam);
        CollectionAssert.Contains(scopes, "operations.central-america.manage");
        CollectionAssert.Contains(scopes, "operations.land.manage");
        CollectionAssert.DoesNotContain(scopes, "operations.case.read-all");
        CollectionAssert.DoesNotContain(scopes, "operations.destination.all");
        CollectionAssert.DoesNotContain(OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN"), "operations.land.manage");
    }

    [TestMethod]
    public void ProfilesSeparateGlobalAndLocalScopeGrants()
    {
        var profiles = OperationsTeamCatalogEndpoints.RoleProfiles("COORDINACION_ORIGEN");
        CollectionAssert.Contains(profiles["ORIGIN_SUPERVISOR"], "operations.origin.read-all");
        CollectionAssert.DoesNotContain(profiles["ORIGIN_SUPERVISOR"], "operations.case.read-all");
        CollectionAssert.Contains(profiles["OPERATIONS_HEAD"], "operations.case.read-all");
        CollectionAssert.DoesNotContain(profiles["OPERATOR"], "operations.case.read-all");
        Assert.IsFalse(OperationsTeamCatalogEndpoints.RoleProfiles("APERTURAS").ContainsKey("ORIGIN_SUPERVISOR"));
    }
}
