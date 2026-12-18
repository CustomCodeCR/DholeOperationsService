using System.Data;
using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Durable handoffs share the collaboration lock and assignment pool.
/// No estimated date, commercial service, or historical actual is invented.</summary>
public static class OperationsPanamaHandoff
{
    private static bool Active(string status) => status is "PENDING" or "READY" or "IN_PROGRESS";
    private static bool Queueable(string status) => status is "WAITING_ARRIVAL" or "PENDING" or "READY" or "IN_PROGRESS";
    private static void Queue(OperationsDbContext db, OperationsCase operation, OperationsCaseStage stage, Guid actor, Guid legId, DateTimeOffset now)
    {
        stage.Status = "PENDING"; stage.CompletedAtUtc = null; stage.Version++;
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.workflow.stage.queued", null,
            new { stage.DepartmentCode, legId, stage.Version, automatic = true, at = now });
    }
    private static async Task CloseAsync(OperationsDbContext db, OperationsCaseStage stage, DateTimeOffset now, CancellationToken ct)
    {
        stage.Status = "COMPLETED"; stage.CompletedAtUtc = now; stage.Version++;
        foreach (var assignment in await db.StageAssignments.Where(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null).ToArrayAsync(ct))
            assignment.ReleasedAtUtc = now;
    }

    public static async Task<bool> ApplyAsync(OperationsDbContext db, OperationsCase operation,
        OperationsPanamaHandoffPolicy.Connection route, IReadOnlyCollection<OperationsCaseStage> stages,
        Guid actor, DateTimeOffset now, CancellationToken ct)
    {
        if (actor == Guid.Empty || !OperationsPanamaHandoffPolicy.Arrived(route.Entry, now) ||
            operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA") ||
            route.Road.ToCountryCode != operation.DestinationCountryCode) return false;
        var transit = stages.SingleOrDefault(s => s.Id == route.Entry.TransitStageId && s.DepartmentCode == "TRANSITO");
        var panama = stages.SingleOrDefault(s => s.Id == route.Entry.DestinationStageId && s.DepartmentCode == "PANAMA");
        var final = stages.SingleOrDefault(s => s.Id == route.Road.DestinationStageId &&
            s.DepartmentCode == OperationsItineraryPolicy.DestinationDepartment(route.Road.ToCountryCode));
        if (transit is null || panama is null || final is null ||
            (transit.Status != "COMPLETED" && !Active(transit.Status)) ||
            (!Queueable(panama.Status) && panama.Status != "COMPLETED") ||
            !await db.CaseServiceLines.AnyAsync(s => s.Id == route.Entry.DestinationServiceLineId &&
                s.CaseId == operation.Id && !s.RequiresPricingReview, ct)) return false;
        var roadArrived = OperationsPanamaHandoffPolicy.Arrived(route.Road, now);
        if (roadArrived && (route.Entry.DestinationExecutionJson == null || !Queueable(final.Status) && final.Status != "COMPLETED")) return false;
        if (!roadArrived && panama.Status == "COMPLETED" && route.Entry.DestinationExecutionJson == null) return false;
        if (!roadArrived && final.Status != "WAITING_ARRIVAL") return false;
        var changed = false;
        if (transit.Status != "COMPLETED")
        {
            await CloseAsync(db, transit, now, ct);
            OperationsAuditWriter.Case(db, operation.Id, transit.Id, actor, "operations.transit.destination.transferred", null,
                new { destinationStageId = panama.Id, department = "PANAMA", legId = route.Entry.Id, automatic = true });
            changed = true;
        }
        // Reconcile only the transfer fact even for historical already-closed Transit.
        // A confirmed arrival and validated receiver are required before this mutation.
        foreach (var task in await db.CaseTasks.Where(t => t.CaseId == operation.Id && t.CaseStageId == transit.Id &&
            t.RuleCode == "TRANSIT_2027_DESTINATION_HANDOVER" && (t.OwnerTeamId == null || t.OwnerTeamId == transit.TeamId) &&
            (t.Status == "PENDING" || t.Status == "IN_PROGRESS")).ToArrayAsync(ct))
        {
            task.Status = "COMPLETED"; task.CompletedBy = actor; task.CompletedAtUtc = now;
            task.CompletionSource = "AUTOMATIC"; task.UpdatedAtUtc = now; task.Version++;
            OperationsAuditWriter.Case(db, operation.Id, transit.Id, actor, "operations.checklist.automatically-completed", null,
                new { task.Id, task.RuleCode, source = "PANAMA_ACTUAL_ARRIVAL" });
            changed = true;
        }
        if (!roadArrived)
        {
            if (panama.Status is "WAITING_ARRIVAL" or "COMPLETED")
            {
                Queue(db, operation, panama, actor, route.Entry.Id, now);
                changed = true;
            }
        }
        else
        {
            if (panama.Status != "COMPLETED")
            {
                await CloseAsync(db, panama, now, ct);
                OperationsAuditWriter.Case(db, operation.Id, panama.Id, actor, "operations.panama.destination.transferred", null,
                    new { destinationStageId = final.Id, department = final.DepartmentCode, legId = route.Road.Id, automatic = true });
                changed = true;
            }
            if (final.Status == "WAITING_ARRIVAL")
            {
                Queue(db, operation, final, actor, route.Road.Id, now);
                changed = true;
            }
        }
        return changed;
    }

    public static async Task<bool> RepairAsync(OperationsDbContext db, Guid caseId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var key = "operations-collaboration:" + caseId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (operation is null || operation.Status is not ("ACTIVE" or "OPEN" or "APERTURA_VALIDADA")) return false;
        var legs = await db.ItineraryLegs.Where(l => l.CaseId == caseId && l.Status != "CANCELLED").ToArrayAsync(ct);
        var route = OperationsPanamaHandoffPolicy.Route(legs);
        var now = DateTimeOffset.UtcNow;
        if (route is null || !OperationsPanamaHandoffPolicy.Arrived(route.Entry, now)) return false;
        var stages = await db.CaseStages.Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        var transit = stages.SingleOrDefault(s => s.Id == route.Entry.TransitStageId);
        if (transit is null || (!Active(transit.Status) && transit.Status != "COMPLETED")) return false;
        var confirmed = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseId == caseId &&
            (a.CaseStageId == transit.Id || a.CaseStageId == route.Entry.DestinationStageId) && a.ActionCode == "operations.itinerary.actual.confirmed" &&
            a.ActorUserId != null && a.ActorUserId != Guid.Empty).OrderByDescending(a => a.OccurredAtUtc).ToArrayAsync(ct);
        var targetLeg = OperationsPanamaHandoffPolicy.Arrived(route.Road, now) ? route.Road.Id : route.Entry.Id;
        var receipt = confirmed.FirstOrDefault(a => MatchesArrival(a.AfterJson, targetLeg));
        if (receipt?.ActorUserId is not Guid actor) return false;
        // Do not detach historical pending transition tasks before resolving the actual handoff.
        if (!await ApplyAsync(db, operation, route, stages, actor, now, ct)) return false;
        await db.SaveChangesAsync(ct);
        await OperationsChecklistSynchronizer.ReconcileAsync(db, caseId, ct);
        operation.Version++; operation.UpdatedAtUtc = now;
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId, version = operation.Version, status = operation.Status })));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1", JsonSerializer.Serialize(new { caseId })));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private static bool MatchesArrival(string? json, Guid legId)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var data = JsonDocument.Parse(json);
            return data.RootElement.TryGetProperty("legId", out var leg) && leg.TryGetGuid(out var id) && id == legId &&
                data.RootElement.TryGetProperty("Kind", out var kind) && kind.GetString() == "ARRIVAL";
        }
        catch (JsonException) { return false; }
    }
}
