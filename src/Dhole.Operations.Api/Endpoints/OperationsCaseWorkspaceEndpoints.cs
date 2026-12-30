using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>
/// A single IDTRA workspace. Every action is authorized in the API, not merely in Vue.
/// Does not overwrite Pricing, CRM, or data from another operations department.
/// </summary>
public static class OperationsCaseWorkspaceEndpoints
{
    // Administrative navigation may inspect an unstarted department, but never grants a workflow write.
    public static string DepartmentNavigationLevel(bool administrator, bool canRead, bool canEdit) =>
        canEdit ? "EDITABLE" : administrator || canRead ? "READ_ONLY" : "LOCKED";

    public sealed record UpdateCaseRequest(
        long ExpectedVersion,
        string ModalityCode,
        short Priority,
        decimal ComplexityPoints,
        string? OriginCountryCode,
        string? DestinationCountryCode,
        JsonElement? OpeningData = null, OperationsCargoDetailEndpoints.Edit? Cargo = null, bool OpeningDataPartial = false);

    public sealed record RecoverAcceptedAirRequest(long ExpectedVersion);
    public sealed record UpdateOriginStatusRequest(long ExpectedVersion, string StatusCode);
    public sealed record ConfirmOriginWeightRequest(long ExpectedVersion, decimal Value, string Unit);
    public sealed record UpdateOriginPlanningRequest(long ExpectedVersion, string? Etd, string? Eta, string? ConsolidationReference, string? ClientPoReference = null, string? InvoiceReference = null, string? ConsolidationId = null, int? ConsolidationNumber = null, string? BookingNumber = null, string? BookingConfirmedDate = null, string? ShippingOrderDate = null, Dictionary<string, JsonElement>? OriginDetails = null, Dictionary<string, OperationsOpeningCatalogValidator.OriginRouteSelection>? Route = null, string? Incoterm = null, decimal? ActualWeightValue = null, string? ActualWeightUnit = null, string? ShipmentType = null, string? TransportType = null, Guid? CarrierId = null, Guid? AgentId = null, string? Airline = null, string? ItineraryId = null, string? GcfMode = null, string? GcfValue = null, JsonElement? PickupLocations = null, Guid? PickupServiceId = null, Guid? OriginTeamId = null, Guid? OriginUserId = null, PlannedEquipment[]? Equipment = null, bool GeneralEdit = false, Guid? AssignmentStageId = null, Guid? AssignmentTeamId = null, Guid? AssignmentUserId = null, OperationsCargoDetailEndpoints.Edit? Cargo = null, UpdateOriginStatusRequest? Status = null, string? PreviousInvoiceReference = null, string? RouteCorrectionReason = null, string? OperationType = null);
    public sealed record PlannedEquipment(Guid EquipmentCatalogId, int Quantity);

    public static bool TryExwPickupLocations(JsonElement input, out JsonArray? points)
    {
        points = null;
        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() is < 1 or > 25) return false;
        var result = new JsonArray();
        foreach (var point in input.EnumerateArray())
        {
            if (point.ValueKind != JsonValueKind.Object ||
                !point.TryGetProperty("address", out var address) || address.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(address.GetString()) || address.GetString()!.Trim().Length > 1000 ||
                !point.TryGetProperty("cargoCondition", out var cargo) || cargo.ValueKind != JsonValueKind.String ||
                cargo.GetString() is not ("FiscalCargo" or "NationalizedCargo")) return false;
            bool Coordinate(string key, decimal min, decimal max, out decimal? value)
            {
                value = null;
                if (!point.TryGetProperty(key, out var raw) || raw.ValueKind == JsonValueKind.Null) return true;
                if (raw.ValueKind != JsonValueKind.Number || !raw.TryGetDecimal(out var number) || number < min || number > max) return false;
                value = number;
                return true;
            }
            if (!Coordinate("latitude", -90, 90, out var lat) || !Coordinate("longitude", -180, 180, out var lon) ||
                lat.HasValue != lon.HasValue) return false;
            result.Add(new JsonObject { ["address"] = address.GetString()!.Trim(), ["cargoCondition"] = cargo.GetString(),
                ["latitude"] = lat.HasValue ? JsonValue.Create(lat.Value) : null,
                ["longitude"] = lon.HasValue ? JsonValue.Create(lon.Value) : null });
        }
        points = result;
        return true;
    }

    private static async Task<OperationsOriginProfile.Profile> ResolveOriginProfileAsync(OperationsDbContext db,
        OperationsCase operation, JsonObject data, bool usTeam, bool caldera, CancellationToken ct)
    {
        var shipment = data["shipmentType"]?.ToString() ?? operation.ModalityCode;
        var transport = OperationsOriginTransport.Normalize(data["transportType"]?.ToString(), operation.ModalityCode);
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
            .OrderBy(l => l.Sequence).ToArrayAsync(ct);
        var (departure, arrival) = OperationsItineraryCalendarPolicy.OriginLegs(data, legs);
        var originLeg = arrival ?? departure;
        if (string.IsNullOrWhiteSpace(data["transportType"]?.ToString()) && originLeg is not null && transport != "MULTIMODAL")
            transport = originLeg.TransportCode;
        if (originLeg is null && string.IsNullOrWhiteSpace(data["transportType"]?.ToString()) && shipment == "LCL")
        {
            var quote = await db.AcceptedQuoteSnapshots.AsNoTracking()
                .Where(x => x.CaseId == operation.Id && x.QuoteId == operation.SourceQuoteId && x.AcceptedOptionId == operation.SourceQuoteOptionId)
                .OrderByDescending(x => x.CommercialRevision).Select(x => x.SnapshotJson).FirstOrDefaultAsync(ct);
            if (OperationsCommercialSnapshotReader.Transport(quote) == "AIR") transport = "AIR";
        }
        var usRoadLeg = legs.Any(l => l.TransportCode == "ROAD" && (l.FromCountryCode == "US" || l.ToCountryCode == "US"));
        if (transport == "MULTIMODAL")
        {
            var planJson = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == operation.Id)
                .Select(r => r.PlanJson).SingleOrDefaultAsync(ct);
            var plan = planJson is null ? null : JsonSerializer.Deserialize<DynamicRoutingPlan>(planJson);
            if (plan?.Segments.FirstOrDefault() is { } segment)
            {
                transport = segment.Transport;
                shipment = segment.Shipment ?? shipment;
                usRoadLeg = plan.Segments.Any(l => l.Transport == "ROAD" && (l.FromCountry == "US" || l.ToCountry == "US"));
            }
            else if (originLeg is not null) transport = originLeg.TransportCode;
            if (transport == "AIR") shipment = "AIR";
        }
        var pickup = false;
        if (operation.OriginCountryCode == "US")
        {
            var services = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id)
                .Select(s => new { s.ServiceCode, s.ServiceName }).ToArrayAsync(ct);
            pickup = services.Any(s => OperationsOpeningDraftPolicy.IsPickupService(s.ServiceCode, s.ServiceName));
        }
        var usRoad = usRoadLeg || pickup || transport == "ROAD" &&
            (operation.OriginCountryCode == "US" || operation.DestinationCountryCode == "US");
        return OperationsOriginProfile.Resolve(shipment, transport, usTeam, caldera, unitedStatesRoad: usRoad);
    }

    internal static IQueryable<OperationsCaseStage> OriginStages(OperationsDbContext db, Guid caseId, Guid? stageId)
    {
        var execution = db.RoutingExecutions.Where(r => r.CaseId == caseId && r.State != "PREPARED");
        return db.Set<OperationsCaseStage>().Where(s => s.CaseId == caseId &&
            (!stageId.HasValue || s.Id == stageId.Value) &&
            (s is OperationsRoutingExecutionStage
                ? ((OperationsRoutingExecutionStage)s).Kind == "ORIGIN" &&
                    s.Status != "SUPERSEDED" && s.Status != "SKIPPED" && (stageId.HasValue || execution.Any())
                : s.DepartmentCode == "COORDINACION_ORIGEN" && !execution.Any()));
    }

    private static string NavigationLevel(OperationsRoutingExecutionEndpoints.NavigationStage[] stages) =>
        stages.Any(s => s.CanEdit) ? "EDITABLE" : stages.Length > 0 ? "READ_ONLY" : "LOCKED";

    private static readonly string[] DepartmentTabs =
    [
        "APERTURAS", "COORDINACION_ORIGEN", "DOCUMENTACION", "TRANSITO", "PANAMA", "COSTA_RICA", "FINANZAS"
    ];

    public static IEndpointRouteBuilder MapOperationsCaseWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        OperationsCaseTeamAssociationEndpoints.Map(api);
        OperationsCostCheckEndpoints.Map(api);
        OperationsTransitTrackingEndpoints.Map(api);

        // The backend is authoritative for the visible access levels. An absent
        // department has not been activated; a SKIPPED department is not applicable.
        api.MapGet("/cases/{id:guid}/tabs", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!await access.CanReadCaseNavigationAsync(id, http.User, "dhole.operations.cases.view-tabs", ct)) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            if (!await access.CanReadAsync(id, http.User, ct))
            {
                var stageId = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.DepartmentCode == "DOCUMENTACION" &&
                    s.Status != "SKIPPED" && s.Status != "CANCELLED").Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct);
                return Results.Ok(new { caseId = id, tabs = new[] { new { code = "DOCUMENTACION", stageId,
                    accessLevel = await access.CanWorkDocumentationAsync(id, http.User, ct) ? "EDITABLE" : "READ_ONLY" } } });
            }
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var directNonMaritime = OperationsTransportOwnership.Transport(operation) is ("ROAD" or "AIR") &&
                !await db.ItineraryLegs.AnyAsync(l => l.CaseId == id && l.Status != "CANCELLED", ct);
            var stages = await db.CaseStages.AsNoTracking()
                .Where(x => x.CaseId == id)
                .Select(x => new { x.Id, x.DepartmentCode, x.Status, x.TeamId })
                .ToArrayAsync(ct);
            var canEditSummary = await CanEditApertureAsync(id, actor.Value, http, access, db, ct);
            var tabs = new List<object>
            {
                new { code = "RESUMEN", accessLevel = canEditSummary ? "EDITABLE" : "READ_ONLY" },
                new { code = "QUO", accessLevel = "READ_ONLY" }
            };
            var ownsExecution = await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct);
            var navigation = ownsExecution ? await OperationsRoutingExecutionEndpoints.ReadNavigationAsync(id, db, access, http, ct) : [];
            foreach (var code in ownsExecution ? DepartmentTabs.Append("DESTINO") : DepartmentTabs)
            {
                if (ownsExecution && code is ("COORDINACION_ORIGEN" or "TRANSITO" or "DESTINO" or "PANAMA" or "COSTA_RICA"))
                {
                    var rows = navigation.Where(item => item.Tab == code).ToArray();
                    tabs.Add(new { code, accessLevel = NavigationLevel(rows), ownerDepartment = code,
                        stageId = rows is [var only] ? (Guid?)only.Stage.Id : null });
                    continue;
                }
                var stage = stages.FirstOrDefault(s => s.DepartmentCode == code);
                // Superusuarios can inspect every department even before a stage exists.
                // No write permission is invented for a stage that has not started.
                var level = (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User))
                    ? "READ_ONLY" : "LOCKED";
                if (stage is not null)
                {
                    level = stage.Status == "SKIPPED" &&
                        !OperationsCaseAccess.IsSystemAdministrator(http.User)
                        ? "NOT_APPLICABLE" : "READ_ONLY";
                    var canUpdateDepartment = (code == "COORDINACION_ORIGEN" &&
                        OperationsCaseAccess.HasScope(http.User, "operations.origin.update")) ||
                        (code == "TRANSITO" &&
                        OperationsCaseAccess.HasScope(http.User, "operations.transit.read") &&
                        OperationsCaseAccess.HasScope(http.User, "operations.transit.update"));
                    if (canUpdateDepartment && stage.Status is ("READY" or "IN_PROGRESS") &&
                        await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))
                        level = "EDITABLE";
                }
                if (code is "COORDINACION_ORIGEN" or "TRANSITO")
                {
                    var scopedRead = code == "COORDINACION_ORIGEN"
                        ? OperationsCaseAccess.HasScope(http.User, "operations.origin.read")
                        : OperationsCaseAccess.HasScope(http.User, "operations.transit.read") ||
                          OperationsCaseAccess.HasScope(http.User, "operations.transit.manage");
                    var departmentRead = scopedRead && await access.CanReadTrackingStageAsync(id, code, http.User, ct);
                    if (level != "NOT_APPLICABLE")
                        level = DepartmentNavigationLevel(OperationsCaseAccess.IsSystemAdministrator(http.User),
                            departmentRead, departmentRead && level == "EDITABLE");
                }
                if (code == "DOCUMENTACION")
                    level = DepartmentNavigationLevel(OperationsCaseAccess.IsSystemAdministrator(http.User),
                        await access.IsCaseLeadershipAsync(id, http.User, ct) || await access.IsDocumentationMemberAsync(id, http.User, ct),
                        await access.CanWorkDocumentationAsync(id, http.User, ct));
                if (code is "APERTURAS" or "PANAMA" or "COSTA_RICA" or "FINANZAS")
                    level = DepartmentNavigationLevel(OperationsCaseAccess.IsSystemAdministrator(http.User),
                        stage is not null && await access.CanReadStageInstanceAsync(id, stage.Id, http.User, ct),
                        code == "APERTURAS" && canEditSummary);
                if (code == "TRANSITO" && directNonMaritime)
                {
                    // The section is independent; its authority is the existing Origin assignment.
                    // Never grant maritime Transit scopes or create a second assignment.
                    var owner = stages.FirstOrDefault(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status != "SKIPPED");
                    var canReadOwner = owner is not null && OperationsCaseAccess.HasScope(http.User, "operations.origin.read") &&
                        await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct);
                    var canEditOwner = canReadOwner && owner!.Status is ("READY" or "IN_PROGRESS") &&
                        OperationsCaseAccess.HasScope(http.User, "operations.origin.update") &&
                        await db.OriginProgress.AnyAsync(p => p.CaseStageId == owner.Id && p.ActualDepartureAtUtc != null, ct) &&
                        await access.CanEditAssignedStageAsync(owner.Id, http.User, ct);
                    level = DepartmentNavigationLevel(OperationsCaseAccess.IsSystemAdministrator(http.User), canReadOwner, canEditOwner);
                }
                var ownerDepartment = code == "TRANSITO" && directNonMaritime ? "COORDINACION_ORIGEN" : code;
                var stageId = ownerDepartment == code ? stage?.Id : stages.FirstOrDefault(s => s.DepartmentCode == ownerDepartment && s.Status != "SKIPPED")?.Id;
                tabs.Add(new { code, accessLevel = level, ownerDepartment, stageId = level is "EDITABLE" or "READ_ONLY" ? stageId : null });
            }
            return Results.Ok(new { caseId = id, tabs, canEditGeneral =
                await access.CanEditGeneralCaseAsync(id, http.User, ct) &&
                (ownsExecution ? navigation.Any(s => s.Tab == "COORDINACION_ORIGEN") :
                    stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN")) });
        });

        // Additive navigation contract. The legacy /tabs response remains intact
        // for clients that still render country-specific and Finance tabs.
        // This route exposes access metadata only, never costs or documents.
        api.MapGet("/cases/{id:guid}/tabs/v2", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!await access.CanReadCaseNavigationAsync(id, http.User, "dhole.operations.cases.view-tabs-v2", ct)) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();

            if (!await access.CanReadAsync(id, http.User, ct))
                return Results.Ok(new { caseId = id, contractVersion = 2, tabs = new[] { new { code = "DOCUMENTACION", accessLevel = await access.CanWorkDocumentationAsync(id, http.User, ct) ? "EDITABLE" : "READ_ONLY" } }, destinationStages = Array.Empty<object>(), transitOwnerDepartment = "TRANSITO" });
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var leadership = await access.IsCaseLeadershipAsync(id, http.User, ct);
            var cases = db.Cases.AsNoTracking().Where(c => c.Id == id);
            var stages = await db.CaseStages.AsNoTracking()
                .Where(s => s.CaseId == id && s.Status != "SKIPPED")
                .Select(s => new { s.Id, s.DepartmentCode, s.Status, s.TeamId, s.DestinationCommonJson })
                .ToArrayAsync(ct);

            bool Has(string scope) => OperationsCaseAccess.HasScope(http.User, scope);

            async Task<bool> CanReadDepartment(string code, bool hasPermission)
            {
                if (!hasPermission || !stages.Any(s => s.DepartmentCode == code)) return false;
                if (leadership) return true;
                foreach (var stage in stages.Where(s => s.DepartmentCode == code))
                    if (await access.CanReadStageInstanceAsync(id, stage.Id, http.User, ct)) return true;
                return false;
            }

            var canEditSummary = await CanEditApertureAsync(id, actor.Value, http, access, db, ct);
            var originRead = Has("operations.origin.read") && await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct);
            var originEdit = false;
            if (originRead && OperationsCaseAccess.HasScope(http.User, "operations.origin.update"))
            {
                foreach (var stage in stages.Where(s => s.DepartmentCode == "COORDINACION_ORIGEN" &&
                    s.Status is "READY" or "IN_PROGRESS"))
                {
                    if (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))
                    {
                        originEdit = true;
                        break;
                    }
                }
            }
            var operation = await cases.SingleAsync(ct);
            var directNonMaritime = OperationsTransportOwnership.Transport(operation) is ("ROAD" or "AIR") &&
                !await db.ItineraryLegs.AnyAsync(l => l.CaseId == id && l.Status != "CANCELLED", ct);
            var transitRead = directNonMaritime
                ? Has("operations.origin.read") && await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct)
                : (Has("operations.transit.read") || Has("operations.transit.manage")) &&
                    await access.CanReadTrackingStageAsync(id, "TRANSITO", http.User, ct);
            var transitEdit = false;
            if (directNonMaritime)
                transitEdit = originEdit && await db.OriginProgress.AnyAsync(p => p.ActualDepartureAtUtc != null &&
                    db.CaseStages.Any(s => s.Id == p.CaseStageId && s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN" &&
                        (s.Status == "READY" || s.Status == "IN_PROGRESS")), ct);
            else if (transitRead && Has("operations.transit.read") && Has("operations.transit.update"))
            {
                foreach (var stage in stages.Where(s => s.DepartmentCode == "TRANSITO" &&
                    s.Status is ("READY" or "IN_PROGRESS")))
                {
                    if (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))
                    {
                        transitEdit = true;
                        break;
                    }
                }
            }
            // Legacy country-specific permissions retain their existing reach.
            // New grants require both the action scope and explicit country scope;
            // neither of them bypasses FilterVisibleCases / team membership.
            // Country sections are projected from actual authorized stages, not route labels.
            var destinationStages = new List<object>();
            var podCountry = await cases.Select(c => c.DestinationCountryCode).SingleAsync(ct);
            var transfers = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED" &&
                l.DestinationKind == "ENTRY_TRANSFER" && l.DestinationStageId != null)
                .Select(l => new { l.DestinationStageId, l.ToCountryCode }).ToArrayAsync(ct);
            foreach (var department in stages.Select(s => s.DepartmentCode).Distinct(StringComparer.Ordinal))
            {
                var country = OperationsItineraryPolicy.DestinationCountry(department);
                if (country is null || !stages.Any(s => s.DepartmentCode == department &&
                    OperationsItineraryPolicy.IsDestinationForCase(department, podCountry,
                        transfers.Any(t => t.DestinationStageId == s.Id && t.ToCountryCode == country) ||
                        s.Status != "WAITING_ARRIVAL" && (s.DepartmentCode==OperationsDestinationCommonPolicy.RegionalCrDepartment ? OperationsDestinationCommonPolicy.RegionalCrRoute(operation) : OperationsDestinationCommonPolicy.LocalExport(operation,country)) && OperationsDestinationCommonPolicy.Read(s.DestinationCommonJson).ContainsKey(OperationsDestinationCommonPolicy.LocalExportKey)))) continue;
                var legacy = country == "CR" ? "operations.costa-rica.manage" :
                    country == "PA" ? "operations.panama.manage" : null;
                var permitted = legacy is not null && Has(legacy) ||
                    Has("operations.destination.read") &&
                    (Has("operations.destination." + country.ToLowerInvariant()) || Has("operations.destination.all"));
                if(department==OperationsDestinationCommonPolicy.RegionalCrDepartment)
                    permitted=Has("operations.destination.read") && (Has(OperationsDestinationCommonPolicy.RegionalCrScope)||Has("operations.destination.all"));
                if (!(admin || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) && !await CanReadDepartment(department, permitted)) continue;
                foreach (var stage in stages.Where(s => s.DepartmentCode == department &&
                    OperationsItineraryPolicy.IsDestinationForCase(department, podCountry,
                        transfers.Any(t => t.DestinationStageId == s.Id && t.ToCountryCode == country) ||
                        s.Status != "WAITING_ARRIVAL" && (s.DepartmentCode==OperationsDestinationCommonPolicy.RegionalCrDepartment ? OperationsDestinationCommonPolicy.RegionalCrRoute(operation) : OperationsDestinationCommonPolicy.LocalExport(operation,country)) && OperationsDestinationCommonPolicy.Read(s.DestinationCommonJson).ContainsKey(OperationsDestinationCommonPolicy.LocalExportKey))))
                    if (leadership || await access.CanReadStageInstanceAsync(id, stage.Id, http.User, ct))
                        destinationStages.Add(new { stageId = stage.Id, countryCode = country, stageStatus = stage.Status });
            }

            // Case readers with the final-country grant may preview generic planned rules
            // before a destination team is assigned. This does not grant stage data or writes.
            var finalCountry = OperationsOriginRouting.Country(podCountry, null);
            var destinationPreview = finalCountry != null &&
                OperationsWorkflow2027Policy.SupportedDestination(finalCountry, operation) &&
                leadership;

            // No access to the legacy unfiltered commercial projection is implied.
            // The new QUO view is locked until its resource-scoped contract exists.
            // Destination remains read-only until country/tramo policies exist.
            var ownsExecution = await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct);
            var navigation = ownsExecution ? await OperationsRoutingExecutionEndpoints.ReadNavigationAsync(id, db, access, http, ct) : [];
            if (ownsExecution)
            {
                destinationStages.Clear();
                foreach (var row in navigation.Where(row => row.Tab == "DESTINO"))
                {
                    var country = OperationsItineraryPolicy.DestinationCountry(row.Stage.DepartmentCode) ??
                        JsonSerializer.Deserialize<DynamicRoutingStage>(row.Stage.PlanJson)?.Country;
                    if (country is not null)
                        destinationStages.Add(new { stageId = row.Stage.Id, countryCode = country, stageStatus = row.Stage.Status });
                }
            }

            var tabs = new[]
            {
                new { code = "RESUMEN", accessLevel = canEditSummary ? "EDITABLE" : "READ_ONLY" },
                new { code = "QUO", accessLevel = "LOCKED" },
                new { code = "DOCUMENTACION", accessLevel = DepartmentNavigationLevel(admin, leadership || await access.IsDocumentationMemberAsync(id, http.User, ct), await access.CanWorkDocumentationAsync(id, http.User, ct)) },
                new { code = "COORDINACION_ORIGEN", accessLevel = ownsExecution ? NavigationLevel(navigation.Where(s => s.Tab == "COORDINACION_ORIGEN").ToArray()) : DepartmentNavigationLevel(admin, originRead, operation.Status != "CANCELLED" && originEdit) },
                new { code = "TRANSITO", accessLevel = ownsExecution ? NavigationLevel(navigation.Where(s => s.Tab == "TRANSITO").ToArray()) : DepartmentNavigationLevel(admin, transitRead, operation.Status != "CANCELLED" && transitEdit) },
                new { code = "DESTINO", accessLevel = ownsExecution ? NavigationLevel(navigation.Where(s => s.Tab == "DESTINO").ToArray()) : DepartmentNavigationLevel(admin, destinationStages.Count > 0 || destinationPreview, false) }
            };
            return Results.Ok(new { caseId = id, contractVersion = 2, tabs, destinationStages,
                canEditGeneral = await access.CanEditGeneralCaseAsync(id, http.User, ct) &&
                    (ownsExecution ? navigation.Any(s => s.Tab == "COORDINACION_ORIGEN") :
                        stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN")),
                transitOwnerDepartment = !ownsExecution && directNonMaritime ? "COORDINACION_ORIGEN" : "TRANSITO" });
        });

        // Existing persisted operations data only: no placeholder costs or dummy notes.
        api.MapGet("/cases/{id:guid}/workspace", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, Dhole.Operations.Api.Integrations.OperationsAssignedUserLabels labels, CancellationToken ct) =>
        {
            await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            if (!await access.CanReadCaseNavigationAsync(id, http.User, "dhole.operations.cases.view-workspace", ct)) return Results.Forbid();
            var documentOnly = !await access.CanReadAsync(id, http.User, ct);
            var visibleRoutingIds = new List<Guid>();
            if (!documentOnly)
                foreach (var routingStage in await db.RoutingExecutionStages.AsNoTracking()
                    .Where(s => s.CaseId == id && s.Status != "SUPERSEDED").ToArrayAsync(ct))
                    if (await access.CanAccessRoutingStageAsync(routingStage, http.User, false, ct))
                        visibleRoutingIds.Add(routingStage.Id);
            var stages = await db.StageInstances.AsNoTracking()
                .Where(s => s.CaseId == id && (!documentOnly || s.DepartmentCode == "DOCUMENTACION") &&
                    (!(s is OperationsRoutingExecutionStage) || visibleRoutingIds.Contains(s.Id))).Select(s => new
                {
                    s.Id, s.DepartmentCode, s.Status, s.TeamId,
                    TeamName = db.Teams.Where(t => t.Id == s.TeamId)
                        .Select(t => t.Name).FirstOrDefault(),
                    AssignedUserId = s is OperationsRoutingExecutionStage ? ((OperationsRoutingExecutionStage)s).AssigneeId : db.StageAssignments.Where(a =>
                        a.CaseStageId == s.Id && a.ReleasedAtUtc == null)
                        .Select(a => (Guid?)a.UserId).FirstOrDefault() ??
                        db.ApertureValidations.Where(v => v.CaseStageId == s.Id && v.Status == "PENDING")
                            .OrderBy(v => v.Slot).Select(v => (Guid?)v.UserId).FirstOrDefault(),
                    AssignedAtUtc = db.StageAssignments.Where(a =>
                        a.CaseStageId == s.Id && a.ReleasedAtUtc == null)
                        .Select(a => (DateTimeOffset?)a.AssignedAtUtc).FirstOrDefault(),
                    SupervisorUserIds = db.TeamMembers.Where(m => m.TeamId == s.TeamId &&
                        m.IsSupervisor && m.IsAvailable)
                        .Select(m => m.UserId).ToArray(),
                    s.StartedAtUtc, s.CompletedAtUtc
                }).ToArrayAsync(ct);
            // Aperturas uses dual reviewers, not a single stage assignee.
            // Include their identities only after case-level authorization.
            var validators = await db.ApertureValidations.AsNoTracking()
                .Where(v => v.CaseStage.CaseId == id && !documentOnly)
                .OrderBy(v => v.Slot)
                .Select(v => new { v.CaseStageId, v.UserId, v.Slot, v.Status,
                    v.AssignedAtUtc, v.ReviewedAtUtc }).ToArrayAsync(ct);
            var quotes = await db.CaseQuoteLinks.AsNoTracking()
                .Where(q => q.CaseId == id && !documentOnly)
                .OrderByDescending(q => q.IsPrimary)
                .Select(q => new { q.Id, q.QuoteId, q.QuoteOptionId, q.QuoteNumber,
                    q.Status, q.IsPrimary, q.SnapshotVersion, q.LinkedAtUtc })
                .ToArrayAsync(ct);
            var milestones = await db.CaseMilestones.AsNoTracking()
                .Where(m => m.CaseId == id && !documentOnly && (m.CaseStageId == null ||
                    !db.RoutingExecutionStages.Any(s => s.Id == m.CaseStageId) ||
                    visibleRoutingIds.Contains(m.CaseStageId.Value))).OrderBy(m => m.PlannedAtUtc)
                .Select(m => new { m.Id, m.CaseStageId, m.MilestoneCode, m.Title,
                    m.Status, m.PlannedAtUtc, m.ActualAtUtc }).ToArrayAsync(ct);
            var taskPermissions = await OperationsCollaborationEndpoints.Permissions(id,http,access,db,ct);
            var taskTeamIds = taskPermissions.Where(t => t.CanFollow).Select(t => t.Id).ToArray();
            var readableStageIds = new List<Guid>();
            foreach (var stage in stages)
                if (await access.CanReadStageInstanceAsync(id,stage.Id,http.User,ct)) readableStageIds.Add(stage.Id);
            var retired = OperationsChecklistPolicy.RetiredRuleCodes;
            var tasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == id && (t.RuleCode == null || !retired.Contains(t.RuleCode)) &&
                    (!documentOnly || db.CaseStages.Any(ds => ds.Id == t.CaseStageId && ds.DepartmentCode == "DOCUMENTACION")) &&
                    (t.CaseStageId.HasValue && readableStageIds.Contains(t.CaseStageId.Value) &&
                     (!t.OwnerTeamId.HasValue || taskTeamIds.Contains(t.OwnerTeamId.Value)) ||
                     t.CaseStageId == null && t.OwnerTeamId.HasValue && taskTeamIds.Contains(t.OwnerTeamId.Value)))
                .OrderBy(t => t.DueAtUtc)
                .Select(t => new { t.Id, t.CaseStageId, t.Title, t.Details,
                    t.Status, t.Priority, t.AssignedUserId, t.DueAtUtc,
                    t.CompletedAtUtc }).ToArrayAsync(ct);
            var acceptedSnapshot = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(x => x.CaseId == id)
                .OrderByDescending(x => x.CommercialRevision)
                .Select(x => new { x.SnapshotJson, x.RecoveredDocumentStorageIds }).FirstOrDefaultAsync(ct);
            var snapshotJson = acceptedSnapshot?.SnapshotJson;
            var commercialReference = documentOnly ? null : await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            var commercialData = OperationsCommercialSnapshotReader.Summary(commercialReference?.SnapshotJson);
            var cargoOperation = documentOnly ? null : await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            var cargoHasLines = OperationsCargoDetail.Read(cargoOperation?.CargoDetailJson) is { Lines.Length: > 0 };
            var cargoTotals = cargoOperation is null ? null : OperationsCargoDetailEndpoints.WorkspaceTotals(cargoOperation);
            var quoteDocumentStorageIds = OperationsQuoteDocumentReferences.Read(snapshotJson)
                .Concat(acceptedSnapshot?.RecoveredDocumentStorageIds ?? []).Distinct().ToArray();
            // Related IDTRAs share a confirmed QUO, customer and company.
            // Apply the same visibility predicate as list, REST and SignalR.
            var currentCase = await db.Cases.AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.CompanyId, c.AccountId, c.SourceQuoteId, c.Version }).SingleAsync(ct);
            var currentQuoteLinks = OperationsCaseListFilters.CurrentQuoteLinks(db);
            var quoteIds = await currentQuoteLinks.Where(q => q.CaseId == id && !documentOnly)
                .Select(q => q.QuoteId).Distinct().ToArrayAsync(ct);
            var company = OperationsCaseAccess.IsSystemAdministrator(http.User) ? null
                : await access.ResolveCompanyIdAsync(http.User, ct);
            var relatedCases = await access.FilterVisibleCases(db.Cases.AsNoTracking()
                .Where(c => !documentOnly && c.Id != id && c.CompanyId == currentCase.CompanyId &&
                    c.AccountId == currentCase.AccountId &&
                    currentQuoteLinks.Any(q => q.CaseId == c.Id && quoteIds.Contains(q.QuoteId))),
                http.User, company)
                .OrderBy(c => c.Idtra).Select(c => new { c.Id, c.Idtra, c.Status, c.ModalityCode })
                .ToArrayAsync(ct);
            var responsibility = documentOnly ? null : await OperationsCaseListFilters.Project(
                db.Cases.AsNoTracking().Where(c => c.Id == id), db).SingleAsync(ct);
            var currentStageId = stages.Any(s => s.Id == responsibility?.StageId) ? responsibility?.StageId : null;
            var assignmentTeams = new Dictionary<Guid, object>();
            if (!documentOnly && OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage") &&
                !await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, id, ct))
            {
                var leadership = await access.IsCaseLeadershipAsync(id, http.User, ct);
                var teamOptions = await db.Teams.AsNoTracking()
                    .Where(t => t.CompanyId == currentCase.CompanyId && t.IsActive)
                    .OrderBy(t => t.Name).Select(t => new { t.Id, t.Name, t.DepartmentCode }).ToArrayAsync(ct);
                foreach (var stage in stages.Where(s => (s.Id == currentStageId || s.DepartmentCode == "COORDINACION_ORIGEN") &&
                    s.DepartmentCode != "APERTURAS" && s.Status is ("READY" or "IN_PROGRESS")))
                {
                    if (!leadership && !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) continue;
                    assignmentTeams[stage.Id] = teamOptions.Where(t => t.DepartmentCode == stage.DepartmentCode &&
                        !OperationsOriginRouting.IsLegacyTransitTeam(t.DepartmentCode, t.Name)).ToArray();
                }
            }
            var routeSummary = cargoOperation is null ? null :
                await OperationsRouteSummary.ReadAsync(db, cargoOperation, http.RequestServices, ct);
            await snapshot.CommitAsync(ct);
            var people = await labels.ReadAsync(validators.Select(v => v.UserId)
                .Concat(stages.Where(s => s.AssignedUserId.HasValue).Select(s => s.AssignedUserId!.Value))
                .Concat(stages.SelectMany(s => s.SupervisorUserIds)), ct);
            return Results.Ok(new { caseId = id, caseVersion = currentCase.Version, currentStageId, stages, assignmentTeams, summaryStages = routeSummary?.Stages, summaryLegs = routeSummary?.Legs ?? [], validators, quotes, milestones, tasks, commercialData, cargoTotals, cargoHasLines, quoteDocumentStorageIds, people, relatedCases });
        });

        api.MapGet("/cases/{id:guid}/commercial/quote-reference", async (
            Guid id, long caseVersion, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.costs.view") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.cost.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.finance.manage") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();

            var bindings = await (from operation in db.Cases.AsNoTracking()
                join link in OperationsCaseListFilters.CurrentQuoteLinks(db) on operation.Id equals link.CaseId
                where operation.Id == id && link.IsPrimary && link.QuoteId == operation.SourceQuoteId &&
                    link.QuoteOptionId != null && link.QuoteOptionId == operation.SourceQuoteOptionId
                select new { caseId = operation.Id, caseVersion = operation.Version, link.QuoteId,
                    optionId = link.QuoteOptionId, revision = link.SnapshotVersion,
                    acceptedSnapshot = db.AcceptedQuoteSnapshots.AsNoTracking()
                        .Where(item => item.CaseId == id && item.QuoteId == link.QuoteId &&
                            item.AcceptedOptionId == link.QuoteOptionId && item.CommercialRevision == link.SnapshotVersion)
                        .Select(item => item.SnapshotJson).FirstOrDefault() })
                .Take(2).ToArrayAsync(ct);
            if (bindings is not [var binding] || binding.revision < 1) return Results.NotFound();
            if (binding.caseVersion != caseVersion) return Results.Conflict();
            JsonElement? acceptedLines = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(binding.acceptedSnapshot))
                {
                    using var document = JsonDocument.Parse(binding.acceptedSnapshot);
                    if (document.RootElement.ValueKind == JsonValueKind.Object &&
                        document.RootElement.TryGetProperty("costLines", out var lines) && lines.ValueKind == JsonValueKind.Array)
                        acceptedLines = lines.Clone();
                }
            }
            catch (JsonException) { /* Pricing can read its retained revision without acceptance evidence. */ }

            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(new { binding.caseId, binding.caseVersion, binding.QuoteId, binding.optionId,
                binding.revision, acceptedLines });
        });

        // Provisional read-only Origin cost contract. The legacy contract remains
        // until departmental allocations, historical access and the full v2 UI are ready.
        api.MapGet("/cases/{id:guid}/commercial/costs/v2", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.costs.view-origin")) return Results.Forbid();
            if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.origin.read") ||
                !await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct)) return Results.Forbid();

            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = admin ? null : await access.ResolveCompanyIdAsync(http.User, ct);
            var cases = db.Cases.AsNoTracking().Where(c => c.Id == id);
            if (!await access.FilterVisibleCases(cases, http.User, company,
                department: "COORDINACION_ORIGEN").AnyAsync(ct)) return Results.Forbid();

            var operation = await cases.SingleOrDefaultAsync(ct);
            if (operation is null) return Results.NotFound();
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            if (snapshot is null)
                return Results.Ok(new { caseId = id, state = "NO_SNAPSHOT",
                    items = Array.Empty<OperationsCommercialSnapshotReader.OperationalCost>() });

            // No assumed allocation across several IDTRAs or multimodal legs.
            // The snapshot is authoritative only for the accepted option of this case.
            if (operation.SourceQuoteId != snapshot.QuoteId ||
                operation.SourceQuoteOptionId != snapshot.AcceptedOptionId ||
                operation.ModalityCode.Equals("MULTIMODAL", StringComparison.OrdinalIgnoreCase) ||
                !OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra) ||
                await db.Cases.AsNoTracking().AnyAsync(c => c.Id != id &&
                    (c.SourceQuoteId == snapshot.QuoteId || c.SourceQuoteOptionId == snapshot.AcceptedOptionId), ct) ||
                await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l => l.CaseId != id &&
                    (l.QuoteId == snapshot.QuoteId || l.QuoteOptionId == snapshot.AcceptedOptionId), ct))
                return Results.Ok(new { caseId = id, state = "ALLOCATION_REVIEW_REQUIRED",
                    items = Array.Empty<OperationsCommercialSnapshotReader.OperationalCost>() });

            // Ownership must be explicitly configured by a trusted administrator,
            // per immutable snapshot. Missing configuration never grants access.
            var allowed = configuration.GetSection($"Operations:CostOwnership:Origin:{snapshot.Id:D}")
                .GetChildren().Select(x => Guid.TryParse(x.Value, out var lineId) ? lineId : Guid.Empty)
                .Where(lineId => lineId != Guid.Empty).ToHashSet();
            var items = OperationsCommercialSnapshotReader.OriginCosts(snapshot.SnapshotJson, allowed);
            return Results.Ok(new { caseId = id,
                state = items.Count == 0 ? "OWNERSHIP_REVIEW_REQUIRED" : "READ_ONLY",
                quoteId = snapshot.QuoteId, acceptedOptionId = snapshot.AcceptedOptionId,
                commercialRevision = snapshot.CommercialRevision, items });
        });

        api.MapGet("/cases/{id:guid}/commercial/costs", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.costs.view")) return Results.Forbid();
            if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            // Cost visibility does not imply permission to see customer sale values.
            var canSeeSale = OperationsCaseAccess.HasScope(http.User, "operations.finance.manage");
            var costs = await db.CaseQuoteCosts.AsNoTracking()
                .Where(c => c.QuoteLink.CaseId == id)
                .Select(c => new { c.Id, c.CostCode, c.Description,
                    c.SupplierName, c.CurrencyCode, c.CostAmount,
                    SaleAmount = canSeeSale ? (decimal?)c.SaleAmount : null,
                    c.CapturedAtUtc }).ToArrayAsync(ct);
            var costReference = await OperationsCostRevisionReference.LoadAsync(db, id, ct);
            var snapshotJson = costReference?.SnapshotJson;
            var snapshotItems = OperationsCommercialSnapshotReader.Costs(snapshotJson, canSeeSale);
            return Results.Ok(new { caseId = id, items = costs, snapshotItems,
                costReferenceRevision = costReference?.CommercialRevision,
                conditions = canSeeSale ? OperationsCommercialSnapshotReader.Conditions(snapshotJson) : null });
        });

        // A deliberately invoked recovery, not a bulk migration or a replay side effect.
        // An accepted snapshot and exact active airport catalog identities are mandatory.
        api.MapPost("/cases/{id:guid}/aperture/recover-accepted-air", async (
            Guid id, RecoverAcceptedAirRequest request, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, OperationsOpeningCatalogValidator catalog, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await CanEditApertureAsync(id, actor.Value, http, access, db, ct)) return Results.Forbid();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = (await db.Cases.FromSqlInterpolated(
                $"SELECT * FROM operations.operations_cases WHERE id={id} FOR UPDATE").ToListAsync(ct)).SingleOrDefault();
            if (operation is null) return Results.NotFound();
            if (operation.ApertureType != "AUTOMATIC" ||
                operation.Status is not ("PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS") ||
                operation.ModalityCode is not ("AIR" or "LCL"))
                return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_NOT_ELIGIBLE" });
            var snapshot = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == id, ct);
            if (snapshot is null || operation.SourceQuoteId != snapshot.QuoteId || operation.SourceQuoteOptionId != snapshot.AcceptedOptionId)
                return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_QUOTE_REQUIRED" });
            using var document = JsonDocument.Parse(snapshot.SnapshotJson);
            var quote = document.RootElement;
            if (!quote.TryGetProperty("quoteNumber", out var number) || number.ValueKind != JsonValueKind.String ||
                !quote.TryGetProperty("crmAccountId", out var account) || account.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(account.GetString(), out var accountId) || accountId != operation.AccountId ||
                !await db.CaseQuoteLinks.AnyAsync(x => x.CaseId == id && x.IsPrimary && x.Status == "ACCEPTED" &&
                    x.QuoteId == snapshot.QuoteId && x.QuoteOptionId == snapshot.AcceptedOptionId &&
                    x.SnapshotVersion == snapshot.CommercialRevision && x.QuoteNumber == number.GetString(), ct) ||
                !quote.TryGetProperty("shipmentMode", out var mode) || mode.ValueKind != JsonValueKind.String ||
                mode.GetString()?.ToUpperInvariant() is not ("LCL" or "AIR" or "AIRCONSOL") ||
                OperationsOriginTransport.Normalize(OperationsOriginTransport.QuotedTransport(quote), mode.GetString()) != "AIR")
                return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_QUOTE_REQUIRED" });
            var previous = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            if (operation.ModalityCode == "AIR" && previous["transportType"]?.ToString() == "AIR" &&
                previous["shipmentType"]?.ToString() == "AIR")
                return Results.Ok(new { operation.Id, operation.Version, operation.UpdatedAtUtc, recovered = false });
            if (operation.Version != request.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
            // Never move executed stages, physical equipment or shared itineraries.
            if (await db.CaseStages.AnyAsync(x => x.CaseId == id && x.DepartmentCode == "COORDINACION_ORIGEN" && x.Status != "PENDING", ct) ||
                await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED", ct) ||
                await db.CaseEquipmentLines.AnyAsync(x => x.CaseId == id, ct) ||
                previous["equipment"] is JsonArray { Count: > 0 } || previous["equipmentUnits"] is JsonArray { Count: > 0 } ||
                new[] { "consolidationId", "consolidationReference", "sharedItineraryId", "externalConsolidationReference", "consolidationNumber" }
                    .Any(key => !string.IsNullOrWhiteSpace(previous[key]?.ToString()) && previous[key]?.ToString() != "0" &&
                        previous[key]?.ToString() != Guid.Empty.ToString()))
                return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_EXECUTION_REVIEW_REQUIRED" });
            JsonObject incoming;
            OperationsCargoDetail.Detail? cargo;
            try
            {
                incoming = OperationsCaseStore.RecoverAcceptedAirOpening(previous, quote);
                cargo = OperationsCargoDetail.ReclassifyLooseAir(OperationsCargoDetail.Read(operation.CargoDetailJson));
            }
            catch (ArgumentException)
            { return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_DATA_REVIEW_REQUIRED" }); }
            var countries = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in new[] { "pol", "poe" })
            {
                if (!Guid.TryParse(incoming[field + "CatalogId"]?.ToString(), out var terminalId))
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID", field });
                var verified = await catalog.ValidateOriginRouteAsync(field,
                    new(terminalId, incoming[field + "CatalogCode"]?.ToString() ?? "", incoming[field]?.ToString() ?? ""),
                    "APT", http.Request.Headers.Authorization.ToString(), ct);
                if (verified.ErrorCode is not null || verified.CountryCode is null)
                    return Results.Json(new { code = verified.ErrorCode ?? "OPERATIONS_ORIGIN_ROUTE_COUNTRY_UNVERIFIED", field },
                        statusCode: verified.ErrorCode is null ? 400 : verified.StatusCode);
                countries[field] = verified.CountryCode;
            }
            if (OperationsOriginTransport.IsMaritimeIncoterm(incoming["incoterm"]?.ToString()))
                return Results.Conflict(new { code = "OPERATIONS_ORIGIN_INCOTERM_INVALID" });
            var before = new { operation.ModalityCode, operation.OpeningDataJson, operation.CargoDetailJson,
                operation.OriginCountryCode, operation.DestinationCountryCode, operation.Version };
            operation.ModalityCode = "AIR";
            OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, incoming, "AIR", countries);
            operation.OpeningDataJson = incoming.ToJsonString();
            if (cargo is not null) operation.CargoDetailJson = JsonSerializer.Serialize(cargo);
            operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.aperture.accepted-air.recovered", before,
                new { operation.ModalityCode, operation.OpeningDataJson, operation.CargoDetailJson,
                    operation.OriginCountryCode, operation.DestinationCountryCode, operation.Version, snapshot.Id, snapshot.QuoteId });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            if (cargo is not null)
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.cargo.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Ok(new { operation.Id, operation.Version, operation.UpdatedAtUtc, recovered = true });
        });

        // Editing is intentionally limited to mutable opening metadata. The accepted
        // commercial snapshot, CRM executive and validated workflow are immutable here.
        api.MapPatch("/cases/{id:guid}", async (
            Guid id, UpdateCaseRequest request, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, OperationsCrmAccountResolver crm, OperationsOpeningCatalogValidator catalog, IHttpClientFactory clients, IConfiguration configuration, OperationsItineraryCatalog itineraryCatalog, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await CanEditApertureAsync(
                    id, actor.Value, http, access, db, ct)) return Results.Forbid();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var modality = request.ModalityCode?.Trim().ToUpperInvariant();
            var origin = NormalizeIso(request.OriginCountryCode);
            var destination = NormalizeIso(request.DestinationCountryCode);
            if (modality is not ("FCL" or "LCL" or "FTL" or "LTL" or "AIR" or "AIRCONSOL" or "MULTIMODAL") ||
                request.Priority is < 1 or > 5 ||
                request.ComplexityPoints is < 0.5m or > 1000m ||
                !ValidIso(origin) || !ValidIso(destination))
                return Results.BadRequest(new { code = "OPERATIONS_CASE_FIELDS_INVALID" });

            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
            if (operation is null) return Results.NotFound();
            if (operation.Version != request.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT",
                    currentVersion = operation.Version });
            if (operation.Status is not ("DRAFT" or "PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS"))
                return Results.Conflict(new { code = "OPERATIONS_CASE_ALREADY_VALIDATED" });

            var before = new { operation.ModalityCode, operation.Priority,
                operation.ComplexityPoints, operation.OriginCountryCode,
                operation.DestinationCountryCode, operation.OpeningDataJson, operation.CargoDetailJson, operation.Version };
            var persistedCargo = OperationsCargoDetail.Read(operation.CargoDetailJson);
            var reclassifiedCargo = false;
            if (operation.ModalityCode != modality && persistedCargo is not null)
            {
                if (operation.ModalityCode != "LCL" || modality != "AIR" || request.Cargo is not null)
                    return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_RECLASSIFICATION_REQUIRED" });
                try { operation.CargoDetailJson = JsonSerializer.Serialize(OperationsCargoDetail.ReclassifyLooseAir(persistedCargo)); reclassifiedCargo = true; }
                catch (ArgumentException) { return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_RECLASSIFICATION_REQUIRED" }); }
            }
            operation.ModalityCode = modality;
            operation.Priority = request.Priority;
            operation.ComplexityPoints = request.ComplexityPoints;
            operation.OriginCountryCode = origin;
            operation.DestinationCountryCode = destination;
            if (!request.OpeningData.HasValue && (before.ModalityCode != modality || before.OriginCountryCode != origin ||
                before.DestinationCountryCode != destination))
                return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID" });
            if (request.OpeningData.HasValue)
            {
                if (request.OpeningData.Value.ValueKind != JsonValueKind.Object ||
                    request.OpeningData.Value.GetRawText().Length > 65536)
                    return Results.BadRequest(new { code = "OPERATIONS_OPENING_DATA_INVALID" });
                try
                {
                    var submitted = OperationsCargoMeasurements.Parse(request.OpeningData.Value.GetRawText());
                    var previous = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
                    var incoming = request.OpeningDataPartial ? (JsonObject)previous.DeepClone() : (JsonObject)submitted.DeepClone();
                    if (request.OpeningDataPartial)
                        foreach (var (field,value) in submitted) incoming[field]=value?.DeepClone();
                    OperationsCargoMeasurements.PreserveOriginFields(incoming, previous);
                    // Administrative identity is owned by the dedicated customer change command.
                    OperationsCustomerChangePolicy.PreserveIdentity(incoming, previous);
                    var openingTransport = OperationsOriginTransport.Normalize(incoming["transportType"]?.ToString(), incoming["shipmentType"]?.ToString() ?? modality);
                    if (before.ModalityCode != modality || submitted.ContainsKey("transportType") || submitted.ContainsKey("shipmentType"))
                    {
                        var shipment = incoming["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? modality;
                        if (!OperationsOriginTransport.IsValid(openingTransport, shipment) ||
                            OperationsOriginTransport.Modality(openingTransport, shipment) != modality)
                            return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_TRANSPORT_INVALID" });
                        if (before.ModalityCode != modality && openingTransport == "AIR" &&
                            (await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED", ct) ||
                             await db.CaseEquipmentLines.AnyAsync(x => x.CaseId == id, ct)))
                            return Results.Conflict(new { code = "OPERATIONS_AIR_RECOVERY_EXECUTION_REVIEW_REQUIRED" });
                        incoming["transportType"] = openingTransport;
                        incoming["shipmentType"] = shipment;
                        if (openingTransport == "AIR" && OperationsOriginTransport.IsMaritimeIncoterm(incoming["incoterm"]?.ToString()))
                            return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_INCOTERM_INVALID" });
                    }
                    if (submitted.TryGetPropertyValue("airlineId", out var airlineId) &&
                        !JsonNode.DeepEquals(previous["airlineId"], airlineId))
                    {
                        incoming["airlineId"] = airlineId?.DeepClone();
                        var airline = await catalog.ApplyOpeningAirlineAsync(incoming, openingTransport,
                            http.Request.Headers.Authorization.ToString(), ct);
                        if (airline.ErrorCode is not null)
                            return Results.Json(new { code = airline.ErrorCode, field = "airlineId" }, statusCode: airline.StatusCode);
                    }
                    else if (previous["airlineId"] is not null)
                        incoming["airline"] = previous["airline"]?.DeepClone();
                    var verifiedCountries = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var field in new[] { "pol", "poe", "pod" })
                    {
                        if (string.IsNullOrWhiteSpace(incoming[field]?.ToString())) continue;
                        var changedRoute = !JsonNode.DeepEquals(previous[field], incoming[field]) ||
                            !JsonNode.DeepEquals(previous[field + "CatalogId"], incoming[field + "CatalogId"]) ||
                            before.ModalityCode != modality || before.OriginCountryCode != origin || before.DestinationCountryCode != destination;
                        if (!changedRoute) continue;
                        if (!Guid.TryParse(incoming[field + "CatalogId"]?.ToString(), out var routeId))
                            return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID", field });
                        var resolution = await catalog.ValidateOriginRouteAsync(field,
                            new(routeId, incoming[field + "CatalogCode"]?.ToString() ?? "", incoming[field]?.ToString() ?? ""),
                            OperationsOriginTransport.Terminal(openingTransport), http.Request.Headers.Authorization.ToString(), ct);
                        if (resolution.ErrorCode is not null || resolution.CountryCode is null)
                            return Results.Json(new { code = resolution.ErrorCode ?? "OPERATIONS_ORIGIN_ROUTE_COUNTRY_UNVERIFIED", field },
                                statusCode: resolution.ErrorCode is null ? 400 : resolution.StatusCode);
                        verifiedCountries[field] = resolution.CountryCode;
                    }
                    // A persisted route is authoritative; a country-only edit must include the corresponding catalog location.
                    if (before.OriginCountryCode != origin && !verifiedCountries.ContainsKey("pol") && !string.IsNullOrWhiteSpace(previous["pol"]?.ToString()) ||
                        before.DestinationCountryCode != destination && !verifiedCountries.ContainsKey("pod") && !verifiedCountries.ContainsKey("poe") &&
                        (!string.IsNullOrWhiteSpace(previous["pod"]?.ToString()) || !string.IsNullOrWhiteSpace(previous["poe"]?.ToString())))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID" });
                    OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, incoming, openingTransport, verifiedCountries);
                    if (operation.OriginCountryCode != origin || operation.DestinationCountryCode != destination)
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID" });
                    if (submitted.TryGetPropertyValue("itinerarySelectionId", out var itinerarySelection) && itinerarySelection is not null)
                    {
                        if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read")) return Results.Forbid();
                        if (!await OperationsItinerarySelection.ApplyAsync(db, incoming, itinerarySelection.ToString(), modality, operation.CompanyId, ct))
                            return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                    }
                    else if ((!request.OpeningDataPartial || before.ModalityCode != modality || submitted.ContainsKey("consolidationId") ||
                        submitted.ContainsKey("sharedItineraryId") || submitted.ContainsKey("transportType") || submitted.ContainsKey("shipmentType")) &&
                        await OperationsItinerarySelection.ResolveAsync(db, previous, modality, operation.CompanyId, ct) is { } schedule)
                        OperationsConsolidationSchedulePolicy.Link(incoming, schedule);
                    incoming.Remove("itinerarySelectionId");
                    var participantResult = await crm.ValidateOpeningParticipantsAsync(submitted, incoming, previous, http.Request.Headers.Authorization.ToString(), ct);
                    if (participantResult.ErrorCode is not null)
                        return Results.Json(new { code = participantResult.ErrorCode }, statusCode: participantResult.StatusCode);
                    if (submitted.TryGetPropertyValue("clientPoReference", out var reference))
                    {
                        if (reference is not null && (reference is not System.Text.Json.Nodes.JsonValue po || !po.TryGetValue<string>(out var poText) || poText is null || poText.Length > 250))
                            return Results.BadRequest(new { code = "OPERATIONS_OPENING_DATA_INVALID" });
                        incoming["clientPoReference"] = reference?.DeepClone();
                    }
                    OperationsCargoMeasurements.NormalizeOpening(incoming, allowUnspecifiedVolume: true,
                        changedFields: request.OpeningDataPartial ? submitted.Select(x=>x.Key).ToHashSet(StringComparer.Ordinal) : null);
                    if (!request.OpeningDataPartial)
                    {
                        var divisionResult = await crm.ValidateDivisionAsync(operation.AccountId, incoming,
                            http.Request.Headers.Authorization.ToString(), actor, ct);
                        if (divisionResult.ErrorCode is not null)
                            return Results.Json(new { code = divisionResult.ErrorCode }, statusCode: divisionResult.StatusCode);
                    }
                    if (!OperationsCargoDetail.PreservesEquipment(OperationsCargoDetail.Read(operation.CargoDetailJson),
                        OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(before.OpeningDataJson)),incoming))
                        return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_EQUIPMENT_REVIEW_REQUIRED" });
                    OperationsConsolidationTransportProjection.PreserveInheritedOrigin(incoming,
                        OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(before.OpeningDataJson)));
                    OperationsCargoOverrides.RecalculateLegacyOpening(previous, incoming, modality, operation.CargoDetailJson);
                    operation.OpeningDataJson = incoming.ToJsonString();
                }
                catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_OPENING_MEASUREMENT_INVALID" }); }
            }
            var gcfData = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            var oldGcf = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(before.OpeningDataJson))["gcf"]?.ToString();
            try
            {
                if (!await OperationsGcfStore.SyncCaseAsync(db, operation, gcfData, null, oldGcf, actor.Value, DateTimeOffset.UtcNow, ct))
                    return Results.Conflict(new { code = "OPERATIONS_GCF_REFERENCE_CONFLICT" });
            }
            catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_GCF_REFERENCE_INVALID" }); }
            operation.OpeningDataJson = gcfData.ToJsonString();
            var cargoChanged = reclassifiedCargo;
            if (request.Cargo is not null)
            {
                if (request.Cargo.Stage != "APERTURAS" || request.Cargo.Confirm) return Results.Forbid();
                var outcome = await OperationsCargoDetailEndpoints.ApplyInTransactionAsync(operation,request.Cargo,
                    actor.Value,gcfData,http,db,access,catalog,clients,configuration,ct);
                if (outcome.Error is not null) return outcome.Error;
                cargoChanged = outcome.Changed;
            }
            await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor.Value, "APERTURAS", null, null, http.User, ct);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.case.updated",
                before, new { operation.ModalityCode, operation.Priority,
                    operation.ComplexityPoints, operation.OriginCountryCode,
                    operation.DestinationCountryCode, operation.OpeningDataJson, operation.CargoDetailJson, operation.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            if (cargoChanged)
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.cargo.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                var routing = await OperationsOpeningRouting.ResolveAsync(db, itineraryCatalog, operation,
                    http.Request.Headers.Authorization.ToString(), ct);
                string? routingError;
                if (await OperationsRoutingExecutionStore.HasPlanAsync(db, id, ct) && !routing.Plan.RequiresReview &&
                    OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, before.OpeningDataJson,
                        before.ModalityCode, before.OriginCountryCode, before.DestinationCountryCode))
                    routingError = await OperationsRoutingModification.ApplyAsync(db, operation, routing, actor.Value,
                        http.RequestServices.GetRequiredService<IOperationsAssignmentEligibility>(), ct);
                else
                    routingError = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, actor.Value, ct);
                if (routingError is not null) return Results.Conflict(new { code = routingError, routing.Plan.ReviewReasons });
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            }
            return Results.Ok(new { operation.Id, operation.Version,
                operation.UpdatedAtUtc });
        });

        // Weight confirmation is stage-authorized and retains the quoted estimate.
        api.MapPost("/cases/{id:guid}/origin/actual-weight", async (
            Guid id, Guid? stageId, ConfirmOriginWeightRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.origin.confirm-weight")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.origin.update") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
            var stage = await OriginStages(db, id, stageId).SingleOrDefaultAsync(ct);
            if (operation is null || stage is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED" ||
                stage.Status is not ("READY" or "IN_PROGRESS") ||
                !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))
                return Results.Forbid();
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
            if (string.IsNullOrWhiteSpace(input.Unit))
                return Results.BadRequest(new { code = "OPERATIONS_WEIGHT_INVALID" });
            var data = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
            var before = new { value = data["actualWeightValue"]?.DeepClone(), unit = data["actualWeightUnit"]?.DeepClone(), kg = data["actualWeightKg"]?.DeepClone() };
            try { OperationsCargoMeasurements.ConfirmWeight(data, input.Value, input.Unit); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_WEIGHT_INVALID" }); }
            var after = new { value = data["actualWeightValue"], unit = data["actualWeightUnit"], kg = data["actualWeightKg"] };
            OperationsCargoOverrides.RecalculateLegacyOpening(OperationsCargoMeasurements.Parse(operation.OpeningDataJson),
                data, operation.ModalityCode, operation.CargoDetailJson);
            operation.OpeningDataJson = data.ToJsonString();
            await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor.Value, stage.DepartmentCode, stage.Id, stage.TeamId, http.User, ct);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.weight.confirmed", before, after);
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct, allowHandoff: false);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Ok(new { operation.Id, operation.Version, actualWeightKg = data["actualWeightKg"] });
        });

        api.MapGet("/cases/{id:guid}/edit-context", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null) return Results.NotFound();
            var read = await OperationsRelationalRead.OpeningAsync(db,id,operation.Version,operation.OpeningDataJson,OperationsRelationalRead.Enabled(config,"Opening"),ct);
            var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(read.Payload ?? operation.OpeningDataJson));
            var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id)
                .Select(s => new { s.Id, s.DepartmentCode, s.Status, s.TeamId }).ToArrayAsync(ct);
            var primary = await db.StageAssignments.AsNoTracking().Where(a => a.CaseStage.CaseId == id && a.ReleasedAtUtc == null)
                .Select(a => new { a.CaseStageId, a.TeamId, a.UserId }).ToArrayAsync(ct);
            var associated = await db.CaseTeamAssociations.AsNoTracking().Where(a => a.CaseId == id && a.ReleasedAtUtc == null)
                .Select(a => new { a.TeamId, a.UserId, teamName = a.Team.Name, departmentCode = a.Team.DepartmentCode })
                .ToArrayAsync(ct);
            var originId = stages.FirstOrDefault(s => s.DepartmentCode == "COORDINACION_ORIGEN")?.Id;
            var departed = originId.HasValue && await db.OriginProgress.AnyAsync(p => p.CaseStageId == originId.Value && p.ActualDepartureAtUtc != null, ct);
            var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED")
                .Select(l => new { l.Id, l.Sequence, l.Status, l.TransportCode, l.ActualDepartureAtUtc, l.ActualArrivalAtUtc })
                .OrderBy(l => l.Sequence).ToArrayAsync(ct);
            return Results.Ok(new { caseId = id, operation.Idtra, operation.Version, operation.ModalityCode,
                operation.OriginCountryCode, operation.DestinationCountryCode,
                route = new { pol = data["pol"], poe = data["poe"], pod = data["pod"], entryCountryCode = data["entryCountryCode"] },
                canEditGeneral = originId.HasValue && await access.CanEditGeneralCaseAsync(id, http.User, ct),
                canManageTeams = await access.CanManageCaseTeamsAsync(id, http.User, ct), stages, primary, associated,
                itinerary = new { departed, legs,
                    replanRequired = legs.Length == 0 && await db.ItineraryLegs.AnyAsync(l => l.CaseId == id && l.Status == "CANCELLED", ct),
                    canReplanDraft = !departed && legs.All(l => l.Status == "DRAFT" &&
                    l.ActualDepartureAtUtc == null && l.ActualArrivalAtUtc == null) } });
        });

        // Profile metadata and persisted estimated duration only. No new
        // document, carrier or party data is returned through this contract.
        api.MapGet("/cases/{id:guid}/origin/profile", async (
            Guid id, Guid? stageId, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.origin.view-profile")) return Results.Forbid();
            if (!OperationsCaseAccess.HasScope(http.User, "operations.origin.read") ||
                !(stageId is Guid instance ? await access.CanReadStageInstanceAsync(id, instance, http.User, ct) :
                    await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct))) return Results.Forbid();
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = admin ? null : await access.ResolveCompanyIdAsync(http.User, ct);
            var cases = db.Cases.AsNoTracking().Where(c => c.Id == id);
            if (!await access.FilterVisibleCases(cases, http.User, company,
                department: "COORDINACION_ORIGEN").AnyAsync(ct)) return Results.Forbid();
            var operation = await cases.SingleOrDefaultAsync(ct);
            if (operation is null) return Results.NotFound();
            var stage = await OriginStages(db, id, stageId).AsNoTracking().SingleOrDefaultAsync(ct);
            if (stage is null) return Results.NotFound();
            var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t =>
                t.Id == stage.TeamId && t.CompanyId == operation.CompanyId &&
                t.DepartmentCode == "COORDINACION_ORIGEN", ct);
            var read = await OperationsRelationalRead.OpeningAsync(db,id,operation.Version,operation.OpeningDataJson,OperationsRelationalRead.Enabled(configuration,"Opening"),ct);
            var data = OperationsCargoMeasurements.Parse(read.Payload ?? operation.OpeningDataJson);
            var portIds = configuration.GetSection("Operations:OriginProfiles:CalderaCatalogIds")
                .GetChildren().Select(x => x.Value?.Trim()).OfType<string>()
                .Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var usTeam = team is not null && (configuration.GetSection("Operations:OriginProfiles:UnitedStatesTeamIds")
                .GetChildren().Any(x => Guid.TryParse(x.Value, out var teamId) && teamId == team.Id) ||
                team.Name == OperationsOriginRouting.UnitedStatesTeam);
            var profile = await ResolveOriginProfileAsync(db, operation, data, usTeam, OperationsOriginProfile.IsCaldera(data, portIds), ct);
            var duration = OperationsOriginTransitDuration.Calculate(data["etm"]?.ToString(), data["eta"]?.ToString());
            return Results.Ok(new { caseId = id, version = operation.Version, profile, estimatedTransit = duration });
        });

        // Operational dates and consolidation are controlled by the Origin stage.
        api.MapPost("/cases/{id:guid}/origin/planning", async (
            Guid id, Guid? stageId, UpdateOriginPlanningRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration configuration, OperationsCrmAccountResolver crm, OperationsOpeningCatalogValidator catalog, OperationsItineraryCatalog itineraryCatalog, IOperationsAssignmentEligibility eligibility, IHttpClientFactory clients, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.GeneralEdit)
            {
                if (input.Cargo is not null || input.Status is not null) return Results.Forbid();
                if (!await access.CanEditGeneralCaseAsync(id, http.User, ct)) return Results.Forbid();
                if (input.Etd is not null || input.Eta is not null || input.ConsolidationReference is not null ||
                    input.ClientPoReference is not null || input.InvoiceReference is not null || input.PreviousInvoiceReference is not null || input.ConsolidationId is not null ||
                    input.ConsolidationNumber.HasValue || input.BookingNumber is not null || input.BookingConfirmedDate is not null ||
                    input.ShippingOrderDate is not null || input.OriginDetails?.Keys.Any(k => k is not ("carrier" or "roadCarrier" or "airlineId")) == true || input.ActualWeightValue.HasValue ||
                    input.ActualWeightUnit is not null || input.GcfMode is not null || input.GcfValue is not null)
                    return Results.BadRequest(new { code = "OPERATIONS_GENERAL_EDIT_PHYSICAL_FIELDS_INVALID" });
            }
            else if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.origin.edit-planning") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.origin.update")) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var company = await db.Cases.AsNoTracking().Where(c => c.Id == id)
                .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(ct);
            if (!company.HasValue) return Results.NotFound();
            var departments = new List<string> { "COORDINACION_ORIGEN" };
            if (input.AssignmentStageId.HasValue)
            {
                var department = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.Id == input.AssignmentStageId.Value)
                    .Select(s => s.DepartmentCode).SingleOrDefaultAsync(ct);
                if (department is not null) departments.Add(department);
            }
            foreach (var department in departments.Distinct().OrderBy(x => x, StringComparer.Ordinal))
            {
                var assignmentLock = company.Value.ToString("N") + ":" + department;
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({assignmentLock}, 0));", ct);
            }
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
            var stage = await OriginStages(db, id, stageId).SingleOrDefaultAsync(ct);
            if (input.GeneralEdit && stageId is null && (stage is null || stage.Status == "SKIPPED"))
                stage = await db.RoutingExecutionStages.Where(s => s.CaseId == id && s.Status != "SUPERSEDED" &&
                    (s.Kind == "ORIGIN" || s.Status == "READY" || s.Status == "IN_PROGRESS"))
                    .OrderByDescending(s => s.Kind == "ORIGIN").ThenBy(s => s.Sequence).FirstOrDefaultAsync(ct) ?? stage;
            if (operation is null || stage is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED" or "CLOSED") return Results.Forbid();
            var dynamicStage = stage is OperationsRoutingExecutionStage;
            if (dynamicStage && (input.AssignmentStageId.HasValue || input.OriginTeamId.HasValue ||
                input.OriginUserId.HasValue)) return Results.Forbid();
            // A persisted handoff is authoritative even if a legacy stage has
            // an inconsistent status. Do not rely on client flags or general
            // case-edit permission to rewrite transferred Origin information.
            var originTransferred = stage.Status == "COMPLETED" ||
                await db.OriginTransfers.AnyAsync(t => t.CaseId == id && t.OriginStageId == stage.Id, ct);
            if (originTransferred && !OperationsCaseAccess.HasTransferredOriginCorrectionRole(http.User))
                return Results.Forbid();
            if (input.GeneralEdit)
            {
                if (!await access.CanEditGeneralCaseAsync(id, http.User, ct)) return Results.Forbid();
            }
            else if (stage.Status is not ("READY" or "IN_PROGRESS") ||
                !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) return Results.Forbid();
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
            // A documentary rectification is a separate, narrow action. It must
            // never fall through to the legacy general replan/unlink logic.
            if (input.RouteCorrectionReason is not null)
            {
                if (input.GeneralEdit && !OperationsCaseAccess.HasTransferredOriginCorrectionRole(http.User))
                    return Results.Forbid();
                if (input.Route is not { Count: 1 } || !input.Route.TryGetValue("pol", out var correctedPol) || correctedPol is null ||
                    input != new UpdateOriginPlanningRequest(input.ExpectedVersion, null, null, null,
                        Route: input.Route, GeneralEdit: input.GeneralEdit, RouteCorrectionReason: input.RouteCorrectionReason))
                    return Results.BadRequest(new { code = "OPERATIONS_POL_CORRECTION_INVALID" });
                var originalOpening = operation.OpeningDataJson;
                var correctionOpening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(originalOpening));
                var correctionMode = OperationsOriginTransport.Normalize(correctionOpening["transportType"]?.ToString(), operation.ModalityCode);
                var correctionTransport = OperationsOriginTransport.Terminal(correctionMode);
                var verified = await catalog.ValidateOriginRouteAsync("pol", correctedPol, correctionTransport,
                    http.Request.Headers.Authorization.ToString(), ct);
                if (verified.ErrorCode is not null) return Results.Json(new { code = verified.ErrorCode }, statusCode: verified.StatusCode);
                if (verified.CountryCode is null) return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_COUNTRY_UNVERIFIED" });
                var correctionVersion = operation.Version;
                var error = await OperationsPolCorrection.ApplyAsync(db, operation, stage, actor.Value,
                    correctedPol.Id, correctedPol.Code, correctedPol.Label, verified.CountryCode, correctionTransport,
                    input.RouteCorrectionReason, ct);
                if (error is not null) return Results.Conflict(new { code = error });
                if (operation.Version == correctionVersion) return Results.Ok(new { operation.Id, operation.Version });
                await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor.Value, stage.DepartmentCode, stage.Id, stage.TeamId, http.User, ct);
                string[] correctionWarnings = [];
                try
                {
                    await db.SaveChangesAsync(ct);
                    if (dynamicStage)
                    {
                        var update = await OperationsOpeningRouting.ResolveAsync(db, itineraryCatalog, operation,
                            http.Request.Headers.Authorization.ToString(), ct, previousOpening: originalOpening,
                            previousTransport: correctionMode, preserveAcceptedScope: true);
                        update = update with { Plan = update.Plan.ForPlanning() };
                        correctionWarnings = update.Plan.OpeningWarnings;
                        Guid? oldPol = Guid.TryParse(correctionOpening["polCatalogId"]?.ToString(), out var prior) ? prior : null;
                        var routeError = await OperationsRoutingModification.ApplyAsync(db, operation, update, actor.Value,
                            eligibility, ct, planning: true, polCorrection: oldPol is Guid previousPol ? (previousPol, correctedPol.Id) : null);
                        if (routeError is not null) return Results.Conflict(new { code = routeError, update.Plan.ReviewReasons, field = "pol" });
                    }
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);
                }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                return Results.Ok(new { operation.Id, operation.Version, warnings = correctionWarnings });
            }
            var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            var operationalPickupEdit = input.Incoterm is null && (input.PickupLocations.HasValue || input.PickupServiceId.HasValue);
            var pickupOnly = operationalPickupEdit && input == new UpdateOriginPlanningRequest(
                input.ExpectedVersion, null, null, null, PickupLocations: input.PickupLocations,
                PickupServiceId: input.PickupServiceId, GeneralEdit: input.GeneralEdit);
            var pickupRoute = dynamicStage && operationalPickupEdit
                ? await db.RoutingExecutions.SingleOrDefaultAsync(x => x.CaseId == id, ct) : null;
            var pickupRouteWasCurrent = pickupRoute is not null &&
                await OperationsRoutingExecutionStore.CurrentAsync(db, operation, pickupRoute, ct);
            var previousGcf = data["gcf"]?.ToString();
            var previousData = (JsonObject)data.DeepClone();
            var previousOrigin = operation.OriginCountryCode;
            var previousDestination = operation.DestinationCountryCode;
            var previousModality = operation.ModalityCode;
            var currentShipment = data["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
            var currentTransport = OperationsOriginTransport.Normalize(data["transportType"]?.ToString(), operation.ModalityCode);
            var shipment = input.ShipmentType?.Trim().ToUpperInvariant() ?? currentShipment;
            var transportType = input.TransportType?.Trim().ToUpperInvariant() ?? currentTransport;
            var classificationChanged = shipment != currentShipment || transportType != currentTransport;
            if (input.ShipmentType is not null || input.TransportType is not null)
            {
                if (!OperationsOriginTransport.IsValid(transportType, shipment))
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_TRANSPORT_INVALID" });
                if (classificationChanged)
                {
                    if (OperationsCargoDetail.Read(operation.CargoDetailJson)?.Lines.Length > 0)
                        return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_RECLASSIFICATION_REQUIRED" });
                    var nextModality = OperationsOriginTransport.Modality(transportType, shipment);
                    var progress = await db.OriginProgress.AsNoTracking().SingleOrDefaultAsync(x => x.CaseStageId == stage.Id, ct);
                    if (progress?.ActualDepartureAtUtc is not null || stage.Status == "COMPLETED" ||
                        await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED" &&
                            (x.Status != "DRAFT" || x.ActualDepartureAtUtc != null || x.ActualArrivalAtUtc != null), ct))
                        return Results.Conflict(new { code = "OPERATIONS_ORIGIN_CLASSIFICATION_ITINERARY_REVIEW_REQUIRED" });
                    if (progress is not null && !OperationsOriginStatusPolicy.Allowed(nextModality, data.ToJsonString()).Contains(progress.StatusCode))
                    {
                        var tracked = await db.OriginProgress.SingleAsync(x => x.CaseStageId == stage.Id, ct);
                        var previousStatus = tracked.StatusCode;
                        tracked.StatusCode = "ORIGIN_COORDINATION";
                        tracked.Version++; tracked.UpdatedAtUtc = DateTimeOffset.UtcNow;
                        OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.status.reclassified",
                            new { status = previousStatus }, new { status = tracked.StatusCode });
                    }
                    // Never discard physical identifiers or change the opening quantity/type of equipment implicitly.
                    if (shipment != currentShipment &&
                        (data["equipmentUnits"] is System.Text.Json.Nodes.JsonArray units &&
                            units.Any(row => row is System.Text.Json.Nodes.JsonObject unit &&
                                new[] { "containerNumber", "sealNumber", "equipmentLoadedDate" }.Any(key => !string.IsNullOrWhiteSpace(unit[key]?.ToString()))) ||
                         (shipment is "FCL" or "FTL" && input.Equipment is null)))
                        return Results.Conflict(new { code = "OPERATIONS_ORIGIN_CLASSIFICATION_EQUIPMENT_REVIEW_REQUIRED" });
                    if (OperationsOriginTransport.Terminal(currentTransport) != OperationsOriginTransport.Terminal(transportType) &&
                        (input.Route is null || !input.Route.ContainsKey("pol") || !input.Route.ContainsKey("poe")))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_CLASSIFICATION_ROUTE_REQUIRED" });
                    var term = input.Incoterm ?? data["incotermName"]?.ToString() ?? data["incoterm"]?.ToString();
                    if (OperationsOriginTransport.Terminal(transportType) != "CY" && OperationsOriginTransport.IsMaritimeIncoterm(term))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_INCOTERM_INVALID" });
                    var previous = new { shipment = currentShipment, transport = currentTransport, modality = operation.ModalityCode };
                    operation.ModalityCode = nextModality;
                    data["shipmentType"] = shipment;
                    data["transportType"] = transportType;
                    OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.classification.updated",
                        previous, new { shipment, transport = transportType, modality = nextModality });
                }
            }
            if (input.OperationType is not null)
            {
                var direction = input.OperationType.Trim().ToUpperInvariant();
                if (direction is not ("IMPORT" or "EXPORT" or "OTHER" or "TRANSITDOMESTIC" or "REGIONAL"))
                    return Results.BadRequest(new { code = "OPERATION_TYPE_UNRESOLVED" });
                var previous = data["operationDirection"]?.DeepClone();
                data["operationDirection"] = direction;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.operation-type.updated",
                    previous, data["operationDirection"]);
            }
            if (input.Equipment is not null)
            {
                if (shipment is not ("FCL" or "FTL") || input.Equipment.Length is < 1 or > 100 ||
                    input.Equipment.Any(x => x is null || x.EquipmentCatalogId == Guid.Empty || x.Quantity is < 1 or > 100) ||
                    input.Equipment.Sum(x => x.Quantity) > 100 ||
                    input.Equipment.Select(x => x.EquipmentCatalogId).Distinct().Count() != input.Equipment.Length)
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_EQUIPMENT_INVALID" });
                var planned = new JsonArray();
                foreach (var row in input.Equipment)
                {
                    var verified = await catalog.ValidateOriginReferenceAsync(shipment == "FTL" ? "landEquipment" : "containerType",
                        row.EquipmentCatalogId, http.Request.Headers.Authorization.ToString(), ct);
                    if (verified.ErrorCode is not null)
                        return Results.Json(new { code = verified.ErrorCode, field = "equipment" }, statusCode: verified.StatusCode);
                    planned.Add(new JsonObject { ["equipmentCatalogId"] = row.EquipmentCatalogId.ToString("D"),
                        ["equipmentCatalogCode"] = verified.Code, ["equipmentType"] = verified.Label, ["quantity"] = row.Quantity });
                }
                if (!JsonNode.DeepEquals(data["equipment"], planned))
                {
                    if (OperationsCargoDetail.Read(operation.CargoDetailJson)?.Lines.Length > 0)
                        return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_EQUIPMENT_REVIEW_REQUIRED" });
                    // Never remove identifiers or measurements recorded for physical units.
                    if (data["equipmentUnits"] is JsonArray executed && executed.OfType<JsonObject>().Any(unit =>
                        unit.Any(x => x.Value is not null && !string.IsNullOrWhiteSpace(x.Value.ToString()))))
                        return Results.Conflict(new { code = "OPERATIONS_ORIGIN_CLASSIFICATION_EQUIPMENT_REVIEW_REQUIRED" });
                    data["equipment"] = planned;
                    data["equipmentUnits"] = null;
                    OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.equipment-plan.updated",
                        previousData["equipment"], planned);
                }
            }
            else if (classificationChanged && shipment is not ("FCL" or "FTL"))
            {
                // Keep measurements and physical unit history, but it is no longer the active planned group.
                data["equipment"] = null;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.equipment-plan.updated",
                    previousData["equipment"], null);
            }
            if ((shipment is "FTL" or "LTL") && transportType == "ROAD")
            {
                data["shipmentType"] = shipment;
                data["transportType"] = transportType;
            }
            if (classificationChanged &&
                (Guid.TryParse(data["sharedItineraryId"]?.ToString(), out _) || Guid.TryParse(data["consolidationId"]?.ToString(), out _)) &&
                input.ItineraryId is null)
            {
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.itinerary.unlinked-on-reclassification",
                    new { itinerary = data["sharedItineraryId"]?.DeepClone(), consolidation = data["consolidationId"]?.DeepClone() }, null);
                OperationsConsolidationSchedulePolicy.ClearLink(data);
            }
            var consolidationType = input.OriginDetails is not null && input.OriginDetails.TryGetValue("consolidationType", out var selectedType)
                ? selectedType.ValueKind == JsonValueKind.String ? selectedType.GetString() : null
                : data["consolidationType"]?.ToString();
            if (string.IsNullOrWhiteSpace(consolidationType) && (!string.IsNullOrWhiteSpace(input.ItineraryId) || !string.IsNullOrWhiteSpace(input.ConsolidationId ?? data["consolidationId"]?.ToString()) || !string.IsNullOrWhiteSpace(data["sharedItineraryId"]?.ToString())))
                consolidationType = "OWN";
            if (input.Airline is not null)
            {
                var airline = input.Airline.Trim();
                if (transportType != "AIR" || airline.Length > 250)
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_AIRLINE_INVALID" });
                var previousAirline = data["airline"]?.DeepClone();
                data["airline"] = airline;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.airline.updated",
                    new { airline = previousAirline }, new { airline });
            }
            foreach (var (key, providerId) in new[] { ("carrier", input.CarrierId), ("agent", input.AgentId) })
            {
                if (!providerId.HasValue) continue;
                if (providerId.Value == Guid.Empty) return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_CATALOG_INVALID", field = key });
                if (key == "carrier" && !OperationsOriginTransport.UsesMaritimeCarrier(transportType, shipment, consolidationType))
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_CARRIER_NOT_APPLICABLE" });
                var result = await catalog.ValidateOriginReferenceAsync(key, providerId.Value, http.Request.Headers.Authorization.ToString(), ct);
                if (result.ErrorCode is not null)
                    return Results.Json(new { code = result.ErrorCode, field = key }, statusCode: result.StatusCode);
                var previous = new { id = data[key + "Id"]?.DeepClone(), label = data[key + "Reference"]?.DeepClone() };
                data[key + "Id"] = providerId.Value.ToString("D");
                data[key + "Reference"] = result.Label;
                data[key + "Name"] = result.Label;
                // Remove outdated selection metadata; the canonical provider identity and verified label are authoritative.
                if (data["providerSelections"] is System.Text.Json.Nodes.JsonArray selections)
                    for (var i = selections.Count - 1; i >= 0; i--)
                        if (selections[i] is System.Text.Json.Nodes.JsonObject row && row["field"]?.ToString() == key + "Reference")
                            selections.RemoveAt(i);
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.provider.updated",
                    previous, new { field = key, id = providerId.Value, label = result.Label });
            }
            if (input.Route is { Count: > 0 } || input.Incoterm is not null)
            {
                var routeChanged = input.Route is { Count: > 0 } && input.Route.Any(x =>
                    x.Value is not null && !string.Equals(x.Value.Id.ToString("D"), data[x.Key + "CatalogId"]?.ToString(), StringComparison.OrdinalIgnoreCase));
                if (routeChanged)
                {
                    var departed = await db.OriginProgress.AnyAsync(x => x.CaseStageId == stage.Id && x.ActualDepartureAtUtc != null, ct);
                    var originChanged = input.Route!.TryGetValue("pol", out var newOrigin) && newOrigin is not null &&
                        !string.Equals(newOrigin.Id.ToString("D"), data["polCatalogId"]?.ToString(), StringComparison.OrdinalIgnoreCase);
                    var hasArrival = TransitTracking.Read(stage.TransitTrackingJson).LegacyArrivalAt.HasValue;
                    if (!hasArrival)
                    {
                        var tracking = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.DepartmentCode == "TRANSITO")
                            .Select(s => s.TransitTrackingJson).SingleOrDefaultAsync(ct);
                        hasArrival = TransitTracking.Read(tracking).LegacyArrivalAt.HasValue;
                    }
                    if (departed && originChanged || hasArrival)
                    {
                        var field = originChanged ? "pol" : input.Route!.First(x =>
                            !string.Equals(x.Value?.Id.ToString("D"), data[x.Key + "CatalogId"]?.ToString(), StringComparison.OrdinalIgnoreCase)).Key;
                        var legId = await db.ItineraryLegs.Where(l => l.CaseId == id && l.Status != "CANCELLED")
                            .OrderBy(l => l.Sequence).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
                        return Results.Conflict(new { code = "OPERATIONS_ORIGIN_ROUTE_ITINERARY_REVIEW_REQUIRED",
                            field, legId, correction = originChanged ? "POL_RECTIFICATION" : "ITINERARY_REVIEW" });
                    }
                }
                var beforeRoute = data.DeepClone();
                var transport = OperationsOriginTransport.Terminal(transportType);
                if (input.Route is { Count: > 3 }) return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID" });
                var verifiedCountries = new Dictionary<string, string>(StringComparer.Ordinal);
                if (input.Route is not null) foreach (var (field, selection) in input.Route)
                {
                    if (selection is null || (field == "pod" && !OperationsOriginTransport.UsesPod(transportType))) return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_INVALID", field });
                    var result = await catalog.ValidateOriginRouteAsync(field, selection, transport,
                        http.Request.Headers.Authorization.ToString(), ct);
                    if (result.ErrorCode is not null)
                        return Results.Json(new { code = result.ErrorCode, field }, statusCode: result.StatusCode);
                    if (result.CountryCode is null)
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ROUTE_COUNTRY_UNVERIFIED", field });
                    verifiedCountries[field] = result.CountryCode;
                    data[field] = selection.Label.Trim();
                    data[field + "CatalogId"] = selection.Id.ToString("D");
                    data[field + "CatalogCode"] = selection.Code.Trim();
                    data[field + "TerminalType"] = field == "pod" ? "SD" : transport;
                }
                OperationsRouteEditPolicy.ApplyVerifiedCountries(operation, data, transportType, verifiedCountries);
                if (input.ItineraryId is null && (previousOrigin != operation.OriginCountryCode ||
                    previousDestination != operation.DestinationCountryCode ||
                    !JsonNode.DeepEquals(beforeRoute["poeCatalogId"], data["poeCatalogId"]) ||
                    !JsonNode.DeepEquals(beforeRoute["polCatalogId"], data["polCatalogId"])) &&
                    (Guid.TryParse(data["sharedItineraryId"]?.ToString(), out _) || Guid.TryParse(data["consolidationId"]?.ToString(), out _)))
                {
                    OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.itinerary.unlinked-on-route-edit",
                        new { itinerary = data["sharedItineraryId"]?.DeepClone(), consolidation = data["consolidationId"]?.DeepClone() }, null);
                    OperationsConsolidationSchedulePolicy.ClearLink(data);
                }
                if (input.Incoterm is not null)
                {
                    var term = input.Incoterm.Trim().ToUpperInvariant();
                    if (term is not ("EXW" or "FCA" or "FAS" or "FOB" or "CFR" or "CIF" or "CPT" or "CIP" or "DAP" or "DPU" or "DDP") ||
                        (transport != "CY" && term is ("FAS" or "FOB" or "CFR" or "CIF")))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_INCOTERM_INVALID" });
                    data["incoterm"] = term;
                    data["incotermName"] = term;
                }
                if ((shipment is "FTL" or "LTL") && transportType == "ROAD" &&
                    (!System.Text.Json.Nodes.JsonNode.DeepEquals(beforeRoute["polCatalogId"], data["polCatalogId"]) ||
                     !System.Text.Json.Nodes.JsonNode.DeepEquals(beforeRoute["poeCatalogId"], data["poeCatalogId"])))
                {
                    data["roadCarrierId"] = null; data["roadCarrierReference"] = null;
                    data["roadCapacityConfirmed"] = null; data["roadRouteConfirmed"] = null;
                }
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.route.updated",
                    new { pol = beforeRoute["pol"], poe = beforeRoute["poe"], pod = beforeRoute["pod"], incoterm = beforeRoute["incoterm"],
                        originCountry = previousOrigin, destinationCountry = previousDestination, entryCountry = beforeRoute["entryCountryCode"] },
                    new { pol = data["pol"], poe = data["poe"], pod = data["pod"], incoterm = data["incoterm"],
                        originCountry = operation.OriginCountryCode, destinationCountry = operation.DestinationCountryCode, entryCountry = data["entryCountryCode"] });
            }
            // EXW must include a physical collection point and a real catalog
            // service. Preserve an existing explicit pickup if the term changes away.
            Guid? authorizedPickupServiceId = null;
            var exw = OperationsQuoteComparison.Term(JsonSerializer.SerializeToElement(data), null) == "EXW";
            if (!exw && operationalPickupEdit)
            {
                var incoterms = await http.RequestServices.GetRequiredService<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>()
                    .ResolveRoutingAsync(ct, [data.ToJsonString()]);
                exw = OperationsQuoteComparison.Term(JsonSerializer.SerializeToElement(data), incoterms) == "EXW";
            }
            if (input.PickupLocations.HasValue || input.PickupServiceId.HasValue || (exw && input.Incoterm is not null))
            {
                if (!exw) return Results.BadRequest(new { code = "OPERATIONS_EXW_PICKUP_NOT_APPLICABLE" });
                var beforePickup = new { address = data["pickupAddress"]?.DeepClone(), locations = data["pickupLocations"]?.DeepClone(), required = data["requiresPickup"]?.DeepClone() };
                if (input.PickupLocations.HasValue)
                {
                    if (!TryExwPickupLocations(input.PickupLocations.Value, out var points))
                        return Results.BadRequest(new { code = "OPERATIONS_EXW_PICKUP_POINT_REQUIRED" });
                    data["pickupLocations"] = points;
                    data["pickupAddress"] = points![0]!["address"]!.ToString();
                }
                else if (data["pickupLocations"] is not JsonArray savedPoints || savedPoints.Count == 0 ||
                    savedPoints.Any(p => p is not JsonObject point || string.IsNullOrWhiteSpace(point["address"]?.ToString()) ||
                        point["cargoCondition"]?.ToString() is not ("FiscalCargo" or "NationalizedCargo")))
                    return Results.BadRequest(new { code = "OPERATIONS_EXW_PICKUP_POINT_REQUIRED" });
                else data["pickupAddress"] = savedPoints[0]!["address"]!.ToString();

                var services = await db.CaseServiceLines.Where(x => x.CaseId == id).ToArrayAsync(ct);
                var pickupService = services.FirstOrDefault(x => OperationsOpeningDraftPolicy.IsPickupService(x.ServiceCode, x.ServiceName));
                if (pickupService is null)
                {
                    if (input.PickupServiceId is not Guid pickupId || pickupId == Guid.Empty)
                        return Results.BadRequest(new { code = "OPERATIONS_EXW_PICKUP_SERVICE_REQUIRED" });
                    var verified = await catalog.ValidateOriginReferenceAsync("service", pickupId,
                        http.Request.Headers.Authorization.ToString(), ct);
                    if (verified.ErrorCode is not null)
                        return Results.Json(new { code = verified.ErrorCode, field = "pickupService" }, statusCode: verified.StatusCode);
                    if (string.IsNullOrWhiteSpace(verified.Code) || verified.Code.Length > 60 ||
                        !verified.Code.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') ||
                        string.IsNullOrWhiteSpace(verified.Label) || verified.Label.Length > 200 ||
                        !OperationsOpeningDraftPolicy.IsPickupService(verified.Code, verified.Label))
                        return Results.BadRequest(new { code = "OPERATIONS_EXW_PICKUP_SERVICE_INVALID" });
                    var service = new OperationsCaseServiceLine
                    {
                        CaseId = id, IdempotencyKey = Guid.NewGuid(), PricingServiceId = pickupId,
                        ServiceCode = verified.Code.Trim().ToUpperInvariant(), ServiceName = verified.Label.Trim(),
                        CreatedBy = actor.Value, Source = OperationsQuoteComparison.QuoteProposalSource,
                        RequiresPricingReview = true, ReviewStatus = "PENDING_QUOTE"
                    };
                    db.CaseServiceLines.Add(service);
                    await OperationsDiscrepancyDecisions.RecordServiceProposalAsync(db, service, stage, http.User,
                        "Servicio de recolección requerido por cambio operativo a EXW.", ct);
                    OperationsCommercialReviewEndpoints.AppendOpeningService(data, pickupId, service.ServiceCode, service.ServiceName);
                    authorizedPickupServiceId = pickupId;
                }
                else if (pickupService.PricingServiceId is Guid existingPickupId)
                {
                    OperationsCommercialReviewEndpoints.AppendOpeningService(data, existingPickupId, pickupService.ServiceCode, pickupService.ServiceName);
                    authorizedPickupServiceId = existingPickupId;
                }
                data["requiresPickup"] = true;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.pickup.updated", beforePickup,
                    new { address = data["pickupAddress"], locations = data["pickupLocations"], required = true });
            }
            if (input.ActualWeightValue.HasValue || input.ActualWeightUnit is not null)
            {
                if (!input.ActualWeightValue.HasValue || string.IsNullOrWhiteSpace(input.ActualWeightUnit))
                    return Results.BadRequest(new { code = "OPERATIONS_WEIGHT_INVALID" });
                var previousWeight = new { value = data["actualWeightValue"]?.DeepClone(), unit = data["actualWeightUnit"]?.DeepClone() };
                try { OperationsCargoMeasurements.ConfirmWeight(data, input.ActualWeightValue.Value, input.ActualWeightUnit); }
                catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_WEIGHT_INVALID" }); }
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.weight.confirmed", previousWeight,
                    new { value = data["actualWeightValue"], unit = data["actualWeightUnit"] });
            }
            var etd = data["etm"]?.ToString();
            var eta = data["eta"]?.ToString();
            // When migrating a single changed AIR field to a calendar date, validate
            // against the other field's original local day without rewriting it.
            var calendarInput = input.Etd?.Length == 10 || input.Eta?.Length == 10;
            var validateEtd = calendarInput && input.Etd is null ? OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(etd)) : etd;
            var validateEta = calendarInput && input.Eta is null ? OperationsItineraryCalendarPolicy.Text(OperationsItineraryCalendarPolicy.Date(eta)) : eta;
            if ((input.Etd is not null || input.Eta is not null) &&
                !OperationsOriginTransitDuration.TryMergePlanning(validateEtd, validateEta, input.Etd, input.Eta, out _, out _, transportType == "AIR"))
                return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_PLANNING_INVALID" });
            etd = input.Etd?.Trim() ?? etd;
            eta = input.Eta?.Trim() ?? eta;
            var consolidation = input.ConsolidationReference?.Trim() ?? data["consolidationReference"]?.ToString() ?? "";
            if (input.ConsolidationReference is not null && (consolidation.Length > 250 ||
                (consolidation.Length > 0 && operation.ModalityCode is not ("LCL" or "LTL"))))
                return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_PLANNING_INVALID" });
            var before = new { etd = data["etm"]?.DeepClone(), eta = data["eta"]?.DeepClone(), consolidation = data["consolidationReference"]?.DeepClone(), po = data["clientPoReference"]?.DeepClone(), invoice = data["invoiceReference"]?.DeepClone() };
            try { OperationsCargoMeasurements.SetOriginReferences(data, input.ClientPoReference, input.PreviousInvoiceReference is null ? input.InvoiceReference : null); }
            
            catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_PLANNING_INVALID" }); }
            if (input.PreviousInvoiceReference is not null)
            {
                if (string.IsNullOrWhiteSpace(input.InvoiceReference) || input.OriginDetails?.ContainsKey("invoiceReference") == true)
                    return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_NUMBER_REQUIRED" });
                var previous = input.PreviousInvoiceReference.Trim();
                var replacement = input.InvoiceReference.Trim();
                if (!OperationsCargoMeasurements.CorrectInvoiceReference(data, previous, replacement))
                    return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_NUMBER_INVALID" });
                var correction = await OperationsDocumentEndpoints.CorrectInvoiceReferenceAsync(db, id, stage.Id, actor.Value, http, previous, replacement, ct);
                if (correction == "OPERATIONS_DOCUMENT_NUMBER_FORBIDDEN") return Results.Forbid();
                if (correction is not null) return Results.Conflict(new { code = correction });
            }
            if (input.Etd is not null) data["etm"] = etd;
            if (input.Eta is not null) data["eta"] = eta;
            if (input.ItineraryId is not null)
            {
                if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read")) return Results.Forbid();
                if (!string.IsNullOrEmpty(input.ItineraryId) && consolidationType == "EXTERNAL")
                    return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                if (!await OperationsItinerarySelection.ApplyAsync(db, data, input.ItineraryId, operation.ModalityCode, operation.CompanyId, ct))
                    return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                consolidation = data["consolidationReference"]?.ToString() ?? "";
            }
            else if (Guid.TryParse(data["sharedScheduleAppliedId"]?.ToString(), out _) &&
                (input.ConsolidationReference is not null || input.ConsolidationId is not null || input.ConsolidationNumber.HasValue))
                return Results.Conflict(new { code = "OPERATIONS_CONSOLIDATION_ITINERARY_SELECTION_REQUIRED" });
            else if (operation.ModalityCode == "LTL" && input.ConsolidationReference is not null)
            {
                // Temporary manual LTL reference; never attach an LCL catalog identity.
                if (!string.IsNullOrEmpty(input.ConsolidationId) || input.ConsolidationNumber.HasValue)
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_PLANNING_INVALID" });
                data["consolidationId"] = null;
                data["consolidationNumber"] = null;
                data["consolidationReference"] = consolidation;
            }
            else if (operation.ModalityCode == "LCL")
            {
                // Older clients may update dates without the new link fields.
                if (input.ConsolidationId is not null)
                {
                    if (input.ConsolidationId.Length > 0 && (!Guid.TryParse(input.ConsolidationId, out var selectedId) || selectedId == Guid.Empty || input.ConsolidationNumber is not > 0 || consolidation.Length == 0))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_PLANNING_INVALID" });
                    data["consolidationId"] = input.ConsolidationId;
                    data["consolidationNumber"] = input.ConsolidationId.Length > 0 ? input.ConsolidationNumber : null;
                    data["consolidationReference"] = consolidation;
                }
                else if (input.ConsolidationReference is not null && string.IsNullOrWhiteSpace(data["consolidationId"]?.ToString()) && data["consolidationNumber"] is null)
                    data["consolidationReference"] = consolidation;
            }
            var bookingChanged = input.BookingNumber is not null || input.BookingConfirmedDate is not null || input.ShippingOrderDate is not null;
            if (bookingChanged && (!OperationsOriginBookingPolicy.Applies(operation.ModalityCode, data["transportType"]?.ToString()) ||
                !OperationsOriginBookingPolicy.ValidReference(input.BookingNumber) ||
                !OperationsOriginBookingPolicy.ValidOptionalDate(input.BookingConfirmedDate) ||
                !OperationsOriginBookingPolicy.ValidOptionalDate(input.ShippingOrderDate)))
                return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_BOOKING_INVALID" });
            var previousBooking = new { number = data["bookingNumber"]?.DeepClone(), confirmedDate = data["bookingConfirmedDate"]?.DeepClone(), shippingOrderDate = data["shippingOrderDate"]?.DeepClone() };
            if (input.BookingNumber is not null) data["bookingNumber"] = input.BookingNumber.Trim();
            if (input.BookingConfirmedDate is not null) data["bookingConfirmedDate"] = input.BookingConfirmedDate.Trim();
            if (input.ShippingOrderDate is not null) data["shippingOrderDate"] = input.ShippingOrderDate.Trim();
            if (input.OriginDetails is { Count: > 0 })
            {
                var team = await db.Teams.AsNoTracking().SingleOrDefaultAsync(t =>
                    t.Id == stage.TeamId && t.CompanyId == operation.CompanyId &&
                    t.DepartmentCode == "COORDINACION_ORIGEN", ct);
                var us = team is not null && (configuration.GetSection("Operations:OriginProfiles:UnitedStatesTeamIds")
                    .GetChildren().Any(x => Guid.TryParse(x.Value, out var teamId) && teamId == team.Id) ||
                    team.Name == OperationsOriginRouting.UnitedStatesTeam);
                var ports = configuration.GetSection("Operations:OriginProfiles:CalderaCatalogIds")
                    .GetChildren().Select(x => x.Value?.Trim()).OfType<string>()
                    .Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var profile = await ResolveOriginProfileAsync(db, operation, data, us, OperationsOriginProfile.IsCaldera(data, ports), ct);
                if (input.OriginDetails.TryGetValue("carrier", out var requestedCarrier) && requestedCarrier.ValueKind != JsonValueKind.Null && !OperationsOriginTransport.UsesMaritimeCarrier(transportType, shipment, consolidationType))
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_CARRIER_NOT_APPLICABLE" });
                var oldDetails = OperationsOriginDetails.ProjectDetails(data);
                if (!OperationsOriginDetails.TryApply(data, profile, input.OriginDetails, out var invalidField))
                    return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_FIELD_INVALID", field = invalidField });
                var documentError = await OperationsDocumentEndpoints.SyncOperationalNumbersAsync(db, id, stage.Id, actor.Value,
                    http, input.OriginDetails, oldDetails, data, ct);
                if (documentError == "OPERATIONS_DOCUMENT_NUMBER_FORBIDDEN") return Results.Forbid();
                if (documentError is not null) return Results.Conflict(new { code = documentError });
                foreach (var key in new[] { "shippers", "consignee", "notify" })
                {
                    if (!input.OriginDetails.TryGetValue(key, out var value)) continue;
                    if (!OperationsOriginDetails.TryPartyIds(key, value, out var ids))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_FIELD_INVALID", field = key });
                    var validation = await crm.ValidateOriginPartiesAsync(key == "shippers" ? "shipper" : key, ids,
                        http.Request.Headers.Authorization.ToString(), ct);
                    if (validation.ErrorCode is not null)
                        return Results.Json(new { code = validation.ErrorCode, field = key }, statusCode: validation.StatusCode);
                }
                foreach (var key in new[] { "whs", "carrier", "airlineId", "airConnectionAirport" })
                {
                    if (!input.OriginDetails.TryGetValue(key, out var reference) || reference.ValueKind == JsonValueKind.Null) continue;
                    if (!reference.TryGetGuid(out var catalogId))
                        return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_FIELD_INVALID", field = key });
                    var validation = await catalog.ValidateOriginReferenceAsync(key, catalogId, http.Request.Headers.Authorization.ToString(), ct);
                    if (validation.ErrorCode is not null)
                        return Results.Json(new { code = validation.ErrorCode, field = key }, statusCode: validation.StatusCode);
                    if (key == "whs") data["whsName"] = validation.Label;
                    else if (key == "airlineId") data["airline"] = validation.Label;
                    else if (key == "airConnectionAirport") data["airConnectionAirportName"] = validation.Label;
                    else { data["carrierReference"] = validation.Label; data["carrierName"] = validation.Label; }
                }
                if (profile.Code == "AIR")
                {
                    if (input.OriginDetails.ContainsKey("airlineId") && data["airlineId"] is null) data["airline"] = null;
                    if (input.OriginDetails.ContainsKey("airConnectionAirport") && data["airConnectionAirport"] is null) data["airConnectionAirportName"] = null;
                }
                if ((profile.Code is "FTL" or "LTL") && input.OriginDetails.ContainsKey("roadCarrier") &&
                    !System.Text.Json.Nodes.JsonNode.DeepEquals(oldDetails["roadCarrier"], data["roadCarrierId"]) &&
                    !input.OriginDetails.ContainsKey("roadCapacityConfirmed"))
                    data["roadCapacityConfirmed"] = null;
                if ((profile.Code is "FTL" or "LTL") && data["roadCarrierId"] is not null &&
                    (input.OriginDetails.ContainsKey("roadCarrier") || classificationChanged || input.Route is { Count: > 0 }))
                {
                    if (!Guid.TryParse(data["roadCarrierId"]?.ToString(), out var supplierId) ||
                        !Guid.TryParse(data["polCatalogId"]?.ToString(), out var from) ||
                        !Guid.TryParse(data["poeCatalogId"]?.ToString(), out var to))
                        return Results.BadRequest(new { code = "OPERATIONS_ROAD_ROUTE_REQUIRED" });
                    var verified = await catalog.ValidateRoadCarrierAsync(supplierId, from, to,
                        http.Request.Headers.Authorization.ToString(), ct);
                    if (verified.ErrorCode is not null)
                        return Results.Json(new { code = verified.ErrorCode, field = "roadCarrier" }, statusCode: verified.StatusCode);
                    data["roadCarrierReference"] = verified.Label;
                }
                else if (input.OriginDetails.ContainsKey("roadCarrier")) data["roadCarrierReference"] = null;
                if (input.OriginDetails.ContainsKey("tracking"))
                {
                    var tracking = data["tracking"]?.ToString();
                    tracking = string.IsNullOrWhiteSpace(tracking) ? null : tracking;
                    if (tracking != operation.TrackingNumber)
                    {
                        var previousTracking = new { tracking = operation.TrackingNumber, version = operation.TrackingNumberVersion };
                        operation.TrackingNumber = tracking;
                        operation.TrackingNumberVersion++;
                        OperationsAuditWriter.Case(db,id,stage.Id,actor.Value,"operations.tracking-number.updated",
                            previousTracking,new { tracking, version = operation.TrackingNumberVersion });
                    }
                }
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.details.updated",
                    oldDetails, OperationsOriginDetails.ProjectDetails(data));
            }
            // Keep the linked calendar authoritative even if a stale client edits its ETD or cutoff.
            if ((classificationChanged || input.ItineraryId is not null || input.Etd is not null || input.Eta is not null ||
                input.ConsolidationId is not null || input.ConsolidationReference is not null || input.ConsolidationNumber.HasValue ||
                input.OriginDetails?.Keys.Any(key=>key is "consolidationType" or "consolidationCutoffDate" or "cargoCutoffAt" or "cutoffSiAt") == true) &&
                await OperationsItinerarySelection.ResolveAsync(db, data, operation.ModalityCode, operation.CompanyId, ct) is { } shared)
            {
                if (data["consolidationType"]?.ToString() == "EXTERNAL")
                    return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_ITINERARY_SELECTION_REQUIRED" });
                OperationsConsolidationSchedulePolicy.Link(data, shared);
            }
            try
            {
                if (input.GcfMode?.Trim().ToUpperInvariant() == "MANUAL")
                {
                    if (string.IsNullOrWhiteSpace(input.GcfValue))
                        return Results.BadRequest(new { code = "OPERATIONS_GCF_REFERENCE_INVALID" });
                    data["gcf"] = input.GcfValue;
                }
                if ((classificationChanged || previousOrigin != operation.OriginCountryCode ||
                    previousDestination != operation.DestinationCountryCode || input.GcfMode is not null || input.ItineraryId is not null ||
                    input.ConsolidationId is not null || input.ConsolidationReference is not null || input.ConsolidationNumber.HasValue) &&
                    !await OperationsGcfStore.SyncCaseAsync(db, operation, data, input.GcfMode, previousGcf, actor.Value, DateTimeOffset.UtcNow, ct))
                    return Results.Conflict(new { code = "OPERATIONS_GCF_REFERENCE_CONFLICT" });
            }
            catch (ArgumentException) { return Results.BadRequest(new { code = "OPERATIONS_GCF_REFERENCE_INVALID" }); }
            if (input.Cargo?.Equipment is not null)
            {
                if (input.Cargo.Stage != "COORDINACION_ORIGEN" || input.Equipment is not null ||
                    input.OriginDetails?.ContainsKey("equipment") == true) return Results.BadRequest(new { code="OPERATIONS_ORIGIN_EQUIPMENT_INVALID" });
                var equipmentFailure = await OperationsCargoDetailEndpoints.ApplyEquipmentAsync(operation,input.Cargo,data,
                    catalog,http.Request.Headers.Authorization.ToString(),ct);
                if (equipmentFailure is not null) return equipmentFailure;
                OperationsAuditWriter.Case(db,id,stage.Id,actor.Value,"operations.origin.equipment-plan.updated",
                    previousData["equipmentUnits"],data["equipmentUnits"]);
            }
            else if (!pickupOnly && !OperationsCargoDetail.PreservesEquipment(OperationsCargoDetail.Read(operation.CargoDetailJson),previousData,data))
                return Results.Conflict(new { code = "OPERATIONS_CARGO_DETAIL_EQUIPMENT_REVIEW_REQUIRED" });
            var cargoChanged = false;
            if (input.Cargo is not null)
            {
                if (input.Cargo.Stage != "COORDINACION_ORIGEN") return Results.Forbid();
                var outcome = await OperationsCargoDetailEndpoints.ApplyInTransactionAsync(operation,input.Cargo,
                    actor.Value,data,http,db,access,catalog,clients,configuration,ct);
                if (outcome.Error is not null) return outcome.Error;
                cargoChanged = outcome.Changed;
            }
            if (pickupOnly)
            {
                // The origin editor also normalizes legacy cargo and route data. A pickup-only save
                // must persist only the fields it owns and cannot trigger a route replacement.
                var pickupData = (JsonObject)previousData.DeepClone();
                foreach (var field in new[] { "pickupAddress", "pickupLocations", "requiresPickup", "services", "serviceSelections" })
                    if (data.TryGetPropertyValue(field, out var value)) pickupData[field] = value?.DeepClone();
                data = pickupData;
            }
            OperationsConsolidationTransportProjection.PreserveInheritedOrigin(data, previousData);
            OperationsCargoOverrides.RecalculateLegacyOpening(previousData, data, operation.ModalityCode, operation.CargoDetailJson);
            operation.OpeningDataJson = data.ToJsonString();
            if (input.Status is not null)
            {
                if (!OperationsCaseAccess.HasScope(http.User,"dhole.operations.origin.edit-progress")) return Results.Forbid();
                var outcome=await ApplyOriginStatusAsync(operation,stage,input.Status,actor.Value,db,ct);
                if (outcome.Error is not null) return outcome.Error;
            }
            await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor.Value, stage.DepartmentCode, stage.Id, stage.TeamId, http.User, ct,
                reason: input.RouteCorrectionReason);
            var coverageChanged = previousModality != operation.ModalityCode || currentShipment != shipment ||
                currentTransport != transportType || previousOrigin != operation.OriginCountryCode ||
                previousDestination != operation.DestinationCountryCode ||
                !JsonNode.DeepEquals(previousData["entryCountryCode"], data["entryCountryCode"]);
            if ((input.AssignmentStageId.HasValue || input.AssignmentTeamId.HasValue || input.AssignmentUserId.HasValue) &&
                (!input.GeneralEdit || !input.AssignmentStageId.HasValue || !input.AssignmentTeamId.HasValue ||
                input.OriginTeamId.HasValue || input.OriginUserId.HasValue))
                return Results.BadRequest(new { code = "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID" });
            var explicitStage = input.AssignmentStageId.HasValue
                ? await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == id && s.Id == input.AssignmentStageId.Value, ct) : null;
            if (input.AssignmentStageId.HasValue && (explicitStage is null || explicitStage.DepartmentCode == "APERTURAS" ||
                explicitStage.Status is not ("READY" or "IN_PROGRESS") ||
                !(await access.CanEditAssignedStageAsync(explicitStage.Id, http.User, ct) || await access.IsCaseLeadershipAsync(id, http.User, ct))))
                return Results.Forbid();
            if (explicitStage is not null && explicitStage.Id != stage.Id)
            {
                string? result;
                try
                {
                    result = await OperationsRouteEditCoordinator.AssignExplicitAsync(db, operation, explicitStage, actor.Value,
                        input.AssignmentTeamId, null, OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage"),
                        eligibility, ct);
                }
                catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
                if (result is not null) return result == "FORBIDDEN" ? Results.Forbid() : Results.BadRequest(new { code = result });
            }
            var selectedOrigin = explicitStage?.Id == stage.Id ? input.AssignmentTeamId : input.OriginTeamId;
            var selectedOwner = explicitStage?.Id == stage.Id ? null : input.OriginUserId;
            string? teamResult = null;
            try
            {
                if (!dynamicStage && !pickupOnly) teamResult = await OperationsRouteEditCoordinator.ReconcileAsync(db, operation, stage, actor.Value,
                    previousDestination, coverageChanged, selectedOrigin, selectedOwner,
                    OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage"), eligibility, ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            if (teamResult is not null)
                return teamResult == "FORBIDDEN" ? Results.Forbid() : Results.BadRequest(new { code = teamResult });
            if (classificationChanged || input.Route is { Count: > 0 })
            {
                var itineraryError = await OperationsItineraryRouteEdit.ApplyAsync(db, operation, previousData,
                    currentTransport, transportType, actor.Value, itineraryCatalog, http.Request.Headers.Authorization.ToString(), ct, dynamicStage);
                if (itineraryError is not null) return Results.Conflict(new { code = itineraryError });
            }
            // Synchronize only the Origin POL/POE boundaries in the same transaction.
            // Each later HUB leg retains its own estimates and actual timestamps.
            var departureChanged = !JsonNode.DeepEquals(previousData["etm"], data["etm"]);
            var arrivalChanged = !JsonNode.DeepEquals(previousData["eta"], data["eta"]);
            if (departureChanged || arrivalChanged)
            {
                var itineraryLegs = await db.ItineraryLegs.Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct);
                var (originDeparture, originArrival) = OperationsItineraryCalendarPolicy.OriginLegs(data, itineraryLegs);
                foreach (var leg in itineraryLegs.Where(l => departureChanged && l.Id == originDeparture?.Id || arrivalChanged && l.Id == originArrival?.Id))
                {
                    if (db.Entry(leg).State == EntityState.Deleted || leg.Status == "CANCELLED") continue;
                    var beforeLeg = new { leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc, leg.Version };
                    var departureDate = departureChanged && leg.Id == originDeparture?.Id
                        ? OperationsItineraryCalendarPolicy.Date(data["etm"]?.ToString())
                        : OperationsItineraryCalendarPolicy.Date(leg.EstimatedDepartureAtUtc, leg.EstimatedDepartureOffsetMinutes);
                    var arrivalDate = arrivalChanged && leg.Id == originArrival?.Id
                        ? OperationsItineraryCalendarPolicy.Date(data["eta"]?.ToString())
                        : OperationsItineraryCalendarPolicy.Date(leg.EstimatedArrivalAtUtc, leg.EstimatedArrivalOffsetMinutes);
                    if (!OperationsItineraryCalendarPolicy.Valid(departureDate, arrivalDate))
                        return Results.Conflict(new { code = "OPERATIONS_ESTIMATES_INVALID" });
                    var changed = departureChanged && leg.Id == originDeparture?.Id && OperationsItineraryCalendarPolicy.SetDeparture(leg, departureDate, "ORIGIN");
                    changed |= arrivalChanged && leg.Id == originArrival?.Id && OperationsItineraryCalendarPolicy.SetArrival(leg, arrivalDate, "ORIGIN");
                    if (!changed) continue;
                    if (leg.Status == "COMPLETED") return Results.Conflict(new { code = "OPERATIONS_ITINERARY_HISTORY_PROTECTED" });
                    leg.Version++;
                    OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.itinerary.estimates.synchronized", beforeLeg,
                        new { leg.Id, leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc, leg.Version });
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                        JsonSerializer.Serialize(new { caseId = id, version = operation.Version + 1 })));
                }
            }
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (bookingChanged)
            {
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.booking.updated", previousBooking,
                    new { number = data["bookingNumber"], confirmedDate = data["bookingConfirmedDate"], shippingOrderDate = data["shippingOrderDate"] });
            }
            if (!JsonNode.DeepEquals(previousData["airlineId"], data["airlineId"]))
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.airline.updated",
                    new { airlineId = previousData["airlineId"], airline = previousData["airline"] },
                    new { airlineId = data["airlineId"], airline = data["airline"] });
            var bookingReferenceSaved = input.BookingNumber is not null || input.OriginDetails?.ContainsKey("bookingNumber") == true;
            if (!dynamicStage && !input.GeneralEdit && (bookingChanged || input.OriginDetails?.Keys.Any(key=>key is "bookingNumber" or "bookingConfirmedDate" or "terminalDeliveredAt") == true))
                await TryAdvanceBookingAsync(operation, actor.Value, db, false, ct, bookingReferenceSaved);
            OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.origin.planning.updated",
                before, new { etd, eta, consolidation, po = data["clientPoReference"], invoice = data["invoiceReference"] });
            await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETD",
                before.etd?.ToString(), data["etm"]?.ToString(), "Origen", ct);
            await OperationsOutboxFactory.QueueScheduleChangeAsync(db, operation, "ETA",
                before.eta?.ToString(), data["eta"]?.ToString(), "Origen", ct);
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id, version = operation.Version })));
            if (cargoChanged || input.Cargo?.Equipment is not null)
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.cargo.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            string[] warnings = [];
            try
            {
                await db.SaveChangesAsync(ct);
                // EXW collection details can change without replacing the authorized route or approving a new service.
                var pickupDetailsOnly = exw && operationalPickupEdit;
                if (dynamicStage && !pickupOnly && OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation,
                    previousData.ToJsonString(), previousModality, previousOrigin, previousDestination,
                    pickupDetailsOnly, authorizedPickupServiceId))
                {
                    var update = await OperationsOpeningRouting.ResolveAsync(db, itineraryCatalog, operation,
                        http.Request.Headers.Authorization.ToString(), ct,
                        previousOpening: previousData.ToJsonString(), previousTransport: currentTransport,
                        preserveAcceptedScope: input.Route is { Count: 1 } && input.Route.ContainsKey("pol") &&
                            previousOrigin == operation.OriginCountryCode && !classificationChanged &&
                            input.Incoterm is null && input.OperationType is null && !operationalPickupEdit);
                    update = update with { Plan = update.Plan.ForPlanning() };
                    warnings = update.Plan.OpeningWarnings;
                    var routeError = await OperationsRoutingModification.ApplyAsync(db, operation, update, actor.Value, eligibility, ct, planning: true);
                    if (routeError is not null) return Results.Conflict(new { code = routeError, update.Plan.ReviewReasons });
                }
                else if (pickupDetailsOnly && pickupRouteWasCurrent && pickupRoute is not null)
                {
                    var fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, pickupRoute.SnapshotId);
                    if (pickupRoute.Fingerprint != fingerprint)
                    {
                        pickupRoute.Fingerprint = fingerprint;
                        pickupRoute.Version++;
                        await db.SaveChangesAsync(ct);
                    }
                }
                if (coverageChanged || input.Route is { Count: > 0 } || input.Incoterm is not null || input.OriginTeamId.HasValue ||
                    OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, data) || OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, data) || OperationsAirChecklistPolicy.Applies(operation.ModalityCode, data))
                {
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    if (OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, data) || OperationsAirChecklistPolicy.Applies(operation.ModalityCode, data))
                    {
                        await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                        await db.SaveChangesAsync(ct);
                    }
                }
                if (coverageChanged && stage.Status == "PENDING")
                    await http.RequestServices.GetRequiredService<AssignStageHandler>().HandleAsync(
                        new AssignStageCommand(id, stage.Id, actor.Value), ct);
                if (!dynamicStage) await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, http, db, ct);
                if (dynamicStage && warnings.Length == 0 &&
                    await db.RoutingExecutions.Where(r => r.CaseId == id).Select(r => r.PlanJson).SingleOrDefaultAsync(ct) is { } savedPlan)
                    warnings = JsonSerializer.Deserialize<DynamicRoutingPlan>(savedPlan)?.OpeningWarnings ?? [];
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Ok(new { operation.Id, operation.Version, warnings });
        }).AddEndpointFilter(async (context, next) =>
        {
            var result = await next(context);
            if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status409Conflict } &&
                result is IValueHttpResult { Value: { } body })
            {
                var code = JsonSerializer.SerializeToElement(body);
                if (code.TryGetProperty("code", out var reason))
                    context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OperationsOriginPlanning")
                        .LogWarning("Origin planning conflict {Code}: case {CaseId}, stage {StageId}, expected version {ExpectedVersion}",
                            reason.GetString(), context.Arguments.OfType<Guid>().FirstOrDefault(),
                            context.HttpContext.Request.Query["stageId"].ToString(),
                            context.Arguments.OfType<UpdateOriginPlanningRequest>().Single().ExpectedVersion);
            }
            return result;
        });

        // Manual origin progression, not a claim of confirmed physical departure.
        // IN_TRANSIT is exclusively handled by evidence-backed departure confirmation.
        api.MapPost("/cases/{id:guid}/origin/progress", async (
            Guid id, Guid? stageId, UpdateOriginStatusRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.origin.edit-progress")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null ||
                !OperationsCaseAccess.HasScope(http.User, "operations.origin.update") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
            var stage = await OriginStages(db, id, stageId).SingleOrDefaultAsync(ct);
            if (operation is null || stage is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED" ||
                stage.Status is not ("READY" or "IN_PROGRESS") ||
                !await access.CanEditAssignedStageAsync(stage.Id, http.User, ct))
                return Results.Forbid();

            var outcome = await ApplyOriginStatusAsync(operation,stage,input,actor.Value,db,ct);
            if (outcome.Error is not null) return outcome.Error;
            var progress = outcome.Progress!;
            if (!outcome.Changed) return Results.Ok(new { progress.StatusCode, progress.Version });
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            operation.Version++;
            try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "ORIGIN_VERSION_CONFLICT" });
            }
            return Results.Ok(new { progress.StatusCode, progress.Version });
        });

        return app;
    }

    internal static async Task<(OperationsOriginProgress? Progress,bool Changed,IResult? Error)> ApplyOriginStatusAsync(
        OperationsCase operation, OperationsCaseStage stage, UpdateOriginStatusRequest input, Guid actor,
        OperationsDbContext db, CancellationToken ct)
    {
        var status=input.StatusCode?.Trim().ToUpperInvariant();
        var allowed=OperationsOriginStatusPolicy.Allowed(operation.ModalityCode,operation.OpeningDataJson);
        if (status is null || !allowed.Contains(status,StringComparer.Ordinal))
            return (null,false,Results.BadRequest(new {code="ORIGIN_STATUS_NOT_APPLICABLE"}));
        var progress=await db.OriginProgress.SingleOrDefaultAsync(x=>x.CaseStageId==stage.Id,ct);
        if (progress?.ActualDepartureAtUtc is not null)
            return (null,false,Results.Conflict(new {code="ORIGIN_ALREADY_IN_TRANSIT"}));
        var currentVersion=progress?.Version ?? 0L;
        if (currentVersion!=input.ExpectedVersion)
            return (null,false,Results.Conflict(new {code="ORIGIN_VERSION_CONFLICT",currentVersion}));
        var before=progress?.StatusCode ?? "ORIGIN_COORDINATION";
        if (progress is null)
        {
            progress=new OperationsOriginProgress {CaseStageId=stage.Id,Version=0};
            if (before==status) return (progress,false,null);
            db.OriginProgress.Add(progress);
        }
        if (before==status) return (progress,false,null);
        progress.StatusCode=status;progress.UpdatedAtUtc=DateTimeOffset.UtcNow;progress.Version++;
        if (stage.Status=="READY")
        {
            stage.Status="IN_PROGRESS";stage.StartedAtUtc ??=DateTimeOffset.UtcNow;stage.Version++;
        }
        OperationsAuditWriter.Case(db,operation.Id,stage.Id,actor,"operations.origin.status.changed",
            new {status=before},new {status,progress.Version});
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.origin.status-changed.v1",
            JsonSerializer.Serialize(new {caseId=operation.Id,stageId=stage.Id,statusCode=status,version=operation.Version+1})));
        return (progress,true,null);
    }

    // Case revision belongs to the caller; booking and document writes are atomic with status and outbox.
    internal static Task TryAdvanceBookingAsync(OperationsCase operation, Guid actor,
        OperationsDbContext db, bool incomingShippingOrder, CancellationToken ct, bool bookingReferenceSaved = false) =>
        OperationsOriginBookingSynchronizer.TryAdvanceAsync(operation, actor, db, incomingShippingOrder, ct, bookingReferenceSaved);

    private static string? NormalizeIso(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();

    private static bool ValidIso(string? code) =>
        code is null || (code.Length == 2 && code.All(c => c is >= 'A' and <= 'Z'));

    internal static async Task<bool> CanEditApertureAsync(Guid id, Guid actor,
        HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
        CancellationToken ct)
    {
        var mayUpdate = OperationsCaseAccess.HasScope(http.User, "operations.case.update");
        var mayReview = OperationsCaseAccess.HasScope(http.User, "operations.aperture.validation.review");
        if ((!mayUpdate && !mayReview) || !await access.CanReadAsync(id, http.User, ct)) return false;
        var operation = await db.Cases.AsNoTracking()
            .Where(c => c.Id == id)
            .Select(c => new { c.Status, c.ApertureType, c.CreatedBy })
            .SingleOrDefaultAsync(ct);
        if (operation is null ||
            operation.Status is not ("DRAFT" or "PENDING_VALIDATION" or "APERTURA_REQUIERE_CAMBIOS"))
            return false;
        if (mayUpdate && (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User))) return true;
        if (mayUpdate && operation.ApertureType == "MANUAL" && operation.CreatedBy == actor) return true;
        var stage = await db.CaseStages.AsNoTracking()
            .Where(s => s.CaseId == id && s.DepartmentCode == "APERTURAS" &&
                s.Status != "COMPLETED" && s.Status != "SKIPPED")
            .Select(s => new { s.Id, s.TeamId }).SingleOrDefaultAsync(ct);
        if (stage is null) return false;
        if (mayUpdate && await access.CanEditAssignedStageAsync(stage.Id, http.User, ct)) return true;
        return mayReview && operation.Status == "PENDING_VALIDATION" &&
            await db.ApertureValidations.AnyAsync(v => v.CaseStageId == stage.Id && v.TeamId == stage.TeamId && v.UserId == actor && v.Status == "PENDING" &&
                db.TeamMembers.Any(m => m.TeamId == v.TeamId && m.UserId == actor && m.Team.IsActive) &&
                !db.ApertureValidations.Any(previous => previous.CaseStageId == v.CaseStageId && previous.Status == "PENDING" && previous.Slot < v.Slot), ct);
    }

}
