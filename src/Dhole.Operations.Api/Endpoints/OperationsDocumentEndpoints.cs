using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Application.TerrestrialDocuments;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Protected stage-owned documents. Legacy rows remain intact but
/// cannot enter the transversal projection until ownership is verified.</summary>
public static class OperationsDocumentEndpoints
{
    public sealed record RegisterRequest(Guid OwnerStageId, Guid StorageFileId, string DocumentTypeCode, long ExpectedVersion, string? DocumentDepartmentCode = null, string? Comment = null, Guid? DocumentId = null, Guid? ExpectedLatestVersionId = null);
    public sealed record ReviewRequest(long ExpectedVersion, string Decision, string Reason);
    internal sealed record StorageMetadata(Guid Id, string FileName, string MimeType, string? Sha256, long SizeInBytes);

    private static bool Enabled(IConfiguration config) =>
        bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) && enabled;

    internal static async Task<bool> CanUpload(Guid stageId, HttpContext http, OperationsCaseAccess access,
        OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(http.User, "operations.document.upload") ||
            !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create")) return false;
        var stage = await db.CaseStages.AsNoTracking().Where(s => s.Id == stageId)
            .Select(s => new { s.CaseId, s.DepartmentCode, s.Status, CaseStatus = s.Case.Status }).SingleOrDefaultAsync(ct);
        if (stage is not null && OperationsDocumentPolicy.SupportsOwner(stage.DepartmentCode) &&
            stage.Status != "SKIPPED" && stage.Status != "CANCELLED" &&
            await access.CanWorkDocumentationAsync(stage.CaseId, http.User, ct)) return true;
        return stage is not null && OperationsDocumentPolicy.CanRegister(stage.CaseId, stage.CaseId,
            stage.DepartmentCode, stage.Status, stage.CaseStatus, "HBL") &&
            await access.CanReadDocumentAsync(stage.CaseId, http.User, ct);
    }

    // Filter is built from persisted document ownership, not a caller's department.
    private static IQueryable<OperationsDocument> Transversal(OperationsDbContext db, Guid caseId) =>
        db.Documents.AsNoTracking().Where(d => d.CaseId == caseId && d.OwnerStageId != null &&
            d.OwnerStage != null && d.OwnerStage.CaseId == caseId && d.AccessClass == "OPERATIONAL" &&
            OperationsDocumentPolicy.DocumentTypes.Contains(d.DocumentTypeCode) &&
            (d.OwnerStage.DepartmentCode == "APERTURAS" || d.OwnerStage.DepartmentCode == "COORDINACION_ORIGEN" ||
             d.OwnerStage.DepartmentCode == "TRANSITO" || d.OwnerStage.DepartmentCode == "PANAMA" ||
             d.OwnerStage.DepartmentCode == "COSTA_RICA" || d.OwnerStage.DepartmentCode == "DOCUMENTACION" ||
             (d.OwnerStage.DepartmentCode.StartsWith("DESTINO_") && d.OwnerStage.DepartmentCode.Length == 10)));

    private static async Task<string[]> CaseDocumentDepartments(OperationsDbContext db, Guid id, CancellationToken ct)
    {
        var pod = await db.Cases.AsNoTracking().Where(c => c.Id == id).Select(c => c.DestinationCountryCode).SingleAsync(ct);
        var countries = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED" &&
            l.DestinationKind == "ENTRY_TRANSFER" && l.DestinationStageId != null)
            .Select(l => l.ToCountryCode).ToListAsync(ct);
        if (pod is not null) countries.Add(pod);
        var regionalCr=await db.CaseStages.AsNoTracking().AnyAsync(s=>s.CaseId==id&&s.DepartmentCode==OperationsDestinationCommonPolicy.RegionalCrDepartment,ct);
        return new[] { "APERTURAS", "DOCUMENTACION", "COORDINACION_ORIGEN", "TRANSITO" }
            .Concat(regionalCr?new[]{OperationsDestinationCommonPolicy.RegionalCrDepartment}:Array.Empty<string>())
            .Concat(countries.Select(country => OperationsOriginRouting.Country(country, null)).OfType<string>()
                .Select(OperationsItineraryPolicy.DestinationDepartment)).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static IEndpointRouteBuilder MapOperationsDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        HouseBillDocumentDraftEndpoints.Map(api);
        api.MapGet("/document-stages/{stageId:guid}/upload-access", async (
            Guid stageId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.document-access.check-upload"))
                return Results.StatusCode(403);
            if (!Enabled(config)) return Results.StatusCode(403);
            // Storage's protected owner locator is also used for private notes.
            // Always resolve a note before a stage; a note can never become transversal.
            if (await db.InternalNotes.AsNoTracking().AnyAsync(n => n.Id == stageId, ct))
                return await OperationsCollaborationEndpoints.CanAccessNoteAsync(stageId, null, true, http, access, db, ct)
                    ? Results.NoContent() : Results.StatusCode(403);
            if(await db.InventoryItems.AsNoTracking().AnyAsync(x=>x.Id==stageId,ct))
                return await OperationsInventoryEndpoints.CanAccessOwner(stageId,null,true,http,access,db,ct) ? Results.NoContent() : Results.StatusCode(403);
            return await CanUpload(stageId, http, access, db, ct) ? Results.NoContent() : Results.StatusCode(403);
        });

        api.MapGet("/document-stages/{stageId:guid}/files/{fileId:guid}/read-access", async (
            Guid stageId, Guid fileId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.document-access.check-read"))
                return Results.StatusCode(403);
            if (!Enabled(config) || fileId == Guid.Empty) return Results.StatusCode(403);
            if (await db.InternalNotes.AsNoTracking().AnyAsync(n => n.Id == stageId, ct))
                return await OperationsCollaborationEndpoints.CanAccessNoteAsync(stageId, fileId, false, http, access, db, ct)
                    ? Results.NoContent() : Results.StatusCode(403);
            if(await db.InventoryItems.AsNoTracking().AnyAsync(x=>x.Id==stageId,ct))
                return await OperationsInventoryEndpoints.CanAccessOwner(stageId,fileId,false,http,access,db,ct) ? Results.NoContent() : Results.StatusCode(403);
            var caseId = await db.CaseStages.AsNoTracking().Where(s => s.Id == stageId)
                .Select(s => (Guid?)s.CaseId).SingleOrDefaultAsync(ct);
            if (!caseId.HasValue || !await access.CanReadDocumentAsync(caseId.Value, http.User, ct))
                return await OperationsRegionalTaxEndpoints.CanReadReceipt(stageId,fileId,http,access,db,ct) ? Results.NoContent() : Results.StatusCode(403);
            return await Transversal(db, caseId.Value).AnyAsync(d =>
                d.OwnerStageId == stageId && d.Versions.Any(v => v.StorageFileId == fileId), ct)
                ? Results.NoContent() : Results.StatusCode(403);
        });

        api.MapGet("/cases/{id:guid}/documents/v2", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view")) return Results.Forbid();
            if (!await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            if (!Enabled(config)) return Results.Ok(new { caseId = id, enabled = false, items = Array.Empty<object>(), uploadOwners = Array.Empty<object>(), documentTypes = Array.Empty<string>(), documentDepartments = Array.Empty<string>() });
            // Pricing resolves freight only through the existing case/document authorization.
            if (http.Request.Query["prepareOwnHblFreightReference"] == "true")
            {
                if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create") ||
                    await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct) is null)
                    return Results.Forbid();
                var source = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
                var reference = source is null ? null : await HouseBillFreightProjection.ReferenceAsync(db, source, ct);
                http.Response.Headers.CacheControl = "private, no-store";
                return reference is null ? Results.NotFound() : Results.Ok(reference);
            }
            // Opt-in projection on the existing protected document read route.
            // No new permission, storage owner or document issuance is implied.
            if (http.Request.Query["prepareOwnHbl"] == "true")
            {
                if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create") ||
                    await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct) is null)
                    return Results.Forbid();
                await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
                var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
                if (operation is null || !HouseBillOperationalProjection.SupportsHouseBill(operation.ModalityCode, operation.OpeningDataJson, operation.DestinationCountryCode))
                    return Results.NotFound();
                var gcfOwner = $"case:{id:D}";
                var gcf = await db.GcfReferences.AsNoTracking()
                    .Where(r => r.OwnerKey == gcfOwner && r.RetiredAtUtc == null)
                    .Select(r => r.Code).SingleOrDefaultAsync(ct);
                var draft = await HouseBillOperationalProjection.ReadAsync(operation.OpeningDataJson, operation.OriginCountryCode,
                    operation.DestinationCountryCode, operation.ModalityCode, true, operation.Idtra, gcf, http, ct);
                // The document owner can read only the customer-facing freight
                // for this case; internal costs and margins retain their own scopes.
                var freight = await HouseBillFreightProjection.ReadAsync(db, operation, http, ct);
                if (HouseBillOperationalProjection.IsMultimodalMaritime(operation.ModalityCode, operation.OpeningDataJson) &&
                    freight?.PanamaCostaRica != true)
                    return Results.Conflict(new { code = "OPERATIONS_HBL_MULTIMODAL_ROUTE_UNVERIFIED" });
                if (freight is { } value)
                    draft = draft with { Currency = value.Maritime?.Currency, InternationalFreight = value.Maritime?.Amount,
                        OriginCharges = value.Origin, LandFreight = value.Land, PanamaCostaRica = value.PanamaCostaRica };
                var saved = await db.HouseBillDrafts.AsNoTracking().SingleOrDefaultAsync(d => d.CaseId == id, ct);
                var inputs = HouseBillDocumentDraftEndpoints.Read(saved);
                draft = inputs.ApplyCharges(draft);
                // Legacy editable inputs are retained for API compatibility, but cannot override case-owned HBL fields.
                var format = http.Request.Query["format"].ToString();
                if (format.Length > 0)
                {
                    if (format is not ("docx" or "pdf"))
                        return Results.BadRequest(new { code = "OPERATIONS_HBL_FORMAT_INVALID" });
                    if (!long.TryParse(http.Request.Query["caseVersion"].ToString(), out var caseVersion) ||
                        !long.TryParse(http.Request.Query["draftVersion"].ToString(), out var draftVersion) ||
                        saved is null || caseVersion != operation.Version || draftVersion != saved.Version)
                        return Results.Conflict(new { code = "OPERATIONS_HBL_DRAFT_VERSION_CONFLICT" });
                    await transaction.CommitAsync(ct);
                    http.Response.Headers.CacheControl = "private, no-store";
                    return await HouseBillDocumentDraftEndpoints.RenderAsync(draft, operation.Idtra, saved.Version, format, ct);
                }
                await transaction.CommitAsync(ct);
                http.Response.Headers.CacheControl = "private, no-store";
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, draftVersion = saved?.Version ?? 0,
                    canEdit = true, issuanceEnabled = false, draft, inputs,
                    totals = Dhole.Operations.Application.MaritimeDocuments.HouseBillDraftRules.Totals(draft),
                    blockers = Dhole.Operations.Application.MaritimeDocuments.HouseBillDraftRules.ReadinessBlockers(draft, operation.ModalityCode == "FCL") });
            }
            var documental = await access.CanWorkDocumentationAsync(id, http.User, ct);
            var removableOwners = new List<Guid>();
            if (OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.review") &&
                OperationsCaseAccess.HasScope(http.User, "operations.document.validate") &&
                OperationsCaseAccess.HasScope(http.User, "operations.document.manage") &&
                await db.Cases.AnyAsync(c => c.Id == id && c.Status != "COMPLETED" && c.Status != "CANCELLED", ct))
            {
                var candidates = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id &&
                    (documental ? s.Status != "SKIPPED" && s.Status != "CANCELLED" : (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED")))
                    .Select(s => s.Id).ToArrayAsync(ct);
                foreach (var stageId in candidates)
                    if (documental || await access.CanEditAssignedStageAsync(stageId, http.User, ct)) removableOwners.Add(stageId);
            }
            var removeOwnerIds = removableOwners.ToArray();
            var items = await Transversal(db, id).OrderBy(d => d.CreatedAtUtc)
                .Select(d => new { d.Id, d.DocumentTypeCode, d.OwnerStageId, departmentCode = d.DocumentDepartmentCode ?? d.OwnerStage!.DepartmentCode,
                    d.Status, d.Version, d.CreatedAtUtc, canRemove = d.Status != "REMOVED" && d.OwnerStageId.HasValue && removeOwnerIds.Contains(d.OwnerStageId.Value), versions = d.Versions.OrderByDescending(v => v.VersionNumber)
                        .Select(v => new { v.Id, v.VersionNumber, v.StorageFileId, v.FileName, v.MimeType, v.UploadedBy,
                            v.UploadedAtUtc, v.ReviewStatus, v.Comment }).ToArray() }).ToArrayAsync(ct);
            // Documentation is transversal for case-authorized users with explicit document-write scopes.
            // A selected tab never grants case access or changes a stage assignment.
            var uploadOwners = new List<object>();
            if (OperationsCaseAccess.HasScope(http.User, "operations.document.upload") && OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create"))
            {
                var candidates = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id &&
                    (documental ? s.Status != "SKIPPED" && s.Status != "CANCELLED" : (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED")))
                    .Select(s => new { s.Id, s.DepartmentCode }).ToArrayAsync(ct);
                foreach (var candidate in candidates)
                    if (await CanUpload(candidate.Id, http, access, db, ct))
                        uploadOwners.Add(new { stageId = candidate.Id, departmentCode = candidate.DepartmentCode });
            }
            return Results.Ok(new { caseId = id, enabled = true, items, uploadOwners, documentTypes = OperationsDocumentPolicy.DocumentTypes, documentDepartments = await CaseDocumentDepartments(db, id, ct) });
        });

        api.MapPost("/cases/{id:guid}/documents/v2", async (
            Guid id, RegisterRequest input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, IHttpClientFactory factory, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null || !await access.CanReadDocumentAsync(id, http.User, ct) ||
                !await CanUpload(input.OwnerStageId, http, access, db, ct)) return Results.Forbid();
            var comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
            if (comment is { Length: > 2000 })
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_COMMENT_TOO_LONG" });
            var type = OperationsDocumentPolicy.NormalizeType(input.DocumentTypeCode);
            if (type is null || input.StorageFileId == Guid.Empty || input.ExpectedVersion < 1 ||
                input.DocumentId.HasValue != input.ExpectedLatestVersionId.HasValue ||
                input.DocumentId == Guid.Empty || input.ExpectedLatestVersionId == Guid.Empty)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_INVALID" });
            var ownerDepartment = await db.CaseStages.AsNoTracking().Where(s => s.Id == input.OwnerStageId && s.CaseId == id)
                .Select(s => s.DepartmentCode).SingleOrDefaultAsync(ct);
            if (ownerDepartment is null) return Results.Forbid();
            var department = OperationsDocumentPolicy.NormalizeDepartment(input.DocumentDepartmentCode ?? ownerDepartment);
            if (department is null || !(await CaseDocumentDepartments(db, id, ct)).Contains(department, StringComparer.Ordinal))
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_DEPARTMENT_INVALID" });
            var metadata = await ReadStorageMetadata(input, http, factory, config, ct);
            if (metadata is null) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_STORAGE_UNVERIFIED" });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var key = "operations-document:" + input.StorageFileId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            if (!await CanUpload(input.OwnerStageId, http, access, db, ct)) return Results.Forbid();
            var previous = await db.DocumentVersions.AsNoTracking().Where(v => v.StorageFileId == input.StorageFileId)
                .Select(v => new { v.Id, v.DocumentId, v.Document.CaseId, v.Document.OwnerStageId,
                    v.Comment, v.Document.DocumentTypeCode, v.Document.AccessClass, Department = v.Document.DocumentDepartmentCode ?? v.Document.OwnerStage!.DepartmentCode }).SingleOrDefaultAsync(ct);
            if (previous is not null)
            {
                if (previous.CaseId != id || previous.OwnerStageId != input.OwnerStageId ||
                    previous.DocumentTypeCode != type || previous.Department != department || previous.AccessClass != OperationsDocumentPolicy.Operational || previous.Comment != comment ||
                    (input.DocumentId.HasValue && previous.DocumentId != input.DocumentId.Value))
                    return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_ALREADY_REGISTERED" });
                await tx.CommitAsync(ct);
                return Results.Ok(new { documentId = previous.DocumentId, versionId = previous.Id, duplicate = true });
            }
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is "COMPLETED" or "CANCELLED") return Results.Forbid();
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });
            OperationsDocument? doc = null;
            if (input.DocumentId is Guid documentId)
            {
                doc = await db.Documents.Include(x => x.Versions).SingleOrDefaultAsync(x => x.Id == documentId && x.CaseId == id &&
                    x.OwnerStageId == input.OwnerStageId && x.AccessClass == OperationsDocumentPolicy.Operational &&
                    x.DocumentTypeCode == type && (x.DocumentDepartmentCode ?? ownerDepartment) == department, ct);
                if (doc is null) return Results.NotFound();
                if (doc.Status == "REMOVED") return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_REMOVED" });
                if (doc.Versions.OrderByDescending(x => x.VersionNumber).FirstOrDefault()?.Id != input.ExpectedLatestVersionId)
                    return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" });
            }
            else if (type is "PRE_ALERT" or "DRAFT_PRE_ALERT" or "GENERATED_PRE_ALERT")
                doc = await db.Documents.Include(x => x.Versions).Where(x => x.CaseId == id &&
                    x.OwnerStageId == input.OwnerStageId && x.DocumentDepartmentCode == department &&
                    x.AccessClass == OperationsDocumentPolicy.Operational && x.DocumentTypeCode == type && x.Status != "REMOVED")
                    .OrderByDescending(x => x.CreatedAtUtc).FirstOrDefaultAsync(ct);
            if (doc is null)
            {
                doc = new OperationsDocument { CaseId = id, OwnerStageId = input.OwnerStageId,
                    AccessClass = OperationsDocumentPolicy.Operational, DocumentTypeCode = type, DocumentDepartmentCode = department };
                db.Documents.Add(doc);
            }
            else
            {
                doc.Version++;
                doc.Status = "PENDING_REVIEW";
            }
            var version = new OperationsDocumentVersion { DocumentId = doc.Id, StorageFileId = metadata.Id,
                VersionNumber = doc.Versions.Select(v => v.VersionNumber).DefaultIfEmpty(0).Max() + 1,
                FileName = metadata.FileName, MimeType = metadata.MimeType,
                Sha256 = metadata.Sha256, UploadedBy = actor.Value, Comment = comment };
            doc.Versions.Add(version);
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (department == "COORDINACION_ORIGEN" && OperationsOriginBookingPolicy.IsShippingOrder(type))
                await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor.Value, db, true, ct);
            OperationsAuditWriter.Case(db, id, input.OwnerStageId, actor.Value, "operations.document.registered", null,
                new { documentId = doc.Id, versionId = version.Id, documentTypeCode = type, documentDepartmentCode = department });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.registered.v1",
                JsonSerializer.Serialize(new { caseId = id, documentId = doc.Id, versionId = version.Id })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Created($"/api/operations/cases/{id}/documents/v2", new { documentId = doc.Id, versionId = version.Id, duplicate = false });
        });

        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/review", async (
            Guid id, Guid documentId, ReviewRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.review")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null ||
                !OperationsCaseAccess.HasScope(http.User, "operations.document.validate") ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var decision = input.Decision?.Trim().ToUpperInvariant();
            if (decision is not ("APPROVED" or "REJECTED" or "REMOVED") ||
                string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500 || input.ExpectedVersion < 1)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_REVIEW_INVALID" });

            if (decision == "REMOVED" && !OperationsCaseAccess.HasScope(http.User, "operations.document.manage")) return Results.Forbid();
            var visible = await Transversal(db, id).Where(d => d.Id == documentId)
                .Select(d => new { d.OwnerStageId, StageStatus = d.OwnerStage!.Status }).SingleOrDefaultAsync(ct);
            var documental = await access.CanWorkDocumentationAsync(id, http.User, ct);
            if (visible is null || !visible.OwnerStageId.HasValue || (!documental && (
                (decision == "REMOVED" ? visible.StageStatus is not ("READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED") : visible.StageStatus is not ("READY" or "IN_PROGRESS")) ||
                !await access.CanEditAssignedStageAsync(visible.OwnerStageId.Value, http.User, ct))))
                return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            if (!await access.CanWorkDocumentationAsync(id, http.User, ct) && !await access.CanEditAssignedStageAsync(visible.OwnerStageId.Value, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            if (!await db.CaseStages.AnyAsync(st => st.Id == visible.OwnerStageId && st.CaseId == id &&
                (documental ? st.Status != "SKIPPED" && st.Status != "CANCELLED" : (st.Status == "READY" || st.Status == "IN_PROGRESS" || decision == "REMOVED" && (st.Status == "PENDING_VALIDATION" || st.Status == "CHANGES_REQUIRED"))), ct)) return Results.Forbid();
            var doc = await db.Documents.Include(d => d.Versions).SingleOrDefaultAsync(d =>
                d.Id == documentId && d.CaseId == id && d.OwnerStageId == visible.OwnerStageId, ct);
            if (doc is null) return Results.NotFound();
            if (doc.Status == "REMOVED")
                return decision == "REMOVED" ? Results.Ok(new { documentId, doc.Status, doc.Version }) : Results.Conflict(new { code = "OPERATIONS_DOCUMENT_REMOVED" });
            if (doc.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT", currentVersion = doc.Version });
            var current = doc.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault();
            if (current is null) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_NO_VERSION" });
            // Preserve review decisions as audit evidence; no file or past version is removed.
            var before = new { doc.Status, current.ReviewStatus, doc.Version };
            doc.Status = decision;
            // Removal archives the whole logical document; keep original files and every review unchanged.
            if (decision != "REMOVED") current.ReviewStatus = decision;
            doc.Version++;
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, visible.OwnerStageId, actor.Value, decision == "REMOVED" ? "operations.document.removed" : "operations.document.reviewed", before,
                new { documentId, versionId = current.Id, decision, reason = input.Reason.Trim(), doc.Version });
            // Only IDs/versions in realtime; no names, bytes or review reasons.
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.reviewed.v1",
                JsonSerializer.Serialize(new { caseId = id, documentId, versionId = current.Id, version = doc.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" }); }
            return Results.Ok(new { documentId, doc.Status, doc.Version });
        });

        return app;
    }

    internal static async Task<StorageMetadata?> ReadStorageMetadata(RegisterRequest input, HttpContext http,
        IHttpClientFactory factory, IConfiguration config, CancellationToken ct)
    {
        if (!Uri.TryCreate(config["OperationsDocuments:StorageBaseUrl"], UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment) ||
            !AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer) ||
            !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(bearer.Parameter)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/') + "/"),
            $"api/v1/storage/operations-documents/{input.OwnerStageId:D}/files/{input.StorageFileId:D}/registration"));
        request.Headers.Authorization = bearer;
        try
        {
            using var response = await factory.CreateClient("operations-document-storage").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            var value = await response.Content.ReadFromJsonAsync<StorageMetadata>(cancellationToken: ct);
            return value is not null && value.Id == input.StorageFileId && value.SizeInBytes > 0 &&
                !string.IsNullOrWhiteSpace(value.FileName) && value.FileName.Length <= 255 &&
                OperationsDocumentPolicy.SupportsMime(value.MimeType) && value.Sha256 is { Length: 64 } &&
                value.Sha256.All(Uri.IsHexDigit) ? value : null;
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}
