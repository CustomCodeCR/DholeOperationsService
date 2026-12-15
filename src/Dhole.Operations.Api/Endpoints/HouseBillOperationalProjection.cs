using System.Globalization;
using System.Text.Json;
using Dhole.Operations.Application.MaritimeDocuments;

namespace Dhole.Operations.Api.Endpoints;

// Internal projection for the own-HBL workflow. Caller must first validate
// case access, active document scope and the selected maritime leg.
internal static class HouseBillOperationalProjection
{
    internal static bool SupportsDirectMaritime(string modality, string? openingJson)
    {
        if (modality is not ("FCL" or "LCL")) return false;
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(openingJson) ? "{}" : openingJson);
            var transport = Display(Get(document.RootElement, "transportType"))?.ToUpperInvariant();
            // Multimodal or unknown transport requires a validated leg selection.
            return transport is "MARITIME" or "SEA" or "OCEAN";
        }
        catch (JsonException) { return false; }
    }

    internal static async Task<HouseBillDraft> ReadAsync(string openingJson,
        string? origin, string? destination, string modality, bool directMaritime,
        HttpContext http, CancellationToken ct)
    {
        var parties = await RoadDocumentPartyProjection.ReadAsync(openingJson, origin, destination, modality, http, ct);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(openingJson) ? "{}" : openingJson);
        var root = doc.RootElement;
        var legacy = Get(root, "originDetails");
        JsonElement Field(string key) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var v)
            ? v : Get(legacy, key);
        string? Value(string key) => Display(Field(key));
        string? PartyField(string key) => parties.TryGetValue(key, out var f) && !string.IsNullOrWhiteSpace(f.Value) ? f.Value : null;
        HouseBillParty Party(string name, string address, string tax) =>
            new(PartyField(name), PartyField(address), PartyField(tax), null, null);

        var equipment = Field("equipmentUnits");
        if (equipment.ValueKind == JsonValueKind.Undefined) equipment = Get(legacy, "equipment");
        var lines = new List<HouseBillCargoLine>();
        if (modality == "FCL" && equipment.ValueKind == JsonValueKind.Array)
        {
            if (equipment.GetArrayLength() > 200) throw new InvalidOperationException("HBL_EQUIPMENT_LIMIT");
            foreach (var unit in equipment.EnumerateArray())
            {
                // Never assign case-level totals to one or every container.
                lines.Add(new(Display(Get(unit, "containerNumber")), Display(Get(unit, "sealNumber")),
                    Display(Get(unit, "marks")), Display(Get(unit, "equipmentName")) ?? Display(Get(unit, "equipmentType")),
                    Packages(Get(unit, "packageCount")), Display(Get(unit, "packageType")),
                    Display(Get(unit, "cargoDescription")), Weight(Get(unit, "weightValue"), Get(unit, "weightUnit")),
                    Volume(Get(unit, "volumeValue"), Get(unit, "volumeUnit"))));
            }
        }
        else if (modality == "LCL")
        {
            lines.Add(new(null, null, Value("marks"), null, Packages(Field("packageCount")),
                Value("packageType"), Value("cargoDescription"),
                Weight(Field("actualWeightValue"), Field("actualWeightUnit")),
                Volume(Field("volumeValue"), Field("volumeUnit"))));
        }

        // Do not reuse an existing external HBL/MBL as a newly issued identity.
        // Forwarder, delivery office, payment, amount and issue date require
        // authorized configuration/commercial projection or explicit review.
        return new(Value("bookingNumber"), null, Value("exportReferences"),
            Party("shipper", "shipperAddress", "shipperTaxId"),
            Party("consignee", "consigneeAddress", "consigneeTaxId"),
            Party("notifyParty", "notifyAddress", "notifyTaxId"),
            null, null, PartyField("cargoOrigin"), null, Value("placeOfReceipt"),
            Value("departureVessel"), Value("departureVoyage"),
            Value("portOfLoading") ?? (directMaritime ? Value("pol") : null),
            Value("portOfDischarge") ?? (directMaritime ? Value("pod") : null),
            Value("placeOfDelivery"), null, null, null, null, null, null, lines);
    }

    private static JsonElement Get(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v) ? v : default;

    private static string? Display(JsonElement v)
    {
        var s = v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
        return string.IsNullOrWhiteSpace(s) || Guid.TryParse(s, out _) ? null : s;
    }

    private static decimal? Number(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var n)) return n;
        return v.ValueKind == JsonValueKind.String &&
            decimal.TryParse(v.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out n) ? n : null;
    }

    private static int? Packages(JsonElement v) =>
        Number(v) is decimal n && n is >= 1 and <= 10000000 && decimal.Truncate(n) == n ? (int)n : null;

    private static decimal? Weight(JsonElement v, JsonElement unit) => Measure(v, unit, true);
    private static decimal? Volume(JsonElement v, JsonElement unit) => Measure(v, unit, false);

    private static decimal? Measure(JsonElement v, JsonElement unit, bool weight)
    {
        if (Number(v) is not decimal n || n is <= 0 or > 1000000000m) return null;
        var code = Display(unit)?.ToUpperInvariant();
        decimal? factor = (weight, code) switch
        {
            (true, "KG" or "KGS") => 1m,
            (true, "LB" or "LBS") => 0.45359237m,
            (false, "CBM" or "M3" or "M³") => 1m,
            (false, "CFT" or "FT3" or "FT³") => 0.028316846592m,
            _ => null
        };
        if (!factor.HasValue) return null;
        var result = decimal.Round(n * factor.Value, 3, MidpointRounding.AwayFromZero);
        return result > 0 ? result : null;
    }
}
