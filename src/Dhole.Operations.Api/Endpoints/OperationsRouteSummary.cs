using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Infrastructure;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsRouteSummary
{
    internal sealed record Stage(Guid Id, string Kind, string Department, string Location, string? TeamName, string Status,
        DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc);
    internal sealed record Leg(Guid Id, int Sequence, Guid? TransitStageId, Guid? DestinationStageId, string DestinationKind,
        string FromLabel, string ToLabel, string Status, string TransportCode,
        DateTimeOffset? EstimatedDepartureAtUtc, DateTimeOffset? EstimatedArrivalAtUtc,
        short? EstimatedDepartureOffsetMinutes, short? EstimatedArrivalOffsetMinutes,
        DateTimeOffset? ActualDepartureAtUtc, DateTimeOffset? ActualArrivalAtUtc, string? ConsolidationReference = null);
    internal sealed record Summary(Stage[]? Stages, Leg[] Legs);

    internal static async Task<Summary> ReadAsync(OperationsDbContext db, OperationsCase operation, IServiceProvider services, CancellationToken ct)
    {
        var itinerary = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id)
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var cancelled = itinerary.Where(l => l.Status == "CANCELLED").Select(l => l.Id).ToHashSet();
        var legs = itinerary.Where(l => l.Status != "CANCELLED").ToArray();
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        OperationsItineraryCalendarPolicy.SeedMissing(opening, legs);
        var saved = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == operation.Id)
            .Select(r => r.PlanJson).SingleOrDefaultAsync(ct);
        var terminal = operation.Status is "COMPLETED" or "CANCELLED" or "CLOSED";
        var recorded = terminal
            ? await Persistence.Cases.OperationsRoutingReconciliation.ReadHistoricalPlanAsync(db, operation.Id, ct) : null;
        var plan = recorded ?? (saved is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(saved));
        if (OperationsOriginRouting.RoutingModality(operation.ModalityCode) is not ("AIR" or "FTL" or "LTL") &&
            (plan is null || plan.Stages.Length == 0 || legs.Any(leg => !plan.Segments.Any(s => s.Id == leg.Id))))
        {
            // Rebuild the read model for historical cases without changing stage ownership or operational records.
            var resolved = await Persistence.Cases.OperationsOpeningRouting.ResolveAsync(db, operation,
                services.GetRequiredService<IOperationsRouteCountryResolver>().ResolveRoutingLocationsAsync, ct,
                historical: true, resolveIncoterms: services.GetRequiredService<OperationsIncotermCatalog>().ResolveRoutingAsync,
                visibleItinerary: legs);
            if (resolved.Plan.ReviewReasons.All(reason => reason == "PHYSICAL_LEG_PROVISIONAL" ||
                reason.StartsWith("TEAM_COVERAGE_UNRESOLVED:", StringComparison.Ordinal)) &&
                (plan is null || plan.Stages.Length == 0 || plan.Stages.All(stage => resolved.Plan.Stages.Any(p => p.Id == stage.Id)) &&
                    resolved.Plan.Segments.Length > plan.Segments.Length))
                plan = resolved.Plan;
        }

        Leg Project(OperationsItineraryLeg l, int sequence) => new(l.Id, sequence, l.TransitStageId, l.DestinationStageId,
            l.DestinationKind, l.FromLabel, l.ToLabel, l.Status, l.TransportCode,
            l.EstimatedDepartureAtUtc ?? l.PlannedDepartureAtUtc, l.EstimatedArrivalAtUtc ?? l.PlannedArrivalAtUtc,
            l.EstimatedDepartureOffsetMinutes, l.EstimatedArrivalOffsetMinutes, l.ActualDepartureAtUtc, l.ActualArrivalAtUtc,
            l.ConsolidationReferenceSnapshot);

        if (plan is not { Stages.Length: > 0 }) return new(null, legs.Select(l => Project(l, l.Sequence)).ToArray());

        var instances = await db.RoutingExecutionStages.AsNoTracking()
            .Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED").ToDictionaryAsync(s => s.PlanStageId, ct);
        var legacy = saved is null || terminal ? await db.CaseStages.AsNoTracking()
            .Where(s => s.CaseId == operation.Id && s.Status != "SKIPPED" && s.Status != "CANCELLED").ToArrayAsync(ct) : [];
        var teamIds = instances.Values.Select(s => s.TeamId).Concat(legacy.Select(s => s.TeamId)).OfType<Guid>().Distinct().ToArray();
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && teamIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Name, ct);

        var stages = plan.Stages.OrderBy(p => p.Sequence).Select(p =>
        {
            var leg = legs.FirstOrDefault(l => l.Id == p.LegId);
            var legacyId = p.Kind is "TRANSIT" or "REGIONAL" ? leg?.TransitStageId :
                p.Kind is "HUB" or "DESTINATION" ? leg?.DestinationStageId : null;
            var live = (OperationsCaseStage?)instances.GetValueOrDefault(p.Id) ??
                legacy.FirstOrDefault(s => s.Id == legacyId && s.DepartmentCode == p.Department);
            if (live is null && plan.Stages.Count(s => s.Department == p.Department) == 1 &&
                legacy.Where(s => s.DepartmentCode == p.Department).ToArray() is [var only]) live = only;
            return new Stage(live?.Id ?? p.Id, p.Kind, p.Department, p.LocationLabel,
                live?.TeamId is Guid team ? teams.GetValueOrDefault(team) ?? p.TeamName : p.TeamName,
                p.Kind == OperationsDynamicRoutingPlan.Transversal && p.LegId is null && live is not null &&
                    operation.Status is ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA") ? "TRANSVERSAL" : live?.Status ?? (terminal ? "SKIPPED" : "PENDING"), live?.StartedAtUtc, live?.CompletedAtUtc);
        }).ToArray();

        var locations = plan.Stages.GroupBy(p => p.LocationId).ToDictionary(g => g.Key, g => g.First().LocationLabel);
        foreach (var role in new[] { "pol", "poe", "pod" })
            if (Guid.TryParse(opening[role + "CatalogId"]?.ToString(), out var locationId) &&
                opening[role]?.ToString() is { Length: > 0 } label)
                locations.TryAdd(locationId, label);
        foreach (var leg in legs)
        {
            locations.TryAdd(leg.FromLocationId, leg.FromLabel);
            locations.TryAdd(leg.ToLocationId, leg.ToLabel);
        }
        var projected = plan.Segments.Where(s => !cancelled.Contains(s.Id)).OrderBy(s => s.Sequence).Select(segment =>
        {
            var stage = plan.Stages.FirstOrDefault(p => p.LegId == segment.Id &&
                p.Kind is ("TRANSIT" or "REGIONAL" or OperationsDynamicRoutingPlan.Transversal));
            var live = stage is null ? null : instances.GetValueOrDefault(stage.Id);
            if (live is not null) stage = JsonSerializer.Deserialize<DynamicRoutingStage>(live.PlanJson) ?? stage;
            if (legs.FirstOrDefault(l => l.Id == segment.Id) is { } leg)
            {
                var projectedLeg = Project(leg, segment.Sequence);
                return stage?.Kind == OperationsDynamicRoutingPlan.Transversal ? projectedLeg with
                {
                    Status = stage.ActualEnd.HasValue ? "COMPLETED" : stage.ActualStart.HasValue && leg.Status == "DRAFT" ? "IN_PROGRESS" : leg.Status,
                    ActualDepartureAtUtc = leg.ActualDepartureAtUtc ?? stage.ActualStart,
                    ActualArrivalAtUtc = leg.ActualArrivalAtUtc ?? stage.ActualEnd
                } : projectedLeg;
            }
            return new Leg(segment.Id, segment.Sequence, null, null, "NONE",
                locations.GetValueOrDefault(segment.FromLocationId, segment.FromCountry),
                locations.GetValueOrDefault(segment.ToLocationId, segment.ToCountry), stage?.ActualEnd is not null ? "COMPLETED" : live?.Status ?? (terminal ? "SKIPPED" : "PENDING"), segment.Transport,
                stage?.EstimatedStart ?? stage?.PlannedStart, stage?.EstimatedEnd ?? stage?.PlannedEnd,
                stage?.EstimatedStartOffsetMinutes, stage?.EstimatedEndOffsetMinutes, stage?.ActualStart, stage?.ActualEnd);
        }).ToArray();
        var projectedIds = projected.Select(l => l.Id).ToHashSet();
        return new(stages, projected.Concat(legs.Where(l => !projectedIds.Contains(l.Id))
            .Select(l => Project(l, l.Sequence))).OrderBy(l => l.Sequence).ToArray());
    }
}
