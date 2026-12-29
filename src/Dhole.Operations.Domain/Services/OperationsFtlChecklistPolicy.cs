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

    private static IEnumerable<string> EquipmentIssues(JsonObject data, bool measurements)
    {
        var equipment = OperationsCargoDetail.EquipmentFor(Guid.Empty, data);
        if (equipment.Length == 0)
            yield return "Registrar los furgones de la operación";
        var planned = OperationsOriginDetails.ExpectedEquipmentCount(data);
        if (planned.HasValue && (data["equipmentUnits"] as JsonArray)?.Count != planned)
            yield return $"Registrar los {planned} furgones planificados";
        var units = data["equipmentUnits"] as JsonArray;
        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in equipment)
        {
            var reference = item.Number?.Trim();
            var label = string.IsNullOrWhiteSpace(reference) ? $"Furgón {item.Position + 1}" : reference;
            if (measurements)
            {
                var row = units is not null && item.Position < units.Count ? units[item.Position] as JsonObject : null;
                JsonNode? Measurement(string key, JsonNode? historical) =>
                    row?.ContainsKey(key) == true ? row[key] :
                    equipment.Length == 1 && !item.CargoReconciled ? historical : null;
                var weight = Measurement("weightValue", data["actualWeightKg"]);
                var weightUnit = Measurement("weightUnit", JsonValue.Create("KG"));
                if (!Positive(weight) || Text(weightUnit) is not ("KG" or "LB"))
                    yield return $"{label}: registrar peso positivo (KG o LB)";
                if (!Positive(Measurement("volumeValue", data["volumeValue"])) ||
                    Text(Measurement("volumeUnit", data["volumeUnit"])) is not ("CBM" or "CFT"))
                    yield return $"{label}: registrar volumen positivo (CBM o CFT)";
                if (!Count(Measurement("packageCount", data["packageCount"])))
                    yield return $"{label}: registrar cantidad de bultos";
                if (item.Imo == true && !Present(Measurement("cargoDescription", data["cargoDescription"])))
                    yield return $"{label}: registrar descripción de la mercancía peligrosa";
                continue;
            }
            if ((!item.CatalogId.HasValue || item.CatalogId == Guid.Empty) && string.IsNullOrWhiteSpace(item.Type))
                yield return $"{label}: registrar tipo de equipo";
            if (string.IsNullOrWhiteSpace(reference)) yield return $"{label}: registrar referencia";
            else if (!references.Add(reference)) yield return $"{label}: la referencia está duplicada";
            if (string.IsNullOrWhiteSpace(item.Seal)) yield return $"{label}: registrar marchamo";
            if (!PastDate(JsonValue.Create(item.LoadedDate))) yield return $"{label}: registrar fecha real de cargue";
        }
    }

    public static bool EquipmentReady(JsonObject data) => !EquipmentIssues(data, false).Any();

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
    public static bool MeasurementsReady(JsonObject data) => IsLtl(data)
        ? LtlMeasurementsReady(data) : !EquipmentIssues(data, true).Any();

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

    private static IEnumerable<string> LoadingIssues(JsonObject data)
    {
        if (IsLtl(data)) yield break;
        var equipment = OperationsCargoDetail.EquipmentFor(Guid.Empty, data);
        if (equipment.Length == 0 && !PastDate(data["actualLoadingDate"]))
            yield return "Registrar la fecha real de cargue";
        foreach (var item in equipment.Where(e => !PastDate(JsonValue.Create(e.LoadedDate))))
            yield return $"{(string.IsNullOrWhiteSpace(item.Number) ? $"Furgón {item.Position + 1}" : item.Number)}: registrar fecha real de cargue";
    }

    public static string[] MissingFacts(string? code, JsonObject data, IReadOnlyCollection<OperationsDocument> docs,
        bool departed, bool prealertRegistered = false)
    {
        bool HasTransportReference() => Present(data["roadWaybillNumber"]) || Present(data["cartaPorteReference"]) ||
            Present(data["proNumber"]) || DocumentReady(docs, "ROAD_WAYBILL");
        return code switch
        {
            "EQUIPMENT" => EquipmentIssues(data, false).ToArray(),
            "ORIGIN_2027_TER_04" when !IsLtl(data) => EquipmentIssues(data, true).ToArray(),
            "ORIGIN_2027_TER_07" => PastDate(data["roadDocumentsSentDate"]) ? [] :
                ["Registrar la fecha real de envío de documentos e instrucciones"],
            "ORIGIN_2027_TER_08" => new[]
            {
                PastDate(data["roadBorderDate"]) ? null : "Registrar la fecha de coordinación documental fronteriza",
                !ExportCoordinationRequired(data) || PastDate(data["roadExportConfirmedDate"]) ? null : "Registrar la fecha de confirmación de gestión de exportación",
                HasTransportReference() ? null : "Registrar la referencia del documento de transporte terrestre",
                Present(data["invoiceReference"]) || DocumentReady(docs, "COMMERCIAL_INVOICE") ? null : "Registrar la referencia de la factura"
            }.OfType<string>().ToArray(),
            "ORIGIN_DEPARTURE" => LoadingIssues(data)
                .Concat(departed ? [] : new[] { "Confirmar la fecha real de salida" }).ToArray(),
            "ORIGIN_2027_PREALERT" => prealertRegistered ? [] : ["Registrar el envío de la prealerta"],
            _ => CurrentFacts(code, data, docs) ? [] : code switch
            {
                "ORIGIN_2027_TER_01" => ["Completar origen, destino y direcciones contratadas, y confirmar la ruta"],
                "ORIGIN_2027_ROAD_CARRIER" => ["Completar transportista, referencia y fecha de reserva, y confirmar capacidad"],
                "ORIGIN_2027_TER_03" => ["Completar transportista, fecha y lugar de recolección"],
                "ORIGIN_2027_TER_04" => ["Completar peso, volumen, bultos, descripción, estibabilidad y condición IMO"],
                "ORIGIN_2027_STACKABILITY" => ["Registrar la estibabilidad"],
                "ORIGIN_2027_CUTOFF" => ["Registrar una fecha límite de carga o documentos"],
                _ => ["Completar los datos aplicables de recepción en bodega y consolidación"]
            }
        };
    }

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
        "ORIGIN_2027_TER_08" or "ORIGIN_2027_TER_07" => MissingFacts(code, data, docs, false).Length == 0,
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
