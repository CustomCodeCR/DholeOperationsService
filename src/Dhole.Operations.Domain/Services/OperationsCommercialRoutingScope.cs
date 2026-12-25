using System.Text.Json;

namespace Dhole.Operations.Domain.Services;

// Versioned wire contract from Pricing; no commercial rules or tariff calculations in Operations.
public sealed record RoutingScopePoint(Guid Id, string Name, string Code, string? Country);
public sealed record QuotedRoutingScope(
    int SchemaVersion, string? Incoterm, string? IncotermDescription, string OperationType, string ShipmentMode,
    string TransportType, RoutingScopePoint Pol, RoutingScopePoint Poe, RoutingScopePoint? Pod,
    string? CarrierRoute, string? PickupAddress, string? PickupLocationsJson, string? InlandLocationsJson, string[] ServiceCodes, string[] CostDetailTypes,
    bool Pickup, bool Origin, bool International, bool Destination, bool Delivery, bool Inland,
    bool DefaultFreightExcluded, string[] ReviewReasons);
public sealed record RoutingScopeStage(string Kind, RoutingScopePoint Start, RoutingScopePoint End, string? TeamHint);
public sealed record ResolvedRoutingScope(
    QuotedRoutingScope? Commercial, RoutingScopePoint? OperationalStart, RoutingScopePoint? OperationalEnd,
    RoutingScopeStage[] Applicable, string[] NotApplicable, string[] ReviewReasons)
{
    public bool RequiresReview => ReviewReasons.Length != 0;
}

/// <summary>Pure scope calculation. No changes to cases, stages, teams or persisted route coordinates.
/// Physical itinerary generation and binding of real team IDs are later phases.</summary>
public static class OperationsCommercialRoutingScope
{
    private static readonly string[] Kinds = ["ORIGIN", "TRANSIT", "HUB", "REGIONAL", "DESTINATION"];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static ResolvedRoutingScope ReadAcceptedSnapshot(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json)) return Unresolved("MISSING_COMMERCIAL_SCOPE");
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("commercialRoutingScope", out var value) ||
                value.ValueKind != JsonValueKind.Object) return Unresolved("MISSING_COMMERCIAL_SCOPE");
            var scope = value.Deserialize<QuotedRoutingScope>(JsonOptions);
            return scope is null ? Unresolved("MISSING_COMMERCIAL_SCOPE") : Resolve(scope);
        }
        catch (JsonException) { return Unresolved("INVALID_COMMERCIAL_SCOPE"); }
    }

    public static ResolvedRoutingScope Resolve(QuotedRoutingScope scope)
    {
        if (scope.SchemaVersion != 1 || scope.Pol is null || scope.Poe is null ||
            scope.Pol.Id == Guid.Empty || scope.Poe.Id == Guid.Empty || scope.Pod?.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(scope.ShipmentMode) || string.IsNullOrWhiteSpace(scope.TransportType) ||
            scope.ReviewReasons is null || scope.ServiceCodes is null || scope.CostDetailTypes is null)
            return Unresolved("INVALID_COMMERCIAL_SCOPE");

        var review = scope.ReviewReasons.ToList();
        var stages = new List<RoutingScopeStage>();
        var mode = scope.TransportType == "AIR" ? "AIR" : OperationsOriginRouting.RoutingModality(scope.ShipmentMode);
        if (mode is not ("FCL" or "LCL" or "AIR" or "FTL" or "LTL"))
            return Unresolved("UNSUPPORTED_SHIPMENT");
        var pol = Normalize(scope.Pol);
        var poe = Normalize(scope.Poe);
        var pod = scope.Pod is null ? poe : Normalize(scope.Pod);
        var origin = pol.Country;
        var entry = poe.Country;
        var destination = pod.Country;
        if (origin is null || entry is null || destination is null) review.Add("COUNTRY_UNRESOLVED");
        var sameCountry = entry is not null && entry == destination;
        var onward = scope.Delivery && scope.Inland && poe.Id != pod.Id && !sameCountry;
        // A POD in another country is a commercial destination, not proof of a contracted physical leg.
        if (poe.Id != pod.Id && !sameCountry && !onward) review.Add("ONWARD_SCOPE_UNRESOLVED");
        var road = mode is "FTL" or "LTL";
        var regional = OperationsOriginRouting.IsRegionalRoad(mode, origin, destination);
        string? OriginTeam(RoutingScopePoint from, RoutingScopePoint to) =>
            road && from.Country == "CR" && to.Country == "PA"
                ? OperationsOriginRouting.CostaRicaOriginTeam
                : OperationsOriginRouting.TeamName2027(mode, from.Country, to.Country);
        string? DestinationTeam(string? country) => regional ? OperationsOriginRouting.CentralAmericaTeam : country switch
        {
            "CR" => "Operaciones Costa Rica", "PA" => "Operaciones Panamá",
            "GT" => "Operaciones Guatemala", "HN" => "Operaciones Honduras", "NI" => "Operaciones Nicaragua",
            "SV" => "Operaciones El Salvador", "CO" => "Operaciones Colombia", "CW" => "Operaciones Curazao",
            _ => null
        };
        void Add(string kind, RoutingScopePoint from, RoutingScopePoint to, string? team)
        {
            if (team is null) review.Add("TEAM_COVERAGE_UNRESOLVED:" + kind);
            stages.Add(new(kind, from, to, team));
        }

        // Freight entails coordination at its departure point, but not pickup tasks.
        if (scope.Origin || scope.International) Add("ORIGIN", pol, pol, OriginTeam(pol, poe));
        if (scope.International)
        {
            // Air and road tracking remain within their operational scope, never the maritime pool.
            Add("TRANSIT", pol, poe, scope.TransportType == "MARITIME" ? "Tránsito" : OriginTeam(pol, poe));
        }
        if (onward)
        {
            // Entry is an operational handoff only with evidence of contracted onward service.
            Add("HUB", poe, poe, DestinationTeam(entry));
            if (OperationsOriginRouting.IsCentralAmericanRoad("FTL", entry, destination))
                Add("REGIONAL", poe, pod, entry == "PA" ? OperationsOriginRouting.PanamaOriginTeam :
                    destination == "PA" ? OperationsOriginRouting.CostaRicaOriginTeam : OperationsOriginRouting.CentralAmericaTeam);
            else review.Add("ONWARD_SEGMENT_MODE_UNRESOLVED");
        }
        if (scope.Destination)
        {
            var end = scope.Delivery && (sameCountry || onward) ? pod : poe;
            Add("DESTINATION", end, end, DestinationTeam(end.Country));
        }
        if (stages.Count == 0) review.Add("NO_LOCATED_OPERATIONAL_SERVICE");
        return new(scope, stages.FirstOrDefault()?.Start, stages.LastOrDefault()?.End, stages.ToArray(),
            review.Count == 0 ? Kinds.Except(stages.Select(x => x.Kind), StringComparer.Ordinal).ToArray() : [], review.Distinct().ToArray());
    }

    private static RoutingScopePoint Normalize(RoutingScopePoint point) =>
        point with { Country = OperationsOriginRouting.Country(point.Country, point.Name) };
    private static ResolvedRoutingScope Unresolved(string reason) => new(null, null, null, [], [], [reason]);
}
