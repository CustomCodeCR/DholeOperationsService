using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dhole.Operations.Domain.Services;

/// <summary>Minimal invalidation projection; the original message remains on the
/// source stream. This is not a business event parser or an authorization policy.</summary>
public static class OperationsRealtimeEnvelope
{
    public sealed record Projection(Guid? CaseId, Guid? TeamId, long? Version, string Fingerprint, Guid? ScheduleId = null, Guid? InventoryId = null, bool CostOnly = false, bool CommercialOnly = false, Guid? CostLineId = null);
    public static string Fingerprint(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

    // This stream also carries Pricing review commands for their own consumer group.
    public static bool IsSeparateBusinessEvent(string type) => type is
        "pricing.operations-review.resolved.v1" or "pricing.operations-review.revision-saved.v1" or
        "pricing.operations-review.recovery-requested.v1" or "pricing.operations-review.started.v1";

    public sealed record WireEvent(Guid Id, string Type, string Payload);
    public static WireEvent? ParseWire(Func<string, string> field)
    {
        string Resolve(params string[] names)
        {
            var values = names.Select(field).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal).ToArray();
            return values.Length == 1 ? values[0] : "";
        }
        var type = Resolve("type", "message_type");
        var payload = Resolve("data", "payload_json");
        var source = Resolve("sourceService", "header:source_service");
        var ids = new[] { field("id"), field("header:event_id"), field("header:message_id") }
            .Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
        if (source != "DholeOperationsService" || ids.Length == 0 ||
            !Guid.TryParse(ids[0], out var id) || id == Guid.Empty ||
            ids.Any(x => !Guid.TryParse(x, out var other) || id != other) ||
            string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(payload)) return null;
        return new(id, type, payload);
    }

    public static Projection? Parse(string type, string payload)
    {
        if (!type.StartsWith("operations.", StringComparison.Ordinal) || type.Length > 150 ||
            string.IsNullOrWhiteSpace(payload) || payload.Length > 262144) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            Guid? Id(string name) => root.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String && Guid.TryParse(value.GetString(), out var id) &&
                id != Guid.Empty ? id : null;
            var caseId = Id("caseId");
            var teamId = Id("teamId");
            var scheduleId = type == "operations.consolidation-itinerary.changed.v1" ? Id("scheduleId") : null;
            var inventoryId=type=="operations.inventory.changed.v1" ? Id("inventoryId") : null;
            if (caseId is null && teamId is null && scheduleId is null && inventoryId is null) return null;
            long? version = (root.TryGetProperty("version", out var revision) || root.TryGetProperty("Version", out revision)) &&
                revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var v) && v > 0 ? v : null;
            var costOnly = root.TryGetProperty("costOnly", out var cost) && cost.ValueKind == JsonValueKind.True;
            var commercialOnly = root.TryGetProperty("commercialOnly", out var commercial) && commercial.ValueKind == JsonValueKind.True;
            return new(caseId, teamId, version, Fingerprint(payload), scheduleId, inventoryId, costOnly, commercialOnly, costOnly ? Id("costLineId") : null);
        }
        catch (JsonException) { return null; }
    }

    public static string ReceiptFingerprint(string stored)
    {
        try
        {
            using var doc = JsonDocument.Parse(stored);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("projectionVersion", out var schema) && schema.ValueKind == JsonValueKind.Number &&
                schema.TryGetInt32(out var version) && version == 1 &&
                doc.RootElement.TryGetProperty("fingerprint", out var value) && value.ValueKind == JsonValueKind.String &&
                value.GetString() is { Length: 64 } fingerprint && fingerprint.All(Uri.IsHexDigit))
                return fingerprint;
        }
        catch (JsonException) { }
        return Fingerprint(stored); // compatible with previously retained raw receipts
    }

    public static Guid QuarantineId(string stream, string entryId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(stream + "\n" + entryId)).AsSpan(0, 16));
}
