using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dhole.Operations.Api.Integrations;

/// <summary>CRM owns account/executive identity. Never trust a creator-provided sales executive.</summary>
public sealed class OperationsCrmAccountResolver(IHttpClientFactory factory, IConfiguration configuration)
{
    public sealed record Resolution(Guid? ExecutiveUserId, string? ErrorCode, int StatusCode);

    public async Task<Resolution> ResolveAsync(Guid accountId, string authorization, CancellationToken ct)
    {
        var configured = configuration["Crm:ApiBaseUrl"];
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new(null, "CRM_NOT_CONFIGURED", 503);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new(null, "AUTHORIZATION_REQUIRED", 401);

        var url = new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
            $"api/crm/operations/accounts/{accountId:D}");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = bearer;
        try
        {
            using var response = await factory.CreateClient("crm-operations-contacts")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.Forbidden) return new(null, "CRM_ACCESS_DENIED", 403);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new(null, "CRM_ACCESS_DENIED", 401);
            if (response.StatusCode == HttpStatusCode.NotFound) return new(null, "CRM_ACCOUNT_NOT_FOUND", 404);
            if (!response.IsSuccessStatusCode) return new(null, "CRM_UNAVAILABLE", 503);

            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),
                cancellationToken: ct);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(null, "CRM_INVALID_CONTRACT", 503);
            Guid executiveId = Guid.Empty;
            foreach (var property in root.EnumerateObject())
                if (string.Equals(property.Name, "executiveUserId", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String)
                    Guid.TryParse(property.Value.GetString(), out executiveId);
            // No fallback to creator or fictitious staff, even for an institutional account.
            if (executiveId == Guid.Empty) return new(null, "CRM_EXECUTIVE_UNASSIGNED", 409);
            return new(executiveId, null, 200);
        }
        catch (HttpRequestException) { return new(null, "CRM_UNAVAILABLE", 503); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(null, "CRM_TIMEOUT", 503);
        }
        catch (JsonException) { return new(null, "CRM_INVALID_CONTRACT", 503); }
    }
    public sealed record CustomerIdentity(Guid AccountId, string AccountName, Guid ExecutiveUserId,
        string ExecutiveName, Guid? DivisionId, string? DivisionName, Guid? ContactId, string? ContactName);
    public sealed record CustomerResolution(CustomerIdentity? Identity, string? ErrorCode, int StatusCode);

    // Unlike opening drafts, reassignment never trusts submitted names or permits
    // a contact to bypass CRM validation when the new division is null.
    public async Task<CustomerResolution> ResolveCustomerChangeAsync(Guid accountId, Guid? divisionId,
        Guid? contactId, string authorization, CancellationToken ct)
    {
        if (accountId == Guid.Empty || divisionId == Guid.Empty || contactId == Guid.Empty)
            return new(null, "CRM_CUSTOMER_SELECTION_INVALID", 400);
        if (!Uri.TryCreate(configuration["Crm:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new(null, "CRM_NOT_CONFIGURED", 503);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new(null, "AUTHORIZATION_REQUIRED", 401);

        var root = new Uri(baseUrl.ToString().TrimEnd('/') + "/");
        var path = $"api/crm/operations/accounts/{accountId:D}";
        var client = factory.CreateClient("crm-operations-contacts");
        async Task<HttpResponseMessage> GetAsync(string relative)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, relative));
            request.Headers.Authorization = bearer;
            return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        static CustomerResolution Failed(HttpStatusCode status, string notFound) => status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => new(null, "CRM_ACCESS_DENIED", (int)status),
            HttpStatusCode.NotFound => new(null, notFound, 400),
            _ => new(null, "CRM_UNAVAILABLE", 503)
        };
        static Guid? Id(JsonElement row, string key) => row.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var parsed) ? parsed : null;
        static string? Name(JsonElement row, string key) => row.TryGetProperty(key, out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        try
        {
            using var accountResponse = await GetAsync(path);
            if (!accountResponse.IsSuccessStatusCode)
                return Failed(accountResponse.StatusCode, "CRM_ACCOUNT_NOT_FOUND");
            using var accountDocument = await JsonDocument.ParseAsync(
                await accountResponse.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var account = accountDocument.RootElement;
            var executiveId = Id(account, "executiveUserId");
            var executiveName = Name(account, "executiveName");
            var accountName = Name(account, "displayName");
            if (Id(account, "id") != accountId || string.IsNullOrWhiteSpace(accountName))
                return new(null, "CRM_INVALID_CONTRACT", 503);
            if (executiveId is null || executiveId == Guid.Empty || string.IsNullOrWhiteSpace(executiveName))
                return new(null, "CRM_EXECUTIVE_UNASSIGNED", 409);
            if (!account.TryGetProperty("divisions", out var divisions) || divisions.ValueKind != JsonValueKind.Array)
                return new(null, "CRM_INVALID_CONTRACT", 503);
            string? divisionName = null;
            if (divisionId.HasValue)
            {
                foreach (var row in divisions.EnumerateArray())
                    if (Id(row, "id") == divisionId) divisionName = Name(row, "name");
                if (string.IsNullOrWhiteSpace(divisionName))
                    return new(null, "CRM_DIVISION_NOT_IN_ACCOUNT", 400);
            }
            string? contactName = null;
            if (contactId.HasValue)
            {
                var query = divisionId.HasValue ? $"?divisionId={divisionId:D}&includeDirectory=true" : "?includeDirectory=true";
                using var contactsResponse = await GetAsync(path + "/contacts" + query);
                if (!contactsResponse.IsSuccessStatusCode)
                    return Failed(contactsResponse.StatusCode, "CRM_DIVISION_NOT_IN_ACCOUNT");
                using var contactDocument = await JsonDocument.ParseAsync(
                    await contactsResponse.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                if (!contactDocument.RootElement.TryGetProperty("contacts", out var contacts) ||
                    contacts.ValueKind != JsonValueKind.Array)
                    return new(null, "CRM_INVALID_CONTRACT", 503);
                foreach (var row in contacts.EnumerateArray())
                    if (Id(row, "id") == contactId && Id(row, "accountId") == accountId)
                        contactName = Name(row, "name");
                if (string.IsNullOrWhiteSpace(contactName))
                    return new(null, "CRM_CONTACT_NOT_IN_ACCOUNT_OR_DIVISION", 400);
            }
            return new(new(accountId, accountName, executiveId.Value, executiveName,
                divisionId, divisionName, contactId, contactName), null, 200);
        }
        catch (HttpRequestException) { return new(null, "CRM_UNAVAILABLE", 503); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new(null, "CRM_TIMEOUT", 503); }
        catch (JsonException) { return new(null, "CRM_INVALID_CONTRACT", 503); }
        catch (InvalidOperationException) { return new(null, "CRM_INVALID_CONTRACT", 503); }
    }

    public sealed record DivisionResolution(string? ErrorCode, int StatusCode);

    // The role-filtered CRM endpoint must explicitly attest its role; an older
    // CRM version that ignores the query parameter must never authorize writes.
    public async Task<DivisionResolution> ValidateOriginPartiesAsync(string role, Guid[] ids, string authorization, CancellationToken ct)
    {
        if (ids.Length == 0) return new(null, 200);
        if (role is not ("shipper" or "consignee" or "notify") || ids.Length > 25) return new("CRM_ORIGIN_PARTY_INVALID", 400);
        if (!Uri.TryCreate(configuration["Crm:ApiBaseUrl"], UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUrl.UserInfo))
            return new("CRM_NOT_CONFIGURED", 503);
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
            return new("AUTHORIZATION_REQUIRED", 401);
        var selected = Uri.EscapeDataString(string.Join(",", ids.Select(id => id.ToString("D"))));
        var relative = $"api/crm/pricing-client-options?mode=operations&originPartyRole={role}&selectedPartyIds={selected}&pageSize=25";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"), relative));
        request.Headers.Authorization = bearer;
        try
        {
            using var response = await factory.CreateClient("crm-operations-contacts")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                return new("CRM_ACCESS_DENIED", (int)response.StatusCode);
            if (!response.IsSuccessStatusCode) return new("CRM_UNAVAILABLE", 503);
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("originPartyRole", out var verifiedRole) ||
                verifiedRole.ValueKind != JsonValueKind.String || verifiedRole.GetString() != role ||
                !root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return new("CRM_ORIGIN_ROLE_CONTRACT_UNAVAILABLE", 503);
            var verified = new HashSet<Guid>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("kind", out var kind) ||
                    kind.ValueKind != JsonValueKind.String || kind.GetString() != "account" ||
                    !item.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.String ||
                    !key.TryGetGuid(out var id) || !verified.Add(id))
                    return new("CRM_ORIGIN_ROLE_CONTRACT_UNAVAILABLE", 503);
            }
            return verified.SetEquals(ids) ? new(null, 200) : new("CRM_ORIGIN_PARTY_ROLE_INVALID", 400);
        }
        catch (HttpRequestException) { return new("CRM_UNAVAILABLE", 503); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new("CRM_TIMEOUT", 503); }
        catch (JsonException) { return new("CRM_INVALID_CONTRACT", 503); }
    }


    // Opening uses the same canonical party IDs and role validation as Origin.
    public async Task<DivisionResolution> ValidateOpeningParticipantsAsync(JsonObject submitted, JsonObject target,
        JsonObject? previous, string authorization, CancellationToken ct)
    {
        foreach (var (key, role) in new[] { ("shippers", "shipper"), ("consignee", "consignee"), ("notify", "notify") })
        {
            if (!submitted.TryGetPropertyValue(key, out var node)) continue;
            if (previous is not null && JsonNode.DeepEquals(previous[key], node)) continue;
            var ids = new List<Guid>();
            if (key == "shippers")
            {
                if (node is not JsonArray array || array.Count > 25) return new("CRM_ORIGIN_PARTY_INVALID", 400);
                foreach (var item in array)
                {
                    if (item is not JsonValue val || !val.TryGetValue<string>(out var raw) || !Guid.TryParse(raw, out var id) || id == Guid.Empty)
                        return new("CRM_ORIGIN_PARTY_INVALID", 400);
                    ids.Add(id);
                }
                if (ids.Distinct().Count() != ids.Count) return new("CRM_ORIGIN_PARTY_INVALID", 400);
            }
            else if (node is not null)
            {
                if (node is not JsonValue val || !val.TryGetValue<string>(out var raw)) return new("CRM_ORIGIN_PARTY_INVALID", 400);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (!Guid.TryParse(raw, out var id) || id == Guid.Empty) return new("CRM_ORIGIN_PARTY_INVALID", 400);
                    ids.Add(id);
                }
            }
            var resolution = await ValidateOriginPartiesAsync(role, ids.ToArray(), authorization, ct);
            if (resolution.ErrorCode is not null) return resolution;
            target[key] = key == "shippers" ? new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id.ToString("D"))).ToArray()) :
                ids.Count > 0 ? JsonValue.Create(ids[0].ToString("D")) : null;
        }
        return new(null, 200);
    }

    // Only existing case callers may supply a trusted actor; creation uses the user's scoped CRM token.
    public async Task<DivisionResolution> ValidateDivisionAsync(Guid accountId, JsonObject data,
        string authorization, Guid? trustedActor, CancellationToken ct)
    {
        if (data["crmDivisionId"] is null ||
            (data["crmDivisionId"] is JsonValue empty && empty.TryGetValue<string>(out var raw) && string.IsNullOrWhiteSpace(raw)))
        {
            data.Remove("crmDivisionName");
            return new(null, 200);
        }
        if (data["crmDivisionId"] is not JsonValue value || !value.TryGetValue<string>(out var id) ||
            !Guid.TryParse(id, out var division) || division == Guid.Empty)
            return new("CRM_DIVISION_INVALID", 400);
        var configured = configuration["Crm:ApiBaseUrl"];
        if (!Uri.TryCreate(configured, UriKind.Absolute, out var baseUrl) ||
            (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(baseUrl.UserInfo)) return new("CRM_NOT_CONFIGURED", 503);
        var path = trustedActor.HasValue ? "api/internal/crm/operations/accounts/" : "api/crm/operations/accounts/";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
            $"{path}{accountId:D}/contacts?divisionId={division:D}&includeDirectory=true"));
        if (trustedActor.HasValue)
        {
            var key = configuration["Crm:OperationsAcceptance:InternalServiceKey"];
            if (string.IsNullOrWhiteSpace(key)) return new("CRM_NOT_CONFIGURED", 503);
            request.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", key);
            request.Headers.TryAddWithoutValidation("X-Dhole-Operations-Actor", trustedActor.Value.ToString("D"));
        }
        else
        {
            if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
                !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
                return new("AUTHORIZATION_REQUIRED", 401);
            request.Headers.Authorization = bearer;
        }
        try
        {
            using var response = await factory.CreateClient("crm-operations-contacts")
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return new("CRM_DIVISION_NOT_IN_ACCOUNT", 400);
            if (response.StatusCode == HttpStatusCode.Forbidden) return new("CRM_ACCESS_DENIED", 403);
            if (response.StatusCode == HttpStatusCode.Unauthorized) return new("CRM_ACCESS_DENIED", 401);
            if (!response.IsSuccessStatusCode) return new("CRM_UNAVAILABLE", 503);
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("divisions", out var divisions) ||
                divisions.ValueKind != JsonValueKind.Array || !root.TryGetProperty("contacts", out var contacts) ||
                contacts.ValueKind != JsonValueKind.Array) return new("CRM_INVALID_CONTRACT", 503);
            string? divisionName = null;
            foreach (var row in divisions.EnumerateArray())
                if (row.TryGetProperty("id", out var candidate) && candidate.ValueKind == JsonValueKind.String &&
                    candidate.TryGetGuid(out var parsed) && parsed == division &&
                    row.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                    divisionName = name.GetString();
            if (string.IsNullOrWhiteSpace(divisionName)) return new("CRM_DIVISION_NOT_IN_ACCOUNT", 400);
            var allowed = new HashSet<Guid>();
            foreach (var row in contacts.EnumerateArray())
                if (row.TryGetProperty("id", out var contact) && contact.ValueKind == JsonValueKind.String &&
                    contact.TryGetGuid(out var parsed)) allowed.Add(parsed);
            if (data["contactIds"] is not null)
            {
                if (data["contactIds"] is not JsonArray selected) return new("CRM_CONTACTS_INVALID", 400);
                foreach (var item in selected)
                    if (item is not JsonValue contact || !contact.TryGetValue<string>(out var selectedId) ||
                        !Guid.TryParse(selectedId, out var parsed) || !allowed.Contains(parsed))
                        return new("CRM_CONTACT_NOT_IN_DIVISION", 400);
            }
            data["crmDivisionId"] = division.ToString("D");
            data["crmDivisionName"] = divisionName;
            return new(null, 200);
        }
        catch (HttpRequestException) { return new("CRM_UNAVAILABLE", 503); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return new("CRM_TIMEOUT", 503); }
        catch (JsonException) { return new("CRM_INVALID_CONTRACT", 503); }
        catch (InvalidOperationException) { return new("CRM_INVALID_CONTRACT", 503); }
    }
}
