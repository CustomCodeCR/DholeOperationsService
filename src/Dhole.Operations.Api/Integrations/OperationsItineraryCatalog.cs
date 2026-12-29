using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Infrastructure;

namespace Dhole.Operations.Api.Integrations;

public sealed class OperationsItineraryCatalog(IHttpClientFactory factory, IConfiguration configuration, OperationsIncotermCatalog? incoterms = null,
    ILogger<OperationsItineraryCatalog>? logger = null)
{
    internal Task<IReadOnlyDictionary<string, string>> ResolveIncotermsAsync(CancellationToken ct, string?[] documents) =>
        incoterms?.ResolveRoutingAsync(ct, documents) ??
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    private sealed record LocationError(string? Role, string Reason);
    private sealed record LocationConflict(LocationError[]? Errors);

    public sealed record ProfileSelection(string CountryCode, string Kind);
    public sealed record DestinationProfile(string CountryCode, string Kind, string State, Guid? ProfileId, int? Version, string[] Fields);

    public async Task<IReadOnlyDictionary<ProfileSelection, DestinationProfile>?> ResolveProfilesAsync(
        ProfileSelection[] selections, string authorization, CancellationToken ct)
    {
        if (selections.Length == 0) return new Dictionary<ProfileSelection, DestinationProfile>();
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment) ||
            !AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(bearer.Parameter)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"),
            "api/config/operations/destination-profiles/resolve"));
        request.Headers.Authorization = bearer;
        request.Content = JsonContent.Create(new { selections });
        try
        {
            using var response = await factory.CreateClient("config-operations-opening").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            var rows = await response.Content.ReadFromJsonAsync<DestinationProfile[]>(cancellationToken: ct);
            if (rows is null || rows.Length != selections.Length || rows.Any(r => r is null ||
                !selections.Contains(new(r.CountryCode, r.Kind)) || r.Fields is null || r.Fields.Length > 50 ||
                (r.State == "APPROVED_METADATA"
                    ? r.ProfileId is null || r.ProfileId == Guid.Empty || r.Version is null or < 1
                    : r.State is not ("PENDING_APPROVAL" or "CONFIGURATION_CONFLICT") || r.ProfileId is not null ||
                      r.Version is not null || r.Fields.Length != 0)) ||
                rows.Select(r => new ProfileSelection(r.CountryCode, r.Kind)).Distinct().Count() != selections.Length) return null;
            return rows.ToDictionary(r => new ProfileSelection(r.CountryCode, r.Kind));
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveAsync(
        Guid[] ids, string authorization, CancellationToken ct, OperationsItineraryPolicy.RouteAnchor[]? anchors = null, bool opening = false)
    {
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"], UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
            return Failure("LOCATION_CATALOG_CONFIGURATION_INVALID");
        if (!AuthenticationHeaderValue.TryParse(authorization, out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(bearer.Parameter)) return Failure("LOCATION_CATALOG_ACCESS_DENIED");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"),
            "api/config/operations/route-locations/resolve"));
        request.Headers.Authorization = bearer;
        request.Content = JsonContent.Create(new { ids,
            anchors = anchors?.Select(a => a with { Role = a.Role.ToLowerInvariant() }) });
        try
        {
            using var response = await factory.CreateClient("config-operations-opening").SendAsync(request, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
                throw new OperationsRouteLocationException("LOCATION_CATALOG_ACCESS_DENIED");
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                var conflict = await response.Content.ReadFromJsonAsync<LocationConflict>(cancellationToken: ct);
                var error = conflict?.Errors?.FirstOrDefault(e => e.Reason is "LOCATION_NOT_FOUND" or
                    "LOCATION_AMBIGUOUS" or "LOCATION_REFERENCE_INVALID" or "LOCATION_CATALOG_UNAVAILABLE");
                var role = error?.Role?.ToUpperInvariant();
                throw new OperationsRouteLocationException((error?.Reason ?? "LOCATION_REFERENCE_INVALID") +
                    (role is "POL" or "POE" or "POD" ? ":" + role : ""));
            }
            if (!response.IsSuccessStatusCode)
            {
                logger?.LogWarning("Config route-locations/resolve returned HTTP {StatusCode}.", (int)response.StatusCode);
                return Failure(response.StatusCode == System.Net.HttpStatusCode.BadRequest
                    ? "LOCATION_REFERENCE_INVALID" : "LOCATION_CATALOG_UNAVAILABLE");
            }
            var rows = await response.Content.ReadFromJsonAsync<OperationsItineraryPolicy.Location[]>(cancellationToken: ct);
            if (rows is null || rows.Length != ids.Length || rows.Any(r => r is null ||
                !ids.Contains(r.Id) || !OperationsItineraryPolicy.Country(r.CountryCode) ||
                string.IsNullOrWhiteSpace(r.Label) || r.Label.Length > 250 ||
                r.TerminalType is not ("CY" or "APT" or "SD") || r.CanonicalId == Guid.Empty ||
                r.CanonicalId.HasValue && !(anchors ?? []).Any(a => a.Id == r.Id)) || rows.Select(r => r.Id).Distinct().Count() != ids.Length) return Failure("LOCATION_CATALOG_INVALID_RESPONSE");
            return rows.ToDictionary(r => r.Id);
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        { return Failure("LOCATION_CATALOG_COMMUNICATION_FAILED", ex); }
        catch (JsonException ex) { return Failure("LOCATION_CATALOG_INVALID_RESPONSE", ex); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        { return Failure("LOCATION_CATALOG_TIMEOUT", ex); }

        IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>? Failure(string reason, Exception? exception = null)
        {
            logger?.LogWarning(exception, "Config route-locations/resolve failed: {Reason}.", reason);
            if (opening) throw new OperationsRouteLocationException(reason);
            return null;
        }
    }
}
