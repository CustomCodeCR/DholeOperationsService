using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.Application.Cases;

/// <summary>Resolve the exact persisted route location identity from Config.</summary>
public interface IOperationsRouteCountryResolver
{
    Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveLocationsAsync(Guid[] ids, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(null);

    Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveRoutingLocationsAsync(Guid[] ids,
        OperationsItineraryPolicy.RouteAnchor[] anchors, CancellationToken ct) => ResolveLocationsAsync(ids, ct);

    Task<IReadOnlyDictionary<string, string>> ResolveRoutingIncotermsAsync(CancellationToken ct, string?[] documents) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct);
}
