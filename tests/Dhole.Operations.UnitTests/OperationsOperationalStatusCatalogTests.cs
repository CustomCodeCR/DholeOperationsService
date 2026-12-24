using Dhole.Operations.Domain.Services;
using Catalog = Dhole.Operations.Domain.Services.OperationsOperationalStatusCatalog;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOperationalStatusCatalogTests
{
    [TestMethod]
    public void OfficialCatalogHasExactlyThirtyFourUniqueCodesAndOrderedGroups()
    {
        Assert.HasCount(34, Catalog.All);
        Assert.HasCount(34, Catalog.All.Select(x => x.Code).Distinct().ToArray());
        foreach (var stage in Catalog.All.GroupBy(x => x.Stage))
            CollectionAssert.AreEqual(Enumerable.Range(1, stage.Count()).ToArray(), stage.Select(x => x.Order).ToArray());
        Assert.HasCount(14, Catalog.All.Where(x => x.Stage == "Destino / HUB").ToArray());
        Assert.HasCount(7, Catalog.All.Where(x => x.Stage == "Finanzas").ToArray());
        Assert.AreEqual("Validación de gerencia", Catalog.All.Single(x=>x.Code==Catalog.ManagementValidation).Label);
        Assert.IsTrue(Catalog.FilterOptions(false,["Documentación"],false).Any(x=>x.Code==Catalog.ManagementValidation));
        Assert.IsFalse(Catalog.All.Any(x => x.Code is "DELAYED" or "IN_PROGRESS" or "PENDING" or "COMPLETED"));
    }

    [TestMethod]
    public void OriginOptionsPreserveCurrentPolicyAndExcludeDepartureProjection()
    {
        CollectionAssert.AreEqual(new[] { "ORIGIN_COORDINATION", "BOOKING_READY", "PORT_OF_LOADING" },
            OperationsOriginStatusPolicy.Allowed("FCL", "{}"));
        CollectionAssert.AreEqual(new[] { "ORIGIN_COORDINATION", "CARGO_PICKUP", "ORIGIN_WAREHOUSE", "BOOKING_READY", "DEPARTURE_AIRPORT" },
            OperationsOriginStatusPolicy.Allowed("AIR", "{\"requiresPickup\":true}"));
        CollectionAssert.AreEqual(new[] { "ORIGIN_COORDINATION", "ORIGIN_WAREHOUSE", "PREPARING_DISPATCH" },
            OperationsOriginStatusPolicy.Allowed("LTL", "{}"));
        CollectionAssert.AreEqual(new[] { "ORIGIN_COORDINATION", "PREPARING_DISPATCH" },
            OperationsOriginStatusPolicy.Allowed("MULTIMODAL", "{}"));
    }

    [TestMethod]
    public void EffectiveSegmentControlsModalEligibility()
    {
        var port = Catalog.All.Single(x => x.Code == "PORT_OF_LOADING");
        var airport = Catalog.All.Single(x => x.Code == "DEPARTURE_AIRPORT");
        var equipment = Catalog.All.Single(x => x.Code == "DEST_EQUIPMENT_RETURN_PENDING");
        Assert.AreEqual(Catalog.Eligibility.Excluded, Catalog.ForModality(port, "MULTIMODAL", "AIR"));
        Assert.AreEqual(Catalog.Eligibility.Eligible, Catalog.ForModality(airport, "MULTIMODAL", "AIR"));
        Assert.AreEqual(Catalog.Eligibility.Excluded, Catalog.ForModality(equipment, "LCL"));
        Assert.AreEqual(Catalog.Eligibility.Conditional, Catalog.ForModality(equipment, "FTL"));
    }

    [TestMethod]
    public void ObservedDefinitionsAreOrderedAndDoNotGuessTechnicalStatuses()
    {
        CollectionAssert.AreEqual(new[] { "ORIGIN_COORDINATION", "IN_TRANSIT", "FIN_BILLING" },
            Catalog.Observed(["FIN_BILLING", "IN_TRANSIT", "PENDING", "ORIGIN_COORDINATION", "IN_TRANSIT"])
                .Select(x => x.Code).ToArray());
    }
}
