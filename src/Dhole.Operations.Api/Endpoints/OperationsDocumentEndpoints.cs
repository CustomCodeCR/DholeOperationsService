using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Claims;
using Dhole.Operations.Api.Integrations;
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
    public sealed record RegisterRequest(Guid OwnerStageId, Guid StorageFileId, string DocumentTypeCode, long ExpectedVersion, string? DocumentDepartmentCode = null, string? Comment = null, Guid? DocumentId = null, Guid? ExpectedLatestVersionId = null, string? DocumentNumber = null, Guid? MasterDocumentId = null, string? Operation = null, Guid[]? AdditionalStorageFileIds = null);
    private sealed record RegisteredDocument(Guid DocumentId, Guid VersionId, int? VersionNumber, long CaseVersion, bool Duplicate);
    public sealed record ReviewRequest(long ExpectedVersion, string Decision, string Reason);
    public sealed record RemoveVersionRequest(long ExpectedVersion, string Reason);
    public sealed record LinkRequest(long ExpectedVersion, Guid LinkedCaseId);
    public sealed record CommentRequest(long ExpectedVersion, string Comment, Guid RequestId);
    internal sealed record StorageMetadata(Guid Id, string FileName, string MimeType, string? Sha256, long SizeInBytes, Guid? UploadedByUserId = null, DateTimeOffset? CreatedAtUtc = null, Guid? StorageArtifactVersionId = null, bool? ImmutableArtifact = null);

    internal static bool Enabled(IConfiguration config) =>
        bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) && enabled;

    internal static async Task<bool> CanUpload(Guid stageId, HttpContext http, OperationsCaseAccess access,
        OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(http.User, "operations.document.upload") ||
            !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create")) return false;
        var stage = await db.StageInstances.AsNoTracking().Where(s => s.Id == stageId)
            .Select(s => new { s.CaseId, s.DepartmentCode, s.Status, CaseStatus = s.Case.Status,
                Routing = s is OperationsRoutingExecutionStage }).SingleOrDefaultAsync(ct);
        if (stage?.Routing == true)
            return OperationsDocumentPolicy.SupportsOwner(stage.DepartmentCode) &&
                await access.CanEditAssignedStageAsync(stageId, http.User, ct);
        if (stage is not null && OperationsDocumentPolicy.SupportsOwner(stage.DepartmentCode) &&
            stage.Status != "SKIPPED" && stage.Status != "CANCELLED" &&
            await access.CanWorkDocumentationAsync(stage.CaseId, http.User, ct)) return true;
        return stage is not null && OperationsDocumentPolicy.CanRegister(stage.CaseId, stage.CaseId,
            stage.DepartmentCode, stage.Status, stage.CaseStatus, "HBL") &&
            await access.CanEditAssignedStageAsync(stageId, http.User, ct);
    }

    private static async Task<bool> CanModifyDocuments(Guid caseId, HttpContext http, OperationsCaseAccess access,
        OperationsDbContext db, CancellationToken ct)
    {
        if (await access.CanWorkDocumentationAsync(caseId, http.User, ct)) return true;
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId &&
            (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"))
            .Select(s => s.Id).ToArrayAsync(ct);
        foreach (var stage in stages)
            if (await access.CanEditAssignedStageAsync(stage, http.User, ct)) return true;
        return false;
    }

    private static string? ActorName(HttpContext http) =>
        (http.User.FindFirst("name")?.Value ?? http.User.FindFirst(ClaimTypes.Name)?.Value)?.Trim()
            is { Length: > 0 and <= 255 } value ? value : null;

    private static bool CanReview(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.review") &&
        OperationsCaseAccess.HasScope(http.User, "operations.document.validate");
    private static bool CanRemove(HttpContext http) => OperationsCaseAccess.HasScope(http.User, "operations.document.delete");

    // Filter is built from persisted document ownership, not a caller's department.
    internal static IQueryable<OperationsDocument> Transversal(OperationsDbContext db) =>
        OperationalDocuments(db).Where(d => !(d.OwnerStage is OperationsRoutingExecutionStage));

    private static IQueryable<OperationsDocument> OperationalDocuments(OperationsDbContext db) =>
        db.Documents.AsNoTracking().Where(d => d.OwnerStageId != null &&
            d.OwnerStage != null && d.OwnerStage.CaseId == d.CaseId && d.AccessClass == "OPERATIONAL" &&
            OperationsDocumentPolicy.DocumentTypes.Contains(d.DocumentTypeCode) &&
            (d.OwnerStage.DepartmentCode == "APERTURAS" || d.OwnerStage.DepartmentCode == "COORDINACION_ORIGEN" ||
             d.OwnerStage.DepartmentCode == "TRANSITO" || d.OwnerStage.DepartmentCode == "PANAMA" ||
             d.OwnerStage.DepartmentCode == "COSTA_RICA" || d.OwnerStage.DepartmentCode == "DOCUMENTACION" ||
             (d.OwnerStage.DepartmentCode.StartsWith("DESTINO_") && d.OwnerStage.DepartmentCode.Length == 10)));

    private static IQueryable<OperationsDocument> Transversal(OperationsDbContext db, Guid caseId) =>
        Transversal(db).Where(d => d.CaseId == caseId || db.DocumentCaseLinks.Any(l =>
            l.CaseId == caseId && l.DocumentId == d.Id && l.Case.CompanyId == d.Case.CompanyId));

    private static Guid? DocumentPlanStage(OperationsCaseStage stage) =>
        stage is OperationsRoutingExecutionStage routing
            ? routing.PlanStageId == Guid.Empty ? routing.Id : routing.PlanStageId
            : null;

    private static async Task<OperationsRoutingExecutionStage?> EffectiveDocumentStageAsync(
        OperationsDbContext db, OperationsRoutingExecutionStage stage, CancellationToken ct)
    {
        if (stage.Status != "SUPERSEDED") return stage;
        if (stage.PlanStageId == Guid.Empty) return null;
        return await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == stage.CaseId &&
            s.PlanStageId == stage.PlanStageId && s.DepartmentCode == stage.DepartmentCode && s.Status != "SUPERSEDED")
            .SingleOrDefaultAsync(ct);
    }

    private static async Task<IQueryable<OperationsDocument>> VisibleDocumentsAsync(OperationsDbContext db, Guid caseId,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var ownerIds = new List<Guid>();
        var stages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        foreach (var stage in stages.Where(s => s.Status != "SUPERSEDED"))
        {
            if (!await access.CanAccessRoutingStageAsync(stage, http.User, false, ct)) continue;
            ownerIds.Add(stage.Id);
            if (stage.PlanStageId != Guid.Empty)
                ownerIds.AddRange(stages.Where(s => s.Status == "SUPERSEDED" && s.PlanStageId == stage.PlanStageId &&
                    s.DepartmentCode == stage.DepartmentCode).Select(s => s.Id));
        }
        return OperationalDocuments(db).Where(d =>
            (d.OwnerStage is OperationsRoutingExecutionStage
                ? d.CaseId == caseId && d.OwnerStageId.HasValue && ownerIds.Contains(d.OwnerStageId.Value)
                : d.CaseId == caseId || db.DocumentCaseLinks.Any(l => l.CaseId == caseId &&
                    l.DocumentId == d.Id && l.Case.CompanyId == d.Case.CompanyId)));
    }

    private static async Task<bool> CanModifyDocumentAsync(OperationsDbContext db, Guid caseId, Guid? stageId,
        HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var routing = await db.RoutingExecutionStages.AsNoTracking().SingleOrDefaultAsync(s => s.Id == stageId && s.CaseId == caseId, ct);
        if (routing is not null)
            return await EffectiveDocumentStageAsync(db, routing, ct) is { } effective &&
                await access.CanAccessRoutingStageAsync(effective, http.User, true, ct);
        return await CanModifyDocuments(caseId, http, access, db, ct);
    }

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

    private sealed record DocumentHistory(Guid DocumentId, Guid? VersionId, Guid? ActorId, string Action,
        DateTimeOffset OccurredAtUtc, string? Reason, string? Decision, string? ActorName, string? Comment, Guid? RequestId, Guid? MergedFrom);

    private static DocumentHistory? ReadDocumentHistory(OperationsCaseAuditEntry entry)
    {
        try
        {
            if (entry.AfterJson is null) return null;
            using var parsed = JsonDocument.Parse(entry.AfterJson);
            var item = parsed.RootElement;
            if (!item.TryGetProperty("documentId", out var rawId) || !rawId.TryGetGuid(out var documentId)) return null;
            Guid? mergedFrom = null;
            if (entry.ActionCode == "operations.document.family.recovered" && entry.BeforeJson is not null &&
                item.TryGetProperty("action", out var recovery) && recovery.GetString() == "MERGE_VERSIONED")
            {
                using var before = JsonDocument.Parse(entry.BeforeJson);
                if (before.RootElement.TryGetProperty("documentId", out var original) && original.TryGetGuid(out var originalId))
                    mergedFrom = originalId;
            }
            return new(documentId,
                item.TryGetProperty("versionId", out var rawVersion) && rawVersion.TryGetGuid(out var versionId) ? versionId : null,
                entry.ActorUserId, entry.ActionCode, entry.OccurredAtUtc,
                item.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null,
                item.TryGetProperty("decision", out var decision) && decision.ValueKind == JsonValueKind.String ? decision.GetString() : null,
                item.TryGetProperty("actorName", out var actorName) && actorName.ValueKind == JsonValueKind.String ? actorName.GetString() : null,
                item.TryGetProperty("comment", out var comment) && comment.ValueKind == JsonValueKind.String ? comment.GetString() : null,
                item.TryGetProperty("requestId", out var requestId) && requestId.TryGetGuid(out var requestGuid) ? requestGuid : null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
    }

    private static Task<Guid[]> ActorDocumentTeamsAsync(OperationsDbContext db, Guid caseId, Guid actor, CancellationToken ct) =>
        db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor && m.Team.IsActive &&
            db.Cases.Any(c => c.Id == caseId && c.CompanyId == m.Team.CompanyId))
            .Select(m => m.TeamId).Distinct().ToArrayAsync(ct);

    internal static async Task<string?> CorrectInvoiceReferenceAsync(OperationsDbContext db, Guid caseId, Guid stageId,
        Guid actor, HttpContext http, string previous, string replacement, CancellationToken ct)
    {
        if (previous == replacement) return null;
        var visible = await Transversal(db, caseId).Where(d => d.DocumentTypeCode == "COMMERCIAL_INVOICE" &&
            d.Status != "REMOVED" && d.DocumentNumber == previous)
            .Select(d => new { d.Id, d.CaseId, Shared = db.DocumentCaseLinks.Any(l => l.DocumentId == d.Id) }).ToArrayAsync(ct);
        if (visible.Any(d => d.CaseId != caseId || d.Shared)) return "OPERATIONS_DOCUMENT_LINKED_NUMBER_IMMUTABLE";
        if (visible.Length > 0 && !OperationsCaseAccess.HasScope(http.User, "operations.document.manage") &&
            !OperationsCaseAccess.HasScope(http.User, "operations.document.upload")) return "OPERATIONS_DOCUMENT_NUMBER_FORBIDDEN";
        var ids = visible.Select(d => d.Id).ToArray();
        var idtra = await db.Cases.Where(c => c.Id == caseId).Select(c => c.Idtra).SingleAsync(ct);
        var teamId = await db.CaseStages.Where(s => s.Id == stageId && s.CaseId == caseId).Select(s => s.TeamId).SingleAsync(ct);
        var actorTeamIds = await ActorDocumentTeamsAsync(db, caseId, actor, ct);
        foreach (var doc in await db.Documents.Include(d => d.Versions).Where(d => ids.Contains(d.Id)).ToArrayAsync(ct))
        {
            var current = OperationsDocumentCatalog.CurrentVersion(doc);
            if (current is null) return "OPERATIONS_DOCUMENT_NO_VERSION";
            doc.DocumentNumber = replacement;
            doc.Version++;
            OperationsAuditWriter.Case(db, caseId, stageId, actor, "operations.document.reference.updated",
                new { documentNumber = previous }, new { documentId = doc.Id, versionId = current.Id, documentNumber = replacement, doc.Version,
                    actorName = ActorName(http), idtra, teamId, actorTeamIds, impersonatorId = http.User.FindFirst("impersonator_id")?.Value, correlationId = http.TraceIdentifier });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.reviewed.v1",
                JsonSerializer.Serialize(new { caseId, documentId = doc.Id, versionId = current.Id, version = doc.Version })));
        }
        OperationsAuditWriter.Case(db, caseId, stageId, actor, "operations.invoice.reference.corrected",
            new { number = previous }, new { number = replacement, reference = previous, documentIds = ids, idtra, teamId, actorTeamIds, actorName = ActorName(http), impersonatorId = http.User.FindFirst("impersonator_id")?.Value, correlationId = http.TraceIdentifier });
        return null;
    }

    internal static async Task<string?> SyncOperationalNumbersAsync(OperationsDbContext db, Guid caseId, Guid stageId,
        Guid actor, HttpContext http, IReadOnlyDictionary<string, JsonElement> patch, JsonObject before, JsonObject after, CancellationToken ct)
    {
        foreach (var field in new[] { "hblNumber", "mblNumber", "hawb", "mawb" })
        {
            if (!patch.ContainsKey(field)) continue;
            var oldNumber = before[field]?.ToString()?.Trim();
            var number = after[field]?.ToString()?.Trim();
            if (string.Equals(oldNumber, number, StringComparison.Ordinal)) continue;
            var types = OperationsDocumentCatalog.Entries.Where(e => OperationsDocumentCatalog.NumberField(e.Code) == field).Select(e => e.Code).ToArray();
            var visible = await Transversal(db, caseId).Where(d => types.Contains(d.DocumentTypeCode) &&
                    (d.Status == "APPROVED" || d.Status == "PENDING_REVIEW" || d.Status == "CHANGES_REQUIRED"))
                .Select(d => new { d.Id, d.CaseId, d.DocumentTypeCode, d.DocumentNumber, Shared = db.DocumentCaseLinks.Any(l => l.DocumentId == d.Id) }).ToArrayAsync(ct);
            if (visible.Length == 0) continue;
            if (string.IsNullOrWhiteSpace(number) || number.Length > 160) return "OPERATIONS_DOCUMENT_NUMBER_REQUIRED";
            if (visible.Any(d => (d.CaseId != caseId || d.Shared) && !string.Equals(d.DocumentNumber, number, StringComparison.OrdinalIgnoreCase)))
                return "OPERATIONS_DOCUMENT_LINKED_NUMBER_IMMUTABLE";
            var owned = visible.Where(d => d.CaseId == caseId && !d.Shared).ToArray();
            // Never infer which duplicate or conflicting external document supplied the actual number.
            if (owned.GroupBy(d => d.DocumentTypeCode).Any(g => g.Count() > 1) ||
                owned.Any(d => !string.IsNullOrWhiteSpace(d.DocumentNumber) && !string.Equals(d.DocumentNumber, oldNumber, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(d.DocumentNumber, number, StringComparison.OrdinalIgnoreCase)) ||
                owned.Length > 1 && owned.Any(d => string.IsNullOrWhiteSpace(d.DocumentNumber)))
                return "OPERATIONS_DOCUMENT_NUMBER_AMBIGUOUS";
            var changed = owned.Where(d => !string.Equals(d.DocumentNumber, number, StringComparison.Ordinal)).Select(d => d.Id).ToArray();
            if (changed.Length == 0) continue;
            if (!OperationsCaseAccess.HasScope(http.User, "operations.document.manage") && !OperationsCaseAccess.HasScope(http.User, "operations.document.upload"))
                return "OPERATIONS_DOCUMENT_NUMBER_FORBIDDEN";
            foreach (var doc in await db.Documents.Include(d => d.Versions).Where(d => changed.Contains(d.Id)).ToArrayAsync(ct))
            {
                var current = OperationsDocumentCatalog.CurrentVersion(doc);
                if (current is null) return "OPERATIONS_DOCUMENT_NO_VERSION";
                var previous = new { doc.DocumentNumber, doc.Status, doc.Version, current.ReviewStatus };
                doc.DocumentNumber = number; doc.Version++;
                doc.Status = "PENDING_REVIEW"; current.ReviewStatus = "PENDING";
                OperationsAuditWriter.Case(db, caseId, stageId, actor, "operations.document.reference.updated", previous,
                    new { documentId = doc.Id, versionId = current.Id, documentNumber = number, doc.Status, doc.Version,
                        field, actorName = ActorName(http) });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.reviewed.v1",
                    JsonSerializer.Serialize(new { caseId, documentId = doc.Id, versionId = current.Id, version = doc.Version })));
            }
        }
        return null;
    }

    private static Guid? OpeningSupportId(JsonNode? node)
    {
        if (node is not JsonObject entry) return null;
        return Guid.TryParse((entry["storageId"] ?? entry["id"])?.ToString(), out var id) && id != Guid.Empty ? id : null;
    }

    private static async Task<Guid[]> RemovableOpeningSupportAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        // Only case-owned persisted associations, never the merged commercial read model.
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        if (opening["supportDocuments"] is not JsonArray entries) return [];
        var snapshots = await db.AcceptedQuoteSnapshots.AsNoTracking().Where(x => x.CaseId == operation.Id)
            .Select(x => new { x.SnapshotJson, x.RecoveredDocumentStorageIds }).ToArrayAsync(ct);
        if (operation.SourceQuoteId.HasValue && snapshots.Length == 0) return [];
        var quoteIds = snapshots.SelectMany(s => OperationsQuoteDocumentReferences.Read(s.SnapshotJson)
            .Concat(s.RecoveredDocumentStorageIds ?? [])).ToHashSet();
        var registeredIds = (await db.Documents.AsNoTracking().Where(d => d.CaseId == operation.Id)
            .SelectMany(d => d.Versions).Select(v => v.StorageFileId).ToArrayAsync(ct)).ToHashSet();
        return entries.Select(OpeningSupportId).OfType<Guid>().Where(id => !quoteIds.Contains(id) && !registeredIds.Contains(id)).Distinct().ToArray();
    }

    private static async Task<IResult> RemoveOpeningSupportAsync(Guid id, Guid storageId, ReviewRequest input, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, Guid actor, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await OperationsStageChecklistGate.LockAsync(db, id, ct);
        if (!await CanModifyDocuments(id, http, access, db, ct)) return Results.Forbid();
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (operation is null || IsTerminalCase(operation.Status)) return Results.Forbid();
        if (!(await RemovableOpeningSupportAsync(db, operation, ct)).Contains(storageId)) return Results.Forbid();
        if (operation.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var entries = (JsonArray)opening["supportDocuments"]!;
        var removed = entries.Where(entry => OpeningSupportId(entry) == storageId).Select(entry => entry!.DeepClone()).ToArray();
        foreach (var entry in entries.Where(entry => OpeningSupportId(entry) == storageId).ToArray()) entries.Remove(entry);
        operation.OpeningDataJson = opening.ToJsonString();
        operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, id, null, actor, "operations.document.opening.removed", new { removed },
            new { documentId = storageId, operation.Idtra, reason = input.Reason.Trim(), actorName = ActorName(http), actorTeamIds = await ActorDocumentTeamsAsync(db, id, actor, ct),
                impersonatorId = http.User.FindFirst("impersonator_id")?.Value, correlationId = http.TraceIdentifier });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
        // Retain the original Storage file; removal only affects this audited association.
        return Results.Ok(new { documentId = storageId, operation.Version });
    }

    private static bool IsTerminalCase(string status) => status is "CANCELLED" or "COMPLETED" or "CLOSED";

    internal static async Task<Guid[]> NotifyLinkedCases(OperationsDbContext db, OperationsDocument document,
        string? numberField, Guid actor, CancellationToken ct)
    {
        var ids = await db.DocumentCaseLinks.AsNoTracking().Where(l => l.DocumentId == document.Id)
            .Select(l => l.CaseId).OrderBy(id => id).ToArrayAsync(ct);
        var activeIds = new List<Guid>();
        foreach (var id in ids)
        {
            // Serialize with cancellation/completion before deciding whether this linked case may be mutated.
            var locked = await db.Cases.FromSqlInterpolated($"SELECT * FROM operations.operations_cases WHERE id = {id} FOR UPDATE")
                .AsNoTracking().ToListAsync(ct);
            if (locked.Count == 0) continue;
            if (IsTerminalCase(locked[0].Status))
            {
                // The shared document projection still changes, but terminal case data, audit, and checklist are immutable.
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.master.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, documentId = document.Id, version = document.Version })));
                continue;
            }

            var linkedCase = await db.Cases.SingleAsync(c => c.Id == id, ct);
            if (numberField is not null && document.Status != "REMOVED" && document.DocumentNumber is not null)
            {
                var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(linkedCase.OpeningDataJson));
                opening[numberField] = document.DocumentNumber;
                linkedCase.OpeningDataJson = opening.ToJsonString();
            }
            linkedCase.Version++;
            linkedCase.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, linkedCase.Id, null, actor, "operations.document.master.updated", null,
                new { documentId = document.Id, document.Status, document.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = linkedCase.Id, version = linkedCase.Version })));
            activeIds.Add(id);
        }
        return activeIds.ToArray();
    }

    private static async Task ReconcileDocuments(OperationsDbContext db, Guid caseId, Guid[] linkedCases, CancellationToken ct,
        OperationsDocument? beforeRemoval = null)
    {
        await db.SaveChangesAsync(ct);
        await OperationsChecklistSynchronizer.ReconcileAsync(db, caseId, ct, removedDocument: beforeRemoval);
        foreach (var linked in linkedCases.Order())
            await OperationsChecklistSynchronizer.ReconcileAsync(db, linked, ct, removedDocument: beforeRemoval);
        await db.SaveChangesAsync(ct);
    }

    public static IEndpointRouteBuilder MapOperationsDocumentEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        HouseBillDocumentDraftEndpoints.Map(api);
        OperationsCargoDocumentEndpoints.Map(api);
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
            var storageOwner = await db.Set<OperationsCaseStage>().AsNoTracking().Where(s => s.Id == stageId)
                .Select(s => new { s.CaseId, s.Status }).SingleOrDefaultAsync(ct);
            if (storageOwner is null) return Results.StatusCode(403);
            var caseId = storageOwner.CaseId;
            var registered = await db.DocumentVersions.AsNoTracking().Where(v => v.StorageFileId == fileId &&
                (v.StorageOwnerStageId ?? v.Document.OwnerStageId) == stageId && v.Document.CaseId == caseId)
                .Select(v => new { v.DocumentId, v.Document.Status, v.RemovedAtUtc }).SingleOrDefaultAsync(ct);
            if (registered is not null)
            {
                if (registered.RemovedAtUtc != null || registered.Status == "REMOVED") return Results.StatusCode(403);
                var document = await OperationalDocuments(db).Where(d => d.Id == registered.DocumentId && d.CaseId == caseId)
                    .Select(d => new { d.OwnerStageId, Routing = d.OwnerStage is OperationsRoutingExecutionStage }).SingleOrDefaultAsync(ct);
                if (document is null) return Results.StatusCode(403);
                if (document.Routing)
                {
                    var owner = await db.RoutingExecutionStages.AsNoTracking().SingleAsync(s => s.Id == document.OwnerStageId, ct);
                    return await EffectiveDocumentStageAsync(db, owner, ct) is { } effective &&
                        await access.CanAccessRoutingStageAsync(effective, http.User, false, ct)
                        ? Results.NoContent() : Results.StatusCode(403);
                }
                if (await access.CanReadDocumentAsync(caseId, http.User, ct)) return Results.NoContent();
                var linkedCases = await db.DocumentCaseLinks.AsNoTracking().Where(l => l.DocumentId == registered.DocumentId &&
                    l.Case.CompanyId == l.Document.Case.CompanyId).Select(l => l.CaseId).ToArrayAsync(ct);
                foreach (var linkedCase in linkedCases)
                    if (await access.CanReadDocumentAsync(linkedCase, http.User, ct)) return Results.NoContent();
                return Results.StatusCode(403);
            }
            return storageOwner.Status != "SUPERSEDED" && await OperationsRegionalTaxEndpoints.CanReadReceipt(stageId,fileId,http,access,db,ct)
                ? Results.NoContent() : Results.StatusCode(403);
        });

        api.MapGet("/cases/{id:guid}/documents/v2", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, OperationsAssignedUserLabels labels, CancellationToken ct) =>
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
                var opening = operation.ModalityCode == "FCL"
                    ? OperationsCargoDetail.OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson, operation.ModalityCode).ToJsonString()
                    : operation.OpeningDataJson;
                var draft = await HouseBillOperationalProjection.ReadAsync(opening, operation.OriginCountryCode,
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
                if (saved is not null)
                    saved.PayloadJson = (await OperationsRelationalRead.HouseBillAsync(db,id,saved.Version,saved.PayloadJson,
                        OperationsRelationalRead.Enabled(config,"HouseBill"),ct)).Payload ?? saved.PayloadJson;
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
            var canModify = await CanModifyDocuments(id, http, access, db, ct);
            var includeRemoved = http.Request.Query["includeRemoved"] == "true";
            if (includeRemoved && !OperationsCaseAccess.HasScope(http.User, "operations.audit.read")) return Results.Forbid();
            var visible = await VisibleDocumentsAsync(db, id, http, access, ct);
            var documents = await visible.Where(d => includeRemoved || d.Status != "REMOVED")
                .Include(d => d.OwnerStage).Include(d => d.Versions).OrderBy(d => d.CreatedAtUtc).ToArrayAsync(ct);
            var registeredStorageIds = await visible.SelectMany(d => d.Versions).Select(v => v.StorageFileId).ToArrayAsync(ct);
            var documentIds = documents.Select(d => d.Id).ToHashSet();
            var documentsByVersion = documents.SelectMany(d => d.Versions.Select(v => (v.Id, Document: d.Id)))
                .ToDictionary(v => v.Id, v => v.Document);
            var sourceCases = documents.Select(d => d.CaseId).Distinct().ToArray();
            var auditRows = await db.CaseAuditEntries.AsNoTracking().Where(a => sourceCases.Contains(a.CaseId) &&
                (a.ActionCode == "operations.document.registered" || a.ActionCode == "operations.document.reviewed" ||
                 a.ActionCode == "operations.document.removed" || a.ActionCode == "operations.document.version.removed" ||
                 a.ActionCode == "operations.document.master.linked" || a.ActionCode == "operations.document.master.unlinked" ||
                 a.ActionCode == "operations.document.reference.updated" || a.ActionCode == "operations.document.comment.added" ||
                 a.ActionCode == "operations.document.family.recovered"))
                .OrderByDescending(a => a.OccurredAtUtc).ToArrayAsync(ct);
            var documentAudit = auditRows.Select(ReadDocumentHistory).OfType<DocumentHistory>().ToArray();
            var mergedDocuments = documentAudit.Where(h => h.MergedFrom.HasValue && h.MergedFrom != h.DocumentId)
                .GroupBy(h => h.MergedFrom!.Value).ToDictionary(g => g.Key, g => g.First().DocumentId);
            var history = documentAudit.Select(h =>
            {
                if (h.VersionId is Guid versionId && documentsByVersion.TryGetValue(versionId, out var documentId))
                    return h with { DocumentId = documentId };
                var mergedId = h.DocumentId;
                for (var hop = 0; hop < mergedDocuments.Count && mergedDocuments.TryGetValue(mergedId, out var target); hop++)
                    mergedId = target;
                return h with { DocumentId = mergedId };
            })
                .Where(a => documentIds.Contains(a.DocumentId)).ToArray();
            var historyByDoc = history.ToLookup(a => a.DocumentId);
            var historicUploaders = history.Where(a => a.Action == "operations.document.registered" && a.VersionId.HasValue && a.ActorId.HasValue && a.ActorId != Guid.Empty)
                .GroupBy(a => a.VersionId!.Value).Where(g => g.Select(a => a.ActorId).Distinct().Count() == 1)
                .ToDictionary(g => g.Key, g => g.First().ActorId!.Value);
            Guid? Uploader(OperationsDocumentVersion v) => v.UploadedBy != Guid.Empty ? v.UploadedBy : historicUploaders.TryGetValue(v.Id, out var fromAudit) ? fromAudit : null;
            var versions = documents.SelectMany(d => d.Versions).ToArray();
            var userNames = await labels.ReadDocumentActorsAsync(versions.Select(Uploader).OfType<Guid>()
                .Concat(history.Where(a => a.ActorName is null).Select(a => a.ActorId).OfType<Guid>()), ct, useEligibilityFallback: false);
            var historicNames = await labels.ReadHistoricalDocumentUsernamesAsync(
                versions.Where(v => Uploader(v) is null).Select(v => v.UploadedByName), http, ct);
            string? UploaderName(OperationsDocumentVersion v)
            {
                if (Uploader(v) is Guid actorId)
                    return userNames.GetValueOrDefault(actorId) ?? v.UploadedByName ?? actorId.ToString();
                var historical = v.UploadedByName?.Trim();
                return historical is { Length: > 0 } ? historicNames.GetValueOrDefault(historical) ?? historical : null;
            }
            var links = await db.DocumentCaseLinks.AsNoTracking().Where(l => documentIds.Contains(l.DocumentId) && l.Document.CaseId == id)
                .Select(l => new { l.DocumentId, l.CaseId }).ToArrayAsync(ct);
            var readableLinkedCases = new HashSet<Guid>();
            foreach (var linkedId in links.Select(l => l.CaseId).Distinct())
                if (await access.CanReadDocumentAsync(linkedId, http.User, ct)) readableLinkedCases.Add(linkedId);
            var routingOwners = new Dictionary<Guid, Guid>();
            var editableRoutingOwners = new HashSet<Guid>();
            foreach (var stage in documents.Select(d => d.OwnerStage).OfType<OperationsRoutingExecutionStage>().DistinctBy(s => s.Id))
                if (await EffectiveDocumentStageAsync(db, stage, ct) is { } effective)
                {
                    routingOwners.Add(stage.Id, effective.Id);
                    if (await access.CanAccessRoutingStageAsync(effective, http.User, true, ct))
                        editableRoutingOwners.Add(stage.Id);
                }
            var items = documents.Select(d =>
            {
                var current = OperationsDocumentCatalog.CurrentVersion(d);
                var versioned = OperationsDocumentCatalog.IsVersioned(d.DocumentTypeCode);
                var sourceWrite = d.CaseId == id && d.Status != "REMOVED" &&
                    (d.OwnerStage is OperationsRoutingExecutionStage stage ? editableRoutingOwners.Contains(stage.Id) : canModify);
                var canRemove = sourceWrite && CanRemove(http);
                return new { d.Id, d.DocumentTypeCode, d.OwnerStageId, sourceCaseId = d.CaseId,
                    departmentCode = d.DocumentDepartmentCode ?? d.OwnerStage!.DepartmentCode,
                    planStageId = DocumentPlanStage(d.OwnerStage!),
                    effectiveOwnerStageId = routingOwners.GetValueOrDefault(d.OwnerStageId!.Value, d.OwnerStageId.Value),
                    d.Status, d.Version, d.CreatedAtUtc, d.DocumentNumber, d.MasterDocumentId,
                    versioned, currentVersionId = current?.Id, nextVersionNumber = versioned ? OperationsDocumentCatalog.NextVersionNumber(d) : (int?)null, canRemove,
                    canReview = sourceWrite && CanReview(http),
                    canComment = sourceWrite && (OperationsCaseAccess.HasScope(http.User, "operations.document.manage") || OperationsCaseAccess.HasScope(http.User, "operations.document.upload")),
                    canReplace = versioned && sourceWrite && d.Status != "ANNULLED" &&
                        OperationsCaseAccess.HasScope(http.User, "operations.document.upload") && OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create"),
                    linkedCaseIds = links.Where(l => l.DocumentId == d.Id && readableLinkedCases.Contains(l.CaseId)).Select(l => l.CaseId).ToArray(),
                    history = historyByDoc[d.Id].Where(h => includeRemoved || h.Action is not ("operations.document.removed" or "operations.document.version.removed"))
                        .Select(h => new { h.VersionId, h.ActorId, h.Action, h.OccurredAtUtc, h.Reason, h.Decision, h.Comment,
                            actorName = h.ActorName ?? (h.ActorId.HasValue ? userNames.GetValueOrDefault(h.ActorId.Value) : null) }).ToArray(),
                    versions = d.Versions.Where(v => includeRemoved || (v.RemovedAtUtc == null && (versioned || v.ReviewStatus != "ANNULLED")))
                        .OrderByDescending(v => v.Id == current?.Id).ThenByDescending(v => v.VersionNumber)
                        .Select(v => new { v.Id, v.VersionNumber, v.StorageFileId, v.StorageArtifactVersionId, v.CargoSnapshotId, v.FileName, v.MimeType, v.SizeInBytes,
                            uploadedBy = Uploader(v), uploadedByName = UploaderName(v),
                            v.UploadedAtUtc, v.ReviewStatus, v.Comment, storageOwnerStageId = v.StorageOwnerStageId ?? d.OwnerStageId,
                            departmentCode = v.DepartmentCode ?? d.DocumentDepartmentCode, v.RemovedAtUtc, v.RemovedBy,
                            canRemove = canRemove && v.RemovedAtUtc == null }).ToArray() };
            }).ToArray();
            // Documentation is transversal for case-authorized users with explicit document-write scopes.
            // A selected tab never grants case access or changes a stage assignment.
            var uploadOwners = new List<(Guid StageId, string DepartmentCode, Guid? PlanStageId)>();
            if (OperationsCaseAccess.HasScope(http.User, "operations.document.upload") && OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create"))
            {
                var candidates = await db.StageInstances.AsNoTracking().Where(s => s.CaseId == id &&
                    (documental ? s.Status != "SKIPPED" && s.Status != "CANCELLED" : (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED")))
                    .ToArrayAsync(ct);
                foreach (var candidate in candidates)
                    if (await CanUpload(candidate.Id, http, access, db, ct))
                        uploadOwners.Add((candidate.Id, candidate.DepartmentCode, DocumentPlanStage(candidate)));
            }
            var documentCase = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == id, ct);
            var removableOpeningStorageIds = canModify && CanRemove(http) && !IsTerminalCase(documentCase.Status)
                ? await RemovableOpeningSupportAsync(db, documentCase, ct) : Array.Empty<Guid>();
            var invoiceData = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(documentCase.OpeningDataJson));
            var invoiceReferences = (invoiceData["invoiceReferences"] as JsonArray ?? new JsonArray())
                .Select(n => n?.ToString()).Append(invoiceData["invoiceReference"]?.ToString())
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal).ToArray();
            var documentDepartments = await CaseDocumentDepartments(db, id, ct);
            return Results.Ok(new { caseId = id, enabled = true, items,
                uploadOwners = uploadOwners.Select(o => new { o.StageId, o.DepartmentCode, o.PlanStageId }),
                registeredStorageIds, invoiceReferences, removableOpeningStorageIds, caseVersion = documentCase.Version,
                documentTypes = OperationsDocumentPolicy.DocumentTypes, documentCatalog = OperationsDocumentCatalog.Entries, documentDepartments });
        });

        api.MapPost("/cases/{id:guid}/documents/v2", RegisterDocumentsAsync);

        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/review", async (
            Guid id, Guid documentId, ReviewRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null || !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var decision = input.Decision?.Trim().ToUpperInvariant();
            if (decision is not ("APPROVED" or "REJECTED" or "REMOVED" or "CHANGES_REQUIRED" or "ANNULLED") ||
                string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500 || input.ExpectedVersion < 1)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_REVIEW_INVALID" });

            if (decision == "REMOVED" ? !CanRemove(http) : !CanReview(http)) return Results.Forbid();
            var visible = await (await VisibleDocumentsAsync(db, id, http, access, ct)).Where(d => d.Id == documentId && d.CaseId == id)
                .Select(d => new { d.OwnerStageId }).SingleOrDefaultAsync(ct);
            if (visible is null)
                return decision == "REMOVED"
                    ? await RemoveOpeningSupportAsync(id, documentId, input, http, access, db, actor.Value, ct)
                    : Results.Forbid();
            if (!await CanModifyDocumentAsync(db, id, visible.OwnerStageId, http, access, ct)) return Results.Forbid();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            if (!await CanModifyDocumentAsync(db, id, visible.OwnerStageId, http, access, ct)) return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            var doc = await db.Documents.Include(d => d.Versions).SingleOrDefaultAsync(d =>
                d.Id == documentId && d.CaseId == id && d.OwnerStageId == visible.OwnerStageId, ct);
            if (doc is null) return Results.NotFound();
            if (doc.Status == "REMOVED")
                return decision == "REMOVED" ? Results.Ok(new { documentId, doc.Status, doc.Version }) : Results.Conflict(new { code = "OPERATIONS_DOCUMENT_REMOVED" });
            if (doc.Status == "ANNULLED" && decision != "REMOVED")
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_ANNULLED" });
            if (doc.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT", currentVersion = doc.Version });
            var current = OperationsDocumentCatalog.CurrentVersion(doc);
            if (current is null && decision != "REMOVED") return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_NO_VERSION" });
            // Preserve review decisions as audit evidence; no file or past version is removed.
            var before = new { doc.Status, reviewStatus = current?.ReviewStatus, doc.Version };
            var beforeRemoval = decision == "REMOVED" ? (OperationsDocument)db.Entry(doc).OriginalValues.ToObject() : null;
            doc.Status = decision;
            // Logical removal preserves all binaries and review history. Storage checks active visibility for every read.
            if (decision != "REMOVED") current!.ReviewStatus = decision;
            else
            {
                var now = DateTimeOffset.UtcNow;
                foreach (var item in doc.Versions.Where(v => v.RemovedAtUtc == null)) { item.RemovedAtUtc = now; item.RemovedBy = actor.Value; }
                doc.CurrentVersionId = null;
            }
            doc.Version++;
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, visible.OwnerStageId, actor.Value, decision == "REMOVED" ? "operations.document.removed" : "operations.document.reviewed", before,
                new { documentId, versionId = current?.Id, decision, reason = input.Reason.Trim(), doc.Version, actorName = ActorName(http), operation.Idtra, doc.DocumentTypeCode, doc.DocumentNumber, fileName = current?.FileName, versionNumber = current?.VersionNumber, doc.DocumentDepartmentCode, actorTeamIds = await ActorDocumentTeamsAsync(db, id, actor.Value, ct), impersonatorId = http.User.FindFirst("impersonator_id")?.Value, correlationId = http.TraceIdentifier });
            // Only IDs/versions in realtime; no names, bytes or review reasons.
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1", JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.reviewed.v1",
                JsonSerializer.Serialize(new { caseId = id, documentId, versionId = current?.Id, version = doc.Version })));
            try
            {
                var linkedCases = await NotifyLinkedCases(db, doc, null, actor.Value, ct);
                await ReconcileDocuments(db, id, linkedCases, ct, beforeRemoval);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" }); }
            return Results.Ok(new { documentId, doc.Status, doc.Version });
        });

        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/versions/{versionId:guid}/remove", async (
            Guid id, Guid documentId, Guid versionId, RemoveVersionRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null || !CanRemove(http) ||
                !await access.CanReadDocumentAsync(id, http.User, ct))
                return Results.Forbid();
            if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Trim().Length > 500 || input.ExpectedVersion < 1)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_REVIEW_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            if (!await (await VisibleDocumentsAsync(db, id, http, access, ct)).AnyAsync(d => d.Id == documentId && d.CaseId == id, ct)) return Results.NotFound();
            var doc = await db.Documents.Include(d => d.Versions).SingleAsync(d => d.Id == documentId && d.CaseId == id, ct);
            if (!await CanModifyDocumentAsync(db, id, doc.OwnerStageId, http, access, ct)) return Results.Forbid();
            var target = doc.Versions.SingleOrDefault(v => v.Id == versionId);
            if (target is null) return Results.NotFound();
            if (target.RemovedAtUtc != null || doc.Status == "REMOVED")
                return Results.Ok(new { documentId, versionId, doc.Status, doc.Version, duplicate = true });
            if (input.ExpectedVersion != doc.Version) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT", currentVersion = doc.Version });
            var current = OperationsDocumentCatalog.CurrentVersion(doc);
            var before = new { doc.Status, doc.Version, currentVersionId = current?.Id };
            var beforeRemoval = (OperationsDocument)db.Entry(doc).OriginalValues.ToObject();
            OperationsDocumentCatalog.RemoveVersion(doc, target, actor.Value, DateTimeOffset.UtcNow);
            doc.Version++; operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, doc.OwnerStageId, actor.Value, "operations.document.version.removed", before,
                new { documentId, versionId, currentVersionId = doc.CurrentVersionId, doc.Status, doc.Version,
                    reason = input.Reason.Trim(), actorName = ActorName(http), operation.Idtra, doc.DocumentTypeCode, doc.DocumentNumber,
                    target.FileName, target.VersionNumber, doc.DocumentDepartmentCode, actorTeamIds = await ActorDocumentTeamsAsync(db, id, actor.Value, ct),
                    impersonatorId = http.User.FindFirst("impersonator_id")?.Value, correlationId = http.TraceIdentifier });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.reviewed.v1",
                JsonSerializer.Serialize(new { caseId = id, documentId, versionId, version = doc.Version })));
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                var linkedCases = await NotifyLinkedCases(db, doc, null, actor.Value, ct);
                if (beforeRemoval.Status != doc.Status)
                    await ReconcileDocuments(db, id, linkedCases, ct, beforeRemoval);
                else await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" }); }
            return Results.Ok(new { documentId, versionId, doc.Status, doc.Version, currentVersionId = doc.CurrentVersionId, duplicate = false });
        });

        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/comments", async (
            Guid id, Guid documentId, CommentRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!Enabled(config) || actor is null || !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view") ||
                !(OperationsCaseAccess.HasScope(http.User, "operations.document.manage") || OperationsCaseAccess.HasScope(http.User, "operations.document.upload")) ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var comment = input.Comment?.Trim();
            if (comment is not { Length: > 0 and <= 2000 } || input.ExpectedVersion < 1 || input.RequestId == Guid.Empty)
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_COMMENT_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            if (!await (await VisibleDocumentsAsync(db, id, http, access, ct)).AnyAsync(d => d.CaseId == id && d.Id == documentId && d.Status != "REMOVED", ct)) return Results.NotFound();
            var doc = await db.Documents.Include(d => d.Versions).SingleAsync(d => d.Id == documentId && d.CaseId == id, ct);
            if (await db.RoutingExecutionStages.AnyAsync(s => s.Id == doc.OwnerStageId, ct) &&
                !await CanModifyDocumentAsync(db, id, doc.OwnerStageId, http, access, ct)) return Results.Forbid();
            var audit = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == id && a.ActorUserId == actor.Value &&
                a.ActionCode == "operations.document.comment.added").ToArrayAsync(ct);
            var existing = audit.Select(ReadDocumentHistory).OfType<DocumentHistory>().FirstOrDefault(a => a.RequestId == input.RequestId);
            if (existing is not null)
                return existing.DocumentId == documentId && existing.Comment == comment
                    ? Results.Ok(new { documentId, doc.Version, duplicate = true }) : Results.Conflict(new { code = "OPERATIONS_DOCUMENT_COMMENT_CONFLICT" });
            if (doc.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT", currentVersion = doc.Version });
            var current = OperationsDocumentCatalog.CurrentVersion(doc);
            doc.Version++; operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, id, doc.OwnerStageId, actor.Value, "operations.document.comment.added", null,
                new { documentId, versionId = current?.Id, comment, requestId = input.RequestId, doc.Version, actorName = ActorName(http) });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try
            {
                await NotifyLinkedCases(db, doc, null, actor.Value, ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" }); }
            return Results.Ok(new { documentId, doc.Version, duplicate = false });
        });

        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/links", async (
            Guid id, Guid documentId, LinkRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
            await ChangeMasterLink(id, documentId, input, false, http, access, db, config, ct));
        api.MapPost("/cases/{id:guid}/documents/v2/{documentId:guid}/links/remove", async (
            Guid id, Guid documentId, LinkRequest input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, CancellationToken ct) =>
            await ChangeMasterLink(id, documentId, input, true, http, access, db, config, ct));

        return app;
    }

    private static async Task<IResult> RegisterDocumentsAsync(Guid id, RegisterRequest input, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, IHttpClientFactory factory, OperationsAssignedUserLabels labels, CancellationToken ct)
    {
        if (!Enabled(config) || !await access.CanReadDocumentAsync(id, http.User, ct) ||
            !await CanUpload(input.OwnerStageId, http, access, db, ct)) return Results.Forbid();
        Guid[] files = [input.StorageFileId, .. input.AdditionalStorageFileIds ?? []];
        if (files.Any(file => file == Guid.Empty) || files.Distinct().Count() != files.Length ||
            (files.Length > 1 && (input.Operation is not null)))
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_INVALID" });

        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null) return Results.Forbid();
        var actorName = (await labels.ReadDocumentActorsAsync([actor.Value], ct, useEligibilityFallback: false))
            .GetValueOrDefault(actor.Value) ?? ActorName(http);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Keep Storage idempotency and case mutations in the same lock order for single and multiple uploads.
        foreach (var file in files.Order())
        {
            var key = "operations-document:" + file.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        }
        await OperationsStageChecklistGate.LockAsync(db, id, ct);
        var receipts = new List<RegisteredDocument>();
        IResult result = Results.BadRequest();
        try
        {
            foreach (var file in files)
            {
                result = await RegisterDocumentAsync(id, input with { StorageFileId = file }, http, access, db, config, factory, actorName, ct);
                if (result is not IValueHttpResult { Value: RegisteredDocument receipt }) return result;
                receipts.Add(receipt);
            }
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
        if (files.Length == 1) return result;
        return receipts.All(r => r.Duplicate) ? Results.Ok(receipts) : Results.Created($"/api/operations/cases/{id}/documents/v2", receipts);
    }

    private static async Task<IResult> RegisterDocumentAsync(Guid id, RegisterRequest input, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, IHttpClientFactory factory, string? actorName, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create")) return Results.Forbid();
        var actor = OperationsCaseAccess.UserId(http.User);
        if (!Enabled(config) || actor is null || !await access.CanReadDocumentAsync(id, http.User, ct) ||
            !await CanUpload(input.OwnerStageId, http, access, db, ct)) return Results.Forbid();
        var comment = string.IsNullOrWhiteSpace(input.Comment) ? null : input.Comment.Trim();
        if (comment is { Length: > 2000 })
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_COMMENT_TOO_LONG" });
        var type = OperationsDocumentPolicy.NormalizeType(input.DocumentTypeCode);
        // On legacy requests MasterDocumentId links transport documents; on NEW_VERSION it identifies the family.
        var newFamily = input.Operation == "NEW_DOCUMENT";
        var explicitVersion = input.Operation == "NEW_VERSION";
        var targetId = explicitVersion ? input.MasterDocumentId : input.DocumentId;
        var linkedMasterId = explicitVersion ? null : input.MasterDocumentId;
        if (type is null || input.StorageFileId == Guid.Empty || input.ExpectedVersion < 1 ||
            input.Operation is not (null or "NEW_DOCUMENT" or "NEW_VERSION") ||
            input.DocumentId == Guid.Empty || targetId == Guid.Empty || input.ExpectedLatestVersionId == Guid.Empty ||
            newFamily && input.DocumentId.HasValue ||
            explicitVersion && (!targetId.HasValue || input.DocumentId.HasValue && input.DocumentId != targetId) ||
            targetId.HasValue != input.ExpectedLatestVersionId.HasValue)
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_INVALID" });
        var versioned = OperationsDocumentCatalog.IsVersioned(type);
        if (!versioned && targetId.HasValue) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_UNLIMITED" });
        if (type == "COMMERCIAL_INVOICE" && input.DocumentNumber is not null &&
            input.DocumentNumber.Trim().Length is 0 or > 160)
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_NUMBER_REQUIRED", field = "invoiceReference" });
        var owner = await db.StageInstances.AsNoTracking().Where(s => s.Id == input.OwnerStageId && s.CaseId == id)
            .SingleOrDefaultAsync(ct);
        if (owner is null) return Results.Forbid();
        var planStageId = DocumentPlanStage(owner);
        var requestedDepartment = input.DocumentDepartmentCode;
        if (requestedDepartment is null && targetId.HasValue)
            requestedDepartment = await db.Documents.AsNoTracking().Where(d => d.Id == targetId && d.CaseId == id &&
                d.AccessClass == OperationsDocumentPolicy.Operational && d.OwnerStage != null && d.OwnerStage.CaseId == id)
                .Select(d => d.DocumentDepartmentCode ?? d.OwnerStage!.DepartmentCode).SingleOrDefaultAsync(ct);
        var department = OperationsDocumentPolicy.NormalizeDepartment(requestedDepartment ?? owner.DepartmentCode);
        if (department is null || (planStageId.HasValue ? department != owner.DepartmentCode :
            !(await CaseDocumentDepartments(db, id, ct)).Contains(department, StringComparer.Ordinal)))
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_DEPARTMENT_INVALID" });
        var previous = await db.DocumentVersions.AsNoTracking().Where(v => v.StorageFileId == input.StorageFileId)
            .Select(v => new { v.Id, v.DocumentId, v.Document.CaseId, OwnerStageId = v.StorageOwnerStageId ?? v.Document.OwnerStageId,
                v.UploadedBy, v.Comment, v.VersionNumber, v.Document.DocumentTypeCode, v.Document.DocumentNumber,
                v.Document.MasterDocumentId, v.Document.AccessClass, Department = v.Document.DocumentDepartmentCode ?? v.Document.OwnerStage!.DepartmentCode,
                CaseVersion = v.Document.Case.Version }).SingleOrDefaultAsync(ct);
        if (previous is not null)
        {
            if (previous.UploadedBy != actor.Value || previous.CaseId != id || previous.OwnerStageId != input.OwnerStageId ||
                previous.DocumentTypeCode != type || previous.AccessClass != OperationsDocumentPolicy.Operational || previous.Comment != comment ||
                (type == "COMMERCIAL_INVOICE" && input.DocumentNumber is not null &&
                    !string.Equals(previous.DocumentNumber, input.DocumentNumber.Trim(), StringComparison.Ordinal)) ||
                previous.Department != department || (targetId.HasValue && previous.DocumentId != targetId.Value) ||
                (linkedMasterId.HasValue && previous.MasterDocumentId != linkedMasterId))
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_ALREADY_REGISTERED" });
            return Results.Ok(new RegisteredDocument(previous.DocumentId, previous.Id, versioned ? previous.VersionNumber : null, previous.CaseVersion, true));
        }
        var metadata = await ReadStorageMetadata(input, http, factory, config, ct);
        if (metadata is null || metadata.UploadedByUserId != actor.Value || metadata.CreatedAtUtc is null) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_STORAGE_UNVERIFIED" });

        if (type == "IMAGES" && !OperationsDocumentPolicy.SupportsImageMime(metadata.MimeType))
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_IMAGE_REQUIRED" });

        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (operation is null || IsTerminalCase(operation.Status) ||
            !await CanUpload(input.OwnerStageId, http, access, db, ct)) return Results.Forbid();
        var numberField = OperationsDocumentCatalog.NumberField(type);
        var documentNumber = string.IsNullOrWhiteSpace(input.DocumentNumber) ? null : input.DocumentNumber.Trim();
        if (numberField is not null && documentNumber is null && targetId is null)
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            documentNumber = opening[numberField]?.ToString()?.Trim();
        }

        OperationsDocument? doc = null;
        var retiredVersionNumber = 0;
        if (versioned)
        {
            var candidates = db.Documents.Include(x => x.OwnerStage).Include(x => x.Versions).Where(x =>
                x.CaseId == id && x.AccessClass == OperationsDocumentPolicy.Operational &&
                x.OwnerStage != null && x.OwnerStage.CaseId == id && x.DocumentTypeCode == type &&
                (x.DocumentDepartmentCode ?? x.OwnerStage.DepartmentCode) == department);
            if (planStageId.HasValue)
                candidates = candidates.Where(x => x.OwnerStageId == owner.Id ||
                    (x.OwnerStage is OperationsRoutingExecutionStage &&
                     ((OperationsRoutingExecutionStage)x.OwnerStage).PlanStageId == planStageId &&
                     x.OwnerStage.DepartmentCode == owner.DepartmentCode));
            else
                candidates = candidates.Where(x => x.OwnerStageId == owner.Id);

            if (targetId is Guid documentId)
            {
                doc = await db.Documents.Include(x => x.OwnerStage).Include(x => x.Versions).SingleOrDefaultAsync(x =>
                    x.Id == documentId && x.CaseId == id && x.AccessClass == OperationsDocumentPolicy.Operational &&
                    x.OwnerStage != null && x.OwnerStage.CaseId == id, ct);
                if (doc is null) return Results.NotFound(new { code = "OPERATIONS_DOCUMENT_NOT_FOUND" });
                if (!await CanModifyDocumentAsync(db, id, doc.OwnerStageId, http, access, ct)) return Results.Forbid();
                if (doc.DocumentTypeCode != type || (doc.DocumentDepartmentCode ?? doc.OwnerStage!.DepartmentCode) != department)
                    return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_MASTER_INVALID" });
                if (planStageId is Guid plan
                    ? DocumentPlanStage(doc.OwnerStage!) != plan || doc.OwnerStage!.DepartmentCode != owner.DepartmentCode
                    : doc.OwnerStageId != owner.Id) return Results.Forbid();
                if (doc.Status == "REMOVED") return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_REMOVED" });
                if (doc.Status == "ANNULLED") return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_ANNULLED" });
                if (!doc.Versions.Any(v => v.Id == input.ExpectedLatestVersionId && v.RemovedAtUtc == null) ||
                    explicitVersion && OperationsDocumentCatalog.CurrentVersion(doc)?.Id != input.ExpectedLatestVersionId)
                    return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" });
                if (documentNumber is not null && !string.Equals(documentNumber, doc.DocumentNumber, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_MASTER_INVALID" });
                documentNumber = doc.DocumentNumber;
            }

            if (doc is null)
            {
                var documentReference = documentNumber?.ToUpperInvariant();
                var matchingReference = candidates.Where(x =>
                    x.DocumentNumber == null ? documentReference == null : x.DocumentNumber.ToUpper() == documentReference);
                var family = matchingReference.Where(x => x.MasterDocumentId == linkedMasterId);
                var active = family.Where(x => x.Status != "REMOVED" && x.Status != "ANNULLED");
                doc = await active.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).FirstOrDefaultAsync(ct);
                if (doc is null && linkedMasterId is null && OperationsDocumentCatalog.IsChild(type))
                {
                    var related = matchingReference.Where(x => x.MasterDocumentId != null &&
                        x.Status != "REMOVED" && x.Status != "ANNULLED");
                    var masters = await related.Select(x => x.MasterDocumentId).Distinct().Take(2).ToArrayAsync(ct);
                    if (masters.Length > 1)
                        return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_CONTEXT_REQUIRED" });
                    if (masters.Length == 1)
                        doc = await related.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id).FirstAsync(ct);
                }
                if (doc is null)
                    retiredVersionNumber = await family.Where(x => x.Status == "REMOVED" || x.Status == "ANNULLED")
                        .SelectMany(x => x.Versions).MaxAsync(v => (int?)v.VersionNumber, ct) ?? 0;
            }
            if (!targetId.HasValue && doc is not null && !await CanModifyDocumentAsync(db, id, doc.OwnerStageId, http, access, ct))
                return Results.Forbid();
        }
        documentNumber ??= doc?.DocumentNumber;
        if (documentNumber is { Length: > 160 } || numberField is not null && string.IsNullOrWhiteSpace(documentNumber))
            return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_NUMBER_REQUIRED", field = numberField });
        if (numberField is not null)
        {
            var sameNumberTypes = OperationsDocumentCatalog.Entries.Where(e => OperationsDocumentCatalog.NumberField(e.Code) == numberField).Select(e => e.Code).ToArray();
            var existingDocumentId = doc?.Id ?? Guid.Empty;
            var existingNumbers = await Transversal(db, id).Where(d => d.Status != "REMOVED" && d.Status != "ANNULLED" &&
                d.Id != existingDocumentId && sameNumberTypes.Contains(d.DocumentTypeCode) && d.DocumentNumber != null)
                .Select(d => d.DocumentNumber).ToArrayAsync(ct);
            if (existingNumbers.Any(n => !string.Equals(n, documentNumber, StringComparison.OrdinalIgnoreCase)))
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_NUMBER_CONFLICT", field = numberField });
        }
        if (linkedMasterId is Guid masterId)
        {
            var category = OperationsDocumentCatalog.Find(type)?.Category;
            if (!OperationsDocumentCatalog.IsChild(type) || !await Transversal(db, id).AnyAsync(x => x.Id == masterId &&
                x.Status != "REMOVED" && x.DocumentNumber != null &&
                (category == "Transporte marítimo" && (x.DocumentTypeCode == "MBL" || x.DocumentTypeCode == "SEA_WAYBILL") ||
                 category == "Transporte aéreo" && (x.DocumentTypeCode == "MAWB" || x.DocumentTypeCode == "EXTERNAL_ORIGINAL_MAWB")), ct))
                return Results.BadRequest(new { code = "OPERATIONS_DOCUMENT_MASTER_INVALID" });
        }
        if (doc is null)
        {
            doc = new OperationsDocument { CaseId = id, OwnerStageId = input.OwnerStageId,
                AccessClass = OperationsDocumentPolicy.Operational, DocumentTypeCode = type, DocumentDepartmentCode = department,
                MasterDocumentId = linkedMasterId };
            db.Documents.Add(doc);
        }
        else
        {
            doc.Version++;
            doc.Status = "PENDING_REVIEW";
        }
        if (type == "COMMERCIAL_INVOICE" && doc.DocumentNumber is not null &&
            !string.Equals(doc.DocumentNumber, documentNumber, StringComparison.Ordinal))
            return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_INVOICE_NUMBER_IMMUTABLE" });
        if (doc.DocumentNumber is not null && doc.DocumentNumber != documentNumber &&
            await db.DocumentCaseLinks.AnyAsync(l => l.DocumentId == doc.Id, ct))
            return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_LINKED_NUMBER_IMMUTABLE" });
        doc.DocumentNumber = documentNumber;
        if (linkedMasterId.HasValue) doc.MasterDocumentId = linkedMasterId;
        if (numberField is not null)
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            opening[numberField] = documentNumber;
            operation.OpeningDataJson = opening.ToJsonString();
        }
        if (type == "COMMERCIAL_INVOICE" && documentNumber is not null)
        {
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            OperationsCargoMeasurements.AddInvoiceReference(opening, documentNumber!);
            operation.OpeningDataJson = opening.ToJsonString();
        }
        var nextVersionNumber = versioned ? Math.Max(OperationsDocumentCatalog.NextVersionNumber(doc), checked(retiredVersionNumber + 1)) : (int?)null;
        var version = new OperationsDocumentVersion { DocumentId = doc.Id, StorageFileId = metadata.Id,
            StorageOwnerStageId = input.OwnerStageId, DepartmentCode = owner.DepartmentCode, UploadedByName = actorName,
            VersionNumber = nextVersionNumber ?? 1, StorageArtifactVersionId = metadata.StorageArtifactVersionId,
            FileName = metadata.FileName, MimeType = metadata.MimeType, SizeInBytes = metadata.SizeInBytes,
            Sha256 = metadata.Sha256, UploadedBy = actor.Value, UploadedAtUtc = metadata.CreatedAtUtc!.Value, Comment = comment };
        doc.Versions.Add(version);
        db.DocumentVersions.Add(version);
        doc.CurrentVersionId = version.Id;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        if (OperationsOriginBookingPolicy.IsShippingOrder(type))
            await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor.Value, db, true, ct);
        OperationsAuditWriter.Case(db, id, input.OwnerStageId, actor.Value, "operations.document.registered", null,
            new { documentId = doc.Id, versionId = version.Id, documentTypeCode = type, documentDepartmentCode = department,
                documentNumber, masterDocumentId = doc.MasterDocumentId, uploadedByName = version.UploadedByName,
                versionNumber = nextVersionNumber, originalVersionNumber = version.VersionNumber });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.document.registered.v1",
            JsonSerializer.Serialize(new { caseId = id, documentId = doc.Id, versionId = version.Id })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
        var linkedCases = await NotifyLinkedCases(db, doc, numberField, actor.Value, ct);
        await ReconcileDocuments(db, id, linkedCases, ct);
        return Results.Created($"/api/operations/cases/{id}/documents/v2",
            new RegisteredDocument(doc.Id, version.Id, nextVersionNumber, operation.Version, false));
    }

    private static async Task<IResult> ChangeMasterLink(Guid sourceId, Guid documentId, LinkRequest input, bool remove,
        HttpContext http, OperationsCaseAccess access, OperationsDbContext db, IConfiguration config, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (!Enabled(config) || actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.document.manage") ||
            (remove ? !CanRemove(http) : !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create"))) return Results.Forbid();
        if (input.LinkedCaseId == Guid.Empty || input.LinkedCaseId == sourceId || input.ExpectedVersion < 1) return Results.BadRequest();
        if (!await access.CanReadDocumentAsync(sourceId, http.User, ct) || !await access.CanReadDocumentAsync(input.LinkedCaseId, http.User, ct))
            return Results.Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var caseId in new[] { sourceId, input.LinkedCaseId }.Order())
            await OperationsStageChecklistGate.LockAsync(db, caseId, ct);
        if (!await CanModifyDocuments(sourceId, http, access, db, ct) || !await CanModifyDocuments(input.LinkedCaseId, http, access, db, ct))
            return Results.Forbid();
        var cases = new List<OperationsCase>();
        foreach (var caseId in new[] { sourceId, input.LinkedCaseId }.Order())
            cases.AddRange(await db.Cases.FromSqlInterpolated($"SELECT * FROM operations.operations_cases WHERE id = {caseId} FOR UPDATE").ToListAsync(ct));
        var source = cases.SingleOrDefault(c => c.Id == sourceId);
        var linked = cases.SingleOrDefault(c => c.Id == input.LinkedCaseId);
        if (source is null || linked is null || source.CompanyId != linked.CompanyId ||
            IsTerminalCase(source.Status) || IsTerminalCase(linked.Status)) return Results.Forbid();
        if (!await Transversal(db, sourceId).AnyAsync(d => d.Id == documentId && d.CaseId == sourceId, ct)) return Results.NotFound();
        var doc = await db.Documents.SingleAsync(d => d.Id == documentId && d.CaseId == sourceId, ct);
        var numberField = OperationsDocumentCatalog.NumberField(doc.DocumentTypeCode);
        if (!OperationsDocumentCatalog.IsMaster(doc.DocumentTypeCode) || numberField is null || doc.Status == "REMOVED")
            return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_MASTER_INVALID" });
        var link = await db.DocumentCaseLinks.SingleOrDefaultAsync(l => l.DocumentId == documentId && l.CaseId == linked.Id, ct);
        if (remove == (link is null)) return Results.Ok(new { documentId, linkedCaseId = linked.Id, doc.Version, duplicate = true });
        if (doc.Version != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT", currentVersion = doc.Version });
        if (remove)
        {
            // Retain the child relationship until explicitly replaced; no silent detachment or history destruction.
            if (await db.Documents.AnyAsync(d => d.CaseId == linked.Id && d.MasterDocumentId == documentId && d.Status != "REMOVED", ct))
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_MASTER_HAS_CHILDREN" });
            db.DocumentCaseLinks.Remove(link!);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(doc.DocumentNumber)) return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_NUMBER_REQUIRED" });
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(linked.OpeningDataJson));
            var number = opening[numberField]?.ToString();
            if (!string.IsNullOrWhiteSpace(number) && !string.Equals(number, doc.DocumentNumber, StringComparison.OrdinalIgnoreCase))
                return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_MASTER_NUMBER_CONFLICT" });
            opening[numberField] = doc.DocumentNumber;
            linked.OpeningDataJson = opening.ToJsonString();
            db.DocumentCaseLinks.Add(new OperationsDocumentCaseLink { DocumentId = documentId, CaseId = linked.Id, LinkedBy = actor.Value });
        }
        doc.Version++;
        foreach (var operation in new[] { source, linked })
        {
            operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, operation.Id, null, actor.Value, remove ? "operations.document.master.unlinked" : "operations.document.master.linked", null,
                new { documentId, sourceCaseId = sourceId, linkedCaseId = linked.Id, doc.Version });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version })));
        }
        try { await ReconcileDocuments(db, sourceId, [linked.Id], ct); await tx.CommitAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_DOCUMENT_VERSION_CONFLICT" }); }
        return Results.Ok(new { documentId, linkedCaseId = linked.Id, doc.Version, duplicate = false });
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
                value.Sha256.All(Uri.IsHexDigit) &&
                (value.ImmutableArtifact is null || value.ImmutableArtifact == true && value.StorageArtifactVersionId is Guid artifactId && artifactId != Guid.Empty)
                ? value : null;
        }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}
