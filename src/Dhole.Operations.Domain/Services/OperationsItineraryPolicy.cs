using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Conservative draft topology; never derives a local operation from a port call.</summary>
public static class OperationsItineraryPolicy
{
    public sealed record Location(Guid Id, string Label, string CountryCode, string TerminalType, Guid? CanonicalId = null);
    public sealed record RouteAnchor(Guid Id, string Role, string Label, string? CountryCode = null, string? Code = null,
        string? TerminalType = null);
    public sealed record LegInput(Guid FromLocationId, Guid ToLocationId, string TransportCode,
        Guid TransitStageId, string DestinationKind, Guid? DestinationStageId, Guid? DestinationServiceLineId);

    /// <summary>Expected country sequence for the standard Panama hub flows.
    /// Null means this policy does not classify the itinerary (direct and special routes
    /// continue through the existing verified catalog planning path).</summary>
    public static string[]? StandardHubCountries(string? shipment, string? origin, string? entry, string? destination)
    {
        if (!Country(origin) || !Country(destination) || origin == destination) return null;
        if (origin != "PA" && entry == "PA" && destination != "PA")
        {
            if (shipment == "FCL") return [origin!, "PA", destination!];
            if (shipment == "LCL" && destination == "CR") return [origin!, "PA", "CR"];
            if (shipment == "LCL" && OperationsDestinationCommonPolicy.RegionalCountry(destination))
                return [origin!, "PA", "CR", destination!];
        }
        if (origin == "PA" && shipment == "LTL")
        {
            if (destination == "CR") return ["PA", "CR"];
            if (OperationsDestinationCommonPolicy.RegionalCountry(destination)) return ["PA", "CR", destination!];
        }
        return null;
    }

    /// <summary>Reject a new standard hub plan that omits a mandatory hub, adds an
    /// intermediate country or changes the transport on any of its legs.
    /// Existing actual itineraries are not rewritten by this validation.</summary>
    public static string? ValidateStandardHubPlan(IReadOnlyList<LegInput> legs,
        IReadOnlyDictionary<Guid, Location> locations, string? shipment, string? origin,
        string? entry, string? destination)
    {
        var expected = StandardHubCountries(shipment, origin, entry, destination);
        if (expected is null) return null;
        if (legs.Count != expected.Length - 1) return "OPERATIONS_HUB_ROUTE_MISMATCH";
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            var mode = shipment == "LTL" || i > 0 ? "ROAD" : "MARITIME";
            if (!locations.TryGetValue(leg.FromLocationId, out var from) ||
                !locations.TryGetValue(leg.ToLocationId, out var to) ||
                from.CountryCode != expected[i] || to.CountryCode != expected[i + 1] ||
                leg.TransportCode != mode)
                return "OPERATIONS_HUB_ROUTE_MISMATCH";
            if (i == legs.Count-1 ? leg.DestinationKind != "FINAL" :
                leg.DestinationKind != "ENTRY_TRANSFER" || !leg.DestinationStageId.HasValue || !leg.DestinationServiceLineId.HasValue)
                return "OPERATIONS_HUB_TRANSFER_REQUIRED";
        }
        return null;
    }

    public static string DestinationDepartment(string country) => country switch
    {
        "PA" => "PANAMA", "CR" => "COSTA_RICA", _ => "DESTINO_" + country
    };

    public static string? DestinationCountry(string? department) =>
        department switch
        {
            "PANAMA" => "PA", "COSTA_RICA" => "CR",
            { Length: 10 } when department.StartsWith("DESTINO_", StringComparison.Ordinal) =>
                OperationsOriginRouting.Country(department[8..], null),
            _ => null
        };

    public static bool IsDestinationForCase(string? department, string? podCountry, bool explicitTransfer) =>
        DestinationCountry(department) is { } country &&
        (department == OperationsDestinationCommonPolicy.RegionalCrDepartment ? explicitTransfer :
            country == OperationsOriginRouting.Country(podCountry, null) || explicitTransfer);

    public static string? Validate(IReadOnlyList<LegInput> legs, IReadOnlyDictionary<Guid, Location> locations,
        string? originCountry, string? finalCountry)
    {
        originCountry = OperationsOriginRouting.Country(originCountry, null) ?? originCountry;
        finalCountry = OperationsOriginRouting.Country(finalCountry, null) ?? finalCountry;
        if (legs.Count is < 1 or > 20 || !Country(originCountry) || !Country(finalCountry)) return "ITINERARY_INVALID";
        for (var i = 0; i < legs.Count; i++)
        {
            var leg = legs[i];
            if (leg is null || leg.FromLocationId == Guid.Empty || leg.ToLocationId == Guid.Empty ||
                leg.FromLocationId == leg.ToLocationId || leg.TransitStageId == Guid.Empty ||
                !locations.TryGetValue(leg.FromLocationId, out var from) ||
                !locations.TryGetValue(leg.ToLocationId, out var to) ||
                !Country(from.CountryCode) || !Country(to.CountryCode)) return "LOCATION_UNVERIFIED";
            if (i == 0 && from.CountryCode != originCountry || i == legs.Count - 1 && to.CountryCode != finalCountry)
                return "ROUTE_COUNTRY_MISMATCH";
            if (i > 0 && legs[i - 1].ToLocationId != leg.FromLocationId) return "ROUTE_DISCONTINUITY";
            if (!Compatible(leg.TransportCode, from.TerminalType, to.TerminalType)) return "TRANSPORT_LOCATION_MISMATCH";
            if (leg.DestinationKind == "NONE")
            {
                if (leg.DestinationStageId.HasValue || leg.DestinationServiceLineId.HasValue) return "DESTINATION_SCOPE_INVALID";
            }
            else if (leg.DestinationKind == "FINAL" || leg.DestinationKind == "ENTRY_TRANSFER")
            {
                if (leg.DestinationStageId is null || leg.DestinationStageId == Guid.Empty ||
                    leg.DestinationStageId == leg.TransitStageId ||
                    (leg.DestinationKind == "FINAL") != (i == legs.Count - 1) ||
                    (leg.DestinationKind == "ENTRY_TRANSFER" &&
                        (leg.DestinationServiceLineId is null || leg.DestinationServiceLineId == Guid.Empty)))
                    return "DESTINATION_SCOPE_INVALID";
            }
            else return "DESTINATION_SCOPE_INVALID";
        }
        return null;
    }

    public static bool Country(string? code) => code is { Length: 2 } && code.All(c => c is >= 'A' and <= 'Z');

    public static bool Compatible(string transport, string from, string to) => transport switch
    {
        "MARITIME" => from == "CY" && to == "CY",
        "AIR" => from == "APT" && to == "APT",
        "ROAD" => (from is "CY" or "SD" or "APT") && (to is "CY" or "SD" or "APT"),
        _ => false
    };

    public static bool CanReadDestination(string country, bool action, bool countryGrant, bool allGrant, bool stageVisible) =>
        Country(country) && action && (countryGrant || allGrant) && stageVisible;

    // A derived itinerary indicator only, never the persisted IDTRA status.
    public static string Summarize(IReadOnlyCollection<OperationsItineraryLeg> legs) =>
        legs.Count == 0 ? "NOT_CONFIGURED" :
        legs.All(l => l.Status == "COMPLETED") ? "ALL_LEGS_COMPLETED" :
        legs.All(l => l.Status == "DRAFT") ? "DRAFT" : "INCOMPLETE";
}

public sealed class OperationsRouteLocationException(string reason) : Exception(reason) { }
