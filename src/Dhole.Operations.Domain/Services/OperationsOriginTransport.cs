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
