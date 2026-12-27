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
        Func<OperationsCaseStage, string, Task<bool>>? canValidateLegacy = null)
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
        if (canValidateLegacy is null && canValidateRouting is null) return (stages.ToArray(), segments);
        var ids = stages.Select(x => x.TeamId).OfType<Guid>().Distinct().ToArray();
        var teams = await db.Teams.AsNoTracking().Where(x => ids.Contains(x.Id) && x.CompanyId == operation.CompanyId)
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return (stages.Select(x => x with { Team = x.TeamId is Guid id ? teams.GetValueOrDefault(id) : null }).ToArray(), segments);
    }

    public static bool ValidLine(OperationsCommercialSnapshotReader.SnapshotCost row) =>
        Guid.TryParse(row.Id, out var id) && id != Guid.Empty && row.CostAmount is >= 0m &&
        row.Quantity is > 0m && !string.IsNullOrWhiteSpace(row.CurrencyCode) &&
        !string.IsNullOrWhiteSpace(row.ChargeBasis);

    public static Assignment? Resolve(OperationsCommercialSnapshotReader.SnapshotCost line,
        IReadOnlyList<Stage> stages, IReadOnlyList<DynamicRoutingSegment> segments)
    {
        var category = line.CostDetailType?.ToUpperInvariant();
        var freight = category is "FREIGHT" or "FLETE";
        var inland = category == "INLANDTRANSPORT";
        var role = line.PortRole?.ToUpperInvariant();
        var kind = OperationsCostRevisionReference.IsPickup(line) ? "ORIGIN" : category switch
        {
            "ORIGINCHARGE" or "PICKUP" or "PICKUPCHARGE" => "ORIGIN",
            "DESTINATIONCHARGE" or "DELIVERY" or "DELIVERYCHARGE" => "DESTINATION",
            _ => role switch { "POL" => "ORIGIN", "POD" => "DESTINATION", _ => null }
        };
        var possible = stages.Where(s => !string.IsNullOrWhiteSpace(s.Country)).ToArray();
        var linked = possible.Where(s => s.Kind == "HUB" &&
            (line.ServiceId.HasValue && s.ServiceId == line.ServiceId || line.LocationId.HasValue && s.LocationId == line.LocationId)).ToArray();
        var legs = segments.Where(s => (!line.FromLocationId.HasValue || s.FromLocationId == line.FromLocationId) &&
            (!line.ToLocationId.HasValue || s.ToLocationId == line.ToLocationId)).ToArray();
        DynamicRoutingSegment? segment = legs.Length == 1 ? legs[0] : null;
        var destination = possible.Where(s => s.Kind == "DESTINATION").ToArray();
        var portOfEntryCost = role == "POE" && kind is null && !freight;
        var localDestination = destination.Where(s => s.LocationId.HasValue &&
            (s.LocationId == line.ToLocationId || (kind == "DESTINATION" && role is ("POE" or null or "ANY") || portOfEntryCost) &&
                segments.Any(leg => leg.ToCountry == s.Country && leg.ToLocationId == line.LocationId &&
                    (leg.Id == s.SegmentId || leg.ToLocationId == s.LocationId ||
                        s.SegmentId is null && destination.Count(other => other.Country == s.Country) == 1)))).ToArray();
        var verifiedDestination = linked.Length == 0 && localDestination.Length == 1 &&
            (kind == "DESTINATION" || portOfEntryCost ||
                inland && line.FromLocationId.HasValue && (segment is null || segment.FromCountry == segment.ToCountry) &&
                segments.Any(leg => leg.ToLocationId == line.FromLocationId && leg.ToCountry == localDestination[0].Country));
        if (!verifiedDestination && segments.Count > 0 && (line.FromLocationId.HasValue || line.ToLocationId.HasValue) && legs.Length == 0) return null;
        var locationMatches = possible.Where(s => line.LocationId.HasValue && s.LocationId == line.LocationId).ToArray();
        if (linked.Length > 0)
        {
            possible = line.LocationId.HasValue ? linked.Where(s => s.LocationId == line.LocationId).ToArray() : linked;
            if (segment is not null && line.FromLocationId.HasValue && line.ToLocationId.HasValue)
                possible = possible.Where(s => s.SegmentId == segment.Id || s.LocationId == segment.FromLocationId).ToArray();
        }
        else if (verifiedDestination) possible = localDestination;
        else if (kind is not null) possible = possible.Where(s => s.Kind == kind &&
            (line.LocationId is null || s.LocationId is null || s.LocationId == line.LocationId)).ToArray();
        else if (locationMatches.Length > 0 && !freight && !inland) possible = locationMatches.Where(s => s.Kind is "ORIGIN" or "HUB" or "DESTINATION").ToArray();
        else if ((freight && (segment is not null || segments.Count <= 1)) ||
            (inland && segment is not null && line.FromLocationId.HasValue && line.ToLocationId.HasValue))
        {
            var departures = possible.Where(s => segment is not null && s.Kind == "ORIGIN" && s.LocationId == segment.FromLocationId).ToArray();
            if (departures.Length > 0) possible = departures;
            else if (segment is not null && possible.Where(s => s.Kind == "HUB" &&
                s.LocationId == segment.FromLocationId).ToArray() is { Length: > 0 } hubs)
                possible = hubs;
            else if (possible.Where(s => s.Kind == "ORIGIN" &&
                (s.LocationId is null || segment is null)).ToArray() is [var legacy] &&
                (segment is null || segment.Sequence == 1)) possible = [legacy];
            else possible = possible.Where(s => s.SegmentId == segment?.Id && (s.Kind is ("TRANSIT" or "REGIONAL") ||
                inland && s.Kind == "DESTINATION" && segment?.FromCountry == segment?.ToCountry)).ToArray();
        }
        else if (category == "AGENTCHARGE" && role is null && line.LocationId is null &&
            segments.Count <= 1) possible = possible.Where(s => s.Kind == "ORIGIN").ToArray();
        else return null;
        if (possible is not [var stage]) return null;
        segment ??= segments.SingleOrDefault(x => x.Id == stage.SegmentId);
        if (segment is null)
        {
            var adjacent = segments.Where(x => stage.Kind == "ORIGIN" ? x.FromLocationId == stage.LocationId || stage.LocationId is null && x.Sequence == 1 :
                x.ToLocationId == stage.LocationId).ToArray();
            if (adjacent is [var only]) segment = only;
        }
        var label = segment is null ? (freight ? "Tramo principal" : "Tramo local") :
            $"{segment.FromCountry} → {segment.ToCountry} · Tramo {segment.Sequence}";
        return new(stage, segment?.Id, label, line.ServiceName ?? line.CostDetailType ?? "Servicio por identificar", line.ServiceId);
    }
}
