using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Only generated rules with an exact, persisted and audited operational
/// counterpart are automatic. Presence of unrelated data is not proof of work.</summary>
public static class OperationsGeneratedChecklistEvidence
{
    public static readonly string[] Actions = [
        "operations.aperture.validation.reviewed", "operations.origin.details.updated",
        "operations.origin.route.updated", "operations.origin.status.changed",
        "operations.itinerary.estimates.updated", "operations.origin.planning.updated", "operations.document.registered",
        "operations.document.reviewed", "operations.checklist.completion.changed", "operations.transit.tracking.recorded", "operations.tracking-number.updated"
    ];

    public static bool Supports(string? code) => code is
        "ORIGIN_2027_USA_PRO" or "OPENING_REVIEW" or "ORIGIN_2027_CRD" or "ORIGIN_2027_ROUTE" or
        "ORIGIN_2027_TER_01" or "ORIGIN_2027_TER_03" or "ORIGIN_2027_ROAD_CARRIER" or "ORIGIN_2027_WAREHOUSE" or "ORIGIN_2027_STACKABILITY" or "ORIGIN_2027_SPACE" or "EQUIPMENT" or "CONSOLIDATION" or
        "TRANSIT_2027_ESTIMATES" or "TRANSIT_2027_ARRIVAL_NOTICE" or "TRANSIT_2027_HANDOVER" or
        "TRANSIT_TRACKING" or "TRANSIT_2027_ITINERARY" or "DOC_2027_SEA_DRAFT";

    private static JsonObject? Parse(string? json)
    {
        try { return json is null ? null : JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonNode? value) => value is JsonValue v &&
        v.TryGetValue<string>(out var s) ? s?.Trim() : null;
    private static bool Present(JsonNode? value) => !string.IsNullOrWhiteSpace(Text(value));
    private static bool Flag(JsonNode? value) => value is JsonValue v && v.TryGetValue<bool>(out _);
    private static bool True(JsonNode? value) => value is JsonValue v && v.TryGetValue<bool>(out var result) && result;
    private static bool Date(JsonNode? value) => DateOnly.TryParseExact(Text(value), "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool Id(JsonNode? value, out Guid id) => Guid.TryParse(Text(value), out id) && id != Guid.Empty;

    public static bool Matches(string? code, string action, string? beforeJson, string? afterJson,
        JsonObject opening, string stageStatus, IReadOnlyCollection<OperationsItineraryLeg> legs,
        IReadOnlyCollection<OperationsDocument> documents)
    {
        var after = Parse(afterJson);
        if (after is null) return false;
        var before = Parse(beforeJson);
        bool Changed(params string[] keys) => keys.Any(key => !JsonNode.DeepEquals(before?[key], after[key]));
        bool Details(params string[] keys) => action == "operations.origin.details.updated" && Changed(keys);
        bool Document(string department, string[] types, bool approval)
        {
            if (action != (approval ? "operations.document.reviewed" : "operations.document.registered") ||
                !Id(after["documentId"], out var id)) return false;
            if (approval && Text(after["decision"]) != "APPROVED") return false;
            return documents.Any(d => d.Id == id && d.AccessClass == OperationsDocumentPolicy.Operational &&
                d.DocumentDepartmentCode == department && types.Contains(d.DocumentTypeCode, StringComparer.Ordinal) &&
                (approval ? d.Status == "APPROVED" : d.Status is "PENDING_REVIEW" or "APPROVED"));
        }
        // TER-06 reuses the existing equipment rule and its audited evidence.
        bool FtlEquipmentRecorded()
        {
            if (Text(opening["shipmentType"])?.ToUpperInvariant() != "FTL" ||
                OperationsOriginTransport.Normalize(Text(opening["transportType"]), "FTL") != "ROAD" ||
                !Details("equipment") || opening["equipmentUnits"] is not JsonArray units ||
                !JsonNode.DeepEquals(after["equipment"], units) ||
                OperationsOriginDetails.ExpectedEquipmentCount(opening) is not int count || units.Count != count ||
                opening["equipment"] is not JsonArray groups ||
                !groups.All(g => g is JsonObject row && Id(row["equipmentCatalogId"], out _))) return false;
            var refs = units.Select(u => u is JsonObject row ? Text(row["containerNumber"]) : null).ToArray();
            return refs.All(r => !string.IsNullOrWhiteSpace(r)) &&
                refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() == count;
        }

        bool Road() => OperationsFtlChecklistPolicy.Applies(null, opening);
        bool Maritime() => OperationsOriginTransport.Normalize(Text(opening["transportType"]), Text(opening["shipmentType"]) ?? "") == "MARITIME" || legs.Any(l => l.TransportCode == "MARITIME");
        bool Same(params string[] keys) => keys.All(k => JsonNode.DeepEquals(after[k], opening[k]));
        bool RoadProvider() => Id(opening["roadCarrierId"], out _) && Present(opening["roadCarrierReference"]);
        return code switch
        {
            "ORIGIN_2027_USA_PRO" => new[] { "proNumber", "roadWaybillNumber", "tracking" }
                .Any(key => (Details(key) || key == "tracking" && action == "operations.tracking-number.updated" && Changed(key)) && Present(opening[key]) && Same(key)),
            "OPENING_REVIEW" => stageStatus == "COMPLETED" &&
                action == "operations.aperture.validation.reviewed" && True(after["approved"]),
            "EQUIPMENT" => FtlEquipmentRecorded(),
            "CONSOLIDATION" => Road() && OperationsFtlChecklistPolicy.ConsolidationReady(opening) &&
                ((Details("whs", "warehouseEntryNumber", "warehouseEntryDate", "warehouseReceivedPackageCount", "warehouseReceptionNotes", "consolidationType", "externalConsolidationReference", "actualConsolidationDate") &&
                    Same("warehouseEntryNumber", "warehouseEntryDate", "warehouseReceivedPackageCount", "actualConsolidationDate")) ||
                 (action == "operations.origin.planning.updated" && Changed("consolidation") && JsonNode.DeepEquals(after["consolidation"], opening["consolidationReference"]))),
            "ORIGIN_2027_ROAD_CARRIER" => Road() && Details("roadCarrier", "roadReservationReference", "roadReservationConfirmedDate", "roadCapacityConfirmed") &&
                RoadProvider() && Present(opening["roadReservationReference"]) && Date(opening["roadReservationConfirmedDate"]) &&
                True(opening["roadCapacityConfirmed"]) && JsonNode.DeepEquals(after["roadCarrier"], opening["roadCarrierId"]) &&
                Same("roadReservationReference", "roadReservationConfirmedDate", "roadCapacityConfirmed"),
            "ORIGIN_2027_TER_01" => Road() && Details("roadRouteConfirmed") && True(opening["roadRouteConfirmed"]) &&
                Same("roadRouteConfirmed") && OperationsFtlChecklistPolicy.RouteReady(opening),
            "ORIGIN_2027_TER_03" => Road() && Details("plannedPickupDate", "roadCarrier") && Date(opening["plannedPickupDate"]) &&
                OperationsFtlChecklistPolicy.PickupReady(opening) && Same("plannedPickupDate") && JsonNode.DeepEquals(after["roadCarrier"], opening["roadCarrierId"]),
            "ORIGIN_2027_CRD" => Details("cargoReadyDate") && Date(after["cargoReadyDate"]) &&
                Date(opening["cargoReadyDate"]) && JsonNode.DeepEquals(after["cargoReadyDate"], opening["cargoReadyDate"]),
            "ORIGIN_2027_ROUTE" => action == "operations.origin.route.updated" &&
                Changed("pol", "poe", "pod", "incoterm") && Present(opening["pol"]) &&
                Present(opening["poe"]) && Present(opening["pod"]) &&
                Id(opening["polCatalogId"], out _) && Id(opening["poeCatalogId"], out _) &&
                Id(opening["podCatalogId"], out _) && new[] { "pol", "poe", "pod" }
                    .All(key => JsonNode.DeepEquals(after[key], opening[key])),
            "ORIGIN_2027_WAREHOUSE" => Details("warehouseEntryDate", "warehouseEntryNumber") &&
                Date(opening["warehouseEntryDate"]) && Present(opening["warehouseEntryNumber"]) &&
                JsonNode.DeepEquals(after["warehouseEntryDate"], opening["warehouseEntryDate"]) &&
                JsonNode.DeepEquals(after["warehouseEntryNumber"], opening["warehouseEntryNumber"]),
            "ORIGIN_2027_STACKABILITY" => Details("stackable") && Flag(after["stackable"]) &&
                Flag(opening["stackable"]) && JsonNode.DeepEquals(after["stackable"], opening["stackable"]),
            "ORIGIN_2027_SPACE" => OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking, action, afterJson) &&
                OperationsOriginBookingPolicy.HasBookingData(Text(opening["bookingNumber"]), Text(opening["bookingConfirmedDate"])),
            "TRANSIT_2027_HANDOVER" => action == "operations.transit.tracking.recorded" && Present(after["departureAt"]) && (Present(after["Detail"]) || Maritime() && Text(after["Kind"]) == "TRACKING" && Present(after["Status"])),
            "TRANSIT_TRACKING" => action == "operations.transit.tracking.recorded" && ((Present(after["Location"]) && Present(after["Detail"])) || Maritime() && Text(after["Kind"]) == "TRACKING" && Present(after["Status"])),
            "TRANSIT_2027_ITINERARY" => action == "operations.transit.tracking.recorded" && Present(after["Status"]) &&
                (legs.Count > 0 || True(after["direct"])),
            "TRANSIT_2027_ESTIMATES" => (action == "operations.itinerary.estimates.updated" &&
                Id(after["legId"], out var legId) && legs.Any(l => l.Id == legId) &&
                legs.Count > 0 && legs.All(l => l.EstimatedDepartureAtUtc.HasValue &&
                    l.EstimatedArrivalAtUtc.HasValue && l.EstimatedArrivalAtUtc.Value >= l.EstimatedDepartureAtUtc.Value)) ||
                (action == "operations.transit.tracking.recorded" && legs.Count == 0 && True(after["direct"]) &&
                    Present(after["departureAt"]) && Present(after["legacyEta"])),
            "TRANSIT_2027_ARRIVAL_NOTICE" => Document("TRANSITO", ["ARRIVAL_NOTICE", "GENERATED_ARRIVAL_NOTICE"], false),
            "DOC_2027_SEA_DRAFT" => Document("DOCUMENTACION", ["DRAFT_HBL"], true),
            _ => false
        };
    }

    public static bool IsManualReopen(Guid taskId, string? afterJson)
    {
        var after = Parse(afterJson);
        return after is not null && Id(after["Id"], out var id) && id == taskId && Text(after["Status"]) == "PENDING";
    }
}
