using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsCustomerChangeEndpoints
{
    public static IEndpointRouteBuilder MapOperationsCustomerChangeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPatch("/api/operations/cases/{id:guid}/customer", ChangeAsync).RequireAuthorization();
        return app;
    }

    public sealed record ChangeRequest(Guid AccountId, Guid? DivisionId, string Reason, long ExpectedVersion);

    private static async Task<IResult> ChangeAsync(Guid id, ChangeRequest input, HttpContext http,
        OperationsCaseAccess access, OperationsDbContext db, OperationsCrmAccountResolver crm,
        CancellationToken ct)
    {
        var actor = OperationsCaseAccess.UserId(http.User);
        var accountScope = OperationsCaseAccess.HasScope(http.User, OperationsCustomerChangePolicy.AccountScope);
        var divisionScope = OperationsCaseAccess.HasScope(http.User, OperationsCustomerChangePolicy.DivisionScope);
        if (actor is null || (!accountScope && !divisionScope) || !await access.CanReadAsync(id, http.User, ct))
            return Results.Forbid();
        var command = new ChangeOperationCaseCustomerCommand(id, input.AccountId, input.DivisionId, input.Reason, input.ExpectedVersion);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var linkLock = "operations-quote-link:" + id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({linkLock}, 0));", ct);
        await OperationsStageChecklistGate.LockAsync(db, id, ct);
        if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
        var operation = await db.Cases.SingleOrDefaultAsync(c => c.Id == command.CaseId, ct);
        if (operation is null) return Results.NotFound();
        var failure = OperationsCustomerChangePolicy.Validate(operation, command.AccountId, command.DivisionId,
            command.Reason, command.ExpectedVersion, accountScope, divisionScope);
        if (failure == "FORBIDDEN") return Results.Forbid();
        if (failure is "OPERATIONS_CASE_VERSION_CONFLICT" or "OPERATIONS_CASE_CLOSED")
            return Results.Conflict(new { code = failure, currentVersion = operation.Version });
        if (failure is not null) return Results.BadRequest(new { code = failure });

        if (operation.AccountId != command.AccountId && await db.CaseQuoteLinks.AsNoTracking().AnyAsync(link =>
            link.CaseId == id && (link.Status == "PENDING_LINK" || link.Status == "PENDING_ACCEPTED_LINK" ||
                link.Status == "PENDING_REPLACEMENT" || link.Status == "PENDING_OPERATIONAL" ||
                link.Status == "PENDING_OPERATIONAL_UNLINK" || link.Status == "PENDING_INDIVIDUAL_UNLINK"), ct))
            return Results.Conflict(new { code = "QUOTE_LINK_IN_PROGRESS" });

        // CRM checks active account, division ownership/activity and current user grant.
        var verified = await crm.VerifyCustomerAsync(command.AccountId, command.DivisionId,
            http.Request.Headers.Authorization.ToString(), ct);
        if (verified.Identity is not { } identity)
            return Results.Json(new { code = verified.ErrorCode }, statusCode: verified.StatusCode);
        var old = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var before = new { operation.Idtra, operation.AccountId, accountName = old["clientName"]?.ToString(),
            divisionId = OperationsCustomerChangePolicy.Division(old), divisionName = old["crmDivisionName"]?.ToString(),
            contacts = old["contactIds"], operation.Version };
        var correlation = Guid.NewGuid().ToString("D");
        OperationsCustomerChangePolicy.Apply(operation, identity.AccountId, identity.AccountName,
            identity.DivisionId, identity.DivisionName, identity.ContactIds);
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        var updated = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        OperationsAuditWriter.Case(db, id, null, actor.Value, "operations.case.customer.changed", before,
            new { operation.Idtra, operation.AccountId, identity.AccountName, identity.DivisionId, identity.DivisionName,
                contacts = updated["contactIds"], operation.Version, reason = command.Reason.Trim(),
                occurredAtUtc = operation.UpdatedAtUtc, correlationId = correlation });
        await OperationsDiscrepancyDecisions.RecordChangesAsync(db, operation, actor.Value, "APERTURAS", null, null,
            http.User, ct, reason: command.Reason.Trim());
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.customer.changed.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version }), correlation));
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = id, version = operation.Version }), correlation));
        try { await db.SaveChangesAsync(ct); await tx.CommitAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" }); }
        return Results.Ok(new { operation.Id, operation.AccountId, identity.AccountName, identity.DivisionId,
            identity.DivisionName, operation.Version, operation.UpdatedAtUtc });
    }
}
