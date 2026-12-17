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

    public OperationsRouteCountryResolver(IConfiguration configuration)
    {
        var address = configuration["Grpc:Clients:Config:Address"];
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme is ("http" or "https") && string.IsNullOrEmpty(uri.UserInfo))
            channel = GrpcChannel.ForAddress(uri);
    }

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
