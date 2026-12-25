using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsWorkflow2027Endpoints
{
    public sealed record TransferCountry(string CountryCode, Guid ServiceLineId);
    public sealed record PrepareRequest(long ExpectedCaseVersion, TransferCountry[]? Transfers);
    public sealed record ActualRequest(long ExpectedCaseVersion, long ExpectedLegVersion, string Kind, DateTimeOffset ActualAt, string Evidence);
    public sealed record DestinationRequest(long ExpectedCaseVersion, long ExpectedLegVersion, Guid ProfileId, int ProfileVersion,
        Dictionary<string, string> Fields, string Evidence);
    public sealed record DestinationDraftRequest(long ExpectedCaseVersion, long ExpectedLegVersion, Guid ProfileId, int ProfileVersion,
        Dictionary<string, string> Fields, bool Partial = false);
    public sealed record DocumentationRequest(long ExpectedCaseVersion, long ExpectedStageVersion, string Evidence);

    private static bool Enabled(IConfiguration config) => config.GetValue<bool>("OperationsWorkflow2027:Enabled") &&
        config.GetValue<bool>("OperationsItinerary:Enabled");
    private static bool Has(HttpContext http, string scope) => OperationsCaseAccess.HasScope(http.User, scope);
    private static bool Evidence(string? value) => value?.Trim().Length is >= 10 and <= 2000;
    private static bool CountryGrant(HttpContext http, string country) =>
        Has(http, "operations.destination.all") || Has(http, "operations.destination." + country.ToLowerInvariant());
    internal static bool HasPanamaRoadAccess(HttpContext http) =>
        Has(http, "operations.panama.manage") && Has(http, "operations.destination.read") &&
        Has(http, "operations.destination.update") && CountryGrant(http, "PA");
    internal static bool HasHubRoadAccess(HttpContext http, string department) =>
        department == "PANAMA" ? HasPanamaRoadAccess(http) :
        OperationsItineraryPolicy.DestinationCountry(department) is string country &&
        Has(http, "operations.destination.read") && Has(http, "operations.destination.update") && CountryGrant(http, country);
    internal static string Shipment(OperationsCase operation) =>
        OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
    private static bool Open(OperationsCase c) => c.Status is "ACTIVE" or "OPEN" or "APERTURA_VALIDADA";
    public static async Task<bool> CanPlanAsync(HttpContext http, OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (!actor.HasValue || !Open(operation)) return false;
        var access = new OperationsCaseAccess(db);
        if (!await access.CanReadAsync(operation.Id, http.User, ct)) return false;
        if ((Has(http, "operations.itinerary.configure") || Has(http, "dhole.operations.itinerary.save-draft")) &&
            (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User) ||
            (Has(http, "operations.case.read-all") && await db.TeamMembers.AsNoTracking().AnyAsync(m =>
                m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId &&
                m.RoleCode == OperationsTeamResponsibility.OperationsHead, ct)))) return true;

        // Route planning is shared, but only for a real active stage owner with
        // the explicit itinerary permission. This grants no other stage's actuals.
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == operation.Id &&
            (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING" || s.Status == "WAITING_ARRIVAL")).ToArrayAsync(ct);
        foreach (var stage in stages)
        {
            var scoped = stage.DepartmentCode switch
            {
                "COORDINACION_ORIGEN" => Has(http, "operations.origin.read") && Has(http, "operations.origin.update"),
                "TRANSITO" => Has(http, "operations.transit.read") && Has(http, "operations.transit.update"),
                _ => OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is string country &&
                    Has(http, "operations.destination.read") && Has(http, "operations.destination.update") && (CountryGrant(http, country) || stage.DepartmentCode == "DESTINO_CR" && Has(http, "operations.destination.regional-cr"))
            };
            if (scoped && await access.CanPlanAssignedStageAsync(stage.Id, http.User, ct)) return true;
        }
        return false;
    }

    public static IEndpointRouteBuilder MapOperationsWorkflow2027Endpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        // Prepare only idle stages. No country gets an assignment simply from a port call.
        api.MapPost("/cases/{id:guid}/workflow/prepare", async (Guid id, PrepareRequest input, HttpContext http,
            OperationsDbContext db, OperationsCaseAccess access, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.workflow.prepare")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_WORKFLOW_DISABLED" });
            if (input.ExpectedCaseVersion < 1 || input.Transfers?.Length > 10) return Results.BadRequest();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                if (await OperationsRoutingExecutionStore.HasPlanAsync(db,id,ct)) return Results.Conflict(new {code="ROUTING_USE_DYNAMIC_EXECUTION"});
                await Lock(db, id, ct);
                var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (operation is null || !Open(operation) || !await CanPlanAsync(http, db, operation, ct))
                    return Results.Forbid();
                var stages = await db.CaseStages.Where(x => x.CaseId == id).ToListAsync(ct);
                // An already opened import can start in Destination without an Origin stage.
                // Open(operation) plus assigned-stage authorization above is the planning gate.
                var transfers = input.Transfers ?? [];
                var exportCountry = operation.OriginCountryCode;
                var localExport = exportCountry is not null && OperationsDestinationCommonPolicy.LocalExport(operation,exportCountry);
                if(localExport && OperationsDestinationCommonPolicy.RegionalCountry(exportCountry))
                {
                    var serviceRows=await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id&&!s.RequiresPricingReview).ToArrayAsync(ct);
                    localExport=serviceRows.Any(OperationsDestinationCommonPolicy.RegionalExportService);
                }
                var regionalCr = OperationsDestinationCommonPolicy.RegionalCrRoute(operation) &&
                    OperationsDestinationCommonPolicy.RegionalCrApplicable(operation,await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct));
                var exportDepartment = localExport ? OperationsItineraryPolicy.DestinationDepartment(exportCountry!) : null;
                if (transfers.Any(x => x is null || !OperationsWorkflow2027Policy.SupportedDestination(x.CountryCode, operation) ||
                    x.ServiceLineId == Guid.Empty || x.CountryCode == operation.DestinationCountryCode || localExport && x.CountryCode == exportCountry) ||
                    transfers.Select(x => x.ServiceLineId).Distinct().Count() != transfers.Length ||
                    (!OperationsWorkflow2027Policy.SupportedDestination(operation.DestinationCountryCode, operation) && !localExport))
                    return Results.BadRequest(new { code = "OPERATIONS_DESTINATION_COVERAGE_UNVERIFIED" });
                foreach (var transfer in transfers)
                    if (!await db.CaseServiceLines.AsNoTracking().AnyAsync(s => s.Id == transfer.ServiceLineId &&
                        s.CaseId == id && !s.RequiresPricingReview, ct))
                        return Results.Conflict(new { code = "OPERATIONS_ITINERARY_SERVICE_UNVERIFIED" });
                var departments = transfers.Select(x => OperationsItineraryPolicy.DestinationDepartment(x.CountryCode))
                    .Concat(OperationsWorkflow2027Policy.SupportedDestination(operation.DestinationCountryCode, operation) ? new[] { OperationsItineraryPolicy.DestinationDepartment(operation.DestinationCountryCode!) } : Array.Empty<string>())
                    .Concat(localExport ? new[] { exportDepartment! } : Array.Empty<string>())
                    .Concat(regionalCr ? new[] { OperationsDestinationCommonPolicy.RegionalCrDepartment } : Array.Empty<string>())
                    .Append("DOCUMENTACION").Concat(!localExport && !stages.Any(s => s.DepartmentCode == "TRANSITO") ? new[] { "TRANSITO" } : Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
                if (departments.All(d => stages.Any(s => s.DepartmentCode == d)))
                    return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = true, stages = stages.Select(s => new { s.Id, s.DepartmentCode, s.Status }) });
                if (operation.Version != input.ExpectedCaseVersion)
                    return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                foreach (var department in departments.Where(d => stages.All(s => s.DepartmentCode != d)))
                {
                    var local = localExport && department == exportDepartment || regionalCr && department==OperationsDestinationCommonPolicy.RegionalCrDepartment;
                    var stage = new OperationsCaseStage { CaseId = id, DepartmentCode = department,
                        Status = department is "DOCUMENTACION" or "TRANSITO" || local ? "PENDING" : "WAITING_ARRIVAL",
                        DestinationCommonJson = local ? OperationsDestinationCommonPolicy.Serialize(new()
                        { [OperationsDestinationCommonPolicy.LocalExportKey] = OperationsDestinationCommonPolicy.Empty() }) : null };
                    db.Set<OperationsCaseStage>().Add(stage); stages.Add(stage);
                    OperationsAuditWriter.Case(db, id, stage.Id, actor.Value,
                        stage.Status == "PENDING" ? "operations.workflow.stage.queued" : "operations.workflow.stage.prepared",
                        null, new { stage.DepartmentCode, stage.Status });
                }
                await Changed(db, operation, ct);
                await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, http, db, ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = false,
                    stages = stages.Select(s => new { s.Id, s.DepartmentCode, s.Status }) });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01") { return Conflict(); }
        });

        api.MapPost("/cases/{id:guid}/itinerary/{legId:guid}/actuals", async (Guid id, Guid legId, ActualRequest input, HttpContext http,
            OperationsDbContext db, OperationsCaseAccess access, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.confirm-actuals")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_WORKFLOW_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedLegVersion < 1 || input.Kind is not ("DEPARTURE" or "ARRIVAL") ||
                input.ActualAt == default || !Evidence(input.Evidence)) return Results.BadRequest(new { code = "OPERATIONS_ACTUAL_INPUT_INVALID" });
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                await Lock(db, id, ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                var legs = await db.ItineraryLegs.Where(l => l.CaseId == id && l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToListAsync(ct);
                var leg = legs.SingleOrDefault(l => l.Id == legId);
                if (operation is null || leg is null || !Open(operation)) return Results.Forbid();
                var stages = await db.CaseStages.Where(s => s.CaseId == id).ToListAsync(ct);
                var route = OperationsPanamaHandoffPolicy.Route(legs);
                var now = DateTimeOffset.UtcNow;
                var regionalHub = OperationsRegionalHubPolicy.IsRoute(legs, Shipment(operation));
                var ownerId = OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(leg, legs, regionalHub, now);
                var ownerDepartment = OperationsPanamaHandoffPolicy.EffectiveOwnerDepartment(leg, legs, regionalHub, now);
                var transit = stages.SingleOrDefault(s => s.Id == ownerId && s.DepartmentCode == ownerDepartment);
                if (!(ownerDepartment != "TRANSITO" ? HasHubRoadAccess(http, ownerDepartment) : Has(http, "operations.transit.read") && Has(http, "operations.transit.update")) ||
                    !await access.CanEditAssignedStageAsync(ownerId, http.User, ct)) return Results.Forbid();
                if (transit is null || transit.Status is not ("READY" or "IN_PROGRESS"))
                    return Results.Conflict(new { code = "OPERATIONS_TRANSIT_NOT_ASSIGNED" });
                var panamaHandoff = route != null && (route.Entry.Id == leg.Id || ownerDepartment == "PANAMA");
                var automaticHandoff = regionalHub || panamaHandoff;
                var actual = input.ActualAt.ToUniversalTime();
                var existing = input.Kind == "DEPARTURE" ? leg.ActualDepartureAtUtc : leg.ActualArrivalAtUtc;
                if (existing.HasValue)
                    return existing.Value == actual ? Results.Ok(new { caseId = id, caseVersion = operation.Version, legVersion = leg.Version, duplicate = true })
                        : Results.Conflict(new { code = "OPERATIONS_ACTUAL_ALREADY_RECORDED" });
                if (operation.Version != input.ExpectedCaseVersion || leg.Version != input.ExpectedLegVersion) return Conflict();
                if (input.Kind == "DEPARTURE")
                {
                    var previous = legs.LastOrDefault(x => x.Sequence < leg.Sequence);
                    var departureBlock = OperationsWorkflow2027Policy.DepartureBlockCode(leg.Status, leg.ActualDepartureAtUtc,
                        previous?.ActualArrivalAtUtc, leg.Sequence == 1, previous?.DestinationKind == "NONE" || previous?.DestinationExecutionJson != null,
                        stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED"), actual, now);
                    if (departureBlock is not null) return Results.Conflict(new { code = departureBlock });
                    leg.ActualDepartureAtUtc = actual; leg.Status = "IN_PROGRESS";
                    transit.Status = "IN_PROGRESS"; transit.StartedAtUtc ??= actual; transit.Version++;
                }
                else
                {
                    if (actual > now) return Results.Conflict(new { code = "OPERATIONS_ACTUAL_IN_FUTURE" });
                    if (leg.ActualDepartureAtUtc.HasValue && actual < leg.ActualDepartureAtUtc.Value)
                        return Results.Conflict(new { code = "OPERATIONS_ARRIVAL_BEFORE_DEPARTURE" });
                    if (!OperationsWorkflow2027Policy.CanArrive(leg.Status, leg.ActualDepartureAtUtc, leg.ActualArrivalAtUtc, actual, now))
                        return Results.Conflict(new { code = "OPERATIONS_ARRIVAL_BLOCKED" });
                    // Final arrival is a physical fact, not the administrative handoff.
                    // The independent handoff command verifies the checklist and queues Destination.
                    var finalArrival = leg.DestinationKind == "FINAL" && legs.Where(x => x.TransitStageId == transit.Id && x.Id != leg.Id).All(x => x.Status == "COMPLETED");
                    if (!automaticHandoff && !finalArrival && legs.Where(x => x.TransitStageId == transit.Id && x.Id != leg.Id).All(x => x.Status == "COMPLETED"))
                    {
                        var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, transit, actor.Value, null, ct, currentSegment: leg.Id);
                        if (checklistBlocked is not null) return checklistBlocked;
                    }
                    if (leg.DestinationKind != "NONE")
                    {
                        var destination = stages.SingleOrDefault(s => s.Id == leg.DestinationStageId &&
                            s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(leg.ToCountryCode));
                        if (destination is null || !OperationsWorkflow2027Policy.SupportedDestination(leg.ToCountryCode, operation) ||
                            destination.Status is not ("WAITING_ARRIVAL" or "PENDING" or "READY" or "IN_PROGRESS") ||
                            (leg.DestinationKind == "ENTRY_TRANSFER" && (!leg.DestinationServiceLineId.HasValue ||
                                !await db.CaseServiceLines.AnyAsync(x => x.Id == leg.DestinationServiceLineId && x.CaseId == id && !x.RequiresPricingReview, ct))))
                            return Results.Conflict(new { code = "OPERATIONS_DESTINATION_UNVERIFIED" });
                        if (!automaticHandoff && !finalArrival && destination.Status == "WAITING_ARRIVAL")
                            Queue(db, operation, destination, actor.Value, leg.Id);
                    }
                    leg.ActualArrivalAtUtc = actual; leg.Status = "COMPLETED";
                    if (!automaticHandoff && !finalArrival && legs.Where(x => x.TransitStageId == transit.Id).All(x => x.Status == "COMPLETED"))
                        await Complete(db, transit, now, ct);
                }
                leg.Version++;
                OperationsAuditWriter.Case(db, id, transit.Id, actor.Value, "operations.itinerary.actual.confirmed", null,
                    new { legId, input.Kind, actual, evidence = input.Evidence.Trim(), leg.Version });
                if (automaticHandoff && input.Kind == "ARRIVAL")
                {
                    // The actual event and transfer are one transaction. Reconcile real
                    // checklist facts first; do not require future road dates or mark unrelated tasks complete.
                    await db.SaveChangesAsync(ct);
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    var ownerId = OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(leg, legs, regionalHub, now);
                    var ownerLeg = legs.FirstOrDefault(x => x.Sequence == leg.Sequence - 1 && x.DestinationStageId == ownerId);
                    var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation,
                        new(ownerId, ownerLeg?.Id ?? leg.Id), ct);
                    if (commercial is not null) return Results.Conflict(new { code = commercial });
                    var handoffDone = regionalHub
                        ? await OperationsRegionalHubHandoff.ApplyAsync(db, operation, legs, leg, stages, actor.Value, now, ct)
                        : await OperationsPanamaHandoff.ApplyAsync(db, operation, route!, stages, actor.Value, now, ct);
                    if (!handoffDone)
                        return Results.Conflict(new { code = "OPERATIONS_DESTINATION_UNVERIFIED" });
                }
                await Changed(db, operation, ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db,id,ct);
                await db.SaveChangesAsync(ct);
                await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, http, db, ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, legVersion = leg.Version, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });

        // Saving an approved profile draft never completes a checklist or advances a stage.
        api.MapPost("/cases/{id:guid}/itinerary/{legId:guid}/destination/draft", async (Guid id, Guid legId,
            DestinationDraftRequest input, HttpContext http, OperationsDbContext db, OperationsCaseAccess access,
            IConfiguration config, OperationsItineraryCatalog catalog, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.save-destination-draft")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_WORKFLOW_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Has(http, "operations.destination.read") || !Has(http, "operations.destination.update") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedLegVersion < 1 || input.ProfileId == Guid.Empty || input.ProfileVersion < 1)
                return Results.BadRequest();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                await Lock(db, id, ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                var leg = await db.ItineraryLegs.SingleOrDefaultAsync(l => l.CaseId == id && l.Id == legId && l.Status != "CANCELLED", ct);
                if (operation is null || leg is null || !Open(operation) || !leg.DestinationStageId.HasValue ||
                    !CountryGrant(http, leg.ToCountryCode) || !await access.CanEditAssignedStageAsync(leg.DestinationStageId.Value, http.User, ct))
                    return Results.Forbid();
                if (operation.Version != input.ExpectedCaseVersion || leg.Version != input.ExpectedLegVersion) return Conflict();
                var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == id && s.Id == leg.DestinationStageId &&
                    s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(leg.ToCountryCode), ct);
                if (stage is null || stage.Status is not ("READY" or "IN_PROGRESS") || leg.Status != "COMPLETED" ||
                    leg.ActualArrivalAtUtc == null || leg.DestinationKind is not ("FINAL" or "ENTRY_TRANSFER") || leg.DestinationExecutionJson != null)
                    return Results.Conflict(new { code = "OPERATIONS_DESTINATION_NOT_READY" });
                var key = new OperationsItineraryCatalog.ProfileSelection(leg.ToCountryCode, leg.DestinationKind);
                var profiles = await catalog.ResolveProfilesAsync([key], http.Request.Headers.Authorization.ToString(), ct);
                if (profiles is null || !profiles.TryGetValue(key, out var profile) || profile.State != "APPROVED_METADATA" ||
                    profile.ProfileId != input.ProfileId || profile.Version != input.ProfileVersion ||
                    !OperationsWorkflow2027Policy.ValidDraftFields(profile.Fields, input.Fields))
                    return Results.Conflict(new { code = "OPERATIONS_DESTINATION_PROFILE_UNVERIFIED" });
                var previous = OperationsItineraryEndpoints.CurrentDraft(leg.DestinationDraftJson, input.ProfileId, input.ProfileVersion);
                var fields = input.Partial ? new Dictionary<string,string>(previous,StringComparer.Ordinal) : new Dictionary<string,string>(StringComparer.Ordinal);
                foreach(var (field,value) in input.Fields) fields[field]=value.Trim();
                var next = JsonSerializer.Serialize(new { input.ProfileId, input.ProfileVersion,
                    fields = fields.OrderBy(x => x.Key, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Value) });
                if (leg.DestinationDraftJson != null &&
                    System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(leg.DestinationDraftJson),
                        System.Text.Json.Nodes.JsonNode.Parse(next)))
                    return Results.Ok(new { caseId = id, caseVersion = operation.Version, legVersion = leg.Version, changed = false });
                leg.DestinationDraftJson = next;
                leg.Version++;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.destination.draft.updated", new { legId, fields=previous },
                    new { legId, input.ProfileId, input.ProfileVersion, leg.Version, fields });
                await Changed(db, operation, ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, legVersion = leg.Version, changed = true });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });

        api.MapPost("/cases/{id:guid}/itinerary/{legId:guid}/destination/complete", async (Guid id, Guid legId,
            DestinationRequest input, HttpContext http, OperationsDbContext db, OperationsCaseAccess access,
            IConfiguration config, OperationsItineraryCatalog catalog, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.complete-destination")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_WORKFLOW_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Has(http, "operations.destination.read") || !Has(http, "operations.destination.update") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedLegVersion < 1 || input.ProfileId == Guid.Empty ||
                input.ProfileVersion < 1 || !Evidence(input.Evidence)) return Results.BadRequest();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                await Lock(db, id, ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                var legs = await db.ItineraryLegs.Where(l => l.CaseId == id && l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToListAsync(ct);
                var leg = legs.SingleOrDefault(l => l.Id == legId);
                if (operation is null || leg is null || !Open(operation) || !leg.DestinationStageId.HasValue ||
                    !CountryGrant(http, leg.ToCountryCode) || !await access.CanEditAssignedStageAsync(leg.DestinationStageId.Value, http.User, ct))
                    return Results.Forbid();
                if (operation.Version != input.ExpectedCaseVersion || leg.Version != input.ExpectedLegVersion) return Conflict();
                var stages = await db.CaseStages.Where(s => s.CaseId == id).ToListAsync(ct);
                var stage = stages.SingleOrDefault(s => s.Id == leg.DestinationStageId && s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(leg.ToCountryCode));
                if (stage is null || stage.Status is not ("READY" or "IN_PROGRESS") || leg.Status != "COMPLETED" ||
                    leg.ActualArrivalAtUtc == null || leg.DestinationKind is not ("FINAL" or "ENTRY_TRANSFER") || leg.DestinationExecutionJson != null)
                    return Results.Conflict(new { code = "OPERATIONS_DESTINATION_NOT_READY" });
                var key = new OperationsItineraryCatalog.ProfileSelection(leg.ToCountryCode, leg.DestinationKind);
                var profiles = await catalog.ResolveProfilesAsync([key], http.Request.Headers.Authorization.ToString(), ct);
                if (profiles is null || !profiles.TryGetValue(key, out var profile) || profile.State != "APPROVED_METADATA" ||
                    profile.ProfileId != input.ProfileId || profile.Version != input.ProfileVersion ||
                    !OperationsWorkflow2027Policy.ValidProfileFields(profile.Fields, input.Fields))
                    return Results.Conflict(new { code = "OPERATIONS_DESTINATION_PROFILE_UNVERIFIED" });
                var commonServices=await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct);
                var commonDocs=await db.Documents.AsNoTracking().Where(d=>d.Status != "REMOVED" && d.CaseId==id && d.AccessClass==OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
                var commonTasks=await db.CaseTasks.AsNoTracking().Where(t=>t.CaseId==id).ToArrayAsync(ct);
                var commonScope=OperationsDestinationCommonPolicy.Scopes(operation,stage,legs,commonServices,stages).SingleOrDefault(s=>s.LegId==leg.Id);
                var commonProgress=OperationsDestinationCommonPolicy.Read(stage.DestinationCommonJson).GetValueOrDefault(leg.Id.ToString("D"));
                if(commonScope is null || commonProgress is null ||
                    input.Fields.Any(field=>commonProgress.Fields.TryGetValue(field.Key,out var commonValue) && !string.Equals(field.Value.Trim(),commonValue,StringComparison.Ordinal)) ||
                    OperationsDestinationCommonPolicy.Evaluate(commonScope,commonProgress,commonDocs,stages,commonTasks,DateTimeOffset.UtcNow).Any(c=>!c.Complete))
                    return Results.Conflict(new {code="OPERATIONS_DESTINATION_CHECKLIST_INCOMPLETE"});
                if(legs.Where(l=>l.DestinationStageId==stage.Id && l.Id!=leg.Id && l.Status!="CANCELLED").All(l=>l.DestinationExecutionJson!=null))
                {
                    var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, stage, actor.Value, null, ct,
                        currentSegment: leg.Id);
                    if (checklistBlocked is not null) return checklistBlocked;
                }
                else
                {
                    var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, operation,
                        new(stage.Id, leg.Id, AllCosts: leg.DestinationKind == "FINAL"), ct);
                    if (commercial is not null) return Results.Conflict(new { code = commercial });
                }
                var now = DateTimeOffset.UtcNow;
                leg.DestinationExecutionJson = JsonSerializer.Serialize(new { input.ProfileId, input.ProfileVersion,
                    fields = input.Fields.ToDictionary(x => x.Key, x => x.Value.Trim()), evidence = input.Evidence.Trim(), completedBy = actor.Value, completedAtUtc = now });
                leg.Version++;
                var panamaRoute = OperationsPanamaHandoffPolicy.Route(legs);
                var regionalHub = OperationsRegionalHubPolicy.IsRoute(legs.OrderBy(l=>l.Sequence).ToArray(), Shipment(operation));
                var nextHubLeg = regionalHub ? legs.FirstOrDefault(l=>l.Sequence==leg.Sequence+1 && l.Status!="CANCELLED") : null;
                var keepsRoadResponsibility = (panamaRoute != null && panamaRoute.Entry.Id == leg.Id &&
                    !OperationsPanamaHandoffPolicy.Arrived(panamaRoute.Road, now)) ||
                    (nextHubLeg != null && !OperationsPanamaHandoffPolicy.Arrived(nextHubLeg, now));
                if (!keepsRoadResponsibility && legs.Where(l => l.DestinationStageId == stage.Id && l.Status != "CANCELLED").All(l => l.DestinationExecutionJson != null))
                    await Complete(db, stage, now, ct);
                else if (keepsRoadResponsibility && stage.Status == "READY")
                {
                    stage.Status = "IN_PROGRESS"; stage.StartedAtUtc ??= now; stage.Version++;
                }
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.destination.completed", null,
                    new { legId, input.ProfileId, input.ProfileVersion, leg.Version, operationalStatusCode=leg.DestinationKind=="FINAL"?"DEST_OPERATION_COMPLETED":"DEST_READY_TO_TRANSFER" });
                QueueFinanceIfReady(db, operation, stages, actor.Value);
                await Changed(db, operation, ct); await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, legVersion = leg.Version });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });

        api.MapPost("/cases/{id:guid}/workflow/documentation/complete", async (Guid id, DocumentationRequest input,
            HttpContext http, OperationsDbContext db, OperationsCaseAccess access, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.workflow.complete-documentation")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_WORKFLOW_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Has(http, "operations.document.manage") || !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedStageVersion < 1 || !Evidence(input.Evidence)) return Results.BadRequest();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                await Lock(db, id, ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                var stages = await db.CaseStages.Where(s => s.CaseId == id).ToListAsync(ct);
                var stage = stages.SingleOrDefault(s => s.DepartmentCode == "DOCUMENTACION");
                if (operation is null || !Open(operation) || stage is null ||
                    (!await access.CanWorkDocumentationAsync(id, http.User, ct) && !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))) return Results.Forbid();
                if (operation.Version != input.ExpectedCaseVersion || stage.Version != input.ExpectedStageVersion) return Conflict();
                var dynamicRoute = await db.RoutingExecutions.AsNoTracking().SingleOrDefaultAsync(r=>r.CaseId==id,ct);
                if (stage.Status is not ("READY" or "IN_PROGRESS") ||
                    (dynamicRoute is not null ? dynamicRoute.State != "COMPLETED" :
                    (!OperationsTransportOwnership.TransitSatisfied(operation, stages) ||
                    !stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) == operation.DestinationCountryCode && s.Status == "COMPLETED") ||
                    stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) != null && s.Status != "COMPLETED"))) ||
                    !await db.Documents.AnyAsync(d => d.Status != "REMOVED" && d.Status != "ANNULLED" && d.CaseId == id && d.OwnerStageId != null && d.Versions.Any(v => v.RemovedAtUtc == null), ct))
                    return Results.Conflict(new { code = "OPERATIONS_DOCUMENTATION_PENDING" });
                var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, stage, actor.Value, null, ct);
                if (checklistBlocked is not null) return checklistBlocked;
                await Complete(db, stage, DateTimeOffset.UtcNow, ct);
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.documentation.completed", null,
                    new { evidence = input.Evidence.Trim(), stage.Version });
                if (dynamicRoute is null) QueueFinanceIfReady(db, operation, stages, actor.Value);
                await Changed(db, operation, ct);
                var finance = dynamicRoute is null ? stages.SingleOrDefault(s => s.DepartmentCode == "FINANZAS" && s.Status == "PENDING")?.Id :
                    await OperationsRoutingExecutionStore.QueueFinanceAsync(db, operation, actor.Value, ct);
                if (finance is Guid financeId)
                    await http.RequestServices.GetRequiredService<AssignStageHandler>().HandleAsync(new(id, financeId, actor.Value), ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });
        return app;
    }

    private static Task Lock(OperationsDbContext db, Guid id, CancellationToken ct)
    {
        var key = "operations-workflow-2027:" + id.ToString("N");
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
    }
    private static IResult Conflict() => Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });

    private static void Queue(OperationsDbContext db, OperationsCase operation, OperationsCaseStage stage, Guid actor, Guid? legId = null)
    {
        stage.Status = "PENDING"; stage.Version++;
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.workflow.stage.queued", null,
            new { stage.DepartmentCode, legId, stage.Version });
    }

    internal static async Task Complete(OperationsDbContext db, OperationsCaseStage stage, DateTimeOffset now, CancellationToken ct)
    {
        stage.Status = "COMPLETED"; stage.CompletedAtUtc = now; stage.Version++;
        foreach (var a in await db.StageAssignments.Where(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null).ToListAsync(ct))
            a.ReleasedAtUtc = now;
    }

    internal static void QueueFinanceIfReady(OperationsDbContext db, OperationsCase operation, List<OperationsCaseStage> stages, Guid actor)
    {
        if (stages.Any(s => s.DepartmentCode != "FINANZAS" && s.Status is not ("COMPLETED" or "SKIPPED")) ||
            !stages.Any(s => s.DepartmentCode == "DOCUMENTACION" && s.Status == "COMPLETED") ||
            !OperationsTransportOwnership.TransitSatisfied(operation, stages) ||
            !stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) == operation.DestinationCountryCode && s.Status == "COMPLETED")) return;
        if (stages.Any(s => s.DepartmentCode == "FINANZAS")) return;
        var finance = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "FINANZAS", Status = "PENDING" };
        db.Set<OperationsCaseStage>().Add(finance); stages.Add(finance);
        OperationsAuditWriter.Case(db, operation.Id, finance.Id, actor, "operations.workflow.stage.queued", null,
            new { finance.DepartmentCode });
    }
    internal static async Task Changed(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version, status = operation.Status })));
        await db.SaveChangesAsync(ct);
    }
}
