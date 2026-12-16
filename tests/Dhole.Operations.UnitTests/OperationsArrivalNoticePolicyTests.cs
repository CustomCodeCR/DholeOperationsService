using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsArrivalNoticePolicyTests
{
    [TestMethod]
    public void DirectEtaUsesCalendarDateAndFifteenDays()
    {
        var c = new OperationsCase { ModalityCode = "FCL", OpeningDataJson = """{"transportType":"MARITIME","eta":"2026-12-30"}""" };
        var target = OperationsArrivalNoticePolicy.Targets(c, new TransitTracking([]), []).Single();
        Assert.AreEqual(new DateOnly(2026,12,15), target.Due);
        Assert.IsFalse(OperationsArrivalNoticePolicy.IsDue(target, new DateOnly(2026,12,14)));
        Assert.IsTrue(OperationsArrivalNoticePolicy.IsDue(target, new DateOnly(2026,12,15)));
        Assert.IsTrue(OperationsArrivalNoticePolicy.IsDue(target, new DateOnly(2026,12,30)));
        Assert.IsFalse(OperationsArrivalNoticePolicy.IsDue(target, new DateOnly(2026,12,31)));
        var revised = OperationsArrivalNoticePolicy.Targets(c, new TransitTracking([], LegacyEta: new DateTimeOffset(2027,1,2,12,0,0,TimeSpan.Zero)), []).Single();
        Assert.AreNotEqual(OperationsArrivalNoticePolicy.Key(c.Id, target, c.CreatedBy), OperationsArrivalNoticePolicy.Key(c.Id, revised, c.CreatedBy));
    }
    [TestMethod]
    public void OnlyUnarrivedMaritimeLegsProduceNoticeTargets()
    {
        var c = new OperationsCase { ModalityCode = "MULTIMODAL", OpeningDataJson = """{"transportType":"MULTIMODAL"}""" };
        var at = new DateTimeOffset(2026,12,30,2,0,0,TimeSpan.Zero);
        var sea = new OperationsItineraryLeg { TransportCode = "MARITIME", EstimatedArrivalAtUtc = at, EstimatedArrivalOffsetMinutes = -360, Sequence = 1 };
        var road = new OperationsItineraryLeg { TransportCode = "ROAD", EstimatedArrivalAtUtc = at.AddDays(2), Sequence = 2 };
        var target = OperationsArrivalNoticePolicy.Targets(c, new TransitTracking([]), [sea,road]).Single();
        Assert.AreEqual(sea.Id, target.LegId);
        Assert.AreEqual(new DateOnly(2026,12,29), target.Eta);
        sea.ActualArrivalAtUtc = at;
        Assert.IsEmpty(OperationsArrivalNoticePolicy.Targets(c, new TransitTracking([]), [sea,road]));
    }
}
