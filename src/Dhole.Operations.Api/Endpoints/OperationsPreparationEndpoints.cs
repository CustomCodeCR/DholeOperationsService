using Dhole.Operations.Application.Cases;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Services;
using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>First functional v1.2 backend slice. No carrier calls or human-account provisioning.</summary>
public static class OperationsPreparationEndpoints
{
    internal static async Task AssignQueuedReceiversAsync(Guid id, HttpContext http, OperationsDbContext db, CancellationToken ct)
    {
        var pending = await db.CaseStages.AsNoTracking()
            .Where(stage => stage.CaseId == id && stage.Status == "PENDING" &&
                !db.StageAssignments.Any(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null))
            .OrderBy(stage => stage.DepartmentCode).ThenBy(stage => stage.Id)
            .Select(stage => new
            {
                stage.Id,
                Actor = db.CaseAuditEntries.Where(entry => entry.CaseId == id && stage.Id == entry.CaseStageId &&
                    entry.ActorUserId != null && (entry.ActionCode == "operations.workflow.stage.queued" ||
                    entry.ActionCode == "operations.origin.fcl.transit.queued" || entry.ActionCode == "operations.origin.lcl.transit.queued" ||
                    entry.ActionCode == "operations.origin.road.transit.queued" || entry.ActionCode == "operations.origin.air.transit.queued"))
                    .OrderByDescending(entry => entry.OccurredAtUtc).ThenByDescending(entry => entry.Id)
                    .Select(entry => entry.ActorUserId).FirstOrDefault()
            })
            .Where(stage => stage.Actor != null && stage.Actor != Guid.Empty).ToArrayAsync(ct);
        if (pending.Length == 0) return;
        var handler = http.RequestServices.GetRequiredService<AssignStageHandler>();
        foreach (var stage in pending)
            await handler.HandleAsync(new AssignStageCommand(id, stage.Id, stage.Actor!.Value), ct);
    }

    public sealed record NewCarrierConnection(Guid CompanyId, string CarrierCode, string Environment, Guid? SrmProviderId);
    public sealed record ConfirmDeparture(long ExpectedVersion, Guid EventId, DateTimeOffset ActualDepartureAtUtc, Guid? EvidenceStorageFileId, string? ActualDepartureDate = null);
    public sealed record CreateInternalNote(string Body);

    public static IEndpointRouteBuilder MapOperationsPreparationEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();

        api.MapGet("/carrier-connections", async (HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.carrier.connection.read"))
                return Results.Forbid();
            var company = OperationsCaseAccess.CompanyId(http.User);
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && company is null) return Results.Forbid();
            var query = db.CarrierConnections.AsNoTracking();
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User)) query = query.Where(x => x.CompanyId == company);
            var connections = await query.OrderBy(x => x.CarrierCode).ThenBy(x => x.CreatedAtUtc)
                .Select(x => new { x.Id, x.CompanyId, x.CarrierCode, x.SrmProviderId,
                    x.Environment, x.Status, x.LastValidatedAtUtc, x.CreatedAtUtc,
                    Capabilities = x.Capabilities.Select(c => new { c.ProductCode, c.CapabilityCode,
                        c.Status, c.ApiVersion, c.VerifiedAtUtc }) })
                .ToArrayAsync(ct);
            return Results.Ok(connections);
        });

        api.MapPost("/carrier-connections", async (NewCarrierConnection input,
            HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.carrier.connection.manage") ||
                (!OperationsCaseAccess.IsSystemAdministrator(http.User) && OperationsCaseAccess.CompanyId(http.User) != input.CompanyId))
                return Results.Forbid();
            var carrier = input.CarrierCode?.Trim().ToUpperInvariant();
            var environment = input.Environment?.Trim().ToUpperInvariant();
            if (input.CompanyId == Guid.Empty || !OperationsCarrierCodes.IsKnown(carrier) ||
                environment is not ("UAT" or "PRODUCTION") ||
                input.SrmProviderId == Guid.Empty)
                return Results.BadRequest(new { code = "CARRIER_CONNECTION_INVALID" });
            var connection = new OperationsCarrierConnection
            {
                CompanyId = input.CompanyId, CarrierCode = carrier!, Environment = environment!,
                SrmProviderId = input.SrmProviderId, Status = "REQUESTED"
            };
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null) return Results.Forbid();
            db.CarrierConnections.Add(connection);
            OperationsAuditWriter.Entity(db, "OperationsCarrierConnection", connection.Id,
                actor.Value, "operations.carrier.connection.requested", null,
                new { connection.CompanyId, connection.CarrierCode, connection.Environment, connection.SrmProviderId });
            await db.SaveChangesAsync(ct);
            // Never return ACTIVE, grant scopes, issue credentials or call carriers on registration.
            return Results.Created($"/api/operations/carrier-connections/{connection.Id}",
                new { connection.Id, connection.CarrierCode, connection.Environment, connection.Status });
        });

        api.MapGet("/carriers/{carrierCode}/capabilities", async (string carrierCode,
            HttpContext http, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.carrier.connection.read"))
                return Results.Forbid();
            var company = OperationsCaseAccess.CompanyId(http.User);
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User) && company is null) return Results.Forbid();
            var code = carrierCode.Trim().ToUpperInvariant();
            if (!OperationsCarrierCodes.IsKnown(code)) return Results.NotFound();
            var query = db.CarrierConnections.AsNoTracking().Where(x => x.CarrierCode == code);
            if (!OperationsCaseAccess.IsSystemAdministrator(http.User)) query = query.Where(x => x.CompanyId == company);
            var entries = await query.Select(x => new { x.Id, x.CompanyId, x.Environment,
                x.Status, x.LastValidatedAtUtc, Capabilities = x.Capabilities.Select(c =>
                    new { c.ProductCode, c.CapabilityCode, c.Status, c.ApiVersion, c.VerifiedAtUtc }) })
                .ToArrayAsync(ct);
            // Empty means NOT_CONFIGURED, not a fictional enabled integration.
            return Results.Ok(new { carrierCode = code,
                connectionStatus = entries.Length == 0 ? "NOT_CONFIGURED" : "REGISTERED",
                connections = entries });
        });

        // Registration/candidate coverage is not runtime health or authorization
        // to query a provider. No secrets, raw external references or metadata.
        api.MapGet("/carrier-integration-coverage", async (HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.carrier.connection.read")) return Results.Forbid();
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = admin ? OperationsCaseAccess.CompanyId(http.User) : await access.ResolveCompanyIdAsync(http.User, ct);
            // Even administrators must have a concrete tenant for this projection.
            if (!company.HasValue || company.Value == Guid.Empty) return Results.Forbid();
            var registered = await db.CarrierConnections.AsNoTracking().Where(c => c.CompanyId == company.Value)
                .Select(c => c.CarrierCode).ToArrayAsync(ct);
            var items = OperationsCarrierCodes.Candidates.Select(code => new
            {
                carrierCode = code,
                fclCandidate = OperationsCarrierObservation.SupportsShipment(code, "FCL", "MARITIME"),
                lclCandidate = OperationsCarrierObservation.SupportsShipment(code, "LCL", "MARITIME"),
                state = registered.Contains(code, StringComparer.Ordinal) ? "REVIEW_REQUIRED" : "NOT_CONFIGURED",
                enabled = false,
                lastSuccessfulSyncAt = (DateTimeOffset?)null
            }).ToArray();
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { items });
        });

        // Case-specific status is deliberately independent of configuration
        // administration. Stable case/leg/provider bindings are not available yet.
        api.MapGet("/cases/{id:guid}/origin/carrier-sync-status", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.origin.read") ||
                !await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct)) return Results.Forbid();
            var company = OperationsCaseAccess.IsSystemAdministrator(http.User) ? null : await access.ResolveCompanyIdAsync(http.User, ct);
            var operation = await access.FilterVisibleCases(db.Cases.AsNoTracking().Where(c => c.Id == id),
                http.User, company, department: "COORDINACION_ORIGEN").SingleOrDefaultAsync(ct);
            if (operation is null) return Results.Forbid();
            var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
            var transport = opening["transportType"]?.ToString()?.Trim().ToUpperInvariant();
            var shipment = operation.ModalityCode.Trim().ToUpperInvariant();
            var state = shipment == "MULTIMODAL" || transport == "MULTIMODAL"
                ? "REVIEW_REQUIRED"
                : (shipment is "FCL" or "LCL")
                    ? (transport is "MARITIME" or "SEA" or "OCEAN" ? "NOT_CONFIGURED" : "REVIEW_REQUIRED")
                    : transport is "AIR" or "ROAD" ? "CAPABILITY_NOT_AVAILABLE" : "REVIEW_REQUIRED";
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = id, caseVersion = operation.Version, state,
                enabled = false, lastSuccessfulSyncAt = (DateTimeOffset?)null, manualWorkflowUnchanged = true });
        });

        api.MapGet("/cases/{id:guid}/origin/progress", async (Guid id, Guid? stageId, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.origin.read") ||
                !(stageId is Guid instance ? await access.CanReadStageInstanceAsync(id, instance, http.User, ct) :
                    await access.CanReadTrackingStageAsync(id, "COORDINACION_ORIGEN", http.User, ct))) return Results.Forbid();
            var stage = await OperationsCaseWorkspaceEndpoints.OriginStages(db, id, stageId).AsNoTracking()
                .Select(x => new { x.Id, x.Status, x.Version }).SingleOrDefaultAsync(ct);
            if (stage is null) return Results.NotFound();
            var progress = await db.OriginProgress.AsNoTracking()
                .Where(x => x.CaseStageId == stage.Id)
                .Select(x => new { x.StatusCode, x.ActualDepartureAtUtc, x.DepartureSource,
                    x.EvidenceStorageFileId, x.Version }).SingleOrDefaultAsync(ct);
            return Results.Ok(new { caseId = id, stage, progress,
                canConfirmDeparture = progress?.ActualDepartureAtUtc is null && await access.CanConfirmOriginDepartureAsync(stage.Id, http.User, ct),
                commercialBlockingEnabled = db.BlockOperationalTransferForCommercialReview });
        });

        api.MapPost("/cases/{id:guid}/origin/departure-confirmations", async (Guid id, Guid? stageId,
            ConfirmDeparture input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, IConfiguration configuration, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.origin.departure.confirm") ||
                !await access.CanReadAsync(id, http.User, ct))
                return Results.Forbid();
            if (input.EventId == Guid.Empty)
                return Results.BadRequest(new { code = "DEPARTURE_INVALID" });
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            await OperationsStageChecklistGate.LockAsync(db, id, ct);
            var lockKey = "origin-departure:" + id.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);
            var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
            var stage = await OperationsCaseWorkspaceEndpoints.OriginStages(db, id, stageId).SingleOrDefaultAsync(ct);
            if (operation is null || stage is null) return Results.NotFound();
            var opening = OperationsCargoDetail.OperationalFacts(operation.Id,operation.OpeningDataJson,operation.CargoDetailJson,operation.ModalityCode);
            var fcl = OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, opening);
            var unifiedOrigin = fcl || OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening) || OperationsAirChecklistPolicy.Applies(operation.ModalityCode, opening);
            var dateOnly = unifiedOrigin && input.ActualDepartureDate is not null;
            var actualAt = input.ActualDepartureAtUtc;
            if (dateOnly)
            {
                if (!DateOnly.TryParseExact(input.ActualDepartureDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ||
                    day > DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-6)).DateTime))
                    return Results.BadRequest(new { code = "DEPARTURE_DATE_INVALID" });
                // Date precision is explicit; midnight is only the persisted date representation, not a verified time.
                actualAt = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-6));
            }
            if (actualAt == default || actualAt > DateTimeOffset.UtcNow || (!dateOnly && (!input.EvidenceStorageFileId.HasValue || input.EvidenceStorageFileId == Guid.Empty)))
                return Results.BadRequest(new { code = "DEPARTURE_EVIDENCE_REQUIRED" });
            var routed = await OperationsRoutingExecutionStore.HasPlanAsync(db, id, ct);
            var requireEvidence = configuration.GetValue<bool>("OperationsTransitions:Enabled") || routed || fcl;
            if (!await access.CanConfirmOriginDepartureAsync(stage.Id, http.User, ct)) return Results.Forbid();
            if (!dateOnly && requireEvidence &&
                !await db.Documents.AsNoTracking().AnyAsync(d => d.Status != "REMOVED" && d.CaseId == id && d.OwnerStageId == stage.Id &&
                    d.AccessClass == OperationsDocumentPolicy.Operational && d.Status != "ANNULLED" &&
                    d.Versions.Any(v => v.StorageFileId == input.EvidenceStorageFileId &&
                        v.RemovedAtUtc == null && !d.Versions.Any(later => later.RemovedAtUtc == null && later.VersionNumber > v.VersionNumber)), ct))
                return Results.BadRequest(new { code = "DEPARTURE_APPROVED_EVIDENCE_REQUIRED" });
            var progress = await db.OriginProgress.SingleOrDefaultAsync(x => x.CaseStageId == stage.Id, ct);
            if (progress?.ActualDepartureAtUtc is not null)
            {
                // Returning the same result for retries avoids duplicate transitions and Outbox.
                if (progress.DepartureEventId == input.EventId &&
                    progress.ActualDepartureAtUtc == actualAt.ToUniversalTime() &&
                    progress.EvidenceStorageFileId == (dateOnly ? null : input.EvidenceStorageFileId))
                    return Results.Ok(new { progress.StatusCode, progress.Version, caseVersion = operation.Version, duplicate = true });
                return Results.Conflict(new { code = "DEPARTURE_ALREADY_CONFIRMED" });
            }
            if ((progress?.Version ?? 0L) != input.ExpectedVersion)
                return Results.Conflict(new { code = "ORIGIN_VERSION_CONFLICT", currentVersion = progress?.Version ?? 0L });
            if (operation.Status is "CANCELLED" or "COMPLETED" || stage.Status is "SKIPPED" or "COMPLETED")
                return Results.Conflict(new { code = "INVALID_ORIGIN_STATE" });
            if (!dateOnly && OperationsFtlChecklistPolicy.Applies(operation.ModalityCode, opening) && !OperationsFtlChecklistPolicy.DepartureCommandReady(operation.ModalityCode, opening))
                return Results.BadRequest(new { code = "OPERATIONS_FTL_LOADING_AND_TRACKING_REQUIRED" });
            if (fcl && !OperationsFclChecklistPolicy.BookingReady(opening, DateTimeOffset.UtcNow,
                OperationsFclChecklistPolicy.HasShippingOrder(await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.CaseId == id).ToArrayAsync(ct), stage.Id)))
                return Results.Conflict(new { code = "OPERATIONS_BOOKING_REQUIRED" });
            if (!routed && !unifiedOrigin)
            {
                var checklistBlocked = await OperationsStageChecklistGate.CheckAsync(db, operation, stage, actor.Value, "ORIGIN_DEPARTURE", ct);
                if (checklistBlocked is not null) return checklistBlocked;
            }
            if (progress is null)
            {
                progress = new OperationsOriginProgress { CaseStageId = stage.Id, Version = 0 };
                db.OriginProgress.Add(progress);
            }
            progress.StatusCode = "IN_TRANSIT";
            progress.ActualDepartureAtUtc = actualAt.ToUniversalTime();
            progress.DepartureSource = dateOnly ? "MANUAL_DATE" : "MANUAL";
            progress.DepartureEventId = input.EventId;
            progress.EvidenceStorageFileId = dateOnly ? null : input.EvidenceStorageFileId;
            progress.UpdatedAtUtc = DateTimeOffset.UtcNow;
            progress.Version++;
            if (stage is OperationsRoutingExecutionStage origin)
                await OperationsRoutingExecutionStore.StartTransversalTransitAsync(db, origin, progress.ActualDepartureAtUtc.Value, ct);
            if (!routed && !unifiedOrigin)
            {
                // Preserve the previous workflow until business approval and validation.
                stage.Status = "COMPLETED";
                stage.CompletedAtUtc = DateTimeOffset.UtcNow;
                stage.Version++;
                if (!await db.CaseStages.AnyAsync(x => x.CaseId == id && x.DepartmentCode == "TRANSITO", ct))
                    db.Set<OperationsCaseStage>().Add(new OperationsCaseStage { CaseId = id, DepartmentCode = "TRANSITO", Status = "READY" });
                operation.Status = "ACTIVE";
            }
            operation.Version++;
            operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.origin.departure-confirmed.v1",
                JsonSerializer.Serialize(new { caseId = id, stageId = stage.Id,
                    eventId = input.EventId, version = operation.Version })));
            OperationsAuditWriter.Case(db, id, stage.Id, actor.Value,
                "operations.origin.departure.confirmed", null,
                new { input.EventId, ActualDepartureAtUtc = actualAt, input.ActualDepartureDate, EvidenceStorageFileId = progress.EvidenceStorageFileId, progress.DepartureSource,
                    progress.Version, stage.Status });
            await db.SaveChangesAsync(ct);
            if (unifiedOrigin)
            {
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct, allowAirHandoff: true);
                await db.SaveChangesAsync(ct);
                if (!fcl)
                {
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct, allowAirHandoff: true);
                    await db.SaveChangesAsync(ct);
                }
            }
            if (unifiedOrigin) await AssignQueuedReceiversAsync(id, http, db, ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { progress.StatusCode, progress.Version, caseVersion = operation.Version, duplicate = false });
        });

        api.MapGet("/cases/{id:guid}/internal-notes", async (Guid id, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, OperationsAssignedUserLabels labels, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.internal-note.read") ||
                !await access.CanAccessLegacyOriginNotesAsync(id, http.User, ct))
                return Results.Forbid();
            var originIds = await db.CaseStages.AsNoTracking().Where(s => s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN")
                .Select(s => s.Id).ToArrayAsync(ct);
            var notes = await db.InternalNotes.AsNoTracking().Where(x => x.CaseId == id &&
                (x.OwnerTeamId == null && x.CaseStageId == null ||
                 x.CaseStageId.HasValue && originIds.Contains(x.CaseStageId.Value) &&
                 (x.OwnerTeamId == null || db.CaseStages.Any(s => s.Id == x.CaseStageId && s.TeamId == x.OwnerTeamId))))
                .OrderByDescending(x => x.CreatedAtUtc).Take(100)
                .Select(x => new { x.Id, x.Body, x.CreatedBy, x.CreatedAtUtc, x.UpdatedAtUtc, x.Version })
                .ToArrayAsync(ct);
            var names = await labels.ReadAsync(notes.Select(x => x.CreatedBy), ct);
            return Results.Ok(notes.Select(x => new { x.Id, x.Body, x.CreatedBy,
                x.CreatedAtUtc, x.UpdatedAtUtc, x.Version,
                CreatedByName = names.GetValueOrDefault(x.CreatedBy) }));
        });

        api.MapPost("/cases/{id:guid}/internal-notes", async (Guid id,
            CreateInternalNote input, HttpContext http, OperationsCaseAccess access,
            OperationsDbContext db, CancellationToken ct) =>
        {
            var actor = OperationsCaseAccess.UserId(http.User);
            if (actor is null || !OperationsCaseAccess.HasScope(http.User, "operations.internal-note.create") ||
                !await access.CanAccessLegacyOriginNotesAsync(id, http.User, ct))
                return Results.Forbid();
            if (string.IsNullOrWhiteSpace(input.Body) || input.Body.Length > 10000)
                return Results.BadRequest(new { code = "INVALID_INTERNAL_NOTE" });
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await OperationsStageChecklistGate.LockAsync(db,id,ct);
            var stage = await db.CaseStages.AsNoTracking().SingleOrDefaultAsync(s => s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN" && s.TeamId != null,ct);
            if (stage is null || !await access.CanEditAssignedStageAsync(stage.Id,http.User,ct)) return Results.Forbid();
            var note = new OperationsInternalNote
            {
                CaseId = id, CaseStageId = stage.Id, OwnerTeamId = stage.TeamId, CreatedBy = actor.Value, Body = input.Body.Trim()
            };
            db.InternalNotes.Add(note);
            // Never send confidential note content through central AuditLogs, SignalR or customer email.
            OperationsAuditWriter.Case(db, id, stage.Id, actor.Value,
                "operations.internal-note.created", null, new { note.Id, note.OwnerTeamId });
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                JsonSerializer.Serialize(new { caseId = id })));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Created($"/api/operations/cases/{id}/internal-notes/{note.Id}",
                new { note.Id, note.CreatedAtUtc });
        });
        return app;
    }

    // Requires BOTH scope and relationship to a live Origen assignment or team supervisor.
    private static async Task<bool> CanModifyOriginAsync(Guid caseId, Guid actor,
        HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct)
    {
        if (!await access.CanReadAsync(caseId, http.User, ct)) return false;
        var stage = await db.CaseStages.AsNoTracking().Where(x =>
            x.CaseId == caseId && x.DepartmentCode == "COORDINACION_ORIGEN")
            .Select(x => new { x.Id, x.TeamId }).SingleOrDefaultAsync(ct);
        if (stage is null) return false;
        if (OperationsCaseAccess.IsSystemAdministrator(http.User) || OperationsCaseAccess.HasGlobalCaseAccess(http.User)) return true;
        return await db.StageAssignments.AnyAsync(x =>
                x.CaseStageId == stage.Id && x.UserId == actor && x.ReleasedAtUtc == null, ct) ||
            (stage.TeamId.HasValue && await db.TeamMembers.AnyAsync(x =>
                x.TeamId == stage.TeamId.Value && x.UserId == actor && x.IsSupervisor && x.IsAvailable, ct));
    }
}
