using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsManualOriginRoutingV6Tests
{
    [DataRow("FCL", "CN", "CR", "IMPORT", OperationsOriginRouting.FclTeam)]
    [DataRow("LCL", "CN", "CR", "IMPORT", OperationsOriginRouting.LclAirTeam)]
    [DataRow("AIR", "DE", "CR", "IMPORT", OperationsOriginRouting.LclAirTeam)]
    [DataRow("AIR", "US", "CR", "IMPORT", OperationsOriginRouting.UnitedStatesTeam)]
    [DataRow("FCL", "CR", "US", "EXPORT", OperationsOriginRouting.CostaRicaOriginTeam)]
    [DataRow("FTL", "PA", "CR", "IMPORT", OperationsOriginRouting.PanamaOriginTeam)]
    [DataRow("LTL", "GT", "CR", "IMPORT", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("FCL", "CN", "PA", "OTHER", OperationsOriginRouting.FclTeam)]
    [DataRow("LCL", "US", "PA", "OTHER", OperationsOriginRouting.UnitedStatesTeam)]
    [DataRow("FTL", "MX", "CR", "IMPORT", OperationsOriginRouting.FclTeam)]
    [DataRow("LTL", "MX", "CR", "IMPORT", OperationsOriginRouting.LclAirTeam)]
    [TestMethod]
    public void RouteSelectsExpectedPool(string modality, string origin, string destination, string direction, string team)
        => Assert.AreEqual(team, OperationsOriginRouting.ManualTeamName(modality, origin, destination, direction));

    [TestMethod]
    public void TransitCannotBeAnOriginPool()
    {
        var id = Guid.NewGuid();
        Assert.IsFalse(OperationsOriginRouting.CanRouteToTeam("COORDINACION_ORIGEN", OperationsOriginRouting.TransitTeam, id, id));
        Assert.IsNull(OperationsTeamMemberBatchPolicy.OrganizationKey("COORDINACION_ORIGEN", OperationsOriginRouting.TransitTeam));
        Assert.IsFalse(Dhole.Operations.Api.Endpoints.OperationsTeamCatalogEndpoints.StandardTeams.Contains(("COORDINACION_ORIGEN", OperationsOriginRouting.TransitTeam)));
    }

    [TestMethod]
    public void UnknownRouteDoesNotFallBack()
    {
        Assert.IsNull(OperationsOriginRouting.ManualTeamName("FCL", null, "CR", "IMPORT"));
        Assert.IsNull(OperationsOriginRouting.ManualTeamName("FCL", "CN", null, "IMPORT"));
        Assert.IsNull(OperationsOriginRouting.ManualTeamName("FCL", "CN", "CR", null));
        Assert.IsNull(OperationsOriginRouting.ManualTeamName("UNKNOWN", "US", "CR", "IMPORT"));
    }
}
