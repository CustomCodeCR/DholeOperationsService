using System.Data;
using System.Text.Json;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Durable internal reminder to issue the arrival notice; not proof of external delivery.</summary>
public static class OperationsArrivalNoticeReminder
{
    public const string Action = "operations.transit.arrival-notice.reminder.queued";
    public static async Task QueueAsync(OperationsDbContext db, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var lockKey = "operations-collaboration:" + id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id && c.Status != "COMPLETED" && c.Status != "CANCELLED", ct);
        var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == id && s.DepartmentCode == "TRANSITO" &&
            (s.Status == "READY" || s.Status == "IN_PROGRESS"), ct);
        if (operation is null || stage is null) return;
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct);
        var targets = OperationsArrivalNoticePolicy.Targets(operation, TransitTracking.Read(stage.TransitTrackingJson), legs)
            .Where(t => OperationsArrivalNoticePolicy.IsDue(t, OperationsArrivalNoticePolicy.Today(now))).ToArray();
        if (targets.Length == 0) return;
        var recipients = await db.StageAssignments.AsNoTracking().Where(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null &&
            a.UserId != Guid.Empty && a.TeamId == stage.TeamId &&
            db.Teams.Any(t => t.Id == a.TeamId && t.IsActive && t.CompanyId == operation.CompanyId && t.DepartmentCode == "TRANSITO") &&
            db.TeamMembers.Any(m => m.TeamId == a.TeamId && m.UserId == a.UserId)).Select(a => a.UserId).Distinct().ToArrayAsync(ct);
        if (recipients.Length == 0) return;
        var history = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseStageId == stage.Id && a.ActionCode == Action)
            .Select(a => a.AfterJson).ToArrayAsync(ct);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in history)
        {
            if (json is null) continue;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("noticeKey", out var key) && key.GetString() is string value) keys.Add(value);
        }
        foreach (var target in targets)
        foreach (var recipient in recipients)
        {
            var key = OperationsArrivalNoticePolicy.Key(id, target, recipient);
            if (!keys.Add(key)) continue;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(OperationsOutboxFactory.NotificationRequested, JsonSerializer.Serialize(new
            {
                notificationType = "operations.transit.arrival-notice.due", channel = "System",
                entityType = "OperationsCase", entityId = id.ToString("D"),
                subject = $"Emitir aviso de arribo: {operation.Idtra}",
                body = $"El ETA marítimo de {operation.Idtra}{(target.Sequence.HasValue ? $" (tramo {target.Sequence})" : "")} es {target.Eta:dd/MM/yyyy}. El aviso corresponde desde el {target.Due:dd/MM/yyyy}. Verifique y emita el aviso al destinatario autorizado.",
                idempotencyKey = key, recipients = new[] { new { userId = recipient.ToString("D"), address = (string?)null } },
                payload = new { caseId = id, operation.Idtra, legId = target.LegId, eta = target.Eta, due = target.Due, route = $"/operations/cases/{id:D}" }
            })));
            OperationsAuditWriter.Case(db, id, stage.Id, Guid.Empty, Action, null,
                new { noticeKey = key, target.LegId, target.Eta, target.Due, recipient, externalNoticeSent = false });
        }
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
}
