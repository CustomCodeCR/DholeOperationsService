namespace Dhole.Operations.Application.Cases;

/// <summary>Resolve the exact persisted route location identity from Config.</summary>
public interface IOperationsRouteCountryResolver
{
    Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct);
}
