using System.Text.Json;
namespace Dhole.Operations.Domain.Services;

public sealed record TransitObservation(Guid RequestId, string Status, string Location, DateTimeOffset OccurredAt,
    DateTimeOffset? NextUpdateAt, string Kind, string Detail, string? Reference, Guid ActorId, DateTimeOffset? LegacyEta = null);
public sealed record TransitTracking(TransitObservation[] Observations, DateTimeOffset? LegacyArrivalAt = null,
    string? ArrivalEvidence = null, DateTimeOffset? LegacyEta = null)
{
    public static TransitTracking Read(string? json) => string.IsNullOrEmpty(json)
        ? new([]) : JsonSerializer.Deserialize<TransitTracking>(json) ?? new([]);
}
public static class OperationsTransitTrackingPolicy
{
    public static bool Valid(string mode, string status, string kind, string? location, string? detail, string? reference,
        DateTimeOffset occurred, DateTimeOffset? next, DateTimeOffset now) =>
        (status is "IN_TRANSIT" or "DELAYED" or "CUSTOMS_HOLD" || status == "AT_BORDER" && mode == "ROAD" ||
         status == "TRANSSHIPMENT" && mode == "MARITIME" || status == "CONNECTION" && mode is ("AIR" or "MULTIMODAL")) &&
        (kind is "TRACKING" or "INCIDENT" or "DELAY" or "DELAY_NOTICE" || kind == "BORDER" && mode == "ROAD" ||
         kind == "VEHICLE_CHANGE" && mode == "ROAD" || kind == "TRANSSHIPMENT" && mode == "MARITIME" ||
         kind == "CONNECTION" && mode is ("AIR" or "MARITIME" or "MULTIMODAL")) &&
        (mode == "MARITIME" && kind == "TRACKING"
            ? location?.Trim().Length is >= 0 and <= 250 && detail?.Trim().Length is >= 0 and <= 4000
            : location?.Trim().Length is >= 1 and <= 250 && detail?.Trim().Length is >= 1 and <= 4000) &&
        (reference is null || reference.Length <= 250) && occurred != default && occurred <= now &&
        (!next.HasValue || next.Value >= occurred);
    public static bool CanConfirmLegacyArrival(string mode, bool hasLegs, DateTimeOffset? departure,
        DateTimeOffset? existingArrival, DateTimeOffset arrival, DateTimeOffset now) =>
        mode is ("ROAD" or "AIR" or "MARITIME") && !hasLegs && departure.HasValue &&
        existingArrival is null && arrival >= departure.Value && arrival <= now;
}
