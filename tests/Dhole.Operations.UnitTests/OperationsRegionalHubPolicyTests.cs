using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsRegionalHubPolicyTests
{
    [TestMethod]
    public void LclChangesOwnerAtEachVerifiedHubAndLtlUsesCostaRica()
    {
        var id = Guid.NewGuid(); var transit = Guid.NewGuid(); var pa = Guid.NewGuid(); var cr = Guid.NewGuid(); var hn = Guid.NewGuid();
        var cn = Guid.NewGuid(); var balboa = Guid.NewGuid(); var sj = Guid.NewGuid(); var teg = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        OperationsItineraryLeg Leg(int sequence, Guid from, Guid to, string fc, string tc, string mode, Guid receiver, bool final) =>
            new() { CaseId = id, Sequence = sequence, FromLocationId = from, ToLocationId = to, FromCountryCode = fc, ToCountryCode = tc,
                TransportCode = mode, TransitStageId = transit, DestinationStageId = receiver, DestinationKind = final ? "FINAL" : "ENTRY_TRANSFER",
                DestinationServiceLineId = final ? null : Guid.NewGuid() };
        OperationsItineraryLeg[] lcl = [Leg(1, cn, balboa, "CN", "PA", "MARITIME", pa, false),
            Leg(2, balboa, sj, "PA", "CR", "ROAD", cr, false), Leg(3, sj, teg, "CR", "HN", "ROAD", hn, true)];
        Assert.IsTrue(OperationsRegionalHubPolicy.IsRoute(lcl, "LCL"));
        Assert.IsFalse(OperationsRegionalHubPolicy.IsRoute(lcl, "FCL"));
        Assert.AreEqual(transit, OperationsRegionalHubPolicy.OwnerStageId(lcl[0], lcl, now));
        Assert.AreEqual(transit, OperationsRegionalHubPolicy.OwnerStageId(lcl[1], lcl, now));
        void Arrive(OperationsItineraryLeg leg) { leg.Status = "COMPLETED"; leg.ActualDepartureAtUtc = now.AddDays(-2); leg.ActualArrivalAtUtc = now.AddDays(-1); }
        Arrive(lcl[0]);
        Assert.AreEqual(pa, OperationsRegionalHubPolicy.OwnerStageId(lcl[1], lcl, now));
        Assert.AreEqual("PANAMA", OperationsRegionalHubPolicy.OwnerDepartment(lcl[1], lcl, now));
        Arrive(lcl[1]);
        Assert.AreEqual(cr, OperationsRegionalHubPolicy.OwnerStageId(lcl[2], lcl, now));
        Assert.AreEqual("COSTA_RICA", OperationsRegionalHubPolicy.OwnerDepartment(lcl[2], lcl, now));
        OperationsItineraryLeg[] ltl = [Leg(1, balboa, sj, "PA", "CR", "ROAD", cr, false), Leg(2, sj, teg, "CR", "HN", "ROAD", hn, true)];
        Assert.IsTrue(OperationsRegionalHubPolicy.IsRoute(ltl, "LTL")); Arrive(ltl[0]);
        Assert.AreEqual(cr, OperationsRegionalHubPolicy.OwnerStageId(ltl[1], ltl, now));
        ltl[0].DestinationServiceLineId = null;
        Assert.IsFalse(OperationsRegionalHubPolicy.IsRoute(ltl, "LTL"));
    }
}
