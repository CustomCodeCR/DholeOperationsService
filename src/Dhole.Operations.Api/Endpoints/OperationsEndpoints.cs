using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Api.Integrations;
using System.Net;
using System.Net.Http.Headers;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsEndpoints
{
    public sealed record NewCaseRequest(
        Guid CompanyId, Guid AccountId, string ModalityCode,
        Guid? ExecutiveUserId = null, short Priority = 1, decimal ComplexityPoints = 1m,
        string? OriginCountryCode = null, string? DestinationCountryCode = null,
        System.Text.Json.JsonElement? OpeningData = null, Guid? QuoteRateId = null, OperationsCargoDetail.InitialInput? InitialCargo = null);

    public sealed record UpdateCaseUrgencyRequest(bool? IsUrgent, long ExpectedVersion);
    public sealed record ManagementValidationRequest(bool Pending, long ExpectedCaseVersion, long ExpectedStageVersion, string Reason);
    public sealed record ManagementValidationStage(Guid StageId, string DepartmentCode, long StageVersion,
        bool Pending, bool CanRequest, bool CanResolve);

    public sealed record GcfSequenceRequest(int Year, long NextNumber, long ExpectedNextNumber, string Reason);
    public sealed record IdtraSequenceRequest(long NextNumber, long ExpectedNextNumber, string Reason);
    public sealed record NewTeamRequest(Guid CompanyId, string DepartmentCode, string Name);
    public sealed record NewMemberRequest(Guid UserId, decimal CapacityPoints, bool IsSupervisor, bool IsAvailable = true, string? RoleCode = null);
    public sealed record NewMembersBatchRequest(Guid[] UserIds, decimal CapacityPoints,
        bool IsSupervisor, bool IsAvailable = true, string? RoleCode = null);
    public sealed record OrganizationMembersRequest(Guid[] TeamIds, Guid[] UserIds,
        decimal CapacityPoints, bool IsAvailable = true);
    public sealed record NewAssignmentRuleRequest(
        Guid TeamId, string DepartmentCode, string? ModalityCode,
        string? OriginCountryCode, string? DestinationCountryCode, int Priority = 0);
    public sealed record NewDocumentRequest(
        string DocumentTypeCode, Guid StorageFileId, string FileName, string MimeType, string? Sha256);

    private static string ValidateOpeningData(System.Text.Json.JsonElement? element)
    {
        if (element is null || element.Value.ValueKind is System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined)
            return "{}";
        if (element.Value.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new ArgumentException("Opening data must be a JSON object.");
        var json = element.Value.GetRawText();
        if (json.Length > 65536)
            throw new ArgumentException("Opening payload exceeds maximum size.");
        // Operational requirements are captured for the opening, not re-priced here.
        // Detailed validation occurs before approval; incomplete drafts are permitted.
        var data = OperationsCargoMeasurements.Parse(json);
        OperationsCargoMeasurements.RejectOriginOnCreate(data);
        OperationsCargoMeasurements.NormalizeOpening(data);
        return data.ToJsonString();
    }

    public static IEndpointRouteBuilder MapOperationsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();

        // Read-only diagnosis before any historical status normalization. Never writes or infers a
        // normalized status from a legacy label alone.
        api.MapGet("/cases/status-diagnostics", async (int? page, int? pageSize, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            if (!OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                (!admin && !OperationsCaseAccess.HasGlobalCaseAccess(http.User))) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!admin && company is null) return Results.Forbid();
            var currentPage = Math.Clamp(page ?? 1, 1, 1000000);
            var size = Math.Clamp(pageSize ?? 50, 1, 100);
            var visible = access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company);
            var total = await visible.CountAsync(ct);
            var cases = await (from c in visible
                join f in OperationsCaseListFilters.Project(visible, db) on c.Id equals f.CaseId
                orderby c.Id
                select new { c.Id, c.Idtra, c.ModalityCode, c.Status, c.FinancialStatusCode, c.Version,
                    f.StageId, ProjectedStatus = f.StatusCode })
                .Skip((currentPage - 1) * size).Take(size).ToArrayAsync(ct);
            var ids = cases.Select(c=>c.Id).ToArray();
            var stages = await db.CaseStages.AsNoTracking().Where(s=>ids.Contains(s.CaseId))
                .Select(s=>new { s.Id, s.CaseId, s.DepartmentCode, s.Status, s.TeamId, s.DestinationCommonJson })
                .ToArrayAsync(ct);
            var stageIds = stages.Select(s=>s.Id).ToArray();
            var origins = await db.OriginProgress.AsNoTracking().Where(o=>stageIds.Contains(o.CaseStageId))
                .Select(o=>new { o.CaseStageId, o.StatusCode }).ToDictionaryAsync(o=>o.CaseStageId, o=>o.StatusCode, ct);
            var rows = cases.Select(c=>new
            {
                c.Id, c.Idtra, c.ModalityCode, c.Status, c.Version, c.StageId, c.ProjectedStatus,
                projection = OperationsStatusNormalizationDiagnostic.Classify(c.ProjectedStatus),
                finance = OperationsStatusNormalizationDiagnostic.Classify(c.FinancialStatusCode),
                stages = stages.Where(s=>s.CaseId==c.Id).Select(s=>new
                {
                    s.Id, s.DepartmentCode, s.Status, s.TeamId,
                    origin = origins.TryGetValue(s.Id, out var originCode)
                        ? OperationsStatusNormalizationDiagnostic.Classify(originCode) : null,
                    destinationScopes = OperationsDestinationCommonPolicy.Read(s.DestinationCommonJson)
                        .Select(scope=>new { scopeId=scope.Key,
                            status=OperationsStatusNormalizationDiagnostic.Classify(scope.Value.OperationalStatusCode) })
                })
            });
            return Results.Ok(new { readOnly=true, total, page=currentPage, pageSize=size, rows });
        });

        api.MapGet("/idtra-sequence", async (HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            return Results.Ok(new { nextNumber = await Dhole.Operations.Persistence.Cases.OperationsCaseStore.ReadNextIdtraAsync(db, ct) });
        });
        api.MapPut("/idtra-sequence", async (IdtraSequenceRequest request, HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(request.Reason)) return Results.BadRequest(new { code = "IDTRA_REASON_REQUIRED" });
            try
            {
                var next = await Dhole.Operations.Persistence.Cases.OperationsCaseStore.ConfigureNextIdtraAsync(
                    db, request.NextNumber, request.ExpectedNextNumber, actor.Value, request.Reason, ct);
                return next.HasValue ? Results.Ok(new { nextNumber = next.Value })
                    : Results.Conflict(new { code = "IDTRA_SEQUENCE_CHANGED_OR_CANNOT_DECREASE" });
            }
            catch (ArgumentException) { return Results.BadRequest(new { code = "IDTRA_SEQUENCE_INVALID" }); }
        });

        OperationsCancellationEndpoints.Map(api);
        OperationsGcfHistoryEndpoints.Map(api);
        OperationsRoadDocumentDraftEndpoints.Map(api);
        OperationsRoadOcrEndpoints.Map(api);
        OperationsRoadManifestPreparationEndpoints.Map(api);

        api.MapGet("/gcf-sequence", async (int? year, HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            var selectedYear = year ?? OperationsGcfPolicy.IssueYear(DateTimeOffset.UtcNow);
            if (selectedYear is < 1 or > 9999) return Results.BadRequest(new { code = "GCF_SEQUENCE_INVALID" });
            return Results.Ok(new { year = selectedYear, nextNumber =
                await Dhole.Operations.Persistence.Cases.OperationsGcfStore.ReadNextAsync(db, selectedYear, ct) });
        });
        api.MapPut("/gcf-sequence", async (GcfSequenceRequest request, HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(request.Reason)) return Results.BadRequest(new { code = "GCF_REASON_REQUIRED" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var next = await Dhole.Operations.Persistence.Cases.OperationsGcfStore.ConfigureNextAsync(
                    db, request.Year, request.NextNumber, request.ExpectedNextNumber, actor.Value, request.Reason, ct);
                if (!next.HasValue) return Results.Conflict(new { code = "GCF_SEQUENCE_CHANGED_OR_CANNOT_DECREASE" });
                await tx.CommitAsync(ct);
                return Results.Ok(new { year = request.Year, nextNumber = next.Value });
            }
            catch (ArgumentException) { return Results.BadRequest(new { code = "GCF_SEQUENCE_INVALID" }); }
        });

        // Resolves the current tenant on the server. The client never infers a
        // company from a user, a selected CRM account, or a hard-coded GUID.
        api.MapGet("/apertures/create-context", async (
            HttpContext http, OperationsCaseAccess access, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.apertures.view-create-context")) return Results.Forbid();
            if (!OperationsCaseAccess.HasScope(http.User, "operations.case.create"))
                return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            return Results.Ok(new { companyId = company, airCargoFactor=OperationsCargoDetailEndpoints.AirFactor(configuration) });
        });

        api.MapPost("/cases", async (
            NewCaseRequest request, HttpContext http, CreateManualCaseHandler handler,
            OperationsCaseAccess access, OperationsCrmAccountResolver crm, OperationsOpeningCatalogValidator catalogValidator, AssignStageHandler originAssigner, OperationsDbContext db,
            ILoggerFactory loggerFactory, IHttpClientFactory clients, IConfiguration configuration, OperationsItineraryCatalog itineraryCatalog, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.case.create") ||
                (!OperationsCaseAccess.IsSystemAdministrator(http.User) && company != request.CompanyId))
                return Results.Forbid();
            if (request.QuoteRateId.HasValue && !OperationsCaseAccess.CanLinkQuote(http.User)) return Results.Forbid();
            if (request.QuoteRateId == Guid.Empty) return Results.BadRequest(new { code = "QUOTE_OPTION_REQUIRED" });
            if (request.AccountId == Guid.Empty) return Results.BadRequest(new { code = "CRM_ACCOUNT_REQUIRED" });
            var crmAccount = await crm.ResolveAsync(request.AccountId,
                http.Request.Headers.Authorization.ToString(), ct);
            if (crmAccount.ErrorCode is not null)
                return Results.Json(new { code = crmAccount.ErrorCode }, statusCode: crmAccount.StatusCode);
            try
            {
                var openingData = ValidateOpeningData(request.OpeningData);
                var opening = OperationsCargoMeasurements.Parse(openingData);
                if (opening.TryGetPropertyValue("itinerarySelectionId", out var itinerarySelection) && itinerarySelection is not null)
                {
                    if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read")) return Results.Forbid();
                    if (!await OperationsItinerarySelection.ApplyAsync(db, opening, itinerarySelection.ToString(), request.ModalityCode.Trim().ToUpperInvariant(), request.CompanyId, ct))
                        return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                }
                else if (Guid.TryParse(opening["sharedItineraryId"]?.ToString(), out var manualItinerary))
                {
                    if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read")) return Results.Forbid();
                    if (!await OperationsItinerarySelection.ApplyAsync(db, opening, manualItinerary.ToString(), request.ModalityCode.Trim().ToUpperInvariant(), request.CompanyId, ct))
                        return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                }
                opening.Remove("itinerarySelectionId");
                opening.Remove("customerChangeBaseline");
                var divisionResult = await crm.ValidateDivisionAsync(request.AccountId, opening,
                    http.Request.Headers.Authorization.ToString(), null, ct);
                if (divisionResult.ErrorCode is not null)
                    return Results.Json(new { code = divisionResult.ErrorCode }, statusCode: divisionResult.StatusCode);
                var participantResult = await crm.ValidateOpeningParticipantsAsync(opening, opening, null, http.Request.Headers.Authorization.ToString(), ct);
                if (participantResult.ErrorCode is not null)
                    return Results.Json(new { code = participantResult.ErrorCode }, statusCode: participantResult.StatusCode);
                if (opening.ContainsKey("airlineId"))
                {
                    var transport = OperationsOriginTransport.Normalize(opening["transportType"]?.ToString(),
                        opening["shipmentType"]?.ToString() ?? request.ModalityCode);
                    var airline = await catalogValidator.ApplyOpeningAirlineAsync(opening, transport,
                        http.Request.Headers.Authorization.ToString(), ct);
                    if (airline.ErrorCode is not null)
                        return Results.Json(new { code = airline.ErrorCode, field = "airlineId" }, statusCode: airline.StatusCode);
                }
                openingData = opening.ToJsonString();
                var missing = OperationsOpeningDraftValidator.MissingFields(request.ModalityCode, openingData, manualOpening: true);
                if (missing.Length > 0)
                    return Results.Conflict(new { code = "APERTURE_MISSING_REQUIRED_FIELDS", missingFields = missing });
                var catalogResult = await catalogValidator.ValidateAsync(openingData, http.Request.Headers.Authorization.ToString(), ct);
                if (catalogResult.ErrorCode is not null)
                    return Results.Json(new { code = catalogResult.ErrorCode, missingFields = catalogResult.Fields }, statusCode: catalogResult.StatusCode);
                OperationsCargoDetail.InitialDetail? initialCargo = null;
                if (request.InitialCargo is { } initial)
                {
                    if (initial.Lines is null || initial.EquipmentIds is null)
                        return Results.BadRequest(new {code="CARGO_INVALID"});
                    if (initial.Lines.Length > 0)
                    {
                        var detail = new OperationsCargoDetail.Detail(OperationsCargoDetail.Modality(request.ModalityCode,opening),
                            OperationsCargoDetailEndpoints.AirFactor(configuration),initial.Lines);
                        // Check the entire mapping and all measurements before any IDTRA can be allocated.
                        OperationsCargoDetail.BindInitial(new(initial.EquipmentIds,detail),Guid.Empty,request.ModalityCode,opening);
                        var validated = await OperationsCargoDetailEndpoints.VerifyLinesAsync(initial.Lines,null,
                            catalogValidator,clients,http.Request.Headers.Authorization.ToString(),ct);
                        if (validated.Error is not null) return validated.Error;
                        initialCargo=new(initial.EquipmentIds,detail with { Lines=validated.Lines! });
                    }
                }
                var routing = configuration.GetValue<bool>("OperationsRoutingExecution:Enabled")
                    ? await OperationsOpeningRouting.ResolveAsync(db, itineraryCatalog, new OperationsCase {
                        CompanyId = request.CompanyId, ModalityCode = request.ModalityCode, OpeningDataJson = openingData,
                        OriginCountryCode = request.OriginCountryCode, DestinationCountryCode = request.DestinationCountryCode
                    }, http.Request.Headers.Authorization.ToString(), ct, draft: true)
                    : null;
                var result = await handler.HandleAsync(
                    new CreateManualCaseCommand(request.CompanyId,
                        request.AccountId, crmAccount.ExecutiveUserId!.Value, request.ModalityCode,
                        request.Priority, request.ComplexityPoints, actor.Value,
                        request.OriginCountryCode, request.DestinationCountryCode,
                        openingData, SendDirectlyToOrigin: true, QuoteRateId: request.QuoteRateId, InitialCargo: initialCargo, Routing: routing), ct);
                if (routing is null)
                {
                    try
                    {
                        await originAssigner.HandleAsync(new AssignStageCommand(result.Id, result.InitialStageId, actor.Value), ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        loggerFactory.CreateLogger("OperationsManualOrigin").LogWarning(ex,
                            "Origin assignment pending for {CaseId}; worker will reconcile", result.Id);
                    }
                }
                return Results.Created($"/api/operations/cases/{result.Id}", result);
            }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        // Read current CRM operations contacts for the case's own customer account.
        // Never maintain a shadow copy of personal contact data in Operations.
        api.MapGet("/cases/{id:guid}/operations-contacts", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IHttpClientFactory factory, IConfiguration configuration, CancellationToken ct, bool? directory) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.cases.view-contacts")) return Results.Forbid();
            if (!OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var record = await db.Cases.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.AccountId, x.OpeningDataJson }).SingleOrDefaultAsync(ct);
            if (record is null) return Results.NotFound();
            var data = OperationsCargoMeasurements.Parse(record.OpeningDataJson);
            var query = directory == true ? "?includeDirectory=true" : "";
            if (directory != true && data["crmDivisionId"] is System.Text.Json.Nodes.JsonValue division &&
                division.TryGetValue<string>(out var divisionId) && !string.IsNullOrWhiteSpace(divisionId))
            {
                if (!Guid.TryParse(divisionId, out var parsed))
                    return Results.Conflict(new { code = "CRM_DIVISION_INVALID" });
                query = $"?divisionId={parsed:D}";
            }

            // This URI is deployment-owned; never accept an arbitrary URL from callers.
            var configured = configuration["Crm:ApiBaseUrl"];
            if (!Uri.TryCreate(configured, UriKind.Absolute, out var baseUrl) ||
                (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrWhiteSpace(baseUrl.UserInfo))
                return Results.Problem(statusCode: 503, title: "CRM reference service is not configured");

            var actor = OperationsCaseAccess.UserId(http.User);
            var serviceKey = configuration["Crm:OperationsAcceptance:InternalServiceKey"];
            if (actor is null) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(serviceKey))
                return Results.Problem(statusCode: 503, title: "Internal CRM contacts key not configured");
            var url = new Uri(new Uri(baseUrl.ToString().TrimEnd('/') + "/"),
                $"api/internal/crm/operations/accounts/{record.AccountId:D}/contacts{query}");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("X-Dhole-Service-Key", serviceKey);
            request.Headers.TryAddWithoutValidation("X-Dhole-Operations-Actor", actor.Value.ToString("D"));
            try
            {
                using var response = await factory.CreateClient("crm-operations-contacts")
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode == HttpStatusCode.Forbidden) return Results.Forbid();
                if (response.StatusCode == HttpStatusCode.Unauthorized) return Results.Unauthorized();
                if (response.StatusCode == HttpStatusCode.NotFound) return Results.NotFound();
                if (!response.IsSuccessStatusCode)
                    return Results.Problem(statusCode: 503, title: "CRM operations contacts temporarily unavailable");
                var body = await response.Content.ReadAsStringAsync(ct);
                return Results.Content(body, "application/json");
            }
            catch (HttpRequestException)
            {
                return Results.Problem(statusCode: 503, title: "CRM operations contacts temporarily unavailable");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                return Results.Problem(statusCode: 503, title: "CRM operations contacts request timed out");
            }
        });

        api.MapGet("/cases/{id:guid}", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!await access.CanReadCaseNavigationAsync(id, http.User, "dhole.operations.cases.view-detail", ct)) return Results.Forbid();
            var documentOnly = !await access.CanReadAsync(id, http.User, ct);
            var result = await db.Cases.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new
                {
                    x.Id, x.Idtra, x.CompanyId, x.AccountId, x.ExecutiveUserId,
                    x.ModalityCode, x.OriginCountryCode, x.DestinationCountryCode,
                    x.ApertureType, x.SourceQuoteId, x.SourceQuoteOptionId,
                    x.Status, x.Priority, x.IsUrgent, x.ComplexityPoints, x.CreatedBy, x.CreatedAtUtc,
                    x.UpdatedAtUtc, x.Version, x.OpeningDataJson,
                    CanManageUrgency = false,
                    OperationalStatusCode=(string?)null, OperationalStatusLabel=(string?)null,
                    FinancialStatusCode=(string?)null, FinancialStatusLabel=(string?)null,
                    FinancialStatusOptions=Array.Empty<OperationsOperationalStatusCatalog.Definition>(),
                    ManagementValidationLabel=(string?)null,
                    ManagementValidationStages=Array.Empty<ManagementValidationStage>(),
                    x.CancellationReason, x.CancelledBy, x.CancelledByName, x.CancelledAtUtc,
                    Stages = x.Stages.Where(s => !documentOnly || s.DepartmentCode == "DOCUMENTACION").Select(s => new { s.Id, s.DepartmentCode, s.Status, s.TeamId, s.Version })
                }).SingleAsync(ct);
            var opening = OperationsOriginDetails.ReadForClient(result.OpeningDataJson);
            if (!documentOnly && result.Status is not ("COMPLETED" or "CANCELLED"))
            {
                var dates = OperationsCargoMeasurements.Parse(opening);
                var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct);
                OperationsItineraryCalendarPolicy.ProjectOrigin(dates, legs);
                opening = dates.ToJsonString();
            }
            if (documentOnly)
            {
                var shared = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(opening));
                var permitted = new System.Text.Json.Nodes.JsonObject();
                foreach (var field in new[] { "clientName", "shipmentType", "pol", "poe", "pod", "polId", "poeId", "podId",
                    "cargoDescription", "actualWeightValue", "actualWeightUnit", "estimatedWeightValue", "estimatedWeightUnit",
                    "volumeValue", "volumeUnit", "packageCount", "bookingNumber", "booking", "gcf", "incoterm",
                    "shipper", "consignee", "notify", "shipperName", "consigneeName", "notifyName", "hbl", "mbl" })
                    if (shared.TryGetPropertyValue(field, out var value)) permitted[field] = value?.DeepClone();
                opening = permitted.ToJsonString();
            }
            var updatedAtUtc = await OperationsCaseLastUpdate.ReadAsync(db, id, result.UpdatedAtUtc, ct);
            var canManageUrgency = !documentOnly && result.Status is not ("CANCELLED" or "COMPLETED") &&
                OperationsCaseAccess.CanManageUrgency(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) == result.CompanyId;
            var statusFacet = documentOnly ? null : await OperationsCaseListFilters.Project(db.Cases.AsNoTracking().Where(c=>c.Id==id),db).SingleOrDefaultAsync(ct);
            var operationForFinance = documentOnly ? null : await db.Cases.AsNoTracking().SingleAsync(c=>c.Id==id,ct);
            var financeEdit = operationForFinance is not null && await OperationsClosureEndpoints.MayApprove(http,db,operationForFinance,"FINANCIAL",ct);
            var financeVisible = operationForFinance is not null && (financeEdit || OperationsCaseAccess.HasGlobalCaseAccess(http.User) ||
                OperationsCaseAccess.HasScope(http.User,"operations.case.read-all") || OperationsCaseAccess.IsSystemAdministrator(http.User));
            var catalog = OperationsOperationalStatusCatalog.All;
            var financeCode = financeVisible ? statusFacet?.FinancialStatusCode : null;
            var managementStages = new List<ManagementValidationStage>();
            var managementCompany = OperationsCaseAccess.IsSystemAdministrator(http.User) ? null : await access.ResolveCompanyIdAsync(http.User,ct);
            var readableStages = await access.FilterReadableStageInstances(http.User,managementCompany)
                .Where(s=>s.CaseId==id).ToArrayAsync(ct);
            var leadership = await access.IsCaseLeadershipAsync(id,http.User,ct);
            foreach (var stage in readableStages)
            {
                var pending = stage.ManagementValidationPending && result.Status!="CANCELLED";
                var request = !pending && result.Status is not ("CANCELLED" or "COMPLETED") &&
                    stage.Status is not ("COMPLETED" or "SKIPPED") &&
                    (await access.CanEditAssignedStageAsync(stage.Id,http.User,ct) || stage.DepartmentCode=="DOCUMENTACION" && await access.CanWorkDocumentationAsync(id,http.User,ct));
                if (pending || request)
                    managementStages.Add(new(stage.Id,stage.DepartmentCode,stage.Version,pending,request,pending && leadership));
            }
            return Results.Ok(result with { OpeningDataJson = opening, UpdatedAtUtc = updatedAtUtc, CanManageUrgency = canManageUrgency,
                OperationalStatusCode=statusFacet?.StatusCode, OperationalStatusLabel=catalog.FirstOrDefault(d=>d.Code==statusFacet?.StatusCode)?.Label,
                FinancialStatusCode=financeCode, FinancialStatusLabel=catalog.FirstOrDefault(d=>d.Code==financeCode)?.Label,
                ManagementValidationLabel=catalog.Single(d=>d.Code==OperationsOperationalStatusCatalog.ManagementValidation).Label,
                ManagementValidationStages=managementStages.ToArray(),
                FinancialStatusOptions=financeEdit ? catalog.Where(d=>d.Stage=="Finanzas" &&
                    OperationsOperationalProgressPolicy.CanRecordFinance(financeCode,d.Code,result.Status)).ToArray() : [] });
        });

        api.MapPost("/cases/{id:guid}/stages/{stageId:guid}/management-validation", async (
            Guid id, Guid stageId, ManagementValidationRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.ExpectedCaseVersion < 1 || input.ExpectedStageVersion < 1 ||
                string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000)
                return Results.BadRequest(new {code="OPERATIONS_MANAGEMENT_VALIDATION_REASON_REQUIRED"});
            if (!await access.CanReadStageInstanceAsync(id,stageId,http.User,ct) ||
                !(input.Pending ? await access.CanEditAssignedStageAsync(stageId,http.User,ct) ||
                    await db.CaseStages.AsNoTracking().AnyAsync(s=>s.CaseId==id && s.Id==stageId && s.DepartmentCode=="DOCUMENTACION",ct) && await access.CanWorkDocumentationAsync(id,http.User,ct)
                    : await access.IsCaseLeadershipAsync(id,http.User,ct))) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
                await OperationsStageChecklistGate.LockAsync(db,id,ct);
                var operation = await db.Cases.SingleOrDefaultAsync(c=>c.Id==id,ct);
                var stage = await db.CaseStages.SingleOrDefaultAsync(s=>s.CaseId==id && s.Id==stageId,ct);
                if (operation is null || stage is null) return Results.NotFound();
                // Recheck stage ACL in the transaction before modifying the instance.
                if (!await access.CanReadStageInstanceAsync(id,stageId,http.User,ct) ||
                    !(input.Pending ? await access.CanEditAssignedStageAsync(stageId,http.User,ct) || stage.DepartmentCode=="DOCUMENTACION" && await access.CanWorkDocumentationAsync(id,http.User,ct)
                        : await access.IsCaseLeadershipAsync(id,http.User,ct))) return Results.Forbid();
                if (operation.Status=="CANCELLED" || stage.Status=="SKIPPED" ||
                    input.Pending && (operation.Status=="COMPLETED" || stage.Status=="COMPLETED"))
                    return Results.Conflict(new {code="OPERATIONS_MANAGEMENT_VALIDATION_INACTIVE"});
                if (stage.ManagementValidationPending==input.Pending)
                    return Results.Ok(new {caseId=id,stageId,caseVersion=operation.Version,stageVersion=stage.Version,pending=input.Pending,duplicate=true});
                if (operation.Version!=input.ExpectedCaseVersion || stage.Version!=input.ExpectedStageVersion)
                    return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});
                var previous=stage.ManagementValidationPending;
                stage.ManagementValidationPending=input.Pending;
                stage.Version++;
                OperationsAuditWriter.Case(db,id,stageId,actor.Value,"operations.management-validation.changed",
                    new {pending=previous,stageStatus=stage.Status},new {pending=input.Pending,stageStatus=stage.Status,operation.Idtra,
                        stage.TeamId,reason=input.Reason.Trim(),correlationId=http.TraceIdentifier,stage.Version,operationVersion=operation.Version+1});
                await OperationsWorkflow2027Endpoints.Changed(db,operation,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {caseId=id,stageId,caseVersion=operation.Version,stageVersion=stage.Version,pending=input.Pending,duplicate=false});
            }
            catch (DbUpdateConcurrencyException) {return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
            catch (Npgsql.PostgresException ex) when (ex.SqlState is "40001" or "40P01")
            {return Results.Conflict(new {code="OPERATIONS_CASE_VERSION_CONFLICT"});}
        });

        api.MapPatch("/cases/{id:guid}/urgency", async (
            Guid id, UpdateCaseUrgencyRequest request, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.CanManageUrgency(http.User)) return Results.Forbid();
            if (request.IsUrgent is not { } urgent || request.ExpectedVersion < 1)
                return Results.BadRequest(new { code = "OPERATIONS_CASE_URGENCY_INVALID" });

            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (company is null) return Results.Forbid();
            var operation = await access.FilterVisibleCases(db.Cases.Where(c => c.Id == id && c.CompanyId == company),
                http.User, company).SingleOrDefaultAsync(ct);
            if (operation is null) return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED")
                return Results.Conflict(new { code = "OPERATIONS_CASE_URGENCY_INACTIVE" });
            if (operation.IsUrgent == urgent)
                return Results.Ok(new { operation.IsUrgent, operation.Version });
            if (operation.Version != request.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });

            var before = new { operation.IsUrgent, operation.Version };
            operation.IsUrgent = urgent;
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, null, OperationsCaseAccess.UserId(http.User)!.Value,
                "operations.case.urgency.changed", before,
                new { operation.IsUrgent, operation.Version, operation.Idtra, operation.CompanyId,
                    correlationId = http.TraceIdentifier, impersonatorId = http.User.FindFirst("impersonator_user_id")?.Value });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                System.Text.Json.JsonSerializer.Serialize(new { caseId = id, version = operation.Version }), http.TraceIdentifier));
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            }
            return Results.Ok(new { operation.IsUrgent, operation.Version });
        });

        // Server-side filtering is required: a page-local search hides authorized
        // IDTRAs on later pages and makes dashboard counters disagree with Trámites.
        api.MapGet("/cases", async (
            int? page, int? pageSize, string? q, string? status, string? apertureType, Guid? accountId, bool? unassigned, Guid? teamId,
            DateOnly? createdFrom, DateOnly? createdTo, string? createdSort,
            string? accountIds, DateOnly? updatedFrom, DateOnly? updatedTo, string? updatedSort,
            string? stageStatuses, string? operatorIds, bool? withoutOperator, string? quotePresence, bool? includeFilterOptions,
            DateOnly? etdFrom, DateOnly? etdTo, string? etdSort, DateOnly? etaFrom, DateOnly? etaTo, string? etaSort,
            DateOnly? cargoReadyFrom, DateOnly? cargoReadyTo, string? urgency, bool? includeOperationalReferences,
            HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, OperationsAssignedUserLabels labels, IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.case.read"))
                return Results.Forbid();
            var isAdmin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!isAdmin && company is null) return Results.Forbid();
            if (etdFrom > etdTo || etaFrom > etaTo || cargoReadyFrom > cargoReadyTo ||
                urgency is not (null or "" or "urgent" or "normal") ||
                (etdSort is not null && etdSort is not ("asc" or "desc")) ||
                (etaSort is not null && etaSort is not ("asc" or "desc")) ||
                new[] { createdSort, updatedSort, etdSort, etaSort }.Count(x => x != null) > 1 ||
                createdFrom > createdTo || createdFrom == DateOnly.MaxValue || createdTo == DateOnly.MaxValue ||
                updatedFrom > updatedTo || updatedFrom == DateOnly.MaxValue || updatedTo == DateOnly.MaxValue ||
                (updatedSort is not null && updatedSort is not ("asc" or "desc")) ||
                (createdSort is not null && updatedSort is not null) ||
                (createdSort is not null && createdSort is not ("asc" or "desc")) ||
                q is { Length: > 120 } || status is { Length: > 40 } || stageStatuses is { Length: > 2000 } || operatorIds is { Length: > 4000 } ||
                (quotePresence is not null && quotePresence is not ("" or "with" or "without")) ||
                (apertureType is not null && apertureType is not ("" or "MANUAL" or "AUTOMATIC")))
                return Results.BadRequest(new { code = "OPERATIONS_CASE_FILTER_INVALID" });

            var selectedAccounts = new HashSet<Guid>();
            if (accountId is { } legacyAccount && legacyAccount != Guid.Empty)
                selectedAccounts.Add(legacyAccount);
            if (!string.IsNullOrWhiteSpace(accountIds))
            {
                foreach (var token in accountIds.Split(',', StringSplitOptions.TrimEntries))
                {
                    if (!Guid.TryParse(token, out var selectedAccount) || selectedAccount == Guid.Empty)
                        return Results.BadRequest(new { code = "OPERATIONS_CASE_FILTER_INVALID" });
                    selectedAccounts.Add(selectedAccount);
                }
            }
            var selectedStatuses = (stageStatuses ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            var selectedOperators = new HashSet<Guid>();
            foreach (var token in (operatorIds ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Guid.TryParse(token, out var id) || id == Guid.Empty)
                    return Results.BadRequest(new { code = "OPERATIONS_CASE_FILTER_INVALID" });
                selectedOperators.Add(id);
            }
            var operatorArray = selectedOperators.ToArray();
            var size = Math.Clamp(pageSize ?? 25, 1, 100);
            var currentPage = Math.Max(1, page ?? 1);
            var query = access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company, teamId, includeDocumentation: true);
            var canSeeFinance = isAdmin || OperationsCaseAccess.HasGlobalCaseAccess(http.User) ||
                OperationsCaseAccess.HasScope(http.User,"operations.case.read-all") ||
                (OperationsCaseAccess.HasScope(http.User,"operations.closure.financial.approve") &&
                 await db.TeamMembers.AnyAsync(m=>m.UserId==actor.Value && m.Team.IsActive && m.Team.CompanyId==company && m.Team.DepartmentCode=="FINANZAS",ct));
            var facets = OperationsCaseListFilters.Project(query, db, teamId);
            var managementCases = OperationsCaseListFilters.PendingManagementValidations(
                access.FilterReadableStageInstances(http.User,company),teamId).Select(s=>s.CaseId);
            var globalCatalog = teamId is null && (isAdmin || OperationsCaseAccess.HasGlobalCaseAccess(http.User) ||
                OperationsCaseAccess.HasScope(http.User, "operations.case.read-all"));
            var teamDepartments = await db.Teams.AsNoTracking()
                .Where(t=>t.IsActive && (isAdmin || t.CompanyId==company) &&
                    (teamId.HasValue ? t.Id==teamId && (isAdmin || OperationsCaseAccess.HasGlobalCaseAccess(http.User) ||
                        OperationsCaseAccess.HasScope(http.User,"operations.case.read-all") || t.Members.Any(m=>m.UserId==actor.Value)) :
                        t.Members.Any(m=>m.UserId==actor.Value)))
                .Select(t=>t.DepartmentCode).Distinct().ToArrayAsync(ct);
            string[]? availableStatuses = null;
            Dictionary<Guid, string>? availableOperators = null;
            if (includeFilterOptions == true)
            {
                availableStatuses = await facets.GroupBy(f => f.StatusCode)
                    .OrderBy(group => group.Min(f => f.OperationalBlock)).ThenBy(group => group.Key)
                    .Select(group => group.Key).ToArrayAsync(ct);
                if (canSeeFinance && (teamId is null || teamDepartments.Contains("FINANZAS")))
                    availableStatuses = availableStatuses.Concat(await facets.Where(f=>f.FinancialStatusCode!=null).Select(f=>f.FinancialStatusCode!).Distinct().ToArrayAsync(ct)).Distinct().ToArray();
                var responsibilities = OperationsOperationalStatusCatalog.Observed(availableStatuses).Select(d=>d.Stage)
                    .Concat(teamDepartments.Select(OperationsOperationalStatusCatalog.StageForDepartment).OfType<string>());
                availableStatuses = OperationsOperationalStatusCatalog.FilterOptions(globalCatalog, responsibilities,
                    canSeeFinance && (teamId is null || teamDepartments.Contains("FINANZAS")))
                    .Select(d=>d.Code).ToArray();
                var ids = await facets.Where(f => f.OperatorId.HasValue).Select(f => f.OperatorId!.Value).Distinct().ToArrayAsync(ct);
                availableOperators = await labels.ReadDocumentActorsAsync(ids, ct);
                foreach (var id in ids)
                    availableOperators.TryAdd(id, "Nombre pendiente de consulta");
            }
            if (selectedStatuses.Length > 0 || operatorArray.Length > 0 || withoutOperator == true)
            {
                var matches = facets;
                if (selectedStatuses.Length > 0) matches = matches.Where(f => selectedStatuses.Contains(f.StatusCode) || (canSeeFinance && f.FinancialStatusCode != null && selectedStatuses.Contains(f.FinancialStatusCode)) ||
                    (selectedStatuses.Contains(OperationsOperationalStatusCatalog.ManagementValidation) && managementCases.Contains(f.CaseId)));
                if (operatorArray.Length > 0 || withoutOperator == true)
                    matches = matches.Where(f => (f.OperatorId.HasValue && operatorArray.Contains(f.OperatorId.Value)) ||
                        (withoutOperator == true && f.OperatorId == null));
                query = query.Where(c => matches.Select(f => f.CaseId).Contains(c.Id));
            }
            var currentQuoteLinks = OperationsCaseListFilters.CurrentQuoteLinks(db);
            query = OperationsCaseListFilters.FilterQuote(query, db, quotePresence);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.Pattern(q.Trim());
                var lookup = q.Trim();
                var hasGuid = Guid.TryParse(lookup, out var guid);
                var gcfMatches = Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.MatchingCaseIds(db, pattern);
                var customerMatches = db.Cases.FromSqlInterpolated($"SELECT c.* FROM operations.operations_cases c WHERE (c.opening_data_json->>'clientName') ILIKE {pattern} OR (c.opening_data_json->>'crmDivisionName') ILIKE {pattern}").Select(c => c.Id);
                var referenceMatches = includeOperationalReferences == true
                    ? OperationsCaseReferenceQuery.MatchingCaseIds(db, pattern)
                    : db.Cases.Where(c => false).Select(c => c.Id);
                if (includeOperationalReferences == true)
                {
                    var stageIds = OperationsCaseReferenceQuery.MatchingStageIds(db, pattern);
                    referenceMatches = referenceMatches.Concat(access.FilterReadableStageInstances(http.User, company)
                        .Where(s => stageIds.Contains(s.Id)).Select(s => s.CaseId));
                    if (OperationsDocumentEndpoints.Enabled(config) && OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view"))
                    {
                        var documents = OperationsDocumentEndpoints.Transversal(db).Where(d =>
                            (d.DocumentTypeCode == "MBL" || d.DocumentTypeCode == "SEA_WAYBILL" ||
                             d.DocumentTypeCode == "MAWB" || d.DocumentTypeCode == "EXTERNAL_ORIGINAL_MAWB") &&
                            d.Status != "REMOVED" && d.Status != "ANNULLED" && d.DocumentNumber != null &&
                            EF.Functions.ILike(d.DocumentNumber, pattern, @"\"));
                        referenceMatches = referenceMatches.Concat(documents.Select(d => d.CaseId))
                            .Concat(db.DocumentCaseLinks.Where(link => documents.Any(d => d.Id == link.DocumentId &&
                                d.Case.CompanyId == link.Case.CompanyId)).Select(link => link.CaseId));
                    }
                }
                query = query.Where(c =>
                    (includeOperationalReferences == true && referenceMatches.Contains(c.Id)) ||
                    gcfMatches.Contains(c.Id) || customerMatches.Contains(c.Id) ||
                    EF.Functions.ILike(c.Idtra, pattern, @"\") ||
                    EF.Functions.ILike(c.ModalityCode, pattern, @"\") ||
                    (hasGuid && c.AccountId == guid) ||
                    currentQuoteLinks.Any(link => link.CaseId == c.Id &&
                        ((hasGuid && (link.QuoteId == guid || link.QuoteOptionId == guid)) ||
                         (link.QuoteNumber != null && EF.Functions.ILike(link.QuoteNumber, pattern, @"\")))));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var value = status.Trim().ToUpperInvariant();
                query = query.Where(c => c.Status == value);
            }
            if (!string.IsNullOrWhiteSpace(apertureType))
                query = query.Where(c => c.ApertureType == apertureType);
            query = query.FilterAccounts(selectedAccounts.ToArray());
            // Filter the authorized case query before pagination. Waiting-arrival and dual-review
            // openings are not missing single-operator assignments.
            if (unassigned == true)
                query = query.Where(c => (c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA") &&
                    c.Stages.Any(s => s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" &&
                        (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null)));
            query = query.FilterCreatedDates(createdFrom, createdTo).FilterUpdatedDates(updatedFrom, updatedTo);
            var scheduleDates = OperationsCaseScheduleDates.Project(db);
            if (etdFrom.HasValue || etdTo.HasValue || etaFrom.HasValue || etaTo.HasValue)
            {
                var matchingDates = OperationsCaseScheduleDates.Filter(scheduleDates, etdFrom, etdTo, etaFrom, etaTo);
                query = query.Where(c => matchingDates.Any(d => d.CaseId == c.Id));
            }
            if (cargoReadyFrom.HasValue)
                query = query.Where(c => scheduleDates.Any(d => d.CaseId == c.Id && d.CargoReady >= cargoReadyFrom));
            if (cargoReadyTo.HasValue)
                query = query.Where(c => scheduleDates.Any(d => d.CaseId == c.Id && d.CargoReady <= cargoReadyTo));
            if (urgency == "urgent")
                query = query.Where(c => c.IsUrgent && c.Status != "CANCELLED" && c.Status != "COMPLETED");
            else if (urgency == "normal")
                query = query.Where(c => !c.IsUrgent || c.Status == "CANCELLED" || c.Status == "COMPLETED");

            var total = await query.CountAsync(ct);
            var openDates = OperationsOpenTransitDate.Project(db);
            var rows = from c in query
                join f in OperationsCaseListFilters.Project(db.Cases, db, teamId) on c.Id equals f.CaseId
                join d in scheduleDates on f.CaseId equals d.CaseId
                let openEta = openDates.Where(l => l.TransitStageId == f.StageId).Select(l => l.Eta).FirstOrDefault()
                let relevantDate = f.OperationalBlock == 20 ? d.CargoReady : f.OperationalBlock == 30 ? d.WarehouseEntry :
                    f.OperationalBlock == 40 ? d.Etd : f.OperationalBlock == 70 ? openEta : null
                select new { Case = c, f.OperationalBlock, f.ActualDeparture, f.StatusCode, f.FinancialStatusCode, f.StageId,
                    d.CargoReady, d.Etd, d.Eta, OpenEta = f.OperationalBlock == 70 ? openEta : null, RelevantDate = relevantDate };

            var ordered = rows.OrderByDescending(r => r.Case.IsUrgent && r.Case.Status != "CANCELLED" && r.Case.Status != "COMPLETED");
            if (createdSort is not null)
                ordered = createdSort == "asc" ? ordered.ThenBy(r => r.Case.CreatedAtUtc) : ordered.ThenByDescending(r => r.Case.CreatedAtUtc);
            else if (updatedSort is not null)
                ordered = updatedSort == "asc" ? ordered.ThenBy(r => r.Case.UpdatedAtUtc) : ordered.ThenByDescending(r => r.Case.UpdatedAtUtc);
            else if (etdSort is not null)
                ordered = etdSort == "asc" ? ordered.ThenBy(r => r.Etd == null).ThenBy(r => r.Etd)
                    : ordered.ThenBy(r => r.Etd == null).ThenByDescending(r => r.Etd);
            else if (etaSort is not null)
                ordered = etaSort == "asc" ? ordered.ThenBy(r => r.Eta == null).ThenBy(r => r.Eta)
                    : ordered.ThenBy(r => r.Eta == null).ThenByDescending(r => r.Eta);
            else
            {
                ordered = ordered.ThenBy(r => r.OperationalBlock);
                if (!string.IsNullOrWhiteSpace(q))
                {
                    // Exact GCF wins within its block when a child such as -1 also matches -10.
                    var exactGcf = Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.MatchingCaseIds(db,
                        Dhole.Operations.Persistence.Cases.OperationsGcfReadQuery.Pattern(q.Trim(), exact: true));
                    ordered = ordered.ThenByDescending(r => exactGcf.Contains(r.Case.Id));
                }
                ordered = ordered.ThenBy(r => r.RelevantDate == null).ThenBy(r => r.RelevantDate)
                    .ThenBy(r => r.OperationalBlock == 50 && r.ActualDeparture == null)
                    .ThenBy(r => r.OperationalBlock == 50 ? r.ActualDeparture : null);
            }
            var orderedPage = await ordered.ThenByDescending(r => r.Case.SequenceNumber).ThenBy(r => r.Case.Id)
                .Skip((currentPage - 1) * size).Take(size)
                .Select(r => new { r.Case.Id, r.Etd, r.Eta, r.CargoReady, r.OpenEta, r.StatusCode, r.FinancialStatusCode, r.StageId }).ToArrayAsync(ct);
            var pageIds = orderedPage.Select(r => r.Id).ToArray();
            var managementPageIds = (await managementCases.Where(id=>pageIds.Contains(id)).Distinct().ToArrayAsync(ct)).ToHashSet();
            var rawItems = await query.Where(c => pageIds.Contains(c.Id)).Select(c => new
                {
                    c.Id, c.Idtra, c.AccountId, c.ExecutiveUserId, c.ModalityCode,
                    c.OriginCountryCode, c.DestinationCountryCode,
                    c.ApertureType, c.SourceQuoteId, c.SourceQuoteOptionId,
                    CurrentQuotes = currentQuoteLinks.Where(q => q.CaseId == c.Id)
                        .OrderByDescending(q => q.IsPrimary).ThenByDescending(q => q.LinkedAtUtc).ThenBy(q => q.Id)
                        .Select(q => new { q.Id, q.QuoteId, q.QuoteOptionId, q.QuoteNumber }).ToArray(),
                    QuoteNumber = db.CaseQuoteLinks.Where(q => q.CaseId == c.Id && q.IsPrimary)
                        .OrderByDescending(q => q.SnapshotVersion).Select(q => q.QuoteNumber).FirstOrDefault(),
                    c.Status, c.Priority, c.CreatedAtUtc, c.UpdatedAtUtc,
                    c.IsUrgent,
                    UnassignedDepartments = c.Stages.Where(s =>
                        (c.Status == "ACTIVE" || c.Status == "OPEN" || c.Status == "APERTURA_VALIDADA") &&
                        s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" &&
                        (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
                        !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null))
                        .Select(s => s.DepartmentCode).ToArray(),
                    PendingValidatorIds = db.ApertureValidations.Where(v => v.CaseStage.CaseId == c.Id &&
                        v.Status == "PENDING" && v.CaseStage.Status == "PENDING_VALIDATION" &&
                        c.Status == "PENDING_VALIDATION").OrderBy(v => v.Slot).Take(1).Select(v => v.UserId).ToArray(),
                    Stages = c.Stages.Select(s => new
                    {
                        s.Id, s.DepartmentCode, s.Status, s.StartedAtUtc,
                        TeamName = db.Teams.Where(t => t.Id == s.TeamId).Select(t => t.Name).FirstOrDefault(),
                        AssignedUserId = db.StageAssignments.Where(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null)
                            .Select(a => (Guid?)a.UserId).FirstOrDefault()
                    }).ToArray(),
                    OriginStatusCode = db.OriginProgress.Where(p =>
                            p.CaseStage.CaseId == c.Id &&
                            p.CaseStage.DepartmentCode == "COORDINACION_ORIGEN")
                        .Select(p => p.StatusCode).FirstOrDefault()
                }).ToArrayAsync(ct);
            var byId = rawItems.ToDictionary(c => c.Id);
            var items = orderedPage.Where(row => byId.ContainsKey(row.Id)).Select(row =>
            {
                var c = byId[row.Id];
                var stage = c.Stages.FirstOrDefault(s => s.Id == row.StageId);
                var currentQuotes = c.CurrentQuotes.DistinctBy(q => new { q.QuoteId, q.QuoteOptionId }).ToArray();
                var primaryQuote = currentQuotes.FirstOrDefault();
                return new
                {
                    c.Id, c.Idtra, c.AccountId, c.ExecutiveUserId, c.ModalityCode,
                    c.OriginCountryCode, c.DestinationCountryCode, c.ApertureType, c.SourceQuoteId,
                    c.SourceQuoteOptionId, c.QuoteNumber, CurrentQuotes = currentQuotes,
                    CurrentQuoteId = primaryQuote?.QuoteId, CurrentQuoteOptionId = primaryQuote?.QuoteOptionId,
                    CurrentQuoteNumber = primaryQuote?.QuoteNumber, c.Status, c.Priority, c.CreatedAtUtc, c.UpdatedAtUtc,
                    row.Etd, row.Eta, row.CargoReady, row.OpenEta, row.StatusCode, FinancialStatusCode=canSeeFinance?row.FinancialStatusCode:null,
                    ManagementValidationStatusCode=managementPageIds.Contains(c.Id)?OperationsOperationalStatusCatalog.ManagementValidation:null,
                    c.IsUrgent, c.UnassignedDepartments, c.PendingValidatorIds, CurrentStageId = row.StageId,
                    DepartmentCode = stage?.DepartmentCode, DepartmentStatus = stage?.Status, TeamName = stage?.TeamName,
                    AssignedUserId = stage?.AssignedUserId ?? (stage?.DepartmentCode == "APERTURAS"
                        ? c.PendingValidatorIds.Select(x => (Guid?)x).FirstOrDefault() : null),
                    c.OriginStatusCode
                };
            }).ToArray();
            // The page is already case-authorized. Return only customer labels, never raw commercial JSON.
            var caseIds = items.Select(x => x.Id).ToArray();
            var savedNames = await db.AcceptedQuoteSnapshots.AsNoTracking()
                .Where(s => caseIds.Contains(s.CaseId))
                .OrderByDescending(s => s.CommercialRevision)
                .Select(s => new { s.CaseId, s.SnapshotJson }).ToArrayAsync(ct);
            var clientNames = savedNames.GroupBy(x => x.CaseId).ToDictionary(gr => gr.Key,
                gr => OperationsCommercialSnapshotReader.ClientName(gr.First().SnapshotJson));
            var people = await labels.ReadAsync(items.SelectMany(x => x.PendingValidatorIds)
                .Concat(items.Where(x => x.AssignedUserId.HasValue).Select(x => x.AssignedUserId!.Value)), ct);
            var gcfOwners = caseIds.Select(id => "case:" + id.ToString()).ToArray();
            var gcfRows = await db.GcfReferences.AsNoTracking()
                .Where(g => gcfOwners.Contains(g.OwnerKey))
                .Select(g => new { g.OwnerKey, g.Code, g.RetiredAtUtc }).ToArrayAsync(ct);
            var legacyRows = await db.Cases.AsNoTracking().Where(c => caseIds.Contains(c.Id))
                .Select(c => new { c.Id, c.OpeningDataJson }).ToArrayAsync(ct);
            // Manual openings may carry the confirmed account display name without a QUO snapshot.
            foreach (var c in legacyRows)
            {
                var currentName = OperationsCommercialSnapshotReader.ClientName(c.OpeningDataJson);
                if (!string.IsNullOrWhiteSpace(currentName) || !clientNames.TryGetValue(c.Id, out var saved) || string.IsNullOrWhiteSpace(saved))
                    clientNames[c.Id] = currentName;
            }
            var gcfByCase = legacyRows.ToDictionary(c => c.Id, c =>
            {
                var refs = gcfRows.Where(g => g.OwnerKey == "case:" + c.Id.ToString()).ToArray();
                var current = refs.FirstOrDefault(g => g.RetiredAtUtc == null)?.Code ??
                    OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(c.OpeningDataJson))["gcf"]?.ToString();
                var matched = string.IsNullOrWhiteSpace(q) ? null :
                    refs.Where(g => g.Code.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(g => g.Code.Equals(q.Trim(), StringComparison.OrdinalIgnoreCase))
                        .ThenBy(g => g.RetiredAtUtc != null).Select(g => g.Code).FirstOrDefault();
                if (matched is null && !string.IsNullOrWhiteSpace(q) && current?.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) == true)
                    matched = current;
                return new { current, matched };
            });
            var divisionsByCase = legacyRows.ToDictionary(c => c.Id, c =>
            {
                var data = OperationsCargoMeasurements.Parse(c.OpeningDataJson);
                return new { id = OperationsCustomerChangePolicy.Division(data), name = data["crmDivisionName"]?.ToString() };
            });
            return Results.Ok(new { page = currentPage, pageSize = size, total, items, clientNames, people, gcfByCase, divisionsByCase, availableStatuses, availableOperators,
                operationalStatusCatalog = availableStatuses is null ? null : OperationsOperationalStatusCatalog.Observed(availableStatuses) });
        });

        api.MapPost("/cases/{id:guid}/stages/{stageId:guid}/assign", async (
            Guid id, Guid stageId, HttpContext http,
            OperationsCaseAccess access, AssignStageHandler handler, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.assignment.manage") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (await db.CaseStages.AnyAsync(s => s.Id == stageId && s.CaseId == id &&
                s.DepartmentCode == "APERTURAS", ct))
                return Results.Conflict(new { code = "APERTURAS_REQUIRES_TWO_VALIDATORS" });
            var result = await handler.HandleAsync(
                new AssignStageCommand(id, stageId, actor.Value), ct);
            return result is null ? Results.Conflict(new { error = "Stage closed, already assigned, or no eligible pool candidate." })
                : Results.Ok(result);
        });

        api.MapPost("/teams", async (NewTeamRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.team.manage")) return Results.Forbid();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != input.CompanyId)
                return Results.Forbid();
            if (input.CompanyId == Guid.Empty || string.IsNullOrWhiteSpace(input.Name) ||
                input.Name.Length > 150 || string.IsNullOrWhiteSpace(input.DepartmentCode) ||
                input.DepartmentCode.Length > 30) return Results.BadRequest();
            if (OperationsOriginRouting.IsRetiredTeam(input.DepartmentCode.Trim().ToUpperInvariant(), input.Name.Trim()))
                return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            var team = new OperationsTeam
            {
                CompanyId = input.CompanyId, DepartmentCode = input.DepartmentCode.Trim().ToUpperInvariant(),
                Name = input.Name.Trim()
            };
            db.Teams.Add(team);
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            OperationsAuditWriter.Team(db, team.Id, actor.Value, "operations.team.created",
                null, new { team.Name, team.CompanyId, team.DepartmentCode });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/operations/teams/{team.Id}", new { team.Id });
        });

        api.MapGet("/teams", async (HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.read")) return Results.Forbid();
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && company is null) return Results.Forbid();
            var query = db.Teams.AsNoTracking();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User)) query = query.Where(x => x.CompanyId == company);
            var teams = await query.OrderBy(x => x.DepartmentCode).ThenBy(x => x.Name)
                .Select(x => new { x.Id, x.CompanyId, x.DepartmentCode, x.Name, x.IsActive,
                    Members = x.Members.Select(m => new { m.UserId, m.CapacityPoints, m.IsAvailable, m.IsSupervisor, m.RoleCode }) })
                .ToArrayAsync(ct);
            return Results.Ok(teams.Where(t => !OperationsOriginRouting.IsLegacyTransitTeam(t.DepartmentCode, t.Name) && (t.IsActive || !OperationsOriginRouting.IsRetiredLandTeam(t.DepartmentCode, t.Name)))
                .Select(t => new { t.Id, t.CompanyId, t.DepartmentCode, t.Name, t.IsActive,
                t.Members, OrganizationKey = OperationsTeamMemberBatchPolicy.OrganizationKey(t.DepartmentCode, t.Name),
                OperatorScopes = OperationsTeamCatalogEndpoints.OperatorScopes(t.DepartmentCode, t.Name),
                SupervisorScopes = OperationsTeamCatalogEndpoints.SupervisorScopes(t.DepartmentCode, t.Name),
                RoleProfiles = OperationsTeamCatalogEndpoints.RoleProfiles(t.DepartmentCode, t.Name) }));
        });

        api.MapPost("/teams/{teamId:guid}/members", async (
            Guid teamId, NewMemberRequest input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            OperationsAuthUserVerifier auth, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.member.assign")) return Results.Forbid();
            var team = await db.Teams.FindAsync([teamId], ct);
            if (team is null) return Results.NotFound();
            if (OperationsOriginRouting.IsLegacyTransitTeam(team.DepartmentCode, team.Name)) return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && team.CompanyId != await access.ResolveCompanyIdAsync(http.User, ct))
                return Results.Forbid();
            if (input.UserId == Guid.Empty || input.CapacityPoints <= 0 || input.CapacityPoints > 10000)
                return Results.BadRequest();
            try
            {
                if (!await auth.IsEligibleAsync(input.UserId,
                    http.Request.Headers.Authorization.ToString(), ct,
                    requireReview: false))
                    return Results.BadRequest(new { code = "AUTH_USER_NOT_ELIGIBLE" });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (HttpRequestException) { return Results.Problem(statusCode: 503, title: "Auth eligibility unavailable"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                { return Results.Problem(statusCode: 503, title: "Auth eligibility timed out"); }
            var member = await db.TeamMembers.FirstOrDefaultAsync(x => x.TeamId == teamId && x.UserId == input.UserId, ct);
            var role = OperationsTeamResponsibility.Resolve(input.RoleCode, input.IsSupervisor, member?.RoleCode);
            if (!OperationsTeamResponsibility.IsValid(role, team.DepartmentCode))
                return Results.BadRequest(new { code = "OPERATIONS_TEAM_ROLE_INVALID" });
            if ((OperationsTeamResponsibility.IsLeadership(role) || OperationsTeamResponsibility.IsLeadership(member?.RoleCode)) &&
                !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();
            var before = member is null ? null : new {
                member.CapacityPoints, member.IsAvailable, member.IsSupervisor, member.RoleCode
            };
            if (member is null)
            {
                member = new OperationsTeamMember { TeamId = teamId, UserId = input.UserId };
                db.TeamMembers.Add(member);
            }
            member.CapacityPoints = input.CapacityPoints;
            member.RoleCode = role;
            member.IsAvailable = OperationsTeamResponsibility.Available(role, input.IsAvailable);
            member.IsSupervisor = OperationsTeamResponsibility.IsSupervisor(role);
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            OperationsAuditWriter.Team(db, teamId, actor.Value,
                before is null ? "operations.team.member.added" : "operations.team.member.updated",
                before, new { member.UserId, member.CapacityPoints, member.IsAvailable, member.IsSupervisor, member.RoleCode });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { member.Id });
        });

        // All selected employees are checked by Auth BEFORE any write. One EF SaveChanges
        // transaction stores the members and their immutable AuditLogs Outbox events together.
        api.MapPost("/teams/{teamId:guid}/members/bulk", async (
            Guid teamId, NewMembersBatchRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db,
            OperationsAuthUserVerifier auth, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.member.assign"))
                return Results.Forbid();
            var team = await db.Teams.SingleOrDefaultAsync(t => t.Id == teamId, ct);
            if (team is null) return Results.NotFound();
            if (OperationsOriginRouting.IsLegacyTransitTeam(team.DepartmentCode, team.Name)) return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                team.CompanyId != await access.ResolveCompanyIdAsync(http.User, ct))
                return Results.Forbid();

            var invalid = OperationsTeamMemberBatchPolicy.Validate(input.UserIds, input.CapacityPoints);
            if (invalid is not null) return Results.BadRequest(new { code = invalid });

            var role = OperationsTeamResponsibility.Resolve(input.RoleCode, input.IsSupervisor);
            if (!OperationsTeamResponsibility.IsValid(role, team.DepartmentCode))
                return Results.BadRequest(new { code = "OPERATIONS_TEAM_ROLE_INVALID" });
            if (OperationsTeamResponsibility.IsLeadership(role) &&
                !OperationsCaseAccess.IsSystemAdministrator(http.User)) return Results.Forbid();

            var ids = input.UserIds;
            var existing = await db.TeamMembers.AsNoTracking()
                .Where(m => m.TeamId == teamId && ids.Contains(m.UserId))
                .Select(m => m.UserId).ToArrayAsync(ct);
            var existingIds = existing.ToHashSet();
            var pending = ids.Where(id => !existingIds.Contains(id)).ToArray();
            try
            {
                // Even already assigned members must retain their Auth role eligibility;
                // the batch is fail-closed on stale/retired employees.
                foreach (var id in ids)
                    if (!await auth.IsEligibleAsync(id,
                        http.Request.Headers.Authorization.ToString(), ct))
                        return Results.BadRequest(new { code = "AUTH_USER_NOT_ELIGIBLE", userId = id });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (HttpRequestException) {
                return Results.Problem(statusCode: 503, title: "Auth eligibility unavailable");
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) {
                return Results.Problem(statusCode: 503, title: "Auth eligibility timed out");
            }

            foreach (var id in pending)
            {
                var member = new OperationsTeamMember {
                    TeamId = teamId, UserId = id, CapacityPoints = input.CapacityPoints,
                    RoleCode = role, IsSupervisor = OperationsTeamResponsibility.IsSupervisor(role),
                    IsAvailable = OperationsTeamResponsibility.Available(role, input.IsAvailable)
                };
                db.TeamMembers.Add(member);
                OperationsAuditWriter.Team(db, teamId, actor.Value,
                    "operations.team.member.added", null,
                    new { member.UserId, member.CapacityPoints, member.IsAvailable, member.IsSupervisor, member.RoleCode });
            }
            if (pending.Length > 0) await db.SaveChangesAsync(ct);
            return Results.Ok(new { assigned = pending.Length,
                skippedExisting = existingIds.Count, total = ids.Length });
        });

        // Add explicitly chosen operational responsibilities in one transaction.
        // Never infer that joining an organizational team grants every country or inventory scope.
        api.MapPost("/teams/organization/members/bulk", async (
            OrganizationMembersRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, OperationsAuthUserVerifier auth, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasTeamPermission(http.User, "operations.team.member.assign"))
                return Results.Forbid();
            var invalid = OperationsTeamMemberBatchPolicy.Validate(input.UserIds, input.CapacityPoints);
            if (invalid is not null) return Results.BadRequest(new { code = invalid });
            invalid = OperationsTeamMemberBatchPolicy.ValidateResponsibilities(input.TeamIds, input.UserIds.Length);
            if (invalid is not null) return Results.BadRequest(new { code = invalid });
            var company = await access.ResolveCompanyIdAsync(http.User, ct);
            var isAdmin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            if (!isAdmin && company is null) return Results.Forbid();
            try
            {
                foreach (var userId in input.UserIds)
                    if (!await auth.IsEligibleAsync(userId, http.Request.Headers.Authorization.ToString(), ct))
                        return Results.BadRequest(new { code = "AUTH_USER_NOT_ELIGIBLE", userId });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (HttpRequestException) { return Results.Problem(statusCode: 503, title: "Auth eligibility unavailable"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                { return Results.Problem(statusCode: 503, title: "Auth eligibility timed out"); }

            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
                var selected = await db.Teams.Where(t => input.TeamIds.Contains(t.Id)).ToArrayAsync(ct);
                if (selected.Length != input.TeamIds.Length || selected.Any(t => !isAdmin && t.CompanyId != company))
                    return Results.Forbid();
                var group = OperationsTeamMemberBatchPolicy.OrganizationKey(selected[0].DepartmentCode, selected[0].Name);
                if (group is null || selected.Any(t => !t.IsActive || t.CompanyId != selected[0].CompanyId ||
                    OperationsTeamMemberBatchPolicy.OrganizationKey(t.DepartmentCode, t.Name) != group))
                    return Results.BadRequest(new { code = "TEAM_RESPONSIBILITY_GROUP_INVALID" });
                var existing = await db.TeamMembers.AsNoTracking()
                    .Where(m => input.TeamIds.Contains(m.TeamId) && input.UserIds.Contains(m.UserId))
                    .Select(m => new { m.TeamId, m.UserId }).ToArrayAsync(ct);
                var present = existing.Select(m => (m.TeamId, m.UserId)).ToHashSet();
                var assigned = 0;
                foreach (var team in selected)
                foreach (var userId in input.UserIds)
                {
                    if (present.Contains((team.Id, userId))) continue; // never overwrite existing role or capacity
                    var member = new OperationsTeamMember { TeamId = team.Id, UserId = userId,
                        CapacityPoints = input.CapacityPoints, RoleCode = OperationsTeamResponsibility.Operator,
                        IsSupervisor = false, IsAvailable = input.IsAvailable };
                    db.TeamMembers.Add(member);
                    OperationsAuditWriter.Team(db, team.Id, actor.Value, "operations.team.member.added", null,
                        new { member.UserId, member.CapacityPoints, member.IsAvailable, member.IsSupervisor, member.RoleCode });
                    assigned++;
                }
                if (assigned > 0) await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { assigned, skippedExisting = existing.Length, total = input.TeamIds.Length * input.UserIds.Length });
            }
            catch (Npgsql.PostgresException e) when (e.SqlState is "23505" or "40001" or "40P01")
                { return Results.Conflict(new { code = "TEAM_RESPONSIBILITY_CONFLICT" }); }
            catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException p && p.SqlState is "23505" or "40001" or "40P01")
                { return Results.Conflict(new { code = "TEAM_RESPONSIBILITY_CONFLICT" }); }
        });

        api.MapPost("/assignment-rules", async (
            NewAssignmentRuleRequest input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.team.manage")) return Results.Forbid();
            var team = await db.Teams.FindAsync([input.TeamId], ct);
            if (team is null) return Results.NotFound();
            if (OperationsOriginRouting.IsLegacyTransitTeam(team.DepartmentCode, team.Name)) return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && team.CompanyId != await access.ResolveCompanyIdAsync(http.User, ct))
                return Results.Forbid();
            if (OperationsOriginRouting.IsRetiredTeam(team.DepartmentCode, team.Name))
                return Results.Conflict(new { code = "OPERATIONS_TEAM_RETIRED" });
            if (!string.Equals(team.DepartmentCode, input.DepartmentCode, StringComparison.OrdinalIgnoreCase) ||
                input.ModalityCode?.Length > 30 || input.OriginCountryCode?.Length > 2 ||
                input.DestinationCountryCode?.Length > 2) return Results.BadRequest();
            var rule = new OperationsAssignmentRule
            {
                TeamId = team.Id, DepartmentCode = team.DepartmentCode, Priority = input.Priority,
                ModalityCode = input.ModalityCode?.Trim().ToUpperInvariant(),
                OriginCountryCode = input.OriginCountryCode?.Trim().ToUpperInvariant(),
                DestinationCountryCode = input.DestinationCountryCode?.Trim().ToUpperInvariant()
            };
            db.AssignmentRules.Add(rule);
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            OperationsAuditWriter.Team(db, team.Id, actor.Value,
                "operations.assignment-rule.created", null, new {
                    rule.Id, rule.DepartmentCode, rule.Priority, rule.ModalityCode,
                    rule.OriginCountryCode, rule.DestinationCountryCode
                });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/operations/assignment-rules/{rule.Id}", new { rule.Id });
        });

        api.MapPost("/cases/{id:guid}/documents", async (
            Guid id, NewDocumentRequest input, HttpContext http, OperationsCaseAccess access,
            RegisterDocumentHandler handler, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create-legacy")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.document.manage") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            try
            {
                var result = await handler.HandleAsync(new RegisterDocumentCommand(
                    id, input.DocumentTypeCode, input.StorageFileId,
                    input.FileName, input.MimeType, input.Sha256, actor.Value), ct);
                return Results.Created($"/api/operations/cases/{id}/documents/{result.DocumentId}", result);
            }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
        });

        api.MapPost("/cases/{id:guid}/document-versions/{versionId:guid}/extractions", async (
            Guid id, Guid versionId, HttpContext http, OperationsCaseAccess access,
            QueueDocumentExtractionHandler handler, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create-extraction")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.document.manage") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            // The legacy extraction integration does not carry protected stage authorization.
            // Do not send protected files to this consumer until its contract is migrated.
            if (await db.DocumentVersions.AsNoTracking().AnyAsync(v => v.Id == versionId &&
                v.Document.CaseId == id && v.Document.OwnerStageId != null, ct))
                return Results.Forbid();
            try
            {
                var job = await handler.HandleAsync(
                    new QueueDocumentExtractionCommand(id, versionId, actor.Value), ct);
                return Results.Accepted($"/api/operations/cases/{id}/extraction-jobs", job);
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });

        api.MapGet("/cases/{id:guid}/extraction-jobs", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.cases.view-extraction-jobs")) return Results.Forbid();
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var jobs = await db.ExtractionJobs.AsNoTracking().Where(x => x.DocumentVersion.Document.CaseId == id)
                .OrderByDescending(x => x.RequestedAtUtc)
                .Select(x => new { x.Id, x.DocumentVersionId, x.Status, x.RequestedAtUtc,
                    x.ReviewedAtUtc, x.ExternalExtractionJobId })
                .Take(100).ToArrayAsync(ct);
            return Results.Ok(jobs);
        });

        return app;
    }
}

