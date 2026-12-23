using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsItineraryCalendarPolicyTests
{
    [TestMethod]
    public void OriginToPoeAndEachHubRetainIndependentDates()
    {
        var pol = Guid.NewGuid(); var poe = Guid.NewGuid(); var hub = Guid.NewGuid(); var pod = Guid.NewGuid();
        var legs = new[]
        {
            new OperationsItineraryLeg { Sequence = 1, FromLocationId = pol, ToLocationId = poe },
            new OperationsItineraryLeg { Sequence = 2, FromLocationId = poe, ToLocationId = hub },
            new OperationsItineraryLeg { Sequence = 3, FromLocationId = hub, ToLocationId = pod }
        };
        var opening = new JsonObject { ["poeCatalogId"] = poe.ToString(), ["etm"] = "2026-12-23", ["eta"] = "2026-12-30" };
        OperationsItineraryCalendarPolicy.SetDeparture(legs[1], new DateOnly(2027, 1, 2), "MANUAL");
        OperationsItineraryCalendarPolicy.SetArrival(legs[2], new DateOnly(2027, 1, 5), "MANUAL");
        OperationsItineraryCalendarPolicy.SeedMissing(opening, legs);
        Assert.AreEqual(new DateOnly(2026, 12, 23), OperationsItineraryCalendarPolicy.Date(legs[0].EstimatedDepartureAtUtc, 0));
        Assert.AreEqual(new DateOnly(2026, 12, 30), OperationsItineraryCalendarPolicy.Date(legs[0].EstimatedArrivalAtUtc, 0));
        Assert.AreEqual(new DateOnly(2027, 1, 2), OperationsItineraryCalendarPolicy.Date(legs[1].EstimatedDepartureAtUtc, 0));
        Assert.AreEqual(new DateOnly(2027, 1, 5), OperationsItineraryCalendarPolicy.Date(legs[2].EstimatedArrivalAtUtc, 0));
        Assert.IsNull(legs[1].EstimatedArrivalAtUtc);
        Assert.IsNull(legs[2].EstimatedDepartureAtUtc);
        OperationsItineraryCalendarPolicy.SetArrival(legs[0], new DateOnly(2026, 12, 31), "MANUAL");
        OperationsItineraryCalendarPolicy.ProjectOrigin(opening, legs);
        Assert.AreEqual("2026-12-31", opening["eta"]?.ToString());
        Assert.AreEqual("2026-12-23", opening["etm"]?.ToString());
        Assert.IsNull(legs[0].ActualDepartureAtUtc);
        Assert.IsNull(legs[0].ActualArrivalAtUtc);
    }

    [TestMethod]
    public void HistoricalOffsetsUseOriginalCalendarDayAndDoNotGetRewritten()
    {
        var historical = new DateTimeOffset(2026, 12, 24, 2, 0, 0, TimeSpan.Zero);
        var leg = new OperationsItineraryLeg { EstimatedDepartureAtUtc = historical, EstimatedDepartureOffsetMinutes = -360,
            ActualDepartureAtUtc = historical };
        Assert.AreEqual(new DateOnly(2026, 12, 23), OperationsItineraryCalendarPolicy.Date(historical, -360));
        Assert.IsFalse(OperationsItineraryCalendarPolicy.SetDeparture(leg, new DateOnly(2026, 12, 23), "MANUAL"));
        Assert.AreEqual(historical, leg.EstimatedDepartureAtUtc);
        Assert.IsTrue(OperationsItineraryCalendarPolicy.SetDeparture(leg, new DateOnly(2026, 12, 25), "MANUAL"));
        Assert.AreEqual(historical, leg.ActualDepartureAtUtc);
        Assert.AreEqual(new DateOnly(2026, 12, 25), OperationsItineraryCalendarPolicy.Date(leg.EstimatedDepartureAtUtc, 0));
        Assert.IsFalse(OperationsItineraryCalendarPolicy.Valid(new DateOnly(2026, 12, 25), new DateOnly(2026, 12, 24)));
    }
}
