using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Original measurements stay independent of their normalized counterparts.
/// Actual weight is written only by the Origin workflow, never by Aperturas.</summary>
public static class OperationsCargoMeasurements
{
    private static readonly string[] OriginKeys = ["actualWeightValue", "actualWeightUnit", "actualWeightKg", "equipmentUnits", "originDetails", "invoiceReferences"];
    private static readonly string[] LegacyWeightKeys = ["weightValue", "weightUnit", "weightKg"];
    public static JsonObject Parse(string json) => JsonNode.Parse(json) as JsonObject
        ?? throw new ArgumentException("Opening data must be an object.");
    private static string? Text(JsonNode? node) => node is JsonValue ? node.ToString().Trim() : null;
    public static decimal? Positive(JsonNode? node) =>
        decimal.TryParse(Text(node), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)
        && amount > 0 && amount <= 1000000000000m ? amount : null;

    public static decimal ToKg(decimal value, string unit) => value > 0 && value <= 1000000000000m
        ? unit switch { "KG" => value, "LB" => value * 0.45359237m, _ => throw new ArgumentException("Invalid weight unit.") }
        : throw new ArgumentException("Invalid weight.");

    private static void Normalize(JsonObject data, string valueKey, string unitKey, string normalizedKey,
        IReadOnlyDictionary<string, decimal> factors, bool optionalUnit = false)
    {
        if (string.IsNullOrWhiteSpace(Text(data[valueKey])))
        {
            if (optionalUnit && data.ContainsKey(valueKey)) data[valueKey] = null;
            if (optionalUnit && data.ContainsKey(unitKey) && string.IsNullOrWhiteSpace(Text(data[unitKey]))) data[unitKey] = null;
            return;
        }
        var value = Positive(data[valueKey]) ?? throw new ArgumentException("Invalid measurement: " + valueKey);
        var unit = Text(data[unitKey])?.ToUpperInvariant() ?? "";
        if (optionalUnit && unit.Length == 0)
        {
            data[unitKey] = null;
            data[normalizedKey] = null;
            return;
        }
        if (!factors.TryGetValue(unit, out var factor)) throw new ArgumentException("Invalid measurement unit: " + unitKey);
        data[unitKey] = unit;
        data[normalizedKey] = value * factor;
    }

    public static void NormalizeOpening(JsonObject data, bool allowUnspecifiedVolume = false, IReadOnlySet<string>? changedFields = null)
    {
        bool Changed(string value,string unit,string normalized) => changedFields is null ||
            changedFields.Contains(value) || changedFields.Contains(unit) || changedFields.Contains(normalized);
        if (changedFields is not null)
            foreach (var (value,normalized) in new[] { ("estimatedWeightValue","estimatedWeightKg"),("volumeValue","volumeCbm"),("lengthValue","lengthCm"),("widthValue","widthCm"),("heightValue","heightCm") })
                if (changedFields.Contains(value) && string.IsNullOrWhiteSpace(Text(data[value]))) data[normalized]=null;
        if (Changed("estimatedWeightValue","estimatedWeightUnit","estimatedWeightKg"))
            Normalize(data, "estimatedWeightValue", "estimatedWeightUnit", "estimatedWeightKg",
            new Dictionary<string, decimal> { ["KG"] = 1, ["LB"] = 0.45359237m });
        // Existing Pricing openings used zero as the sentinel for an unknown volume.
        // Keep manual creation strict and never treat negative or malformed values as missing.
        if (Changed("volumeValue","volumeUnit","volumeCbm") && allowUnspecifiedVolume && decimal.TryParse(Text(data["volumeValue"]), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var volume) && volume == 0m)
        {
            data["volumeValue"] = null;
            data["volumeCbm"] = null;
        }
        if (Changed("volumeValue","volumeUnit","volumeCbm"))
            Normalize(data, "volumeValue", "volumeUnit", "volumeCbm",
            new Dictionary<string, decimal> { ["CBM"] = 1, ["CFT"] = 0.028316846592m });
        foreach (var axis in new[] { "length", "width", "height" })
            if (Changed(axis + "Value",axis + "Unit",axis + "Cm"))
            Normalize(data, axis + "Value", axis + "Unit", axis + "Cm",
                new Dictionary<string, decimal> { ["CM"] = 1, ["M"] = 100, ["IN"] = 2.54m }, optionalUnit: true);
    }

    public static void RejectOriginOnCreate(JsonObject data)
    {
        if (OriginKeys.Any(data.ContainsKey) ||
            !string.IsNullOrWhiteSpace(Text(data["weightValue"])) ||
            !string.IsNullOrWhiteSpace(Text(data["weightKg"])) ||
            !string.IsNullOrWhiteSpace(Text(data["invoiceReference"])))
            throw new ArgumentException("Actual weight, individual equipment and invoice references belong to Origin.");
        if (data.TryGetPropertyValue("clientPoReference", out var reference) && reference is not null)
        {
            if (reference is not JsonValue value || !value.TryGetValue<string>(out var po) || po is null || po.Length > 250)
                throw new ArgumentException("Commercial reference must be text of at most 250 characters.");
            data["clientPoReference"] = po.Trim();
        }
    }

    public static void SetOriginReferences(JsonObject data, string? clientPoReference, string? invoiceReference)
    {
        // Omitted values are preserved for compatibility with older Origin clients.
        var po = clientPoReference?.Trim();
        var invoice = invoiceReference?.Trim();
        if (po?.Length > 250 || invoice?.Length > 250)
            throw new ArgumentException("Origin reference exceeds 250 characters.");
        if (po is not null) data["clientPoReference"] = po;
        if (invoice is not null)
        {
            if (!string.IsNullOrWhiteSpace(Text(data["invoiceReference"]))) AddInvoiceReference(data, Text(data["invoiceReference"])!);
            if (invoice.Length > 0) AddInvoiceReference(data, invoice);
            data["invoiceReference"] = invoice;
        }
    }

    public static void AddInvoiceReference(JsonObject data, string number)
    {
        number = number.Trim();
        if (number.Length is 0 or > 250) throw new ArgumentException("Invalid invoice reference.");
        var references = data["invoiceReferences"] as JsonArray;
        if (references is null)
        {
            references = new JsonArray();
            data["invoiceReferences"] = references;
        }
        void Add(string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !references.Any(item => string.Equals(Text(item), value, StringComparison.Ordinal)))
                references.Add(value);
        }
        Add(Text(data["invoiceReference"]));
        Add(number);
        if (string.IsNullOrWhiteSpace(Text(data["invoiceReference"]))) data["invoiceReference"] = number;
    }

    public static bool CorrectInvoiceReference(JsonObject data, string previous, string replacement)
    {
        previous = previous.Trim();
        replacement = replacement.Trim();
        if (previous.Length == 0 || replacement.Length is 0 or > 160) return false;
        var primary = Text(data["invoiceReference"]);
        var refs = (data["invoiceReferences"] as JsonArray)?.Select(Text).OfType<string>().ToList() ?? [];
        if (!string.IsNullOrWhiteSpace(primary) && !refs.Contains(primary, StringComparer.Ordinal)) refs.Add(primary);
        if (!refs.Contains(previous, StringComparer.Ordinal)) return false;
        data["invoiceReferences"] = new JsonArray(refs.Select(x => x == previous ? replacement : x)
            .Distinct(StringComparer.Ordinal).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        if (primary == previous) data["invoiceReference"] = replacement;
        return true;
    }

    public static void PreserveOriginFields(JsonObject incoming, JsonObject previous)
    {
        // ReadForClient exposes a computed, read-only legacy projection even when
        // the persisted case has no nested originDetails. Accept an unchanged echo
        // from older Aperturas clients, but never use it as a write source.
        var sharedPrevious = OperationsOriginDetails.ReadShared(previous);
        if (incoming["originDetails"] is JsonObject projection &&
            (JsonNode.DeepEquals(projection, OperationsOriginDetails.ProjectDetails(sharedPrevious)) ||
             JsonNode.DeepEquals(projection, previous["originDetails"])))
            incoming.Remove("originDetails");

        // Compare against the same canonical representation emitted by GET.
        // In particular, legacy nested equipment may appear as equipmentUnits
        // only in the read model; this is not a new write by Aperturas.
        previous = sharedPrevious;

        foreach (var key in OriginKeys.Concat(LegacyWeightKeys))
        {
            var old = previous[key];
            var next = incoming[key];
            if (next is not null && !(key == "weightUnit" && old is null && Text(next) == "KG") && !string.IsNullOrWhiteSpace(Text(next)) &&
                !JsonNode.DeepEquals(old, next))
                throw new ArgumentException("Origin-only field: " + key);
            // Objects and arrays must also be protected, including null or missing data.
            if (next is JsonArray or JsonObject && !JsonNode.DeepEquals(old, next))
                throw new ArgumentException("Origin-only field: " + key);
            if (previous.ContainsKey(key)) incoming[key] = old?.DeepClone();
            else incoming.Remove(key);
        }
        OperationsOriginDetails.PreserveSharedFields(incoming, previous);
        // Stage permissions protect previously confirmed planning, not a separate data store.
        foreach (var key in new[] { "etm", "eta", "clientPoReference", "invoiceReference", "sharedItineraryId", "sharedScheduleAppliedId", "sharedScheduleAppliedVersion" })
        {
            if (previous.ContainsKey(key)) incoming[key] = previous[key]?.DeepClone();
            else incoming.Remove(key);
        }
        // Aperturas can now capture the consolidation reference. Older clients may omit it.
        if (!incoming.ContainsKey("consolidationId"))
        {
            foreach (var key in new[] { "consolidationId", "consolidationNumber" })
                if (previous.ContainsKey(key)) incoming[key] = previous[key]?.DeepClone();
            if (string.IsNullOrWhiteSpace(Text(incoming["consolidationReference"])) && previous.ContainsKey("consolidationReference"))
                incoming["consolidationReference"] = previous["consolidationReference"]?.DeepClone();
        }
        if (previous.ContainsKey("quotedWeightKg"))
            incoming["quotedWeightKg"] = previous["quotedWeightKg"]?.DeepClone();
        else incoming.Remove("quotedWeightKg");
    }

    public static void ConfirmWeight(JsonObject data, decimal value, string unit)
    {
        unit = unit.Trim().ToUpperInvariant();
        var normalized = ToKg(value, unit);
        if (Positive(data["estimatedWeightValue"]) is null && Positive(data["quotedWeightKg"]) is decimal quoted)
        {
            data["estimatedWeightValue"] = quoted;
            data["estimatedWeightUnit"] = "KG";
            data["estimatedWeightKg"] = quoted;
        }
        data["actualWeightValue"] = value;
        data["actualWeightUnit"] = unit;
        data["actualWeightKg"] = normalized;
    }
}
