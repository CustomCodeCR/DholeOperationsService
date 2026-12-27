using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsCostAccess
{
    internal static async Task<(OperationsCostResponsibility.Stage[] Stages, DynamicRoutingSegment[] Segments)> LoadAsync(
        OperationsDbContext db, OperationsCase operation, HttpContext http, OperationsCaseAccess access, CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        var canWrite = OperationsCaseAccess.HasScope(http.User, "operations.cost.validate") &&
            operation.Status is not ("CANCELLED" or "COMPLETED") && actor.HasValue;
        var leadership = canWrite && await access.CanValidateAllCostsAsync(operation.Id, http.User, ct);
        var members = db.TeamMembers.AsNoTracking().Where(m => m.UserId == actor &&
            m.Team.CompanyId == operation.CompanyId && m.Team.IsActive);
        return await OperationsCostResponsibility.LoadAsync(db, operation, ct,
            async row => canWrite && row.Status is ("READY" or "IN_PROGRESS" or "COMPLETED") &&
                (leadership || await access.CanAccessRoutingStageAsync(row, http.User, false, ct) &&
                    await members.AnyAsync(m => m.TeamId == row.TeamId &&
                        (row.AssigneeId == actor || m.IsSupervisor && m.IsAvailable), ct)),
            async (row, kind) => canWrite && row.Status is ("READY" or "IN_PROGRESS" or "COMPLETED") &&
                (leadership || await access.CanReadStageInstanceAsync(operation.Id, row.Id, http.User, ct) &&
                    OperationsCaseAccess.HasScope(http.User, $"operations.{kind.ToLowerInvariant()}.update") &&
                    await members.AnyAsync(m => m.TeamId == row.TeamId, ct) &&
                    (row.Status == "COMPLETED" || await access.CanEditAssignedStageAsync(row.Id, http.User, ct))),
            async (row, country) => canWrite && (leadership ||
                OperationsCaseAccess.HasScope(http.User, "operations.destination.read") &&
                OperationsCaseAccess.HasScope(http.User, "operations.destination.update") &&
                (OperationsCaseAccess.HasScope(http.User, "operations.destination.all") ||
                    OperationsCaseAccess.HasScope(http.User, $"operations.destination.{country.ToLowerInvariant()}")) &&
                await members.AnyAsync(m => m.TeamId == row.TeamId && m.IsAvailable, ct)));
    }
}
