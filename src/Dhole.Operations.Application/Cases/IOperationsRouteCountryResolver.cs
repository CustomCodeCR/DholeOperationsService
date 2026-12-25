using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.Application.Cases;

/// <summary>Resolve the exact persisted route location identity from Config.</summary>
public interface IOperationsRouteCountryResolver
{
    Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveLocationsAsync(Guid[] ids, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(null);

    Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct);
}
