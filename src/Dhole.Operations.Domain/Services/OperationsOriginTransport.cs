using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dhole.Operations.Domain.Services;

/// <summary>Shared execution classification, matching supported manual opening combinations.</summary>
public static class OperationsOriginTransport
{
    public static string Normalize(string? value, string? shipment) =>
        value?.Trim().ToUpperInvariant() switch
        {
            "MARITIME" or "SEA" or "OCEAN" or "MARÍTIMO" or "MARITIMO" => "MARITIME",
            "AIR" or "AÉREO" or "AEREO" => "AIR",
            "ROAD" or "LAND" or "TERRESTRE" => "ROAD",
            "MULTIMODAL" => "MULTIMODAL",
            _ => shipment?.Trim().ToUpperInvariant() switch
            {
                "FCL" or "LCL" => "MARITIME", "FTL" or "LTL" => "ROAD", "AIR" or "AIRCONSOL" => "AIR",
                "MULTIMODAL" => "MULTIMODAL", _ => ""
            }
        };

    /// <summary>Convert the accepted commercial mode to the supported execution profile.
    /// AirConsol is a Pricing alias, not an independent maritime consolidation.
    /// An explicit Air + LCL combination also uses the air execution profile.
    /// Do not silently reinterpret contradictory or unsupported explicit transport.</summary>
    public static (string Transport, string Shipment) AcceptedExecution(string? explicitTransport, string? quotedMode)
    {
        var mode = quotedMode?.Trim().ToUpperInvariant() ?? "";
        var explicitCode = string.IsNullOrWhiteSpace(explicitTransport) ? null : Normalize(explicitTransport, null);
        if (explicitCode == "") throw new InvalidOperationException("Unsupported explicit accepted quote transport.");
        var transport = explicitCode ?? Normalize(null, mode);
        if (transport == "AIR" && mode is ("AIR" or "AIRCONSOL" or "LCL"))
            return ("AIR", "AIR");
        if (transport == "MULTIMODAL" && mode == "MULTIMODAL")
            return (transport, mode); // legacy mode; itinerary remains authoritative
        if (!IsValid(transport, mode))
            throw new InvalidOperationException("Accepted quote transport and shipment do not match a supported execution profile.");
        return (transport, mode);
    }

    // Legacy Air-LCL used the same commercial code as sea LCL. Require
    // independent route and freight evidence; explicit transport always wins.
    public static string? QuotedTransport(JsonElement quote)
    {
        static JsonElement Get(JsonElement e, string key) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : default;
        static string? Text(JsonElement e, string key) =>
            Get(e, key).ValueKind == JsonValueKind.String ? Get(e, key).GetString() : null;
        static bool Airport(string? name) => Regex.IsMatch(name ?? "", @"\([A-Z]{3}\)\s*$");
        var explicitTransport = Text(quote, "transportType");
        if (!string.Equals(Text(quote, "shipmentMode"), "Lcl", StringComparison.OrdinalIgnoreCase)) return explicitTransport;
        if ((Guid.TryParse(Text(quote, "consolidationId"), out var id) && id != Guid.Empty) ||
            (Get(quote, "consolidationNumber").ValueKind == JsonValueKind.Number &&
             Get(quote, "consolidationNumber").TryGetInt32(out var number) && number > 0)) return explicitTransport;
        var route = Get(quote, "route");
        var lines = Get(quote, "costLines");
        if (lines.ValueKind == JsonValueKind.Array && lines.EnumerateArray().Any(line => Regex.IsMatch(Text(line, "notes") ?? "",
            @"LCL\s*PROPIO|ConsolidadoId:|Fuente LCL:\s*Propio", RegexOptions.IgnoreCase))) return explicitTransport;
        // Legacy Pricing published MARITIME for Air-LCL if the label lacked "(IATA)".
        // Two explicit persisted airport terminal codes plus distinct route IDs are stronger evidence.
        static bool AirportCode(string? code) => (code ?? "").Split('_').Contains("APT", StringComparer.OrdinalIgnoreCase);
        if ((string.IsNullOrWhiteSpace(explicitTransport) || Normalize(explicitTransport, null) == "MARITIME") &&
            AirportCode(Text(route, "polCode")) && AirportCode(Text(route, "poeCode")) &&
            Guid.TryParse(Text(route, "polId"), out var pol) && pol != Guid.Empty &&
            Guid.TryParse(Text(route, "poeId"), out var poe) && poe != Guid.Empty && pol != poe)
            return "AIR";
        if (!string.IsNullOrWhiteSpace(explicitTransport)) return explicitTransport;
        if (!Airport(Text(route, "polName")) || !Airport(Text(route, "poeName")) || lines.ValueKind != JsonValueKind.Array) return null;
        var freight = lines.EnumerateArray().Where(line =>
            string.Equals(Text(line, "costDetailType"), "Freight", StringComparison.OrdinalIgnoreCase)).ToArray();
        return freight.Length > 0 && freight.All(line =>
            Text(line, "chargeBasis") is ("PerKg" or "PerLb" or "Per100Kg") &&
            Get(line, "quantity").ValueKind == JsonValueKind.Number &&
            Get(line, "quantity").TryGetDecimal(out var q) && q > 0) ? "AIR" : null;
    }

    public static string? ComparableShipment(string? shipment, string? transport)
    {
        var code = shipment?.Trim().ToUpperInvariant();
        return Normalize(transport, code) == "AIR" && code is ("AIR" or "AIRCONSOL" or "LCL")
            ? "AIR" : code;
    }

    public static bool IsValid(string transport, string shipment) => transport switch
    {
        "MARITIME" => shipment is "FCL" or "LCL",
        "AIR" => shipment == "AIR",
        "ROAD" => shipment is "FTL" or "LTL",
        "MULTIMODAL" => shipment is "FCL" or "LCL" or "FTL" or "LTL",
        _ => false
    };

    public static string Modality(string transport, string shipment) => transport == "MULTIMODAL" ? "MULTIMODAL" : shipment;
    public static string Terminal(string transport) => transport switch { "AIR" => "APT", "ROAD" => "SD", _ => "CY" };
    public static bool UsesMaritimeCarrier(string transport, string shipment, string? consolidationType) =>
        (transport is "MARITIME" or "MULTIMODAL") &&
        (shipment == "FCL" || (shipment == "LCL" && consolidationType == "OWN"));
    public static bool UsesPod(string transport) => transport != "AIR";
    public static bool IsMaritimeIncoterm(string? term) => term?.Trim().ToUpperInvariant() is "FAS" or "FOB" or "CFR" or "CIF";
}
