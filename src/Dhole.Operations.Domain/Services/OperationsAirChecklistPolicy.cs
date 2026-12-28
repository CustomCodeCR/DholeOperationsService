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
    private static bool PastDate(JsonNode? value) => DateOnly.TryParseExact(Text(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d <= DateOnly.FromDateTime(DateTime.UtcNow);
    private static bool Instant(JsonNode? value) => OperationsOriginDetails.ValidCutoffInstant(Text(value));
    private static bool PastInstant(JsonNode? value) => Instant(value) && DateTimeOffset.TryParse(Text(value), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) && t <= DateTimeOffset.UtcNow;
    public static bool Applies(string? modality, JsonObject opening)
    {
        var shipment = Text(opening["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return (shipment.ToUpperInvariant() is "AIR" or "AIRCONSOL" or "LCL") &&
            OperationsOriginTransport.Normalize(Text(opening["transportType"]), shipment.ToUpperInvariant()) == "AIR";
    }

    public static void FillItineraryDates(JsonObject data, IEnumerable<OperationsItineraryLeg> legs)
    {
        var (departure, arrival) = OperationsItineraryCalendarPolicy.OriginLegs(data, legs);
        if (OperationsItineraryCalendarPolicy.Date(Text(data["etm"])) is null && departure is not null)
            data["etm"] = OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(departure.EstimatedDepartureAtUtc, departure.EstimatedDepartureOffsetMinutes));
        if (OperationsItineraryCalendarPolicy.Date(Text(data["eta"])) is null && arrival is not null)
            data["eta"] = OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(arrival.EstimatedArrivalAtUtc, arrival.EstimatedArrivalOffsetMinutes));
    }

    public const string DocumentReview = "ORIGIN_2027_ORIGIN_DOCUMENTS";

    public static bool PickupApplies(JsonObject data, IEnumerable<OperationsChecklistPolicy.Service> services) =>
        Text(data["incoterm"]).Equals("EXW", StringComparison.OrdinalIgnoreCase) ||
        services.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.Code, s.Name)) ||
        new[] { "serviceSelections", "services" }.Any(key => data[key] is JsonArray rows && rows.Any(row =>
            row is JsonObject item ? OperationsOpeningDraftPolicy.IsPickupService(Text(item["code"]), Text(item["label"]), Text(item["name"]), Text(item["serviceCode"]), Text(item["serviceName"])) :
                OperationsOpeningDraftPolicy.IsPickupService(Text(row))));

    private static bool Documents(IReadOnlyCollection<OperationsDocument> docs, params string[] types) =>
        types.All(type => OperationsFtlChecklistPolicy.DocumentReady(docs, type));
    public static bool AutomaticOnly(string? code) => code is "ORIGIN_2027_AER_01" or "ORIGIN_2027_FLIGHT" or
        "ORIGIN_2027_MEASUREMENTS" or "ORIGIN_2027_AER_05" or
        "ORIGIN_2027_CUTOFF" or "ORIGIN_2027_AER_08" or "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER";
    public static bool FactAutomatic(string? code) => AutomaticOnly(code) && code is not ("ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER");
    public static bool NeedsEvidence(string? code) => code is "ORIGIN_2027_AER_10" or "ORIGIN_2027_AER_11";
    public static bool CurrentFacts(string? code, JsonObject data, IReadOnlyCollection<OperationsDocument> docs, IEnumerable<OperationsChecklistPolicy.Service>? services = null) => code switch
    {
        "ORIGIN_2027_AER_01" => (PastDate(data["airCargoReceivedDate"]) || PastDate(data["warehouseEntryDate"])) &&
            (!PickupApplies(data, services ?? []) || PastDate(data["actualPickupDate"])) &&
            (!(Id(data["warehouseId"]) || Present(data["warehouseAddress"]) ||
                OperationsOpeningDraftPolicy.RequiresManualWarehouse("AIR", Text(data["incoterm"]), 9) ||
                services?.Any(s => s.Code.Trim().ToUpperInvariant() is "STORAGE" or "WAREHOUSE" or "BONDED_WAREHOUSE") == true) ||
                PastDate(data["warehouseEntryDate"])),
        "ORIGIN_2027_FLIGHT" => Id(data["airlineId"]) && Present(data["bookingNumber"]) &&
            PastDate(data["bookingConfirmedDate"]) && True(data["spaceConfirmed"]),
        "ORIGIN_2027_MEASUREMENTS" => Positive(data["actualWeightKg"]) is not null &&
            Positive(data["volumeCbm"]) is not null && int.TryParse(Text(data["packageCount"]), out var packages) && packages > 0,
        "ORIGIN_2027_AER_05" => Boolean(data["isImo"]) && (!True(data["isImo"]) ||
            (Present(data["airRestrictions"]) && True(data["airDgAccepted"]) && Documents(docs, "MSDS", "DG_ACCEPTANCE"))),
        "ORIGIN_2027_CUTOFF" => OperationsItineraryCalendarPolicy.Date(Text(data["etm"])) is not null &&
            OperationsItineraryCalendarPolicy.Date(Text(data["eta"])) is not null &&
            (Instant(data["cutoffSiAt"]) || Instant(data["sharedScheduleDocumentCutoffAt"])) &&
            (Instant(data["airCargoCutoffAt"]) || Instant(data["cargoCutoffAt"]) || Instant(data["sharedScheduleCargoCutoffAt"])),
        "ORIGIN_2027_AER_08" => PastInstant(data["terminalDeliveredAt"]) && True(data["airTerminalAccepted"]),
        _ => true
    };
}
