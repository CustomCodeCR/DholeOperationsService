using System.Text.Json;
using Dhole.Config.Contracts.Grpc;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.Infrastructure;

/// <summary>Do not derive a country from a city or a business code. Config owns location metadata.</summary>
public sealed class OperationsRouteCountryResolver : IOperationsRouteCountryResolver, IDisposable
{
    private readonly GrpcChannel? channel;
    private readonly OperationsIncotermCatalog? incoterms;

    public OperationsRouteCountryResolver(IConfiguration configuration, OperationsIncotermCatalog? incoterms = null)
    {
        this.incoterms = incoterms;
        var address = configuration["Grpc:Clients:Config:Address"];
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme is ("http" or "https") && string.IsNullOrEmpty(uri.UserInfo))
            channel = GrpcChannel.ForAddress(uri);
    }

    public Task<IReadOnlyDictionary<string, string>> ResolveRoutingIncotermsAsync(CancellationToken ct, string?[] documents) =>
        incoterms?.ResolveRoutingAsync(ct, documents) ??
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public async Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct)
    {
        if (channel is null || locationId == Guid.Empty || role is not ("pol" or "poe" or "pod"))
            return null;

        var client = new ConfigCatalogGrpc.ConfigCatalogGrpcClient(channel);
        var response = await client.GetCatalogItemByIdAsync(
            new GetCatalogItemByIdGrpcRequest { CatalogItemId = locationId.ToString("D") },
            deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct);
        var item = response.Item;
        if (!response.Found)
        {
            try
            {
                var global = await ResolveRoutingLocationsAsync([locationId], [], ct);
                return global?.GetValueOrDefault(locationId)?.CountryCode;
            }
            catch (OperationsRouteLocationException) { return null; }
        }
        if (item is null || !item.IsActive ||
            !Guid.TryParse(item.Id, out var actualId) || actualId != locationId ||
            !IsRoleGroup(role, item.CatalogGroupSlug)) return null;

        return ReadVerifiedCountry(item.MetadataJson);
    }

    public async Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveLocationsAsync(Guid[] ids, CancellationToken ct)
    {
        if (channel is null || ids.Length is < 1 or > 41 || ids.Contains(Guid.Empty)) return null;
        var client = new ConfigCatalogGrpc.ConfigCatalogGrpcClient(channel);
        try
        {
            var locations = await Task.WhenAll(ids.Select(async id =>
            {
                var response = await client.GetCatalogItemByIdAsync(
                    new GetCatalogItemByIdGrpcRequest { CatalogItemId = id.ToString("D") },
                    deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct);
                var item = response.Item;
                if (!response.Found || item is null || !item.IsActive || !Guid.TryParse(item.Id, out var actual) || actual != id ||
                    !new[] { "pol", "poe", "pod" }.Any(role => IsRoleGroup(role, item.CatalogGroupSlug)) ||
                    string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 250) return null;
                var country = ReadVerifiedCountry(item.MetadataJson);
                if (country is null) return null;
                using var metadata = JsonDocument.Parse(item.MetadataJson);
                var terminal = metadata.RootElement.TryGetProperty("terminalType", out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()?.Trim().ToUpperInvariant() : null;
                return terminal is "CY" or "APT" or "SD" ? new OperationsItineraryPolicy.Location(id, item.Name, country, terminal) : null;
            }));
            return locations.Any(l => l is null) ? null : locations.OfType<OperationsItineraryPolicy.Location>().ToDictionary(l => l.Id);
        }
        catch (Grpc.Core.RpcException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveRoutingLocationsAsync(Guid[] ids,
        OperationsItineraryPolicy.RouteAnchor[] anchors, CancellationToken ct)
    {
        if (channel is null || ids.Length is < 1 or > 41 || ids.Contains(Guid.Empty)) return null;
        var client = new ConfigCatalogGrpc.ConfigCatalogGrpcClient(channel);
        try
        {
            var locations = await Task.WhenAll(ids.Distinct().Select(async id =>
            {
                var anchor = anchors.FirstOrDefault(a => a.Id == id);
                var response = await client.ResolveRouteLocationAsync(new ResolveRouteLocationRequest
                {
                    Id = id.ToString("D"),
                    Role = anchor?.Role.ToLowerInvariant() ?? "",
                    Label = anchor?.Label ?? "",
                    Country = anchor?.CountryCode ?? "",
                    Code = anchor?.Code ?? "",
                    TerminalType = anchor?.TerminalType ?? ""
                }, deadline: DateTime.UtcNow.AddSeconds(18), cancellationToken: ct);
                var reason = response.Reason switch
                {
                    "LOCATION_NOT_FOUND" or "LOCATION_AMBIGUOUS" or "LOCATION_REFERENCE_INVALID" or
                        "LOCATION_CATALOG_UNAVAILABLE" => response.Reason,
                    _ => "LOCATION_REFERENCE_INVALID"
                };
                if (!Guid.TryParse(response.CanonicalId, out var canonical) || canonical == Guid.Empty ||
                    !OperationsItineraryPolicy.Country(response.Country) || response.Label.Length is 0 or > 250 ||
                    response.TerminalType is not ("CY" or "SD" or "APT"))
                    throw new OperationsRouteLocationException(reason + (anchor is null ? "" : ":" + anchor.Role));
                return new OperationsItineraryPolicy.Location(id, response.Label, response.Country, response.TerminalType,
                    id == canonical ? null : canonical);
            }));
            return locations.ToDictionary(l => l.Id);
        }
        catch (Grpc.Core.RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.Unimplemented && !ct.IsCancellationRequested)
        {
            return await ResolveLocationsAsync(ids, ct);
        }
        catch (Grpc.Core.RpcException ex) when (!ct.IsCancellationRequested)
        {
            if (ex.StatusCode is Grpc.Core.StatusCode.PermissionDenied or Grpc.Core.StatusCode.Unauthenticated)
                throw new OperationsRouteLocationException("LOCATION_CATALOG_ACCESS_DENIED");
            return null;
        }
    }

    public static bool IsRoleGroup(string role, string? group) =>
        role is ("pol" or "poe" or "pod") &&
        (string.Equals(group, role, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(group, "land-" + role, StringComparison.OrdinalIgnoreCase));

    public static string? ReadVerifiedCountry(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata)) return null;
        try
        {
            using var document = JsonDocument.Parse(metadata);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("countryCode", out var country) ||
                country.ValueKind != JsonValueKind.String) return null;
            return OperationsOriginRouting.Country(country.GetString(), null);
        }
        catch (JsonException) { return null; }
    }

    public void Dispose() => channel?.Dispose();
}
