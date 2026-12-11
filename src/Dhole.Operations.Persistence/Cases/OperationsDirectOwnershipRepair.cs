using System.Data;
using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Idempotent historical repair. Keep the skipped stage, tasks, observations and
/// audit history; move operational responsibility back to the approved Origin team.
/// Never invent arrival, an itinerary or a user's authorization.</summary>
public static class OperationsDirectOwnershipRepair
{
    public static async Task<bool> RepairAsync(OperationsDbContext db, Guid caseId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var company = await db.Cases.AsNoTracking().Where(c => c.Id == caseId && c.Status != "COMPLETED" && c.Status != "CANCELLED")
            .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(ct);
        if (!company.HasValue) return false;
        foreach (var key in new[] { company.Value.ToString("N") + ":COORDINACION_ORIGEN", company.Value.ToString("N") + ":TRANSITO", "operations-collaboration:" + caseId.ToString("N") })
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await db.Cases.SingleAsync(c => c.Id == caseId, ct);
        if (operation.Status is "COMPLETED" or "CANCELLED") return false;
        var modes = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == caseId && l.Status != "CANCELLED")
            .Select(l => l.TransportCode).ToArrayAsync(ct);
        if (!OperationsTransportOwnership.DirectNonMaritime(operation, modes)) return false;
        var stages = await db.CaseStages.Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        var transit = stages.SingleOrDefault(s => s.DepartmentCode == "TRANSITO");
        var origin = stages.SingleOrDefault(s => s.DepartmentCode == "COORDINACION_ORIGEN");
        if (transit is null || origin is null || transit.Status is not ("PENDING" or "READY" or "IN_PROGRESS") ||
            origin.Status is not ("COMPLETED" or "READY" or "IN_PROGRESS" or "PENDING")) return false;
        if (stages.Any(s => OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) != null &&
            s.Status is ("READY" or "IN_PROGRESS" or "COMPLETED"))) return false;
        // Preserve conflicting independently recorded histories for review instead of silently replacing them.
        if (!string.IsNullOrWhiteSpace(origin.TransitTrackingJson) && !string.IsNullOrWhiteSpace(transit.TransitTrackingJson) &&
            origin.TransitTrackingJson != transit.TransitTrackingJson) return false;
        var actor = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseStageId == origin.Id &&
            a.ActionCode == "operations.origin.departure.confirmed" && a.ActorUserId != null && a.ActorUserId != Guid.Empty)
            .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.ActorUserId).FirstOrDefaultAsync(ct) ?? operation.CreatedBy;
        if (actor == Guid.Empty) return false;
        var expectedTeam = OperationsTransportOwnership.ResponsibleOriginTeam(operation);
        var teams = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId &&
            t.DepartmentCode == "COORDINACION_ORIGEN" && t.IsActive && t.Name == expectedTeam).Select(t => t.Id).ToArrayAsync(ct);
        var targetTeam = teams.Length == 1 ? teams[0] : (Guid?)null;
        var previous = new { transitStatus = transit.Status, transitTeamId = transit.TeamId, originStatus = origin.Status, originTeamId = origin.TeamId };
        var now = DateTimeOffset.UtcNow;
        var activeOrigin = await db.StageAssignments.Where(a => a.CaseStageId == origin.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct);
        var keepOrigin = targetTeam.HasValue && activeOrigin.Length == 1 && activeOrigin[0].TeamId == targetTeam &&
            origin.Status is ("READY" or "IN_PROGRESS");
        if (!keepOrigin)
        {
            foreach (var assignment in activeOrigin) assignment.ReleasedAtUtc = now;
            origin.Status = "PENDING";
            origin.TeamId = targetTeam;
        }
        origin.CompletedAtUtc = null; origin.Version++;
        if (string.IsNullOrWhiteSpace(origin.TransitTrackingJson)) origin.TransitTrackingJson = transit.TransitTrackingJson;
        transit.Status = "SKIPPED"; transit.CompletedAtUtc ??= now; transit.Version++;
        foreach (var assignment in await db.StageAssignments.Where(a => a.CaseStageId == transit.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct))
            assignment.ReleasedAtUtc = now;
        foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == transit.Id && t.RuleCode != null &&
            (t.Status == "PENDING" || t.Status == "IN_PROGRESS")).ToArrayAsync(ct))
        {
            task.Status = "SKIPPED"; task.UpdatedAtUtc = now; task.Version++;
        }
        operation.Version++; operation.UpdatedAtUtc = now;
        OperationsAuditWriter.Case(db, caseId, origin.Id, actor, OperationsTransportOwnership.Reassigned, previous,
            new { originStageId = origin.Id, formerTransitStageId = transit.Id, origin.TeamId, expectedTeam, origin.Status });
        OperationsAuditWriter.Case(db, caseId, transit.Id, actor, "operations.transit.not-applicable", previous,
            new { status = transit.Status, responsibleStageId = origin.Id });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, stageId = origin.Id, version = operation.Version, teamId = origin.TeamId })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1", JsonSerializer.Serialize(new { caseId })));
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        return true;
    }
}
