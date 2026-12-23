using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginBookingPolicyTests
{
    [TestMethod]
    [DataRow("FCL", "MARITIME", true)]
    [DataRow("LCL", "SEA", true)]
    [DataRow("LCL", "AIR", false)]
    [DataRow("LTL", "MARITIME", false)]
    public void OnlyMaritimeProfiles(string modality, string transport, bool expected) =>
        Assert.AreEqual(expected, OperationsOriginBookingPolicy.Applies(modality, transport));

    [TestMethod]
    public void BookingRequiresRealReferenceAndValidCalendarDate()
    {
        Assert.IsTrue(OperationsOriginBookingPolicy.HasBookingData("BK-123", "2026-12-01"));
        Assert.IsFalse(OperationsOriginBookingPolicy.HasBookingData("", "2026-12-01"));
        Assert.IsFalse(OperationsOriginBookingPolicy.HasBookingData("BK-123", "2026-02-30"));
        Assert.IsFalse(OperationsOriginBookingPolicy.HasBookingData("BK-123", ""));
        Assert.IsFalse(OperationsOriginBookingPolicy.HasBookingData(new string('X', 251), "2026-12-01"));
        Assert.IsTrue(OperationsOriginBookingPolicy.IsShippingOrder("SHIPPING_ORDER"));
        Assert.IsTrue(OperationsOriginBookingPolicy.IsShippingOrder("GENERATED_SHIPPING_ORDER"));
        Assert.IsFalse(OperationsOriginBookingPolicy.IsShippingOrder("DRAFT_SHIPPING_ORDER"));
        Assert.IsFalse(OperationsOriginBookingPolicy.IsShippingOrder("BOOKING_REQUEST"));
    }

    [TestMethod]
    [DataRow("BK-1", "ORIGIN_COORDINATION", false, true)]
    [DataRow(" BK-1 ", "CARGO_PICKUP", false, true)]
    [DataRow("BK-1", "ORIGIN_WAREHOUSE", false, true)]
    [DataRow("BK-1", "BOOKING_READY", false, false)]
    [DataRow("BK-1", "PORT_OF_LOADING", false, false)]
    [DataRow("BK-1", "DEPARTURE_AIRPORT", false, false)]
    [DataRow("BK-1", "IN_TRANSIT", true, false)]
    [DataRow("BK-1", "ORIGIN_COORDINATION", true, false)]
    [DataRow("   ", "ORIGIN_COORDINATION", false, false)]
    [DataRow("", "ORIGIN_COORDINATION", false, false)]
    public void ReferenceOnlyAdvancesEarlierStates(string number, string current, bool departed, bool expected)
    {
        Assert.AreEqual(expected, OperationsOriginBookingPolicy.CanAdvanceOnReference(number, current, departed));
        Assert.IsFalse(OperationsOriginBookingPolicy.CanAdvanceOnReference(new string('X', 251), current, departed));
    }

    [TestMethod]
    public void NeverRegressesOrRepeatsPhysicalMilestones()
    {
        Assert.IsTrue(OperationsOriginBookingPolicy.CanAdvance(null, false));
        Assert.IsTrue(OperationsOriginBookingPolicy.CanAdvance("ORIGIN_WAREHOUSE", false));
        Assert.IsFalse(OperationsOriginBookingPolicy.CanAdvance("BOOKING_READY", false));
        Assert.IsFalse(OperationsOriginBookingPolicy.CanAdvance("PORT_OF_LOADING", false));
        Assert.IsFalse(OperationsOriginBookingPolicy.CanAdvance("ORIGIN_COORDINATION", true));
    }
}
