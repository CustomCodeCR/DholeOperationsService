using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Do not reinterpret actual movement. A planned target can change
/// while in transit only if the departure location, transport and actual arrival are untouched.</summary>
public static class OperationsItineraryEditPolicy
{
    public static bool CanSupersedeDraft(OperationsItineraryLeg leg) =>
        leg.Status == "DRAFT" && leg.ActualDepartureAtUtc is null && leg.ActualArrivalAtUtc is null &&
        string.IsNullOrWhiteSpace(leg.DestinationExecutionJson) && string.IsNullOrWhiteSpace(leg.DestinationDraftJson);

    public static bool CanReviseSharedDraft(OperationsItineraryLeg leg) =>
        CanSupersedeDraft(leg) && leg.ConsolidationScheduleId is null &&
        leg.SrmProviderId is null && string.IsNullOrWhiteSpace(leg.ConsolidationReferenceSnapshot);

    public static bool CanRevise(OperationsItineraryLeg leg, Guid from, Guid to, string transport)
    {
        if (leg.FromLocationId == from && leg.ToLocationId == to && leg.TransportCode == transport) return true;
        if (leg.Status is ("COMPLETED" or "CANCELLED") || leg.ActualArrivalAtUtc.HasValue ||
            !string.IsNullOrWhiteSpace(leg.DestinationExecutionJson) || !string.IsNullOrWhiteSpace(leg.DestinationDraftJson))
            return false;
        if (leg.ActualDepartureAtUtc.HasValue || leg.Status == "IN_PROGRESS")
            return leg.FromLocationId == from && leg.TransportCode == transport;
        return leg.Status == "DRAFT";
    }
}
