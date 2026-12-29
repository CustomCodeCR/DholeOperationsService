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
    [DataRow("FTL", "CR", "PA", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("LTL", "CR", "PA", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FTL", "CR", "MX", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("LTL", "CR", "CR", null)]
    [DataRow("FTL", "CR", "BZ", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("LCL", "PA", "CR", OperationsOriginRouting.PanamaOriginTeam)]
    [DataRow("AIR", "CO", "CR", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FCL", "CW", "CR", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FTL", "CO", "CR", null)]
    [DataRow("FTL", "DE", "CR", null)]
    [DataRow("FCL", null, "CR", null)]
    [TestMethod]
    public void OriginPoolFollowsConfirmedCoverage(string mode, string? origin, string destination, string? expected)
        => Assert.AreEqual(expected, OperationsOriginRouting.TeamName2027(mode, origin, destination));

    [DataRow("FTL")]
    [DataRow("LTL")]
    [TestMethod]
    public void RegionalRoadCoverageIsBidirectional(string mode)
    {
        foreach (var country in new[] { "GT", "SV", "HN", "NI", "BZ" })
        {
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, country, "CR"));
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, "CR", country));
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.ManualTeamName(mode, country, "CR", "IMPORT"));
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.ManualTeamName(mode, "CR", country, "EXPORT"));
            Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, country, "PA"));
            Assert.AreEqual(OperationsOriginRouting.PanamaOriginTeam, OperationsOriginRouting.TeamName2027(mode, "PA", country));
        }
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, "CR", "PA"));
        Assert.AreEqual(OperationsOriginRouting.PanamaOriginTeam, OperationsOriginRouting.TeamName2027(mode, "PA", "CR"));
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, "GT", "HN"));
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsOriginRouting.TeamName2027(mode, "HN", "GT"));
        Assert.AreEqual(mode == "FTL" ? OperationsOriginRouting.FclTeam : OperationsOriginRouting.LclAirTeam,
            OperationsOriginRouting.TeamName2027(mode, "MX", "CR"));
        Assert.AreEqual(OperationsOriginRouting.UnitedStatesTeam, OperationsOriginRouting.TeamName2027(mode, "US", "US"));
        Assert.IsNull(OperationsOriginRouting.TeamName2027(mode, "DE", "CR"));
    }

    [TestMethod]
    public void GenericLandPoolsAreNoLongerProvisionedOrEligibleForNewAssignments()
    {
        var legacyId = Guid.NewGuid();
        foreach (var name in OperationsOriginRouting.RetiredLandTeamNames)
        {
            Assert.IsFalse(OperationsTeamCatalogEndpoints.StandardTeams.Contains(("COORDINACION_ORIGEN", name)));
            Assert.IsFalse(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", name, legacyId, null));
            Assert.IsFalse(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", name, legacyId, Guid.NewGuid()));
            Assert.IsTrue(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", name, legacyId, legacyId));
        }
        Assert.IsTrue(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam, Guid.NewGuid(), null));
        Assert.IsTrue(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", OperationsOriginRouting.FclTeam, Guid.NewGuid(), null));
        Assert.IsTrue(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam, Guid.NewGuid(), null));
    }

    [DataRow("FTL")]
    [DataRow("LTL")]
    [TestMethod]
    public void EveryInternationalCentralAmericanOriginUsesMandatoryPool(string mode)
    {
        string[] countries = ["CR", "PA", "GT", "HN", "NI", "SV", "BZ"];
        foreach (var from in countries)
            foreach (var to in countries.Where(to => to != from))
            {
                Assert.IsTrue(OperationsOriginRouting.IsCentralAmericanRoad(mode, from, to), $"{mode} {from} -> {to}");
                Assert.AreEqual(from == "PA" ? OperationsOriginRouting.PanamaOriginTeam : OperationsOriginRouting.CentralAmericaTeam,
                    OperationsOriginRouting.TeamName2027(mode, from, to), $"{mode} {from} -> {to}");
            }
        Assert.IsFalse(OperationsOriginRouting.IsCentralAmericanRoad(mode, "CR", "CR"));
        Assert.IsFalse(OperationsOriginRouting.IsCentralAmericanRoad(mode, "CR", null));
        Assert.IsFalse(OperationsOriginRouting.IsCentralAmericanRoad(mode, "MX", "CR"));
    }

    [TestMethod]
    public void RegionalRoadOwnsAllOperationalStagesAndExcludesPanamaAndNationalRoutes()
    {
        string[] region = ["BZ", "GT", "SV", "HN", "NI", "CR"];
        foreach (var mode in new[] { "FTL", "LTL" })
            foreach (var from in region)
                foreach (var to in region.Append("PA"))
                    Assert.AreEqual(from != to && to != "PA", OperationsOriginRouting.IsRegionalRoad(mode, from, to));
        Assert.IsFalse(OperationsOriginRouting.IsRegionalRoad("FTL", "PA", "CR"));
        Assert.IsFalse(OperationsOriginRouting.IsRegionalRoad("FCL", "GT", "CR"));
        Assert.IsFalse(OperationsOriginRouting.IsRegionalRoad("AIR", "GT", "CR"));
        Assert.IsFalse(OperationsOriginRouting.IsRegionalRoad("FTL", "MX", "CR"));
        foreach (var department in new[] { "COORDINACION_ORIGEN", "TRANSITO", "COSTA_RICA", "DESTINO_GT", "DESTINO_HN", "DESTINO_NI", "DESTINO_SV", "DESTINO_BZ" })
            Assert.IsTrue(OperationsOriginRouting.IsRegionalRoadStage(department));
        foreach (var department in new[] { "PANAMA", "DOCUMENTACION", "FINANZAS", "APERTURAS", "DESTINO_CO" })
            Assert.IsFalse(OperationsOriginRouting.IsRegionalRoadStage(department));
    }

    [TestMethod]
    [DataRow("FTL", "CR", "PA", "ORIGIN", "CR", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("LTL", "CR", "PA", "DESTINATION", "PA", "Operaciones Panamá")]
    [DataRow("FTL", "PA", "CR", "DESTINATION", "CR", "Operaciones Costa Rica")]
    [DataRow("LTL", "HN", "CR", "REGIONAL", "CR", "Operaciones Costa Rica")]
    public void RoadEndpointCoverageFollowsTheStage(string mode, string from, string to, string stage,
        string country, string team) =>
        Assert.AreEqual(team, OperationsOriginRouting.StageCoverage(stage, mode, country, from, to)?.Team);

    [TestMethod]
    public void CatalogContainsLocalOriginAndIndependentConfigurationQueues()
    {
        var teams = OperationsTeamCatalogEndpoints.StandardTeams;
        Assert.IsTrue(teams.Contains(("COORDINACION_ORIGEN", OperationsOriginRouting.CostaRicaOriginTeam)));
        Assert.IsTrue(teams.Contains(("COORDINACION_ORIGEN", OperationsOriginRouting.PanamaOriginTeam)));
        Assert.IsTrue(teams.Contains((OperationsDestinationCommonPolicy.RegionalCrDepartment,"Regional · Costa Rica parcial")));
        var regional=OperationsTeamCatalogEndpoints.OperatorScopes(OperationsDestinationCommonPolicy.RegionalCrDepartment);
        CollectionAssert.Contains(regional,OperationsDestinationCommonPolicy.RegionalCrScope);
        CollectionAssert.DoesNotContain(regional,"operations.destination.cr");
        CollectionAssert.DoesNotContain(regional,"operations.destination.pa");
        var inventory=OperationsTeamCatalogEndpoints.OperatorScopes("INVENTARIOS");
        CollectionAssert.Contains(inventory,"operations.inventory.write");
        CollectionAssert.DoesNotContain(inventory,"operations.inventory.reconcile");
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.SupervisorScopes("INVENTARIOS"),"operations.inventory.reconcile");
        Assert.IsFalse(inventory.Any(scope=>scope.StartsWith("operations.destination.")));
        foreach (var department in new[] { "INVENTARIOS", "CUENTAS_CORPORATIVAS", "PRICING" })
        {
            Assert.IsTrue(teams.Any(t => t.Department == department));
            if(department!="INVENTARIOS") Assert.IsEmpty(OperationsTeamCatalogEndpoints.OperatorScopes(department));
        }
    }

    [DataRow("AIRCONSOL", "AIRCONSOL", "DE", "CR", OperationsOriginRouting.LclAirTeam)]
    [DataRow("MULTIMODAL", "FCL", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("MULTIMODAL", "LTL", "PA", "CR", OperationsOriginRouting.PanamaOriginTeam)]
    [DataRow("MULTIMODAL", "FTL", "MX", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("MULTIMODAL", "", "CN", "CR", null)]
    [TestMethod]
    public void RoutingUsesEffectiveShipment(string modality, string shipment, string origin, string destination, string? expected)
        => Assert.AreEqual(expected, OperationsOriginRouting.TeamName2027(OperationsOriginRouting.RoutingModality(modality, shipment), origin, destination));
}
