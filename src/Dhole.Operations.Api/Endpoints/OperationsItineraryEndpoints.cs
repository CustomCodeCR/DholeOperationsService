using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Integrations;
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

public static class OperationsItineraryEndpoints
{
    public sealed record CreateDraft(Guid RequestId, long ExpectedCaseVersion, OperationsItineraryPolicy.LegInput[] Legs, bool ReviseExisting = false);
    public sealed record UpdateEstimates(long ExpectedCaseVersion, long ExpectedLegVersion, string? Etd, string? Eta);

    public sealed record UpdateAirline(long ExpectedCaseVersion, long ExpectedLegVersion,
        [property: System.Text.Json.Serialization.JsonRequired] Guid? AirlineId, Guid StageId);

    private static bool Enabled(IConfiguration config) => config.GetValue<bool>("OperationsItinerary:Enabled");
    private static bool Has(HttpContext http, string scope) => OperationsCaseAccess.HasScope(http.User, scope);
    private static bool CountryGrant(HttpContext http, string country) =>
        Has(http, "operations.destination.all") ||
        (OperationsOriginRouting.Country(country, null) is not null && Has(http, "operations.destination." + country.ToLowerInvariant()));

    // The caller has already passed country and stage access checks. Expose only
    // the stored profile values, not internal evidence or actor identifiers.
    private static Dictionary<string,string> CompletedFields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("fields",out var fields) || fields.ValueKind != JsonValueKind.Object) return [];
            var result = new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var field in fields.EnumerateObject())
                if (field.Value.ValueKind == JsonValueKind.String && field.Value.GetString() is { } value)
                    result[field.Name] = value;
            return result;
        }
        catch (JsonException) { return []; }
    }

    internal static Dictionary<string,string> CurrentDraft(string? json, Guid? profileId, int? version)
    {
        if (string.IsNullOrWhiteSpace(json) || profileId is null || version is null) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("ProfileId", out var id) || !id.TryGetGuid(out var savedId) || savedId != profileId ||
                !root.TryGetProperty("ProfileVersion", out var revision) || !revision.TryGetInt32(out var savedRevision) || savedRevision != version)
                return [];
            return CompletedFields(json);
        }
        catch (JsonException) { return []; }
    }

    private static Dictionary<Guid, (OperationsRoutingExecutionStage Owner, OperationsRoutingExecutionStage Dates)> RoutingLegs(
        IEnumerable<OperationsCaseStage> stages) =>
        stages.OfType<OperationsRoutingExecutionStage>().Where(s => s.Status is "READY" or "IN_PROGRESS" or "COMPLETED" or "PENDING")
            .Select(s => (Stage: s, Plan: JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)))
            .Where(x => x.Plan?.LegId is not null).GroupBy(x => x.Plan!.LegId!.Value)
            .ToDictionary(g => g.Key, g =>
            {
                var ordered = g.OrderBy(x => x.Stage.Sequence).Select(x => x.Stage).ToArray();
                return (ordered.FirstOrDefault(x => x.Kind == OperationsDynamicRoutingPlan.Transversal) ??
                    ordered.FirstOrDefault(x => x.Status is "READY" or "IN_PROGRESS") ??
                    ordered.LastOrDefault(x => x.Status == "COMPLETED") ?? ordered[0], ordered[0]);
            });

    public static IEndpointRouteBuilder MapOperationsItineraryEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        OperationsDynamicRoutingEndpoints.Map(api);
        api.MapGet("/cases/{id:guid}/itinerary", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, OperationsItineraryCatalog catalog, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.view")) return Results.Forbid();
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            if (!Enabled(config)) return Results.Ok(new { caseId = id, caseVersion = operation.Version, enabled = false,
                transit = Array.Empty<object>(), destinations = Array.Empty<object>() });

            var stages = await db.StageInstances.AsNoTracking().Where(s => s.CaseId == id && s.Status != "SKIPPED").ToArrayAsync(ct);
            var routed = RoutingLegs(stages);
            var routedOwners = routed.ToDictionary(x => x.Key, x => x.Value.Owner);
            var dynamicExecution = await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct);
            var authorized = new HashSet<Guid>();
            foreach (var stage in stages)
                if (await access.CanReadStageInstanceAsync(id, stage.Id, http.User, ct))
                    authorized.Add(stage.Id);

            var workflowEnabled = config.GetValue<bool>("OperationsWorkflow2027:Enabled");
            var sharedPlanner = workflowEnabled && await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct);
            var canPrepare = sharedPlanner && Has(http, "dhole.operations.workflow.prepare") && Has(http, "dhole.operations.itinerary.save-draft");
            var editableDestinations = new HashSet<Guid>();
            if (workflowEnabled && Has(http, "operations.destination.update"))
                foreach (var stage in stages.Where(s => authorized.Contains(s.Id) && OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) != null && s.Status is ("READY" or "IN_PROGRESS")))
                    if (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) editableDestinations.Add(stage.Id);
            var editableRouting = new HashSet<Guid>();
            foreach (var owner in routedOwners.Values.DistinctBy(s => s.Id))
                if (authorized.Contains(owner.Id) && await access.CanEditAssignedStageAsync(owner.Id, http.User, ct))
                    editableRouting.Add(owner.Id);
            var documentation = stages.SingleOrDefault(s => s.DepartmentCode == "DOCUMENTACION");
            var canCompleteDocumentation = workflowEnabled && documentation != null && documentation.Status is ("READY" or "IN_PROGRESS") &&
                Has(http, "operations.document.manage") && await access.CanEditAssignedStageAsync(documentation.Id, http.User, ct);
            var editableTransit = new HashSet<Guid>();
            if (Has(http, "operations.transit.read") && Has(http, "operations.transit.update"))
                foreach (var stage in stages.Where(s => authorized.Contains(s.Id) && s.DepartmentCode == "TRANSITO" &&
                    (s.Status is "READY" or "IN_PROGRESS")))
                    if (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) editableTransit.Add(stage.Id);
            var legs = await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == id && x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct);
            foreach (var leg in legs)
            {
                if (!routed.TryGetValue(leg.Id, out var match) || match.Dates.Kind != OperationsDynamicRoutingPlan.Transversal ||
                    JsonSerializer.Deserialize<DynamicRoutingStage>(match.Dates.PlanJson) is not { } facts) continue;
                leg.ActualDepartureAtUtc ??= facts.ActualStart;
                leg.ActualArrivalAtUtc ??= facts.ActualEnd;
                if (leg.ActualArrivalAtUtc.HasValue) leg.Status = "COMPLETED";
                else if (leg.ActualDepartureAtUtc.HasValue && leg.Status == "DRAFT") leg.Status = "IN_PROGRESS";
            }
            var registeredLegIds = legs.Select(l => l.Id).ToHashSet();
            var transversal = stages.OfType<OperationsRoutingExecutionStage>().FirstOrDefault(s =>
                s.Kind == OperationsDynamicRoutingPlan.Transversal && authorized.Contains(s.Id));
            var transversalSegments = new HashSet<Guid>();
            var originSegments = new HashSet<Guid>();
            if (dynamicExecution)
            {
                var saved = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == id)
                    .Select(r => r.PlanJson).SingleAsync(ct);
                if (JsonSerializer.Deserialize<DynamicRoutingPlan>(saved) is { } route)
                {
                    if (transversal is not null) transversalSegments.UnionWith(route.Segments.Select(seg => seg.Id));
                    var origin = stages.OfType<OperationsRoutingExecutionStage>()
                        .FirstOrDefault(s => s.Kind == "ORIGIN" && authorized.Contains(s.Id));
                    if (route.Segments.FirstOrDefault() is { } main && origin is not null)
                        originSegments.Add(main.Id);
                    var additional = route.Segments.Where(seg =>
                            (routed.ContainsKey(seg.Id) || transversalSegments.Contains(seg.Id) || originSegments.Contains(seg.Id)) &&
                            !registeredLegIds.Contains(seg.Id))
                        .Select(seg =>
                        {
                            var (owner, dates) = routed.GetValueOrDefault(seg.Id);
                            var facts = dates is null ? null : JsonSerializer.Deserialize<DynamicRoutingStage>(dates.PlanJson);
                            string Label(Guid location, string country) =>
                                route.Stages.FirstOrDefault(s => s.LocationId == location)?.LocationLabel ?? country;
                            return new OperationsItineraryLeg
                            {
                                Id = seg.Id, CaseId = id, Sequence = seg.Sequence, TransportCode = seg.Transport,
                                FromLocationId = seg.FromLocationId, ToLocationId = seg.ToLocationId,
                                FromCountryCode = seg.FromCountry, ToCountryCode = seg.ToCountry,
                                FromLabel = Label(seg.FromLocationId, seg.FromCountry), ToLabel = Label(seg.ToLocationId, seg.ToCountry),
                                TransitStageId = owner?.Id ?? (originSegments.Contains(seg.Id) ? origin!.Id : transversal!.Id), Version = dates?.Version ?? 0,
                                Status = facts?.ActualEnd is not null ? "COMPLETED" : owner?.Status switch { "COMPLETED" => "COMPLETED", "IN_PROGRESS" => "IN_PROGRESS", _ => "DRAFT" },
                                PlannedDepartureAtUtc = facts?.PlannedStart, PlannedArrivalAtUtc = facts?.PlannedEnd,
                                EstimatedDepartureAtUtc = facts?.EstimatedStart, EstimatedArrivalAtUtc = facts?.EstimatedEnd,
                                ActualDepartureAtUtc = facts?.ActualStart, ActualArrivalAtUtc = facts?.ActualEnd,
                                EstimatedDepartureOffsetMinutes = facts?.EstimatedStartOffsetMinutes,
                                EstimatedArrivalOffsetMinutes = facts?.EstimatedEndOffsetMinutes
                            };
                        });
                    legs = legs.Concat(additional).OrderBy(l => l.Sequence).ToArray();
                }
            }
            var canRevisePlan = !dynamicExecution && canPrepare && Has(http, "dhole.operations.itinerary.save-draft") &&
                legs.Length > 0 && legs.All(OperationsItineraryEditPolicy.CanReviseSharedDraft);
            var actualScope = Has(http, "dhole.operations.itinerary.confirm-actuals");
            var originCompleted = stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED");
            var now = DateTimeOffset.UtcNow;
            var panamaRoute = OperationsPanamaHandoffPolicy.Route(legs);
            var panamaHandoff = OperationsPanamaHandoffPolicy.TransferRecorded(panamaRoute,
                stages.SingleOrDefault(s => s.Id == panamaRoute?.Entry.TransitStageId)?.Status,
                stages.SingleOrDefault(s => s.Id == panamaRoute?.Entry.DestinationStageId && s.DepartmentCode == "PANAMA")?.Status, now);
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            OperationsItineraryCalendarPolicy.SeedMissing(opening, legs);
            var shipment = OperationsWorkflow2027Endpoints.Shipment(operation);
            var regionalHub = OperationsRegionalHubPolicy.IsRoute(legs, shipment);
            Guid OwnerId(OperationsItineraryLeg leg) => routedOwners.GetValueOrDefault(leg.Id)?.Id ??
                OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(leg, legs, regionalHub, now);
            string OwnerDepartment(OperationsItineraryLeg leg) => routedOwners.GetValueOrDefault(leg.Id)?.DepartmentCode ??
                OperationsPanamaHandoffPolicy.EffectiveOwnerDepartment(leg, legs, regionalHub, now);
            bool HubOwns(OperationsItineraryLeg leg) => OwnerDepartment(leg) != "TRANSITO";
            bool CanEditLeg(OperationsItineraryLeg leg) => dynamicExecution ? editableRouting.Contains(OwnerId(leg)) : HubOwns(leg)
                ? workflowEnabled && OperationsWorkflow2027Endpoints.HasHubRoadAccess(http, OwnerDepartment(leg)) &&
                  editableDestinations.Contains(OwnerId(leg)) && stages.Any(s => s.Id == OwnerId(leg) && s.DepartmentCode == OwnerDepartment(leg))
                : editableTransit.Contains(leg.TransitStageId);
            string? ActualBlock(OperationsItineraryLeg leg)
            {
                if (!workflowEnabled) return "OPERATIONS_WORKFLOW_DISABLED";
                if (dynamicExecution) return "ROUTING_USE_DYNAMIC_EXECUTION";
                if (!actualScope || !CanEditLeg(leg) ||
                    operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA")) return "OPERATIONS_ACTUAL_NOT_AUTHORIZED";
                if (leg.ActualDepartureAtUtc.HasValue)
                    return OperationsWorkflow2027Policy.CanArrive(leg.Status, leg.ActualDepartureAtUtc, leg.ActualArrivalAtUtc, now, now)
                        ? null : "OPERATIONS_ARRIVAL_BLOCKED";
                var previous = legs.LastOrDefault(x => x.Sequence < leg.Sequence);
                return OperationsWorkflow2027Policy.DepartureBlockCode(leg.Status, leg.ActualDepartureAtUtc,
                    previous?.ActualArrivalAtUtc, leg.Sequence == 1, previous?.DestinationKind == "NONE" || previous?.DestinationExecutionJson != null,
                    originCompleted, now, now);
            }
            bool CanLinkConsolidation(OperationsItineraryLeg leg) => !dynamicExecution && (CanEditLeg(leg) || sharedPlanner) &&
                (Has(http, "dhole.operations.consolidation-itineraries.link-case") &&
                Has(http, "dhole.operations.consolidation-itineraries.view")) &&
                OperationsConsolidationSchedulePolicy.LegScheduleModality(shipment, leg) != null &&
                leg.Status == "DRAFT" && !leg.ActualDepartureAtUtc.HasValue && !leg.ActualArrivalAtUtc.HasValue;
            // Panama receives only its road leg; no other country's destination profile is exposed.
            bool CanEditEstimate(OperationsItineraryLeg leg) =>
                Has(http, "dhole.operations.itinerary.edit-estimates") &&
                (CanEditLeg(leg) || sharedPlanner && registeredLegIds.Contains(leg.Id)) && leg.Status is not ("COMPLETED" or "CANCELLED") &&
                operation.Status is not ("COMPLETED" or "CANCELLED");
            bool CanEditAirline(OperationsItineraryLeg leg) => !dynamicExecution && leg.TransportCode == "AIR" && CanEditEstimate(leg);
            var (originDeparture, originArrival) = OperationsItineraryCalendarPolicy.OriginLegs(opening, legs);
            var originAirLeg = originDeparture?.TransportCode == "AIR" ? originDeparture : originArrival;
            bool HasOriginAirDetails(OperationsItineraryLeg leg) => leg.TransportCode == "AIR" && leg.Id == originAirLeg?.Id;
            object ProjectLeg(OperationsItineraryLeg x, bool execution) => new {
                    x.Id, x.Sequence, x.TransportCode, x.FromLocationId, x.ToLocationId, x.FromLabel, x.ToLabel,
                    x.FromCountryCode, x.ToCountryCode, x.Status, x.Version,
                    flight = HasOriginAirDetails(x) ? opening["flight"]?.ToString() : null,
                    airConnectionAirportName = HasOriginAirDetails(x) ? opening["airConnectionAirportName"]?.ToString() : null,
                    consolidationScheduleId = execution || sharedPlanner ? x.ConsolidationScheduleId : null, consolidationReference = x.ConsolidationReferenceSnapshot,
                    sharedTransport = x.ConsolidationTransportSnapshotJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(x.ConsolidationTransportSnapshotJson),
                    canLinkConsolidation = (execution || sharedPlanner) && CanLinkConsolidation(x),
                    x.PlannedDepartureAtUtc, x.PlannedArrivalAtUtc, x.EstimatedDepartureAtUtc, x.EstimatedArrivalAtUtc,
                    x.ActualDepartureAtUtc, x.ActualArrivalAtUtc,
                    x.EstimatedDepartureOffsetMinutes, x.EstimatedArrivalOffsetMinutes, x.EstimatedDepartureSource, x.EstimatedArrivalSource,
                    x.TransitStageId,
                    ownerStageId = OwnerId(x),
                    ownerDepartment = OwnerDepartment(x),
                    checklistHandoffRequired = execution && !regionalHub && !(panamaRoute != null && (panamaRoute.Entry.Id == x.Id || HubOwns(x))) && x.DestinationKind != "FINAL" && legs.Where(l => l.TransitStageId == x.TransitStageId && l.Id != x.Id).All(l => l.Status == "COMPLETED"),
                    canConfirmActuals = execution && ActualBlock(x) is null,
                    actualConfirmationBlockCode = execution && x.Status is ("DRAFT" or "IN_PROGRESS") ? ActualBlock(x) : null,
                    canEditEstimates = CanEditEstimate(x),
                    airline = OperationsItineraryAirlines.Read(x, opening, legs),
                    canEditAirline = CanEditAirline(x),
                    estimatedTransit = OperationsOriginTransitDuration.Calculate(OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(x.EstimatedDepartureAtUtc, x.EstimatedDepartureOffsetMinutes)),
                        OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(x.EstimatedArrivalAtUtc, x.EstimatedArrivalOffsetMinutes))),
                    actualTransit = OperationsOriginTransitDuration.Calculate(x.ActualDepartureAtUtc?.ToString("O"), x.ActualArrivalAtUtc?.ToString("O")),
                    arrivalDeviationDays = OperationsTransitMetrics.ArrivalDeviationDays(x.PlannedArrivalAtUtc, x.ActualArrivalAtUtc, x.EstimatedArrivalAtUtc)
                };
            bool CanReadRoutingLeg(OperationsItineraryLeg leg) => transversalSegments.Contains(leg.Id) ||
                originSegments.Contains(leg.Id) || routedOwners.ContainsKey(leg.Id) && authorized.Contains(OwnerId(leg));
            var transit = legs.Where(x => dynamicExecution ? CanReadRoutingLeg(x) : HubOwns(x)
                    ? Has(http, "operations.destination.read") && CountryGrant(http, x.FromCountryCode) &&
                      authorized.Contains(OwnerId(x)) && stages.Any(s => s.Id == OwnerId(x) && s.DepartmentCode == OwnerDepartment(x))
                    : (Has(http, "operations.transit.read") || Has(http, "operations.transit.manage")) &&
                      authorized.Contains(x.TransitStageId) && stages.Any(s => s.Id == x.TransitStageId && s.DepartmentCode == "TRANSITO"))
                .Select(x => ProjectLeg(x, true)).ToArray();
            // Separate shared planning projection: never grants movement, linking or profile access.
            var sharedPlanningLegs = sharedPlanner ? legs.Select(x => ProjectLeg(x, false)).ToArray() : Array.Empty<object>();
            // No full itinerary, other-country location, provider, price or task
            // data is included in the country-specific projection.
            var visibleDestinations = legs.Where(x => !dynamicExecution && x.DestinationStageId.HasValue && (x.DestinationKind is "FINAL" or "ENTRY_TRANSFER") &&
                OperationsItineraryPolicy.CanReadDestination(x.ToCountryCode, Has(http, "operations.destination.read"),
                    CountryGrant(http, x.ToCountryCode), false, authorized.Contains(x.DestinationStageId.Value)) &&
                stages.Any(s => s.Id == x.DestinationStageId && s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(x.ToCountryCode))).ToArray();
            foreach (var leg in visibleDestinations)
            {
                leg.DestinationDraftJson = (await OperationsRelationalRead.LegDestinationAsync(db,id,leg.Id,leg.Version,false,leg.DestinationDraftJson,OperationsRelationalRead.Enabled(config,"Itinerary"),ct)).Payload;
                leg.DestinationExecutionJson = (await OperationsRelationalRead.LegDestinationAsync(db,id,leg.Id,leg.Version,true,leg.DestinationExecutionJson,OperationsRelationalRead.Enabled(config,"Itinerary"),ct)).Payload;
            }
            var destinations = visibleDestinations.Select(x => new { legId = x.Id, x.Sequence, countryCode = x.ToCountryCode, locationId = x.ToLocationId,
                    locationLabel = x.ToLabel, kind = x.DestinationKind, stageId = x.DestinationStageId,
                    stageStatus = stages.Single(s => s.Id == x.DestinationStageId).Status, x.Status, x.Version,
                    x.EstimatedDepartureAtUtc, x.EstimatedDepartureOffsetMinutes, x.EstimatedArrivalAtUtc, x.EstimatedArrivalOffsetMinutes, x.ActualArrivalAtUtc, x.TransportCode, x.DestinationDraftJson,
                    flight = HasOriginAirDetails(x) ? opening["flight"]?.ToString() : null,
                    airConnectionAirportName = HasOriginAirDetails(x) ? opening["airConnectionAirportName"]?.ToString() : null,
                    airline = OperationsItineraryAirlines.Read(x, opening, legs),
                    canEditAirline = x.TransportCode == "AIR" && editableDestinations.Contains(x.DestinationStageId!.Value) &&
                        operation.Status is not ("COMPLETED" or "CANCELLED"),
                    sharedTransport = x.ConsolidationTransportSnapshotJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(x.ConsolidationTransportSnapshotJson), destinationCompleted = x.DestinationExecutionJson != null, completedFields = CompletedFields(x.DestinationExecutionJson) }).ToArray();
            var selections = destinations.Select(x => new OperationsItineraryCatalog.ProfileSelection(x.countryCode, x.kind)).Distinct().ToArray();
            var profiles = await catalog.ResolveProfilesAsync(selections, http.Request.Headers.Authorization.ToString(), ct);
            var sections = destinations.Select(x =>
            {
                var key = new OperationsItineraryCatalog.ProfileSelection(x.countryCode, x.kind);
                var profile = profiles is not null && profiles.TryGetValue(key, out var resolved) ? resolved : null;
                return new { x.legId, x.Sequence, x.countryCode, x.locationId, x.locationLabel, x.kind, x.stageId, x.stageStatus,
                    configurationState = profile?.State ?? "CONFIG_UNAVAILABLE", profileId = profile?.ProfileId,
                    profileVersion = profile?.Version, fields = profile?.Fields ?? Array.Empty<string>(),
                    legStatus = x.Status, legVersion = x.Version, x.EstimatedDepartureAtUtc, x.EstimatedDepartureOffsetMinutes, x.EstimatedArrivalAtUtc, x.EstimatedArrivalOffsetMinutes, x.ActualArrivalAtUtc, x.TransportCode, x.flight, x.airConnectionAirportName, x.airline, x.canEditAirline, x.sharedTransport, x.destinationCompleted, x.completedFields,
                    draftFields = x.destinationCompleted ? new Dictionary<string,string>() : CurrentDraft(x.DestinationDraftJson, profile?.ProfileId, profile?.Version),
                    canComplete = workflowEnabled && editableDestinations.Contains(x.stageId!.Value) && Has(http, "operations.destination.update") &&
                        x.stageStatus is ("READY" or "IN_PROGRESS") && x.Status == "COMPLETED" && !x.destinationCompleted &&
                        profile?.State == "APPROVED_METADATA" };
            }).ToArray();
            // A case-authorized Transit reader needs route continuity even when
            // Panama owns an outgoing leg. This is a read-only summary, not a
            // grant to access destination profiles or mutate another stage.
            var canReadRouteOverview = sharedPlanner || routedOwners.Values.Any(s => authorized.Contains(s.Id)) ||
                (Has(http, "operations.transit.read") && await access.CanReadTrackingStageAsync(id, "TRANSITO", http.User, ct)) ||
                (Has(http, "operations.origin.read") && await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct));
            if (!dynamicExecution && !canReadRouteOverview && Has(http, "operations.destination.read"))
                foreach (var stage in stages)
                    if (OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is string country &&
                        CountryGrant(http, country) && await access.CanReadTrackingStageAsync(id, stage.DepartmentCode, http.User, ct))
                    { canReadRouteOverview = true; break; }
            // Historical cases may have a verified POE identity but no persisted country
            // snapshot. Resolve only that identity; never guess a country from terminal text.
            var entryCountry = opening["entryCountryCode"]?.ToString();
            if (canReadRouteOverview && !OperationsItineraryPolicy.Country(entryCountry) &&
                Guid.TryParse(opening["poeCatalogId"]?.ToString(), out var entryId) && entryId != Guid.Empty)
            {
                var entryLabel = opening["poe"]?.ToString();
                if (string.IsNullOrWhiteSpace(entryLabel) || Guid.TryParse(entryLabel, out _))
                    entryLabel = opening["poeName"]?.ToString();
                var entryAnchors = string.IsNullOrWhiteSpace(entryLabel) || Guid.TryParse(entryLabel, out _)
                    ? Array.Empty<OperationsItineraryPolicy.RouteAnchor>()
                    : new[] { new OperationsItineraryPolicy.RouteAnchor(entryId, "poe", entryLabel, null) };
                var verified = await catalog.ResolveAsync(new[] { entryId }, http.Request.Headers.Authorization.ToString(), ct, entryAnchors);
                if (verified is not null && verified.TryGetValue(entryId, out var location))
                    entryCountry = location.CountryCode;
            }
            var expectedHubRoute = canReadRouteOverview ? OperationsItineraryPolicy.StandardHubCountries(shipment,
                operation.OriginCountryCode, entryCountry, operation.DestinationCountryCode) : null;
            var regionalFcl = shipment == "FCL" && operation.DestinationCountryCode != "CR" &&
                expectedHubRoute is { Length: 3 } && legs.Length == 2 &&
                legs[0].ToCountryCode == "PA" && legs[1].FromCountryCode == "PA" &&
                legs[0].TransportCode == "MARITIME" && legs[1].TransportCode == "ROAD";
            var routeOverview = canReadRouteOverview ? legs.Where(x => !dynamicExecution || sharedPlanner ||
                CanReadRoutingLeg(x)).Select(x => new {
                x.Id, x.Sequence, x.TransportCode, x.FromLabel, x.ToLabel,
                x.FromCountryCode, x.ToCountryCode, x.Status,
                flight = HasOriginAirDetails(x) ? opening["flight"]?.ToString() : null,
                airConnectionAirportName = HasOriginAirDetails(x) ? opening["airConnectionAirportName"]?.ToString() : null,
                fromLocationId = canRevisePlan ? (Guid?)x.FromLocationId : null,
                toLocationId = canRevisePlan ? (Guid?)x.ToLocationId : null,
                destinationServiceLineId = canRevisePlan ? x.DestinationServiceLineId : null,
                consolidationReference = x.ConsolidationReferenceSnapshot,
                sharedTransport = x.ConsolidationTransportSnapshotJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(x.ConsolidationTransportSnapshotJson),
                mblReference = regionalFcl && x.Sequence == 2 ? opening["mblNumber"]?.ToString() : null,
                x.EstimatedDepartureAtUtc, x.EstimatedArrivalAtUtc, x.EstimatedDepartureOffsetMinutes, x.EstimatedArrivalOffsetMinutes,
                x.ActualDepartureAtUtc, x.ActualArrivalAtUtc
            }).Cast<object>().ToArray() : Array.Empty<object>();
            var planningServices = sharedPlanner ? await db.CaseServiceLines.AsNoTracking()
                .Where(s => s.CaseId == id && !s.RequiresPricingReview)
                .Select(s => new { s.Id, s.ServiceCode, s.ServiceName }).ToArrayAsync(ct) : null;
            return Results.Ok(new { caseId = id, caseVersion = operation.Version, enabled = true, workflowEnabled, canPrepare, planningServices,
                canCompleteDocumentation, documentationStageVersion = canCompleteDocumentation ? documentation!.Version : (long?)null,
                transit, sharedPlanningLegs, canRevisePlan, destinations = sections, panamaHandoff, regionalHub, routeOverview, expectedHubRoute });
        });

        api.MapPost("/cases/{id:guid}/itinerary/draft", async (Guid id, CreateDraft input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, OperationsItineraryCatalog catalog, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.save-draft")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_ITINERARY_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.RequestId == Guid.Empty || input.ExpectedCaseVersion < 1 ||
                input.Legs is null || input.Legs.Length is < 1 or > 20 || input.Legs.Any(x => x is null))
                return Results.BadRequest(new { code = "OPERATIONS_ITINERARY_INVALID" });

            var ids = input.Legs.SelectMany(x => new[] { x.FromLocationId, x.ToLocationId }).Distinct().ToArray();
            if (ids.Contains(Guid.Empty)) return Results.BadRequest(new { code = "OPERATIONS_LOCATION_INVALID" });
            // Resolve historical references from the persisted case, never from client-supplied labels.
            var routeSnapshot = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (routeSnapshot is null) return Results.NotFound();
            var saved = OperationsCargoMeasurements.Parse(routeSnapshot.OpeningDataJson);
            var anchors = new List<OperationsItineraryPolicy.RouteAnchor>();
            foreach (var role in new[] { "pol", "poe", "pod" })
            {
                if (!Guid.TryParse(saved[role + "CatalogId"]?.ToString(), out var historic) || !ids.Contains(historic)) continue;
                var label = saved[role]?.ToString();
                if (string.IsNullOrWhiteSpace(label) || Guid.TryParse(label, out _)) label = saved[role + "Name"]?.ToString();
                if (string.IsNullOrWhiteSpace(label) || Guid.TryParse(label, out _)) continue;
                var country = role == "pol" ? routeSnapshot.OriginCountryCode : role == "pod" ? routeSnapshot.DestinationCountryCode : null;
                if (anchors.All(a => a.Id != historic)) anchors.Add(new(historic, role, label, country, saved[role + "CatalogCode"]?.ToString()));
            }
            IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>? locations;
            try { locations = await catalog.ResolveAsync(ids, http.Request.Headers.Authorization.ToString(), ct, anchors.ToArray()); }
            catch (OperationsRouteLocationException ex) { return Results.Conflict(new { code = ex.Message }); }
            if (locations is null) return Results.Conflict(new { code = "OPERATIONS_LOCATION_UNVERIFIED" });
            Guid Canonical(Guid locationId) => locations[locationId].CanonicalId ?? locationId;

            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                if (await OperationsRoutingExecutionStore.HasPlanAsync(db,id,ct)) return Results.Conflict(new {code="ROUTING_USE_DYNAMIC_EXECUTION"});
                var key = "itinerary-draft:" + id.ToString("N");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
                if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                if (operation is null || operation.Status is "COMPLETED" or "CANCELLED") return Results.Forbid();
                if (operation.Version != routeSnapshot.Version) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var validation = OperationsItineraryPolicy.Validate(input.Legs, locations, operation.OriginCountryCode, operation.DestinationCountryCode);
                if (input.Legs.Any(l => Canonical(l.FromLocationId) == Canonical(l.ToLocationId)))
                    return Results.Conflict(new { code = "OPERATIONS_ITINERARY_ROUTE_CONFLICT" });
                if (validation is not null) return Results.BadRequest(new { code = validation });
                // Preserve explicit commercial route anchors. Missing legacy IDs
                // are not inferred from labels and require an explicit draft.
                var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
                var sharedOpening = OperationsOriginDetails.ReadShared(opening);
                var shipment = sharedOpening["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
                var entry = sharedOpening["entryCountryCode"]?.ToString();
                if (Guid.TryParse(opening["poeCatalogId"]?.ToString(), out var verifiedEntry) &&
                    locations.TryGetValue(verifiedEntry, out var entryLocation))
                    entry = entryLocation.CountryCode;
                var hubValidation = OperationsItineraryPolicy.ValidateStandardHubPlan(input.Legs, locations,
                    shipment, operation.OriginCountryCode, entry, operation.DestinationCountryCode);
                if (hubValidation is not null) return Results.Conflict(new { code = hubValidation });
                bool Anchor(string name, Guid actual) => !Guid.TryParse(opening[name]?.ToString(), out var expected) ||
                    expected == Guid.Empty || expected == actual;
                if (!Anchor("polCatalogId", input.Legs[0].FromLocationId) ||
                    !Anchor("podCatalogId", input.Legs[^1].ToLocationId) ||
                    (Guid.TryParse(opening["poeCatalogId"]?.ToString(), out var poe) && poe != Guid.Empty &&
                        !input.Legs.Any(x => x.ToLocationId == poe)))
                    return Results.Conflict(new { code = "OPERATIONS_ITINERARY_ROUTE_CONFLICT" });

                var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.Status != "COMPLETED" && s.Status != "SKIPPED").ToArrayAsync(ct);
                if (stages.Any(s => s.DepartmentCode == "TRANSITO" && TransitTracking.Read(s.TransitTrackingJson).LegacyArrivalAt.HasValue))
                    return Results.Conflict(new { code = "OPERATIONS_LEGACY_ARRIVAL_ALREADY_RECORDED" });
                var sharedPlanner = await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct);
                if (!sharedPlanner) return Results.Forbid();
                foreach (var leg in input.Legs)
                {
                    if (!stages.Any(s => s.Id == leg.TransitStageId && s.DepartmentCode == "TRANSITO") ||
                        !(sharedPlanner || (Has(http, "operations.transit.read") &&
                            (Has(http, "operations.case.update") || Has(http, "operations.case.read-all")) &&
                            await access.CanEditAssignedStageAsync(leg.TransitStageId, http.User, ct)))) return Results.Forbid();
                    if (leg.DestinationStageId.HasValue)
                    {
                        var country = locations[leg.ToLocationId].CountryCode;
                        if (stages.Any(s => s.Id == leg.DestinationStageId && OperationsDestinationCommonPolicy.Read(s.DestinationCommonJson).ContainsKey(OperationsDestinationCommonPolicy.LocalExportKey)))
                            return Results.Conflict(new { code = "OPERATIONS_DESTINATION_SCOPE_INVALID" });
                        if (!stages.Any(s => s.Id == leg.DestinationStageId && s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(country)) ||
                            !(sharedPlanner || (Has(http, "operations.destination.read") && CountryGrant(http, country) &&
                                await access.CanEditAssignedStageAsync(leg.DestinationStageId.Value, http.User, ct)))) return Results.Forbid();
                    }
                    if (leg.DestinationServiceLineId.HasValue && !await db.CaseServiceLines.AsNoTracking().AnyAsync(s =>
                        s.Id == leg.DestinationServiceLineId && s.CaseId == id && !s.RequiresPricingReview, ct))
                        return Results.Conflict(new { code = "OPERATIONS_ITINERARY_SERVICE_UNVERIFIED" });
                }
                var serviceIds = input.Legs.Where(x => x.DestinationServiceLineId.HasValue).Select(x => x.DestinationServiceLineId).ToArray();
                if (serviceIds.Distinct().Count() != serviceIds.Length)
                    return Results.Conflict(new { code = "OPERATIONS_ITINERARY_SERVICE_ALLOCATION_REVIEW" });

                var existing = await db.ItineraryLegs.Where(x => x.CaseId == id && x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct);
                if (existing.Length > 0)
                {
                    // Create-only: exact replay can return existing IDs; never
                    // replace legs referenced by later observations/documents.
                    var same = existing.Length == input.Legs.Length && existing.Zip(input.Legs).All(pair =>
                        pair.First.PlanRequestId == input.RequestId && pair.First.CreatedBy == actor.Value &&
                        pair.First.FromLocationId == Canonical(pair.Second.FromLocationId) && pair.First.ToLocationId == Canonical(pair.Second.ToLocationId) &&
                        pair.First.TransportCode == pair.Second.TransportCode && pair.First.TransitStageId == pair.Second.TransitStageId &&
                        pair.First.DestinationKind == pair.Second.DestinationKind && pair.First.DestinationStageId == pair.Second.DestinationStageId &&
                        pair.First.DestinationServiceLineId == pair.Second.DestinationServiceLineId);
                    if (same) return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = true, legIds = existing.Select(x => x.Id) });
                    if (!input.ReviseExisting) return Results.Conflict(new { code = "OPERATIONS_ITINERARY_ALREADY_EXISTS" });
                    if (!sharedPlanner) return Results.Forbid();
                    if (operation.Version != input.ExpectedCaseVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                    // Keep stable identities and the executed/linked history. Shared
                    // revision is limited to the existing unexecuted stage topology;
                    // changing commercial anchors or executed segments is a separate command.
                    if (existing.Length != input.Legs.Length || !existing.All(OperationsItineraryEditPolicy.CanReviseSharedDraft) ||
                        existing.Zip(input.Legs).Any(pair => pair.First.TransitStageId != pair.Second.TransitStageId ||
                            pair.First.DestinationStageId != pair.Second.DestinationStageId || pair.First.DestinationKind != pair.Second.DestinationKind ||
                            pair.First.FromCountryCode != locations[pair.Second.FromLocationId].CountryCode ||
                            pair.First.ToCountryCode != locations[pair.Second.ToLocationId].CountryCode))
                        return Results.Conflict(new { code = "OPERATIONS_HUB_REPLAN_BLOCKED" });
                    var changed = false;
                    foreach (var (leg, proposal) in existing.Zip(input.Legs))
                    {
                        var from = Canonical(proposal.FromLocationId); var to = Canonical(proposal.ToLocationId);
                        if (leg.FromLocationId == from && leg.ToLocationId == to && leg.TransportCode == proposal.TransportCode &&
                            leg.DestinationServiceLineId == proposal.DestinationServiceLineId) continue;
                        var before = new { leg.FromLocationId, leg.ToLocationId, leg.TransportCode, leg.DestinationServiceLineId, leg.Version };
                        leg.FromLocationId = from; leg.ToLocationId = to;
                        leg.FromLabel = locations[proposal.FromLocationId].Label; leg.ToLabel = locations[proposal.ToLocationId].Label;
                        leg.TransportCode = proposal.TransportCode; leg.DestinationServiceLineId = proposal.DestinationServiceLineId;
                        leg.Version++; changed = true;
                        OperationsAuditWriter.Case(db, id, leg.TransitStageId, actor.Value, "operations.itinerary.shared-plan.revised", before,
                            new { leg.Id, leg.FromLocationId, leg.ToLocationId, leg.TransportCode, leg.DestinationServiceLineId, leg.Version, input.RequestId });
                    }
                    if (!changed) return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = true, legIds = existing.Select(x => x.Id) });
                    operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                        JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
                    await db.SaveChangesAsync(ct);
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { caseId = id, caseVersion = operation.Version, duplicate = false, legIds = existing.Select(x => x.Id) });
                }
                if (operation.Version != input.ExpectedCaseVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
                var now = DateTimeOffset.UtcNow;
                var legs = input.Legs.Select((x, i) => new OperationsItineraryLeg {
                    CaseId = id, PlanRequestId = input.RequestId, Sequence = i + 1, TransportCode = x.TransportCode,
                    FromLocationId = Canonical(x.FromLocationId), ToLocationId = Canonical(x.ToLocationId),
                    FromLabel = locations[x.FromLocationId].Label, ToLabel = locations[x.ToLocationId].Label,
                    FromCountryCode = locations[x.FromLocationId].CountryCode, ToCountryCode = locations[x.ToLocationId].CountryCode,
                    TransitStageId = x.TransitStageId, DestinationKind = x.DestinationKind,
                    DestinationStageId = x.DestinationStageId, DestinationServiceLineId = x.DestinationServiceLineId,
                    CreatedBy = actor.Value, CreatedAtUtc = now
                }).ToArray();
                // A catalog-verified first leg may reuse the already confirmed Origin departure.
                var first = legs[0];
                if (Guid.TryParse(opening["polCatalogId"]?.ToString(), out var pol) && pol == input.Legs[0].FromLocationId &&
                    first.TransportCode == OperationsTransportOwnership.Transport(operation) &&
                    stages.Any(s => s.Id == first.TransitStageId && s.Status is ("READY" or "IN_PROGRESS")))
                {
                    var departure = await (from p in db.OriginProgress.AsNoTracking()
                        join s in db.CaseStages.AsNoTracking() on p.CaseStageId equals s.Id
                        where s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED"
                        select p.ActualDepartureAtUtc).SingleOrDefaultAsync(ct);
                    if (departure.HasValue && departure.Value <= now)
                    {
                        first.ActualDepartureAtUtc = departure;
                        first.Status = "IN_PROGRESS";
                        OperationsAuditWriter.Case(db, id, first.TransitStageId, actor.Value, "operations.itinerary.actual.inherited", null,
                            new { legId = first.Id, actual = departure, source = "CONFIRMED_ORIGIN" });
                    }
                }
                OperationsItineraryCalendarPolicy.SeedMissing(opening, legs);
                db.ItineraryLegs.AddRange(legs);
                operation.Version++; operation.UpdatedAtUtc = now;
                OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.itinerary.draft.created", null,
                    new { requestId = input.RequestId, legIds = legs.Select(x => x.Id), operation.Version,
                        recoveredLocations = locations.Values.Where(l => l.CanonicalId.HasValue).Select(l => new { historicalId = l.Id, l.CanonicalId }) });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Created($"/api/operations/cases/{id}/itinerary", new { caseId = id, caseVersion = operation.Version,
                    duplicate = false, legIds = legs.Select(x => x.Id) });
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" }); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
            { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_RETRY_REQUIRED" }); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01")
            { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_RETRY_REQUIRED" }); }
        });
        // Estimates only: no legacy ACT mutation, stage completion, commercial
        // change or implicit transfer from a date update.
        api.MapPut("/cases/{id:guid}/itinerary/{legId:guid}/airline", async (Guid id, Guid legId,
            UpdateAirline input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            OperationsOpeningCatalogValidator catalog, IConfiguration config, CancellationToken ct) =>
        {
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_ITINERARY_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Has(http, "dhole.operations.itinerary.view") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var legs = await db.ItineraryLegs.Where(x => x.CaseId == id && x.Status != "CANCELLED").ToArrayAsync(ct);
            var leg = legs.SingleOrDefault(x => x.Id == legId && x.TransportCode == "AIR");
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (leg is null || operation is null || operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            var stage = await db.CaseStages.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == id && x.Id == input.StageId, ct);
            var assigned = stage is not null && stage.Status is ("READY" or "IN_PROGRESS") &&
                await access.CanEditAssignedStageAsync(stage.Id, http.User, ct);
            var destination = assigned && config.GetValue<bool>("OperationsWorkflow2027:Enabled") &&
                stage!.Id == leg.DestinationStageId && stage.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(leg.ToCountryCode) &&
                CountryGrant(http, leg.ToCountryCode) && Has(http, "operations.destination.update");
            var transit = assigned && stage!.Id == leg.TransitStageId && stage.DepartmentCode == "TRANSITO" &&
                Has(http, "operations.transit.read") && Has(http, "operations.transit.update");
            var planner = config.GetValue<bool>("OperationsWorkflow2027:Enabled") &&
                await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct);
            if (!destination && !(leg.Status != "COMPLETED" && Has(http, "dhole.operations.itinerary.edit-estimates") &&
                (transit || planner))) return Results.Forbid();
            if (leg.Version != input.ExpectedLegVersion || operation.Version != input.ExpectedCaseVersion)
                return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" });
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            var previous = OperationsItineraryAirlines.Read(leg, opening, legs)?.DeepClone();
            var selection = new JsonObject { ["airlineId"] = input.AirlineId?.ToString("D") };
            var result = await catalog.ApplyOpeningAirlineAsync(selection, "AIR", http.Request.Headers.Authorization.ToString(), ct);
            if (result.ErrorCode is not null)
                return Results.Json(new { code = result.ErrorCode, field = "airlineId" }, statusCode: result.StatusCode);
            OperationsItineraryAirlines.Apply(leg, opening, legs, selection);
            operation.OpeningDataJson = opening.ToJsonString();
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            leg.Version++;
            OperationsAuditWriter.Case(db, id, destination || transit ? input.StageId : null, actor.Value,
                "operations.itinerary.airline.updated", new { legId, airline = previous }, new { legId, airline = selection });
            foreach (var eventName in new[] { "operations.itinerary.changed.v1", "operations.case.updated.v1" })
                db.OutboxMessages.Add(OperationsOutboxFactory.Create(eventName, JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" }); }
            return Results.Ok(new { caseId = id, legId, caseVersion = operation.Version, legVersion = leg.Version });
        });

        api.MapPost("/cases/{id:guid}/itinerary/{legId:guid}/estimates", async (Guid id, Guid legId,
            UpdateEstimates input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.itinerary.edit-estimates")) return Results.Forbid();
            if (!Enabled(config)) return Results.Conflict(new { code = "OPERATIONS_ITINERARY_DISABLED" });
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedLegVersion < 1 ||
                (input.Etd is null && input.Eta is null)) return Results.BadRequest(new { code = "OPERATIONS_ESTIMATES_INVALID" });
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var allLegs = await db.ItineraryLegs.Where(x => x.CaseId == id && x.Status != "CANCELLED").ToArrayAsync(ct);
                var leg = allLegs.SingleOrDefault(x => x.Id == legId);
                var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
                if (operation is null || operation.Status is "CANCELLED" or "COMPLETED" ||
                    leg?.Status is "COMPLETED" or "CANCELLED") return Results.Forbid();
                var route = OperationsPanamaHandoffPolicy.Route(allLegs);
                var now = DateTimeOffset.UtcNow;
                var ordered = allLegs.OrderBy(l=>l.Sequence).ToArray();
                var regionalHub = OperationsRegionalHubPolicy.IsRoute(ordered, OperationsWorkflow2027Endpoints.Shipment(operation));
                var dynamicExecution = await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct);
                var (owner, dates) = dynamicExecution ? RoutingLegs(await db.RoutingExecutionStages
                    .Where(s => s.CaseId == id).ToArrayAsync(ct)).GetValueOrDefault(legId) : default;
                if (leg is null)
                {
                    if (owner is null || dates is null || !await access.CanEditAssignedStageAsync(owner.Id, http.User, ct))
                        return Results.Forbid();
                    if (operation.Version != input.ExpectedCaseVersion || dates.Version != input.ExpectedLegVersion)
                        return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" });
                    var plan = JsonSerializer.Deserialize<DynamicRoutingStage>(dates.PlanJson)!;
                    if (!TryEstimate(input.Etd, plan.EstimatedStart, plan.EstimatedStartOffsetMinutes, out var plannedEtd, out var startOffset) ||
                        !TryEstimate(input.Eta, plan.EstimatedEnd, plan.EstimatedEndOffsetMinutes, out var plannedEta, out var endOffset) ||
                        !OperationsItineraryCalendarPolicy.Valid(OperationsItineraryCalendarPolicy.Date(plannedEtd ?? plan.PlannedStart, startOffset),
                            OperationsItineraryCalendarPolicy.Date(plannedEta ?? plan.PlannedEnd, endOffset)))
                        return Results.BadRequest(new { code = "OPERATIONS_ESTIMATES_INVALID" });
                    var revised = plan with { EstimatedStart = plannedEtd, EstimatedEnd = plannedEta,
                        EstimatedStartOffsetMinutes = startOffset, EstimatedEndOffsetMinutes = endOffset };
                    if (revised == plan)
                        return Results.Ok(new { caseId = id, legId, caseVersion = operation.Version, legVersion = dates.Version, changed = false });
                    dates.PlanJson = JsonSerializer.Serialize(revised);
                    dates.Version++;
                    OperationsAuditWriter.Case(db, id, owner.Id, actor.Value, "operations.itinerary.estimates.updated",
                        new { legId, plan.EstimatedStart, plan.EstimatedEnd }, new { legId, revised.EstimatedStart, revised.EstimatedEnd });
                    await OperationsWorkflow2027Endpoints.Changed(db, operation, ct);
                    await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETD", plan.EstimatedStart?.ToString("O"),
                        revised.EstimatedStart?.ToString("O"), "Itinerario · tramo", ct, legId);
                    await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETA", plan.EstimatedEnd?.ToString("O"),
                        revised.EstimatedEnd?.ToString("O"), "Itinerario · tramo", ct, legId);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { caseId = id, legId, caseVersion = operation.Version, legVersion = dates.Version, changed = true });
                }
                var ownerId = owner?.Id ?? OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(leg, ordered, regionalHub, now);
                var ownerDepartment = owner?.DepartmentCode ?? OperationsPanamaHandoffPolicy.EffectiveOwnerDepartment(leg, ordered, regionalHub, now);
                var ownsExecution = dynamicExecution
                    ? owner is not null && await access.CanEditAssignedStageAsync(owner.Id, http.User, ct)
                    : (ownerDepartment != "TRANSITO" ? config.GetValue<bool>("OperationsWorkflow2027:Enabled") && OperationsWorkflow2027Endpoints.HasHubRoadAccess(http, ownerDepartment) :
                    Has(http, "operations.transit.read") && Has(http, "operations.transit.update")) &&
                    await db.CaseStages.AsNoTracking().AnyAsync(s => s.Id == ownerId && s.CaseId == id &&
                    s.DepartmentCode == ownerDepartment && (s.Status == "READY" || s.Status == "IN_PROGRESS"), ct) &&
                    await access.CanEditAssignedStageAsync(ownerId, http.User, ct);
                var sharedPlanner = config.GetValue<bool>("OperationsWorkflow2027:Enabled") &&
                    operation.Status is ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA") &&
                    await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct);
                if (!ownsExecution && !sharedPlanner) return Results.Forbid();
                if (leg.Version != input.ExpectedLegVersion || operation.Version != input.ExpectedCaseVersion)
                    return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" });
                var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
                // Hydrate legacy dates before validating an independently edited field.
                // Only the selected leg is persisted by this command.
                var (originDeparture, originArrival) = OperationsItineraryCalendarPolicy.OriginLegs(opening, allLegs);
                var currentEtd = leg.EstimatedDepartureAtUtc ?? (originDeparture?.Id == leg.Id ? OperationsItineraryCalendarPolicy.Encode(OperationsItineraryCalendarPolicy.Date(opening["etm"]?.ToString())) : null);
                var currentEta = leg.EstimatedArrivalAtUtc ?? (originArrival?.Id == leg.Id ? OperationsItineraryCalendarPolicy.Encode(OperationsItineraryCalendarPolicy.Date(opening["eta"]?.ToString())) : null);
                if (!TryEstimate(input.Etd, currentEtd, leg.EstimatedDepartureOffsetMinutes, out var etd, out var etdOffset) ||
                    !TryEstimate(input.Eta, currentEta, leg.EstimatedArrivalOffsetMinutes, out var eta, out var etaOffset) ||
                    !OperationsItineraryCalendarPolicy.Valid(OperationsItineraryCalendarPolicy.Date(etd, etdOffset), OperationsItineraryCalendarPolicy.Date(eta, etaOffset)))
                    return Results.BadRequest(new { code = "OPERATIONS_ESTIMATES_INVALID" });
                if (input.Etd is not null && originDeparture?.Id == leg.Id &&
                    await OperationsItinerarySelection.ResolveAsync(db, opening, operation.ModalityCode, operation.CompanyId, ct) is { Etd: { } calendarEtd } &&
                    OperationsItineraryCalendarPolicy.Date(etd, etdOffset) != calendarEtd)
                    return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_ETD_AUTHORITATIVE" });
                // Consolidation-owned planned dates can only be edited on the shared calendar.
                var legSnapshot = leg.ConsolidationTransportSnapshotJson is null ? null : JsonNode.Parse(leg.ConsolidationTransportSnapshotJson);
                var originSnapshot = opening["sharedTransport"];
                bool ConflictsWithSnapshot(JsonNode? snapshot, Guid? scheduleId, string field, DateOnly? requested)
                    => scheduleId.HasValue && snapshot?["scheduleId"]?.ToString() == scheduleId.Value.ToString("D") &&
                       OperationsItineraryCalendarPolicy.Date(snapshot?[field]?.ToString()) is { } owned && owned != requested;
                var originSchedule = await OperationsItinerarySelection.ResolveAsync(db, opening, operation.ModalityCode, operation.CompanyId, ct);
                if (input.Etd is not null && ConflictsWithSnapshot(legSnapshot, leg.ConsolidationScheduleId, "etd", OperationsItineraryCalendarPolicy.Date(etd, etdOffset)) ||
                    input.Eta is not null && ConflictsWithSnapshot(legSnapshot, leg.ConsolidationScheduleId, "eta", OperationsItineraryCalendarPolicy.Date(eta, etaOffset)) ||
                    input.Eta is not null && originArrival?.Id == leg.Id &&
                        ConflictsWithSnapshot(originSnapshot, originSchedule?.Id, "eta", OperationsItineraryCalendarPolicy.Date(eta, etaOffset)))
                    return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_TRANSPORT_AUTHORITATIVE" });
                var originChanged = (input.Etd is not null && originDeparture?.Id == leg.Id && OperationsItineraryCalendarPolicy.Date(opening["etm"]?.ToString()) != OperationsItineraryCalendarPolicy.Date(etd, etdOffset)) ||
                    (input.Eta is not null && originArrival?.Id == leg.Id && OperationsItineraryCalendarPolicy.Date(opening["eta"]?.ToString()) != OperationsItineraryCalendarPolicy.Date(eta, etaOffset));
                if (!originChanged && etd == leg.EstimatedDepartureAtUtc && eta == leg.EstimatedArrivalAtUtc &&
                    etdOffset == leg.EstimatedDepartureOffsetMinutes && etaOffset == leg.EstimatedArrivalOffsetMinutes)
                    return Results.Ok(new { caseId = id, legId, caseVersion = operation.Version, legVersion = leg.Version, changed = false });
                var before = new { leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc,
                    leg.EstimatedDepartureOffsetMinutes, leg.EstimatedArrivalOffsetMinutes,
                    leg.EstimatedDepartureSource, leg.EstimatedArrivalSource, leg.Version };
                if (input.Etd is not null || (leg.EstimatedDepartureAtUtc is null && etd.HasValue))
                {
                    leg.EstimatedDepartureAtUtc = etd; leg.EstimatedDepartureOffsetMinutes = etd.HasValue ? etdOffset ?? (short)0 : null;
                    leg.EstimatedDepartureSource = etd.HasValue ? input.Etd is null ? "ORIGIN" : "MANUAL" : null;
                }
                if (input.Eta is not null || (leg.EstimatedArrivalAtUtc is null && eta.HasValue))
                {
                    leg.EstimatedArrivalAtUtc = eta; leg.EstimatedArrivalOffsetMinutes = eta.HasValue ? etaOffset ?? (short)0 : null;
                    leg.EstimatedArrivalSource = eta.HasValue ? input.Eta is null ? "ORIGIN" : "MANUAL" : null;
                }
                if (originDeparture?.Id == leg.Id && input.Etd is not null)
                    opening["etm"] = OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(etd, etdOffset));
                if (originArrival?.Id == leg.Id && input.Eta is not null)
                    opening["eta"] = OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(eta, etaOffset));
                if (originDeparture?.Id == leg.Id && input.Etd is not null || originArrival?.Id == leg.Id && input.Eta is not null)
                    operation.OpeningDataJson = opening.ToJsonString();
                leg.Version++;
                operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, id, ownerId, actor.Value, "operations.itinerary.estimates.updated", before,
                    new { legId, leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc,
                        leg.EstimatedDepartureOffsetMinutes, leg.EstimatedArrivalOffsetMinutes,
                        leg.EstimatedDepartureSource, leg.EstimatedArrivalSource, leg.Version });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
                if (before.EstimatedDepartureAtUtc != leg.EstimatedDepartureAtUtc)
                    await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETD",
                        before.EstimatedDepartureAtUtc?.ToString("O"), leg.EstimatedDepartureAtUtc?.ToString("O"), "Itinerario · tramo", ct, leg.Id);
                if (before.EstimatedArrivalAtUtc != leg.EstimatedArrivalAtUtc)
                    await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETA",
                        before.EstimatedArrivalAtUtc?.ToString("O"), leg.EstimatedArrivalAtUtc?.ToString("O"), ownerDepartment == "PANAMA" ? "Panamá · tramo" : ownerDepartment == "COSTA_RICA" ? "Costa Rica · tramo" : "Tránsito · tramo", ct, leg.Id);
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, legId, caseVersion = operation.Version, legVersion = leg.Version, changed = true });
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_VERSION_CONFLICT" }); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01")
            { return Results.Conflict(new { code = "OPERATIONS_ITINERARY_RETRY_REQUIRED" }); }
        });
        return app;
    }

    private static bool TryEstimate(string? input, DateTimeOffset? current, short? currentOffset,
        out DateTimeOffset? value, out short? offset)
    {
        value = current; offset = currentOffset;
        if (input is null) return true;
        // Explicit empty clears an estimate; null leaves it untouched.
        if (input.Length == 0) { value = null; offset = null; return true; }
        if (input.Length == 10 && OperationsItineraryCalendarPolicy.Date(input) is { } day)
        {
            value = OperationsItineraryCalendarPolicy.Encode(day); offset = 0; return true;
        }
        if (OperationsOriginTransitDuration.Calculate(input, input).Precision != "INSTANT" ||
            !DateTimeOffset.TryParse(input, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed)) return false;
        value = parsed.ToUniversalTime();
        offset = checked((short)parsed.Offset.TotalMinutes);
        return true;
    }
}
