using System.Text.Json;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Release invalid active Origin assignments, preserving the stage and historical records.
/// </summary>
public static class OperationsLegacyTransitOriginRepair
{
    public const string Queued = "operations.origin.route.reassignment.queued";

    public static async Task RepairAsync(OperationsDbContext db, Guid stageId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var stage = await db.CaseStages.Include(s => s.Case).SingleOrDefaultAsync(s => s.Id == stageId, ct);
        if (stage is null) return;
        var operation = stage.Case;
        var caseKey = "operations-collaboration:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseKey}, 0));", ct);
        if (await OperationsRoutingExecutionStore.HasPlanAsync(db, operation.Id, ct)) return;
        var lockKey = operation.CompanyId.ToString("N") + ":COORDINACION_ORIGEN";
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);
        await db.Entry(stage).ReloadAsync(ct);
        await db.Entry(operation).ReloadAsync(ct);
        if (stage.DepartmentCode != "COORDINACION_ORIGEN" || stage.Status is not ("PENDING" or "READY" or "IN_PROGRESS") ||
            operation.Status is "COMPLETED" or "CANCELLED" || operation.CreatedBy == Guid.Empty) return;
        var legacyIds = (await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == "COORDINACION_ORIGEN")
            .Select(t => new { t.Id, t.DepartmentCode, t.Name }).ToArrayAsync(ct))
            .Where(t => OperationsOriginRouting.IsLegacyTransitTeam(t.DepartmentCode, t.Name)).Select(t => t.Id).ToHashSet();
        var active = await db.StageAssignments.Where(a => a.CaseStageId == stageId && a.ReleasedAtUtc == null).ToArrayAsync(ct);
        if (!(stage.TeamId.HasValue && legacyIds.Contains(stage.TeamId.Value)) && !active.Any(a => legacyIds.Contains(a.TeamId))) return;
        var expected = OperationsTransportOwnership.ResponsibleOriginTeam(operation);
        var targets = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.IsActive &&
            t.DepartmentCode == stage.DepartmentCode && t.Name == expected).Select(t => t.Id).ToArrayAsync(ct);
        var before = new { stage.TeamId, stage.Status, users = active.Select(a => a.UserId).ToArray() };
        var now = DateTimeOffset.UtcNow;
        foreach (var a in active) a.ReleasedAtUtc = now;
        foreach (var association in await db.CaseTeamAssociations.Where(a => a.CaseId == operation.Id &&
            a.ReleasedAtUtc == null && legacyIds.Contains(a.TeamId)).ToArrayAsync(ct))
        {
            association.ReleasedAtUtc = now;
            association.ReleasedBy = operation.CreatedBy;
        }
        stage.TeamId = targets.Length == 1 ? targets[0] : null;
        stage.Status = "PENDING";
        stage.Version++;
        operation.Version++;
        operation.UpdatedAtUtc = now;
        // The original creator is the attribution used by existing recovery workers.
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, operation.CreatedBy, Queued, before,
            new { stage.TeamId, stage.Status, reason = "INVALID_LEGACY_TRANSIT_ORIGIN", expected });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, stageId, version = operation.Version, teamId = stage.TeamId })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id })));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
