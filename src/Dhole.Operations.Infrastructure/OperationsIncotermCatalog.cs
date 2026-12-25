using System.Text.Json;
using System.Text.RegularExpressions;
using Dhole.Config.Contracts.Grpc;
using Grpc.Net.Client;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.Infrastructure;

/// <summary>Resolve persisted catalog identities through Config; never infer an
/// Incoterm from the request description or mutate an accepted snapshot.</summary>
public sealed class OperationsIncotermCatalog : IDisposable
{
    private readonly GrpcChannel? channel;
    public OperationsIncotermCatalog(IConfiguration configuration)
    {
        var address = configuration["Grpc:Clients:Config:Address"];
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
            channel = GrpcChannel.ForAddress(uri);
    }

    private static string? Code(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var matches = Regex.Matches(raw.ToUpperInvariant(), @"\b(EXW|FCA|FAS|FOB|CFR|CIF|CPT|CIP|DAP|DPU|DDP)\b")
            .Select(match => match.Value).Distinct().ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public async Task<IReadOnlyDictionary<string, string>> ResolveAsync(CancellationToken ct, params string?[] documents)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in documents)
        {
            if (string.IsNullOrWhiteSpace(document)) continue;
            try
            {
                using var parsed = JsonDocument.Parse(document);
                if (parsed.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var name in new[] { "incoterm", "incotermId", "incotermCode", "incotermCatalogCode" })
                    if (parsed.RootElement.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String &&
                        property.GetString()?.Trim() is { Length: > 0 and <= 128 } key && Code(key) is null)
                        keys.Add(key);
            }
            catch (JsonException) { /* Invalid data is not catalog evidence. */ }
        }
        if (keys.Count == 0 || channel is null) return result;
        var client = new ConfigCatalogGrpc.ConfigCatalogGrpcClient(channel);
        foreach (var key in keys)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            var response = Guid.TryParse(key, out var id)
                ? await client.GetCatalogItemByIdAsync(new GetCatalogItemByIdGrpcRequest { CatalogItemId = id.ToString() },
                    deadline: deadline, cancellationToken: ct)
                : await client.ResolveCatalogItemAsync(new ResolveCatalogItemGrpcRequest { CatalogGroupSlug = "incoterms", Value = key },
                    deadline: deadline, cancellationToken: ct);
            var item = response.Item;
            if (!response.Found || item is null ||
                !string.Equals(item.CatalogGroupSlug, "incoterms", StringComparison.OrdinalIgnoreCase) ||
                !(Guid.TryParse(key, out var requestedId)
                    ? Guid.TryParse(item.Id, out var actualId) && requestedId == actualId
                    : new[] { item.Code, item.Slug, item.Value, item.Name }.Any(value => string.Equals(value, key, StringComparison.OrdinalIgnoreCase)))) continue;
            var codes = new[] { item.Value, item.Name, item.Slug, item.Code }.Select(Code)
                .Where(code => code is not null).Distinct().ToArray();
            if (codes.Length == 1) result[key] = codes[0]!;
            else if (codes.Length == 0 && item.Code?.Trim().ToUpperInvariant() is { } configuredCode &&
                Regex.IsMatch(configuredCode, @"^[A-Z]{3}$"))
                result[key] = configuredCode;
        }
        return result;
    }

    public async Task<IReadOnlyDictionary<string, string>> ResolveRoutingAsync(CancellationToken ct, string?[] documents)
    {
        try { return await ResolveAsync(ct, documents); }
        catch (Grpc.Core.RpcException) when (!ct.IsCancellationRequested) { return new Dictionary<string, string>(); }
    }

    public void Dispose() => channel?.Dispose();
}
