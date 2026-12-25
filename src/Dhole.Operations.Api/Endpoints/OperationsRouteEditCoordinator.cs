using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Route edits preserve stage identities and historical assignments. Only pending
/// destination work is replaced; completed physical activity remains immutable.</summary>
internal static class OperationsRouteEditCoordinator
{
    internal const string Rerouted = "operations.origin.route.reassignment.queued";
    internal const string ManuallyAssigned = "operations.origin.route.manually-assigned";

    internal static async Task<string?> ReconcileAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage origin, Guid actor, string? oldDestinationCountry,
        bool coverageChanged, Guid? teamId, Guid? userId, bool mayAssign,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        if (await OperationsRoutingExecutionStore.HasPlanAsync(db, operation.Id, ct))
            return "ROUTING_USE_DYNAMIC_EXECUTION";
        var explicitAssignment = teamId.HasValue || userId.HasValue;
        if (explicitAssignment)
        {
            if (!mayAssign) return "FORBIDDEN";
            if (teamId is null || teamId == Guid.Empty || userId == Guid.Empty)
                return "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID";
        }

        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var expectedName = OperationsOriginRouting.TeamName2027(OperationsOriginRouting.RoutingModality(operation.ModalityCode,
            data["shipmentType"]?.ToString()), operation.OriginCountryCode, operation.DestinationCountryCode);
        var previousTeam = origin.TeamId;
        if (explicitAssignment)
        {
            var error = await AssignExplicitAsync(db, operation, origin, actor, teamId, userId, mayAssign, eligibility, ct);
            if (error is not null) return error;
        }
        else if (coverageChanged && OperationsRouteEditPolicy.CanReassignOriginStage(origin) &&
            !await HasManualTeamAsync(db, origin.Id, ct))
        {
            var targetTeams = expectedName is null ? Array.Empty<Guid>() :
                await db.Teams.AsNoTracking().Where(t => t.CompanyId == operation.CompanyId &&
                    t.DepartmentCode == origin.DepartmentCode && t.IsActive && t.Name == expectedName)
                    .Select(t => t.Id).ToArrayAsync(ct);
            Guid? target = targetTeams.Length == 1 ? targetTeams[0] : null;
            var currentActive = await db.StageAssignments.Where(x => x.CaseStageId == origin.Id && x.ReleasedAtUtc == null).ToListAsync(ct);
            if (origin.TeamId != target || currentActive.Count == 0 || currentActive.Any(a => a.TeamId != target))
            {
                foreach (var row in currentActive) row.ReleasedAtUtc = DateTimeOffset.UtcNow;
                origin.TeamId = target; origin.Status = "PENDING"; origin.Version++;
                OperationsAuditWriter.Case(db, operation.Id, origin.Id, actor, Rerouted,
                    new { teamId = previousTeam, userIds = currentActive.Select(x => x.UserId) },
                    new { teamId = target, expectedName, origin = operation.OriginCountryCode, destination = operation.DestinationCountryCode });
            }
        }

        if (coverageChanged)
        {
            var stages = await db.CaseStages.Where(s => s.CaseId == operation.Id).ToListAsync(ct);
            var oldDepartment = oldDestinationCountry is null ? null : OperationsItineraryPolicy.DestinationDepartment(oldDestinationCountry);
            var nextDepartment = OperationsWorkflow2027Policy.SupportedDestination(operation.DestinationCountryCode, operation)
                ? OperationsItineraryPolicy.DestinationDepartment(operation.DestinationCountryCode!) : null;
            if (oldDepartment != nextDepartment)
            {
                var old = stages.FirstOrDefault(s => s.DepartmentCode == oldDepartment);
                // Do not discard local export or explicit transfer coverage.
                var remainsApplicable = old is not null && (OperationsDestinationCommonPolicy.LocalExport(operation, oldDestinationCountry!) ||
                    await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id && l.DestinationStageId == old.Id &&
                        l.DestinationKind == "ENTRY_TRANSFER" && l.Status != "CANCELLED", ct));
                if (old is not null && !remainsApplicable && old.Status is ("READY" or "IN_PROGRESS"))
                    return "OPERATIONS_DESTINATION_EXECUTION_REVIEW_REQUIRED";
                if (old is not null && !remainsApplicable && old.Status is ("WAITING_ARRIVAL" or "PENDING"))
                {
                    old.Status = "SKIPPED"; old.Version++;
                    foreach (var assignment in await db.StageAssignments.Where(a => a.CaseStageId == old.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct))
                        assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
                    OperationsAuditWriter.Case(db, operation.Id, old.Id, actor, "operations.destination.route.not-applicable",
                        new { country = oldDestinationCountry }, new { country = operation.DestinationCountryCode });
                }
                if (nextDepartment is not null)
                {
                    var next = stages.FirstOrDefault(s => s.DepartmentCode == nextDepartment);
                    if (next is null)
                    {
                        next = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = nextDepartment, Status = "WAITING_ARRIVAL" };
                        db.Set<OperationsCaseStage>().Add(next);
                    }
                    else if (next.Status == "SKIPPED")
                    {
                        next.Status = "WAITING_ARRIVAL"; next.CompletedAtUtc = null; next.Version++;
                    }
                    OperationsAuditWriter.Case(db, operation.Id, next.Id, actor, "operations.destination.route.prepared",
                        new { country = oldDestinationCountry }, new { country = operation.DestinationCountryCode });
                }
            }
            var transit = stages.FirstOrDefault(s => s.DepartmentCode == "TRANSITO");
            var direct = OperationsTransportOwnership.Transport(operation) is ("ROAD" or "AIR") &&
                !await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id && l.Status != "CANCELLED", ct);
            if (transit is not null && direct && transit.Status is ("WAITING_ARRIVAL" or "PENDING"))
            {
                transit.Status = "SKIPPED"; transit.Version++;
                foreach (var assignment in await db.StageAssignments.Where(a => a.CaseStageId == transit.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct))
                    assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, operation.Id, transit.Id, actor, "operations.transit.not-applicable",
                    null, new { reason = "DIRECT_ORIGIN_TRANSPORT" });
            }
            else if (!direct && transit is not null && transit.Status == "SKIPPED")
            {
                transit.Status = "PENDING"; transit.CompletedAtUtc = null; transit.Version++;
                OperationsAuditWriter.Case(db, operation.Id, transit.Id, actor, "operations.transit.route.prepared",
                    null, new { transport = OperationsTransportOwnership.Transport(operation) });
            }
        }
        if (coverageChanged || explicitAssignment)
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                JsonSerializer.Serialize(new { caseId = operation.Id })));
        return null;
    }

    // Same capacity-weighted ordering and eligibility checks used by the existing stage pool.
    internal static async Task<Guid?> SelectTeamOperatorAsync(OperationsDbContext db, OperationsCase operation,
        Guid teamId, IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        var members = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == teamId &&
            m.Team.IsActive && m.Team.CompanyId == operation.CompanyId && m.IsAvailable && m.CapacityPoints > 0)
            .ToListAsync(ct);
        var load = await db.StageAssignments.AsNoTracking()
            .Where(a => a.ReleasedAtUtc == null && a.CaseStage.Case.CompanyId == operation.CompanyId &&
                a.CaseStage.Case.Status != "CANCELLED" &&
                a.CaseStage.Status != "COMPLETED" && a.CaseStage.Status != "SKIPPED")
            .GroupBy(a => a.UserId).Select(g => new { UserId = g.Key, Points = g.Sum(a => a.AssignedPoints) })
            .ToDictionaryAsync(a => a.UserId, a => a.Points, ct);
        foreach (var member in members.Where(m => !OperationsTeamResponsibility.IsLeadership(m.RoleCode))
            .OrderBy(m => (load.GetValueOrDefault(m.UserId) + operation.ComplexityPoints) / m.CapacityPoints)
            .ThenBy(m => m.UserId))
            if (await eligibility.GetRecipientAsync(member.UserId, ct) is not null) return member.UserId;
        return null;
    }

    private static async Task<bool> HasManualTeamAsync(OperationsDbContext db, Guid stageId, CancellationToken ct)
        => await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseStageId == stageId &&
            (a.ActionCode == ManuallyAssigned || a.ActionCode == Rerouted))
            .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.ActionCode).FirstOrDefaultAsync(ct) == ManuallyAssigned;

    internal static async Task<string?> AssignExplicitAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage stage, Guid actor, Guid? teamId, Guid? userId, bool mayAssign,
        IOperationsAssignmentEligibility eligibility, CancellationToken ct)
    {
        if (!mayAssign || stage.CaseId != operation.Id || stage.DepartmentCode == "APERTURAS" ||
            stage.Status is not ("READY" or "IN_PROGRESS")) return "FORBIDDEN";
        if (teamId is null || teamId == Guid.Empty || userId == Guid.Empty)
            return "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID";
        // The team editor supplies only a team; leave an existing assignment intact, otherwise
        // resolve the responsible operator using the pool instead of asking the user.
        if (userId is null)
        {
            userId = await db.StageAssignments.AsNoTracking().Where(a => a.CaseStageId == stage.Id &&
                a.TeamId == teamId && a.ReleasedAtUtc == null).Select(a => (Guid?)a.UserId).FirstOrDefaultAsync(ct)
                ?? await SelectTeamOperatorAsync(db, operation, teamId.Value, eligibility, ct);
        }
        if (userId is null ||
            !await db.TeamMembers.AsNoTracking().AnyAsync(m => m.TeamId == teamId.Value && m.UserId == userId.Value &&
                m.IsAvailable && m.CapacityPoints > 0 && m.RoleCode != "LOGISTICS_MANAGER" && m.RoleCode != "OPERATIONS_HEAD" && m.RoleCode != "ORIGIN_SUPERVISOR" && m.RoleCode != "FINANCE_HEAD" && m.Team.IsActive && m.Team.CompanyId == operation.CompanyId &&
                m.Team.DepartmentCode == stage.DepartmentCode, ct)) return "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID";
        var selectedTeam = await db.Teams.AsNoTracking().SingleAsync(t => t.Id == teamId.Value, ct);
        if (OperationsOriginRouting.IsLegacyTransitTeam(selectedTeam.DepartmentCode, selectedTeam.Name))
            return "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID";
        var recipient = await eligibility.GetRecipientAsync(userId.Value, ct);
        if (recipient is null) return "OPERATIONS_ORIGIN_ASSIGNMENT_INVALID";
        var active = await db.StageAssignments.Where(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null).ToListAsync(ct);
        if (active.Count == 1 && active[0].TeamId == teamId && active[0].UserId == userId) return null;
        var previous = stage.TeamId;
        foreach (var row in active) row.ReleasedAtUtc = DateTimeOffset.UtcNow;
        // Release the partial-unique-index row before inserting replacement.
        await db.SaveChangesAsync(ct);
        var assignment = new OperationsStageAssignment { CaseStageId = stage.Id, TeamId = teamId.Value,
            UserId = userId.Value, AssignedPoints = operation.ComplexityPoints, AssignedBy = actor };
        stage.TeamId = teamId; stage.Version++;
        db.StageAssignments.Add(assignment);
        // If an additional team becomes primary, retire its separate supporting association.
        foreach (var support in await db.CaseTeamAssociations.Where(a => a.CaseId == operation.Id &&
            a.TeamId == teamId.Value && a.ReleasedAtUtc == null).ToArrayAsync(ct))
        { support.ReleasedAtUtc = DateTimeOffset.UtcNow; support.ReleasedBy = actor; }
        var origin = stage.DepartmentCode == "COORDINACION_ORIGEN";
        db.OutboxMessages.Add(origin
            ? OperationsOutboxFactory.CreateOriginAssignedNotification(operation.Id, operation.Idtra, assignment.Id, assignment.UserId)
            : OperationsOutboxFactory.CreateWorkflowAssignedNotification(operation.Id, operation.Idtra, stage.DepartmentCode, assignment.Id, assignment.UserId));
        if (System.Net.Mail.MailAddress.TryCreate(recipient.Email, out var email))
            db.OutboxMessages.Add(origin
                ? OperationsOutboxFactory.CreateOriginAssignedNotification(operation.Id, operation.Idtra, assignment.Id, assignment.UserId, email.Address)
                : OperationsOutboxFactory.CreateWorkflowAssignedNotification(operation.Id, operation.Idtra, stage.DepartmentCode, assignment.Id, assignment.UserId, email.Address));
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor,
            origin ? ManuallyAssigned : "operations.stage.manually-assigned",
            new { teamId = previous, userIds = active.Select(x => x.UserId) }, new { teamId, userId });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create(origin ? "operations.origin.assigned.v1" : "operations.case.assigned.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, stageId = stage.Id, version = operation.Version + 1,
                teamId, assignedUserId = userId })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1", JsonSerializer.Serialize(new { caseId = operation.Id })));
        return null;
    }

    internal static async Task AssignPendingOriginAsync(HttpContext http, Guid caseId, Guid stageId, Guid actor, CancellationToken ct)
    {
        try
        {
            using var scope = http.RequestServices.CreateScope();
            await scope.ServiceProvider.GetRequiredService<AssignStageHandler>().HandleAsync(new AssignStageCommand(caseId, stageId, actor), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("OperationsRouteEdit")
                .LogError(ex, "Origin route assignment queued for retry {CaseId}", caseId);
        }
    }
}
