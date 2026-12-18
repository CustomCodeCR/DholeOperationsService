using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsCaseTeamAssociationEndpoints
{
    public sealed record TeamSelection(Guid TeamId, Guid? UserId = null);
    public sealed record ReplaceRequest(long ExpectedVersion, TeamSelection[] Teams);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{id:guid}/associated-teams", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            return Results.Ok(await ProjectAsync(id, db, access, http, ct));
        });
        api.MapPut("/cases/{id:guid}/associated-teams", async (Guid id, ReplaceRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, IOperationsAssignmentEligibility eligibility, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !await access.CanManageCaseTeamsAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedVersion < 1 || input.Teams is null || input.Teams.Length > 40 ||
                input.Teams.Any(x => x is null || x.TeamId == Guid.Empty || x.UserId == Guid.Empty) ||
                input.Teams.Select(x => x.TeamId).Distinct().Count() != input.Teams.Length)
                return Results.BadRequest(new { code = "OPERATIONS_ASSOCIATED_TEAM_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Preserve the pool-before-case lock order used by stage assignment workers.
            var company = await db.Cases.AsNoTracking().Where(c => c.Id == id)
                .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(ct);
            if (!company.HasValue) return Results.NotFound();
            var teamIds = input.Teams.Select(x => x.TeamId).ToArray();
            var departments = await db.Teams.AsNoTracking().Where(t => teamIds.Contains(t.Id) && t.CompanyId == company.Value)
                .Select(t => t.DepartmentCode).Distinct().ToArrayAsync(ct);
            foreach (var department in departments.OrderBy(x => x, StringComparer.Ordinal))
            {
                var assignmentLock = company.Value.ToString("N") + ":" + department;
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({assignmentLock}, 0));", ct);
            }
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            if (!await access.CanManageCaseTeamsAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || operation.Status is ("COMPLETED" or "CANCELLED")) return Results.Forbid();
            if (operation.Version != input.ExpectedVersion)
                return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT", currentVersion = operation.Version });

            var active = await db.CaseTeamAssociations.Where(a => a.CaseId == id && a.ReleasedAtUtc == null).ToListAsync(ct);
            var primaryTeams = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.Status != "SKIPPED" &&
                s.Status != "COMPLETED" && s.TeamId.HasValue).Select(s => s.TeamId!.Value).ToArrayAsync(ct);
            var resolved = new List<(Guid TeamId, Guid UserId)>();
            foreach (var item in input.Teams)
            {
                var existing = active.SingleOrDefault(a => a.TeamId == item.TeamId);
                if (existing is null && (primaryTeams.Contains(item.TeamId) || !await db.Teams.AsNoTracking().AnyAsync(t =>
                    t.Id == item.TeamId && t.CompanyId == operation.CompanyId && t.IsActive, ct)))
                    return Results.BadRequest(new { code = "OPERATIONS_ASSOCIATED_TEAM_INVALID", teamId = item.TeamId });
                var user = existing?.UserId ?? await OperationsRouteEditCoordinator.SelectTeamOperatorAsync(
                    db, operation, item.TeamId, eligibility, ct);
                if (user is null)
                    return Results.BadRequest(new { code = "OPERATIONS_ASSOCIATED_TEAM_NO_AVAILABLE_OPERATOR", teamId = item.TeamId });
                resolved.Add((item.TeamId, user.Value));
            }

            var unchanged = active.Count == resolved.Count &&
                active.All(a => resolved.Any(x => x.TeamId == a.TeamId && x.UserId == a.UserId));
            if (unchanged) return Results.Ok(await ProjectAsync(id, db, access, http, ct));
            var now = DateTimeOffset.UtcNow;
            var before = active.Select(a => new { a.TeamId, a.UserId }).ToArray();
            foreach (var row in active.Where(a => !resolved.Any(x => x.TeamId == a.TeamId && x.UserId == a.UserId)))
            {
                row.ReleasedAtUtc = now; row.ReleasedBy = actor.Value;
            }
            try
            {
                // Release the unique active team rows first; the transaction preserves old assignments.
                await db.SaveChangesAsync(ct);
                foreach (var item in resolved.Where(x => !active.Any(a => a.ReleasedAtUtc == null &&
                    a.TeamId == x.TeamId && a.UserId == x.UserId)))
                {
                    var row = new OperationsCaseTeamAssociation { CaseId = id, TeamId = item.TeamId,
                        UserId = item.UserId, AssignedBy = actor.Value, AssignedAtUtc = now };
                    db.CaseTeamAssociations.Add(row);
                    db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowAssignedNotification(id, operation.Idtra,
                        "EQUIPO_DE_APOYO", row.Id, row.UserId));
                }
                operation.Version++; operation.UpdatedAtUtc = now;
                OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.case.associated-teams.updated",
                    before, resolved.Select(x => new { x.TeamId, x.UserId }));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                    JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id })));
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
            return Results.Ok(await ProjectAsync(id, db, access, http, ct));
        });
    }

    private static async Task<object> ProjectAsync(Guid id, OperationsDbContext db, OperationsCaseAccess access,
        HttpContext http, CancellationToken ct)
    {
        var version = await db.Cases.AsNoTracking().Where(c => c.Id == id).Select(c => c.Version).SingleAsync(ct);
        var teams = await db.CaseTeamAssociations.AsNoTracking().Where(a => a.CaseId == id && a.ReleasedAtUtc == null)
            .OrderBy(a => a.Team.Name)
            .Select(a => new { a.TeamId, a.UserId, teamName = a.Team.Name, departmentCode = a.Team.DepartmentCode,
                teamActive = a.Team.IsActive, a.AssignedAtUtc }).ToArrayAsync(ct);
        return new { caseId = id, version, teams, canManage = await access.CanManageCaseTeamsAsync(id, http.User, ct) };
    }
}
