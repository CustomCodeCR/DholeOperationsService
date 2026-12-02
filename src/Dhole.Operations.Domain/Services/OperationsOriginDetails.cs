using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Operational facts are stored separately from the accepted commercial snapshot.</summary>
public static class OperationsOriginDetails
{
    private static readonly HashSet<string> Dates = ["cargoReadyDate", "estimatedLoadingDate", "warehouseEntryDate", "estimatedWarehouseEntryDate"];
    private static readonly HashSet<string> Flags = ["imo", "overweight", "stackable"];
    private static readonly HashSet<string> Text = ["hblNumber", "mblNumber", "departureVessel", "departureVoyage", "cargoDescription", "warehouseEntryNumber", "gcf", "tracking", "clientPoReference", "invoiceReference", "externalConsolidationReference"];
    private static readonly HashSet<string> Units = ["volumeUnit", "cargoValueCurrency"];

    public static bool TryApply(JsonObject opening, OperationsOriginProfile.Profile profile,
        IReadOnlyDictionary<string, JsonElement> patch, out string? invalidField)
    {
        invalidField = null;
        if (profile.Code is not ("FCL" or "LCL") || patch.Count > 35)
        { invalidField = "profile"; return false; }
        var allowed = profile.Fields.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);
        var details = opening["originDetails"]?.DeepClone() as JsonObject ?? new JsonObject();
        foreach (var (key, value) in patch)
        {
            var mapped = key switch {
                "hblNumber" => "hbl", "mblNumber" => "mbl", "volumeValue" or "volumeUnit" => "volume",
                "cargoValueCurrency" => "cargoValue", "equipment" => "containerNumber",
                "externalConsolidationReference" => "consolidationType",
                "clientPoReference" or "invoiceReference" when profile.Code == "LCL" => "hbl",
                "overweight" when profile.Code == "LCL" => "weight", _ => key
            };
            if (!allowed.Contains(mapped) || !TryValue(key, value, out var normalized))
            { invalidField = key; return false; }
            if (key == "equipment" && (normalized is not JsonArray units ||
                ExpectedEquipmentCount(opening) is not int expected || units.Count != expected))
            { invalidField = key; return false; }
            if (normalized is null) details.Remove(key);
            else details[key] = normalized;
        }
        foreach (var pair in new[] { ("volumeValue", "volumeUnit"), ("cargoValue", "cargoValueCurrency") })
        {
            if (details[pair.Item1] is not null && details[pair.Item2] is null)
            { invalidField = pair.Item2; return false; }
        }
        opening["originDetails"] = details;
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

    private static bool TryValue(string key, JsonElement value, out JsonNode? node)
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
        if (key is "whs" or "carrier")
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
        if (!Dates.Contains(key) && !Flags.Contains(key) && !Text.Contains(key) && !Units.Contains(key)
            && key is not ("packageCount" or "volumeValue" or "cargoValue" or "equipment")) return false;
        if (value.ValueKind == JsonValueKind.Null) return true;
        if (key == "equipment") return TryEquipment(value, out node);
        if (Flags.Contains(key))
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            node = JsonValue.Create(value.GetBoolean()); return true;
        }
        if (key is "packageCount" or "volumeValue" or "cargoValue")
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number) || number < 0 || number > 1_000_000_000_000m
                || (key == "packageCount" && (decimal.Truncate(number) != number || number > int.MaxValue))) return false;
            node = JsonValue.Create(number); return true;
        }
        if (value.ValueKind != JsonValueKind.String) return false;
        var text = value.GetString()!.Trim();
        if (text.Length == 0) return true;
        if (Dates.Contains(key) && !IsDate(text)) return false;
        if (key == "volumeUnit" && text is not ("CBM" or "CFT")) return false;
        if (key == "cargoValueCurrency" && (text.Length != 3 || text.Any(ch => ch < 'A' || ch > 'Z'))) return false;
        if (text.Length > (key == "cargoDescription" ? 4000 : 250)) return false;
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

    private static bool TryEquipment(JsonElement value, out JsonNode? node)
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
                if (property.Name is not ("containerNumber" or "sealNumber" or "equipmentLoadedDate") ||
                    property.Value.ValueKind != JsonValueKind.String) return false;
                var text = property.Value.GetString()!.Trim();
                if (text.Length > 100 || (property.Name == "equipmentLoadedDate" && text.Length > 0 && !IsDate(text))) return false;
                result[property.Name] = text;
            }
            var number = result["containerNumber"]?.ToString() ?? "";
            if (number.Length > 0 && !numbers.Add(number)) return false;
            rows.Add(result);
        }
        node = rows; return true;
    }
}
