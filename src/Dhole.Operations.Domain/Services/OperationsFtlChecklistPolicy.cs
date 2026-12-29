using System.Globalization;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Shared terrestrial FTL/LTL facts used by checklist reconciliation and handoff gates.
/// A completed row cannot hide subsequently missing operational data.</summary>
public static class OperationsFtlChecklistPolicy
{
    private static string Text(JsonNode? node) => node?.ToString().Trim() ?? "";
    private static bool Present(JsonNode? node) => Text(node).Length > 0;
    private static bool Id(JsonNode? node) => Guid.TryParse(Text(node), out var id) && id != Guid.Empty;
    private static bool Date(JsonNode? node) => DateOnly.TryParseExact(Text(node), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    private static bool True(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    private static bool Positive(JsonNode? node) => decimal.TryParse(Text(node), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) && n > 0;
    private static bool Address(JsonObject data, string key, string list) => Present(data[key]) || data[list] is JsonArray { Count: > 0 };
    public static bool Applies(string? modality, JsonObject data)
    {
        var shipment = Text(data["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return (shipment.Equals("FTL", StringComparison.OrdinalIgnoreCase) || shipment.Equals("LTL", StringComparison.OrdinalIgnoreCase)) &&
            OperationsOriginTransport.Normalize(Text(data["transportType"]), shipment.ToUpperInvariant()) == "ROAD";
    }

    public static bool CarrierReady(JsonObject data) =>
        Id(data["roadCarrierId"]) && Present(data["roadCarrierReference"]) &&
        Present(data["roadReservationReference"]) && Date(data["roadReservationConfirmedDate"]) &&
        True(data["roadCapacityConfirmed"]);

    private static bool HasService(JsonObject data, Func<string?[], bool> matches) =>
        new[] { "serviceSelections", "services" }.Any(key => data[key] is JsonArray rows && rows.Any(row =>
            row is JsonObject item ? matches(new[] { Text(item["code"]), Text(item["label"]), Text(item["name"]), Text(item["serviceCode"]), Text(item["serviceName"]) })
                : matches(new[] { Text(row) })));
    private static bool PickupContracted(JsonObject data) => Text(data["incoterm"]).Equals("EXW", StringComparison.OrdinalIgnoreCase) ||
        HasService(data, OperationsOpeningDraftPolicy.IsPickupService);
    private static bool DeliveryContracted(JsonObject data) => HasService(data, OperationsOpeningDraftPolicy.IsDeliveryService);

    public static bool RouteReady(JsonObject data) =>
        Id(data["polCatalogId"]) && Id(data["poeCatalogId"]) && Present(data["pol"]) && Present(data["poe"]) &&
        (!PickupContracted(data) || Address(data, "pickupAddress", "pickupLocations")) &&
        (!DeliveryContracted(data) || Address(data, "destinationAddress", "deliveryLocations")) &&
        True(data["roadRouteConfirmed"]);

    public static bool PickupReady(JsonObject data) => Id(data["roadCarrierId"]) &&
        Present(data["roadCarrierReference"]) && Date(data["plannedPickupDate"]) &&
        (Address(data, "pickupAddress", "pickupLocations") || (!PickupContracted(data) && Present(data["pol"])));

    public static bool EquipmentReady(JsonObject data)
    {
        if (OperationsOriginDetails.ExpectedEquipmentCount(data) is not int count ||
            data["equipmentUnits"] is not JsonArray units || units.Count != count ||
            data["equipment"] is not JsonArray groups || !groups.All(g => g is JsonObject row && Id(row["equipmentCatalogId"]))) return false;
        var refs = units.Select(row => row is JsonObject unit ? Text(unit["containerNumber"]) : "").ToArray();
        return refs.All(r => r.Length > 0) && refs.Distinct(StringComparer.OrdinalIgnoreCase).Count() == count;
    }

    private static bool IsLtl(JsonObject data) => Text(data["shipmentType"]).Equals("LTL", StringComparison.OrdinalIgnoreCase);
    private static bool Boolean(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out _);
    private static bool Count(JsonNode? node) => int.TryParse(Text(node), out var count) && count > 0;
    public static bool ConsolidationReady(JsonObject data) =>
        IsLtl(data) && Id(data["warehouseId"]) && Present(data["warehouseEntryNumber"]) &&
        Date(data["warehouseEntryDate"]) && Date(data["actualConsolidationDate"]) &&
        Count(data["warehouseReceivedPackageCount"]) &&
        (Text(data["warehouseReceivedPackageCount"]) == Text(data["packageCount"]) || Present(data["warehouseReceptionNotes"])) &&
        (Text(data["consolidationType"]) switch
        {
            "OWN" => Present(data["consolidationReference"]),
            "EXTERNAL" => Present(data["externalConsolidationReference"]),
            _ => false
        });
    private static bool LtlMeasurementsReady(JsonObject data)
    {
        return Positive(data["actualWeightKg"]) && Positive(data["volumeValue"]) &&
            (Text(data["volumeUnit"]) is "CBM" or "CFT") && Count(data["packageCount"]) &&
            Present(data["cargoDescription"]) && Boolean(data["stackable"]) && Boolean(data["isImo"]);
    }
    public static bool MeasurementsReady(JsonObject data) => IsLtl(data) ? LtlMeasurementsReady(data) : EquipmentReady(data) &&
        data["equipmentUnits"] is JsonArray units && units.All(u => u is JsonObject row &&
            Positive(row["weightValue"]) && (Text(row["weightUnit"]) is "KG" or "LB") &&
            Positive(row["volumeValue"]) && (Text(row["volumeUnit"]) is "CBM" or "CFT") &&
            int.TryParse(Text(row["packageCount"]), out var packages) && packages > 0 &&
            Present(row["cargoDescription"]) &&
            (Text(row["dangerousGoods"]) is "true" or "false") && (Text(row["overweight"]) is "true" or "false"));

    public static bool DepartureReady(JsonObject data) =>
        IsLtl(data) ? ConsolidationReady(data) : Date(data["actualLoadingDate"]);

    // Historical consolidation facts remain queryable, but an actual LTL departure
    // must not be blocked by retired TER-05/WHS or consolidation checklist items.
    // The command still independently validates actual departure evidence, ACL and version.
    public static bool DepartureCommandReady(string? modality, JsonObject data)
    {
        var shipment = Text(data["shipmentType"]);
        if (shipment.Length == 0) shipment = modality ?? "";
        return shipment.Equals("LTL", StringComparison.OrdinalIgnoreCase) || Date(data["actualLoadingDate"]);
    }

    public static bool DocumentReady(IReadOnlyCollection<OperationsDocument> docs, string type) =>
        docs.Any(d => d.AccessClass == OperationsDocumentPolicy.Operational && d.DocumentTypeCode == type &&
            d.Status is not ("REMOVED" or "ANNULLED"));

    private static bool PastDate(JsonNode? node) => DateOnly.TryParseExact(Text(node), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day <= DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-6)).DateTime);
    public static bool ExportCoordinationRequired(JsonObject data) =>
        (Text(data["incoterm"]).ToUpperInvariant() is "FCA" or "FAS" or "FOB" or "CFR" or "CIF" or "CPT" or "CIP" or "DAP" or "DPU" or "DDP") ||
        HasService(data, values => System.Text.RegularExpressions.Regex.IsMatch(string.Join(" ", values), @"(aduana|customs|despacho).*(export|origen)|(export|origen).*(aduana|customs|despacho)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    public static bool CoordinationAutomatic(string? code) => code is "ORIGIN_2027_TER_01" or
        "ORIGIN_2027_ROAD_CARRIER" or "ORIGIN_2027_TER_03" or "ORIGIN_2027_TER_04" or
        "EQUIPMENT" or "CONSOLIDATION" or "ORIGIN_2027_WAREHOUSE" or "ORIGIN_2027_CONSOLIDATION_CLOSE" or
        "ORIGIN_2027_STACKABILITY" or "ORIGIN_DEPARTURE" or "ORIGIN_2027_TER_07" or
        "ORIGIN_2027_TER_08" or "ORIGIN_2027_CUTOFF";
    public static bool NeedsEvidence(string? code) => code is
        "ORIGIN_2027_TER_11" or "TRANSIT_2027_TER_10" or "DESTINATION_FTL_TER_12";

    public static bool AutomaticOnly(string? code) => code is "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER" || CoordinationAutomatic(code);

    public static bool CurrentFacts(string? code, JsonObject data, IReadOnlyCollection<OperationsDocument> docs) => code switch
    {
        "ORIGIN_2027_CUTOFF" => OperationsOriginDetails.HasCargoCutoff(data) || OperationsOriginDetails.ValidCutoffInstant(Text(data["cutoffSiAt"])) || OperationsOriginDetails.ValidCutoffInstant(Text(data["sharedScheduleDocumentCutoffAt"])),
        "ORIGIN_2027_TER_01" => RouteReady(data),
        "ORIGIN_2027_ROAD_CARRIER" => CarrierReady(data),
        "ORIGIN_2027_TER_03" => PickupReady(data),
        "ORIGIN_2027_TER_04" => MeasurementsReady(data),
        "EQUIPMENT" => EquipmentReady(data),
        "CONSOLIDATION" or "ORIGIN_2027_CONSOLIDATION_CLOSE" => ConsolidationReady(data),
        "ORIGIN_2027_WAREHOUSE" => Id(data["warehouseId"]) && Date(data["warehouseEntryDate"]) &&
            Count(data["warehouseReceivedPackageCount"]),
        "ORIGIN_2027_STACKABILITY" => Boolean(data["stackable"]),
        "ORIGIN_2027_TER_08" => PastDate(data["roadBorderDate"]) && (!ExportCoordinationRequired(data) || PastDate(data["roadExportConfirmedDate"])),
        "ORIGIN_2027_TER_07" => PastDate(data["roadDocumentsSentDate"]) && Present(data["roadWaybillNumber"]) && Present(data["invoiceReference"]) &&
            DocumentReady(docs, "ROAD_WAYBILL") && DocumentReady(docs, "COMMERCIAL_INVOICE") && DocumentReady(docs, "PACKING_LIST") &&
            (!IsLtl(data) || (Present(data["warehouseReceiptReference"]) && DocumentReady(docs, "WAREHOUSE_RECEIPT"))),
        "ORIGIN_DEPARTURE" => DepartureReady(data),
        "DESTINATION_FTL_TER_12" => DocumentReady(docs, "PROOF_OF_DELIVERY"),
        _ => true
    };

    public static bool ValidEvidence(string? code, string? evidence, string? eventDate)
    {
        if (!NeedsEvidence(code)) return true;
        if (string.IsNullOrWhiteSpace(evidence) || evidence.Trim().Length > 4000) return false;
        if (code is "TRANSIT_2027_TER_10" or "DESTINATION_FTL_TER_12")
            return DateOnly.TryParseExact(eventDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
                date <= DateOnly.FromDateTime(DateTime.UtcNow);
        return true;
    }
}
