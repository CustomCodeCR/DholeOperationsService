using System.Net.Http.Headers;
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
using static Dhole.Operations.Domain.Services.OperationsCargoDetail;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCargoDetailEndpoints
{
    public record Edit(long ExpectedVersion, Guid? TeamId, Line[] Lines, bool Confirm = false, string? Stage = null, EquipmentEdit[]? Equipment = null, OperationsCargoOverrides? Measurements = null);
    private record TeamChoice(Guid Id, string Name);
    private record CargoAccess(bool CanEdit, bool CanConfirm, TeamChoice[] Teams);

    public static void MapOperationsCargoDetailEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations/cases/{id:guid}/cargo-detail").RequireAuthorization();
        api.MapGet("/", async (Guid id, string? stage, HttpContext http, OperationsDbContext db, OperationsCaseAccess access, IConfiguration config, CancellationToken ct) =>
        {
            if (!await access.CanReadDocumentAsync(id,http.User,ct)) return Results.NotFound();
            var operation = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == id,ct);
            var permissions = await Permissions(operation,http,db,access,ct,stage);
            if (!await CanWriteStageAsync(operation,http,db,access,stage,ct))
                permissions = permissions with { CanEdit = false, CanConfirm = false, Teams = [] };
            if (bool.TryParse(config["OperationsRelational:CargoReadEnabled"], out var readEnabled) && readEnabled)
            {
                var read = await OperationsRelationalRead.CargoAsync(db,id,operation.Version,operation.CargoDetailJson,true,ct);
                // This object was loaded AsNoTracking; commands and source remain unchanged.
                operation.CargoDetailJson = read.Payload;
            }
            return Results.Ok(Project(operation,config,permissions));
        });
        api.MapPut("/", async (Guid id, Edit input, HttpContext http, OperationsDbContext db, OperationsCaseAccess access,
            OperationsOpeningCatalogValidator catalog, IHttpClientFactory clients, IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!actor.HasValue || !await access.CanReadDocumentAsync(id,http.User,ct)) return Results.NotFound();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db,id,ct);
            var operation = await db.Cases.SingleAsync(x => x.Id == id,ct);
            if (operation.Status is "CANCELLED" or "COMPLETED" or "CLOSED") return Results.Conflict();
            var permissions = await Permissions(operation,http,db,access,ct);
            if (!permissions.CanEdit || input.Confirm && !permissions.CanConfirm) return Results.Forbid();
            if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            if (input.Equipment is not null || input.Stage == "APERTURAS" || !await CanWriteStageAsync(operation,http,db,access,input.Stage,ct)) return Results.Forbid();
            var (changed, failure) = await ApplyInTransactionAsync(operation,input,actor.Value,
                OperationsCargoMeasurements.Parse(operation.OpeningDataJson),http,db,access,catalog,clients,config,ct);
            if (failure is not null) return failure;
            if (!changed) return Results.Ok(Project(operation,config,permissions));
            operation.Version++;
            operation.UpdatedAtUtc=DateTimeOffset.UtcNow;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.cargo.changed.v1",
                JsonSerializer.Serialize(new { caseId=id,version=operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db,id,ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code="OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Ok(Project(operation,config,permissions));
        });

        app.MapGet("/api/operations/cargo/cabys",async (string q, int? top, HttpContext http,IHttpClientFactory clients,CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User,"operations.catalog.cabys.read")) return Results.Forbid();
            if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 3 || q.Length > 200) return Results.BadRequest();
            try
            {
                using var response = await Cabys(clients,http.Request.Headers.Authorization.ToString(),
                    $"q={Uri.EscapeDataString(q.Trim())}&top={Math.Clamp(top ?? 20,1,50)}",ct);
                if (!response.IsSuccessStatusCode) return Results.Json(new { code="CABYS_UNAVAILABLE" },statusCode:503);
                using var doc=JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
                if (!TryCabysRows(doc.RootElement,out var rows)) return Results.Json(new { code="CABYS_INVALID_CONTRACT" },statusCode:503);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    ? Results.Json(doc.RootElement.Clone()) : Results.Json(new { cabys=rows });
            }
            catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            { return Results.Json(new { code="CABYS_UNAVAILABLE" },statusCode:503); }
        }).RequireAuthorization();
    }

    // The enclosing command owns the transaction, lock, version increment and outbox.
    internal static async Task<(bool Changed,IResult? Error)> ApplyInTransactionAsync(
        OperationsCase operation, Edit input, Guid actor, JsonObject openingData, HttpContext http,
        OperationsDbContext db, OperationsCaseAccess access, OperationsOpeningCatalogValidator catalog,
        IHttpClientFactory clients, IConfiguration config, CancellationToken ct)
    {
            var permissions = await Permissions(operation,http,db,access,ct,input.Stage);
            if (!permissions.CanEdit || input.Confirm && !permissions.CanConfirm ||
                !await CanWriteStageAsync(operation,http,db,access,input.Stage,ct)) return (false,Results.Forbid());
            if (operation.Version != input.ExpectedVersion) return (false,Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }));
            if (input.Lines is null) return (false,Results.BadRequest(new { code = "CARGO_INVALID" }));
            var memberTeams = permissions.Teams.Select(t => t.Id).ToArray();
            if (input.TeamId.HasValue && !memberTeams.Contains(input.TeamId.Value)) return (false,Results.Forbid());
            var teamId = input.TeamId ?? (memberTeams.Length == 1 ? memberTeams[0] : (Guid?)null);
            if (teamId is null && memberTeams.Length > 1)
                return (false,Results.BadRequest(new { code="OPERATIONS_CARGO_TEAM_REQUIRED" }));
            var opening = OperationsOriginDetails.ReadShared(openingData);
            var modality = Modality(operation.ModalityCode,opening);
            var equipment = EquipmentFor(operation.Id,opening);
            var previousMeasurements = OperationsCargoOverrides.Read(openingData);
            var measurements = input.Measurements ?? previousMeasurements;
            if (input.Measurements is not null && (!OperationsCargoOverrides.Applies(modality) || !measurements.IsValid()))
                return (false,Results.BadRequest(new { code = "OPERATIONS_CARGO_MEASUREMENTS_INVALID" }));
            var before = Read(operation.CargoDetailJson);
            var factor = before?.AirFactor ?? AirFactor(config);
            var next = new Detail(modality,factor,input.Lines);
            var consolidated = IsConsolidated(operation.ModalityCode, opening);
            try { Validate(next,equipment.Select(x => x.Id).ToHashSet(), consolidated); }
            catch (ArgumentException e) { return (false,Results.BadRequest(new { code = "CARGO_INVALID", message = e.Message })); }
            var validation = await VerifyLinesAsync(input.Lines,before,catalog,clients,http.Request.Headers.Authorization.ToString(),ct);
            if (validation.Error is not null) return (false,validation.Error);
            next = next with { Lines = validation.Lines! };
            var unchanged = before != null && before.Modality == next.Modality &&
                before.AirFactor == next.AirFactor && before.Lines.SequenceEqual(next.Lines);
            var physicalLinesChanged = !(before?.Lines ?? []).Select(BillingInputs).SequenceEqual(next.Lines.Select(BillingInputs));
            if (next.Lines.Length > 0)
                measurements = measurements with { PhysicalVolumeCbm = previousMeasurements.PhysicalVolumeCbm,
                    PhysicalWeightKg = previousMeasurements.PhysicalWeightKg };
            measurements = measurements.RecalculateOnPhysicalChange(previousMeasurements, physicalLinesChanged);
            if (modality is "LCL" or "LTL")
                measurements = measurements with { ChargeableWeightKg = previousMeasurements.ChargeableWeightKg };
            var measurementsChanged = measurements != previousMeasurements;
            if (unchanged && before != null)
                next = next with { ConfirmedAtUtc = before.ConfirmedAtUtc, ConfirmedBy = before.ConfirmedBy };
            if (input.Confirm)
            {
                var issues = ConfirmationIssues(next,equipment.Select(x => x.Id).ToHashSet(), consolidated);
                if (issues.Length > 0)
                    return (false,Results.BadRequest(new { code = "OPERATIONS_CARGO_INCOMPLETE", issues }));
                if (!next.ConfirmedAtUtc.HasValue)
                    next = next with { ConfirmedAtUtc = DateTimeOffset.UtcNow, ConfirmedBy = actor };
            }
            var json = JsonSerializer.Serialize(next);
            var linesChanged = (!unchanged || before?.ConfirmedAtUtc != next.ConfirmedAtUtc ||
                before?.ConfirmedBy != next.ConfirmedBy) && !(before is null && next.Lines.Length == 0);
            var equipmentCargoArchived = IsFull(modality) && linesChanged &&
                ArchiveEquipmentCargo(operation.Id, opening, (before?.Lines ?? []).Concat(next.Lines));
            if (equipmentCargoArchived)
            {
                openingData["equipmentUnits"] = opening["equipmentUnits"]?.DeepClone();
                if (openingData["originDetails"] is JsonObject legacy) legacy.Remove("equipment");
            }
            if (!linesChanged && !measurementsChanged) return (false,null);
            if (linesChanged && bool.TryParse(config["OperationsRelational:CargoRelationalFirstWriteEnabled"],out var relationalFirst) && relationalFirst)
            {
                var projected = await OperationsRelationalCargoWrite.PrepareAsync(db,operation.Id,operation.Version,operation.CargoDetailJson,json,ct);
                if (projected is null)
                    return (false,Results.Conflict(new { code = "OPERATIONS_RELATIONAL_CARGO_NOT_RECONCILED" }));
                operation.CargoDetailJson = projected;
            }
            else if (linesChanged) operation.CargoDetailJson=json;
            if (equipmentCargoArchived) operation.OpeningDataJson = openingData.ToJsonString();
            if (measurementsChanged)
            {
                var previousTotals = ProjectMeasurements(opening, before ?? new Detail(modality,factor,[]), equipment, consolidated);
                openingData[OperationsCargoOverrides.Key] = JsonSerializer.SerializeToNode(measurements);
                operation.OpeningDataJson = openingData.ToJsonString();
                var currentTotals = ProjectMeasurements(openingData, next, equipment, consolidated);
                OperationsAuditWriter.Case(db,operation.Id,null,actor,"operations.cargo.measurements.updated",
                    new { teamId, mode = modality, overrides = previousMeasurements, totals = previousTotals },
                    new { teamId, mode = modality, overrides = measurements, totals = currentTotals });
            }
            await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor, input.Stage ?? "APERTURAS",
                null, teamId, http.User, ct, openingData.ToJsonString());
            OperationsAuditWriter.Case(db,operation.Id,null,actor,"operations.cargo.detail.updated",
                new { detail=before,teamId },new { detail=next,teamId });
            return (true,null);
    }

    private static object BillingInputs(Line line) =>
        new { line.Quantity, line.Gross, line.Volume, line.Size, line.Stackable };

    internal static async Task<IResult?> ApplyEquipmentAsync(OperationsCase operation, Edit input, JsonObject opening,
        OperationsOpeningCatalogValidator catalog, string authorization, CancellationToken ct)
    {
        var mode=Modality(operation.ModalityCode,opening);
        var requested=input.Equipment!;
        if (input.Lines is null) return Results.BadRequest(new {code="CARGO_INVALID"});
        if (!IsFull(mode) || requested.Length is < 1 or > 100 ||
            requested.Any(e=>e is null || e.Id==Guid.Empty) ||
            requested.Select(e=>e.Id).Distinct().Count()!=requested.Length)
            return Results.BadRequest(new {code="OPERATIONS_ORIGIN_EQUIPMENT_INVALID"});
        var current=EquipmentFor(operation.Id,opening);
        var oldUnits=opening["equipmentUnits"] as JsonArray;
        var previous=current.ToDictionary(e=>e.Id);
        var numbers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var units=new JsonArray();
        var plans=new JsonArray();
        foreach (var e in requested)
        {
            previous.TryGetValue(e.Id,out var old);
            if (new[]{e.Number,e.Seal,e.VehiclePlate,e.TrailerRegistration}.Any(t=>t?.Length>100) ||
                (!string.IsNullOrWhiteSpace(e.Number) && !numbers.Add(e.Number.Trim())) ||
                (!string.IsNullOrWhiteSpace(e.LoadedDate) && !DateOnly.TryParseExact(e.LoadedDate,"yyyy-MM-dd",out _)))
                return Results.BadRequest(new {code="OPERATIONS_ORIGIN_EQUIPMENT_INVALID",
                    message="Revise la referencia única, el marchamo, la placa y la fecha de cargue del equipo."});
            var row=old is not null && oldUnits is not null && old.Position<oldUnits.Count && oldUnits[old.Position] is JsonObject existing
                ? (JsonObject)existing.DeepClone() : new JsonObject();
            if (e.Measurements is not null && old?.CargoReconciled != true)
            {
                if (!OperationsOriginDetails.TryEquipmentMeasurements(e.Measurements, out var measurements))
                    return Results.BadRequest(new {code="OPERATIONS_ORIGIN_EQUIPMENT_MEASUREMENTS_INVALID",
                        message="Revise los bultos, el peso, el volumen y sus unidades para este equipo."});
                foreach (var (key, value) in measurements) row[key] = value?.DeepClone();
            }
            string? type=old?.Type, code=row["equipmentCatalogCode"]?.ToString(), size=old?.Size;
            if (old is null || old.CatalogId!=e.CatalogId)
            {
                if (e.CatalogId is not Guid catalogId || catalogId==Guid.Empty)
                    return Results.BadRequest(new {code="OPERATIONS_ORIGIN_EQUIPMENT_INVALID"});
                var verified=await catalog.ValidateOriginReferenceAsync(mode=="FTL"?"landEquipment":"containerType",catalogId,authorization,ct);
                if (verified.ErrorCode is not null) return Results.Json(new {code=verified.ErrorCode,field="equipment"},statusCode:verified.StatusCode);
                type=verified.Label;code=verified.Code;size=mode=="FTL" ? verified.Label : null;
            }
            // Preserve legacy catalogue code even when the historical unit has no explicit metadata.
            var oldPlan=(opening["equipment"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .FirstOrDefault(g=>g["equipmentCatalogId"]?.ToString()==e.CatalogId?.ToString() &&
                    (e.CatalogId.HasValue || g["equipmentType"]?.ToString()==type));
            code ??=oldPlan?["equipmentCatalogCode"]?.ToString();
            row["equipmentId"]=e.Id.ToString("D");
            row["equipmentCatalogId"]=e.CatalogId?.ToString("D");
            row["equipmentType"]=type;row["equipmentCatalogCode"]=code;row["equipmentSize"]=size;
            row["containerNumber"]=e.Number?.Trim();row["sealNumber"]=e.Seal?.Trim();
            row["equipmentLoadedDate"]=e.LoadedDate;row["vehiclePlate"]=e.VehiclePlate?.Trim();
            if (mode == "FTL" && (e.TrailerRegistration is not null || old?.TrailerRegistration is not null))
                {
                    var registration = (e.TrailerRegistration ?? old?.TrailerRegistration)?.Trim();
                    row["trailerRegistration"] = string.Equals(registration, e.Number?.Trim(), StringComparison.OrdinalIgnoreCase) ? "" : registration;
                }
            row["dangerousGoods"]=e.Imo?.ToString().ToLowerInvariant();row["overweight"]=e.Overweight?.ToString().ToLowerInvariant();
            units.Add(row);
            // Keep the legacy operational equipment projection in physical order (and the quote snapshot untouched).
            var last=plans.LastOrDefault() as JsonObject;
            if (last is not null && last["equipmentCatalogId"]?.ToString()==e.CatalogId?.ToString() && last["equipmentType"]?.ToString()==type)
                last["quantity"]=last["quantity"]!.GetValue<int>()+1;
            else plans.Add(new JsonObject {["equipmentCatalogId"]=e.CatalogId?.ToString("D"),["equipmentCatalogCode"]=code,["equipmentType"]=type,["quantity"]=1});
        }
        opening["equipmentUnits"]=units;
        opening["equipment"]=plans;
        SetEquipmentConditions(opening,requested);
        if (requested.Any(e => e.Measurements is not null))
            OperationsOriginDetails.RecalculateEquipmentTotals(opening,units,oldUnits);
        return null;
    }

    private static async Task<bool> CanWriteStageAsync(OperationsCase operation,HttpContext http,
        OperationsDbContext db,OperationsCaseAccess access,string? stage,CancellationToken ct)
    {
        // Legacy clients have already passed Permissions; new operational commands declare their stage.
        if (http.Request.Query.TryGetValue("stageId", out var value))
            return stage == "COORDINACION_ORIGEN" && Guid.TryParse(value.ToString(), out var instance) &&
                await CanEditOriginAsync(operation, instance, http, access, db, ct);
        if (stage is null) return true;
        if (stage == "APERTURAS")
            return OperationsCaseAccess.UserId(http.User) is Guid actor &&
                await OperationsCaseWorkspaceEndpoints.CanEditApertureAsync(operation.Id,actor,http,access,db,ct);
        if (stage is not ("COORDINACION_ORIGEN" or "DOCUMENTACION")) return false;
        if (stage == "COORDINACION_ORIGEN" && await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, operation.Id, ct))
            return await CanEditOriginAsync(operation, null, http, access, db, ct);
        var leadership = OperationsCaseAccess.IsSystemAdministrator(http.User) ||
            await access.IsCaseLeadershipAsync(operation.Id,http.User,ct);
        if (leadership) return true;
        if (stage == "DOCUMENTACION")
            return OperationsCaseAccess.HasScope(http.User,"operations.cargo.edit") &&
                await access.CanWorkDocumentationAsync(operation.Id,http.User,ct);
        if (!OperationsCaseAccess.HasScope(http.User,"operations.origin.update")) return false;
        var ids = await OperationsCaseWorkspaceEndpoints.OriginStages(db, operation.Id, null).AsNoTracking()
            .Where(s => s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "CHANGES_REQUIRED")
            .Select(s => s.Id).ToArrayAsync(ct);
        foreach (var id in ids)
            if (await access.CanEditAssignedStageAsync(id,http.User,ct)) return true;
        return false;
    }

    internal static async Task<(Line[]? Lines,IResult? Error)> VerifyLinesAsync(Line[] lines, Detail? before,
        OperationsOpeningCatalogValidator catalog,IHttpClientFactory clients,string authorization,CancellationToken ct)
    {
            var previous = before?.Lines.ToDictionary(x => x.Id) ?? new Dictionary<Guid,Line>();
            var verified = new List<Line>();
            foreach (var row in lines)
            {
                previous.TryGetValue(row.Id,out var old);
                var line = row with { CabysDescription = null, PackageCode = null, PackageName = null,
                    Size = row.Size is { Unit: "" } size ? size with { Unit = null } : row.Size };
                if (row.PackageTypeId is Guid package)
                {
                    if (old?.PackageTypeId == package)
                        line = line with { PackageCode = old!.PackageCode, PackageName = old!.PackageName };
                    else
                    {
                        var resolution = await catalog.ValidateOriginReferenceAsync("packageType",package,authorization,ct);
                        if (resolution.ErrorCode is not null) return (null, Results.Json(new { code=resolution.ErrorCode },statusCode:resolution.StatusCode));
                        line = line with { PackageCode=resolution.Code, PackageName=resolution.Label };
                    }
                }
                if (row.CabysCode is not null)
                {
                    if (old?.CabysCode == row.CabysCode) line = line with { CabysDescription = old!.CabysDescription };
                    else
                    {
                        try
                        {
                            using var response = await Cabys(clients,authorization,"codigo="+Uri.EscapeDataString(row.CabysCode),ct);
                            if (!response.IsSuccessStatusCode) return (null, Results.Json(new { code="CABYS_UNAVAILABLE" },statusCode:503));
                            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
                            if (!TryCabysRows(doc.RootElement,out var items))
                                return (null, Results.Json(new { code="CABYS_INVALID_CONTRACT" },statusCode:503));
                            var match = items.FirstOrDefault(x => x.codigo == row.CabysCode);
                            if (match is null) return (null, Results.BadRequest(new { code="CABYS_NOT_FOUND" }));
                            line = line with { CabysDescription=match.descripcion };
                        }
                        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !ct.IsCancellationRequested))
                        { return (null, Results.Json(new { code="CABYS_UNAVAILABLE" },statusCode:503)); }
                    }
                    if (string.IsNullOrWhiteSpace(line.CommercialDescription))
                        line = line with { CommercialDescription=old?.CommercialDescription ?? line.CabysDescription };
                }
                verified.Add(line);
            }
            return (verified.ToArray(),null);
    }

    // Hacienda returns { cabys: [...] } for text search and a bare array for
    // exact-code lookups. Pricing transparently returns both formats.
    private sealed record CabysRow(string codigo,string descripcion);
    private static bool TryCabysRows(JsonElement root,out CabysRow[] rows)
    {
        rows=[];
        JsonElement array=root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (!root.TryGetProperty("cabys",out array)) return false;
        }
        if (array.ValueKind != JsonValueKind.Array) return false;
        var parsed = new List<CabysRow>();
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("codigo",out var code) ||
                code.ValueKind is not (JsonValueKind.String or JsonValueKind.Number) ||
                !item.TryGetProperty("descripcion",out var description) ||
                description.ValueKind != JsonValueKind.String) return false;
            var canonical=code.ToString();
            var label=description.GetString()?.Trim();
            if (canonical.Length != 13 || !canonical.All(c => c is >= '0' and <= '9') ||
                string.IsNullOrWhiteSpace(label)) return false;
            parsed.Add(new(canonical,label));
        }
        rows=parsed.ToArray();
        return true;
    }

    internal static decimal AirFactor(IConfiguration config) =>
        decimal.TryParse(config["OperationsCargo:AirVolumetricFactor"],System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,out var factor) && factor > 0 && factor <= 1_000_000m ? factor : DefaultAirFactor;

    private static async Task<HttpResponseMessage> Cabys(IHttpClientFactory clients,string authorization,string query,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,"api/pricing/cabys?"+query);
        request.Headers.Authorization=AuthenticationHeaderValue.Parse(authorization);
        return await clients.CreateClient("pricing-hbl-freight").SendAsync(request,ct);
    }

    private static async Task<bool> CanEditOriginAsync(OperationsCase operation, Guid? id,
        HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        var stage = await OperationsCaseWorkspaceEndpoints.OriginStages(db, operation.Id, id)
            .AsNoTracking().SingleOrDefaultAsync(ct);
        return stage is not null && stage.Status is ("READY" or "IN_PROGRESS") &&
            OperationsCaseAccess.HasScope(http.User, "operations.origin.update") &&
            await access.CanEditAssignedStageAsync(stage.Id, http.User, ct);
    }

    private static async Task<CargoAccess> Permissions(OperationsCase operation,HttpContext http,OperationsDbContext db,OperationsCaseAccess access,CancellationToken ct,string? stageContext = null)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (!actor.HasValue || operation.Status is "CANCELLED" or "COMPLETED" or "CLOSED") return new(false,false,[]);
        var leadership = OperationsCaseAccess.IsSystemAdministrator(http.User) || await access.IsCaseLeadershipAsync(operation.Id,http.User,ct);
        var edit = leadership || (stageContext == "APERTURAS" && await OperationsCaseWorkspaceEndpoints.CanEditApertureAsync(operation.Id,actor.Value,http,access,db,ct));
        var confirm = leadership;
        if (http.Request.Query.TryGetValue("stageId", out var value))
        {
            edit = confirm = stageContext == "COORDINACION_ORIGEN" && Guid.TryParse(value.ToString(), out var stageId) &&
                await CanEditOriginAsync(operation, stageId, http, access, db, ct);
            return new(edit, confirm, []);
        }
        if (stageContext == "COORDINACION_ORIGEN" && await OperationsRoutingExecutionStore.OwnsExecutionAsync(db, operation.Id, ct))
        {
            edit = await CanEditOriginAsync(operation, null, http, access, db, ct);
            return new(edit, edit, []);
        }
        if (!edit && OperationsCaseAccess.HasScope(http.User,"operations.cargo.edit"))
            edit = await access.CanWorkDocumentationAsync(operation.Id,http.User,ct);
        if (OperationsCaseAccess.HasScope(http.User,"operations.origin.update") ||
            OperationsCaseAccess.HasScope(http.User,"operations.aperture.update"))
        {
            var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == operation.Id &&
                (s.DepartmentCode == "APERTURAS" || s.DepartmentCode == "COORDINACION_ORIGEN") &&
                (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "CHANGES_REQUIRED")).ToArrayAsync(ct);
            foreach (var stage in stages)
            {
                if (!await access.CanEditAssignedStageAsync(stage.Id,http.User,ct)) continue;
                if (stage.DepartmentCode == "COORDINACION_ORIGEN" && OperationsCaseAccess.HasScope(http.User,"operations.origin.update"))
                    edit = confirm = true;
                if (stage.DepartmentCode == "APERTURAS" && OperationsCaseAccess.HasScope(http.User,"operations.aperture.update")) edit = true;
            }
        }
        var teams = edit ? await db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor.Value &&
            m.Team.IsActive && m.Team.CompanyId == operation.CompanyId)
            .Select(m => new TeamChoice(m.TeamId,m.Team.Name)).Distinct().ToArrayAsync(ct) : [];
        return new(edit,confirm,teams);
    }

    private static Totals ProjectMeasurements(JsonObject opening, Detail detail, Equipment[] equipment, bool consolidated)
    {
        var rows = Validate(detail,equipment.Select(e=>e.Id).ToHashSet(), consolidated);
        var totals = Sum(rows,detail.Modality,detail.AirFactor);
        if (rows.Length == 0)
            totals = totals with { GrossKg = OperationsCargoMeasurements.Positive(opening["actualWeightKg"]) ?? OperationsCargoMeasurements.Positive(opening["weightKg"]),
                VolumeCbm = OperationsCargoMeasurements.Positive(opening["volumeCbm"]) };
        return OperationsCargoOverrides.Read(opening).Apply(totals,detail.Modality,detail.AirFactor);
    }

    internal static object? WorkspaceTotals(OperationsCase operation)
    {
        var detail = Read(operation.CargoDetailJson);
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var mode = Modality(operation.ModalityCode, opening);
        if (detail is not null && detail.Modality != mode) return null;
        if (IsFull(mode))
        {
            if (detail is null && !EquipmentFor(operation.Id, opening).Any(e => e.Historical?.Count > 0)) return null;
            var facts = OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson, mode);
            return new { grossKg = facts["actualWeightKg"], volumeCbm = facts["volumeCbm"], packages = facts["packageCount"] };
        }
        if (detail is not { ConfirmedAtUtc: not null, Lines.Length: > 0 }) return null;
        try
        {
            var totals = ProjectMeasurements(opening, detail, EquipmentFor(operation.Id, opening), IsConsolidated(operation.ModalityCode, opening));
            return new { totals.GrossKg, totals.VolumeCbm, totals.Packages };
        }
        catch (ArgumentException) { return null; }
    }

    private static object Project(OperationsCase operation,IConfiguration config,CargoAccess permissions)
    {
        var opening=OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var modality=Modality(operation.ModalityCode,opening);
        var equipment=EquipmentFor(operation.Id,opening);
        var detail=Read(operation.CargoDetailJson) ?? new Detail(modality,AirFactor(config),[]);
        if (detail.Lines.Length==0) detail=detail with { Modality=modality };
        var consolidated = IsConsolidated(operation.ModalityCode, opening);
        var rows = Validate(detail, equipment.Select(x => x.Id).ToHashSet(), consolidated);
        var groups = rows.ToLookup(r => r.Line.EquipmentId);
        var projectedEquipment = equipment.Select(e =>
        {
            var group = groups[e.Id].ToArray();
            return new { equipment = e, totals = Sum(group, detail.Modality, detail.AirFactor),
                physical = EquipmentAmounts(e, group, detail.Modality, detail.AirFactor) };
        }).ToArray();
        var physicalTotals = IsFull(modality) && (operation.CargoDetailJson is not null ||
            projectedEquipment.Any(e => e.physical.Packages.HasValue || e.physical.GrossKg.HasValue || e.physical.VolumeCbm.HasValue))
            ? CombineEquipment(projectedEquipment.Select(e => e.physical)) : null;
        return new { operation.Version, detail.Modality, detail.AirFactor, detail.ConfirmedAtUtc, detail.ConfirmedBy, permissions.CanEdit, permissions.CanConfirm, permissions.Teams, lines=rows,
            equipment = projectedEquipment, physicalTotals,
            measurements = OperationsCargoOverrides.Applies(modality) ? OperationsCargoOverrides.Read(opening) : null,
            totals=rows.Length==0 && !OperationsCargoOverrides.Applies(modality) ? null : ProjectMeasurements(opening,detail,equipment,consolidated),
            legacyTotals=new { packageCount=opening["packageCount"], grossKg=opening["actualWeightKg"] ?? (IsFull(modality) ? null : opening["weightKg"]),
                estimatedKg=opening["estimatedWeightKg"] ?? opening["quotedWeightKg"], volumeCbm=opening["volumeCbm"],
                volumeValue=opening["volumeValue"], volumeUnit=opening["volumeUnit"], weightValue=opening["weightValue"], weightUnit=opening["weightUnit"] },
            totalsSource=rows.Length==0 ? "LEGACY" : "DETAIL" };
    }
}
