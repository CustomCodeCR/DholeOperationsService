using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Air origin completion depends on current shared operational facts, not checked boxes alone.</summary>
public static class OperationsAirChecklistPolicy
{
    private static string Text(JsonNode? value) => value?.ToString().Trim() ?? "";
    private static bool Present(JsonNode? value) => Text(value).Length > 0;
    private static bool Id(JsonNode? value) => Guid.TryParse(Text(value), out var id) && id != Guid.Empty;
    private static bool Boolean(JsonNode? value) => value is JsonValue v && v.TryGetValue<bool>(out _);
    private static bool True(JsonNode? value) => value is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static decimal? Positive(JsonNode? value) => OperationsCargoMeasurements.Positive(value);
    private static bool Date(JsonNode? value) => DateOnly.TryParseExact(Text(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool PastDate(JsonNode? value) => DateOnly.TryParseExact(Text(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d <= DateOnly.FromDateTime(DateTime.UtcNow);
    private static bool Instant(JsonNode? value) => System.Text.RegularExpressions.Regex.IsMatch(Text(value), @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$") && DateTimeOffset.TryParse(Text(value), CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool PastInstant(JsonNode? value) => Instant(value) && DateTimeOffset.TryParse(Text(value), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && t <= DateTimeOffset.UtcNow;
    public static bool Applies(string? modality, JsonObject opening)
    {
        var shipment = Text(opening["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return (shipment.ToUpperInvariant() is "AIR" or "AIRCONSOL") &&
            OperationsOriginTransport.Normalize(Text(opening["transportType"]), shipment.ToUpperInvariant()) == "AIR";
    }

    public static decimal? VolumetricWeightKg(JsonObject data)
    {
        var volume = Positive(data["volumeCbm"]);
        var divisor = Positive(data["airVolumetricDivisor"]);
        if (volume is null || divisor is null || divisor < 1 || divisor > 1_000_000m) return null;
        return volume.Value * 1_000_000m / divisor.Value;
    }

    private static bool PickupContracted(JsonObject data) =>
        Text(data["incoterm"]).Equals("EXW", StringComparison.OrdinalIgnoreCase) ||
        new[] { "serviceSelections", "services" }.Any(key => data[key] is JsonArray rows && rows.Any(row =>
            row is JsonObject item ? OperationsOpeningDraftPolicy.IsPickupService(Text(item["code"]), Text(item["label"]), Text(item["name"]), Text(item["serviceCode"]), Text(item["serviceName"])) :
                OperationsOpeningDraftPolicy.IsPickupService(Text(row))));
    private static bool Documents(IReadOnlyCollection<OperationsDocument> docs, params string[] types) =>
        types.All(type => OperationsFtlChecklistPolicy.DocumentReady(docs, type));
    public static bool AutomaticOnly(string? code) => code is "ORIGIN_2027_AER_01" or "ORIGIN_2027_FLIGHT" or
        "ORIGIN_2027_MEASUREMENTS" or "ORIGIN_2027_CHARGEABLE_WEIGHT" or "ORIGIN_2027_AER_05" or
        "ORIGIN_2027_CUTOFF" or "ORIGIN_2027_AER_08" or "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER";
    public static bool FactAutomatic(string? code) => AutomaticOnly(code) && code is not ("ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER");
    public static bool NeedsEvidence(string? code) => code is "ORIGIN_2027_ORIGIN_DOCUMENTS" or "ORIGIN_2027_AER_10" or "ORIGIN_2027_AER_11";
    public static bool CurrentFacts(string? code, JsonObject data, IReadOnlyCollection<OperationsDocument> docs) => code switch
    {
        "ORIGIN_2027_AER_01" => PastDate(data["airCargoReceivedDate"]) &&
            (!PickupContracted(data) || ((Present(data["pickupAddress"]) || data["pickupLocations"] is JsonArray {Count: > 0}) &&
                Present(data["airPickupProvider"]) && Date(data["plannedPickupDate"]) && PastDate(data["actualPickupDate"]))) &&
            (!Id(data["warehouseId"]) || PastDate(data["warehouseEntryDate"])),
        "ORIGIN_2027_FLIGHT" => Id(data["airlineId"]) && Present(data["airline"]) && Present(data["bookingNumber"]) &&
            PastDate(data["bookingConfirmedDate"]) && True(data["spaceConfirmed"]) && (Present(data["flight"]) || Present(data["mawb"])),
        "ORIGIN_2027_MEASUREMENTS" => Positive(data["actualWeightKg"]) is not null &&
            Positive(data["cargoLengthCm"]) is not null && Positive(data["cargoWidthCm"]) is not null && Positive(data["cargoHeightCm"]) is not null &&
            Positive(data["volumeCbm"]) is not null && int.TryParse(Text(data["packageCount"]), out var packages) && packages > 0,
        "ORIGIN_2027_CHARGEABLE_WEIGHT" => VolumetricWeightKg(data) is decimal volumetric &&
            Positive(data["actualWeightKg"]) is decimal real && Positive(data["airChargeableWeightKg"]) is decimal chargeable &&
            chargeable >= Math.Max(real, volumetric) && Present(data["airWeightBasis"]),
        "ORIGIN_2027_AER_05" => Boolean(data["isImo"]) && (!True(data["isImo"]) ||
            (Present(data["airRestrictions"]) && True(data["airDgAccepted"]) && Documents(docs, "MSDS", "DG_ACCEPTANCE"))),
        "ORIGIN_2027_CUTOFF" => Present(data["flight"]) && Id(data["polCatalogId"]) && Id(data["poeCatalogId"]) &&
            Instant(data["etm"]) && Instant(data["eta"]) && OperationsOriginTransitDuration.Calculate(Text(data["etm"]), Text(data["eta"])).State == "CALCULATED" &&
            Instant(data["cutoffSiAt"]) && Instant(data["airCargoCutoffAt"]),
        "ORIGIN_2027_ORIGIN_DOCUMENTS" => Present(data["hawb"]) && Present(data["mawb"]) &&
            Documents(docs, "HAWB", "MAWB", "SHIPPING_INSTRUCTIONS", "COMMERCIAL_INVOICE", "PACKING_LIST"),
        "ORIGIN_2027_AER_08" => PastInstant(data["terminalDeliveredAt"]) && True(data["airTerminalAccepted"]),
        _ => true
    };
}
