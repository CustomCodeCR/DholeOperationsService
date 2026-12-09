using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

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
        "ORIGIN_2027_MEASUREMENTS" or "ORIGIN_2027_ORIGIN_DOCUMENTS" or "ORIGIN_2027_SPACE" or "ORIGIN_2027_CUTOFF" or "ORIGIN_2027_SI" or
        "ORIGIN_2027_VGM" or "ORIGIN_2027_CY" or "ORIGIN_2027_STUFFING" or "ORIGIN_WEIGHT" or "ORIGIN_PLANNING" or "ORIGIN_BOOKING" or "EQUIPMENT" or "ORIGIN_2027_ON_BOARD" or "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER";
    public static bool DepartureConfirmed(OperationsOriginProgress? progress, DateTimeOffset now) =>
        progress?.ActualDepartureAtUtc is DateTimeOffset date && date <= now && progress.DepartureEventId.HasValue &&
        (progress.DepartureSource == "MANUAL_DATE" || progress.EvidenceStorageFileId.HasValue);
    public static bool HandoffReady(IEnumerable<OperationsChecklistPolicy.Rule> rules, IEnumerable<OperationsCaseTask> tasks) =>
        OperationsStageChecklistPolicy.Pending(rules, tasks, "ORIGIN_2027_HANDOVER").Length == 0;
    public static bool TerminalDelivered(JsonObject data, DateTimeOffset now) =>
        Instant(data["cutoffCyAt"], out _) && PastInstant(data["terminalDeliveredAt"], now);
    public static bool HasShippingOrder(IEnumerable<OperationsDocument> documents, Guid stageId) => documents.Any(d =>
        d.AccessClass == OperationsDocumentPolicy.Operational && (d.DocumentDepartmentCode == "COORDINACION_ORIGEN" || (d.DocumentDepartmentCode is null && d.OwnerStageId == stageId)) &&
        OperationsOriginBookingPolicy.IsShippingOrder(d.DocumentTypeCode) && d.Status is ("APPROVED" or "PENDING_REVIEW"));
    public static bool EquipmentIdentified(JsonObject data)
    {
        if (OperationsOriginDetails.ExpectedEquipmentCount(data) is not int count || data["equipmentUnits"] is not JsonArray units || units.Count != count) return false;
        var refs = units.Select(u => u is JsonObject row ? Text(row["containerNumber"]) : "").ToArray();
        return refs.All(r => r.Length > 0) && refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() == count;
    }
    public static bool BookingReady(JsonObject data, DateTimeOffset now, bool hasShippingOrder = false) =>
        OperationsOriginBookingPolicy.HasBookingData(Text(data["bookingNumber"]), Text(data["bookingConfirmedDate"])) &&
        PastDate(data["bookingConfirmedDate"], now) && (hasShippingOrder || PastDate(data["shippingOrderDate"], now));
    public static string? NextStatus(string? current, bool departed, JsonObject data, DateTimeOffset now, bool hasShippingOrder = false)
    {
        if (departed || !BookingReady(data, now, hasShippingOrder)) return null;
        if (OperationsOriginBookingPolicy.CanAdvance(current, false)) return "BOOKING_READY";
        return current == "BOOKING_READY" && TerminalDelivered(data, now) ? "PORT_OF_LOADING" : null;
    }
    public static bool CurrentFacts(string? code, JsonObject data, DateTimeOffset now, bool hasShippingOrder = false, bool departureConfirmed = false, bool prealertQueued = false, bool transferred = false) => code switch
    {
        "ORIGIN_2027_CRD" => Date(data["cargoReadyDate"]),
        // Historical accepted routes can have persisted labels without catalog IDs.
        "ORIGIN_2027_ROUTE" => new[] { "pol", "poe", "pod" }.All(k => Present(data[k])),
        "ORIGIN_WEIGHT" => OperationsCargoMeasurements.Positive(data["actualWeightKg"]) is not null,
        "ORIGIN_PLANNING" => OperationsOriginTransitDuration.Calculate(Text(data["etm"]), Text(data["eta"])).State == "CALCULATED",
        "ORIGIN_BOOKING" => BookingReady(data, now, hasShippingOrder),
        "ORIGIN_2027_ON_BOARD" or "ORIGIN_DEPARTURE" => departureConfirmed,
        "ORIGIN_2027_PREALERT" => prealertQueued,
        "ORIGIN_2027_HANDOVER" => transferred,
        "EQUIPMENT" => EquipmentIdentified(data),
        "ORIGIN_2027_MEASUREMENTS" => int.TryParse(Text(data["packageCount"]), out var count) && count > 0 &&
            OperationsCargoMeasurements.Positive(data["volumeCbm"]) is not null && OperationsCargoMeasurements.Positive(data["actualWeightKg"]) is not null,
        "ORIGIN_2027_ORIGIN_DOCUMENTS" => Present(data["hblNumber"]) || Present(data["mblNumber"]),
        "ORIGIN_2027_SPACE" => OperationsOriginBookingPolicy.HasBookingData(Text(data["bookingNumber"]), Text(data["bookingConfirmedDate"])) &&
            PastDate(data["bookingConfirmedDate"], now),
        "ORIGIN_2027_CUTOFF" => new[] { "cutoffSiAt", "cutoffVgmAt", "cutoffCyAt" }.All(k => Instant(data[k], out _)),
        "ORIGIN_2027_SI" => Instant(data["cutoffSiAt"], out _) && PastInstant(data["siSentAt"], now),
        "ORIGIN_2027_VGM" => Instant(data["cutoffVgmAt"], out _) && PastInstant(data["vgmSentAt"], now),
        "ORIGIN_2027_CY" => TerminalDelivered(data, now),
        "ORIGIN_2027_STUFFING" => EquipmentIdentified(data) &&
            data["equipmentUnits"] is JsonArray units && units.All(u => u is JsonObject row &&
                Present(row["sealNumber"]) && PastDate(row["equipmentLoadedDate"], now)),
        _ => true
    };
}
