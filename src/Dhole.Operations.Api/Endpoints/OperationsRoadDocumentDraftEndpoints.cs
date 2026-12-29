using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.TerrestrialDocuments;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Editable preparation only. This endpoint cannot issue, number or register an official document.</summary>
public static class OperationsRoadDocumentDraftEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public sealed record DraftPayload(string? Issuer, string? ExternalOrManualCp, string? Payment,
        string? Currency, decimal? InternationalFreight, decimal? Insurance, RoadCargoLine[]? Lines,
        Dictionary<string, string>? ReviewedFields = null, Guid[]? OcrSourceVersionIds = null);
    public sealed record SaveRequest(long ExpectedCaseVersion, long ExpectedDraftVersion, DraftPayload? Draft);

    private static DraftPayload Empty => new("Own", null, null, "USD", null, null, []);
    private static bool Enabled(IConfiguration config) =>
        bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) && enabled;
    public static bool Supported(string modality, string openingDataJson)
    {
        try
        {
            using var json = JsonDocument.Parse(openingDataJson);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return false;
            string? Read(string name) => json.RootElement.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim().ToUpperInvariant() : null;
            var shipment = Read("shipmentType");
            if (string.IsNullOrEmpty(shipment)) shipment = modality.Trim().ToUpperInvariant();
            if (shipment is not ("FCL" or "FTL" or "LTL")) return false;
            var transport = Read("transportType");
            // FTL/LTL historical records imply road only if no explicit transport is saved.
            // FCL must explicitly be road. Multimodal requires a separately validated road leg.
            return transport is "ROAD" or "LAND" or "TERRESTRE" ||
                (string.IsNullOrEmpty(transport) && (modality is "FTL" or "LTL") && (shipment is "FTL" or "LTL"));
        }
        catch (JsonException) { return false; }
    }

    // Strict bounds; incomplete drafts are allowed but malformed values are not.
    public static bool IsValidDraft(DraftPayload? value) =>
        value is not null && (value.Issuer is "Own" or "Panama") &&
        (value.Payment is null or "Collect" or "Prepaid") &&
        (value.ExternalOrManualCp is null || value.ExternalOrManualCp.Length <= 120) &&
        value.Currency is { Length: 3 } currency && currency.All(c => c is >= 'A' and <= 'Z') &&
        ValidAmount(value.InternationalFreight) && ValidAmount(value.Insurance) &&
        RoadOcrReview.ValidFields(value.ReviewedFields) &&
        (value.OcrSourceVersionIds is null || (value.OcrSourceVersionIds.Length <= 30 &&
            value.OcrSourceVersionIds.All(id => id != Guid.Empty) && value.OcrSourceVersionIds.Distinct().Count() == value.OcrSourceVersionIds.Length)) &&
        value.Lines is { Length: <= 200 } && value.Lines.All(l => l is not null &&
            l.Packages is >= 1 and <= 10000000 &&
            !string.IsNullOrWhiteSpace(l.Description) && l.Description.Length <= 1000 &&
            l.GrossWeightKg is > 0 and <= 1000000000m &&
            decimal.Round(l.GrossWeightKg, 3) == l.GrossWeightKg) &&
        value.Lines.Sum(l => (long)l.Packages) <= int.MaxValue;
    private static bool ValidAmount(decimal? amount) =>
        amount is null || (amount.Value is >= 0 and <= 1000000000m && decimal.Round(amount.Value, 2) == amount.Value);

    private static string RoadOpening(OperationsCase operation) => operation.ModalityCode == "FTL"
        ? OperationsCargoDetail.OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson, operation.ModalityCode).ToJsonString()
        : operation.OpeningDataJson;

    private static OperationsCargoDetail.CalculatedLine[]? FullCargoLines(OperationsCase operation)
    {
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var modality = OperationsCargoDetail.Modality(operation.ModalityCode, opening);
        if (!OperationsCargoDetail.IsFull(modality)) return null;
        var detail = OperationsCargoDetail.Read(operation.CargoDetailJson);
        if (detail is null || detail.Modality != modality) return [];
        try
        {
            var ids = OperationsCargoDetail.EquipmentFor(operation.Id, opening).Select(e => e.Id).ToHashSet();
            return OperationsCargoDetail.Validate(detail, ids);
        }
        catch (ArgumentException) { return []; }
    }

    internal static async Task<RoadCargo> ReadCargo(Guid id, OperationsCase operation, DraftPayload draft,
        OperationsDbContext db, CancellationToken ct)
    {
        var key = $"case:{id:D}";
        var gcf = await db.GcfReferences.AsNoTracking().Where(r => r.OwnerKey == key && r.RetiredAtUtc == null)
            .Select(r => r.Code).SingleOrDefaultAsync(ct) ?? "";
        // Only current received versions of protected, classified documents count.
        // A generic upload, a historic unowned attachment or a generated shipping order is not evidence.
        var evidence = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == id &&
            d.OwnerStageId != null && d.OwnerStage != null && d.OwnerStage.CaseId == id &&
            d.AccessClass == OperationsDocumentPolicy.Operational && (d.Status != "REMOVED" && d.Status != "ANNULLED") &&
            (d.DocumentTypeCode == "COMMERCIAL_INVOICE" || d.DocumentTypeCode == "PACKING_LIST" || d.DocumentTypeCode == "LOADING_ORDER"))
            .Select(d => new { d.DocumentTypeCode, Latest = d.Versions.Where(v => v.RemovedAtUtc == null).OrderByDescending(v => v.Id == d.CurrentVersionId).ThenByDescending(v => v.VersionNumber)
                .Select(v => v.ReviewStatus).FirstOrDefault() }).ToListAsync(ct);
        var received = evidence.Where(d => d.Latest is not null and not "ANNULLED").Select(d => d.DocumentTypeCode).ToHashSet();
        var documents = new RoadSupportingDocuments(received.Contains("COMMERCIAL_INVOICE"),
            received.Contains("PACKING_LIST"), received.Contains("LOADING_ORDER"));
        var issuer = draft.Issuer == "Panama" ? RoadDocumentIssuer.Panama : RoadDocumentIssuer.Own;
        RoadFreightPayment? payment = draft.Payment switch { "Collect" => RoadFreightPayment.Collect, "Prepaid" => RoadFreightPayment.Prepaid, _ => null };
        var operational = FullCargoLines(operation);
        var lines = operational?.Select(row => new RoadCargoLine(row.Line.Quantity, row.Line.CommercialDescription ?? "",
            decimal.Round(row.GrossKg ?? 0, 3))).ToArray() ?? draft.Lines ?? [];
        return new RoadCargo(id, gcf, operation.DestinationCountryCode ?? "", issuer,
            draft.ExternalOrManualCp, payment, draft.Currency ?? "USD",
            draft.InternationalFreight, draft.Insurance, documents, lines);
    }

    internal static DraftPayload ReadDraft(OperationsRoadDocumentDraft? saved) =>
        saved is null ? Empty : JsonSerializer.Deserialize<DraftPayload>(saved.PayloadJson, Json) ?? Empty;

    private static async Task<object?> CommercialSuggestion(OperationsCase operation, HttpContext http,
        OperationsDbContext db, CancellationToken ct)
    {
        // Do not expose internal costs, or bypass the existing sale visibility permission.
        if (!OperationsCaseAccess.HasScope(http.User, "operations.cost.read") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.finance.manage")) return null;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null || !await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct))
            return null;
        var rows = OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, true);
        var freight = rows.Where(x => x.CostDetailType == "Freight").ToArray();
        var insurance = rows.Where(x => x.CostDetailType == "Insurance").ToArray();
        if (freight.Length != 1 || insurance.Length > 1) return null;
        var line = freight[0];
        if (line.CurrencyCode is not { Length: 3 } iso || iso.Any(c => c is < 'A' or > 'Z') ||
            line.SaleAmount is null || !ValidAmount(line.SaleAmount)) return null;
        if (insurance.Length == 1 && (insurance[0].CurrencyCode != iso ||
            insurance[0].SaleAmount is null || !ValidAmount(insurance[0].SaleAmount))) return null;
        // Sale subtotal (before tax), never supplier cost or commercial invoice value.
        return new { currency = iso, internationalFreight = line.SaleAmount,
            insurance = insurance.SingleOrDefault()?.SaleAmount, commercialRevision = snapshot.CommercialRevision };
    }

    private static async Task<object> Projection(Guid id, OperationsCase operation, OperationsRoadDocumentDraft? saved,
        bool canEdit, HttpContext http, OperationsDbContext db, CancellationToken ct)
    {
        var draft = ReadDraft(saved);
        var cargo = await ReadCargo(id, operation, draft, db, ct);
        var operational = FullCargoLines(operation);
        return new { caseId = id, caseVersion = operation.Version, draftVersion = saved?.Version ?? 0,
            canEdit, gcf = cargo.Gcf, cpNumber = cargo.CpNumber, draft, documents = cargo.Documents,
            inheritedFields = await RoadDocumentPartyProjection.ReadAsync(RoadOpening(operation), operation.OriginCountryCode, operation.DestinationCountryCode, operation.ModalityCode, http, ct),
            commercialSuggestion = await CommercialSuggestion(operation, http, db, ct),
            operationalCargoLines = operational?.Select(row => new { id = row.Line.Id, packages = row.Line.Quantity,
                description = row.Line.CommercialDescription, grossWeightKg = row.GrossKg }),
            totalPackages = cargo.TotalPackages, totalGrossWeightKg = cargo.TotalGrossWeightKg,
            totalFreightAndInsurance = cargo.TotalFreightAndInsurance,
            inputBlockers = RoadDocumentRules.Validate(cargo),
            // Draft-only; no promise of format, external evidence or PDF issuance.
            issuanceEnabled = false };
    }

    internal static async Task<(RoadTransportPrintData Transport, RoadCargoPrintData Print)> PreviewPrintData(OperationsCase operation, DraftPayload draft, RoadCargo cargo, DateTimeOffset? draftUpdatedAt, HttpContext http, CancellationToken ct)
    {
    var fields = await RoadDocumentPartyProjection.ReadAsync(RoadOpening(operation), operation.OriginCountryCode,
        operation.DestinationCountryCode, operation.ModalityCode, http, ct);
    string Field(string key)
    {
        if (fields.TryGetValue(key, out var inherited)) return inherited.Value;
        return draft.ReviewedFields?.GetValueOrDefault(key) ?? "";
    }
    var transport = new RoadTransportPrintData(draftUpdatedAt?.ToOffset(TimeSpan.FromHours(-6)).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture) ?? "", Field("loadingDate"), Field("loadingPlace"),
        Field("unloadingPlace"), Field("exitCustoms"), Field("entryCustoms"), Field("cargoOrigin"),
        Field("destination"), Field("driver"), Field("passport"), Field("sealNumber"),
        Field("trailerPlate"), Field("tractorPlate"), Field("driverLicense"), Field("driverNationality"),
        Field("carrier"), Field("carrierCode"), Field("finalDeliveryPlace"));
    var print = new RoadCargoPrintData(cargo, Field("invoiceNumber"),
        new(Field("shipper"), Field("shipperAddress"), Field("shipperTaxId")),
        new(Field("consignee"), Field("consigneeAddress"), Field("consigneeTaxId")),
        new(Field("notifyParty"), Field("notifyAddress"), Field("notifyTaxId")));
        return (transport, print);
    }

    internal static async Task<IResult> RenderPreviewAsync(IConfiguration config, bool cartaPorte,
        Func<byte[], byte[]> bind, string fileName, CancellationToken ct, string? format = null)
    {
        // Only version-controlled, sanitized templates shipped with this API are accepted.
        // Their SHA-256 identity is verified by the binder on every render. Legacy external
        // paths and manual review environment flags are intentionally not consulted.
        if (!Enabled(config)) return Results.Forbid();
        if (format is not (null or "docx" or "pdf")) return Results.BadRequest(new { code = "OPERATIONS_ROAD_FORMAT_INVALID" });
        var path = Path.Combine(AppContext.BaseDirectory, "Templates", "Road", cartaPorte ? "carta-porte.docx" : "manifiesto.docx");
        if (!File.Exists(path))
            return Results.Json(new { code = "OPERATIONS_ROAD_TEMPLATE_UNAVAILABLE" }, statusCode: 503);
        try
        {
            await using var stream = File.OpenRead(path);
            if (stream.Length is <= 0 or > 20 * 1024 * 1024)
                return Results.Json(new { code = "OPERATIONS_ROAD_TEMPLATE_INVALID" }, statusCode: 503);
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, ct);
            var original = bytes.ToArray();

            var file = bind(original);
            if (format == "pdf")
                return Results.File(await RoadPreviewPdfConverter.ConvertAsync(file, ct), "application/pdf", Path.ChangeExtension(fileName, ".pdf"));
            return Results.File(file, "application/vnd.openxmlformats-officedocument.wordprocessingml.document", fileName);
        }
        catch (InvalidOperationException ex) when (ex.Message == "ROAD_PDF_BUSY")
        {
            return Results.Json(new { code = "OPERATIONS_ROAD_PDF_BUSY" }, statusCode: 503);
        }
        catch (InvalidOperationException ex) when (ex.Message is "ROAD_PDF_TIMEOUT" or "ROAD_PDF_CONVERSION_FAILED" or "ROAD_PDF_PROCESS_UNAVAILABLE")
        {
            return Results.Json(new { code = "OPERATIONS_ROAD_PDF_CONVERSION_FAILED" }, statusCode: 503);
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new { code = "OPERATIONS_ROAD_PREVIEW_LAYOUT_OR_DATA" });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Xml.XmlException or IndexOutOfRangeException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return Results.Json(new { code = "OPERATIONS_ROAD_TEMPLATE_INVALID" }, statusCode: 503);
        }
    }

    public static void Map(RouteGroupBuilder api)
    {
        // The CP reference is operational, unlike the full financial/document draft.
        // Origin and Transit consume this minimal projection, never sale data.
        api.MapGet("/cases/{id:guid}/road-document-reference", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.view-reference")) return Results.Forbid();
            if (!Enabled(config) || !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !Supported(operation.ModalityCode, operation.OpeningDataJson)) return Results.NotFound();
            var saved = await db.RoadDocumentDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.CaseId == id, ct);
            if (saved is not null)
                saved.PayloadJson = (await OperationsRelationalRead.RoadDraftAsync(db,id,saved.Version,saved.PayloadJson,OperationsRelationalRead.Enabled(config,"RoadDraft"),ct)).Payload ?? saved.PayloadJson;
            var cargo = await ReadCargo(id, operation, ReadDraft(saved), db, ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = id, caseVersion = operation.Version,
                draftVersion = saved?.Version ?? 0, gcf = cargo.Gcf,
                cpNumber = saved is null ? null : cargo.CpNumber,
                state = saved is null ? "NOT_PREPARED" : "DRAFT_ONLY" });
        });

        api.MapGet("/cases/{id:guid}/road-document-draft", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.view-draft")) return Results.Forbid();
            if (!Enabled(config) || !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !Supported(operation.ModalityCode, operation.OpeningDataJson)) return Results.NotFound();
            if (!await OperationsRoadDocumentAccess.CanReadAsync(id, http.User, access, db, ct)) return Results.Forbid();
            var stage = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
            var saved = await db.RoadDocumentDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.CaseId == id, ct);
            if (saved is not null)
                saved.PayloadJson = (await OperationsRelationalRead.RoadDraftAsync(db,id,saved.Version,saved.PayloadJson,OperationsRelationalRead.Enabled(config,"RoadDraft"),ct)).Payload ?? saved.PayloadJson;
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await Projection(id, operation, saved, stage is not null && OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.edit-draft"), http, db, ct));
        });

        // Read-only rendering of a saved snapshot. No official number is allocated.
        api.MapGet("/cases/{id:guid}/road-document-preview/{kind}", async (Guid id, string kind,
            long caseVersion, long draftVersion, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct, string? format = null) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.view-preview")) return Results.Forbid();
            http.Response.Headers.CacheControl = "private, no-store";
            if (!Enabled(config) || !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !await OperationsRoadDocumentAccess.CanReadAsync(id, http.User, access, db, ct))
                return Results.Forbid();
            if (kind is not ("carta-porte" or "manifest-cargo")) return Results.NotFound();
            // Reuse actual case/document ACL; never accept client-provided print data or template paths.
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !Supported(operation.ModalityCode, operation.OpeningDataJson)) return Results.NotFound();
            var saved = await db.RoadDocumentDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.CaseId == id, ct);
            if (saved is null || operation.Version != caseVersion || saved.Version != draftVersion)
                return Results.Conflict(new { code = "OPERATIONS_ROAD_DRAFT_VERSION_CONFLICT" });
            var draft = ReadDraft(saved);
            var cargo = await ReadCargo(id, operation, draft, db, ct);
            var cartaPorte = kind == "carta-porte";
            if (cartaPorte && cargo.Issuer != RoadDocumentIssuer.Own)
                return Results.Conflict(new { code = "OPERATIONS_ROAD_EXTERNAL_CP" });
            var (transport, print) = await PreviewPrintData(operation, draft, cargo, saved.UpdatedAtUtc, http, ct);
            await tx.CommitAsync(ct);
            return await RenderPreviewAsync(config, cartaPorte, original => cartaPorte ?
                RoadDocxDraftBinder.CartaPorteDraft(original, transport, print) :
                RoadDocxDraftBinder.ManifestDraft(original, transport,
                    new RoadManifest(cargo.Gcf, RoadManifestLevel.Cargo, cargo.DestinationCountry, new[] { cargo }),
                    new Dictionary<Guid, RoadCargoPrintData> { [id] = print }),
                $"BORRADOR-{kind}-{id:N}-v{saved.Version}.docx", ct, format);
        });

        api.MapPut("/cases/{id:guid}/road-document-draft", async (Guid id, SaveRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.edit-draft")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.document.upload") ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedDraftVersion < 0 || !IsValidDraft(input.Draft))
                return Results.BadRequest(new { code = "OPERATIONS_ROAD_DRAFT_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !Supported(operation.ModalityCode, operation.OpeningDataJson)) return Results.NotFound();
            var stage = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
            if (stage is null) return Results.Forbid();
            var saved = await db.RoadDocumentDrafts.SingleOrDefaultAsync(d => d.CaseId == id, ct);
            if (operation.Version != input.ExpectedCaseVersion || (saved?.Version ?? 0) != input.ExpectedDraftVersion)
                return Results.Conflict(new { code = "OPERATIONS_ROAD_DRAFT_VERSION_CONFLICT", caseVersion = operation.Version, draftVersion = saved?.Version ?? 0 });
            var before = saved is null ? null : JsonSerializer.Deserialize<DraftPayload>(saved.PayloadJson, Json);
            var next = input.Draft! with {
                ExternalOrManualCp = string.IsNullOrWhiteSpace(input.Draft!.ExternalOrManualCp) ? null : input.Draft.ExternalOrManualCp.Trim(),
                ReviewedFields = input.Draft.ReviewedFields ?? before?.ReviewedFields,
                OcrSourceVersionIds = input.Draft.OcrSourceVersionIds ?? before?.OcrSourceVersionIds,
                Lines = FullCargoLines(operation) is not null ? before?.Lines ?? [] : input.Draft.Lines
            };
            // Keep historic values for audit, but never accept new overrides for a source-owned field.
            var inherited = RoadDocumentSharedFields.Read(RoadOpening(operation), operation.OriginCountryCode, operation.DestinationCountryCode, operation.ModalityCode);
            if (next.ReviewedFields is not null)
            {
                var additional = next.ReviewedFields.Where(x => !inherited.ContainsKey(x.Key))
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
                // Historical print-only values are evidence until manually reconciled at their owner.
                // Never promote them to confirmed origin data or discard them on an unrelated save.
                if (before?.ReviewedFields is not null)
                    foreach (var field in before.ReviewedFields.Where(x => inherited.ContainsKey(x.Key)))
                        additional[field.Key] = field.Value;
                next = next with { ReviewedFields = additional };
            }
            if (next.OcrSourceVersionIds is { Length: > 0 } sourceIds)
            {
                var count = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == id &&
                    d.OwnerStageId != null && d.OwnerStage != null && d.OwnerStage.CaseId == id &&
                    d.AccessClass == OperationsDocumentPolicy.Operational && d.Status != "REJECTED" &&
                    (d.DocumentTypeCode == "COMMERCIAL_INVOICE" || d.DocumentTypeCode == "PACKING_LIST" || d.DocumentTypeCode == "LOADING_ORDER"))
                    .Select(d => d.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault())
                    .CountAsync(v => v != null && v.ReviewStatus != "REJECTED" && sourceIds.Contains(v.Id), ct);
                if (count != sourceIds.Length) return Results.Conflict(new { code = "OPERATIONS_OCR_SOURCE_CHANGED" });
            }
            if (saved is null)
            {
                saved = new OperationsRoadDocumentDraft { CaseId = id };
                db.RoadDocumentDrafts.Add(saved);
            }
            else saved.Version++;
            saved.PayloadJson = JsonSerializer.Serialize(next, Json);
            saved.UpdatedBy = actor.Value;
            saved.UpdatedAtUtc = DateTimeOffset.UtcNow;
            operation.Version++;
            operation.UpdatedAtUtc = saved.UpdatedAtUtc;
            OperationsAuditWriter.Case(db, id, stage!.Id, actor.Value, "operations.road-document.draft.updated",
                before, new { draftVersion = saved.Version, draft = next });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_ROAD_DRAFT_VERSION_CONFLICT" }); }
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await Projection(id, operation, saved, true, http, db, ct));
        });
    }
}
