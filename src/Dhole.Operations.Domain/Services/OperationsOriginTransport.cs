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
