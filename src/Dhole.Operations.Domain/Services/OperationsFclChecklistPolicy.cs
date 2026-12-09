using System.Globalization;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>FCL facts are evaluated against the persisted case, not a manually checked box.</summary>
public static class OperationsFclChecklistPolicy
{
    private static string Text(JsonNode? n) => n?.ToString().Trim() ?? "";
    private static bool Present(JsonNode? n) => Text(n).Length > 0;
    private static bool Id(JsonNode? n) => Guid.TryParse(Text(n), out var id) && id != Guid.Empty;
    private static bool Date(JsonNode? n) => DateOnly.TryParseExact(Text(n), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool PastDate(JsonNode? n, DateTimeOffset now) => DateOnly.TryParseExact(Text(n), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day <= DateOnly.FromDateTime(now.UtcDateTime);
    private static bool Instant(JsonNode? n, out DateTimeOffset instant)
    {
        instant = default;
        return System.Text.RegularExpressions.Regex.IsMatch(Text(n), @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$") &&
            DateTimeOffset.TryParse(Text(n), CultureInfo.InvariantCulture, DateTimeStyles.None, out instant);
    }
    private static bool PastInstant(JsonNode? n, DateTimeOffset now) => Instant(n, out var at) && at <= now;
    public static bool Applies(string? modality, JsonObject data)
    {
        var shipment = Text(data["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return shipment.Equals("FCL", StringComparison.OrdinalIgnoreCase) && OperationsOriginTransport.Normalize(Text(data["transportType"]), "FCL") == "MARITIME";
    }
    public static bool FactAutomatic(string? code) => code is "ORIGIN_2027_CRD" or "ORIGIN_2027_ROUTE" or
        "ORIGIN_2027_MEASUREMENTS" or "ORIGIN_2027_SPACE" or "ORIGIN_2027_CUTOFF" or "ORIGIN_2027_SI" or
        "ORIGIN_2027_VGM" or "ORIGIN_2027_CY" or "ORIGIN_2027_STUFFING";
    public static bool TerminalDelivered(JsonObject data, DateTimeOffset now) =>
        Instant(data["cutoffCyAt"], out _) && PastInstant(data["terminalDeliveredAt"], now);
    public static bool CurrentFacts(string? code, JsonObject data, DateTimeOffset now) => code switch
    {
        "ORIGIN_2027_CRD" => Date(data["cargoReadyDate"]),
        "ORIGIN_2027_ROUTE" => new[] { "pol", "poe", "pod" }.All(k => Present(data[k]) && Id(data[k + "CatalogId"])),
        "ORIGIN_2027_MEASUREMENTS" => int.TryParse(Text(data["packageCount"]), out var count) && count > 0 &&
            OperationsCargoMeasurements.Positive(data["volumeCbm"]) is not null && OperationsCargoMeasurements.Positive(data["actualWeightKg"]) is not null,
        "ORIGIN_2027_SPACE" => OperationsOriginBookingPolicy.HasBookingData(Text(data["bookingNumber"]), Text(data["bookingConfirmedDate"])) &&
            PastDate(data["bookingConfirmedDate"], now),
        "ORIGIN_2027_CUTOFF" => new[] { "cutoffSiAt", "cutoffVgmAt", "cutoffCyAt" }.All(k => Instant(data[k], out _)),
        "ORIGIN_2027_SI" => Instant(data["cutoffSiAt"], out _) && PastInstant(data["siSentAt"], now),
        "ORIGIN_2027_VGM" => Instant(data["cutoffVgmAt"], out _) && PastInstant(data["vgmSentAt"], now),
        "ORIGIN_2027_CY" => TerminalDelivered(data, now),
        "ORIGIN_2027_STUFFING" => OperationsFtlChecklistPolicy.EquipmentReady(data) &&
            data["equipmentUnits"] is JsonArray units && units.All(u => u is JsonObject row &&
                Present(row["sealNumber"]) && PastDate(row["equipmentLoadedDate"], now)),
        _ => true
    };
}
