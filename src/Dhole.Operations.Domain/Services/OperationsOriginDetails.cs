using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Shared case fields, independent only from the immutable accepted quote. Origin is a write permission, not a separate data store.</summary>
public static class OperationsOriginDetails
{
    private static readonly HashSet<string> Dates = ["cargoReadyDate", "estimatedLoadingDate", "warehouseEntryDate", "estimatedWarehouseEntryDate", "bookingRequestedDate", "consolidationCutoffDate", "actualConsolidationDate", "roadReservationConfirmedDate", "plannedPickupDate", "actualPickupDate", "actualLoadingDate", "roadBorderDate", "roadDocumentsSentDate", "roadExportConfirmedDate", "bookingConfirmedDate", "airCargoReceivedDate", "estimatedLocalDeliveryDate", "actualLocalDeliveryDate", "pickupTrackingUpdatedDate"];
    private static readonly HashSet<string> Instants = ["cutoffSiAt", "siSentAt", "cutoffVgmAt", "vgmSentAt", "cutoffCyAt", "terminalDeliveredAt", "airCargoCutoffAt", "cargoCutoffAt"];
    private static readonly HashSet<string> Flags = ["imo", "overweight", "stackable", "spaceConfirmed", "roadCapacityConfirmed", "roadRouteConfirmed", "dangerousGoods", "airTerminalAccepted", "airDgAccepted"];
    private static readonly HashSet<string> Text = ["hblNumber", "mblNumber", "departureVessel", "departureVoyage", "cargoDescription", "warehouseEntryNumber", "gcf", "tracking", "clientPoReference", "invoiceReference", "externalConsolidationReference", "warehouseReceiptReference", "warehouseReceptionNotes", "imoClass", "unNumber", "roadReservationReference", "roadWaybillNumber", "cartaPorteReference", "roadBorderNotes", "roadItinerary", "flight", "bookingNumber", "hawb", "mawb", "airWeightBasis", "airRestrictions", "airPickupProvider", "proNumber", "pickupReference", "localDeliveryReceiptReference", "localPickupCarrier", "driver", "passport", "driverLicense", "driverNationality", "tractorPlate", "trailerPlate", "exitCustoms", "entryCustoms", "carrierCode"];
    private static readonly HashSet<string> LclNumbers = ["warehouseReceivedPackageCount", "cargoLengthCm", "cargoWidthCm", "cargoHeightCm", "airVolumetricDivisor", "airChargeableWeightKg"];
    private static readonly HashSet<string> Units = ["volumeUnit", "cargoValueCurrency"];

    // Wire names are preserved for older clients; persisted fields have one canonical key.
    private static string Canonical(string key) => key switch
    {
        "equipment" => "equipmentUnits", "imo" => "isImo", "whs" => "warehouseId",
        "carrier" => "carrierId", "roadCarrier" => "roadCarrierId", "dangerousGoods" => "isImo", _ => key
    };

    public static bool HasCargoCutoff(JsonObject data) =>
        DateOnly.TryParseExact(data["consolidationCutoffDate"]?.ToString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
        ValidCutoffInstant(data["sharedScheduleCargoCutoffAt"]?.ToString()) || ValidCutoffInstant(data["cargoCutoffAt"]?.ToString());

    public static bool ValidCutoffInstant(string? value) => value is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$") &&
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static IEnumerable<string> WireKeys() => Dates.Concat(Instants).Concat(Flags).Concat(Text).Concat(Units).Concat(LclNumbers)
        .Concat(new[] { "packageCount", "volumeValue", "cargoValue", "equipment", "shippers", "consignee", "notify", "whs", "carrier", "roadCarrier", "consolidationType", "airlineId", "airConnectionAirport" });

    // Lazy migration of legacy records. Never overwrite the accepted quote snapshot.
    // Old nested values were the latest operational edit, and take precedence.
    public static JsonObject ReadShared(JsonObject source)
    {
        var result = (JsonObject)source.DeepClone();
        if (result["originDetails"] is JsonObject legacy)
        {
            foreach (var key in WireKeys())
            {
                if (!legacy.TryGetPropertyValue(key, out var value)) continue;
                var canonical = Canonical(key);
                if (key is "whs" or "carrier" && !JsonNode.DeepEquals(result[canonical], value))
                {
                    if (key == "whs") result["whsName"] = null;
                    else { result["carrierReference"] = null; result["carrierName"] = null; }
                }
                result[canonical] = value?.DeepClone();
                legacy.Remove(key);
            }
            if (legacy.Count == 0) result.Remove("originDetails");
            NormalizeSharedVolume(result);
        }
        return result;
    }

    private static void NormalizeSharedVolume(JsonObject data)
    {
        if (decimal.TryParse(data["volumeValue"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
            && amount >= 0 && data["volumeUnit"]?.ToString() is ("CBM" or "CFT"))
            data["volumeCbm"] = amount * (data["volumeUnit"]?.ToString() == "CFT" ? 0.028316846592m : 1m);
        else if (data.ContainsKey("volumeValue")) data["volumeCbm"] = null;
    }

    // Compatibility projection, computed on reads only; never persisted a second time.
    public static JsonObject ProjectDetails(JsonObject shared)
    {
        var result = new JsonObject();
        foreach (var key in WireKeys())
            if (shared.TryGetPropertyValue(Canonical(key), out var value))
                result[key] = value?.DeepClone();
        return result;
    }

    public static string ReadForClient(string json)
    {
        var shared = ReadShared(OperationsCargoMeasurements.Parse(json));
        shared.Remove(OperationsItineraryAirlines.StorageKey);
        shared["originDetails"] = ProjectDetails(shared);
        return shared.ToJsonString();
    }

    // Retain fields introduced downstream if an earlier Aperturas client submits a full edit.
    public static void PreserveSharedFields(JsonObject incoming, JsonObject previous)
    {
        var shared = ReadShared(previous);
        var overlapping = new HashSet<string>(StringComparer.Ordinal)
            { "packageCount", "volumeValue", "volumeUnit", "cargoDescription", "isImo", "overweight", "stackable", "warehouseId", "carrierId" };
        foreach (var key in WireKeys().Select(Canonical).Distinct(StringComparer.Ordinal))
        {
            if (overlapping.Contains(key)) continue;
            if (shared.TryGetPropertyValue(key, out var value)) incoming[key] = value?.DeepClone();
            else incoming.Remove(key);
        }
        if (shared.ContainsKey("roadCarrierId")) incoming["roadCarrierReference"] = shared["roadCarrierReference"]?.DeepClone();
        incoming.Remove("originDetails");
        incoming.Remove(OperationsItineraryAirlines.StorageKey);
        if (shared.TryGetPropertyValue(OperationsItineraryAirlines.StorageKey, out var airlines))
            incoming[OperationsItineraryAirlines.StorageKey] = airlines?.DeepClone();
    }

    public static bool TryApply(JsonObject opening, OperationsOriginProfile.Profile profile,
        IReadOnlyDictionary<string, JsonElement> patch, out string? invalidField)
    {
        invalidField = null;
        if (profile.Code is not ("FCL" or "LCL" or "FTL" or "LTL" or "AIR") || patch.Count > (profile.IsUnitedStates ? 65 : profile.Code is "LCL" or "LTL" or "AIR" ? 50 : 35))
        { invalidField = "profile"; return false; }
        var allowed = profile.Fields.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);
        var details = ReadShared(opening);
        foreach (var (key, value) in patch)
        {
            if (profile.Code != "AIR" && key is ("bookingNumber" or "bookingConfirmedDate")) { invalidField = key; return false; }
            var mapped = key switch {
                "bookingNumber" => "booking", "hblNumber" => "hbl", "mblNumber" => "mbl", "volumeValue" or "volumeUnit" => "volume",
                "cargoValueCurrency" => "cargoValue", "equipment" => "containerNumber",
                "externalConsolidationReference" => "consolidationType",
                "clientPoReference" or "invoiceReference" when profile.Code == "LCL" => "hbl",
                "overweight" when profile.Code == "LCL" => "weight", _ => key
            };
            if (!allowed.Contains(mapped) || !TryValue(key, value, profile.Code == "FTL", out var normalized))
            { invalidField = key; return false; }
            if (key == "equipment" && (normalized is not JsonArray units ||
                ExpectedEquipmentCount(opening) is not int expected || units.Count != expected))
            { invalidField = key; return false; }
            if (key == "equipment" && normalized is JsonArray nextUnits && details["equipmentUnits"] is JsonArray previousUnits)
            {
                // Compatibility with older clients that send identifiers only.
                for (var i = 0; i < Math.Min(nextUnits.Count, previousUnits.Count); i++)
                    if (nextUnits[i] is JsonObject next && previousUnits[i] is JsonObject previous)
                    {
                        if (previous.ContainsKey("equipmentId"))
                            foreach (var field in new[] { "equipmentId", "equipmentCatalogId", "equipmentType", "equipmentCatalogCode", "dangerousGoods", "overweight" })
                                if (!next.ContainsKey(field) && previous.ContainsKey(field)) next[field] = previous[field]?.DeepClone();
                        foreach (var field in new[] { "cargoHistorical", "trailerRegistration", "vehiclePlate" })
                            if (!next.ContainsKey(field) && previous.ContainsKey(field)) next[field] = previous[field]?.DeepClone();
                        if (next["cargoHistorical"] is JsonObject)
                            foreach (var field in OperationsCargoDetail.EquipmentCargoFields) next.Remove(field);
                        else if (string.Equals(next["containerNumber"]?.ToString(), previous["containerNumber"]?.ToString(), StringComparison.OrdinalIgnoreCase))
                            foreach (var field in new[] { "weightValue", "weightUnit", "volumeValue", "volumeUnit", "packageCount", "packageType", "cargoDescription" })
                                if (!next.ContainsKey(field) && previous.ContainsKey(field)) next[field] = previous[field]?.DeepClone();
                    }
            }
            var canonical = Canonical(key);
            if (key is "whs" or "carrier" && !JsonNode.DeepEquals(details[canonical], normalized))
            {
                if (key == "whs") details["whsName"] = null;
                else { details["carrierReference"] = null; details["carrierName"] = null; }
            }
            if (key == "invoiceReference")
            {
                var oldReference = details[canonical]?.ToString()?.Trim();
                var newReference = normalized?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(oldReference)) OperationsCargoMeasurements.AddInvoiceReference(details, oldReference);
                if (!string.IsNullOrWhiteSpace(newReference)) OperationsCargoMeasurements.AddInvoiceReference(details, newReference);
            }
            details[canonical] = normalized;
        }
        foreach (var pair in new[] { ("volumeValue", "volumeUnit"), ("cargoValue", "cargoValueCurrency") })
        {
            if ((patch.ContainsKey(pair.Item1) || patch.ContainsKey(pair.Item2)) &&
                details[pair.Item1] is not null && details[pair.Item2] is null)
            { invalidField = pair.Item2; return false; }
        }
        if (patch.ContainsKey("volumeValue") || patch.ContainsKey("volumeUnit")) NormalizeSharedVolume(details);
        if ((profile.Code is "FCL" or "FTL") && patch.ContainsKey("equipment") && details["equipmentUnits"] is JsonArray equipment)
            RecalculateEquipmentTotals(details, equipment, ReadShared(opening)["equipmentUnits"] as JsonArray, profile.Code == "FCL");
        // Only commit the complete validated patch; rejected patches leave the case untouched.
        opening.Clear();
        foreach (var (key, value) in details) opening[key] = value?.DeepClone();
        return true;
    }

    public static bool TryPartyIds(string key, JsonElement value, out Guid[] ids)
    {
        ids = [];
        if (key is not ("shippers" or "consignee" or "notify")) return false;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (key != "shippers")
        {
            if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var id) || id == Guid.Empty) return false;
            ids = [id]; return true;
        }
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 25) return false;
        var selected = new HashSet<Guid>();
        foreach (var item in value.EnumerateArray())
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id) || id == Guid.Empty || !selected.Add(id)) return false;
        ids = selected.OrderBy(id => id).ToArray(); return true;
    }

    private static bool TryValue(string key, JsonElement value, bool road, out JsonNode? node)
    {
        node = null;
        if (key is "shippers" or "consignee" or "notify")
        {
            if (!TryPartyIds(key, value, out var ids)) return false;
            if (ids.Length == 0) return true;
            if (key == "shippers")
            {
                var array = new JsonArray();
                foreach (var id in ids) array.Add(JsonValue.Create(id.ToString("D")));
                node = array;
            }
            else node = JsonValue.Create(ids[0].ToString("D"));
            return true;
        }
        if (key is "whs" or "carrier" or "roadCarrier" or "airlineId" or "airConnectionAirport")
        {
            if (value.ValueKind == JsonValueKind.Null) return true;
            if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var catalogId) || catalogId == Guid.Empty) return false;
            node = JsonValue.Create(catalogId.ToString("D"));
            return true;
        }
        if (key == "consolidationType")
        {
            if (value.ValueKind == JsonValueKind.Null) return true;
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not ("OWN" or "EXTERNAL")) return false;
            node = JsonValue.Create(value.GetString()); return true;
        }
        if (!Dates.Contains(key) && !Instants.Contains(key) && !Flags.Contains(key) && !Text.Contains(key) && !Units.Contains(key)
            && !LclNumbers.Contains(key) && key is not ("packageCount" or "volumeValue" or "cargoValue" or "equipment")) return false;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (key == "equipment") return TryEquipment(value, road, out node);
        if (Flags.Contains(key))
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            node = JsonValue.Create(value.GetBoolean()); return true;
        }
        if (LclNumbers.Contains(key) || key is "packageCount" or "volumeValue" or "cargoValue")
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) || number < 0 || number > 1_000_000_000_000m
                || ((key is "packageCount" or "warehouseReceivedPackageCount") && (decimal.Truncate(number) != number || number > int.MaxValue))
                || ((key is "cargoLengthCm" or "cargoWidthCm" or "cargoHeightCm" or "airVolumetricDivisor" or "airChargeableWeightKg") && number <= 0)) return false;
            node = JsonValue.Create(number); return true;
        }
        if (value.ValueKind != JsonValueKind.String) return false;
        var text = value.GetString()!.Trim();
        if (text.Length == 0) return true;
        if (Dates.Contains(key) && !IsDate(text)) return false;
        if (key is ("roadDocumentsSentDate" or "roadExportConfirmedDate" or "roadBorderDate") && DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture) > DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-6)).DateTime)) return false;
        if (Instants.Contains(key) && (!System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$") ||
            !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))) return false;
        if (key == "volumeUnit" && text is not ("CBM" or "CFT")) return false;
        if (key == "cargoValueCurrency" && (text.Length != 3 || text.Any(ch => ch < 'A' || ch > 'Z'))) return false;
        if (key == "unNumber" && !System.Text.RegularExpressions.Regex.IsMatch(text, @"^[0-9]{4}$")) return false;
        if (key == "imoClass" && !System.Text.RegularExpressions.Regex.IsMatch(text, @"^(?:[1-9]|1\.[1-6]|2\.[1-3]|4\.[1-3]|5\.[12]|6\.[12])$")) return false;
        if (text.Length > (key is "cargoDescription" or "warehouseReceptionNotes" or "roadBorderNotes" or "roadItinerary" ? 4000 : 250)) return false;
        node = JsonValue.Create(text); return true;
    }

    private static bool IsDate(string text) => DateOnly.TryParseExact(text, "yyyy-MM-dd",
        CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static int? ExpectedEquipmentCount(JsonObject opening)
    {
        if (opening["equipment"] is not JsonArray groups || groups.Count == 0) return null;
        var total = 0;
        foreach (var group in groups)
        {
            if (group is not JsonObject row || !decimal.TryParse(row["quantity"]?.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var count) ||
                count != decimal.Truncate(count) || count < 1 || count > 100 || total + count > 100) return null;
            total += (int)count;
        }
        return total;
    }

    public static bool TryEquipmentMeasurements(Dictionary<string, string> fields, out JsonObject measurements)
    {
        measurements = new JsonObject();
        if (fields.Keys.Any(key => key is not ("weightValue" or "weightUnit" or "volumeValue" or "volumeUnit" or
                "packageCount" or "packageType" or "cargoDescription")) ||
            !TryEquipment(JsonSerializer.SerializeToElement(new[] { fields }), false, out var rows))
            return false;
        measurements = rows![0]!.AsObject();
        return true;
    }

    public static void RecalculateEquipmentTotals(JsonObject opening, JsonArray units, JsonArray? previous, bool cargo = true)
    {
        var weight = EquipmentTotal(units, "weightValue", "weightUnit", "KG", "LB", 0.45359237m);
        if (weight is > 0m)
            OperationsCargoMeasurements.ConfirmWeight(opening, weight.Value, "KG");
        else if (EquipmentTotal(previous, "weightValue", "weightUnit", "KG", "LB", 0.45359237m) is > 0m)
            foreach (var field in new[] { "actualWeightValue", "actualWeightUnit", "actualWeightKg" }) opening[field] = null;

        var volume = EquipmentTotal(units, "volumeValue", "volumeUnit", "CBM", "CFT", 0.028316846592m);
        if (volume is > 0m)
        {
            opening["volumeValue"] = volume.Value;
            opening["volumeUnit"] = "CBM";
            opening["volumeCbm"] = volume.Value;
        }
        else if (EquipmentTotal(previous, "volumeValue", "volumeUnit", "CBM", "CFT", 0.028316846592m) is > 0m)
            foreach (var field in new[] { "volumeValue", "volumeUnit", "volumeCbm" }) opening[field] = null;

        if (!cargo) return;
        if (EquipmentPackages(units) is int packages) opening["packageCount"] = packages;
        else if (EquipmentPackages(previous).HasValue) opening["packageCount"] = null;
        if (EquipmentDescription(units) is string description) opening["cargoDescription"] = description;
        else if (EquipmentDescription(previous) is not null) opening["cargoDescription"] = null;
    }

    private static decimal? EquipmentTotal(JsonArray? units, string valueKey, string unitKey, string baseUnit, string alternativeUnit, decimal factor)
    {
        if (units is null || units.Count == 0) return null;
        decimal total = 0;
        foreach (var item in units)
        {
            if (item is not JsonObject row || OperationsCargoMeasurements.Positive(row[valueKey]) is not decimal value) return null;
            var unit = row[unitKey]?.ToString();
            if (unit == baseUnit) total += value;
            else if (unit == alternativeUnit) total += value * factor;
            else return null;
        }
        var rounded = decimal.Round(total, 6);
        return rounded > 0 && total <= 1_000_000_000_000m ? rounded : null;
    }

    private static int? EquipmentPackages(JsonArray? units)
    {
        if (units is null || units.Count == 0) return null;
        long total = 0;
        foreach (var unit in units)
        {
            if (unit is not JsonObject row || !int.TryParse(row["packageCount"]?.ToString(),
                NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count <= 0) return null;
            total += count;
        }
        return total <= int.MaxValue ? (int)total : null;
    }

    private static string? EquipmentDescription(JsonArray? units)
    {
        if (units is null || units.Count == 0) return null;
        var descriptions = units.Select(unit => (unit as JsonObject)?["cargoDescription"]?.ToString()?.Trim()).ToArray();
        return descriptions.Any(string.IsNullOrWhiteSpace) ? null :
            string.Join(" · ", descriptions.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static bool TryEquipment(JsonElement value, bool road, out JsonNode? node)
    {
        node = null;
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 100) return false;
        var rows = new JsonArray();
        var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) return false;
            var result = new JsonObject();
            foreach (var property in row.EnumerateObject())
            {
                var common = property.Name is "containerNumber" or "sealNumber" or "equipmentLoadedDate";
                var measurement = property.Name is "weightValue" or "weightUnit" or "volumeValue" or "volumeUnit";
                var roadField = road && property.Name is ("vehiclePlate" or "dangerousGoods" or "overweight");
                var cargoField = property.Name is "packageCount" or "cargoDescription" || (!road && property.Name == "packageType");
                if ((!common && !measurement && !roadField && !cargoField) || property.Value.ValueKind != JsonValueKind.String) return false;
                var text = property.Value.GetString()!.Trim();
                if (text.Length > (property.Name == "cargoDescription" ? 4000 : 100) ||
                    (property.Name == "packageType" && (text.Length > 48 || text.Any(char.IsControl) || text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(word => word.Length > 13))) ||
                    (property.Name == "equipmentLoadedDate" && text.Length > 0 && !IsDate(text))) return false;
                if (text.Length > 0 && (roadField || measurement || cargoField))
                {
                    if (property.Name is "weightValue" or "volumeValue" or "packageCount")
                    {
                        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                            || amount < 0 || amount > 1_000_000_000_000m
                            || (property.Name == "packageCount" && (amount != decimal.Truncate(amount) || amount > int.MaxValue))) return false;
                        text = amount.ToString(CultureInfo.InvariantCulture);
                    }
                    if (property.Name == "weightUnit" && text is not ("KG" or "LB")) return false;
                    if (property.Name == "volumeUnit" && text is not ("CBM" or "CFT")) return false;
                    if (property.Name is ("dangerousGoods" or "overweight") && text is not ("true" or "false")) return false;
                }
                result[property.Name] = text;
            }
            if (new[] { ("weightValue", "weightUnit"), ("volumeValue", "volumeUnit") }.Any(pair =>
                !string.IsNullOrWhiteSpace(result[pair.Item1]?.ToString()) && string.IsNullOrWhiteSpace(result[pair.Item2]?.ToString()))) return false;
            var number = result["containerNumber"]?.ToString() ?? "";
            if (number.Length > 0 && !numbers.Add(number)) return false;
            rows.Add(result);
        }
        node = rows; return true;
    }
}
