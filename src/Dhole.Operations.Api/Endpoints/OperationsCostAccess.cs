using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsCostAccess
{
    internal static Task<(OperationsCostResponsibility.Stage[] Stages, DynamicRoutingSegment[] Segments)> LoadAsync(
        OperationsDbContext db, OperationsCase operation, HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        var canWrite = OperationsCaseAccess.HasScope(http.User, "operations.cost.validate") &&
            operation.Status is not ("CANCELLED" or "COMPLETED") && actor.HasValue;
        Task<bool> OwnsTeam(Guid? team) => db.TeamMembers.AsNoTracking().AnyAsync(m =>
            m.TeamId == team && m.UserId == actor &&
            m.Team.CompanyId == operation.CompanyId && m.Team.IsActive && m.IsAvailable, ct);
        return OperationsCostResponsibility.LoadAsync(db, operation, ct,
            async row => canWrite && await OwnsTeam(row.TeamId) &&
                (await OperationsRoutingExecutionEndpoints.CanStageAsync(http, db, access, operation, row, true, ct) ||
                    row.State == "COMPLETED" &&
                    await OperationsRoutingExecutionEndpoints.CanStageAsync(http, db, access, operation, row, false, ct) &&
                    OperationsCaseAccess.HasScope(http.User, row.Kind == "ORIGIN" ? "operations.origin.update" :
                        row.Kind is "TRANSIT" or "REGIONAL" ? "operations.transit.update" : "operations.destination.update")),
            async (row, kind) => canWrite && OperationsCaseAccess.HasScope(http.User, $"operations.{kind.ToLowerInvariant()}.update") &&
                await OwnsTeam(row.TeamId) && await access.CanReadStageInstanceAsync(operation.Id, row.Id, http.User, ct) &&
                (row.Status == "COMPLETED" || await access.CanEditAssignedStageAsync(row.Id, http.User, ct)));
    }
}
