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

    // Only username-only historical records use the caller's existing directory permission.
    public async Task<Dictionary<string, string>> ReadDocumentUsernamesAsync(IEnumerable<string?> historicNames,
        string authorization, CancellationToken ct)
    {
        var pending = historicNames.Select(name => name?.Trim())
            .OfType<string>().Where(name => name.Length is > 0 and <= 80 && !name.Any(char.IsWhiteSpace))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (pending.Count == 0 ||
            !System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !bearer.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(configuration["Auth:OperationsPool:BaseAddress"], UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)) return result;
        const int size = 100;
        try
        {
            var client = clients.CreateClient("auth-operations-users");
            for (var page = 1; pending.Count > 0; page++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(uri,
                    $"/api/auth/users/operations-directory?page={page}&pageSize={size}"));
                req.Headers.Authorization = bearer;
                using var response = await client.SendAsync(req, ct);
                if (!response.IsSuccessStatusCode) break;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray())
                    if (item.GetProperty("userName").GetString() is { } username &&
                        pending.Remove(username) && item.GetProperty("displayName").GetString() is { Length: > 0 and <= 255 } name)
                        result[username] = name;
                if (page * size >= doc.RootElement.GetProperty("total").GetInt32()) break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException) { }
        return result;
    }
}
