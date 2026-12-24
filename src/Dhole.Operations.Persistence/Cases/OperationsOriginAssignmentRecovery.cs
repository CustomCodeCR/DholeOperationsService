using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Recover missing ownership on the current operational stage without changing valid assignments.</summary>
public static class OperationsOriginAssignmentRecovery
{
    public static IQueryable<OperationsCaseStage> Candidates(OperationsDbContext db) =>
        db.CaseStages.AsNoTracking().Where(s =>
            (s.DepartmentCode == "COORDINACION_ORIGEN" || s.DepartmentCode == "TRANSITO" ||
             s.DepartmentCode == "PANAMA" || s.DepartmentCode == "COSTA_RICA" ||
             s.DepartmentCode.StartsWith("DESTINO_")) &&
            (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
            (s.Case.Status == "ACTIVE" || s.Case.Status == "OPEN" || s.Case.Status == "APERTURA_VALIDADA") &&
            !s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status != "COMPLETED" && a.Status != "SKIPPED") &&
            (s.Case.Status == "APERTURA_VALIDADA" && s.DepartmentCode == "COORDINACION_ORIGEN" ||
             s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && (a.Status == "COMPLETED" ||
                (a.Status == "SKIPPED" && s.Case.ApertureType == "MANUAL"))) ||
             s.Case.ApertureType == "MANUAL") &&
            (!db.StageAssignments.Any(a => a.CaseStageId == s.Id) ||
             (!db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null) &&
              db.CaseAuditEntries.Any(e => e.CaseStageId == s.Id && e.ActionCode == "operations.workflow.stage.queued" &&
                  !db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc >= e.OccurredAtUtc))) ||
             (s.TeamId == null && db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null))));

    public static async Task<bool> IsCurrentAsync(OperationsDbContext db, Guid caseId, Guid stageId, CancellationToken ct)
    {
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId)
            .Select(s => new OperationsResponsibilityPolicy.Stage(s.Id, s.DepartmentCode, s.Status, s.StartedAtUtc))
            .ToArrayAsync(ct);
        return OperationsResponsibilityPolicy.Select(stages) == stageId;
    }
}
