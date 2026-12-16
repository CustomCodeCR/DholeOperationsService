using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>For a verified maritime arrival in Panama followed by a final road
/// leg, operational ownership changes at arrival, without rewriting the itinerary.</summary>
public static class OperationsPanamaHandoffPolicy
{
    public sealed record Connection(OperationsItineraryLeg Entry, OperationsItineraryLeg Road);

    public static Connection? Route(IEnumerable<OperationsItineraryLeg> legs)
    {
        var active = legs.Where(l => l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToArray();
        if (active.Length != 2) return null;
        var entry = active[0]; var road = active[1];
        return entry.TransportCode == "MARITIME" && entry.DestinationKind == "ENTRY_TRANSFER" &&
            entry.ToCountryCode == "PA" && entry.DestinationStageId is Guid panama && panama != Guid.Empty &&
            entry.DestinationServiceLineId is Guid service && service != Guid.Empty &&
            road.TransportCode == "ROAD" && road.FromCountryCode == "PA" &&
            road.DestinationKind == "FINAL" && road.ToCountryCode != "PA" &&
            OperationsWorkflow2027Policy.SupportedDestination(road.ToCountryCode) &&
            road.DestinationStageId is Guid final && final != Guid.Empty && final != panama &&
            entry.CaseId == road.CaseId && entry.TransitStageId != Guid.Empty &&
            entry.TransitStageId == road.TransitStageId && panama != entry.TransitStageId &&
            final != entry.TransitStageId && entry.ToLocationId != Guid.Empty &&
            entry.ToLocationId == road.FromLocationId && road.Sequence == entry.Sequence + 1
            ? new(entry, road) : null;
    }

    public static bool Arrived(OperationsItineraryLeg leg, DateTimeOffset now) =>
        leg.Status == "COMPLETED" && leg.ActualDepartureAtUtc.HasValue &&
        leg.ActualArrivalAtUtc.HasValue && leg.ActualArrivalAtUtc.Value >= leg.ActualDepartureAtUtc.Value &&
        leg.ActualArrivalAtUtc.Value <= now;

    // Arrival and the administrative transfer are separate persisted facts.
    public static bool TransferRecorded(Connection? route, string? transitStatus, string? receiverStatus, DateTimeOffset now) =>
        route != null && transitStatus == "COMPLETED" &&
        receiverStatus is ("PENDING" or "READY" or "IN_PROGRESS" or "COMPLETED") &&
        Arrived(route.Entry, now);

    public static Guid OwnerStageId(OperationsItineraryLeg leg, Connection? route, DateTimeOffset now) =>
        route != null && route.Road.Id == leg.Id && Arrived(route.Entry, now)
            ? route.Entry.DestinationStageId!.Value : leg.TransitStageId;

    public static bool PanamaOwns(OperationsItineraryLeg leg, Connection? route, DateTimeOffset now) =>
        OwnerStageId(leg, route, now) != leg.TransitStageId;
}
