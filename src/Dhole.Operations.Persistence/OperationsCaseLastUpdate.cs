using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

/// <summary>
/// The case is an aggregate: collaboration and documentary records have independent
/// lifecycles. Read their persisted audit clocks, not business dates (ETA, ETD, etc.).
/// No write, new timestamp, migration or aggregate version increment is needed.
/// </summary>
public static class OperationsCaseLastUpdate
{
    public static async Task<DateTimeOffset> ReadAsync(
        OperationsDbContext db, Guid caseId, DateTimeOffset caseUpdatedAtUtc, CancellationToken ct)
    {
        var timestamps = db.CaseAuditEntries.Where(x => x.CaseId == caseId)
            .Select(x => (DateTimeOffset?)x.OccurredAtUtc)
            .Concat(db.CaseTasks.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.UpdatedAtUtc))
            .Concat(db.CaseNotes.Where(x => x.CaseId == caseId).Select(x => x.UpdatedAtUtc ?? x.CreatedAtUtc).Select(x => (DateTimeOffset?)x))
            .Concat(db.InternalNotes.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.UpdatedAtUtc))
            .Concat(db.NoteAttachments.Where(x => x.Note.CaseId == caseId).Select(x => (DateTimeOffset?)x.UploadedAtUtc))
            .Concat(db.SpecialInstructions.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.CreatedAtUtc))
            .Concat(db.InstructionFollowups.Where(x => x.Instruction.CaseId == caseId).Select(x => (DateTimeOffset?)x.CreatedAtUtc))
            .Concat(db.Documents.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.CreatedAtUtc))
            .Concat(db.DocumentVersions.Where(x => x.Document.CaseId == caseId).Select(x => (DateTimeOffset?)x.UploadedAtUtc))
            .Concat(db.StageAssignments.Where(x => x.CaseStage.CaseId == caseId).Select(x => x.ReleasedAtUtc ?? x.AssignedAtUtc).Select(x => (DateTimeOffset?)x))
            .Concat(db.OriginProgress.Where(x => x.CaseStage.CaseId == caseId).Select(x => (DateTimeOffset?)x.UpdatedAtUtc))
            .Concat(db.CaseQuoteLinks.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.LinkedAtUtc))
            .Concat(db.ItineraryLegs.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.CreatedAtUtc))
            .Concat(db.RoadDocumentDrafts.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.UpdatedAtUtc))
            .Concat(db.HouseBillDrafts.Where(x => x.CaseId == caseId).Select(x => (DateTimeOffset?)x.UpdatedAtUtc));
        var latest = await timestamps.MaxAsync(ct);
        // Preserve the case clock even if the case has no related history.
        return (latest is { } recorded && recorded > caseUpdatedAtUtc ? recorded : caseUpdatedAtUtc).ToUniversalTime();
    }
}
