using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class Operations2027RoutingTests
{
    [DataRow("FCL", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("AIR", "DE", "US", OperationsOriginRouting.LclAirTeam)]
    [DataRow("LCL", "US", "CR", OperationsOriginRouting.UnitedStatesTeam)]
    [DataRow("FTL", "US", "US", OperationsOriginRouting.UnitedStatesTeam)]
    [DataRow("FTL", "US", "CR", null)]
    [DataRow("FTL", "MX", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("LTL", "MX", "CR", OperationsOriginRouting.LclAirTeam)]
    [DataRow("FCL", "CR", "US", OperationsOriginRouting.CostaRicaOriginTeam)]
    [DataRow("FTL", "CR", "GT", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FTL", "CR", "PA", OperationsOriginRouting.PanamaOriginTeam)]
    [DataRow("LCL", "PA", "CR", OperationsOriginRouting.PanamaOriginTeam)]
    [DataRow("AIR", "CO", "CR", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FCL", "CW", "CR", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FTL", "CO", "CR", null)]
    [DataRow("FTL", "DE", "CR", null)]
    [DataRow("FCL", null, "CR", null)]
    [TestMethod]
    public void OriginPoolFollowsConfirmedCoverage(string mode, string? origin, string destination, string? expected)
        => Assert.AreEqual(expected, OperationsOriginRouting.TeamName2027(mode, origin, destination));

    [TestMethod]
    public void CatalogContainsLocalOriginAndIndependentConfigurationQueues()
    {
        var teams = OperationsTeamCatalogEndpoints.StandardTeams;
        Assert.IsTrue(teams.Contains(("COORDINACION_ORIGEN", OperationsOriginRouting.CostaRicaOriginTeam)));
        Assert.IsTrue(teams.Contains(("COORDINACION_ORIGEN", OperationsOriginRouting.PanamaOriginTeam)));
        foreach (var department in new[] { "INVENTARIOS", "CUENTAS_CORPORATIVAS", "PRICING" })
        {
            Assert.IsTrue(teams.Any(t => t.Department == department));
            Assert.IsEmpty(OperationsTeamCatalogEndpoints.OperatorScopes(department));
        }
    }
}
