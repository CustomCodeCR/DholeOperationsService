using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsPanamaHandoffPolicyTests
{
    private static (OperationsItineraryLeg Entry, OperationsItineraryLeg Road) Connection()
    {
        var caseId = Guid.NewGuid(); var transit = Guid.NewGuid(); var port = Guid.NewGuid();
        return (new OperationsItineraryLeg {
            CaseId = caseId, Sequence = 1, TransportCode = "MARITIME", FromCountryCode = "CN", ToCountryCode = "PA",
            TransitStageId = transit, ToLocationId = port, DestinationKind = "ENTRY_TRANSFER",
            DestinationStageId = Guid.NewGuid(), DestinationServiceLineId = Guid.NewGuid()
        }, new OperationsItineraryLeg {
            CaseId = caseId, Sequence = 2, TransportCode = "ROAD", FromCountryCode = "PA", ToCountryCode = "CR",
            TransitStageId = transit, FromLocationId = port, DestinationKind = "FINAL", DestinationStageId = Guid.NewGuid()
        });
    }

    [TestMethod]
    public void RoadResponsibilityChangesOnlyOnConfirmedPanamaArrival()
    {
        var (entry, road) = Connection(); var now = DateTimeOffset.UtcNow;
        var route = OperationsPanamaHandoffPolicy.Route([entry, road]);
        Assert.IsNotNull(route);
        Assert.AreEqual(road.TransitStageId, OperationsPanamaHandoffPolicy.OwnerStageId(road, route, now));
        entry.EstimatedArrivalAtUtc = now.AddDays(-1);
        Assert.IsFalse(OperationsPanamaHandoffPolicy.PanamaOwns(road, route, now));
        entry.Status = "COMPLETED";
        entry.ActualDepartureAtUtc = now.AddDays(-5);
        entry.ActualArrivalAtUtc = now.AddDays(-1);
        Assert.IsTrue(OperationsPanamaHandoffPolicy.PanamaOwns(road, route, now));
        Assert.AreEqual(entry.DestinationStageId!.Value, OperationsPanamaHandoffPolicy.OwnerStageId(road, route, now));
        Assert.AreEqual(entry.TransitStageId, OperationsPanamaHandoffPolicy.OwnerStageId(entry, route, now));
        entry.ActualArrivalAtUtc = now.AddHours(1);
        Assert.IsFalse(OperationsPanamaHandoffPolicy.PanamaOwns(road, route, now));
        entry.ActualArrivalAtUtc = now.AddDays(-6);
        Assert.IsFalse(OperationsPanamaHandoffPolicy.PanamaOwns(road, route, now));
    }

    [TestMethod]
    public void ArrivalDoesNotClaimTransferBeforeTransitActuallyCloses()
    {
        var (entry, road) = Connection(); var now = DateTimeOffset.UtcNow;
        var route = OperationsPanamaHandoffPolicy.Route([entry, road]);
        Assert.IsFalse(OperationsPanamaHandoffPolicy.TransferRecorded(route, "COMPLETED", "READY", now));
        entry.Status = "COMPLETED";
        entry.ActualDepartureAtUtc = now.AddDays(-2);
        entry.ActualArrivalAtUtc = now.AddDays(-1);
        Assert.IsFalse(OperationsPanamaHandoffPolicy.TransferRecorded(route, "IN_PROGRESS", "READY", now));
        Assert.IsFalse(OperationsPanamaHandoffPolicy.TransferRecorded(route, null, "READY", now));
        Assert.IsFalse(OperationsPanamaHandoffPolicy.TransferRecorded(route, "COMPLETED", "WAITING_ARRIVAL", now));
        Assert.IsFalse(OperationsPanamaHandoffPolicy.TransferRecorded(route, "COMPLETED", null, now));
        Assert.IsTrue(OperationsPanamaHandoffPolicy.TransferRecorded(route, "COMPLETED", "PENDING", now));
        Assert.IsTrue(OperationsPanamaHandoffPolicy.TransferRecorded(route, "COMPLETED", "READY", now));
    }

    [TestMethod]
    public void PortCallsAndUnverifiedConnectionsDoNotTransferResponsibility()
    {
        var (entry, road) = Connection();
        entry.DestinationKind = "NONE";
        Assert.IsNull(OperationsPanamaHandoffPolicy.Route([entry, road]));
        entry.DestinationKind = "ENTRY_TRANSFER";
        var service = entry.DestinationServiceLineId; entry.DestinationServiceLineId = null;
        Assert.IsNull(OperationsPanamaHandoffPolicy.Route([entry, road]));
        entry.DestinationServiceLineId = service;
        road.FromLocationId = Guid.NewGuid();
        Assert.IsNull(OperationsPanamaHandoffPolicy.Route([entry, road]));
        road.FromLocationId = entry.ToLocationId; road.TransportCode = "AIR";
        Assert.IsNull(OperationsPanamaHandoffPolicy.Route([entry, road]));
        road.TransportCode = "ROAD"; road.Status = "CANCELLED";
        Assert.IsNull(OperationsPanamaHandoffPolicy.Route([entry, road]));
    }
}
