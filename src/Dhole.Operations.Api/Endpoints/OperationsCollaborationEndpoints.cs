using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCollaborationEndpoints
{
    public sealed record NoteInput(Guid RequestId, Guid TeamId, string Body, Guid? StageId = null);
    public sealed record StageNoteAccess(Guid StageId, Guid TeamId, string DepartmentCode, string TeamName, bool CanCreate);
    public sealed record NoteAttachmentInput(Guid StorageFileId);
    public sealed record InstructionInput(Guid RequestId, Guid[] TeamIds, string Body);
    public sealed record InstructionEdit(long ExpectedVersion, string Body);
    public sealed record FollowupInput(Guid RequestId, long ExpectedVersion, string Body, string Status);
    public sealed record TaskInput(Guid RequestId, Guid? StageId, string Title, string? Details, string? AutomaticTrigger = null, Guid? TeamId = null, Guid? AssignedUserId = null, DateTimeOffset? DueAtUtc = null, bool? IsBlocking = null);
    public sealed record TaskEdit(long ExpectedVersion, string Title, string? Details, string? AutomaticTrigger = null, Guid? AssignedUserId = null, DateTimeOffset? DueAtUtc = null, bool? IsBlocking = null);
    public sealed record CustomerStatusInput(long ExpectedVersion, string Body);
    public sealed record TrackingNumberInput(long ExpectedVersion, string? TrackingNumber);
    public sealed record TaskComplete(long ExpectedVersion, bool Completed, string? Evidence = null, string? EventDate = null);
    public sealed record TeamAccess(Guid Id, string Name, string DepartmentCode, bool CanNote, bool CanManage, bool CanFollow, Guid[] StageIds, bool CanCreateNote = false);
    public sealed record ChecklistPlan(string DepartmentCode, string State, OperationsChecklistPolicy.Rule[] Rules);

    private static bool CanManageInstructions(HttpContext http) =>
        OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-instruction") ||
        OperationsCaseAccess.HasGlobalCaseAccess(http.User);
    private static bool HasGlobalInstructionManagement(HttpContext http) =>
        OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User);
    private static bool Valid(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= max;
    private static void Changed(OperationsDbContext db, Guid caseId) =>
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1", JsonSerializer.Serialize(new { caseId })));
    public static async Task<TeamAccess[]> Permissions(Guid caseId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor is null || !await access.CanReadDocumentAsync(caseId, http.User, ct)) return [];
        var documentOnly = !await access.CanReadAsync(caseId, http.User, ct);
        var documental = await access.IsDocumentationMemberAsync(caseId, http.User, ct);
        var company = await db.Cases.Where(c => c.Id == caseId).Select(c => c.CompanyId).SingleAsync(ct);
        var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
        var memberships = await db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == company && (!documentOnly || m.Team.DepartmentCode == "DOCUMENTACION"))
            .Select(m => new { m.TeamId, m.RoleCode, m.Team.DepartmentCode, m.IsSupervisor }).ToArrayAsync(ct);
        var global = admin || OperationsCaseAccess.HasGlobalCaseAccess(http.User) || memberships.Any(m => m.RoleCode is OperationsTeamResponsibility.LogisticsManager or OperationsTeamResponsibility.OperationsHead);
        var origin = memberships.Any(m => m.RoleCode == OperationsTeamResponsibility.OriginSupervisor && m.DepartmentCode == "COORDINACION_ORIGEN");
        // Catalog ownership is independent of the stages created so far.
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == company && t.IsActive)
            .OrderBy(t => t.Name).ThenBy(t => t.Id)
            .Select(t => new { t.Id, t.Name, t.DepartmentCode,
                StageIds = db.StageInstances.Where(s => s.CaseId == caseId && s.TeamId == t.Id && s.Status != "SKIPPED").Select(s => s.Id).ToArray() }).ToArrayAsync(ct);
        var support = await db.CaseTeamAssociations.AsNoTracking()
            .Where(a => a.CaseId == caseId && a.ReleasedAtUtc == null && a.Team.IsActive && a.Team.CompanyId == company)
            .Select(a => new { a.TeamId, a.UserId }).ToArrayAsync(ct);
        var result = new List<TeamAccess>();
        foreach (var t in teams) {
            var readable = new List<Guid>();
            foreach (var stageId in t.StageIds)
                if (await access.CanReadStageInstanceAsync(caseId, stageId, http.User, ct)) readable.Add(stageId);
            var member = memberships.Any(m => m.TeamId == t.Id);
            var supervise = memberships.Any(m => m.TeamId == t.Id && m.IsSupervisor && m.RoleCode != OperationsTeamResponsibility.Operator);
            var associated = !documentOnly && member && support.Any(a => a.TeamId == t.Id);
            var assignedSupport = associated && support.Any(a => a.TeamId == t.Id && a.UserId == actor.Value);
            var manage = global || (origin && t.DepartmentCode == "COORDINACION_ORIGEN") || (associated && supervise);
            if (documentOnly && t.DepartmentCode != "DOCUMENTACION") continue;
            var canNote = !documentOnly && (manage || supervise);
            var canCreateNote = canNote || (assignedSupport && OperationalNoteDepartment(t.DepartmentCode));
            if (!documentOnly && !canCreateNote && member && OperationalNoteDepartment(t.DepartmentCode))
                foreach (var stageId in readable)
                    if (await access.CanEditAssignedStageAsync(stageId,http.User,ct)) { canCreateNote = true; break; }
            var entry = new TeamAccess(t.Id, t.Name, t.DepartmentCode, canNote, manage, global || member || manage || documental && t.DepartmentCode == "DOCUMENTACION", readable.ToArray(), canCreateNote);
            if (entry.CanNote || entry.CanManage || entry.CanFollow || entry.CanCreateNote) result.Add(entry);
        }
        return result.ToArray();
    }
    // No new privileges: the existing scopes and exact stage assignment both apply.
    public static async Task<StageNoteAccess[]> NoteStagesAsync(Guid caseId, HttpContext http, OperationsCaseAccess access,
        OperationsDbContext db, TeamAccess[] permissions, CancellationToken ct)
    {
        var stages = await db.StageInstances.AsNoTracking().Where(s => s.CaseId == caseId && s.TeamId != null && s.Status != "SKIPPED")
            .Select(s => new { s.Id, s.TeamId, s.DepartmentCode, s.Status }).ToArrayAsync(ct);
        var canRead = OperationsCaseAccess.HasScope(http.User, "operations.internal-note.read");
        var canCreate = OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-note");
        var createLegacyScope = OperationsCaseAccess.HasScope(http.User, "operations.internal-note.create");
        var writable = await Writable(db, caseId, ct);
        var authorized = new List<StageNoteAccess>();
        foreach (var stage in stages)
        {
            var team = permissions.SingleOrDefault(t => t.Id == stage.TeamId);
            if (team is null || !(canRead || team.CanNote || team.CanCreateNote) ||
                !await access.CanReadStageInstanceAsync(caseId, stage.Id, http.User, ct)) continue;
            var stageWritable = writable && OperationsStageChecklistPolicy.IsActive(stage.Status) &&
                (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct) ||
                 stage.DepartmentCode == "DOCUMENTACION" && await access.CanWorkDocumentationAsync(caseId, http.User, ct));
            authorized.Add(new(stage.Id, team.Id, stage.DepartmentCode, team.Name,
                canCreate && (createLegacyScope || team.CanCreateNote) && stageWritable));
        }
        return authorized.ToArray();
    }

    // The shared operational log does not grant access to legacy private Origin notes or attachments.
    private static bool OperationalNoteDepartment(string department) =>
        department is "APERTURAS" or "COORDINACION_ORIGEN" or "TRANSITO" or "DOCUMENTACION" or "FINANZAS" or "REGIONAL" or "PANAMA" or "COSTA_RICA" || department.StartsWith("DESTINO_", StringComparison.Ordinal);

    internal static async Task<bool> CanReadInternalLogAsync(Guid caseId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(http.User,"operations.internal-note.read") || !await access.CanReadAsync(caseId,http.User,ct)) return false;
        if (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) return true;
        var actor = OperationsCaseAccess.UserId(http.User);
        if (!actor.HasValue) return false;
        var company = await db.Cases.Where(c => c.Id == caseId).Select(c => c.CompanyId).SingleAsync(ct);
        var memberships = await db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == company)
            .Select(m => new { m.Team.DepartmentCode, m.RoleCode }).ToArrayAsync(ct);
        return memberships.Any(m => OperationalNoteDepartment(m.DepartmentCode) || m.RoleCode is OperationsTeamResponsibility.LogisticsManager or OperationsTeamResponsibility.OperationsHead);
    }

    private static TeamAccess? TaskTeam(OperationsCaseTask task, TeamAccess[] teams) =>
        task.OwnerTeamId is Guid teamId ? teams.SingleOrDefault(t => t.Id == teamId) :
        task.CaseStageId is Guid stage ? teams.SingleOrDefault(t => t.StageIds.Contains(stage)) : null;

    private static Guid? MatchingStage(OperationsCaseTask task, TeamAccess team) =>
        task.CaseStageId is Guid current && team.StageIds.Contains(current) ? current :
        team.StageIds.Length == 1 ? team.StageIds[0] : null;

    private static async Task<bool> CanCompleteOpeningTasksAsync(OperationsCaseStage stage, HttpContext http,
        OperationsCaseAccess access, CancellationToken ct) =>
        OperationsStageChecklistPolicy.IsActive(stage.Status) &&
        OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.complete-task") &&
        await access.CanReadStageInstanceAsync(stage.CaseId, stage.Id, http.User, ct) &&
        (await access.CanEditAssignedStageAsync(stage.Id, http.User, ct) ||
         await access.IsCaseLeadershipAsync(stage.CaseId, http.User, ct));

    internal static async Task<bool> CanManageCustomerNotificationAsync(Guid caseId, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
        => (await Permissions(caseId,http,access,db,ct)).Any(t => t.CanManage && t.StageIds.Length > 0) && await Writable(db,caseId,ct);
    private static async Task<bool> CanEditCustomerStatus(Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.edit-customer-status") || !await Writable(db,id,ct) || !await access.CanReadAsync(id,http.User,ct)) return false;
        var teams = await Permissions(id,http,access,db,ct);
        if (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) return await access.CanReadAsync(id,http.User,ct);
        var actor = OperationsCaseAccess.UserId(http.User);
        if (actor.HasValue && await db.Cases.AnyAsync(c=>c.Id == id && db.TeamMembers.Any(m=>m.UserId == actor.Value && m.Team.IsActive && m.Team.CompanyId == c.CompanyId && (m.RoleCode == OperationsTeamResponsibility.OperationsHead || m.RoleCode == OperationsTeamResponsibility.LogisticsManager)),ct) && await access.CanReadAsync(id,http.User,ct)) return true;
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.TeamId.HasValue).ToArrayAsync(ct);
        foreach (var stage in stages.Where(s=>OperationsStageChecklistPolicy.IsActive(s.Status)))
            if (teams.Any(t => t.Id == stage.TeamId && t.CanManage) || await access.CanEditAssignedStageAsync(stage.Id,http.User,ct)) return true;
        return false;
    }
    private static async Task<bool> CanEditTrackingNumber(Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!await Writable(db,id,ct) || !await access.CanReadAsync(id,http.User,ct)) return false;
        if (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) return true;
        if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.origin.edit-planning") ||
            !OperationsCaseAccess.HasScope(http.User, "operations.origin.update")) return false;
        // USA is an Origin team, not an independent workflow stage.
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id &&
            s.DepartmentCode == "COORDINACION_ORIGEN" && (s.Status == "READY" || s.Status == "IN_PROGRESS"))
            .Select(s => s.Id).ToArrayAsync(ct);
        foreach (var stage in stages)
            if (await access.CanEditAssignedStageAsync(stage,http.User,ct)) return true;
        return false;
    }

    private static async Task<bool> Writable(OperationsDbContext db, Guid id, CancellationToken ct) =>
        await db.Cases.AnyAsync(c => c.Id == id && c.Status != "CANCELLED" && c.Status != "COMPLETED", ct);
    private static Task Lock(OperationsDbContext db, Guid id, CancellationToken ct) =>
        OperationsChecklistSynchronizer.LockAsync(db, id, ct);
    // Storage delegates authorization back to the owner resource on every request.
    // A UUID alone never authorizes an attachment.
    internal static async Task<bool> CanAccessNoteAsync(Guid noteId, Guid? fileId, bool write, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        var note = await db.InternalNotes.AsNoTracking().Where(n => n.Id == noteId)
            .Select(n => new { n.CaseId, n.OwnerTeamId, n.CaseStageId }).SingleOrDefaultAsync(ct);
        if (note?.OwnerTeamId is not Guid teamId) return false;
        var permissions = await Permissions(note.CaseId,http,access,db,ct);
        var stages = await NoteStagesAsync(note.CaseId, http, access, db, permissions, ct);
        if (note.CaseStageId is Guid stageId)
        {
            if (!stages.Any(s => s.StageId == stageId && s.TeamId == teamId && (!write || s.CanCreate))) return false;
        }
        else if (!stages.Any(s => s.TeamId == teamId && (!write || s.CanCreate))) return false;
        if (write && !await Writable(db,note.CaseId,ct)) return false;
        return !fileId.HasValue || await db.NoteAttachments.AsNoTracking().AnyAsync(a => a.NoteId == noteId && a.StorageFileId == fileId.Value,ct);
    }
    public static IEndpointRouteBuilder MapOperationsCollaborationEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations/cases/{id:guid}/collaboration").RequireAuthorization();
        api.MapGet("", async (Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, OperationsAssignedUserLabels labels, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.view")) return Results.Forbid();
            if (!await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var documentOnly = !await access.CanReadAsync(id, http.User, ct);
            var permissions = await Permissions(id, http, access, db, ct);
            var followTeams = permissions.Where(t => t.CanFollow).Select(t => t.Id).ToArray();
            var manageStages = permissions.Where(t => t.CanManage).SelectMany(t => t.StageIds).ToArray();
            var followStages = new List<Guid>();
            foreach (var stageId in permissions.Where(t => t.CanFollow).SelectMany(t => t.StageIds).Distinct())
                if (await access.CanReadStageInstanceAsync(id, stageId, http.User, ct)) followStages.Add(stageId);
            var writable = await Writable(db, id, ct);
            var openingStages = new List<Guid>();
            var openingCompletionStages = new List<Guid>();
            if (!documentOnly)
            {
                var openings = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id &&
                    s.DepartmentCode == "APERTURAS" && s.Status != "SKIPPED" && s.Status != "CANCELLED").ToArrayAsync(ct);
                foreach (var opening in openings)
                {
                    if (!await access.CanReadStageInstanceAsync(id, opening.Id, http.User, ct)) continue;
                    openingStages.Add(opening.Id);
                    if (writable && await CanCompleteOpeningTasksAsync(opening, http, access, ct)) openingCompletionStages.Add(opening.Id);
                }
            }
            var adminDocumentStages = await access.CanWorkDocumentationAsync(id, http.User, ct)
                ? await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.DepartmentCode == "DOCUMENTACION" && s.Status != "SKIPPED" && s.Status != "CANCELLED").Select(s => s.Id).ToArrayAsync(ct)
                : Array.Empty<Guid>();
            var editableStages = new List<Guid>();
            var activeStages = await db.StageInstances.AsNoTracking().Where(s => s.CaseId == id &&
                (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"))
                .Select(s => s.Id).ToArrayAsync(ct);
            foreach (var stage in followStages.Intersect(activeStages))
                if (manageStages.Contains(stage) || await access.CanEditAssignedStageAsync(stage, http.User, ct)) editableStages.Add(stage);
            foreach (var stage in adminDocumentStages.Intersect(activeStages))
                if (!editableStages.Contains(stage)) editableStages.Add(stage);
            var legacy = await access.CanAccessLegacyOriginNotesAsync(id,http.User,ct);
            var stageNoteAccess = await NoteStagesAsync(id,http,access,db,permissions,ct);
            var noteStageIds = stageNoteAccess.Select(s => s.StageId).ToArray();
            var writableNoteStages = stageNoteAccess.Where(s => s.CanCreate).Select(s => s.StageId).ToArray();
            var writableNoteTeams = stageNoteAccess.Where(s => s.CanCreate).Select(s => s.TeamId).ToArray();
            var legacyTeams = stageNoteAccess.Select(s => s.TeamId).Distinct().ToArray();
            var leadership = await access.IsCaseLeadershipAsync(id,http.User,ct);
            var canReadInternalLog = stageNoteAccess.Length > 0 || legacy;
            // Stage-scoped notes never use a case-wide read grant. Ambiguous historical notes
            // keep their original owner and are returned only as unbound history, never reassigned.
            var notes = await db.InternalNotes.AsNoTracking().Where(n => n.CaseId == id &&
                    (n.CaseStageId.HasValue && noteStageIds.Contains(n.CaseStageId.Value) && n.OwnerTeamId.HasValue &&
                        (leadership || db.StageInstances.Any(s => s.Id == n.CaseStageId && s.CaseId == id && s.TeamId == n.OwnerTeamId)) ||
                     n.CaseStageId == null && n.OwnerTeamId.HasValue && legacyTeams.Contains(n.OwnerTeamId.Value) ||
                     legacy && n.OwnerTeamId == null && (n.CaseStageId == null || noteStageIds.Contains(n.CaseStageId.Value))))
                .OrderByDescending(n => n.CreatedAtUtc).ThenByDescending(n => n.Id).Select(n => new { n.Id, n.CaseStageId, n.OwnerTeamId, n.Body, n.CreatedBy, n.CreatedAtUtc,
                    OwnerTeamName = db.Teams.Where(t => t.Id == n.OwnerTeamId).Select(t => t.Name).FirstOrDefault(),
                    CanAccessAttachments = n.OwnerTeamId.HasValue && legacyTeams.Contains(n.OwnerTeamId.Value),
                    CanAttach = n.OwnerTeamId.HasValue && (n.CaseStageId.HasValue ? writableNoteStages.Contains(n.CaseStageId.Value) : writableNoteTeams.Contains(n.OwnerTeamId.Value)),
                    Attachments = n.Attachments.Where(a => n.OwnerTeamId.HasValue && legacyTeams.Contains(n.OwnerTeamId.Value)).OrderBy(a => a.UploadedAtUtc).Select(a => new { a.Id,a.StorageFileId,a.FileName,a.UploadedBy,a.UploadedAtUtc }).ToArray() }).ToArrayAsync(ct);
            var instructionManagers = permissions.Where(t => t.CanManage).Select(t => t.Id).ToArray();
            var canManageInstructions = CanManageInstructions(http);
            var globalInstructionManager = !documentOnly && HasGlobalInstructionManagement(http);
            var instructions = await db.SpecialInstructions.AsNoTracking().Where(n => n.CaseId == id && n.DeletedAtUtc == null && (!documentOnly || followTeams.Contains(n.TeamId)))
                .OrderByDescending(n => n.CreatedAtUtc).Select(n => new { n.Id, n.GroupId, n.TeamId, n.Body, n.Status, n.CreatedBy, n.CreatedAtUtc, n.Version, n.UpdatedBy, n.UpdatedAtUtc,
                    TeamName = n.Team.Name, CanManage = canManageInstructions && (globalInstructionManager || instructionManagers.Contains(n.TeamId)),
                    Followups = n.Followups.OrderBy(f => f.CreatedAtUtc).Select(f => new { f.Id, f.Body, f.Status, f.CreatedBy, f.CreatedAtUtc }).ToArray() }).ToArrayAsync(ct);
            var retired = OperationsChecklistPolicy.RetiredRuleCodes;
            var tasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == id && (t.RuleCode == null || !retired.Contains(t.RuleCode)) &&
                    (t.CaseStageId.HasValue && (adminDocumentStages.Contains(t.CaseStageId.Value) ||
                         openingStages.Contains(t.CaseStageId.Value) && (!t.OwnerTeamId.HasValue ||
                             db.CaseStages.Any(s => s.Id == t.CaseStageId && s.TeamId == t.OwnerTeamId))) ||
                     t.CaseStageId.HasValue && followStages.Contains(t.CaseStageId.Value) && (!t.OwnerTeamId.HasValue || followTeams.Contains(t.OwnerTeamId.Value)) ||
                     !t.CaseStageId.HasValue && t.OwnerTeamId.HasValue && followTeams.Contains(t.OwnerTeamId.Value)))
                .OrderBy(t => t.CreatedAtUtc).Select(t => new { t.Id, t.CaseStageId, t.OwnerTeamId, t.Title, t.Details, t.Status, t.CompletedAtUtc, t.CompletedBy, t.CompletionSource, t.AutomaticTrigger, t.RuleCode, t.Version, t.AssignedUserId, t.DueAtUtc, t.IsBlocking,
                    CanComplete = t.CaseStageId.HasValue && openingStages.Contains(t.CaseStageId.Value) ? (bool?)(
                        openingCompletionStages.Contains(t.CaseStageId.Value) && t.AutomaticTrigger == null &&
                        (t.Status == "PENDING" || t.Status == "IN_PROGRESS" || t.Status == "COMPLETED") &&
                        (t.OwnerTeamId == null || db.CaseStages.Any(s => s.Id == t.CaseStageId && s.TeamId == t.OwnerTeamId)))
                        : null }).ToArrayAsync(ct);
            // The checklist definition is visible independently of stage creation.
            // Only generic applicable rule titles are projected; the task query above remains
            // the sole source of persisted progress, assignees, audit data and task IDs.
            // Match the legacy tab read policy (summary/documentation are transversal;
            // administrator or an existing non-skipped department can inspect other tabs).
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id,ct);
            if (operation is null) return Results.NotFound();
            var openCase = operation.Status is not ("CANCELLED" or "COMPLETED");
            var departmentStages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && (!documentOnly || s.DepartmentCode == "DOCUMENTACION"))
                .Select(s => new { s.Id, s.DepartmentCode, s.Status, s.TeamId, s.TransitTrackingJson }).ToArrayAsync(ct);
            // Existing checklist rows may predate a policy correction. Project only facts recorded
            // by the same review endpoint, without changing data in a GET or fabricating a confirmation.
            var currentTransitReviews = departmentStages.Where(s => s.DepartmentCode == "TRANSITO" && OperationsStageChecklistPolicy.IsActive(s.Status))
                .Select(s => new { s.Id, s.TeamId, Review = TransitTracking.Read(s.TransitTrackingJson).OriginReview })
                .Where(s => OperationsTransitTrackingPolicy.ReviewIsCurrent(s.Review, operation)).ToDictionary(s => s.Id);
            TransitOriginReview? CurrentReview(Guid? stageId, Guid? teamId, string? code) =>
                code == "TRANSIT_2027_ORIGIN_REVIEW" && stageId.HasValue && currentTransitReviews.TryGetValue(stageId.Value, out var match) &&
                (teamId == null || teamId == match.TeamId) ? match.Review : null;
            tasks = tasks.Select(t => CurrentReview(t.CaseStageId, t.OwnerTeamId, t.RuleCode) is { } review
                ? t with { Status = "COMPLETED", CompletedAtUtc = review.ReviewedAt, CompletedBy = review.ReviewerId, CompletionSource = "AUTOMATIC" }
                : !OperationsChecklistPolicy.IsBlockingRule(t.RuleCode) ? t with { IsBlocking = false } : t).ToArray();
            var serviceEntities=await db.CaseServiceLines.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct);
            var services=serviceEntities.Select(s=>new OperationsChecklistPolicy.Service(s.ServiceCode,s.ServiceName)).ToArray();
            var itineraryLegs=await db.ItineraryLegs.AsNoTracking().Where(l=>l.CaseId==id && l.Status!="CANCELLED").OrderBy(l=>l.Sequence).ToArrayAsync(ct);
            var airFacts = new Dictionary<string, bool>(StringComparer.Ordinal);
            var airStages = departmentStages.Where(s => s.DepartmentCode == "COORDINACION_ORIGEN" && OperationsStageChecklistPolicy.IsActive(s.Status))
                .ToDictionary(s => s.Id, s => s.TeamId);
            if (openCase && airStages.Count > 0)
            {
                var opening = OperationsCargoDetail.OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson);
                if (OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening))
                {
                    OperationsAirChecklistPolicy.FillItineraryDates(opening, itineraryLegs);
                    foreach (var code in new[] { "ORIGIN_2027_AER_01", "ORIGIN_2027_FLIGHT", "ORIGIN_2027_CUTOFF" })
                        airFacts[code] = OperationsAirChecklistPolicy.CurrentFacts(code, opening, [], services);
                }
            }
            bool? CurrentAirFact(Guid? stageId, Guid? teamId, string? code) =>
                code is not null && stageId is Guid stage && airStages.TryGetValue(stage, out var owner) &&
                (teamId is null || teamId == owner) && airFacts.TryGetValue(code, out var complete) ? complete : null;
            tasks = tasks.Select(t => CurrentAirFact(t.CaseStageId, t.OwnerTeamId, t.RuleCode) switch
            {
                true when t.Status is "PENDING" or "IN_PROGRESS" => t with { Status = "COMPLETED", CompletionSource = "AUTOMATIC" },
                false when t.Status == "COMPLETED" && t.CompletionSource == "AUTOMATIC" => t with
                    { Status = "PENDING", CompletedAtUtc = null, CompletedBy = null, CompletionSource = null },
                _ => t
            }).ToArray();
            var transports = itineraryLegs.Select(l => l.TransportCode).ToArray();
            var originTeamNames = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == "COORDINACION_ORIGEN").ToDictionaryAsync(t => t.Id, t => t.Name, ct);
            string? OriginTeam(Guid? id) => id is Guid key && originTeamNames.TryGetValue(key, out var name) ? name : null;
            var plans = new List<ChecklistPlan>();
            foreach (var department in new[] { "APERTURAS", "COORDINACION_ORIGEN", "TRANSITO", "DOCUMENTACION" })
            {
                if (documentOnly && department != "DOCUMENTACION") continue;
                var stages = departmentStages.Where(s => s.DepartmentCode == department).ToArray();
                if (department is not ("APERTURAS" or "DOCUMENTACION") &&
                    !OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                    !stages.Any(s => s.Status != "SKIPPED")) continue;
                var stageIds = stages.Select(s => s.Id).ToHashSet();
                var teamIds = permissions.Where(t => t.DepartmentCode == department && t.CanFollow).Select(t => t.Id).ToHashSet();
                var existingCodes = tasks.Where(t => t.OwnerTeamId.HasValue
                        ? teamIds.Contains(t.OwnerTeamId.Value)
                        : t.CaseStageId.HasValue && stageIds.Contains(t.CaseStageId.Value))
                    .Select(t => t.RuleCode);
                var liveStages = stages.Where(s => s.Status is not ("COMPLETED" or "SKIPPED")).ToArray();
                var state = stages.Length > 0 && stages.All(s => s.Status == "SKIPPED") ? "NOT_APPLICABLE"
                    : !openCase || (stages.Length > 0 && liveStages.Length == 0) ? "HISTORICAL"
                    : stages.Length == 0 ? "PLANNED"
                    : department == "DOCUMENTACION" && liveStages.Any(s => adminDocumentStages.Contains(s.Id)) ? "REGISTERED_STAGE"
                    : !liveStages.Any(s => s.TeamId.HasValue) ? "WAITING_ASSIGNMENT"
                    : !liveStages.Any(s => followStages.Contains(s.Id)) ? "REFERENCE_ONLY"
                    : "REGISTERED_STAGE";
                var applicable = OperationsChecklistPolicy.Rules(department,operation.ModalityCode,
                    operation.DestinationCountryCode,operation.OpeningDataJson,services,operation.OriginCountryCode,OperationsPanamaHandoffPolicy.ChecklistTransports(department, itineraryLegs), OriginTeam(liveStages.FirstOrDefault()?.TeamId));
                var unregistered = OperationsChecklistPolicy.UnregisteredRules(openCase,
                    stages.Select(s => s.Status).ToArray(),existingCodes,applicable);
                if (department == "APERTURAS" && state == "REGISTERED_STAGE" &&
                    (unregistered.Length > 0 || applicable.Length == 0))
                    state = "INITIALIZATION_REQUIRED";
                plans.Add(new(department,state,unregistered));
            }
            // Case-level totals are available to case readers; protected task titles, IDs,
            // evidence and write permissions still use the original filtered response.
            var summaryStages = departmentStages.Select(s => new OperationsSummaryChecklist.Stage(s.Id,s.DepartmentCode,s.Status,s.TeamId)).ToArray();
            var stageDepartments = departmentStages.ToDictionary(s => s.Id,s => s.DepartmentCode);
            var teamDepartments = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId)
                .ToDictionaryAsync(t => t.Id,t => t.DepartmentCode,ct);
            var taskFacts = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == id && (t.RuleCode == null || !retired.Contains(t.RuleCode)) && (!documentOnly || db.CaseStages.Any(ds => ds.Id == t.CaseStageId && ds.DepartmentCode == "DOCUMENTACION")))
                .Select(t => new { t.Id,t.CaseStageId,t.OwnerTeamId,t.RuleCode,t.Status,t.CompletedAtUtc,t.CompletionSource }).ToArrayAsync(ct);
            var summaryTasks = taskFacts.Select(t => new OperationsSummaryChecklist.Task(t.Id,t.CaseStageId,t.OwnerTeamId,
                t.OwnerTeamId.HasValue && teamDepartments.TryGetValue(t.OwnerTeamId.Value,out var ownerDepartment) ? ownerDepartment :
                t.CaseStageId.HasValue && stageDepartments.TryGetValue(t.CaseStageId.Value,out var stageDepartment) ? stageDepartment : "OTROS",
                t.RuleCode, CurrentReview(t.CaseStageId,t.OwnerTeamId,t.RuleCode) is not null ? "COMPLETED" :
                    CurrentAirFact(t.CaseStageId,t.OwnerTeamId,t.RuleCode) switch
                    {
                        true when t.Status is "PENDING" or "IN_PROGRESS" => "COMPLETED",
                        false when t.Status == "COMPLETED" && t.CompletionSource == "AUTOMATIC" => "PENDING",
                        _ => t.Status
                    },
                CurrentReview(t.CaseStageId,t.OwnerTeamId,t.RuleCode)?.ReviewedAt ??
                    (CurrentAirFact(t.CaseStageId,t.OwnerTeamId,t.RuleCode) == false && t.CompletionSource == "AUTOMATIC" ? null : t.CompletedAtUtc))).ToArray();
            var finalCountry = OperationsOriginRouting.Country(operation.DestinationCountryCode,null);
            var finalDepartment = finalCountry is null ? null : OperationsItineraryPolicy.DestinationDepartment(finalCountry);
            var summaryPlans = new List<OperationsSummaryChecklist.Planned>();
            if (openCase)
            {
                var summaryDepartments = new[] { "APERTURAS", "COORDINACION_ORIGEN", "DOCUMENTACION", "TRANSITO" }
                    .Concat(departmentStages.Select(s => s.DepartmentCode)).Concat(finalDepartment is null ? Array.Empty<string>() : new[] { finalDepartment })
                    .Distinct(StringComparer.Ordinal);
                foreach (var department in summaryDepartments)
                {
                    if (documentOnly && department != "DOCUMENTACION") continue;
                    var existing = departmentStages.Where(s => s.DepartmentCode == department).ToArray();
                    var rules = OperationsChecklistPolicy.Rules(department,operation.ModalityCode,operation.DestinationCountryCode,
                        operation.OpeningDataJson,services,operation.OriginCountryCode,OperationsPanamaHandoffPolicy.ChecklistTransports(department, itineraryLegs));
                    if (existing.Length == 0)
                        summaryPlans.AddRange(rules.Select(rule => new OperationsSummaryChecklist.Planned(null,department,rule.Code,rule.Title)));
                    else
                        foreach (var stage in existing.Where(s => s.Status is not ("COMPLETED" or "SKIPPED")))
                            summaryPlans.AddRange(OperationsChecklistPolicy.Rules(department, operation.ModalityCode, operation.DestinationCountryCode, operation.OpeningDataJson, services, operation.OriginCountryCode, OperationsPanamaHandoffPolicy.ChecklistTransports(department, itineraryLegs), OriginTeam(stage.TeamId)).Select(rule => new OperationsSummaryChecklist.Planned(stage.Id,department,rule.Code,rule.Title)));
                }
            }
            if(openCase && !documentOnly)
            {
                var fullStages=await db.CaseStages.AsNoTracking().Where(s=>s.CaseId==id).ToArrayAsync(ct);
                // Legacy cases may not yet have a persisted destination stage. Project only
                // rule definitions for the final country, using the same policy as recovery.
                // This is a read-only projection: no task or stage IDs leave this summary.
                if (OperationsDestinationPlanning.FinalDepartment(operation) is { } plannedDepartment &&
                    !fullStages.Any(s => s.DepartmentCode == plannedDepartment))
                {
                    var preview = new OperationsCaseStage { CaseId = id, DepartmentCode = plannedDepartment, Status = "WAITING_ARRIVAL" };
                    summaryPlans.AddRange(OperationsDestinationCommonPolicy.StageChecks(operation,preview,itineraryLegs,serviceEntities,fullStages,[],[],DateTimeOffset.UtcNow)
                        .Select(check=>new OperationsSummaryChecklist.Planned(null,plannedDepartment,check.Code,check.Code+" · "+check.Title)));
                }
                foreach(var stage in fullStages.Where(s=>s.Status is not ("COMPLETED" or "SKIPPED") && OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode)!=null))
                    summaryPlans.AddRange(OperationsDestinationCommonPolicy.StageChecks(operation,stage,itineraryLegs,serviceEntities,fullStages,[],[],DateTimeOffset.UtcNow)
                        .Select(check=>new OperationsSummaryChecklist.Planned(stage.Id,stage.DepartmentCode,check.Code,check.Code+" · "+check.Title)));
            }
            // A port call alone is not a destination operation. Only a validated final/transfer
            // leg (and actual registered stages) establishes territorial applicability.
            var routeDepartments = itineraryLegs.Where(l => l.DestinationStageId.HasValue &&
                    l.DestinationKind is "FINAL" or "ENTRY_TRANSFER")
                .Select(l => OperationsItineraryPolicy.DestinationDepartment(l.ToCountryCode)).Distinct().ToArray();
            var itineraryConfigured = finalCountry is not null && itineraryLegs.Any(l => l.DestinationKind == "FINAL" &&
                l.DestinationStageId.HasValue && l.ToCountryCode == finalCountry);
            var teamChecklistPlans = OperationsSummaryChecklist.TeamPlans(summaryStages,summaryTasks,summaryPlans,followTeams);
            var checklistSummary = OperationsSummaryChecklist.Build(summaryStages,summaryTasks,summaryPlans,finalDepartment,itineraryConfigured,openCase,followTeams,routeDepartments);
            // Expose department mapping only for already authorized task IDs. This keeps
            // summary grouping aligned with the server even when stages have been reassigned.
            var visibleTaskIds = tasks.Select(t => t.Id).ToHashSet();
            var checklistTaskDepartments = summaryTasks.Where(t => visibleTaskIds.Contains(t.Id))
                .ToDictionary(t => t.Id,t => OperationsSummaryChecklist.Group(t.Department));
            var activeChecklistStages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && (followStages.Contains(s.Id) || openingStages.Contains(s.Id))).ToArrayAsync(ct);
            var openingReviewStageId = activeChecklistStages
                .SingleOrDefault(s => OperationsStageChecklistGate.IsOpeningReviewStage(operation, s))?.Id;
            var stageChecklistGates = new List<object>();
            foreach (var stage in activeChecklistStages.Where(s => OperationsStageChecklistPolicy.IsActive(s.Status)))
            {
                var transitionRule = stage.DepartmentCode == "TRANSITO" ? "TRANSIT_2027_DESTINATION_HANDOVER" : null;
                var pending = stage.Id == openingReviewStageId
                    ? await OperationsStageChecklistGate.OpeningPendingAsync(db, operation, stage, ct)
                    : await OperationsStageChecklistGate.PendingAsync(db, operation, stage, transitionRule, ct);
                stageChecklistGates.Add(new { stageId = stage.Id, pendingCount = pending.Length, pendingCodes = pending, canAdvance = pending.Length == 0 });
            }
            var customerStatusHistory = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == id && !documentOnly && a.ActionCode == "operations.customer-status.updated").OrderByDescending(a => a.OccurredAtUtc).Select(a => new { a.Id, a.ActorUserId, a.OccurredAtUtc, a.AfterJson }).ToArrayAsync(ct);
            var taskMembers = await db.TeamMembers.AsNoTracking().Where(m => followTeams.Contains(m.TeamId) && m.Team.IsActive && m.IsAvailable).Select(m => new { m.TeamId, m.UserId }).Distinct().ToArrayAsync(ct);
            var customerStatusCanEdit = await CanEditCustomerStatus(id,http,access,db,ct);
            var trackingCanEdit = await CanEditTrackingNumber(id,http,access,db,ct);
            var people = await labels.ReadAsync(notes.Select(n => n.CreatedBy).Concat(notes.SelectMany(n => n.Attachments.Select(a => a.UploadedBy))).Concat(instructions.Select(n => n.CreatedBy))
                .Concat(instructions.Where(n => n.UpdatedBy.HasValue).Select(n => n.UpdatedBy!.Value)).Concat(instructions.SelectMany(n => n.Followups.Select(f => f.CreatedBy))).Concat(tasks.Where(t => t.CompletedBy.HasValue).Select(t => t.CompletedBy!.Value)).Concat(tasks.Where(t=>t.AssignedUserId.HasValue).Select(t=>t.AssignedUserId!.Value)).Concat(taskMembers.Select(m=>m.UserId)).Concat(customerStatusHistory.Where(a=>a.ActorUserId.HasValue).Select(a=>a.ActorUserId!.Value)), ct);
            return Results.Ok(new { caseId = id, canManageInstructions, canReadInternalLog, stageNoteAccess, trackingNumber = documentOnly ? null : new { value = operation.TrackingNumber, version = operation.TrackingNumberVersion, canEdit = trackingCanEdit }, customerStatus = new { body = documentOnly ? "" : operation.CustomerStatusNotes, version = documentOnly ? 0 : operation.CustomerStatusVersion, canEdit = customerStatusCanEdit, history = customerStatusHistory }, taskMembers, teams = permissions, editableStages, openingStages, notes, instructions, tasks, checklistPlans = plans, checklistSummary, checklistTaskDepartments, teamChecklistPlans, stageChecklistGates, openingReviewStageId, people, attachmentsEnabled = bool.TryParse(config["OperationsDocuments:Enabled"],out var enabled) && enabled, writable });
        });
        api.MapPut("/tracking-number", async (Guid id, TrackingNumberInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User,"dhole.operations.collaboration.view")) return Results.Forbid();
            if (input.TrackingNumber?.Any(char.IsControl) == true) return Results.BadRequest(new { code = "OPERATIONS_TRACKING_NUMBER_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            if (!await CanEditTrackingNumber(id,http,access,db,ct)) return Results.Forbid();
            var operation = await db.Cases.SingleAsync(c => c.Id == id,ct);
            var value = string.IsNullOrWhiteSpace(input.TrackingNumber) ? null : input.TrackingNumber;
            if (operation.TrackingNumber == value) return Results.Ok(new { value, version = operation.TrackingNumberVersion });
            if (operation.TrackingNumberVersion != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_TRACKING_NUMBER_CONFLICT" });
            var before = new { tracking = operation.TrackingNumber, version = operation.TrackingNumberVersion };
            operation.TrackingNumber = value;
            operation.TrackingNumberVersion++;
            // Keep the existing REST opening-data projection and checklist facts compatible.
            // The case column is authoritative; legacy writes are synchronized in the origin endpoint.
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            opening["tracking"] = value;
            operation.OpeningDataJson = opening.ToJsonString();
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            var originStageId = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN")
                .Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
            OperationsAuditWriter.Case(db,id,originStageId,actor.Value,"operations.tracking-number.updated",before,
                new { tracking = value, version = operation.TrackingNumberVersion });
            Changed(db,id);
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_TRACKING_NUMBER_CONFLICT" }); }
            return Results.Ok(new { value, version = operation.TrackingNumberVersion });
        });
        api.MapPut("/customer-status", async (Guid id, CustomerStatusInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.Body is null) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            if (!await CanEditCustomerStatus(id,http,access,db,ct)) return Results.Forbid();
            var operation = await db.Cases.SingleAsync(c=>c.Id == id,ct);
            if (operation.CustomerStatusNotes == input.Body) return Results.Ok(new { version = operation.CustomerStatusVersion });
            if (operation.CustomerStatusVersion != input.ExpectedVersion) return Results.Conflict(new { code = "OPERATIONS_CUSTOMER_STATUS_CONFLICT" });
            // The versioned PUT is the only status write. The audit entry supplies the
            // aggregate last-update clock; both audit and realtime invalidation commit together.
            var before = new { body = operation.CustomerStatusNotes, version = operation.CustomerStatusVersion };
            operation.CustomerStatusNotes = input.Body; operation.CustomerStatusVersion++;
            OperationsAuditWriter.Case(db,id,null,actor.Value,"operations.customer-status.updated",before,new { body = operation.CustomerStatusNotes, version = operation.CustomerStatusVersion });
            Changed(db,id); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { version = operation.CustomerStatusVersion });
        });
        api.MapPost("/notes", async (Guid id, NoteInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-note")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Valid(input.Body,10000) || input.RequestId == Guid.Empty) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var stages = (await NoteStagesAsync(id,http,access,db,teams,ct))
                .Where(s => s.TeamId == input.TeamId && s.CanCreate && (!input.StageId.HasValue || s.StageId == input.StageId)).ToArray();
            if (stages.Length == 0) return Results.Forbid();
            if (stages.Length != 1) return Results.Conflict(new { code = "OPERATIONS_NOTE_STAGE_REQUIRED" });
            var stage = stages[0];
            var old = await db.InternalNotes.AsNoTracking().SingleOrDefaultAsync(n => n.Id == input.RequestId,ct);
            if (old is not null) return old.CaseId == id && old.CaseStageId == stage.StageId && old.OwnerTeamId == stage.TeamId && old.CreatedBy == actor && old.Body == input.Body.Trim() ? Results.Ok(new { old.Id }) : Results.Conflict();
            if (await db.StageInstances.AsNoTracking().AnyAsync(s => s.Id == input.RequestId,ct)) return Results.Conflict();
            var note = new OperationsInternalNote { Id = input.RequestId, CaseId = id, CaseStageId = stage.StageId, OwnerTeamId = stage.TeamId, CreatedBy = actor.Value, Body = input.Body.Trim() };
            db.InternalNotes.Add(note);
            OperationsAuditWriter.Case(db,id,stage.StageId,actor.Value,"operations.internal-note.created",null,new { note.Id, note.OwnerTeamId });
            Changed(db,id);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { note.Id });
        });
        api.MapPost("/notes/{noteId:guid}/attachments", async (Guid id, Guid noteId, NoteAttachmentInput input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration config, IHttpClientFactory factory, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-attachment")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.StorageFileId == Guid.Empty ||
                !bool.TryParse(config["OperationsDocuments:Enabled"],out var enabled) || !enabled) return Results.Forbid();
            if (!await db.InternalNotes.AnyAsync(n => n.Id == noteId && n.CaseId == id,ct) ||
                !await CanAccessNoteAsync(noteId,null,true,http,access,db,ct)) return Results.Forbid();
            var metadata = await OperationsDocumentEndpoints.ReadStorageMetadata(
                new OperationsDocumentEndpoints.RegisterRequest(noteId,input.StorageFileId,"PRIVATE_NOTE",1),http,factory,config,ct);
            if (metadata is null) return Results.Conflict(new { code = "OPERATIONS_NOTE_ATTACHMENT_UNVERIFIED" });
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            if (!await CanAccessNoteAsync(noteId,null,true,http,access,db,ct)) return Results.Forbid();
            var existing = await db.NoteAttachments.AsNoTracking().SingleOrDefaultAsync(a => a.StorageFileId == input.StorageFileId,ct);
            if (existing is not null) return existing.NoteId == noteId ? Results.Ok(new { existing.Id }) : Results.Conflict();
            if (await db.DocumentVersions.AsNoTracking().AnyAsync(v => v.StorageFileId == input.StorageFileId,ct)) return Results.Conflict();
            if (await db.NoteAttachments.CountAsync(a => a.NoteId == noteId,ct) >= 50) return Results.Conflict(new { code = "OPERATIONS_NOTE_ATTACHMENT_LIMIT" });
            var attachment = new OperationsNoteAttachment { NoteId = noteId, StorageFileId = metadata.Id, FileName = metadata.FileName, UploadedBy = actor.Value };
            db.NoteAttachments.Add(attachment); Changed(db,id);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.Ok(new { attachment.Id });
        });
        api.MapPost("/instructions", async (Guid id, InstructionInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!CanManageInstructions(http)) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.RequestId == Guid.Empty || !Valid(input.Body,10000) || input.TeamIds is null || input.TeamIds.Length is < 1 or > 30) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var ids = input.TeamIds.Distinct().ToArray();
            if (!teams.Any(t => t.CanManage) || ids.Any(team => !teams.Any(t => t.Id == team && t.CanManage)) || !await Writable(db,id,ct)) return Results.Forbid();
            var old = await db.SpecialInstructions.AsNoTracking().Where(n => n.GroupId == input.RequestId).ToArrayAsync(ct);
            if (old.Length > 0) return old.All(n => n.CaseId == id && n.CreatedBy == actor && n.Body == input.Body.Trim() && n.DeletedAtUtc == null) && old.Select(n => n.TeamId).ToHashSet().SetEquals(ids) ? Results.Ok(new { groupId = input.RequestId }) : Results.Conflict();
            foreach (var team in ids) db.SpecialInstructions.Add(new OperationsSpecialInstruction { GroupId = input.RequestId, CaseId = id, TeamId = team, Body = input.Body.Trim(), CreatedBy = actor.Value });
            Changed(db,id); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { groupId = input.RequestId });
        });
        api.MapPut("/instructions/{instructionId:guid}", async (Guid id, Guid instructionId, InstructionEdit input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!CanManageInstructions(http)) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Valid(input.Body,10000)) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var instruction = await db.SpecialInstructions.SingleOrDefaultAsync(n => n.Id == instructionId && n.CaseId == id && n.DeletedAtUtc == null,ct);
            if (instruction is null || (!teams.Any(t => t.Id == instruction.TeamId && t.CanManage) && !(HasGlobalInstructionManagement(http) && await access.CanReadAsync(id,http.User,ct))) || !await Writable(db,id,ct)) return Results.Forbid();
            if (instruction.Version != input.ExpectedVersion) return Results.Conflict();
            var before = new { instruction.Id, instruction.Body, instruction.Version };
            instruction.Body = input.Body.Trim(); instruction.UpdatedBy = actor.Value; instruction.UpdatedAtUtc = DateTimeOffset.UtcNow; instruction.Version++;
            OperationsAuditWriter.Case(db,id,null,actor.Value,"operations.instruction.updated",before,new { instruction.Id,instruction.Body,instruction.Version });
            Changed(db,id); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { instruction.Version });
        });
        api.MapDelete("/instructions/{instructionId:guid}/{expectedVersion:long}", async (Guid id, Guid instructionId, long expectedVersion, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!CanManageInstructions(http)) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var instruction = await db.SpecialInstructions.SingleOrDefaultAsync(n => n.Id == instructionId && n.CaseId == id && n.DeletedAtUtc == null,ct);
            if (actor is null || instruction is null || (!teams.Any(t => t.Id == instruction.TeamId && t.CanManage) && !(HasGlobalInstructionManagement(http) && await access.CanReadAsync(id,http.User,ct))) || !await Writable(db,id,ct)) return Results.Forbid();
            if (instruction.Version != expectedVersion) return Results.Conflict();
            instruction.DeletedAtUtc = DateTimeOffset.UtcNow; instruction.UpdatedAtUtc = instruction.DeletedAtUtc; instruction.UpdatedBy = actor.Value; instruction.Version++;
            OperationsAuditWriter.Case(db,id,null,actor.Value,"operations.instruction.deleted",null,new { instruction.Id,instruction.Version });
            Changed(db,id); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { instruction.Version });
        });
        api.MapPost("/instructions/{instructionId:guid}/followups", async (Guid id, Guid instructionId, FollowupInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-followup")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.RequestId == Guid.Empty || !Valid(input.Body,10000) || input.Status is not ("PENDING" or "IN_PROGRESS" or "COMPLETED")) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var instruction = await db.SpecialInstructions.SingleOrDefaultAsync(n => n.Id == instructionId && n.CaseId == id,ct);
            if (instruction is null || instruction.DeletedAtUtc != null || !teams.Any(t => t.Id == instruction.TeamId && t.CanFollow) || !await Writable(db,id,ct)) return Results.Forbid();
            var old = await db.InstructionFollowups.AsNoTracking().SingleOrDefaultAsync(f => f.Id == input.RequestId,ct);
            if (old is not null) return old.InstructionId == instructionId && old.CreatedBy == actor && old.Body == input.Body.Trim() && old.Status == input.Status ? Results.Ok(new { instruction.Version }) : Results.Conflict();
            if (instruction.Version != input.ExpectedVersion) return Results.Conflict();
            instruction.Status = input.Status; instruction.UpdatedBy = actor.Value; instruction.UpdatedAtUtc = DateTimeOffset.UtcNow; instruction.Version++;
            db.InstructionFollowups.Add(new OperationsInstructionFollowup { Id = input.RequestId, InstructionId = instructionId, Body = input.Body.Trim(), Status = input.Status, CreatedBy = actor.Value });
            Changed(db,id); await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
            return Results.Ok(new { instruction.Version });
        });
        api.MapPost("/tasks", async (Guid id, TaskInput input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.create-task")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || input.RequestId == Guid.Empty || !Valid(input.Title,200) || input.Details?.Length > 10000 || !OperationsChecklistPolicy.SupportsTrigger(input.AutomaticTrigger)) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var manual = input.IsBlocking.HasValue;
            var team = input.TeamId is Guid requestedTeam
                ? teams.SingleOrDefault(t => t.Id == requestedTeam && (t.CanManage || manual && t.CanFollow))
                : teams.SingleOrDefault(t => (t.CanManage || manual && t.CanFollow) && input.StageId.HasValue && t.StageIds.Contains(input.StageId.Value));
            if (team is null || !await Writable(db,id,ct)) return Results.Forbid();
            if (input.StageId.HasValue && !team.StageIds.Contains(input.StageId.Value)) return Results.BadRequest();
            if (manual && (input.StageId is not Guid actualStage || input.AssignedUserId is not Guid responsible || input.AutomaticTrigger != null ||
                !await db.StageInstances.AnyAsync(s=>s.Id == actualStage && s.CaseId == id && s.TeamId == team.Id && (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"),ct) ||
                !await db.TeamMembers.AnyAsync(m=>m.TeamId == team.Id && m.UserId == responsible && m.IsAvailable,ct))) return Results.BadRequest();
            if (manual && !team.CanManage && !await access.CanEditAssignedStageAsync(input.StageId!.Value,http.User,ct)) return Results.Forbid();
            if (input.AutomaticTrigger != null && team.DepartmentCode != "COORDINACION_ORIGEN") return Results.BadRequest();
            var old = await db.CaseTasks.AsNoTracking().SingleOrDefaultAsync(t => t.Id == input.RequestId,ct);
            if (old is not null) return old.CaseId == id &&
                (manual ? old.CaseStageId == input.StageId && old.AssignedUserId == input.AssignedUserId && old.DueAtUtc == input.DueAtUtc && old.IsBlocking == input.IsBlocking : input.TeamId.HasValue ? old.OwnerTeamId == team.Id : old.CaseStageId == input.StageId) &&
                old.CreatedBy == actor && old.Title == input.Title.Trim() && old.Details == input.Details?.Trim() && old.AutomaticTrigger == input.AutomaticTrigger ? Results.Ok(new { old.Id }) : Results.Conflict();
            Guid? stage = input.StageId ?? (team.StageIds.Length == 1 ? team.StageIds[0] : (Guid?)null);
            var task = new OperationsCaseTask { Id = input.RequestId, CaseId = id, CaseStageId = stage,
                OwnerTeamId = !manual && input.TeamId.HasValue ? team.Id : null, AssignedUserId = manual ? input.AssignedUserId : null, DueAtUtc = manual ? input.DueAtUtc : null, IsBlocking = input.IsBlocking ?? true, Title = input.Title.Trim(), Details = input.Details?.Trim(), AutomaticTrigger = input.AutomaticTrigger, CreatedBy = actor.Value };
            db.CaseTasks.Add(task); OperationsAuditWriter.Case(db,id,stage,actor.Value,"operations.checklist.created",null,new { task.Id, task.OwnerTeamId, task.Title, task.Details, task.AssignedUserId, task.DueAtUtc, task.IsBlocking }); Changed(db,id);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.Ok(new { task.Id });
        });
        api.MapPut("/tasks/{taskId:guid}", async (Guid id, Guid taskId, TaskEdit input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.edit-task")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !Valid(input.Title,200) || input.Details?.Length > 10000 || !OperationsChecklistPolicy.SupportsTrigger(input.AutomaticTrigger)) return Results.BadRequest();
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var task = await db.CaseTasks.SingleOrDefaultAsync(t => t.CaseId == id && t.Id == taskId,ct);
            if (task is not null && OperationsChecklistPolicy.IsRetiredRule(task.RuleCode)) return Results.NotFound();
            if (task is null || TaskTeam(task,teams) is not { CanFollow: true } team || !await Writable(db,id,ct)) return Results.Forbid();
            var stage = MatchingStage(task,team);
            if (!team.CanManage && (!input.IsBlocking.HasValue || stage is null || !await access.CanEditAssignedStageAsync(stage.Value,http.User,ct))) return Results.Forbid();
            if (task.Version != input.ExpectedVersion || task.Status != "PENDING") return Results.Conflict();
            var before = new { task.Title, task.Details, task.AssignedUserId, task.DueAtUtc, task.IsBlocking };
            if (input.IsBlocking.HasValue)
            {
                if (task.RuleCode != null || task.CaseStageId is not Guid actualStage || actualStage != stage || input.AutomaticTrigger != null || input.AssignedUserId is not Guid responsible ||
                    !await db.StageInstances.AnyAsync(s=>s.Id == actualStage && s.CaseId == id && s.TeamId == team.Id && (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"),ct) ||
                    !await db.TeamMembers.AnyAsync(m=>m.TeamId == team.Id && m.UserId == responsible && m.IsAvailable,ct)) return Results.BadRequest();
                task.AssignedUserId = input.AssignedUserId; task.DueAtUtc = input.DueAtUtc; task.IsBlocking = input.IsBlocking.Value;
            }
            if (input.AutomaticTrigger != null && team.DepartmentCode != "COORDINACION_ORIGEN") return Results.BadRequest();
            task.Title = input.Title.Trim(); task.Details = input.Details?.Trim();
            if (task.AutomaticTrigger != input.AutomaticTrigger) task.LastAutomaticEventId = null;
            task.AutomaticTrigger = input.AutomaticTrigger; task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++;
            OperationsAuditWriter.Case(db,id,stage,actor.Value,"operations.checklist.updated",before,new { task.Id,task.Version,task.Title,task.Details,task.AssignedUserId,task.DueAtUtc,task.IsBlocking }); Changed(db,id);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.Ok(new { task.Version });
        });
        api.MapDelete("/tasks/{taskId:guid}/{expectedVersion:long}", async (Guid id, Guid taskId, long expectedVersion, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.delete-task")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var teams = await Permissions(id,http,access,db,ct);
            var task = await db.CaseTasks.SingleOrDefaultAsync(t => t.CaseId == id && t.Id == taskId,ct);
            if (task is not null && OperationsChecklistPolicy.IsRetiredRule(task.RuleCode)) return Results.NotFound();
            if (actor is null || task is null || TaskTeam(task,teams) is not { CanFollow: true } team || !await Writable(db,id,ct)) return Results.Forbid();
            var stage = MatchingStage(task,team);
            if (!team.CanManage && (stage is null || !await access.CanEditAssignedStageAsync(stage.Value,http.User,ct))) return Results.Forbid();
            if (task.Version != expectedVersion || task.Status != "PENDING") return Results.Conflict();
            if (task.RuleCode != null) return Results.Conflict(new { code = "OPERATIONS_REQUIRED_CHECKLIST_TASK" });
            if (task.AssignedUserId.HasValue && (stage is null || !await db.StageInstances.AnyAsync(s=>s.Id == stage.Value && s.CaseId == id && s.TeamId == team.Id && (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"),ct))) return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_STAGE_NOT_ACTIVE" });
            task.Status = "CANCELLED"; task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++;
            OperationsAuditWriter.Case(db,id,stage,actor.Value,"operations.checklist.cancelled",null,new { task.Id,task.Version }); Changed(db,id);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); return Results.Ok(new { task.Version });
        });
        api.MapPost("/tasks/{taskId:guid}/completion", async (Guid id, Guid taskId, TaskComplete input, HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.collaboration.complete-task")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(http.User);
            await using var tx = await db.Database.BeginTransactionAsync(ct); await Lock(db,id,ct);
            var task = await db.CaseTasks.SingleOrDefaultAsync(t => t.CaseId == id && t.Id == taskId,ct);
            if (task is not null && OperationsChecklistPolicy.IsRetiredRule(task.RuleCode)) return Results.NotFound();
            if (actor is null || task is null || !await Writable(db,id,ct)) return Results.Forbid();
            Guid? stage;
            var openingStage = task.CaseStageId is Guid taskStageId
                ? await db.CaseStages.AsNoTracking().SingleOrDefaultAsync(s => s.Id == taskStageId &&
                    s.CaseId == id && s.DepartmentCode == "APERTURAS", ct)
                : null;
            if (openingStage is not null)
            {
                if (task.OwnerTeamId.HasValue && task.OwnerTeamId != openingStage.TeamId ||
                    !await CanCompleteOpeningTasksAsync(openingStage, http, access, ct)) return Results.Forbid();
                if (task.AutomaticTrigger is not null)
                    return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_AUTOMATIC_EVIDENCE_REQUIRED" });
                stage = openingStage.Id;
                if (input.Completed ? task.Status == "COMPLETED" : task.Status == "PENDING")
                    return Results.Ok(new { task.Version, duplicate = true });
            }
            else
            {
                if (task.RuleCode == "OPENING_REVIEW") return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_STAGE_NOT_ACTIVE" });
                // An administrator may work the real transverse document checklist before a pool assignment,
                // but may not bypass evidence or complete a future transit/destination stage.
                var adminDocument = await access.CanWorkDocumentationAsync(id, http.User, ct) && task.CaseStageId.HasValue &&
                    await db.StageInstances.AnyAsync(s => s.Id == task.CaseStageId && s.CaseId == id && s.DepartmentCode == "DOCUMENTACION" &&
                        (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS"), ct);
                var team = TaskTeam(task, await Permissions(id, http, access, db, ct));
                if (!adminDocument && team is not { CanFollow: true }) return Results.Forbid();
                stage = adminDocument ? task.CaseStageId : MatchingStage(task, team!);
                if (!adminDocument && (!stage.HasValue || !await db.StageInstances.AnyAsync(s => s.Id == stage.Value && s.CaseId == id && s.TeamId == team!.Id &&
                    (s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"), ct)))
                    return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_STAGE_NOT_ACTIVE" });
                if (!adminDocument && !team!.CanManage)
                {
                    // Never grant an operator access just because a future team was selected.
                    var candidates = stage.HasValue ? new[] { stage.Value } : team!.StageIds;
                    var editable = false;
                    foreach (var candidate in candidates)
                        if (await access.CanEditAssignedStageAsync(candidate,http.User,ct)) { editable = true; break; }
                    if (!editable) return Results.Forbid();
                }
            }
            if (!stage.HasValue || task.Status is not ("PENDING" or "IN_PROGRESS" or "COMPLETED"))
                return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_STAGE_NOT_ACTIVE" });
            if (task.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_VERSION_CONFLICT", currentVersion = task.Version });
            var operation = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == id, ct);
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            if (task.RuleCode == "TRANSIT_2027_ORIGIN_REVIEW" || OperationsTransitTrackingPolicy.FactManaged(task.RuleCode) || OperationsDestinationCommonPolicy.IsRule(task.RuleCode))
                return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_AUTOMATIC_EVIDENCE_REQUIRED" });
            var fclOrigin = OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening) && await db.CaseStages.AsNoTracking().AnyAsync(s => s.Id == stage.Value && s.DepartmentCode == "COORDINACION_ORIGEN", ct);
            if (fclOrigin && OperationsMaritimeChecklistPolicy.FactAutomatic(task.RuleCode, operation.ModalityCode, opening))
                return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_AUTOMATIC_EVIDENCE_REQUIRED" });
            if (openingStage is null && input.Completed && task.RuleCode != null)
            {
                if (OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening) && task.RuleCode != OperationsAirChecklistPolicy.DocumentReview)
                {
                    if (OperationsAirChecklistPolicy.AutomaticOnly(task.RuleCode))
                        return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_AUTOMATIC_EVIDENCE_REQUIRED" });
                    var airDocuments = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == id && d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
                    if (!OperationsAirChecklistPolicy.CurrentFacts(task.RuleCode, opening, airDocuments, []) ||
                        (OperationsAirChecklistPolicy.NeedsEvidence(task.RuleCode) && (string.IsNullOrWhiteSpace(input.Evidence) || input.Evidence.Length > 4000)))
                        return Results.Conflict(new { code = "OPERATIONS_AIR_CHECKLIST_EVIDENCE_REQUIRED" });
                    if (OperationsAirChecklistPolicy.NeedsEvidence(task.RuleCode)) task.Details = input.Evidence!.Trim();
                }
                if (OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening))
                {
                    if (OperationsFtlChecklistPolicy.AutomaticOnly(task.RuleCode))
                        return Results.Conflict(new { code = "OPERATIONS_CHECKLIST_AUTOMATIC_EVIDENCE_REQUIRED" });
                    var documents = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == id && d.OwnerStageId == stage &&
                        d.AccessClass == OperationsDocumentPolicy.Operational).ToArrayAsync(ct);
                    if (!OperationsFtlChecklistPolicy.CurrentFacts(task.RuleCode, opening, documents) ||
                        !OperationsFtlChecklistPolicy.ValidEvidence(task.RuleCode, input.Evidence, input.EventDate))
                        return Results.Conflict(new { code = "OPERATIONS_FTL_CHECKLIST_EVIDENCE_REQUIRED" });
                    if (OperationsFtlChecklistPolicy.NeedsEvidence(task.RuleCode))
                        task.Details = (string.IsNullOrWhiteSpace(input.EventDate) ? "" : input.EventDate + " · ") + input.Evidence!.Trim();
                }
            }
            var before = new { task.Status,task.CompletedBy,task.CompletedAtUtc,task.CompletionSource };
            if (!input.Completed && stage.HasValue) task.LastAutomaticEventId = (await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == id && a.CaseStageId == stage && (a.ActionCode == "operations.origin.weight.confirmed" || a.ActionCode == "operations.origin.planning.updated" || a.ActionCode == "operations.origin.status.changed" || a.ActionCode == "operations.origin.departure.confirmed")).OrderByDescending(a => a.OccurredAtUtc).ToArrayAsync(ct)).FirstOrDefault(a => OperationsChecklistPolicy.MatchesEvidence(task.AutomaticTrigger,a.ActionCode,a.AfterJson))?.EventId;
            task.Status = input.Completed ? "COMPLETED" : "PENDING"; task.CompletedAtUtc = input.Completed ? DateTimeOffset.UtcNow : null;
            task.CompletedBy = input.Completed ? actor : null; task.CompletionSource = input.Completed ? "MANUAL" : null;
            task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++;
            OperationsAuditWriter.Case(db,id,stage,actor.Value,"operations.checklist.completion.changed",before,new { task.Id,task.Status,task.CompletedBy,task.CompletedAtUtc,task.CompletionSource,task.Details }); Changed(db,id);
            await db.SaveChangesAsync(ct);
            if (fclOrigin || task.RuleCode == "DOC_2027_RELEASE" || OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening) || OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening))
            {
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct, allowHandoff: openingStage is null);
                await db.SaveChangesAsync(ct);
            }
            if (openingStage is null && (task.RuleCode != OperationsAirChecklistPolicy.DocumentReview ||
                !OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening)))
                await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, http, db, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { task.Version });
        });
        return app;
    }
}
