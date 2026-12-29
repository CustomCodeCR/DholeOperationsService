using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Creates missing planned stages and checklist rows and corrects planned Regional ownership.
/// Never starts a stage, changes active assignments, or infers physical arrival.</summary>
public static class OperationsDestinationPlanning
{
    public static string? FinalDepartment(OperationsCase operation)
    {
        var country = OperationsOriginRouting.Country(operation.DestinationCountryCode, null);
        return OperationsWorkflow2027Policy.SupportedDestination(country, operation)
            ? OperationsItineraryPolicy.DestinationDepartment(country!) : null;
    }

    public static async Task<int> ReconcileAsync(OperationsDbContext db, Guid caseId, bool apply, CancellationToken ct, bool creation = false)
    {
        var key = "operations-collaboration:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await (apply ? db.Cases.AsTracking() : db.Cases.AsNoTracking()).SingleOrDefaultAsync(c => c.Id == caseId &&
            c.Status != "CANCELLED" && c.Status != "COMPLETED" && c.Status != "CLOSED", ct);
        if (operation is null || await OperationsRoutingExecutionStore.HasPlanAsync(db, caseId, ct)) return 0;
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId).ToListAsync(ct);
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == caseId && l.Status != "CANCELLED").ToArrayAsync(ct);
        var services = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        var tasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == caseId).ToArrayAsync(ct);
        var originalStageIds = stages.Select(s => s.Id).ToHashSet();
        var added = 0;
        var stageAdded = false;
        var department = FinalDepartment(operation);
        if (department is not null && !stages.Any(s => s.DepartmentCode == department))
        {
            var stage = new OperationsCaseStage { CaseId = caseId, DepartmentCode = department, Status = "WAITING_ARRIVAL" };
            stage.TeamId = await ResolveTeamAsync(db, operation, department, legs, ct);
            stages.Add(stage);
            stageAdded = true;
            added++;
            if (apply)
            {
                db.Set<OperationsCaseStage>().Add(stage);
                OperationsAuditWriter.Case(db, caseId, stage.Id, Guid.Empty, "operations.workflow.stage.prepared",
                    null, new { stage.DepartmentCode, stage.Status, stage.TeamId, source = "destination-planning" });
            }
        }
        var coverage = Coverage(operation, department, legs);
        foreach (var future in stages.Where(s => s.Status == "WAITING_ARRIVAL" &&
            (s.TeamId == null || coverage.HasValue) && s.DepartmentCode == department && originalStageIds.Contains(s.Id)))
        {
            if (await ResolveTeamAsync(db, operation, future.DepartmentCode, legs, ct) is not Guid plannedTeam ||
                future.TeamId == plannedTeam) continue;
            // A planned stage must not acquire an operator or advance its status.
            // An existing active assignment is handled by the operational assignment flow.
            if (await db.StageAssignments.AnyAsync(a => a.CaseStageId == future.Id && a.ReleasedAtUtc == null, ct)) continue;
            added++;
            stageAdded = true;
            if (apply)
            {
                var tracked = await db.CaseStages.SingleAsync(s => s.Id == future.Id, ct);
                if (tracked.Status != "WAITING_ARRIVAL" || tracked.TeamId == plannedTeam ||
                    (tracked.TeamId.HasValue && !coverage.HasValue)) continue;
                var previousTeam = tracked.TeamId;
                tracked.TeamId = plannedTeam; tracked.Version++;
                if (coverage.HasValue && previousTeam.HasValue)
                {
                    var members = await db.TeamMembers.Where(m => m.TeamId == plannedTeam).Select(m => m.UserId).ToArrayAsync(ct);
                    foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == tracked.Id &&
                        t.OwnerTeamId == previousTeam && (t.Status == "PENDING" || t.Status == "IN_PROGRESS")).ToListAsync(ct))
                    {
                        task.OwnerTeamId = plannedTeam;
                        if (task.AssignedUserId.HasValue && !members.Contains(task.AssignedUserId.Value)) task.AssignedUserId = null;
                        task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    }
                }
                OperationsAuditWriter.Case(db, caseId, tracked.Id, Guid.Empty, "operations.workflow.stage.prepared",
                    new { teamId = previousTeam },
                    new { tracked.DepartmentCode, tracked.Status, tracked.TeamId, source = "destination-planning-owner-repair" });
            }
        }
        foreach (var stage in stages.Where(s => s.Status is not ("COMPLETED" or "SKIPPED" or "CANCELLED") &&
            OperationsItineraryPolicy.DestinationCountry(s.DepartmentCode) is not null))
        {
            var checks = OperationsDestinationCommonPolicy.StageChecks(operation, stage, legs, services, stages, [], [], DateTimeOffset.UtcNow);
            foreach (var check in checks.Where(c => !tasks.Any(t => t.CaseStageId == stage.Id && t.RuleCode == c.Code)))
            {
                added++;
                if (apply) db.CaseTasks.Add(new OperationsCaseTask { CaseId = caseId, CaseStageId = stage.Id,
                    Title = check.Code + " · " + check.Title, RuleCode = check.Code, CreatedBy = Guid.Empty });
            }
        }
        if (apply && stageAdded && !creation)
        {
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId, version = operation.Version })));
        }
        if (apply && added > 0)
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                JsonSerializer.Serialize(new { caseId })));
        return added;
    }
    internal static (string Department, string Team)? Coverage(
        OperationsCase operation, string? department, OperationsItineraryLeg[] legs)
    {
        var country = OperationsItineraryPolicy.DestinationCountry(department);
        var final = legs.Where(l => l.ToCountryCode == country).MaxBy(l => l.Sequence);
        var modality = final?.TransportCode == "ROAD" && operation.ModalityCode is ("FCL" or "LCL")
            ? operation.ModalityCode == "FCL" ? "FTL" : "LTL" : operation.ModalityCode;
        var entry = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["entryCountryCode"]?.ToString();
        return OperationsOriginRouting.StageCoverage("DESTINATION", modality, country,
            final?.FromCountryCode ?? (country == "CR" && entry == "PA" ? entry : operation.OriginCountryCode), country);
    }

    private static async Task<Guid?> ResolveTeamAsync(OperationsDbContext db, OperationsCase operation,
        string department, OperationsItineraryLeg[] legs, CancellationToken ct)
    {
        var country = OperationsItineraryPolicy.DestinationCountry(department);
        // Preselect only an unambiguous authorized catalog pool. Do not allocate an operator.
        var coverage = Coverage(operation, department, legs);
        Guid[] pools;
        if (coverage is { Department: "COORDINACION_ORIGEN" } owner)
            pools = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId && t.IsActive &&
                t.DepartmentCode == owner.Department && t.Name == owner.Team).Select(t => t.Id).ToArrayAsync(ct);
        else
            pools = await db.AssignmentRules.AsNoTracking().Where(r => r.IsActive && r.Team.IsActive &&
                r.Team.CompanyId == operation.CompanyId && r.DepartmentCode == department && r.Team.DepartmentCode == department &&
                (r.ModalityCode == null || r.ModalityCode == operation.ModalityCode) &&
                (r.OriginCountryCode == null || r.OriginCountryCode == operation.OriginCountryCode) &&
                (r.DestinationCountryCode == null || r.DestinationCountryCode == country))
                .Select(r => r.TeamId).Distinct().ToArrayAsync(ct);
        if (coverage is not { Department: "COORDINACION_ORIGEN" } && pools.Length == 0 && !await db.AssignmentRules.AnyAsync(r =>
            r.Team.CompanyId == operation.CompanyId && r.DepartmentCode == department, ct))
        {
            var expectedName = department switch
            {
                "COSTA_RICA" => "Operaciones Costa Rica", "PANAMA" => "Operaciones Panamá",
                "DESTINO_GT" => "Operaciones Guatemala", "DESTINO_SV" => "Operaciones El Salvador",
                "DESTINO_HN" => "Operaciones Honduras", "DESTINO_NI" => "Operaciones Nicaragua",
                "DESTINO_CO" => "Operaciones Colombia", "DESTINO_CW" => "Operaciones Curazao", _ => null
            };
            var candidates = await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId &&
                t.DepartmentCode == department && t.IsActive).Select(t => new { t.Id, t.Name }).ToArrayAsync(ct);
            if (candidates.Length == 1 && candidates[0].Name == expectedName) pools = [candidates[0].Id];
        }
        return pools.Length == 1 ? pools[0] : null;
    }
}
