using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Application.Cases;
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

    public sealed record RecoveryRequest(long ExpectedCaseVersion);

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
        api.MapPost("/cases/{id:guid}/routing-plan/recover", RecoverAsync);
        api.MapPost("/cases/routing-plan/recover", RecoverActiveAsync);
        OperationsRoutingExecutionEndpoints.Map(api);
    }

    private static async Task<IResult> RecoverActiveAsync(int? offset, HttpContext http, OperationsDbContext db,
        OperationsCaseAccess access, OperationsItineraryCatalog catalog, IConfiguration configuration, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") ||
            !OperationsCaseAccess.HasScope(http.User, "dhole.operations.workflow.prepare") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.case.read-all") &&
            !OperationsCaseAccess.HasGlobalCaseAccess(http.User) &&
            !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
        if (offset is < 0) return Results.BadRequest();
        const int limit = 25;
        var company = OperationsCaseAccess.IsSystemAdministrator(http.User) ? null : await access.ResolveCompanyIdAsync(http.User, ct);
        var candidates = await access.FilterVisibleCases(db.Cases.AsNoTracking()
            .Where(c => c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA"), http.User, company)
            .OrderBy(c => c.Id).Skip(offset ?? 0).Take(limit + 1)
            .Select(c => new { c.Id, c.Idtra, c.Version }).ToArrayAsync(ct);
        var results = new List<object>();
        foreach (var candidate in candidates.Take(limit))
        {
            if (!await access.IsCaseLeadershipAsync(candidate.Id, http.User, ct)) continue;
            var result = await RecoverAsync(candidate.Id, new(candidate.Version), http, db, access, catalog, configuration, ct);
            results.Add(new { caseId = candidate.Id, candidate.Idtra, outcome = (result as IValueHttpResult)?.Value,
                status = (result as IStatusCodeHttpResult)?.StatusCode });
            db.ChangeTracker.Clear();
        }
        return Results.Ok(new { results, nextOffset = candidates.Length > limit ? (int?)((offset ?? 0) + limit) : null });
    }

    private static async Task<IResult> RecoverAsync(Guid id, RecoveryRequest request, HttpContext http,
        OperationsDbContext db, OperationsCaseAccess access, OperationsItineraryCatalog catalog, IConfiguration configuration, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null || !configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") ||
            !OperationsCaseAccess.HasScope(http.User, "dhole.operations.workflow.prepare") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage") ||
            !await access.CanReadAsync(id, http.User, ct) ||
            !await access.IsCaseLeadershipAsync(id, http.User, ct) && !OperationsCaseAccess.IsSystemAdministrator(http.User))
            return Results.Forbid();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OperationsStageChecklistGate.LockAsync(db, id, ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (operation is null) return Results.NotFound();
        if (await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct))
            return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = true });
        if (operation.Version != request.ExpectedCaseVersion || operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA"))
            return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
        var routing = await OperationsOpeningRouting.ResolveAsync(db, catalog, operation, http.Request.Headers.Authorization.ToString(), ct);
        var result = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, routing, actor.Value, ct,
            http.RequestServices.GetService<IOperationsAssignmentEligibility>());
        if (result is not null)
        {
            await transaction.RollbackAsync(ct);
            await transaction.DisposeAsync();
            db.ChangeTracker.Clear();
            if (result is "ROUTING_LEGACY_PROGRESS_REVIEW_REQUIRED" or "ROUTING_LEGACY_ASSIGNMENT_REVIEW_REQUIRED")
            {
                await using var review = await db.Database.BeginTransactionAsync(ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var evidence = System.Text.Json.JsonSerializer.Serialize(new { reason = result, version = request.ExpectedCaseVersion });
                if (await db.Cases.AnyAsync(c => c.Id == id && c.Version == request.ExpectedCaseVersion, ct) &&
                    !await db.CaseAuditEntries.AnyAsync(a => a.CaseId == id &&
                        a.ActionCode == "operations.routing.recovery.review-required" &&
                        a.AfterJson != null && EF.Functions.JsonContains(a.AfterJson, evidence), ct))
                {
                    OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.routing.recovery.review-required", null,
                        new { reason = result, version = request.ExpectedCaseVersion });
                    await db.SaveChangesAsync(ct);
                }
                await review.CommitAsync(ct);
            }
            return Results.Conflict(new { code = result, routing.Plan.ReviewReasons });
        }
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = false, teamId = routing.Plan.Stages[0].TeamId });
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
        var snapshot = await OperationsRoutingExecutionStore.ReadCurrentSnapshotAsync(db, operation, ct);
        var accepted = OperationsCommercialRoutingScope.ReadAcceptedSnapshot(snapshot?.SnapshotJson);
        var manualScope = operation.ApertureType == "MANUAL";
        var services = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == id && !s.RequiresPricingReview).ToArrayAsync(ct);
        var scope = manualScope || accepted.Commercial is not null
            ? OperationsCommercialRoutingScope.FromOpening(operation,
                services.Select(s => new OperationsChecklistPolicy.Service(s.ServiceCode, s.ServiceName)), accepted.Commercial)
            : accepted;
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
        var plan = OperationsDynamicRoutingPlan.Build(operation,scope,legs,locations,teams,rules,
            services.Select(s => s.Id).ToHashSet(),shipment,request?.EntryHubServiceLineId,opening: true);
        if (persist)
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            return await OperationsRoutingExecutionEndpoints.PrepareAsync(db,operation,plan,snapshot?.Id ?? Guid.Empty,commercial,actor.Value,ct);
        }
        // Only expose existing execution ownership for the exact authorized legacy stage; never copy it
        // into multiple hypothetical HUB instances or overwrite its assignment.
        var assignments = await db.StageAssignments.AsNoTracking().Where(a => visible.Contains(a.CaseStageId) &&
            a.ReleasedAtUtc == null).Select(a => new { a.CaseStageId,a.TeamId,a.UserId }).ToArrayAsync(ct);
        return Results.Ok(new { plan.CaseId,plan.CaseVersion,plan.Stages,plan.Segments,plan.ParticipatingTeamIds,plan.ReviewReasons,
            plan.RequiresReview, activeAssignments = assignments, preview = true });
    }
}
