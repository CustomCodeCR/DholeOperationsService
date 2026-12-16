using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public class OperationsFclChecklistPolicyTests
{
    [TestMethod]
    public void MultipleContainersAndLegacyRouteUsePersistedFacts()
    {
        var now = DateTimeOffset.Parse("2026-12-09T12:00:00Z");
        var data = JsonNode.Parse("""{"pol":"Qingdao","poe":"Balboa","pod":"San Jose","equipment":[{"quantity":2,"equipmentType":"40HC"}],"equipmentUnits":[{"containerNumber":"A","sealNumber":"S1","equipmentLoadedDate":"2026-12-08"},{"containerNumber":"B","sealNumber":"S2"}],"bookingNumber":"B123","bookingConfirmedDate":"2026-12-08","etm":"2026-12-09","eta":"2027-01-01","actualWeightKg":123}""")!.AsObject();
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_ROUTE", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("EQUIPMENT", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_STUFFING", data, now));
        data["equipmentUnits"]![1]!["equipmentLoadedDate"] = "2026-12-08";
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_STUFFING", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_WEIGHT", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_PLANNING", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_BOOKING", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_BOOKING", data, now, true));
    }

    [TestMethod]
    public void DateOnlyDepartureAndAutomaticHandoffRequirePersistedFacts()
    {
        var now = DateTimeOffset.Parse("2026-12-09T15:00:00Z");
        var progress = new Dhole.Operations.Domain.Models.OperationsOriginProgress { ActualDepartureAtUtc = now.AddDays(-1), DepartureEventId = Guid.NewGuid(), DepartureSource = "MANUAL_DATE" };
        Assert.IsTrue(OperationsFclChecklistPolicy.DepartureConfirmed(progress, now));
        progress.DepartureSource = "MANUAL";
        Assert.IsFalse(OperationsFclChecklistPolicy.DepartureConfirmed(progress, now));
        var data = new JsonObject();
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_PREALERT", data, now, departureConfirmed: true));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_PREALERT", data, now, prealertQueued: true));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_HANDOVER", data, now, prealertQueued: true));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_HANDOVER", data, now, transferred: true));
        Assert.IsTrue(OperationsFclChecklistPolicy.FactAutomatic("ORIGIN_2027_HANDOVER"));
    }

    [TestMethod]
    public void FclBookingDateAdvancesHistoricalCasesAndNeverInventsDeparture()
    {
        var now = DateTimeOffset.Parse("2026-12-09T15:00:00Z");
        var data = JsonNode.Parse("""{"bookingNumber":"281123484","bookingConfirmedDate":"2026-11-06","shippingOrderDate":"2026-11-06","cutoffCyAt":"2026-12-09T08:59-06:00","terminalDeliveredAt":"2026-12-09T08:59-06:00"}""")!.AsObject();
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_BOOKING", data, now));
        Assert.AreEqual("BOOKING_READY", OperationsFclChecklistPolicy.NextStatus(null, false, data, now));
        Assert.AreEqual("PORT_OF_LOADING", OperationsFclChecklistPolicy.NextStatus("BOOKING_READY", false, data, now));
        Assert.IsNull(OperationsFclChecklistPolicy.NextStatus("IN_TRANSIT", true, data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_DEPARTURE", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_ON_BOARD", data, now, false, true));
        data["shippingOrderDate"] = "2026-12-10";
        Assert.IsFalse(OperationsFclChecklistPolicy.BookingReady(data, now));
    }

    [TestMethod]
    public void CutoffsAndActualActionsAreDistinct()
    {
        var now = DateTimeOffset.Parse("2026-12-09T12:00:00Z");
        var data = JsonNode.Parse("""{"shipmentType":"FCL","transportType":"MARITIME","cutoffSiAt":"2026-12-10T14:00+08:00","cutoffVgmAt":"2026-12-10T14:00+08:00","cutoffCyAt":"2026-12-10T14:00+08:00","siSentAt":"2026-12-09T10:00+08:00","vgmSentAt":"2026-12-10T10:00+08:00"}""")!.AsObject();
        Assert.IsTrue(OperationsFclChecklistPolicy.Applies("FCL", data));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_CUTOFF", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_SI", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_VGM", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.TerminalDelivered(data, now));
        data["cutoffSiAt"] = null;
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_CUTOFF", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_SI", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.FactAutomatic("ORIGIN_2027_ON_BOARD"));
    }
}
