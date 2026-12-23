using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

/// <summary>Relational counterpart of the canonical responsibility policy for list filters.
/// The caller must supply its already authorized case query.</summary>
public static class OperationsCaseListFilters
{
    private static readonly string[] Destinations = (from a in Enumerable.Range('A', 26)
        from b in Enumerable.Range('A', 26)
        let department = "DESTINO_" + (char)a + (char)b
        where OperationsItineraryPolicy.DestinationCountry(department) != null
        select department).Concat(new[] { "PANAMA", "COSTA_RICA" }).ToArray();

    public sealed class Facet
    {
        public Guid CaseId { get; init; }
        public Guid? StageId { get; init; }
        public string StatusCode { get; init; } = "";
        public Guid? OperatorId { get; init; }
    }

    public static IQueryable<Facet> Project(IQueryable<OperationsCase> authorized, OperationsDbContext db)
    {
        var destinations = Destinations;
        var stages = from s in db.CaseStages
            let destination = destinations.Contains(s.DepartmentCode)
            let cargo = destination || s.DepartmentCode == "TRANSITO" || s.DepartmentCode == "COORDINACION_ORIGEN"
            let active = s.Status == "READY" || s.Status == "IN_PROGRESS" || s.Status == "PENDING_VALIDATION" || s.Status == "CHANGES_REQUIRED"
            let closed = s.Status == "COMPLETED" || s.Status == "SKIPPED"
            let originClosed = s.Case.Stages.Any(a => a.DepartmentCode == "COORDINACION_ORIGEN" && a.Status == "COMPLETED")
            let arrived = s.Case.Stages.Any(a => a.DepartmentCode == "TRANSITO" && a.Status == "COMPLETED") ||
                (originClosed && !s.Case.Stages.Any(a => a.DepartmentCode == "TRANSITO" && a.Status != "COMPLETED" && a.Status != "SKIPPED"))
            let queued = s.Status == "PENDING" &&
                (s.DepartmentCode == "COORDINACION_ORIGEN" && !s.Case.Stages.Any(a => a.DepartmentCode == "APERTURAS" && a.Status != "COMPLETED" && a.Status != "SKIPPED") ||
                 s.DepartmentCode == "TRANSITO" && originClosed ||
                 destination && (arrived || s.Case.Stages.Any(a => destinations.Contains(a.DepartmentCode) && a.Status == "COMPLETED")))
            let rank = cargo && active ? 0 : queued ? 1 :
                s.DepartmentCode == "APERTURAS" && !closed && s.Status != "WAITING_ARRIVAL" ? 2 :
                !cargo && s.DepartmentCode != "APERTURAS" && s.DepartmentCode != "DOCUMENTACION" && active ? 3 :
                !cargo && s.DepartmentCode != "DOCUMENTACION" && s.Status == "PENDING" ? 4 :
                cargo && s.Status == "COMPLETED" ? 5 : 6
            where rank < 6
            select new { Stage = s, Rank = rank, Progress = destination ? 3 : s.DepartmentCode == "TRANSITO" ? 2 : s.DepartmentCode == "COORDINACION_ORIGEN" ? 1 : 0 };

        return from c in authorized
            from candidate in stages.Where(x => x.Stage.CaseId == c.Id)
                .OrderBy(x => x.Rank).ThenByDescending(x => x.Progress)
                .ThenByDescending(x => x.Stage.Status == "IN_PROGRESS")
                .ThenByDescending(x => x.Stage.StartedAtUtc.HasValue).ThenByDescending(x => x.Stage.StartedAtUtc)
                .ThenBy(x => EF.Functions.Collate(x.Stage.DepartmentCode, "C")).ThenBy(x => x.Stage.Id)
                .Take(1).DefaultIfEmpty()
            let stage = candidate.Stage
            let origin = db.OriginProgress.Where(p => p.CaseStage.CaseId == c.Id && p.CaseStage.DepartmentCode == "COORDINACION_ORIGEN")
                .Select(p => p.StatusCode).FirstOrDefault()
            let rawStatus = c.Status == "CANCELLED" ? "CANCELLED" :
                stage.DepartmentCode == "COORDINACION_ORIGEN" && origin == "IN_TRANSIT" && stage.Status != "COMPLETED" && stage.Status != "SKIPPED" ? "ORIGIN_TRANSFER_PENDING" :
                stage.DepartmentCode == "COORDINACION_ORIGEN" && origin != null && origin != "" ? origin :
                stage.DepartmentCode == "TRANSITO" && stage.Status == "IN_PROGRESS" ? "IN_TRANSIT" :
                stage.DepartmentCode == "APERTURAS" && (c.Status == "DRAFT" || c.Status == "PENDING_VALIDATION" || c.Status == "APERTURA_REQUIERE_CAMBIOS" || c.Status == "APERTURA_VALIDADA") ? c.Status :
                stage.Status ?? c.Status
            let status = rawStatus == "ACTIVE" || rawStatus == "OPEN" || rawStatus == "" ? "PENDING" : rawStatus == "HOLD" ? "ON_HOLD" : rawStatus
            let assigned = db.StageAssignments.Where(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null).Select(a => (Guid?)a.UserId).FirstOrDefault()
            let validator = db.ApertureValidations.Where(v => v.CaseStage.CaseId == c.Id && v.Status == "PENDING" &&
                v.CaseStage.Status == "PENDING_VALIDATION" && c.Status == "PENDING_VALIDATION").OrderBy(v => v.Slot).Select(v => (Guid?)v.UserId).FirstOrDefault()
            select new Facet { CaseId = c.Id, StageId = (Guid?)stage.Id, StatusCode = status,
                OperatorId = assigned ?? (stage.DepartmentCode == "APERTURAS" ? validator : null) };
    }

    // ACCEPTED is the persisted confirmed binding for automatic and manual openings.
    // LINKED is retained for compatible confirmed associations. Pending and historical
    // links must never be interpreted as current commercial associations.
    public static IQueryable<OperationsCaseQuoteLink> CurrentQuoteLinks(OperationsDbContext db) =>
        db.CaseQuoteLinks.AsNoTracking().Where(l => l.Status == "ACCEPTED" || l.Status == "LINKED");

    public static IQueryable<OperationsCase> FilterQuote(IQueryable<OperationsCase> cases, OperationsDbContext db, string? quotePresence) =>
        quotePresence == "with" ? cases.Where(c => CurrentQuoteLinks(db).Any(l => l.CaseId == c.Id)) :
        quotePresence == "without" ? cases.Where(c => !CurrentQuoteLinks(db).Any(l => l.CaseId == c.Id)) : cases;
}
