using System.Text.Json;

namespace Dhole.Operations.Domain.Services;

/// <summary>Only references persisted in the accepted commercial snapshot; never arbitrary client IDs.</summary>
public static class OperationsQuoteDocumentReferences
{
    public static Guid[] Read(string? snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson)) return [];
        try
        {
            using var parsed = JsonDocument.Parse(snapshotJson);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object) return [];
            var ids = new HashSet<Guid>();
            foreach (var property in parsed.RootElement.EnumerateObject())
            {
                if (!property.Name.Equals("documentStorageIds", StringComparison.OrdinalIgnoreCase) ||
                    property.Value.ValueKind != JsonValueKind.Array) continue;
                foreach (var value in property.Value.EnumerateArray())
                    if (value.ValueKind == JsonValueKind.String &&
                        Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty)
                        ids.Add(id);
            }
            return ids.ToArray();
        }
        catch (JsonException) { return []; }
    }
}
