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
        Assert.IsFalse(OperationsFclChecklistPolicy.FactAutomatic("ORIGIN_2027_ON_BOARD"));
    }
}
