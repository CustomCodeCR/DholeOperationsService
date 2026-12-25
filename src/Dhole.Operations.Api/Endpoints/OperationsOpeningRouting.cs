using System.Text.Json.Nodes;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsOpeningRouting
{
    internal static async Task<OpeningRoutingPlan> ResolveAsync(OperationsDbContext db, OperationsItineraryCatalog catalog,
        OperationsCase operation, string authorization, CancellationToken ct, bool draft = false)
    {
        OpeningRoutingPlan Pending(string reason) => new(new(operation.Id, operation.Version, [], [], [reason]), null, [], Guid.Empty);
        var snapshot = await OperationsRoutingExecutionStore.ReadCurrentSnapshotAsync(db, operation, ct);
        var accepted = OperationsCommercialRoutingScope.ReadAcceptedSnapshot(snapshot?.SnapshotJson).Commercial;
        if (operation.ApertureType != "MANUAL" && accepted is null) return Pending("ACCEPTED_SCOPE_UNRESOLVED");
        var rows = draft
            ? ReadSelections(operation.OpeningDataJson)
            : await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id && !s.RequiresPricingReview).ToArrayAsync(ct);
        var services = rows.Select(s => new OperationsChecklistPolicy.Service(s.ServiceCode, s.ServiceName)).ToArray();
        var resolved = OperationsCommercialRoutingScope.FromOpening(operation, services, accepted);
        if (resolved.Commercial is not { } scope) return Pending(resolved.ReviewReasons[0]);
        var anchors = new[] { (scope.Pol, "POL"), (scope.Poe, "POE"), (scope.Pod ?? scope.Poe, "POD") }
            .DistinctBy(x => x.Item1.Id)
            .Select(x => new OperationsItineraryPolicy.RouteAnchor(x.Item1.Id, x.Item2, x.Item1.Name, x.Item1.Country)).ToArray();
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var ids = anchors.Select(a => a.Id).Concat(legs.SelectMany(l => new[] { l.FromLocationId, l.ToLocationId })).Distinct().ToArray();
        var locations = await catalog.ResolveAsync(ids, authorization, ct, anchors);
        if (locations is null) return Pending("LOCATION_CATALOG_UNAVAILABLE");
        RoutingScopePoint Verified(RoutingScopePoint point) => locations.TryGetValue(point.Id, out var location)
            ? point with { Country = location.CountryCode, Name = location.Label } : point;
        scope = scope with { Pol = Verified(scope.Pol), Poe = Verified(scope.Poe), Pod = scope.Pod is { } pod ? Verified(pod) : null };
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.IsActive).ToArrayAsync(ct);
        var teamIds = teams.Select(t => t.Id).ToArray();
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => teamIds.Contains(r.TeamId) && r.IsActive).ToArrayAsync(ct);
        var plan = OperationsDynamicRoutingPlan.Build(operation, OperationsCommercialRoutingScope.Resolve(scope),
            legs, locations, teams, rules, rows.Select(s => s.Id).ToHashSet(), opening: true);
        return new(plan, scope, services, snapshot?.Id ?? Guid.Empty);
    }

    internal static object Project(OpeningRoutingPlan routing) => new
    {
        teamId = routing.Plan.RequiresReview ? null : routing.Plan.Stages.FirstOrDefault()?.TeamId,
        teamName = routing.Plan.RequiresReview ? null : routing.Plan.Stages.FirstOrDefault()?.TeamName,
        routing.Plan.ReviewReasons,
        notApplicable = routing.Plan.RequiresReview ? [] : OperationsCommercialRoutingScope.StageKinds
            .Except(routing.Plan.Stages.Select(stage => stage.Kind)).ToArray(),
        services = routing.Commercial?.ServiceCodes ?? [],
        stages = routing.Plan.Stages.Select(stage => new {
            stage.Kind, stage.TeamId, stage.TeamName, stage.Country,
            checklist = OperationsRoutingExecutionPolicy.Checklist(stage, routing.Commercial!, routing.Services)
        })
    };

    private static OperationsCaseServiceLine[] ReadSelections(string json)
    {
        var opening = OperationsCargoMeasurements.Parse(json);
        if (opening["serviceSelections"] is not JsonArray selections) return [];
        return selections.OfType<JsonObject>().Where(s => s["code"] is JsonValue && s["label"] is JsonValue)
            .Select(s => new OperationsCaseServiceLine { ServiceCode = s["code"]!.ToString(), ServiceName = s["label"]!.ToString() }).ToArray();
    }
}
