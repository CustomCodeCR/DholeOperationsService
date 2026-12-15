using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.MaritimeDocuments;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class HouseBillDocumentDraftEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record SaveRequest(long ExpectedCaseVersion, long ExpectedDraftVersion,
        HouseBillDocumentInputs? Inputs);

    internal static HouseBillDocumentInputs Read(OperationsHouseBillDraft? saved) =>
        saved is null ? new(null, null, null, null, null, null) :
            JsonSerializer.Deserialize<HouseBillDocumentInputs>(saved.PayloadJson, Json)
            ?? throw new InvalidOperationException("HBL_DRAFT_INVALID");

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapPut("/cases/{id:guid}/house-bill-draft", async (Guid id, SaveRequest input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (!bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) || !enabled ||
                actor is null || !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.create") ||
                !OperationsCaseAccess.HasScope(http.User, "dhole.operations.documents.view") ||
                !await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            if (input.ExpectedCaseVersion < 1 || input.ExpectedDraftVersion < 0 ||
                input.Inputs is null || !input.Inputs.IsValid())
                return Results.BadRequest(new { code = "OPERATIONS_HBL_DRAFT_INVALID" });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !HouseBillOperationalProjection.SupportsDirectMaritime(operation.ModalityCode, operation.OpeningDataJson))
                return Results.NotFound();
            var stage = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
            if (stage is null) return Results.Forbid();
            var saved = await db.HouseBillDrafts.SingleOrDefaultAsync(d => d.CaseId == id, ct);
            if (operation.Version != input.ExpectedCaseVersion || (saved?.Version ?? 0) != input.ExpectedDraftVersion)
                return Results.Conflict(new { code = "OPERATIONS_HBL_DRAFT_VERSION_CONFLICT",
                    caseVersion = operation.Version, draftVersion = saved?.Version ?? 0 });

            var before = Read(saved);
            var next = input.Inputs.Normalize();
            if (saved is not null && before == next)
            {
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, draftVersion = saved.Version, duplicate = true });
            }

            if (saved is null)
            {
                saved = new OperationsHouseBillDraft { CaseId = id };
                db.HouseBillDrafts.Add(saved);
            }
            else saved.Version++;
            saved.PayloadJson = JsonSerializer.Serialize(next, Json);
            saved.UpdatedBy = actor.Value;
            saved.UpdatedAtUtc = DateTimeOffset.UtcNow;
            operation.Version++;
            operation.UpdatedAtUtc = saved.UpdatedAtUtc;
            OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.house-bill.draft.updated",
                before, new { draftVersion = saved.Version, inputs = next });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id, version = operation.Version })));
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { code = "OPERATIONS_HBL_DRAFT_VERSION_CONFLICT" });
            }
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = id, caseVersion = operation.Version, draftVersion = saved.Version, duplicate = false });
        });
    }
}
