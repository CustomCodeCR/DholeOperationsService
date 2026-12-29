using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

public static class OperationsCostResponsibility
{
    public sealed record Stage(Guid Id, Guid? TeamId, string Kind, string? Country, Guid? LocationId,
        Guid? SegmentId, Guid? ServiceId, string? Team = null, bool CanValidate = false, long Order = 0, bool Active = true);
    public sealed record Assignment(Stage Stage, Guid? SegmentId, string Segment, string Service, Guid? ServiceId);

    public static async Task<(Stage[] Stages, DynamicRoutingSegment[] Segments)> LoadAsync(
        OperationsDbContext db, OperationsCase operation, CancellationToken ct,
        Func<OperationsRoutingExecutionStage, Task<bool>>? canValidateRouting = null,
        Func<OperationsCaseStage, string, Task<bool>>? canValidateLegacy = null,
        Func<OperationsCaseStage, string, Task<bool>>? canValidateDestinationCosts = null)
    {
        var execution = await db.RoutingExecutions.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == operation.Id, ct);
        var plan = execution is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(execution.PlanJson);
        var legs = plan is null ? await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == operation.Id &&
            x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct) : [];
        var segments = plan?.Segments ?? legs.Select(x => new DynamicRoutingSegment(x.Id, x.Sequence,
            x.FromLocationId, x.ToLocationId, x.FromCountryCode, x.ToCountryCode, x.TransportCode, null, false)).ToArray();
        var stages = new List<Stage>();
        if (plan is not null)
        {
            var rows = await db.RoutingExecutionStages.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                x.Status != "SUPERSEDED" && x.Status != "SKIPPED").ToDictionaryAsync(x => x.PlanStageId, ct);
            var services = await db.CaseServiceLines.AsNoTracking().Where(x => x.CaseId == operation.Id)
                .ToDictionaryAsync(x => x.Id, x => x.PricingServiceId, ct);
            foreach (var stage in plan.Stages)
            {
                if (!rows.TryGetValue(stage.Id, out var row)) continue;
                stages.Add(new(row.Id, row.TeamId, stage.Kind, stage.Country, stage.LocationId, stage.LegId,
                    stage.HubServiceLineId is Guid service ? services.GetValueOrDefault(service) : null,
                    CanValidate: row.TeamId.HasValue && canValidateRouting is not null && await canValidateRouting(row),
                    Order: row.Sequence, Active: row.Status is "READY" or "IN_PROGRESS"));
            }
            // A route can end at the port while the assigned destination team still owns local costs.
            if (!plan.Stages.Any(x => x.Kind == "DESTINATION") && operation.DestinationCountryCode is { Length: > 0 } country)
            {
                var legacy = await db.CaseStages.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                    x.Status == "SKIPPED" && x.TeamId.HasValue).ToArrayAsync(ct);
                var destination = legacy.Where(x => OperationsItineraryPolicy.DestinationCountry(x.DepartmentCode) == country).ToArray();
                if (destination is [var stage])
                    stages.Add(new(stage.Id, stage.TeamId, "DESTINATION", country, null, null, null,
                        CanValidate: canValidateDestinationCosts is not null && await canValidateDestinationCosts(stage, country),
                        Order: long.MaxValue, Active: false));
            }
        }
        else
        {
            var rows = await db.CaseStages.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                x.Status != "SKIPPED").ToArrayAsync(ct);
            foreach (var row in rows)
            {
                var country = OperationsItineraryPolicy.DestinationCountry(row.DepartmentCode);
                var kind = row.DepartmentCode switch
                {
                    "COORDINACION_ORIGEN" => "ORIGIN",
                    "TRANSITO" => "TRANSIT",
                    _ => country is null ? null : "DESTINATION"
                };
                if (kind is null) continue;
                var permitted = row.TeamId.HasValue && canValidateLegacy is not null && await canValidateLegacy(row, kind);
                var linked = legs.Where(x => x.DestinationStageId == row.Id || x.TransitStageId == row.Id).ToArray();
                if (linked.Length == 0)
                    stages.Add(new(row.Id, row.TeamId, kind, country ?? (kind == "TRANSIT" ? operation.DestinationCountryCode : operation.OriginCountryCode),
                        null, null, null, CanValidate: permitted,
                        Order: kind == "ORIGIN" ? 0 : kind == "TRANSIT" ? 1 : long.MaxValue,
                        Active: row.Status is "READY" or "IN_PROGRESS"));
                foreach (var leg in linked)
                {
                    var hub = leg.DestinationStageId == row.Id && leg.DestinationKind == "ENTRY_TRANSFER";
                    stages.Add(new(row.Id, row.TeamId, hub ? "HUB" : kind, leg.ToCountryCode, leg.ToLocationId, leg.Id,
                        null, CanValidate: permitted, Order: leg.Sequence * 2L + (leg.DestinationStageId == row.Id ? 1 : 0),
                        Active: row.Status is "READY" or "IN_PROGRESS"));
                }
            }
        }
        var ids = stages.Select(x => x.TeamId).OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0) return (stages.ToArray(), segments);
        var teams = await db.Teams.AsNoTracking().Where(x => ids.Contains(x.Id) && x.CompanyId == operation.CompanyId && x.IsActive)
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return (stages.Select(x => x.TeamId is Guid id && teams.TryGetValue(id, out var name)
            ? x with { Team = name }
            : x with { TeamId = null, CanValidate = false }).ToArray(), segments);
    }

    public static bool ValidLine(OperationsCommercialSnapshotReader.SnapshotCost row) =>
        Guid.TryParse(row.Id, out var id) && id != Guid.Empty && row.CostAmount is >= 0m &&
        row.Quantity is > 0m && !string.IsNullOrWhiteSpace(row.CurrencyCode) &&
        !string.IsNullOrWhiteSpace(row.ChargeBasis);

    public static string? Area(OperationsCommercialSnapshotReader.SnapshotCost line) =>
        (line.CommercialCategory ?? line.CostDetailType)?.Trim().ToUpperInvariant() switch
        {
            "AGENTCHARGE" or "7" or "ORIGINCHARGE" or "2" or "FREIGHT" or "1" or
                "PICKUP" or "PICKUPCHARGE" or "PICKUP_ORIGIN" => "ORIGIN",
            "DESTINATIONCHARGE" or "3" or "DELIVERY" or "DELIVERYCHARGE" or "DELIVERY_DESTINATION" => "DESTINATION",
            "INLANDTRANSPORT" when OperationsCostRevisionReference.IsPickup(line) => "ORIGIN",
            _ => null
        };

    public static Assignment? Resolve(OperationsCommercialSnapshotReader.SnapshotCost line,
        IReadOnlyList<Stage> stages, IReadOnlyList<DynamicRoutingSegment> segments) =>
        Resolve(line, stages, segments, out _);

    public static Assignment? Resolve(OperationsCommercialSnapshotReader.SnapshotCost line,
        IReadOnlyList<Stage> stages, IReadOnlyList<DynamicRoutingSegment> segments, out bool ambiguous)
    {
        ambiguous = false;
        var area = Area(line);
        if (area is null) return null;
        var possible = stages.Where(s => s.Kind == area).ToArray();
        var hasEndpoints = line.FromLocationId.HasValue || line.ToLocationId.HasValue;
        var legs = hasEndpoints ? segments.Where(s =>
            (!line.FromLocationId.HasValue || s.FromLocationId == line.FromLocationId) &&
            (!line.ToLocationId.HasValue || s.ToLocationId == line.ToLocationId)).ToArray() : [];
        var endpoint = area == "ORIGIN" ? line.FromLocationId : line.ToLocationId;
        var hubs = stages.Where(s => s.Kind == "HUB").ToArray();
        var locations = possible.Concat(hubs).ToArray();
        var locationMatches = locations.Where(s => line.LocationId.HasValue && s.LocationId == line.LocationId).ToArray();
        var endpointMatches = locations.Where(s => endpoint.HasValue && s.LocationId == endpoint).ToArray();
        var routeMatches = locationMatches.Length > 0 ? locationMatches : endpointMatches;
        var serviceMatches = hubs.Where(s => line.ServiceId.HasValue && s.ServiceId == line.ServiceId).ToArray();
        if (routeMatches.Length == 0 && legs.Length == 1)
            routeMatches = (serviceMatches.Length > 0 ? serviceMatches : possible)
                .Where(s => s.SegmentId == legs[0].Id).ToArray();

        if (serviceMatches.Length > 0)
        {
            possible = routeMatches.Length > 0 ? serviceMatches.Intersect(routeMatches).ToArray() : serviceMatches;
            ambiguous = possible.Length == 0;
        }
        else if (routeMatches.Length > 0) possible = routeMatches;
        else if (possible.Length > 1) { ambiguous = true; return null; }

        possible = possible.DistinctBy(s => (s.Id, s.SegmentId)).ToArray();
        if (possible.Length > 1) ambiguous = true;
        if (possible is not [var stage]) return null;
        var segment = legs.Length == 1 ? legs[0] : segments.FirstOrDefault(s => s.Id == stage.SegmentId);
        var label = segment is null ? "Tramo local" : $"{segment.FromCountry} → {segment.ToCountry} · Tramo {segment.Sequence}";
        return new(stage, segment?.Id, label, line.ServiceName ?? line.CostDetailType ?? "Servicio por identificar", line.ServiceId);
    }
}
