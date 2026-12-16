using System.Net.Http.Headers;
using System.Text.Json;
using Dhole.Operations.Application.TerrestrialDocuments;

namespace Dhole.Operations.Api.Endpoints;

internal static class RoadDocumentPartyProjection
{
    internal static Guid[] PartyIds(JsonElement root, string key)
    {
        if (root.ValueKind != JsonValueKind.Object) return [];
        if (!root.TryGetProperty(key, out var value) &&
            (!root.TryGetProperty("originDetails", out var legacy) || legacy.ValueKind != JsonValueKind.Object ||
             !legacy.TryGetProperty(key, out value))) return [];
        var nodes = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : new[] { value };
        return nodes.Where(x => x.ValueKind == JsonValueKind.String && x.TryGetGuid(out _))
            .Select(x => x.GetGuid()).Where(id => id != Guid.Empty).Distinct().Take(25).ToArray();
    }

    private static string Read(JsonElement root, string key) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";

    internal static async Task<Dictionary<string, RoadInheritedField>> ReadAsync(string openingJson,
        string? origin, string? destination, string modality, HttpContext http, CancellationToken ct)
    {
        var fields = RoadDocumentSharedFields.Read(openingJson, origin, destination, modality);
        using var opening = JsonDocument.Parse(string.IsNullOrWhiteSpace(openingJson) ? "{}" : openingJson);
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        var factory = http.RequestServices.GetRequiredService<IHttpClientFactory>();
        var valid = Uri.TryCreate(config["Crm:ApiBaseUrl"], UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo);
        AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer);
        var authorized = valid && bearer is not null && bearer.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase);
        async Task<JsonDocument?> Get(string relative)
        {
            if (!authorized) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(uri!.ToString().TrimEnd('/') + "/"), relative));
            request.Headers.Authorization = bearer;
            try
            {
                using var response = await factory.CreateClient("crm-operations-contacts")
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return null;
                return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            }
            catch (HttpRequestException) { return null; }
            catch (JsonException) { return null; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        }
        foreach (var (key, role, name, tax, address) in new[] {
            ("shippers", "shipper", "shipper", "shipperTaxId", "shipperAddress"),
            ("consignee", "consignee", "consignee", "consigneeTaxId", "consigneeAddress"),
            ("notify", "notify", "notifyParty", "notifyTaxId", "notifyAddress") })
        {
            var ids = PartyIds(opening.RootElement, key);
            if (ids.Length == 0) continue;
            // A linked identity must never fall back to stale OCR text or another account.
            fields[name] = new("", "CRM");
            fields[tax] = new("", "CRM");
            fields[address] = new("", "CRM");
            var selected = Uri.EscapeDataString(string.Join(",", ids.Select(id => id.ToString("D"))));
            using var result = await Get($"api/crm/pricing-client-options?mode=operations&originPartyRole={role}&selectedPartyIds={selected}&pageSize=25&includeRoadDocumentAddress=true");
            if (result is null || Read(result.RootElement, "originPartyRole") != role ||
                !result.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
            var matches = new Dictionary<Guid, (string Name, string Tax, string Address, bool AddressProjected)>();
            var invalid = false;
            foreach (var item in items.EnumerateArray())
            {
                if (Read(item, "kind") != "account" || !Guid.TryParse(Read(item, "id"), out var id) ||
                    !ids.Contains(id) || !matches.TryAdd(id, (
                        Read(item, "legalName") is { Length: > 0 } legal ? legal : Read(item, "displayName"),
                        Read(item, "taxId"), Read(item, "roadDocumentAddress"),
                        item.TryGetProperty("roadDocumentAddress", out var projected) && projected.ValueKind == JsonValueKind.String)))
                { invalid = true; break; }
            }
            if (invalid || matches.Count != ids.Length || matches.Values.Any(x => string.IsNullOrWhiteSpace(x.Name))) continue;
            fields[name] = new(string.Join(" · ", ids.Select(id => matches[id].Name)), "CRM");
            if (matches.Values.All(x => !string.IsNullOrWhiteSpace(x.Tax)))
                fields[tax] = new(string.Join(" · ", ids.Select(id => matches[id].Tax)), "CRM");
            // CRM resolves addresses under the same authorized party selection as name and tax ID.
            // During rolling deployment, the older endpoint can still return no projected field.
            if (matches.Values.All(x => x.AddressProjected))
            {
                if (matches.Values.All(x => x.Address.Length > 0))
                    fields[address] = new(string.Join(" · ", ids.Select(id => matches[id].Address)), "CRM");
                continue;
            }
            if (ids.Length != 1) continue;
            var accountId = ids[0];
            using var addresses = await Get($"api/crm/accounts/{accountId:D}/addresses");
            if (addresses is not null && addresses.RootElement.ValueKind == JsonValueKind.Array)
            {
                var candidates = addresses.RootElement.EnumerateArray().Where(row =>
                    Guid.TryParse(Read(row, "accountId"), out var id) && id == accountId &&
                    string.IsNullOrWhiteSpace(Read(row, "contactId")))
                    .Select(row => Read(row, "addressText")).Where(x => x.Length > 0).Distinct().ToArray();
                if (candidates.Length == 1) fields[address] = new(candidates[0], "CRM");
            }
        }
        return fields;
    }
}
