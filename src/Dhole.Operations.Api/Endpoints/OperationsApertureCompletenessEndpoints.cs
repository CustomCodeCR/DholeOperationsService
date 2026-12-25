using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>
/// Read-only PostgreSQL-backed completeness projection; never validates,
/// changes ownership, assigns a team, or rewrites an accepted QUO.
/// </summary>
public static class OperationsApertureCompletenessEndpoints
{
    public sealed record PreviewRequest(string Modality, Guid AccountId, JsonElement OpeningData, Guid? CaseId = null, Guid? CompanyId = null);

    public static IEndpointRouteBuilder MapOperationsApertureCompletenessEndpoints(
        this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        // Pure preview; no persistence, assignment or commercial mutation.
        api.MapPost("/apertures/drafts/completeness", async (PreviewRequest input, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, OperationsCrmAccountResolver crm, OperationsItineraryCatalog catalog, IConfiguration configuration, CancellationToken ct) =>
        {
            var accountId = input.AccountId;
            var manual = true;
            Guid? executive = null;
            OperationsCase? operation = null;
            var facts = OperationsApertureChecklistProjection.Facts.Empty;
            if (input.CaseId is Guid caseId)
            {
                if (!await access.CanReadAsync(caseId, http.User, ct)) return Results.Forbid();
                operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
                if (operation is null) return Results.NotFound();
                accountId = operation.AccountId;
                manual = operation.ApertureType == "MANUAL";
                executive = operation.ExecutiveUserId;
                facts = await ReadFactsAsync(db, caseId, operation.Idtra, manual, ct);
            }
            else if (!OperationsCaseAccess.HasScope(http.User, "operations.case.create")) return Results.Forbid();
            if (input.OpeningData.ValueKind != JsonValueKind.Object ||
                input.OpeningData.GetRawText().Length > 131072)
                return Results.BadRequest(new { code = "OPERATIONS_OPENING_DATA_INVALID" });
            if (input.CaseId is null && accountId != Guid.Empty)
            {
                var result = await crm.ResolveAsync(accountId, http.Request.Headers.Authorization.ToString(), ct);
                if (result.ErrorCode is not null && result.StatusCode >= 500)
                    return Results.Json(new { code = result.ErrorCode }, statusCode: result.StatusCode);
                executive = result.ExecutiveUserId;
            }
            var json = input.OpeningData.GetRawText();
            var company = operation?.CompanyId ?? await access.ResolveCompanyIdAsync(http.User, ct);
            if (operation is null && OperationsCaseAccess.IsSystemAdministrator(http.User))
                company = input.CompanyId ?? company;
            object? routing = null;
            if (company is Guid companyId && configuration.GetValue<bool>("OperationsRoutingExecution:Enabled") &&
                (input.CaseId is null || OperationsCaseAccess.UserId(http.User) is Guid actor &&
                    await OperationsCaseWorkspaceEndpoints.CanEditApertureAsync(input.CaseId.Value, actor, http, access, db, ct)))
            {
                operation ??= new OperationsCase { CompanyId = companyId };
                operation.ModalityCode = input.Modality;
                var opening = OperationsCargoMeasurements.Parse(json);
                var selection = opening["itinerarySelectionId"]?.ToString() ?? opening["sharedItineraryId"]?.ToString();
                if (input.CaseId is null && !string.IsNullOrWhiteSpace(selection) &&
                    (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read") ||
                     !await OperationsItinerarySelection.ApplyAsync(db, opening, selection, input.Modality.Trim().ToUpperInvariant(), companyId, ct)))
                    return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_CASE_NOT_ELIGIBLE" });
                operation.OpeningDataJson = opening.ToJsonString();
                routing = OperationsOpeningRouting.Project(await OperationsOpeningRouting.ResolveAsync(db, catalog, operation,
                    http.Request.Headers.Authorization.ToString(), ct, draft: input.CaseId is null));
            }
            http.Response.Headers.CacheControl = "private, no-store";
            var fields = OperationsOpeningDraftValidator.EvaluateCase(input.Modality, json, accountId, manual).ToList();
            fields.Add(new("executiveUserId", executive.HasValue && executive.Value != Guid.Empty ? "CONFIRMADO" : "PENDIENTE_BLOQUEANTE", "CRM determines the responsible executive"));
            var missingFields = fields.Where(x => x.CompletionStatus == "PENDIENTE_BLOQUEANTE")
                .Select(x => x.FieldCode).ToArray();
            return Results.Ok(new { fields, missingFields, canPassFieldValidation = missingFields.Length == 0,
                routing, checklist = OperationsApertureChecklistProjection.Build(fields, json, facts) });
        });
        api.MapGet("/cases/{id:guid}/aperture/completeness", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, OperationsItineraryCatalog catalog, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.apertures.view-completeness")) return Results.Forbid();
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var record = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (record is null) return Results.NotFound();
            var fields = OperationsOpeningDraftValidator.EvaluateCase(
                record.ModalityCode, record.OpeningDataJson, record.AccountId, record.ApertureType == "MANUAL").ToList();
            fields.Add(new("executiveUserId", record.ExecutiveUserId != Guid.Empty ? "CONFIRMADO" : "PENDIENTE_BLOQUEANTE", "CRM determines the responsible executive"));
            var missingFields = fields.Where(x => x.CompletionStatus == "PENDIENTE_BLOQUEANTE")
                .Select(x => x.FieldCode).ToArray();
            var facts = await ReadFactsAsync(db, id, record.Idtra, record.ApertureType == "MANUAL", ct);
            object? routing = null;
            if (configuration.GetValue<bool>("OperationsRoutingExecution:Enabled"))
            {
                var execution = await db.RoutingExecutions.AsNoTracking().SingleOrDefaultAsync(r => r.CaseId == id, ct);
                var owner = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == id &&
                    (s.State == "READY" || s.State == "PENDING"))
                    .OrderBy(s => s.Sequence).Select(s => new { s.TeamId,
                        TeamName = db.Teams.Where(t => t.Id == s.TeamId).Select(t => t.Name).FirstOrDefault() }).FirstOrDefaultAsync(ct);
                if (owner is not null && (execution!.State != "PREPARED" || await OperationsRoutingExecutionStore.CurrentAsync(db, record, execution, ct)))
                    routing = owner;
                else if (execution is not null)
                    routing = new { reviewReasons = new[] { "ROUTING_PLAN_REVIEW_REQUIRED" } };
                else
                {
                    var legacy = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id &&
                        s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status != "SKIPPED")
                        .Select(s => new { s.TeamId, TeamName = db.Teams.Where(t => t.Id == s.TeamId)
                            .Select(t => t.Name).FirstOrDefault() }).SingleOrDefaultAsync(ct);
                    routing = legacy ?? OperationsOpeningRouting.Project(await OperationsOpeningRouting.ResolveAsync(db, catalog, record,
                        http.Request.Headers.Authorization.ToString(), ct));
                }
            }
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = record.Id, record.ApertureType,
                record.Status, record.Version, fields, missingFields, routing,
                canPassFieldValidation = missingFields.Length == 0,
                checklist = OperationsApertureChecklistProjection.Build(fields, record.OpeningDataJson, facts) });
        });
        api.MapGet("/cases/{id:guid}/aperture/draft", async (
            Guid id, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.apertures.view-draft")) return Results.Forbid();
            if (!await access.CanReadAsync(id, http.User, ct)) return Results.Forbid();
            var record = await db.Cases.AsNoTracking().Where(x => x.Id == id)
                .Select(x => new { x.Id, x.Status, x.Version, x.OpeningDataJson,
                    x.UpdatedAtUtc, x.ModalityCode, x.Priority, x.ComplexityPoints,
                    x.OriginCountryCode, x.DestinationCountryCode })
                .SingleOrDefaultAsync(ct);
            return record is null ? Results.NotFound() : Results.Ok(record);
        });
        return app;
    }

    private static async Task<OperationsApertureChecklistProjection.Facts> ReadFactsAsync(
        OperationsDbContext db, Guid caseId, string? idtra, bool manual, CancellationToken ct)
    {
        var stages = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == caseId)
            .Select(s => new { s.Id, s.DepartmentCode, s.Status }).ToArrayAsync(ct);
        var origins = stages.Where(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status != "SKIPPED").Select(s => s.Id).ToArray();
        var validated = stages.Any(s => s.DepartmentCode == "APERTURAS" &&
            (s.Status == "COMPLETED" || (manual && s.Status == "SKIPPED")));
        var assigned = origins.Length > 0 && await db.StageAssignments.AsNoTracking()
            .AnyAsync(a => origins.Contains(a.CaseStageId), ct) ||
            await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == caseId && s.State == "READY" && s.AssigneeId != null, ct);
        return new(true, !string.IsNullOrWhiteSpace(idtra), validated, assigned, validated && assigned);
    }
}
