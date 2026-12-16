using System.Globalization;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Persisted maritime facts; LCL does not require FCL equipment or dimensions.</summary>
public static class OperationsMaritimeChecklistPolicy
{
    private static string Text(JsonNode? n) => n?.ToString().Trim() ?? "";
    private static bool Present(JsonNode? n) => Text(n).Length > 0;
    private static bool Date(JsonNode? n, out DateOnly date) => DateOnly.TryParseExact(Text(n), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    private static bool Past(JsonNode? n, DateTimeOffset now) => Date(n, out var date) && date <= DateOnly.FromDateTime(now.UtcDateTime);
    private static bool True(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var value) && value;
    private static bool Warehouse(JsonObject data, DateTimeOffset now) =>
        Past(data["warehouseEntryDate"], now) && (Present(data["warehouseId"]) || Present(data["whsName"])) &&
        (Present(data["warehouseEntryNumber"]) || Present(data["warehouseReceiptReference"]));
    private static bool Linked(JsonObject data) => (Guid.TryParse(Text(data["consolidationId"]), out var id) && id != Guid.Empty) ||
        (Guid.TryParse(Text(data["sharedItineraryId"]), out var itineraryId) && itineraryId != Guid.Empty) ||
        (int.TryParse(Text(data["consolidationNumber"]), out var number) && number > 0);
    private static bool Consolidation(JsonObject data) => Text(data["consolidationType"]).ToUpperInvariant() switch
    {
        "EXTERNAL" => Present(data["externalConsolidationReference"]),
        "OWN" => Linked(data),
        "" => Linked(data),
        _ => false
    };
    private static bool Closed(JsonObject data, DateTimeOffset now) => Consolidation(data) && Warehouse(data, now) &&
        Past(data["actualConsolidationDate"], now) && Date(data["warehouseEntryDate"], out var received) &&
        Date(data["actualConsolidationDate"], out var closed) && closed >= received;

    public static bool LclApplies(string? modality, JsonObject data)
    {
        var shipment = Text(data["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return shipment.Equals("LCL", StringComparison.OrdinalIgnoreCase) &&
            OperationsOriginTransport.Normalize(Text(data["transportType"]), "LCL") == "MARITIME";
    }
    public static bool Applies(string? modality, JsonObject data) => LclApplies(modality, data) || OperationsFclChecklistPolicy.Applies(modality, data);
    public static bool FactAutomatic(string? code, string? modality, JsonObject data) => LclApplies(modality, data)
        ? code is "ORIGIN_2027_ORIGIN_DOCUMENTS" or "ORIGIN_2027_CRD" or "ORIGIN_2027_ROUTE" or "ORIGIN_2027_MEASUREMENTS" or "ORIGIN_2027_SPACE" or "ORIGIN_2027_CUTOFF"
            or "ORIGIN_WEIGHT" or "ORIGIN_PLANNING" or "ORIGIN_BOOKING" or "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER"
            or "ORIGIN_2027_WAREHOUSE" or "CONSOLIDATION" or "ORIGIN_2027_CONSOLIDATION_CLOSE" or "ORIGIN_2027_STACKABILITY" or "ORIGIN_2027_LCL_CHARGEABLE_WEIGHT"
        : OperationsFclChecklistPolicy.FactAutomatic(code);

    public static bool CurrentFacts(string? code, string? modality, JsonObject data, DateTimeOffset now,
        bool hasShippingOrder = false, bool departureConfirmed = false, bool prealertQueued = false, bool transferred = false)
    {
        if (!LclApplies(modality, data)) return OperationsFclChecklistPolicy.CurrentFacts(code, data, now, hasShippingOrder, departureConfirmed, prealertQueued, transferred);
        return code switch
        {
            "ORIGIN_2027_ORIGIN_DOCUMENTS" => Present(data["hblNumber"]) && (Text(data["consolidationType"]).Equals("EXTERNAL", StringComparison.OrdinalIgnoreCase) || Present(data["mblNumber"])),
            "ORIGIN_2027_CRD" => Date(data["cargoReadyDate"], out _) || Warehouse(data, now),
            "ORIGIN_2027_WAREHOUSE" => Warehouse(data, now),
            "CONSOLIDATION" => Consolidation(data) && Warehouse(data, now),
            "ORIGIN_2027_CONSOLIDATION_CLOSE" => Closed(data, now),
            "ORIGIN_2027_CUTOFF" => Date(data["consolidationCutoffDate"], out _) || Closed(data, now),
            "ORIGIN_2027_STACKABILITY" => data["stackable"] is JsonValue stackable && stackable.TryGetValue<bool>(out _),
            "ORIGIN_2027_SPACE" => True(data["spaceConfirmed"]) || OperationsFclChecklistPolicy.CurrentFacts(code, data, now),
            "ORIGIN_2027_LCL_CHARGEABLE_WEIGHT" => OperationsCargoMeasurements.Positive(data["actualWeightKg"]) is not null && OperationsCargoMeasurements.Positive(data["volumeCbm"]) is not null,
            _ => OperationsFclChecklistPolicy.CurrentFacts(code, data, now, hasShippingOrder, departureConfirmed, prealertQueued, transferred)
        };
    }
    public static string? NextStatus(string? current, bool departed, string? modality, JsonObject data, DateTimeOffset now, bool hasShippingOrder = false)
    {
        if (!LclApplies(modality, data)) return OperationsFclChecklistPolicy.NextStatus(current, departed, data, now, hasShippingOrder);
        if (departed) return null;
        if (OperationsOriginBookingPolicy.CanAdvance(current, false) && OperationsFclChecklistPolicy.BookingReady(data, now, hasShippingOrder)) return "BOOKING_READY";
        if (current is null or "ORIGIN_COORDINATION" or "CARGO_PICKUP")
            return Warehouse(data, now) ? "ORIGIN_WAREHOUSE" : null;
        return null;
    }
}
