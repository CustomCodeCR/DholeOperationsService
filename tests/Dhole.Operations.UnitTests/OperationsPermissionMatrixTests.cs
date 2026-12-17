using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsPermissionMatrixTests
{
    [TestMethod]
    public void OriginAndAperturasProfilesAreLeastPrivilege()
    {
        var opening = OperationsTeamCatalogEndpoints.OperatorScopes("APERTURAS");
        var origin = OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN");
        CollectionAssert.Contains(opening, "operations.aperture.validation.review");
        CollectionAssert.Contains(origin, "operations.origin.update");
        CollectionAssert.DoesNotContain(opening, "operations.origin.update");
        CollectionAssert.DoesNotContain(origin, "operations.aperture.validation.review");
        foreach (var department in new[] { "APERTURAS", "COORDINACION_ORIGEN" })
        {
            var supervisor = OperationsTeamCatalogEndpoints.SupervisorScopes(department);
            CollectionAssert.Contains(supervisor, "operations.audit.read");
            CollectionAssert.DoesNotContain(supervisor, "operations.case.read-all");
            CollectionAssert.DoesNotContain(supervisor, "operations.finance.manage");
            CollectionAssert.DoesNotContain(supervisor, "operations.team.manage");
        }
        CollectionAssert.AreEquivalent(new[] { "operations.case.read", "operations.realtime.read", "operations.transit.manage", "operations.transit.read", "operations.transit.update" },
            OperationsTeamCatalogEndpoints.OperatorScopes("TRANSITO"));
        foreach (var (department, country) in new[] { ("PANAMA", "pa"), ("COSTA_RICA", "cr"), ("DESTINO_NI", "ni"), ("DESTINO_HN", "hn"), ("DESTINO_SV", "sv"), ("DESTINO_GT", "gt"), ("DESTINO_CO", "co"), ("DESTINO_CW", "cw") })
        {
            var scopes = OperationsTeamCatalogEndpoints.OperatorScopes(department);
            CollectionAssert.Contains(scopes, "operations.destination.read");
            CollectionAssert.Contains(scopes, "operations.destination.update");
            CollectionAssert.Contains(scopes, "operations.destination." + country);
            Assert.AreEqual(1, scopes.Count(scope => scope.StartsWith("operations.destination.") && scope != "operations.destination.read" && scope != "operations.destination.update"));
            CollectionAssert.DoesNotContain(scopes, "operations.destination.all");
            CollectionAssert.DoesNotContain(scopes, "operations.finance.manage");
        }
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("PANAMA"), "operations.panama.manage");
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("COSTA_RICA"), "operations.costa-rica.manage");
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam), "operations.central-america.manage");
        CollectionAssert.Contains(OperationsTeamCatalogEndpoints.OperatorScopes("COORDINACION_ORIGEN", OperationsOriginRouting.FtlTeam), "operations.land.manage");
        CollectionAssert.AreEquivalent(new[] { "operations.case.read", "operations.document.manage", "operations.document.upload", "operations.document.validate", "operations.realtime.read" },
            OperationsTeamCatalogEndpoints.OperatorScopes("DOCUMENTACION"));
        CollectionAssert.AreEquivalent(new[] { "operations.case.read", "operations.cost.read", "operations.finance.manage", "operations.realtime.read" },
            OperationsTeamCatalogEndpoints.OperatorScopes("FINANZAS"));
        CollectionAssert.DoesNotContain(OperationsTeamCatalogEndpoints.OperatorScopes("FINANZAS"), "operations.closure.financial.approve");
        CollectionAssert.DoesNotContain(OperationsTeamCatalogEndpoints.OperatorScopes("TRANSITO"), "operations.destination.update");
    }

    [TestMethod]
    public void StatesRespectModalityAndPickupAndDoNotSimulateDeparture()
    {
        var lcl = OperationsOriginStatusPolicy.Allowed("LCL", "{\"requiresPickup\":true}");
        CollectionAssert.Contains(lcl, "ORIGIN_WAREHOUSE");
        CollectionAssert.Contains(lcl, "CARGO_PICKUP");
        CollectionAssert.DoesNotContain(lcl, "IN_TRANSIT");
        CollectionAssert.DoesNotContain(OperationsOriginStatusPolicy.Allowed("FCL", "{}"), "ORIGIN_WAREHOUSE");
        CollectionAssert.DoesNotContain(OperationsOriginStatusPolicy.Allowed("FTL", "{\"requiresPickup\":false}"), "CARGO_PICKUP");
        CollectionAssert.Contains(OperationsOriginStatusPolicy.Allowed("AIR", "{}"), "BOOKING_READY");
        CollectionAssert.DoesNotContain(OperationsOriginStatusPolicy.Allowed("LCL", "bad json"), "CARGO_PICKUP");
    }
}
