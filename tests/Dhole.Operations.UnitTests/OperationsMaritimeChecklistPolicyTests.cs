using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public class OperationsMaritimeChecklistPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);
    [TestMethod]
    public void LclUsesActualFactsWithoutDimensions()
    {
        var data = JsonNode.Parse("""{"shipmentType":"LCL","transportType":"MARITIME","warehouseId":"whs","warehouseEntryDate":"2026-12-08","warehouseEntryNumber":"W-1","consolidationType":"OWN","consolidationNumber":56,"actualConsolidationDate":"2026-12-09","packageCount":4,"volumeCbm":0.5,"actualWeightKg":70,"stackable":false}""")!.AsObject();
        foreach (var code in new[] { "ORIGIN_2027_CRD", "ORIGIN_2027_WAREHOUSE", "CONSOLIDATION", "ORIGIN_2027_CONSOLIDATION_CLOSE", "ORIGIN_2027_CUTOFF", "ORIGIN_2027_MEASUREMENTS", "ORIGIN_2027_STACKABILITY", "ORIGIN_2027_LCL_CHARGEABLE_WEIGHT" })
        {
            Assert.IsTrue(OperationsMaritimeChecklistPolicy.FactAutomatic(code, "LCL", data), code);
            Assert.IsTrue(OperationsMaritimeChecklistPolicy.CurrentFacts(code, "LCL", data, Now), code);
        }
        data["warehouseEntryDate"] = "2026-12-10";
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_WAREHOUSE", "LCL", data, Now));
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_CONSOLIDATION_CLOSE", "LCL", data, Now));
    }
    [TestMethod]
    public void AirMeasurementsAcceptManualVolumeWithoutDimensions()
    {
        var data = JsonNode.Parse("""{"shipmentType":"AIR","transportType":"AIR","actualWeightKg":2368,"volumeCbm":10.35,"packageCount":2}""")!.AsObject();
        Assert.IsTrue(OperationsAirChecklistPolicy.CurrentFacts("ORIGIN_2027_MEASUREMENTS", data, []));
        data["cargoLengthCm"] = 100;
        Assert.IsTrue(OperationsAirChecklistPolicy.CurrentFacts("ORIGIN_2027_MEASUREMENTS", data, []));
        data.Remove("volumeCbm");
        Assert.IsFalse(OperationsAirChecklistPolicy.CurrentFacts("ORIGIN_2027_MEASUREMENTS", data, []));
    }
    [TestMethod]
    public void BookingReferenceDoesNotInventConfirmationOrDeparture()
    {
        var data = JsonNode.Parse("""{"shipmentType":"LCL","bookingNumber":"99912893","etm":"2026-11-27"}""")!.AsObject();
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_BOOKING", "LCL", data, Now));
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_DEPARTURE", "LCL", data, Now));
        data["bookingConfirmedDate"] = "2026-11-16";
        data["shippingOrderDate"] = "2026-11-16";
        Assert.AreEqual("BOOKING_READY", OperationsMaritimeChecklistPolicy.NextStatus("ORIGIN_COORDINATION", false, "LCL", data, Now));
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_HANDOVER", "LCL", data, Now, departureConfirmed: true));
        Assert.IsTrue(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_HANDOVER", "LCL", data, Now, departureConfirmed: true, prealertQueued: true, transferred: true));
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.LclApplies("FTL", new JsonObject { ["shipmentType"] = "FTL", ["transportType"] = "ROAD" }));
    }
}
