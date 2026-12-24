using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Validated automatic openings which the original pending pool no longer sees.
/// A released assignment is not proof of current ownership and must not be recreated.</summary>
public static class OperationsOriginAssignmentRecovery
{
    public static IQueryable<OperationsCaseStage> Candidates(OperationsDbContext db) =>
        db.CaseStages.AsNoTracking().Where(s =>
            s.DepartmentCode == "COORDINACION_ORIGEN" &&
            (s.Status == "PENDING" || s.Status == "READY" || s.Status == "IN_PROGRESS") &&
            s.Case.ApertureType == "AUTOMATIC" &&
            (s.Case.Status == "ACTIVE" || s.Case.Status == "APERTURA_VALIDADA") &&
            s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status == "COMPLETED") &&
            !s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status != "COMPLETED" && a.Status != "SKIPPED") &&
            db.ApertureValidations.Any(v => v.CaseStage.CaseId == s.CaseId &&
                v.CaseStage.DepartmentCode == "APERTURAS" && v.CaseStage.Status == "COMPLETED" &&
                v.Status == "APPROVED" && v.UserId != Guid.Empty) &&
            !s.Case.Stages.Any(a => a.Id != s.Id && a.DepartmentCode != "APERTURAS" &&
                a.DepartmentCode != "DOCUMENTACION" && a.DepartmentCode != "FINANZAS" &&
                (a.Status == "READY" || a.Status == "IN_PROGRESS" || a.Status == "COMPLETED")) &&
            (!db.StageAssignments.Any(a => a.CaseStageId == s.Id) ||
             (s.TeamId == null && db.StageAssignments.Any(a => a.CaseStageId == s.Id && a.ReleasedAtUtc == null))));
}
