using System.Net.Http.Headers;
using System.Text.Json;

namespace Dhole.Operations.Api.Integrations;

/// <summary>Resolve only responsible users of already authorized cases. A failed Auth
/// lookup must not prevent reading a case or disclose unrelated user information.</summary>
public sealed class OperationsAssignedUserLabels(IHttpClientFactory clients, IConfiguration configuration)
{
    public async Task<Dictionary<Guid, string>> ReadAsync(IEnumerable<Guid> authorizedIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, string>();
        var address = configuration["Auth:OperationsPool:BaseAddress"];
        var key = configuration["Auth:OperationsPool:InternalServiceKey"];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(key)) return result;
        foreach (var batch in authorizedIds.Where(x => x != Guid.Empty).Distinct().Chunk(8))
        {
            var names = await Task.WhenAll(batch.Select(async userId =>
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(uri.ToString().TrimEnd('/') + "/"),
                        $"api/internal/auth/operations-users/{userId:D}/eligibility"));
                    req.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", key);
                    using var response = await clients.CreateClient("auth-operations-users")
                        .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    if (!response.IsSuccessStatusCode) return (userId, (string?)null);
                    using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                    return (userId, doc.RootElement.TryGetProperty("displayName", out var name) &&
                        name.ValueKind == JsonValueKind.String ? name.GetString() : null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (HttpRequestException) { return (userId, (string?)null); }
                catch (OperationCanceledException) { return (userId, (string?)null); }
                catch (JsonException) { return (userId, (string?)null); }
            }));
            foreach (var (id, name) in names)
                if (!string.IsNullOrWhiteSpace(name)) result[id] = name;
        }
        return result;
    }
    // The caller supplies only actor IDs already visible in an authorized case.
    // Historical/deactivated identities are resolved through the trusted internal service contract.
    public async Task<Dictionary<Guid, string>> ReadDocumentActorsAsync(IEnumerable<Guid> authorizedIds, CancellationToken ct, bool useEligibilityFallback = true)
    {
        var ids = authorizedIds.Where(x => x != Guid.Empty).Distinct().ToArray();
        var result = new Dictionary<Guid, string>();
        var address = configuration["Auth:OperationsPool:BaseAddress"];
        var key = configuration["Auth:OperationsPool:InternalServiceKey"];
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || string.IsNullOrWhiteSpace(key)) return result;
        foreach (var batch in ids.Chunk(100))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(uri.ToString().TrimEnd('/') + "/"),
                    $"api/internal/auth/operations-audit-actors?ids={string.Join(',', batch)}"));
                req.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", key);
                using var response = await clients.CreateClient("auth-operations-users").SendAsync(req, ct);
                if (!response.IsSuccessStatusCode) continue;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;
                foreach (var item in items.EnumerateArray())
                    if (item.TryGetProperty("id", out var rawId) && rawId.TryGetGuid(out var id) && batch.Contains(id) &&
                        item.TryGetProperty("displayName", out var value) && value.ValueKind == JsonValueKind.String &&
                        value.GetString() is { Length: > 0 and <= 255 } name)
                        result[id] = name;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { }
        }
        if (useEligibilityFallback)
            foreach (var pair in await ReadAsync(ids.Where(id => !result.ContainsKey(id)), ct)) result[pair.Key] = pair.Value;
        return result;
    }
    public async Task<Dictionary<string, string>> ReadHistoricalDocumentUsernamesAsync(
        IEnumerable<string?> historicalNames, HttpContext http, CancellationToken ct)
    {
        var unresolved = historicalNames.OfType<string>().Select(x => x.Trim())
            .Where(x => x.Length is > 0 and <= 80 && !x.Any(char.IsWhiteSpace))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (unresolved.Count == 0 ||
            !Uri.TryCreate(configuration["Auth:ApiBaseUrl"], UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)) return result;

        // Only consult the existing permission-filtered directory and exact usernames.
        try
        {
            const int pageSize = 100;
            for (var page = 1; unresolved.Count > 0; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"),
                    $"api/auth/users/operations-directory?page={page}&pageSize={pageSize}"));
                request.Headers.Authorization = bearer;
                using var response = await clients.CreateClient("auth-operations-users").SendAsync(request, ct);
                if (!response.IsSuccessStatusCode) break;
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var items = json.RootElement.GetProperty("items");
                foreach (var item in items.EnumerateArray())
                    if (item.GetProperty("userName").GetString() is { } username &&
                        item.GetProperty("displayName").GetString() is { Length: > 0 and <= 255 } displayName &&
                        unresolved.Remove(username)) result[username] = displayName;
                if (items.GetArrayLength() < pageSize || (long)page * pageSize >= json.RootElement.GetProperty("total").GetInt32()) break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        return result;
    }
}
