using System.Globalization;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Domain.Services;

/// <summary>Manually confirmed origin references. Date-only fields retain their
/// precision; document references do not imply that a document was uploaded.</summary>
public static class OperationsOriginCoordination
{
    public const string StorageKey = "originCoordination";
    private static readonly Dictionary<string, string> FieldProfiles = new(StringComparer.Ordinal)
    {
        ["shippingOrderDate"] = "shippingOrder",
        ["cargoReadyDate"] = "cargoReadyDate",
        ["hbl"] = "hbl",
        ["booking"] = "booking",
        ["mbl"] = "mbl",
        ["departureVessel"] = "departureVessel",
        ["departureVoyage"] = "departureVoyage",
        ["warehouseEntryNumber"] = "warehouseEntryNumber"
    };

    public static Dictionary<string, string> Read(JsonObject data, OperationsOriginProfile.Profile profile)
    {
        var allowed = profile.Fields.Select(field => field.Code).ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (data[StorageKey] is not JsonObject saved) return result;
        foreach (var field in FieldProfiles)
            if (allowed.Contains(field.Value) && saved[field.Key] is JsonValue value &&
                value.TryGetValue<string>(out var text) && text is not null)
                result[field.Key] = text;
        return result;
    }

    public static void Apply(JsonObject data, OperationsOriginProfile.Profile profile,
        IReadOnlyDictionary<string, string?> patch)
    {
        var allowed = profile.Fields.Select(field => field.Code).ToHashSet(StringComparer.Ordinal);
        var next = data[StorageKey]?.DeepClone() as JsonObject ?? new JsonObject();
        foreach (var entry in patch)
        {
            if (!FieldProfiles.TryGetValue(entry.Key, out var field) || !allowed.Contains(field) ||
                entry.Value is null)
                throw new ArgumentException("Origin coordination field is not applicable.");
            var value = entry.Value.Trim();
            if (value.Length > 250 || value.Any(char.IsControl))
                throw new ArgumentException("Invalid origin coordination reference.");
            if ((entry.Key is "shippingOrderDate" or "cargoReadyDate") && value.Length > 0 &&
                !DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new ArgumentException("Invalid origin coordination date.");
            if (value.Length == 0) next.Remove(entry.Key);
            else next[entry.Key] = value;
        }
        // Assign only after the complete patch is validated.
        data[StorageKey] = next;
    }
}
