using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Domain.Services;

public sealed record TransitObservation(Guid RequestId, string Status, string Location, DateTimeOffset OccurredAt,
    DateTimeOffset? NextUpdateAt, string Kind, string Detail, string? Reference, Guid ActorId, DateTimeOffset? LegacyEta = null);
public sealed record TransitOriginReview(string Fingerprint, DateTimeOffset ReviewedAt, Guid ReviewerId, string? Reason);
public sealed record TransitTracking(TransitObservation[] Observations, DateTimeOffset? LegacyArrivalAt = null,
    string? ArrivalEvidence = null, DateTimeOffset? LegacyEta = null, TransitOriginReview? OriginReview = null)
{
    public static TransitTracking Read(string? json) => string.IsNullOrEmpty(json)
        ? new([]) : JsonSerializer.Deserialize<TransitTracking>(json) ?? new([]);
}
public static class OperationsTransitTrackingPolicy
{
    public static bool IsDirectRoute(OperationsCase c)
    {
        var data = OperationsCargoMeasurements.Parse(c.OpeningDataJson);
        var entry = data["poeCatalogId"]?.ToString();
        var destination = data["podCatalogId"]?.ToString();
        if (OperationsTransportOwnership.Transport(c) is ("ROAD" or "AIR"))
            return OperationsItineraryPolicy.Country(c.OriginCountryCode) && OperationsItineraryPolicy.Country(c.DestinationCountryCode);
        return OperationsTransportOwnership.Transport(c) == "MARITIME" &&
            (string.IsNullOrWhiteSpace(entry) || string.IsNullOrWhiteSpace(destination) || entry == destination);
    }
    public static bool FactManaged(string? code) => code is "TRANSIT_2027_HANDOVER" or "TRANSIT_2027_ESTIMATES" or "TRANSIT_2027_ITINERARY" or "TRANSIT_2027_ARRIVAL_NOTICE" or "TRANSIT_2027_DESTINATION_HANDOVER";
    public static bool OriginReceived(bool completed, DateTimeOffset? departure, DateTimeOffset now) =>
        completed && departure.HasValue && departure.Value <= now;
    public static bool CurrentChecklistFact(string? code, OperationsCase operation, JsonObject opening, TransitTracking tracking,
        bool originCompleted, DateTimeOffset? departure, IReadOnlyCollection<OperationsItineraryLeg> legs,
        IReadOnlyCollection<OperationsDocument> documents, DateTimeOffset now)
    {
        var received = OriginReceived(originCompleted, departure, now);
        // Case-level planning and tracking are independent facts; arrival still requires verified topology.
        // Completed legs use confirmed actuals without inventing historical estimates.
        var activeLegs = legs.Where(l => l.Status != "CANCELLED").ToArray();
        return code switch
        {
            "TRANSIT_2027_HANDOVER" => received,
            "TRANSIT_2027_ESTIMATES" => activeLegs.Length > 0
                ? activeLegs.All(l => l.Status == "COMPLETED"
                    ? l.ActualDepartureAtUtc.HasValue && l.ActualArrivalAtUtc.HasValue &&
                      l.ActualArrivalAtUtc.Value >= l.ActualDepartureAtUtc.Value && l.ActualArrivalAtUtc.Value <= now
                    : l.EstimatedDepartureAtUtc.HasValue && l.EstimatedArrivalAtUtc.HasValue &&
                      l.EstimatedArrivalAtUtc.Value >= l.EstimatedDepartureAtUtc.Value)
                : (tracking.LegacyEta.HasValue
                    ? departure.HasValue && tracking.LegacyEta.Value >= departure.Value
                    : OperationsOriginTransitDuration.Calculate(opening["etm"]?.ToString(), opening["eta"]?.ToString()).State == "CALCULATED"),
            "TRANSIT_TRACKING" => tracking.Observations.Any(o => !string.IsNullOrWhiteSpace(o.Status) &&
                o.RequestId != Guid.Empty && o.ActorId != Guid.Empty && o.OccurredAt != default && o.OccurredAt <= now),
            // A persisted catalog-verified route is itinerary evidence, not
            // evidence of actual departure or arrival. Never require a real
            // movement just to complete the itinerary data task.
            "TRANSIT_2027_ITINERARY" => activeLegs.Length > 0
                ? activeLegs.All(l => l.Sequence > 0 && l.FromLocationId != Guid.Empty && l.ToLocationId != Guid.Empty &&
                    l.FromLocationId != l.ToLocationId && l.TransportCode is ("MARITIME" or "ROAD" or "AIR"))
                : received && tracking.Observations.Any(o => !string.IsNullOrWhiteSpace(o.Status)),
            "TRANSIT_2027_ARRIVAL_NOTICE" => documents.Any(d => d.AccessClass == OperationsDocumentPolicy.Operational &&
                d.DocumentTypeCode is ("ARRIVAL_NOTICE" or "GENERATED_ARRIVAL_NOTICE" or "CLIENT_ARRIVAL_NOTICE") &&
                d.Status is ("PENDING_REVIEW" or "APPROVED")),
            // Only the actual transfer command completes this task.
            _ => false
        };
    }

    // Review the canonical operational facts, not a second editable copy.
    // Schedule estimates and routine status changes intentionally do not invalidate this review.
    public static string OriginFingerprint(JsonObject opening)
    {
        var shared = OperationsOriginDetails.ReadShared(opening);
        var snapshot = new JsonObject();
        foreach (var field in new[] { "pol", "polCatalogId", "poe", "poeCatalogId", "pod", "podCatalogId",
            "carrierId", "carrierReference", "bookingNumber", "departureVessel", "departureVoyage",
            "equipmentUnits", "hblNumber", "mblNumber", "consolidationType", "consolidationReference",
            "externalConsolidationReference", "consolidationNumber", "shipmentType", "transportType" })
            snapshot[field] = shared[field]?.DeepClone();
        // A change of the linked consolidation must invalidate the review even if its display name is unchanged.
        // Do not introduce empty keys into legacy fingerprints when there is no linked identity.
        foreach (var field in new[] { "consolidationId", "sharedItineraryId" })
            if (shared[field] is JsonValue value && Guid.TryParse(value.ToString(), out var identity) && identity != Guid.Empty)
                snapshot[field] = identity.ToString("D");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.ToJsonString())));
    }
    // Persisted reviews were signed against the opening snapshot. Derived cargo aggregates
    // must not silently change the fingerprint used by the checklist or transfer command.
    public static string OriginFingerprint(OperationsCase operation) =>
        OriginFingerprint(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
    public static bool ReviewIsCurrent(TransitOriginReview? review, OperationsCase operation) =>
        review is not null && review.Fingerprint == OriginFingerprint(operation);
    public static bool ReviewIsCurrent(TransitOriginReview? review, JsonObject opening) =>
        review is not null && review.Fingerprint == OriginFingerprint(opening);

    public static bool Valid(string mode, string status, string kind, string? location, string? detail, string? reference,
        DateTimeOffset occurred, DateTimeOffset? next, DateTimeOffset now, bool independentChange = false) =>
        (status is "IN_TRANSIT" or "DELAYED" or "CUSTOMS_HOLD" || status == "AT_BORDER" && mode == "ROAD" ||
         status == "TRANSSHIPMENT" && mode == "MARITIME" || status == "CONNECTION" && mode is ("AIR" or "MULTIMODAL")) &&
        (kind is "TRACKING" or "INCIDENT" or "DELAY" or "DELAY_NOTICE" || kind == "BORDER" && mode == "ROAD" ||
         kind == "VEHICLE_CHANGE" && mode == "ROAD" || kind == "TRANSSHIPMENT" && mode == "MARITIME" ||
         kind == "CONNECTION" && mode is ("AIR" or "MARITIME" or "MULTIMODAL")) &&
        (kind == "TRACKING"
            ? location?.Trim().Length is >= 0 and <= 250 && detail?.Trim().Length is >= 0 and <= 4000 &&
              (mode == "MARITIME" || !string.IsNullOrWhiteSpace(location) || !string.IsNullOrWhiteSpace(detail) || !string.IsNullOrWhiteSpace(reference) || next.HasValue || independentChange)
            : location?.Trim().Length is >= 1 and <= 250 && detail?.Trim().Length is >= 1 and <= 4000) &&
        (reference is null || reference.Length <= 250) && occurred != default && occurred <= now &&
        (!next.HasValue || next.Value >= occurred);
    public static bool CanConfirmLegacyArrival(string mode, bool hasLegs, DateTimeOffset? departure,
        DateTimeOffset? existingArrival, DateTimeOffset arrival, DateTimeOffset now) =>
        mode is ("ROAD" or "AIR" or "MARITIME") && !hasLegs && departure.HasValue &&
        existingArrival is null && arrival >= departure.Value && arrival <= now;
}
