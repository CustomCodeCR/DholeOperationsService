using Dhole.Operations.Application.Cases;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Infrastructure;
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

    private static async Task<IResult> RecoverActiveAsync(int? offset, bool? apply, HttpContext http, OperationsDbContext db,
        OperationsCaseAccess access, IConfiguration configuration, CancellationToken ct)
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
        var candidates = await access.FilterVisibleCases(OperationsRoutingReconciliation.Active(db).AsNoTracking(), http.User, company)
            .OrderBy(c => c.Id).Skip(offset ?? 0).Take(limit + 1)
            .Select(c => new { c.Id, c.Idtra, c.Version }).ToArrayAsync(ct);
        var results = new List<object>();
        foreach (var candidate in candidates.Take(limit))
        {
            if (!await access.IsCaseLeadershipAsync(candidate.Id, http.User, ct)) continue;
            var row = await ReconcileAsync(candidate.Id, candidate.Version, apply == true, http, db, ct);
            results.Add(row is not null ? row : new { caseId = candidate.Id, candidate.Idtra,
                result = "REVISION_POR_PROGRESO", reasons = new[] { "OPERATIONS_CASE_VERSION_CONFLICT" } });
            db.ChangeTracker.Clear();
        }
        return Results.Ok(new { results, nextOffset = candidates.Length > limit ? (int?)((offset ?? 0) + limit) : null });
    }

    private static async Task<IResult> RecoverAsync(Guid id, bool? apply, RecoveryRequest request, HttpContext http,
        OperationsDbContext db, OperationsCaseAccess access, IConfiguration configuration, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null || !configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") ||
            !OperationsCaseAccess.HasScope(http.User, "dhole.operations.workflow.prepare") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage") ||
            !await access.CanReadAsync(id, http.User, ct) ||
            !await access.IsCaseLeadershipAsync(id, http.User, ct) && !OperationsCaseAccess.IsSystemAdministrator(http.User))
            return Results.Forbid();

        var row = await ReconcileAsync(id, request.ExpectedCaseVersion, apply != false, http, db, ct);
        if (row is null) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
        if (apply == false) return Results.Ok(row);
        return row.Changed || row.Result == "CORRECTO"
            ? Results.Ok(new { caseId = id, caseVersion = row.Version, duplicate = !row.Changed, teamId = row.After.TeamId, reconciliation = row })
            : Results.Conflict(new { code = row.Result, reconciliation = row });
    }

    private static Task<OperationsRoutingReconciliation.Row?> ReconcileAsync(Guid id, long version, bool apply,
        HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        OperationsRoutingReconciliation.ReconcileAsync(db, id, OperationsCaseAccess.UserId(http.User), apply,
            (operation, token) => Persistence.Cases.OperationsOpeningRouting.ResolveAsync(db, operation,
                http.RequestServices.GetRequiredService<IOperationsRouteCountryResolver>().ResolveRoutingLocationsAsync,
                token, historical: true, resolveIncoterms: http.RequestServices.GetRequiredService<OperationsIncotermCatalog>().ResolveRoutingAsync),
            http.RequestServices.GetRequiredService<IOperationsAssignmentEligibility>(), ct, version);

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
        var stored = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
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
        var proposed = request is null ? null : new RoutingInput(request.Legs.Select(l => new RoutingInputLeg(
            l.Id, l.FromLocationId, l.ToLocationId, l.Transport, l.DestinationKind, l.ServiceLineId, l.Shipment)).ToArray(),
            request.EntryHubServiceLineId);
        var routing = await OperationsOpeningRouting.ResolveAsync(db, catalog, operation, http.Request.Headers.Authorization.ToString(),
            ct, proposed: proposed, visibleItinerary: stored);
        var plan = routing.Plan;
        if (persist)
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            if (routing.Commercial is null)
                return Results.Conflict(new { code = "ROUTING_PLAN_REVIEW_REQUIRED", plan.ReviewReasons });
            return await OperationsRoutingExecutionEndpoints.PrepareAsync(db, operation, plan, routing.SnapshotId, routing.Commercial,
                actor.Value, http.RequestServices.GetRequiredService<IOperationsAssignmentEligibility>(), ct, routing.Services);
        }
        // Only expose existing execution ownership for the exact authorized legacy stage; never copy it
        // into multiple hypothetical HUB instances or overwrite its assignment.
        var assignments = await db.StageAssignments.AsNoTracking().Where(a => visible.Contains(a.CaseStageId) &&
            a.ReleasedAtUtc == null).Select(a => new { a.CaseStageId,a.TeamId,a.UserId }).ToArrayAsync(ct);
        return Results.Ok(new { plan.CaseId,plan.CaseVersion,plan.Stages,plan.Segments,plan.ParticipatingTeamIds,plan.ReviewReasons,
            plan.RequiresReview, plan.NormalizedPodId, plan.OpeningWarnings, activeAssignments = assignments, preview = true });
    }
}
