using System.Text.Json;

namespace Dhole.Operations.Domain.Services;

/// <summary>Applicable operational states; departure is deliberately excluded.</summary>
public static class OperationsOriginStatusPolicy
{
    public static string[] Allowed(string modality, string openingDataJson)
    {
        return OperationsOperationalStatusCatalog.LegacyOriginSelectable(modality, RequiresPickup(openingDataJson));
    }

    private static bool RequiresPickup(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("requiresPickup", out var value) &&
                value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }
}
