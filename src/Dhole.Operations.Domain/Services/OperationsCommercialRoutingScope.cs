using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

// Common versioned contract for accepted quotes and registered opening facts.
public sealed record RoutingScopePoint(Guid Id, string Name, string Code, string? Country);
public sealed record QuotedRoutingScope(
    int SchemaVersion, string? Incoterm, string? IncotermDescription, string OperationType, string ShipmentMode,
    string TransportType, RoutingScopePoint Pol, RoutingScopePoint Poe, RoutingScopePoint? Pod,
    string? CarrierRoute, string? PickupAddress, string? PickupLocationsJson, string? InlandLocationsJson, string[] ServiceCodes, string[] CostDetailTypes,
    bool Pickup, bool Origin, bool International, bool Destination, bool Delivery, bool Inland,
    bool DefaultFreightExcluded, string[] ReviewReasons)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PodInherited { get; init; }

    public bool TracksTransit => International || Incoterm is "CFR" or "CIF";
    public bool ExternalCifImport => Incoterm == "CIF" && string.Equals(OperationType, "IMPORT", StringComparison.OrdinalIgnoreCase) &&
        !Origin && !International;
}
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
    public static IReadOnlyList<string> StageKinds { get; } = Array.AsReadOnly(new[] { "ORIGIN", "TRANSIT", "HUB", "REGIONAL", "DESTINATION" });
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool CanInheritPod(string? modality, string? shipment, string? transport)
    {
        var mode = OperationsOriginRouting.RoutingModality(modality ?? "");
        var shipmentMode = OperationsOriginRouting.RoutingModality(shipment ?? modality ?? "");
        return mode != "MULTIMODAL" && (OperationsOriginTransport.Normalize(transport, shipmentMode), shipmentMode) is
            ("ROAD", "FTL" or "LTL") or ("AIR", "AIR" or "LCL");
    }

    public static bool HasPod(string? name, string? code, string? id) =>
        !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(code) ||
        (!string.IsNullOrWhiteSpace(id) && id != Guid.Empty.ToString());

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

    public static ResolvedRoutingScope FromOpening(OperationsCase operation, IEnumerable<OperationsChecklistPolicy.Service> services,
        QuotedRoutingScope? accepted = null, IReadOnlyDictionary<string, Guid>? verifiedLocations = null,
        string[]? historicalCosts = null, string? verifiedTerm = null,
        string? itineraryMode = null, string? itineraryTransport = null, bool modification = false,
        IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>? verifiedPoints = null)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        string? Text(string key) => opening[key] is JsonValue value && !string.IsNullOrWhiteSpace(value.ToString())
            ? value.ToString().Trim() : null;
        RoutingScopePoint Point(string role, string? country) => new(
            Guid.TryParse(Text(role + "CatalogId"), out var id) && id != Guid.Empty
                ? id : verifiedLocations?.GetValueOrDefault(role) ?? Guid.Empty,
            Text(role) ?? "", Text(role + "CatalogCode") ?? "", country);
        var pol = Point("pol", operation.OriginCountryCode);
        var poe = Point("poe", Text("entryCountryCode"));
        var pod = HasPod(Text("pod"), Text("podCatalogCode"), Text("podCatalogId"))
            ? Point("pod", Text("podCountryCode") ?? operation.DestinationCountryCode) : null;
        if (accepted is not null)
        {
            if (pol.Id == Guid.Empty && pol.Name.Length == 0 && pol.Code.Length == 0) pol = accepted.Pol;
            if (poe.Id == Guid.Empty && poe.Name.Length == 0 && poe.Code.Length == 0) poe = accepted.Poe;
            if (pod is null && !accepted.PodInherited) pod = accepted.Pod;
        }
        RoutingScopePoint Verified(RoutingScopePoint point) =>
            verifiedPoints?.GetValueOrDefault(point.Id) is { } location
                ? point with { Country = location.CountryCode, Name = location.Label } : point;
        pol = Verified(pol);
        poe = Verified(poe);
        if (pod is not null) pod = Verified(pod);
        if (pod is null) poe = poe with { Country = poe.Country ?? operation.DestinationCountryCode };
        var currentShipment = Text("shipmentType");
        var modality = OperationsOriginRouting.RoutingModality(operation.ModalityCode);
        var shipment = currentShipment is null ? modality : OperationsOriginRouting.RoutingModality(currentShipment);
        var transport = OperationsOriginTransport.Normalize(Text("transportType"), shipment);
        if (modality == "MULTIMODAL" && shipment == "MULTIMODAL" &&
            itineraryTransport is ("AIR" or "MARITIME" or "ROAD") && itineraryMode is not null &&
            OperationsOriginTransport.IsValid(itineraryTransport, itineraryMode))
        {
            shipment = itineraryMode;
            transport = itineraryTransport;
        }
        var airConsolidation = transport == "AIR" && shipment == "LCL";
        if (airConsolidation) shipment = "AIR";
        if (transport == "MULTIMODAL") transport = OperationsOriginTransport.Normalize(null, shipment);
        var inherited = pod is null && poe.Id != Guid.Empty &&
            CanInheritPod(modality, currentShipment, Text("transportType"));
        if (inherited) pod = poe;
        var termText = string.Join(" ", new[] { Text("incoterm"), Text("incotermName") }.Where(value => !Guid.TryParse(value, out _)));
        var terms = Regex.Matches(termText.ToUpperInvariant(),
            @"(?<![A-Z])(?:EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)(?![A-Z])")
            .Select(m => m.Value).Distinct().ToArray();
        var term = terms.Length switch
        {
            0 => verifiedTerm ?? (Text("incoterm") is null && Text("incotermId") is null &&
                Text("incotermCode") is null && Text("incotermCatalogCode") is null ? accepted?.Incoterm : null),
            1 => terms[0],
            _ => null
        };
        var direction = (Text("operationDirection") ?? Text("operationType") ?? accepted?.OperationType ?? "").ToUpperInvariant();
        if (direction == "REGIONAL") direction = "TRANSITDOMESTIC";
        var rows = services.ToArray();
        var codes = rows.Select(s => s.Code.Trim().ToUpperInvariant()).Distinct().ToArray();
        var costs = accepted?.CostDetailTypes ?? historicalCosts ?? [];
        bool Has(string code) => codes.Contains(code);
        var pickup = (!modification && accepted?.Pickup == true) || term == "EXW" || rows.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code, s.Name));
        var delivery = (!modification && accepted?.Delivery == true) || rows.Any(s => OperationsOpeningDraftPolicy.IsDeliveryService(s.Code, s.Name));
        var freight = accepted?.International == true || costs.Contains("Freight") || Has("INT_TRANSPORT") &&
            (accepted is null || !accepted.ServiceCodes.Contains("INT_TRANSPORT"));
        var customsDirection = direction;
        if (direction == "TRANSITDOMESTIC")
        {
            var startCountry = OperationsOriginRouting.Country(pol.Country, null);
            var endCountry = OperationsOriginRouting.Country(pod is null || pod.Id == Guid.Empty ? poe.Country : pod.Country, null);
            customsDirection = (startCountry, endCountry) switch
            {
                ("CR", not (null or "CR")) => "EXPORT",
                (not (null or "CR"), "CR") => "IMPORT",
                _ => direction
            };
        }
        var origin = (!modification && accepted?.Origin == true) || pickup || Has("PACKING") || costs.Contains("OriginCharge") ||
            (customsDirection == "IMPORT" && Has("CUSTOMS_FOREIGN") || customsDirection == "EXPORT" && Has("CUSTOMS_CR"));
        var destination = (!modification && accepted?.Destination == true) || delivery || Has("RECEPTION") || Has("STORAGE") || Has("INVENTORY_CONTROL") || Has("PICKING") ||
            Has("EXONERATION") || costs.Contains("DestinationCharge") ||
            (customsDirection == "IMPORT" && Has("CUSTOMS_CR") || customsDirection == "EXPORT" && Has("CUSTOMS_FOREIGN"));
        var review = new List<string>();
        if (modality != "MULTIMODAL" && modality != shipment && !(airConsolidation && modality == "LCL") ||
            !OperationsOriginTransport.IsValid(transport, shipment)) review.Add("SHIPMENT_TRANSPORT_CONFLICT");
        if (term is null) review.Add("INCOTERM_UNRESOLVED");
        if (term is ("FAS" or "FOB" or "CFR" or "CIF") && transport != "MARITIME") review.Add("INCOTERM_TRANSPORT_CONFLICT");
        if (direction is not ("IMPORT" or "EXPORT" or "OTHER" or "TRANSITDOMESTIC")) review.Add("OPERATION_TYPE_UNRESOLVED");
        if ((customsDirection is "OTHER" or "TRANSITDOMESTIC") && (Has("CUSTOMS_CR") || Has("CUSTOMS_FOREIGN")))
            review.Add("SERVICE_LOCATION_UNRESOLVED");
        if (accepted is not null)
            review.AddRange(accepted.ReviewReasons.Where(r => r == "UNCLASSIFIED_SERVICE" ||
                r == "SERVICE_LOCATION_UNRESOLVED" && (!inherited ||
                    costs.Any(cost => cost is "PortCharge" or "CustomsCharge" or "AgentCharge" or "Other") ||
                    costs.Contains("InlandTransport") && !pickup && !delivery ||
                    (customsDirection is "OTHER" or "TRANSITDOMESTIC") && (Has("CUSTOMS_CR") || Has("CUSTOMS_FOREIGN")) ||
                    !Has("RECEPTION") && !Has("CUSTOMS_CR") && !Has("CUSTOMS_FOREIGN"))));
        return Resolve(new(1, term, Text("incotermName"), direction, shipment, transport, pol, poe,
            pod, Text("carrierRoute"), Text("pickupAddress"),
            opening["pickupLocations"]?.ToJsonString(), opening["deliveryLocations"]?.ToJsonString(),
            codes, costs, pickup, origin, freight, destination, delivery, delivery || costs.Contains("InlandTransport") || (!modification && accepted?.Inland == true),
            !freight && term is ("CFR" or "CIF"), review.ToArray()) { PodInherited = inherited }, modality);
    }

    public static ResolvedRoutingScope Resolve(QuotedRoutingScope scope, string? modality = null)
    {
        if (scope.SchemaVersion != 1 || scope.Pol is null || scope.Poe is null ||
            scope.Pol.Id == Guid.Empty || scope.Poe.Id == Guid.Empty || scope.Pod?.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(scope.ShipmentMode) || string.IsNullOrWhiteSpace(scope.TransportType) ||
            scope.ReviewReasons is null || scope.ServiceCodes is null || scope.CostDetailTypes is null)
            return Unresolved("INVALID_COMMERCIAL_SCOPE");

        if (scope.Pod is null && CanInheritPod(modality ?? scope.ShipmentMode, scope.ShipmentMode, scope.TransportType))
            scope = scope with { Pod = scope.Poe, PodInherited = true };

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
        string? OriginTeam(RoutingScopePoint from, RoutingScopePoint to) =>
            OperationsOriginRouting.TeamName2027(mode, from.Country, to.Country);
        string? DestinationTeam(string? country) =>
            OperationsOriginRouting.StageCoverage("DESTINATION", mode, country, origin, destination)?.Team;
        void Add(string kind, RoutingScopePoint from, RoutingScopePoint to, string? team)
        {
            if (team is null) review.Add("TEAM_COVERAGE_UNRESOLVED:" + kind);
            stages.Add(new(kind, from, to, team));
        }

        // Freight entails coordination at its departure point, but not pickup tasks.
        if (scope.Origin || scope.International) Add("ORIGIN", pol, pol, OriginTeam(pol, poe));
        if (scope.TracksTransit)
        {
            // Air and road tracking remain within their operational scope, never the maritime pool.
            Add("TRANSIT", pol, poe, scope.TransportType == "MARITIME" ? "Tránsito" : OriginTeam(pol, poe));
        }
        if (onward)
        {
            // Entry is an operational handoff only with evidence of contracted onward service.
            Add("HUB", poe, poe, OperationsOriginRouting.StageCoverage("HUB", mode, entry, origin, entry)?.Team);
            if (OperationsOriginRouting.IsCentralAmericanRoad("FTL", entry, destination))
                Add("REGIONAL", poe, pod, OperationsOriginRouting.TeamName2027("FTL", entry, destination));
            else review.Add("ONWARD_SEGMENT_MODE_UNRESOLVED");
        }
        if (scope.Destination)
        {
            var end = sameCountry || onward ? pod : poe;
            Add("DESTINATION", end, end, DestinationTeam(end.Country));
        }
        if (stages.Count == 0) review.Add("NO_LOCATED_OPERATIONAL_SERVICE");
        var start = scope.ExternalCifImport ? stages.FirstOrDefault(stage => stage.Kind != "TRANSIT") : stages.FirstOrDefault();
        return new(scope, start?.Start, stages.LastOrDefault()?.End, stages.ToArray(),
            review.Count == 0 ? StageKinds.Except(stages.Select(x => x.Kind), StringComparer.Ordinal).ToArray() : [], review.Distinct().ToArray());
    }

    private static RoutingScopePoint Normalize(RoutingScopePoint point) =>
        point with { Country = OperationsOriginRouting.Country(point.Country, point.Name) };
    private static ResolvedRoutingScope Unresolved(string reason) => new(null, null, null, [], [], [reason]);
}
