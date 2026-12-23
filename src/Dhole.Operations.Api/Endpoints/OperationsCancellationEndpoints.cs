using System.Security.Claims;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCancellationEndpoints
{
    public sealed record CancelRequest(string? Reason);
    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/cases/{id:guid}/cancel", async (Guid id, CancelRequest input,
            HttpContext http, OperationsDbContext db, OperationsCaseAccess access, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.CanCancelCase(http.User)) return Results.Forbid();
            var reason = input.Reason?.Trim();
            if (string.IsNullOrWhiteSpace(reason)) return Results.BadRequest(new { code = "OPERATIONS_CANCELLATION_REASON_REQUIRED" });
            var actor = OperationsCaseAccess.UserId(http.User)!.Value;
            var actorName = http.User.FindFirst("name")?.Value ?? http.User.FindFirst(ClaimTypes.Name)?.Value
                ?? http.User.FindFirst("preferred_username")?.Value ?? actor.ToString();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var cases = await db.Cases.FromSqlInterpolated($"SELECT * FROM operations.relational_read_operations_cases WHERE id = {id} FOR UPDATE").ToListAsync(ct);
            var record = cases.SingleOrDefault();
            if (record is null) return Results.NotFound();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) &&
                await access.ResolveCompanyIdAsync(http.User, ct) != record.CompanyId) return Results.Forbid();
            if (record.Status != "CANCELLED")
            {
                var previous = record.Status;
                var now = DateTimeOffset.UtcNow;
                record.Status = "CANCELLED";
                record.CancellationReason = reason;
                record.CancelledBy = actor;
                record.CancelledByName = actorName;
                record.CancelledAtUtc = now;
                record.UpdatedAtUtc = now;
                record.Version++;
                OperationsAuditWriter.Case(db, id, null, actor, "operations.case.cancelled",
                    new { status = previous }, new { status = record.Status, reason, actorId = actor, actorName, cancelledAtUtc = now });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = record.Version, status = record.Status })));
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Results.Ok(new { record.Id, record.Status, record.CancellationReason, record.CancelledBy,
                record.CancelledByName, record.CancelledAtUtc, record.Version });
        });
    }
}
