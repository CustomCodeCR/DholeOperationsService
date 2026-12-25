using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsDynamicRoutingEndpoints
{
    public sealed record ProposedLeg(Guid Id, Guid FromLocationId, Guid ToLocationId, string Transport,
        string DestinationKind, Guid? ServiceLineId, string? Shipment);
    public sealed record PreviewRequest(long ExpectedCaseVersion, ProposedLeg[] Legs, Guid? EntryHubServiceLineId = null);

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/cases/{id:guid}/routing-plan", (Guid id, HttpContext http, OperationsDbContext db,
            OperationsCaseAccess access, OperationsItineraryCatalog catalog, CancellationToken ct) =>
            Preview(id,null,http,db,access,catalog,ct));
        api.MapPost("/cases/{id:guid}/routing-plan/preview", (Guid id, PreviewRequest request, HttpContext http,
            OperationsDbContext db, OperationsCaseAccess access, OperationsItineraryCatalog catalog, CancellationToken ct) =>
            Preview(id,request,http,db,access,catalog,ct));
        api.MapPost("/cases/{id:guid}/routing-plan/prepare", (Guid id, PreviewRequest request, HttpContext http, OperationsDbContext db,
            OperationsCaseAccess access, OperationsItineraryCatalog catalog, IConfiguration configuration, CancellationToken ct) =>
            configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") && OperationsCaseAccess.HasScope(http.User,"dhole.operations.workflow.prepare")
                ? Preview(id,request,http,db,access,catalog,ct,true) : Task.FromResult<IResult>(Results.Forbid()));
        OperationsRoutingExecutionEndpoints.Map(api);
    }

    private static async Task<IResult> Preview(Guid id, PreviewRequest? request, HttpContext http,
        OperationsDbContext db, OperationsCaseAccess access, OperationsItineraryCatalog catalog, CancellationToken ct, bool persist = false)
    {
        if (!OperationsCaseAccess.HasScope(http.User,"dhole.operations.itinerary.view") ||
            !(OperationsCaseAccess.HasScope(http.User,"dhole.operations.itinerary.save-draft") ||
              OperationsCaseAccess.HasScope(http.User,"operations.itinerary.configure")) ||
            !await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
        var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id,ct);
        if (operation is null) return Results.NotFound();
        if (!await OperationsRoutingExecutionEndpoints.CanPlanAsync(http,db,operation,access,ct)) return Results.Forbid();
        http.Response.Headers.CacheControl = "private, no-store";
        if (request is not null && request.ExpectedCaseVersion != operation.Version)
            return Results.Conflict(new { code = "CASE_VERSION_CONFLICT" });
        if (request is not null && (request.Legs is null || request.Legs.Length > 100 ||
            request.Legs.Any(l => l is null || l.Id == Guid.Empty || l.FromLocationId == Guid.Empty ||
                l.ToLocationId == Guid.Empty || l.Transport is not ("MARITIME" or "AIR" or "ROAD") ||
                l.DestinationKind is not ("NONE" or "FINAL" or "ENTRY_TRANSFER")) ||
            request.Legs.Select(l => l.Id).Distinct().Count() != request.Legs.Length))
            return Results.BadRequest(new { code = "INVALID_ROUTE_PROPOSAL" });
        var snapshots = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(s => s.CaseId == id &&
            s.QuoteId == operation.SourceQuoteId && s.AcceptedOptionId == operation.SourceQuoteOptionId &&
            db.CaseQuoteLinks.Any(q => q.CaseId == id && q.QuoteId == s.QuoteId &&
                q.QuoteOptionId == s.AcceptedOptionId && q.IsPrimary && q.Status == "ACCEPTED"))
            .OrderByDescending(s => s.CommercialRevision).Take(2).ToArrayAsync(ct);
        if (snapshots.Length == 0 || snapshots.Length == 2 && snapshots[0].CommercialRevision == snapshots[1].CommercialRevision)
            return Results.Ok(new DynamicRoutingPlan(id,operation.Version,[],[],["ACCEPTED_SCOPE_UNRESOLVED"]));
        var scope = OperationsCommercialRoutingScope.ReadAcceptedSnapshot(snapshots[0].SnapshotJson);
        if (scope.Commercial is not { } commercial)
            return Results.Ok(new DynamicRoutingPlan(id,operation.Version,[],[],scope.ReviewReasons));
        var stored = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id).OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id).ToArrayAsync(ct);
        var visible = new HashSet<Guid>();
        foreach (var stage in stages)
            if (await access.CanReadStageInstanceAsync(id,stage.Id,http.User,ct)) visible.Add(stage.Id);
        foreach (var leg in stored)
            if (!visible.Contains(leg.TransitStageId))
            {
                leg.ActualDepartureAtUtc = null; leg.ActualArrivalAtUtc = null;
                leg.PlannedDepartureAtUtc = null; leg.PlannedArrivalAtUtc = null;
            }
        var legs = request is null ? stored : request.Legs.Select((l,i) => new OperationsItineraryLeg
        {
            Id = l.Id, CaseId = id, Sequence = i+1, FromLocationId = l.FromLocationId, ToLocationId = l.ToLocationId,
            TransportCode = l.Transport, DestinationKind = l.DestinationKind, DestinationServiceLineId = l.ServiceLineId
        }).ToArray();
        var shipment = request?.Legs.Where(l => l.Shipment is not null).ToDictionary(l => l.Id,l => l.Shipment!);
        var anchors = new[] {
            new OperationsItineraryPolicy.RouteAnchor(commercial.Pol.Id,"POL",commercial.Pol.Name,commercial.Pol.Country),
            new OperationsItineraryPolicy.RouteAnchor(commercial.Poe.Id,"POE",commercial.Poe.Name,commercial.Poe.Country),
            new OperationsItineraryPolicy.RouteAnchor((commercial.Pod ?? commercial.Poe).Id,"POD",
                (commercial.Pod ?? commercial.Poe).Name,(commercial.Pod ?? commercial.Poe).Country)
        }.DistinctBy(a => a.Id).ToArray();
        var ids = anchors.Select(a => a.Id).Concat(legs.SelectMany(l => new[] { l.FromLocationId,l.ToLocationId })).Distinct().ToArray();
        var locations = await catalog.ResolveAsync(ids,http.Request.Headers.Authorization.ToString(),ct,anchors);
        if (locations is null) return Results.Ok(new DynamicRoutingPlan(id,operation.Version,[],[],["LOCATION_CATALOG_UNAVAILABLE"]));
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.IsActive).ToArrayAsync(ct);
        var teamIds = teams.Select(t => t.Id).ToArray();
        var rules = await db.AssignmentRules.AsNoTracking().Where(r => teamIds.Contains(r.TeamId) && r.IsActive).ToArrayAsync(ct);
        var serviceIds = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == id && !s.RequiresPricingReview)
            .Select(s => s.Id).ToArrayAsync(ct);
        var plan = OperationsDynamicRoutingPlan.Build(operation,scope,legs,locations,teams,rules,serviceIds.ToHashSet(),shipment,request?.EntryHubServiceLineId) with { Input = request is null ? null :
            new(request.Legs.Select(l => new RoutingInputLeg(l.Id, l.FromLocationId, l.ToLocationId, l.Transport,
                l.DestinationKind, l.ServiceLineId, l.Shipment)).ToArray(), request.EntryHubServiceLineId) };
        if (persist)
        {
            if (!OperationsRoutingExecutionPolicy.MatchesAcceptedRoute(operation,commercial,locations))
                return Results.Conflict(new {code="ROUTING_COMMERCIAL_ROUTE_MISMATCH"});
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            return await OperationsRoutingExecutionEndpoints.PrepareAsync(db,operation,plan,snapshots[0].Id,commercial,actor.Value,ct);
        }
        // Only expose existing execution ownership for the exact authorized legacy stage; never copy it
        // into multiple hypothetical HUB instances or overwrite its assignment.
        var assignments = await db.StageAssignments.AsNoTracking().Where(a => visible.Contains(a.CaseStageId) &&
            a.ReleasedAtUtc == null).Select(a => new { a.CaseStageId,a.TeamId,a.UserId }).ToArrayAsync(ct);
        return Results.Ok(new { plan.CaseId,plan.CaseVersion,plan.Stages,plan.Segments,plan.ParticipatingTeamIds,plan.ReviewReasons,
            plan.RequiresReview, activeAssignments = assignments, preview = true });
    }
}
