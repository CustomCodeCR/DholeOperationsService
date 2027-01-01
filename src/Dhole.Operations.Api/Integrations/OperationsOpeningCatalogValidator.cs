using System.Net.Http.Headers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.Api.Integrations;

/// <summary>Checks active Config catalog identities; client-provided terminal labels cannot authorize a route.</summary>
public sealed class OperationsOpeningCatalogValidator(IHttpClientFactory factory, IConfiguration configuration)
{
    public sealed record Resolution(string? ErrorCode, int StatusCode, string[] Fields, string? Label = null, string? Code = null);
    private sealed record Selection(string Group, string Field, string Id, string Code, string Label, string? Terminal);
    private static string Text(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";

    public async Task<Resolution> ValidateRoadCarrierAsync(Guid supplier, Guid origin, Guid destination, string authorization, CancellationToken ct)
    {
        if (supplier == Guid.Empty || origin == Guid.Empty || destination == Guid.Empty) return new("OPERATIONS_ROAD_ROUTE_REQUIRED", 400, []);
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new("CONFIG_NOT_CONFIGURED", 503, []);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) || !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new("AUTHORIZATION_REQUIRED", 401, []);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
            $"api/config/srm/operations-road-supplier-coverage?originId={origin:D}&destinationId={destination:D}"));
        request.Headers.Authorization = bearer;
        try
        {
            using var response = await factory.CreateClient("config-operations-opening").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new("OPERATIONS_SRM_COVERAGE_UNAVAILABLE", (int)response.StatusCode == 403 ? 403 : 503, []);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
            foreach (var row in json.RootElement.EnumerateArray())
                if (Guid.TryParse(Text(row, "supplierId"), out var id) && id == supplier && Text(row, "transportMode") == "land" &&
                    Text(row, "supplierName").Length > 0)
                    return new(null, 200, [], Text(row, "supplierName"));
            return new("OPERATIONS_SRM_SUPPLIER_NOT_COVERED", 409, ["roadCarrier"]);
        }
        catch (HttpRequestException) { return new("CONFIG_UNAVAILABLE", 503, []); }
        catch (JsonException) { return new("CONFIG_INVALID_CONTRACT", 503, []); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new("CONFIG_TIMEOUT", 503, []); }
    }

    public async Task<Resolution> ValidateAsync(string openingData, string authorization, CancellationToken ct,
        QuotedRoutingScope? verifiedRoute = null)
    {
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new("CONFIG_NOT_CONFIGURED", 503, []);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new("AUTHORIZATION_REQUIRED", 401, []);

        try
        {
            using var document = JsonDocument.Parse(openingData);
            var data = document.RootElement;
            var terminal = Text(data, "transportType").ToUpperInvariant() switch { "AIR" => "APT", "ROAD" => "SD", _ => "CY" };
            var selections = new List<Selection>
            {
                new("pol", "pol", Text(data, "polCatalogId"), Text(data, "polCatalogCode"), Text(data, "pol"), terminal),
                new("poe", "poe", Text(data, "poeCatalogId"), Text(data, "poeCatalogCode"), Text(data, "poe"), terminal)
            };
            var pricingParity = data.TryGetProperty("openingValidationVersion", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out var rule) && rule >= 3;
            var directModality = OperationsCommercialRoutingScope.CanInheritPod(Text(data, "shipmentType"),
                Text(data, "shipmentType"), Text(data, "transportType"));
            var hasPod = OperationsCommercialRoutingScope.HasPod(Text(data, "pod"), Text(data, "podCatalogCode"), Text(data, "podCatalogId"));
            if (directModality ? hasPod : !pricingParity || (terminal == "CY" && Text(data, "pod").Length > 0))
                selections.Add(new("pod", "pod", Text(data, "podCatalogId"), Text(data, "podCatalogCode"), Text(data, "pod"), "SD"));
            var shipment = Text(data, "shipmentType").ToUpperInvariant();
            var warehouseRequired = OperationsOpeningDraftPolicy.WarehouseApplies(
                pricingParity && revision.GetInt32() >= 5 ? shipment : "",
                Text(data, "warehouseId"), Text(data, "warehouseAddress"), Text(data, "whsName"));
            var linkedWarehouseRequired = warehouseRequired && pricingParity && revision.GetInt32() >= 7;
            var warehouseGroups = new[] { "pricing-warehouses", "warehouses", "whs", "fca-warehouses" };
            if (linkedWarehouseRequired && (!Guid.TryParse(Text(data, "warehouseId"), out var warehouseId) || warehouseId == Guid.Empty ||
                !Guid.TryParse(Text(data, "agentId"), out var agentId) || agentId == Guid.Empty))
                return new("APERTURE_CATALOG_INVALID", 409, ["whsName", "agentReference"]);
            if (warehouseRequired && Text(data, "warehouseId").Length > 0)
            {
                var group = Text(data, "warehouseCatalogGroup");
                if (!warehouseGroups.Contains(group)) return new("APERTURE_CATALOG_INVALID", 409, ["whsName"]);
                selections.Add(new(group, "whsName", Text(data, "warehouseId"), Text(data, "warehouseCatalogCode"), Text(data, "whsName"), null));
            }
            if ((shipment is "FCL" or "FTL") && data.TryGetProperty("equipment", out var equipment) && equipment.ValueKind == JsonValueKind.Array)
            {
                var group = shipment == "FTL" ? "land-equipment-sizes" : "container-types";
                foreach (var row in equipment.EnumerateArray())
                    selections.Add(new(group, "equipment", Text(row, "equipmentCatalogId"), Text(row, "equipmentCatalogCode"), Text(row, "equipmentType"), null));
            }
            if (pricingParity && revision.GetInt32() >= 4)
            {
                if (!data.TryGetProperty("services", out var services) || services.ValueKind != JsonValueKind.Array ||
                    !data.TryGetProperty("serviceSelections", out var serviceSelections) || serviceSelections.ValueKind != JsonValueKind.Array)
                    return new("APERTURE_CATALOG_INVALID", 409, ["services"]);
                var serviceIds = services.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToArray();
                var serviceRows = serviceSelections.EnumerateArray().ToArray();
                if ((revision.GetInt32() < 10 && serviceIds.Length == 0) || serviceIds.Length != serviceRows.Length ||
                    serviceIds.Distinct().Count() != serviceIds.Length ||
                    !serviceIds.ToHashSet().SetEquals(serviceRows.Select(x => Text(x, "id"))))
                    return new("APERTURE_CATALOG_INVALID", 409, ["services"]);
                foreach (var row in serviceRows)
                    selections.Add(new("pricing-services", "services", Text(row, "id"), Text(row, "code"), Text(row, "label"), null));
                if (data.TryGetProperty("providerSelections", out var providers) && providers.ValueKind == JsonValueKind.Array)
                {
                    var seen = new HashSet<string>();
                    foreach (var row in providers.EnumerateArray())
                    {
                        var field = Text(row, "field");
                        if (verifiedRoute is not null &&
                            (field == "carrierReference" || field == "agentReference" && !linkedWarehouseRequired))
                            continue;
                        var group = Text(row, "group");
                        if (!seen.Add(field) || !((field == "carrierReference" && group == "carriers" && terminal == "CY" && (revision.GetInt32() < 5 || shipment == "FCL")) ||
                            (field == "agentReference" && group == "agents")) ||
                            Text(row, "label") != Text(data, field))
                            return new("APERTURE_CATALOG_INVALID", 409, [field]);
                        selections.Add(new(group, field, Text(row, "id"), Text(row, "code"), Text(row, "label"), null));
                    }
                    foreach (var field in new[] { "carrierReference", "agentReference" })
                        if ((verifiedRoute is null || field == "agentReference" && linkedWarehouseRequired) &&
                            Text(data, field).Length > 0 && !seen.Contains(field))
                            return new("APERTURE_CATALOG_INVALID", 409, [field]);
                }
            }
            if (linkedWarehouseRequired && !selections.Any(selection =>
                selection.Field == "agentReference" && selection.Group == "agents" &&
                Guid.TryParse(selection.Id, out var selectedAgent) &&
                Guid.TryParse(Text(data, "agentId"), out var submittedAgent) && selectedAgent == submittedAgent))
                return new("APERTURE_CATALOG_INVALID", 409, ["agentReference"]);

            // Approval has already verified the persisted route against the active location catalog.
            if (verifiedRoute is not null)
                selections.RemoveAll(selection =>
                {
                    var point = selection.Field switch
                    {
                        "pol" => verifiedRoute.Pol,
                        "poe" => verifiedRoute.Poe,
                        "pod" => verifiedRoute.Pod,
                        _ => null
                    };
                    return point is not null && (Guid.TryParse(selection.Id, out var id) && id == point.Id ||
                        selection.Id.Length == 0 && (selection.Label.Length > 0 || selection.Code.Length > 0)) ||
                        !pricingParity && selection.Field == "pod" && point is null &&
                        selection.Id.Length == 0 && selection.Label.Length == 0;
                });

            var invalidIdentity = selections.Where(x => !Guid.TryParse(x.Id, out var id) || id == Guid.Empty || string.IsNullOrWhiteSpace(x.Code) || x.Code.Length > 200)
                .Select(x => x.Field).Distinct().ToArray();
            if (invalidIdentity.Length > 0) return new("APERTURE_CATALOG_INVALID", 409, invalidIdentity);
            if (selections.Count > 53) return new("APERTURE_CATALOG_INVALID", 409, ["equipment"]);

            // Searching by code bypasses Config's cached group snapshot.
            var client = factory.CreateClient("config-operations-opening");
            var invalid = new List<string>();
            // An address fallback is only permitted when no WHS catalog has active entries.
            if (warehouseRequired && Text(data, "warehouseId").Length == 0)
            {
                foreach (var group in warehouseGroups)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"), $"api/config/catalog-items/select?catalogGroupSlug={group}"));
                    request.Headers.Authorization = bearer;
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!response.IsSuccessStatusCode) return new("CONFIG_UNAVAILABLE", 503, []);
                    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    var list = Unwrap(json.RootElement);
                    if (list.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
                    if (list.EnumerateArray().Any(item => item.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True))
                        return new("APERTURE_CATALOG_INVALID", 409, ["whsName"]);
                }
            }
            JsonElement? verifiedAgent = null;
            // Resolve the selected agent against Config before validating WHS ownership.
            foreach (var selection in selections.OrderBy(selection => selection.Field == "agentReference" ? 0 : 1))
            {
                var relative = $"api/config/catalog-items/select?catalogGroupSlug={Uri.EscapeDataString(selection.Group)}&search={Uri.EscapeDataString(selection.Code)}";
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"), relative));
                request.Headers.Authorization = bearer;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return new("CONFIG_UNAVAILABLE", 503, []);
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var list = Unwrap(json.RootElement);
                if (list.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
                var matched = list.EnumerateArray().FirstOrDefault(item => Matches(item, selection) &&
                    (!linkedWarehouseRequired || selection.Field != "whsName" ||
                     (verifiedAgent.HasValue && WarehouseAvailableToAgent(Text(item, "metadataJson"), Text(data, "agentId"), verifiedAgent.Value))));
                if (matched.ValueKind == JsonValueKind.Undefined)
                {
                    if (selection.Field is "pol" or "poe" or "pod" &&
                        await ReadGeographicCountryAsync(client, baseUrl, bearer, selection, ct) is not null) continue;
                    invalid.Add(selection.Field);
                }
                else if (selection.Field == "agentReference")
                    verifiedAgent = matched.Clone();
            }
            return invalid.Count == 0 ? new(null, 200, []) : new("APERTURE_CATALOG_INVALID", 409, invalid.Distinct().ToArray());
        }
        catch (HttpRequestException) { return new("CONFIG_UNAVAILABLE", 503, []); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new("CONFIG_TIMEOUT", 503, []); }
        catch (JsonException) { return new("CONFIG_INVALID_CONTRACT", 503, []); }
    }

    public static bool WarehouseBelongsToAgent(string? metadataJson, string? agentId)
    {
        if (!Guid.TryParse(agentId, out var selectedAgent) || selectedAgent == Guid.Empty ||
            string.IsNullOrWhiteSpace(metadataJson)) return false;
        try
        {
            using var metadata = JsonDocument.Parse(metadataJson);
            return Guid.TryParse(Text(metadata.RootElement, "agentId"), out var owner) && owner == selectedAgent;
        }
        catch (JsonException) { return false; }
    }

    // Existing Config warehouse rows already carry agentCode(s) and agentName(s).
    // Match explicit IDs first, then declared codes (names only when codes are absent).
    // Unknown owners must not be treated as unassigned. Never mutate Config here.
    public static bool WarehouseAvailableToAgent(string? metadataJson, string? agentId, JsonElement agent = default)
    {
        if (!Guid.TryParse(agentId, out var selectedAgent) || selectedAgent == Guid.Empty) return false;
        if (string.IsNullOrWhiteSpace(metadataJson)) return true;
        try
        {
            using var metadata = JsonDocument.Parse(metadataJson);
            var root = metadata.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("agentId", out var owner) && owner.ValueKind != JsonValueKind.Null)
            {
                if (owner.ValueKind != JsonValueKind.String) return false;
                var value = owner.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return Guid.TryParse(value, out var ownerId) && ownerId == selectedAgent;
            }
            var ownershipFields = new[] { "agentCode", "agentCodes", "agentName", "agentNames" };
            if (ownershipFields.Any(field => root.TryGetProperty(field, out var value) &&
                value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String) &&
                (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))))
                return false;

            var codes = Strings(root, "agentCode").Concat(Strings(root, "agentCodes")).ToArray();
            var names = Strings(root, "agentName").Concat(Strings(root, "agentNames")).ToArray();
            if (codes.Length == 0 && names.Length == 0) return true;
            if (!Guid.TryParse(Text(agent, "id"), out var actualAgent) || actualAgent != selectedAgent) return false;

            var agentAliases = new[] { "code", "label", "value", "slug" }
                .SelectMany(field => Strings(agent, field)).ToList();
            var rawAgentMetadata = Text(agent, "metadataJson");
            if (!string.IsNullOrWhiteSpace(rawAgentMetadata))
            {
                try
                {
                    using var agentMetadata = JsonDocument.Parse(rawAgentMetadata);
                    agentAliases.AddRange(ownershipFields.SelectMany(field => Strings(agentMetadata.RootElement, field)));
                }
                catch (JsonException) { /* Only verified catalog identity is used if optional metadata is malformed. */ }
            }
            return Aliases(codes.Length > 0 ? codes : names).Overlaps(Aliases(agentAliases));
        }
        catch (JsonException) { return false; }
    }

    private static IEnumerable<string> Strings(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out var value))
            return Array.Empty<string>();
        if (value.ValueKind == JsonValueKind.String)
            return string.IsNullOrWhiteSpace(value.GetString()) ? Array.Empty<string>() : new[] { value.GetString()!.Trim() };
        if (value.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        return value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()?.Trim() ?? "").Where(item => item.Length > 0).ToArray();
    }

    private static HashSet<string> Aliases(IEnumerable<string> values)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var decomposed = value.Normalize(NormalizationForm.FormD);
            var withoutMarks = new string(decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray());
            var key = Regex.Replace(withoutMarks.ToLowerInvariant(), "[^a-z0-9]+", " ").Trim();
            if (key.Length == 0) continue;
            result.Add(key);
            var alias = Regex.Replace(key, "^(agent|agente) ", "");
            if (alias.Length > 0) result.Add(alias);
        }
        return result;
    }

    private static JsonElement Unwrap(JsonElement root)
    {
        for (var i = 0; i < 4 && root.ValueKind == JsonValueKind.Object; i++)
        {
            if (root.TryGetProperty("data", out var data)) root = data;
            else if (root.TryGetProperty("value", out var value)) root = value;
            else if (root.TryGetProperty("result", out var result)) root = result;
            else if (root.TryGetProperty("items", out var items)) root = items;
            else break;
        }
        return root;
    }

    /// <summary>Check active reference identities through the same authenticated Config select contract used by opening.</summary>
    public async Task<Resolution> ValidateOriginReferenceAsync(string field, Guid id, string authorization, CancellationToken ct)
    {
        var groups = field switch
        {
            "whs" => new[] { "pricing-warehouses", "warehouses", "whs", "fca-warehouses" },
            "carrier" => new[] { "carriers" },
            "agent" => new[] { "agents" },
            "airConnectionAirport" => new[] { "pol" },
            "service" => new[] { "pricing-services" },
            "landEquipment" => new[] { "land-equipment-sizes" },
            "containerType" => new[] { "container-types" },
            "packageType" => new[] { "cargo-package-types" },
            _ => Array.Empty<string>()
        };
        if ((groups.Length == 0 && field != "airlineId") || id == Guid.Empty) return new("OPERATIONS_ORIGIN_CATALOG_INVALID", 400, [field]);
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new("CONFIG_NOT_CONFIGURED", 503, []);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new("AUTHORIZATION_REQUIRED", 401, []);
        try
        {
            var client = factory.CreateClient("config-operations-opening");
            if (field == "airlineId")
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
                    $"api/config/srm/operations-airlines?supplierId={id:D}"));
                request.Headers.Authorization = bearer;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                    return new("OPERATIONS_SRM_AIRLINES_UNAVAILABLE", (int)response.StatusCode is 401 or 403 ? (int)response.StatusCode : 503, [field]);
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (json.RootElement.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
                foreach (var supplier in json.RootElement.EnumerateArray())
                    if (Guid.TryParse(Text(supplier, "supplierId"), out var supplierId) && supplierId == id &&
                        Text(supplier, "supplierName") is { Length: > 0 } name)
                        return new(null, 200, [], name);
                return new("OPERATIONS_ORIGIN_CATALOG_INVALID", 400, [field]);
            }
            foreach (var group in groups)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
                    $"api/config/catalog-items/select?catalogGroupSlug={Uri.EscapeDataString(group)}"));
                request.Headers.Authorization = bearer;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return new("CONFIG_UNAVAILABLE", 503, []);
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                var list = Unwrap(json.RootElement);
                if (list.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
                var selected = list.EnumerateArray().FirstOrDefault(item => Guid.TryParse(Text(item, "id"), out var actualId) &&
                    actualId == id && item.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True &&
                    Text(item, "value").Length > 0);
                if (selected.ValueKind != JsonValueKind.Undefined)
                {
                    // Re-query by canonical code to bypass cached select snapshots.
                    var code = Text(selected, "code");
                    if (code.Length == 0) return new("CONFIG_INVALID_CONTRACT", 503, []);
                    using var freshRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
                        $"api/config/catalog-items/select?catalogGroupSlug={Uri.EscapeDataString(group)}&search={Uri.EscapeDataString(code)}"));
                    freshRequest.Headers.Authorization = bearer;
                    using var freshResponse = await client.SendAsync(freshRequest, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!freshResponse.IsSuccessStatusCode) return new("CONFIG_UNAVAILABLE", 503, []);
                    using var freshJson = await JsonDocument.ParseAsync(await freshResponse.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                    var fresh = Unwrap(freshJson.RootElement);
                    if (fresh.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, []);
                    var verified = fresh.EnumerateArray().FirstOrDefault(item => Guid.TryParse(Text(item, "id"), out var actualId) &&
                        actualId == id && item.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.True &&
                        Text(item, "value").Length > 0);
                    if (verified.ValueKind != JsonValueKind.Undefined && (field != "airConnectionAirport" || Matches(verified, new Selection("pol", field, id.ToString("D"), Text(verified, "code"), Text(verified, "value"), "APT"))))
                        return new(null, 200, [], Text(verified, field == "packageType" ? "label" : "value"), Text(verified, "code"));
                }
            }
            return new("OPERATIONS_ORIGIN_CATALOG_INVALID", 400, [field]);
        }
        catch (HttpRequestException) { return new("CONFIG_UNAVAILABLE", 503, []); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new("CONFIG_TIMEOUT", 503, []); }
        catch (JsonException) { return new("CONFIG_INVALID_CONTRACT", 503, []); }
    }

    public async Task<Resolution> ApplyOpeningAirlineAsync(System.Text.Json.Nodes.JsonObject opening,
        string transport, string authorization, CancellationToken ct)
    {
        if (opening["airlineId"] is null)
        {
            if (transport == "AIR") opening["airline"] = null;
            return new(null, 200, []);
        }
        if (transport != "AIR" || !Guid.TryParse(opening["airlineId"]?.ToString(), out var id) || id == Guid.Empty)
            return new("OPERATIONS_ORIGIN_AIRLINE_INVALID", 400, ["airlineId"]);
        var result = await ValidateOriginReferenceAsync("airlineId", id, authorization, ct);
        if (result.ErrorCode is null)
        {
            opening["airlineId"] = id.ToString("D");
            opening["airline"] = result.Label;
        }
        return result;
    }

    private static async Task<string?> ReadGeographicCountryAsync(HttpClient client, Uri baseUrl,
        AuthenticationHeaderValue bearer, Selection selection, CancellationToken ct)
    {
        if (!Guid.TryParse(selection.Id, out var id)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUrl.AbsoluteUri.TrimEnd('/') + "/"),
            "api/config/operations/route-locations/resolve"));
        request.Headers.Authorization = bearer;
        request.Content = System.Net.Http.Json.JsonContent.Create(new { ids = new[] { id } });
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return null;
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (document.RootElement is not { ValueKind: JsonValueKind.Array } rows || rows.GetArrayLength() != 1) return null;
        var row = rows[0];
        return Guid.TryParse(Text(row, "id"), out var verified) && verified == id &&
            string.Equals(Text(row, "geographicCode"), selection.Code, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Text(row, "label"), selection.Label, StringComparison.OrdinalIgnoreCase) &&
            Text(row, "terminalType") == selection.Terminal
            ? OperationsOriginRouting.Country(Text(row, "countryCode"), null) : null;
    }

    public sealed record OriginRouteSelection(Guid Id, string Code, string Label);
    public sealed record OriginRouteResolution(string? ErrorCode, int StatusCode, string? CountryCode);
    public async Task<OriginRouteResolution> ValidateOriginRouteAsync(string field, OriginRouteSelection selection,
        string transport, string authorization, CancellationToken ct)
    {
        if (field is not ("pol" or "poe" or "pod") || selection.Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(selection.Code) || selection.Code.Length > 200 ||
            string.IsNullOrWhiteSpace(selection.Label) || selection.Label.Length > 250)
            return new("OPERATIONS_ORIGIN_ROUTE_INVALID", 400, null);
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new("CONFIG_NOT_CONFIGURED", 503, null);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new("AUTHORIZATION_REQUIRED", 401, null);
        var requested = new Selection(field, field, selection.Id.ToString("D"), selection.Code.Trim(), selection.Label.Trim(), field == "pod" ? "SD" : transport);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
                $"api/config/catalog-items/select?catalogGroupSlug={field}&search={Uri.EscapeDataString(selection.Code.Trim())}"));
            request.Headers.Authorization = bearer;
            var client = factory.CreateClient("config-operations-opening");
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new("CONFIG_UNAVAILABLE", 503, null);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var list = Unwrap(json.RootElement);
            if (list.ValueKind != JsonValueKind.Array) return new("CONFIG_INVALID_CONTRACT", 503, null);
            var item = list.EnumerateArray().FirstOrDefault(row => Matches(row, requested));
            if (item.ValueKind == JsonValueKind.Undefined)
                return await ReadGeographicCountryAsync(client, baseUrl, bearer, requested, ct) is { } country
                    ? new(null, 200, country) : new("OPERATIONS_ORIGIN_ROUTE_INVALID", 400, null);
            var raw = Text(item, "metadataJson");
            using var metadata = JsonDocument.Parse(raw.Length > 0 ? raw : "{}");
            return new(null, 200, OperationsOriginRouting.Country(Text(metadata.RootElement, "countryCode"), selection.Label));
        }
        catch (HttpRequestException) { return new("CONFIG_UNAVAILABLE", 503, null); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new("CONFIG_TIMEOUT", 503, null); }
        catch (JsonException) { return new("CONFIG_INVALID_CONTRACT", 503, null); }
    }

    private static bool Matches(JsonElement item, Selection selection)
    {
        if (!Guid.TryParse(Text(item, "id"), out var itemId) || !Guid.TryParse(selection.Id, out var selectedId) || itemId != selectedId ||
            !item.TryGetProperty("isActive", out var active) || active.ValueKind != JsonValueKind.True ||
            !string.Equals(Text(item, "code"), selection.Code, StringComparison.OrdinalIgnoreCase))
            return false;
        var label = new[] { Text(item, "value"), Text(item, "label"), Text(item, "code") }.FirstOrDefault(x => x.Length > 0);
        if (!string.Equals(label, selection.Label, StringComparison.OrdinalIgnoreCase)) return false;
        if (selection.Terminal is null) return true;
        var fallback = selection.Group == "pod" ? "SD" : "CY";
        var configured = "";
        try
        {
            var raw = Text(item, "metadataJson");
            using var metadata = JsonDocument.Parse(raw.Length > 0 ? raw : "{}");
            configured = Text(metadata.RootElement, "terminalType").ToUpperInvariant();
        }
        catch (JsonException) { /* Same fallback as Pricing catalog selector. */ }
        if (configured is not ("CY" or "SD" or "APT"))
        {
            var parts = Text(item, "code").ToUpperInvariant().Split('_');
            configured = new[] { "CY", "SD", "APT" }.FirstOrDefault(part => parts.Contains(part)) ?? fallback;
        }
        return configured == selection.Terminal;
    }
}
