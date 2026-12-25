using System.Globalization;
using System.Text;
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
        if (!response.Found || item is null || !item.IsActive ||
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
        var exact = await ResolveLocationsAsync(ids, ct);
        if (exact is not null || channel is null) return exact;
        var client = new ConfigCatalogGrpc.ConfigCatalogGrpcClient(channel);
        var result = new Dictionary<Guid, OperationsItineraryPolicy.Location>();
        try
        {
            foreach (var id in ids)
            {
                var stored = await ResolveLocationsAsync([id], ct);
                if (stored is not null) { result.Add(id, stored[id]); continue; }
                var anchor = anchors.SingleOrDefault(a => a.Id == id);
                if (anchor is null || string.IsNullOrWhiteSpace(anchor.Label) || anchor.Label.Length > 250) return null;
                var role = anchor.Role.ToLowerInvariant();
                var groups = await Task.WhenAll(new[] { role, "land-" + role }.Select(group =>
                    client.GetActiveCatalogItemsByGroupAsync(new GetActiveCatalogItemsByGroupGrpcRequest
                    {
                        CatalogGroupSlug = group
                    }, deadline: DateTime.UtcNow.AddSeconds(5), cancellationToken: ct).ResponseAsync));
                var candidates = groups.SelectMany(g => g.Items).Where(item => item.IsActive &&
                    IsRoleGroup(role, item.CatalogGroupSlug) &&
                    (anchor.CountryCode is null || anchor.CountryCode == ReadVerifiedCountry(item.MetadataJson))).ToArray();
                var label = NormalizeLocation(anchor.Label);
                var code = NormalizeLocation(anchor.Code);
                var matches = candidates.Where(i => code.Length > 0 && NormalizeLocation(i.Code) == code).ToArray();
                if (matches.Length == 0 && label.Length > 0)
                    matches = candidates.Where(i => new[] { i.Name, i.Value, i.Code, i.Slug }
                        .Any(value => NormalizeLocation(value) == label)).ToArray();
                if (matches.Select(i => i.Id).Distinct().ToArray() is not [var match] || !Guid.TryParse(match, out var matched))
                    return null;
                var verified = await ResolveLocationsAsync([matched], ct);
                if (verified is null) return null;
                result.Add(id, verified[matched] with { Id = id, CanonicalId = matched });
            }
            return result;
        }
        catch (Grpc.Core.RpcException) when (!ct.IsCancellationRequested) { return null; }
    }

    private static string NormalizeLocation(string? value) => string.Concat((value ?? "").Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(c))).ToUpperInvariant();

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
