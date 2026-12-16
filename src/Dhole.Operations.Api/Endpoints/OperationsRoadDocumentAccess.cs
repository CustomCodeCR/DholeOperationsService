using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

// Documentation is transversal. A planned UI checklist is not a persisted stage.
// Reuse real stage ownership and document-upload authorization; never synthesize
// assignments, advance a checklist or grant access to another case.
public static class OperationsRoadDocumentAccess
{
    public static async Task<OperationsCaseStage?> EditOwnerAsync(Guid caseId, ClaimsPrincipal user,
        OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!OperationsCaseAccess.HasScope(user, "operations.document.upload") ||
            !await access.CanReadAsync(caseId, user, ct)) return null;
        var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (operation is null || operation.Status is "COMPLETED" or "CANCELLED") return null;
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId).ToArrayAsync(ct);
        // Prefer a real Documentation owner, otherwise retain the actor's authorized active owner.
        var candidates = stages.AsEnumerable();
        foreach (var stage in candidates.OrderBy(s => s.DepartmentCode == "DOCUMENTACION" ? 0 : s.DepartmentCode == "COORDINACION_ORIGEN" ? 1 : 2).ThenBy(s => s.Id))
            if (OperationsDocumentPolicy.CanRegister(caseId, stage.CaseId, stage.DepartmentCode, stage.Status, operation.Status, "LOADING_ORDER") &&
                await access.CanEditDocumentOwnerAsync(stage.Id, user, ct))
                return stage;
        return null;
    }

    public static async Task<bool> CanReadAsync(Guid caseId, ClaimsPrincipal user, OperationsCaseAccess access,
        OperationsDbContext db, CancellationToken ct)
    {
        return await access.CanReadAsync(caseId, user, ct);
    }
}
