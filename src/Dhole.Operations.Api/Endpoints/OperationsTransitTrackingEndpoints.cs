using System.Data;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsTransitTrackingEndpoints
{
    private sealed record ObservationRequest(Guid RequestId, long ExpectedCaseVersion, string Status, string Location,
        DateTimeOffset OccurredAt, DateTimeOffset? NextUpdateAt, string Kind, string Detail, string? Reference, DateTimeOffset? LegacyEta);
    private sealed record ArrivalRequest(long ExpectedCaseVersion, DateTimeOffset ActualAt, string Evidence);
    private sealed record HandoffRequest(long ExpectedCaseVersion);
    private sealed record OriginReviewRequest(long ExpectedCaseVersion, string? Reason);
    private static bool Has(HttpContext h, string s) => OperationsCaseAccess.HasScope(h.User, s);
    private static bool ReadScope(HttpContext h, string department) => department == "COORDINACION_ORIGEN"
        ? Has(h, "operations.origin.read") : Has(h, "operations.transit.read") || Has(h, "operations.transit.manage");
    private static bool WriteScope(HttpContext h, string department) => department == "COORDINACION_ORIGEN"
        ? Has(h, "operations.origin.read") && Has(h, "operations.origin.update")
        : Has(h, "operations.transit.read") && Has(h, "operations.transit.update");
    private static bool Active(OperationsCaseStage s) => s.Status is "READY" or "IN_PROGRESS";
    private static IResult Conflict(string code = "OPERATIONS_CASE_VERSION_CONFLICT") => Results.Conflict(new { code });
    private static string Mode(OperationsCase c) => OperationsTransportOwnership.Transport(c);
    private static bool Direct(OperationsCase c) => OperationsTransitTrackingPolicy.IsDirectRoute(c);
    private static Task<DateTimeOffset?> Departure(OperationsDbContext db, Guid id, CancellationToken ct) =>
        (from p in db.OriginProgress.AsNoTracking()
         join s in db.CaseStages.AsNoTracking() on p.CaseStageId equals s.Id
         where s.CaseId == id && s.DepartmentCode == "COORDINACION_ORIGEN" &&
             (s.Status == "COMPLETED" || s.Status == "READY" || s.Status == "IN_PROGRESS")
         select p.ActualDepartureAtUtc).SingleOrDefaultAsync(ct);
    private static async Task Changed(OperationsDbContext db, OperationsCase c, OperationsCaseStage s, CancellationToken ct)
    {
        c.Version++; c.UpdatedAtUtc = DateTimeOffset.UtcNow; s.Version++;
        if (s.Status == "READY")
        {
            s.Status = "IN_PROGRESS";
            s.StartedAtUtc ??= c.UpdatedAtUtc;
        }
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
            JsonSerializer.Serialize(new { caseId = c.Id, stageId = s.Id, version = c.Version, status = c.Status })));
        await db.SaveChangesAsync(ct);
    }
    private static bool PanamaTracking(HttpContext http) =>
        string.Equals(http.Request.Query["owner"].ToString(), "PANAMA", StringComparison.Ordinal);
    private static async Task<OperationsCaseStage?> Stage(OperationsDbContext db, Guid id, CancellationToken ct, bool readOnly = false, bool panama = false, Guid? stageId = null)
    {
        if (stageId is Guid instance)
            return await (readOnly ? db.RoutingExecutionStages.AsNoTracking() : db.RoutingExecutionStages)
                .SingleOrDefaultAsync(s => s.CaseId == id && s.Id == instance && (s.Kind == "TRANSIT" || s.Kind == "REGIONAL" || s.Kind == OperationsDynamicRoutingPlan.Transversal), ct);
        var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
        if (operation is null) return null;
        var legs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct);
        var stages = readOnly ? db.CaseStages.AsNoTracking() : db.CaseStages.AsQueryable();
        if (panama)
        {
            var route = OperationsPanamaHandoffPolicy.Route(legs);
            if (route is null || !OperationsPanamaHandoffPolicy.Arrived(route.Entry, DateTimeOffset.UtcNow) ||
                route.Road.ToCountryCode != operation.DestinationCountryCode ||
                !await db.CaseServiceLines.AnyAsync(s => s.Id == route.Entry.DestinationServiceLineId && s.CaseId == id && !s.RequiresPricingReview, ct))
                return null;
            return await stages.SingleOrDefaultAsync(x => x.CaseId == id && x.Id == route.Entry.DestinationStageId &&
                x.DepartmentCode == "PANAMA" && x.Status != "SKIPPED", ct);
        }
        var modes = legs.Select(l => l.TransportCode).ToArray();
        var department = OperationsTransportOwnership.DirectNonMaritime(operation, modes) ? "COORDINACION_ORIGEN" : "TRANSITO";
        return await stages.SingleOrDefaultAsync(x => x.CaseId == id && x.DepartmentCode == department && x.Status != "SKIPPED", ct);
    }
    private static async Task<bool> CanRead(OperationsDbContext db, OperationsCaseAccess access, HttpContext h, Guid id, CancellationToken ct, bool panama = false, Guid? stageId = null)
    {
        if (!await access.CanReadAsync(id, h.User, ct)) return false;
        var stage = await Stage(db, id, ct, readOnly: true, panama: panama, stageId: stageId);
        if (stage is null) return false;
        if (stage is OperationsRoutingExecutionStage routing)
            return await access.CanAccessRoutingStageAsync(routing, h.User, false, ct);
        if (panama)
        {
            if (!OperationsWorkflow2027Endpoints.HasPanamaRoadAccess(h)) return false;
            var company = OperationsCaseAccess.IsSystemAdministrator(h.User) ? null : await access.ResolveCompanyIdAsync(h.User, ct);
            return await access.FilterVisibleCases(db.Cases.AsNoTracking().Where(c => c.Id == id), h.User, company, department: "PANAMA").AnyAsync(ct);
        }
        if (!ReadScope(h, stage.DepartmentCode)) return false;
        return await access.CanReadTrackingStageAsync(id, stage.DepartmentCode, h.User, ct);
    }
    private static async Task<bool> CanWrite(OperationsCaseAccess access, HttpContext h, OperationsCaseStage? stage, CancellationToken ct) =>
        stage is not null && Active(stage) && (stage is OperationsRoutingExecutionStage ||
            (stage.DepartmentCode == "PANAMA" ? OperationsWorkflow2027Endpoints.HasPanamaRoadAccess(h) : WriteScope(h, stage.DepartmentCode))) &&
        await access.CanEditAssignedStageAsync(stage.Id, h.User, ct);
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/cases/{id:guid}/transit/tracking", async (Guid id, Guid? stageId, HttpContext h, OperationsDbContext db, OperationsCaseAccess access, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.view-tracking")) return Results.Forbid();
            var panama = stageId is null && PanamaTracking(h);
            if (!await CanRead(db, access, h, id, ct, panama, stageId)) return Results.Forbid();
            var stage = await Stage(db, id, ct, panama: panama, stageId: stageId);
            var c = await db.Cases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
            if (stage is null || c is null || stage.Status == "SKIPPED") return Results.NotFound();
            var read = await OperationsRelationalRead.TransitAsync(db,id,stage.Id,stage.Version,stage.TransitTrackingJson,OperationsRelationalRead.Enabled(config,"Transit"),ct);
            var data = TransitTracking.Read(read.Payload);
            if (stage is OperationsRoutingExecutionStage routing)
            {
                var plan = JsonSerializer.Deserialize<DynamicRoutingStage>(routing.PlanJson)!;
                var editableRouting = await CanWrite(access, h, stage, ct);
                var leg = await db.ItineraryLegs.AsNoTracking().SingleOrDefaultAsync(l => l.CaseId == id &&
                    l.Id == plan.LegId && l.Status != "CANCELLED", ct);
                var arrival = OperationsRoutingExecutionEndpoints.ReadChecks(routing)
                    .FirstOrDefault(c => c.Code == "ROUTE_ARRIVAL")?.ActualAt;
                h.Response.Headers.CacheControl = "private, no-store";
                return Results.Ok(new { caseId = id, caseVersion = c.Version, stageId = stage.Id,
                    ownerDepartment = stage.DepartmentCode, transport = plan.Transport, canEdit = editableRouting,
                    hasLegs = leg is not null || routing.Kind == OperationsDynamicRoutingPlan.Transversal, departureAt = leg?.ActualDepartureAtUtc ?? plan.ActualStart,
                    arrivalAt = arrival ?? leg?.ActualArrivalAtUtc ?? plan.ActualEnd,
                    legacyEta = leg?.EstimatedArrivalAtUtc ?? plan.EstimatedEnd ?? data.LegacyEta ?? plan.PlannedEnd, stageStatus = stage.Status,
                    canConfirmArrival = false, canHandoff = false, canReviewOrigin = false,
                    handoffCompleted = stage.Status == "COMPLETED", panamaHandoffPending = false,
                    observations = data.Observations });
            }
            var legs = await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == id && x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct);
            var route = OperationsPanamaHandoffPolicy.Route(legs);
            var road = panama ? route?.Road : null;
            var now = DateTimeOffset.UtcNow;
            var panamaEntryArrived = !panama && route != null && OperationsPanamaHandoffPolicy.Arrived(route.Entry, now) &&
                stage.DepartmentCode == "TRANSITO";
            var receiverStatus = panamaEntryArrived ? await db.CaseStages.AsNoTracking()
                .Where(s => s.CaseId == id && s.Id == route!.Entry.DestinationStageId && s.DepartmentCode == "PANAMA")
                .Select(s => s.Status).SingleOrDefaultAsync(ct) : null;
            var transferred = panamaEntryArrived && OperationsPanamaHandoffPolicy.TransferRecorded(route, stage.Status, receiverStatus, now);
            var panamaHandoffPending = panamaEntryArrived && !transferred && Active(stage);
            var departure = panama ? road?.ActualDepartureAtUtc : await Departure(db, id, ct);
            var canWrite = await CanWrite(access, h, stage, ct);
            var editable = canWrite && !panamaEntryArrived && (panama || stage.DepartmentCode == "TRANSITO" || departure.HasValue);
            var arrived = panama ? road?.ActualArrivalAtUtc : panamaEntryArrived ? route!.Entry.ActualArrivalAtUtc :
                legs.Length > 0 ? (legs.All(x => x.ActualArrivalAtUtc.HasValue && x.Status == "COMPLETED") ? legs.Last().ActualArrivalAtUtc : null) : data.LegacyArrivalAt;
            var localDelivery = OperationsPanamaHandoffPolicy.LocalDelivery(legs);
            if (!panama && localDelivery is not null && legs.Where(x => x.Id != localDelivery.Road.Id).All(x => OperationsPanamaHandoffPolicy.Arrived(x, now)))
                arrived = localDelivery.Entry.ActualArrivalAtUtc;
            var finalLeg = legs.LastOrDefault();
            var finalReady = finalLeg is not null && finalLeg.DestinationKind == "FINAL" &&
                finalLeg.ToCountryCode == c.DestinationCountryCode && finalLeg.DestinationStageId.HasValue &&
                legs.Where(x => x.Id != localDelivery?.Road.Id).All(x => x.TransitStageId == stage.Id && OperationsPanamaHandoffPolicy.Arrived(x, now));
            h.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { caseId = id, caseVersion = c.Version, stageId = stage.Id, ownerDepartment = stage.DepartmentCode, transport = panama ? "ROAD" : Mode(c), canEdit = editable,
                hasLegs = legs.Length > 0, departureAt = departure, arrivalAt = arrived, legacyEta = data.LegacyEta,
                stageStatus = stage.Status, handoffTarget = panamaEntryArrived ? "PANAMA" : stage.DepartmentCode == "TRANSITO" && OperationsWorkflow2027Policy.SupportedDestination(c.DestinationCountryCode, c) ? OperationsItineraryPolicy.DestinationDepartment(c.DestinationCountryCode!) : null,
                handoffCompleted = panamaEntryArrived ? transferred : stage.DepartmentCode == "TRANSITO" && stage.Status == "COMPLETED" && arrived.HasValue,
                receiverStatus,
                canConfirmArrival = editable && OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.confirm-arrival") && Direct(c) && legs.Length == 0 && departure.HasValue && arrived is null,
                panamaHandoffPending,
                canHandoff = stage.DepartmentCode == "TRANSITO" && canWrite && OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.handoff") && arrived.HasValue && OperationsWorkflow2027Policy.SupportedDestination(c.DestinationCountryCode, c) &&
                    (panamaHandoffPending || (editable && (legs.Length == 0 ? Direct(c) : finalReady))),
                canReviewOrigin = !panama && canWrite && Has(h, "dhole.operations.transit.review-origin") && (Mode(c) == "MARITIME" || legs.Any(x => x.TransportCode == "MARITIME")),
                originReview = new { isCurrent = OperationsTransitTrackingPolicy.ReviewIsCurrent(data.OriginReview, c),
                    reviewedAt = data.OriginReview?.ReviewedAt, reviewerId = data.OriginReview?.ReviewerId, reason = data.OriginReview?.Reason },
                observations = data.Observations });
        });
        api.MapPost("/cases/{id:guid}/transit/tracking", async (Guid id, Guid? stageId, ObservationRequest input, HttpContext h, OperationsDbContext db, OperationsCaseAccess access, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.create-observation")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(h.User);
            var panama = stageId is null && PanamaTracking(h);
            if (actor is null || !await CanRead(db, access, h, id, ct, panama, stageId)) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var stage = await Stage(db, id, ct, panama: panama, stageId: stageId);
                var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (stage is null || c is null) return Results.Forbid();
                var data = TransitTracking.Read(stage.TransitTrackingJson);
                var previous = data.Observations.FirstOrDefault(x => x.RequestId == input.RequestId);
                if (previous is not null)
                    return previous.ActorId == actor.Value && previous.Status == input.Status && previous.Kind == input.Kind &&
                        previous.Location == input.Location?.Trim() && previous.Detail == input.Detail?.Trim() && previous.OccurredAt == input.OccurredAt &&
                        previous.NextUpdateAt == input.NextUpdateAt && previous.Reference == input.Reference?.Trim() && previous.LegacyEta == input.LegacyEta
                        ? Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = true }) : Conflict("OPERATIONS_TRANSIT_REQUEST_REUSED");
                if (!await CanWrite(access, h, stage, ct)) return Results.Forbid();
                if (c.Version != input.ExpectedCaseVersion) return Conflict();
                var now = DateTimeOffset.UtcNow;
                var routingPlan = stage is OperationsRoutingExecutionStage routing
                    ? JsonSerializer.Deserialize<DynamicRoutingStage>(routing.PlanJson) : null;
                if (input.RequestId == Guid.Empty || data.Observations.Length >= 1000 ||
                    !OperationsTransitTrackingPolicy.Valid(routingPlan?.Transport ?? (panama ? "ROAD" : Mode(c)), input.Status, input.Kind, input.Location, input.Detail, input.Reference, input.OccurredAt, input.NextUpdateAt, now,
                        input.LegacyEta.HasValue || input.Status != (data.Observations.LastOrDefault()?.Status ?? "IN_TRANSIT")))
                    return Results.BadRequest(new { code = "OPERATIONS_TRANSIT_TRACKING_INVALID" });
                var routedLegId = routingPlan?.LegId;
                var hasLegs = await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED" &&
                    (routingPlan == null || x.Id == routedLegId), ct);
                if (input.LegacyEta.HasValue && hasLegs) return Conflict("OPERATIONS_TRANSIT_USE_LEG_ESTIMATES");
                var route = OperationsPanamaHandoffPolicy.Route(await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct));
                if (routingPlan is null && !panama && stage.DepartmentCode == "TRANSITO" && route != null && OperationsPanamaHandoffPolicy.Arrived(route.Entry, now))
                    return Conflict("OPERATIONS_TRANSIT_TRANSFERRED_TO_PANAMA");
                if (panama && (route is null || input.OccurredAt < route.Entry.ActualArrivalAtUtc!.Value || OperationsPanamaHandoffPolicy.Arrived(route.Road, now)))
                    return Conflict("OPERATIONS_PANAMA_TRACKING_NOT_ACTIVE");
                var departure = routingPlan is not null ? routingPlan.ActualStart : panama ? route?.Road.ActualDepartureAtUtc : await Departure(db, id, ct);
                if (routingPlan is null && stage.DepartmentCode == "COORDINACION_ORIGEN" && !departure.HasValue) return Conflict("OPERATIONS_DEPARTURE_REQUIRED");
                if (input.LegacyEta.HasValue && departure.HasValue && input.LegacyEta.Value < departure.Value)
                    return Results.BadRequest(new { code = "OPERATIONS_TRANSIT_ESTIMATE_INVALID" });
                var row = new TransitObservation(input.RequestId, input.Status, input.Location.Trim(), input.OccurredAt.ToUniversalTime(),
                    input.NextUpdateAt?.ToUniversalTime(), input.Kind, input.Detail.Trim(), input.Reference?.Trim(), actor.Value, input.LegacyEta?.ToUniversalTime());
                var eta = hasLegs ? null : input.LegacyEta?.ToUniversalTime() ?? data.LegacyEta;
                stage.TransitTrackingJson = JsonSerializer.Serialize(data with { Observations = [..data.Observations, row], LegacyEta = eta });
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.transit.tracking.recorded", null,
                    new { row.RequestId, row.Status, row.Location, row.OccurredAt, row.NextUpdateAt, row.Kind, row.Detail, row.Reference,
                        departureAt = departure, legacyEta = eta, direct = Direct(c) });
                await Changed(db, c, stage, ct);
                if (routingPlan is null && input.LegacyEta.HasValue && data.LegacyEta != eta)
                {
                    var inheritedEta = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(c.OpeningDataJson))["eta"]?.ToString();
                    await OperationsOutboxFactory.QueueScheduleChangeAsync(db, c, "ETA",
                        data.LegacyEta?.ToString("O") ?? inheritedEta, eta?.ToString("O"), stage.DepartmentCode == "TRANSITO" ? "Tránsito" : "Origen", ct);
                }
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });
        api.MapPost("/cases/{id:guid}/transit/origin-review", async (Guid id, OriginReviewRequest input, HttpContext h, OperationsDbContext db, OperationsCaseAccess access, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.review-origin")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(h.User);
            if (actor is null || !await CanRead(db, access, h, id, ct)) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var stage = await Stage(db, id, ct);
                var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (stage is null || c is null || !await CanWrite(access, h, stage, ct)) return Results.Forbid();
                if (stage.DepartmentCode != "TRANSITO") return Results.Forbid();
                if (Mode(c) != "MARITIME" && !await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED" && x.TransportCode == "MARITIME", ct))
                    return Results.Forbid();
                var data = TransitTracking.Read(stage.TransitTrackingJson);
                var fingerprint = OperationsTransitTrackingPolicy.OriginFingerprint(c);
                if (data.OriginReview?.Fingerprint == fingerprint)
                {
                    // A repeated review repairs stale derived checklist rows, without inventing another review.
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                    return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = true });
                }
                if (c.Version != input.ExpectedCaseVersion) return Conflict();
                var reason = input.Reason?.Trim();
                if (reason?.Length > 2000 || (data.OriginReview is not null && string.IsNullOrWhiteSpace(reason)))
                    return Results.BadRequest(new { code = "OPERATIONS_TRANSIT_ORIGIN_REVIEW_REASON_REQUIRED" });
                var review = new TransitOriginReview(fingerprint, DateTimeOffset.UtcNow, actor.Value, reason);
                stage.TransitTrackingJson = JsonSerializer.Serialize(data with { OriginReview = review });
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.transit.origin.reviewed", data.OriginReview,
                    new { fingerprint, review.ReviewedAt, review.ReviewerId, review.Reason });
                await Changed(db, c, stage, ct);
                await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });
        api.MapPost("/cases/{id:guid}/transit/arrival", async (Guid id, ArrivalRequest input, HttpContext h, OperationsDbContext db, OperationsCaseAccess access, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.confirm-arrival")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(h.User);
            if (actor is null || !await CanRead(db, access, h, id, ct)) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var stage = await Stage(db, id, ct); var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (stage is null || c is null || !await CanWrite(access, h, stage, ct)) return Results.Forbid();
                var data = TransitTracking.Read(stage.TransitTrackingJson);
                if (data.LegacyArrivalAt.HasValue) return data.LegacyArrivalAt == input.ActualAt && data.ArrivalEvidence == input.Evidence?.Trim()
                    ? Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = true }) : Conflict("OPERATIONS_ACTUAL_ALREADY_RECORDED");
                if (c.Version != input.ExpectedCaseVersion) return Conflict();
                var hasLegs = await db.ItineraryLegs.AnyAsync(x => x.CaseId == id && x.Status != "CANCELLED", ct);
                var departure = await Departure(db, id, ct);
                if (!Direct(c) || input.Evidence?.Trim().Length is not (>= 10 and <= 2000) ||
                    !OperationsTransitTrackingPolicy.CanConfirmLegacyArrival(Mode(c), hasLegs, departure, data.LegacyArrivalAt, input.ActualAt, DateTimeOffset.UtcNow))
                    return Conflict("OPERATIONS_ARRIVAL_BLOCKED");
                stage.TransitTrackingJson = JsonSerializer.Serialize(data with { LegacyArrivalAt = input.ActualAt.ToUniversalTime(), ArrivalEvidence = input.Evidence.Trim() });
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.transit.arrival.confirmed", null, new { actual = input.ActualAt, evidence = input.Evidence.Trim() });
                await Changed(db, c, stage, ct);
                if (stage.DepartmentCode == "COORDINACION_ORIGEN")
                {
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, h, db, ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Conflict(); }
        });
        api.MapPost("/cases/{id:guid}/transit/handoff", async (Guid id, HandoffRequest input, HttpContext h, OperationsDbContext db, OperationsCaseAccess access, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(h.User, "dhole.operations.transit.handoff")) return Results.Forbid();
            var actor = OperationsCaseAccess.UserId(h.User);
            if (actor is null || !ReadScope(h, "TRANSITO")) return Results.Forbid();
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                await OperationsStageChecklistGate.LockAsync(db, id, ct);
                var stage = await Stage(db, id, ct); var c = await db.Cases.SingleOrDefaultAsync(x => x.Id == id, ct);
                if (stage is null || c is null || stage.DepartmentCode != "TRANSITO") return Results.Forbid();
                // A retry by the original authorized actor returns the persisted result,
                // without reactivating the receiver or emitting another event.
                if (stage.Status == "COMPLETED" &&
                    (OperationsCaseAccess.IsSystemAdministrator(h.User) || await access.ResolveCompanyIdAsync(h.User, ct) == c.CompanyId) &&
                    await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == id && a.CaseStageId == stage.Id &&
                        a.ActorUserId == actor.Value && a.ActionCode == "operations.transit.destination.transferred", ct))
                    return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = true });
                if (!await CanRead(db, access, h, id, ct) || !await CanWrite(access, h, stage, ct)) return Results.Forbid();
                if (c.Version != input.ExpectedCaseVersion) return Conflict();
                if (!OperationsWorkflow2027Policy.SupportedDestination(c.DestinationCountryCode, c))
                    return Conflict("OPERATIONS_DESTINATION_UNVERIFIED");
                var legs = await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == id && x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct);
                // Recover an already confirmed Panama arrival without waiting for the final road leg.
                // Reuse the same validated transactional handoff as actual confirmation; never invent an arrival.
                var connection = OperationsPanamaHandoffPolicy.Route(legs);
                var handoffNow = DateTimeOffset.UtcNow;
                if (connection != null && connection.Entry.TransitStageId == stage.Id &&
                    OperationsPanamaHandoffPolicy.Arrived(connection.Entry, handoffNow))
                {
                    var stages = await db.CaseStages.Where(x => x.CaseId == id).ToArrayAsync(ct);
                    var commercial = await OperationsTransitCommercialGate.BlockerAsync(db, c, new(stage.Id, connection.Entry.Id), ct);
                    if (commercial is not null) return Conflict(commercial);
                    if (!await OperationsPanamaHandoff.ApplyAsync(db, c, connection, stages, actor.Value, handoffNow, ct))
                        return Conflict("OPERATIONS_PANAMA_HANDOFF_BLOCKED");
                    c.Version++; c.UpdatedAtUtc = handoffNow;
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                        JsonSerializer.Serialize(new { caseId = id, version = c.Version, status = c.Status })));
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                        JsonSerializer.Serialize(new { caseId = id })));
                    await db.SaveChangesAsync(ct);
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
                    await db.SaveChangesAsync(ct);
                    await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, h, db, ct);
                    await tx.CommitAsync(ct);
                    return Results.Ok(new { caseId = id, caseVersion = c.Version });
                }
                if ((Mode(c) == "MARITIME" || legs.Any(x => x.TransportCode == "MARITIME")) &&
                    !OperationsTransitTrackingPolicy.ReviewIsCurrent(TransitTracking.Read(stage.TransitTrackingJson).OriginReview, c))
                    return Conflict("OPERATIONS_TRANSIT_ORIGIN_REVIEW_REQUIRED");
                var localDelivery = OperationsPanamaHandoffPolicy.LocalDelivery(legs);
                var final = legs.LastOrDefault();
                if (final is null)
                {
                    if (!Direct(c) || !TransitTracking.Read(stage.TransitTrackingJson).LegacyArrivalAt.HasValue)
                        return Conflict("OPERATIONS_DESTINATION_UNVERIFIED");
                }
                else if (final.DestinationKind != "FINAL" || final.ToCountryCode != c.DestinationCountryCode ||
                    !final.DestinationStageId.HasValue || legs.Where(x => x.Id != localDelivery?.Road.Id).Any(x => x.TransitStageId != stage.Id || !OperationsPanamaHandoffPolicy.Arrived(x, handoffNow)))
                    return Conflict("OPERATIONS_DESTINATION_UNVERIFIED");
                var department = OperationsItineraryPolicy.DestinationDepartment(c.DestinationCountryCode!);
                var destination = await db.CaseStages.SingleOrDefaultAsync(x => x.CaseId == id && x.DepartmentCode == department, ct);
                if ((final is not null && destination?.Id != final.DestinationStageId) ||
                    destination is not null && destination.Status is not ("WAITING_ARRIVAL" or "PENDING")) return Conflict("OPERATIONS_DESTINATION_UNVERIFIED");
                var blocked = await OperationsStageChecklistGate.CheckAsync(db, c, stage, actor.Value, "TRANSIT_2027_DESTINATION_HANDOVER", ct,
                    currentSegment: final?.Id);
                if (blocked is not null) return blocked;
                if (destination is null) { destination = new OperationsCaseStage { CaseId = id, DepartmentCode = department, Status = "PENDING" }; db.Set<OperationsCaseStage>().Add(destination); }
                else { destination.Status = "PENDING"; destination.Version++; }
                var now = DateTimeOffset.UtcNow; stage.Status = "COMPLETED"; stage.CompletedAtUtc = now;
                foreach (var assignment in await db.StageAssignments.Where(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null).ToListAsync(ct)) assignment.ReleasedAtUtc = now;
                OperationsAuditWriter.Case(db, id, stage.Id, actor.Value, "operations.transit.destination.transferred", null, new { destinationStageId = destination.Id, department });
                OperationsAuditWriter.Case(db, id, destination.Id, actor.Value, "operations.workflow.stage.queued", null, new { department });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id })));
                await Changed(db, c, stage, ct);
                await OperationsPreparationEndpoints.AssignQueuedReceiversAsync(id, h, db, ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new { caseId = id, caseVersion = c.Version, duplicate = false });
            }
            catch (DbUpdateConcurrencyException) { return Conflict(); }
            catch (PostgresException e) when (e.SqlState is "40001" or "40P01" or "23505") { return Conflict(); }
            catch (DbUpdateException e) when (e.InnerException is PostgresException p && p.SqlState is "23505" or "40001" or "40P01") { return Conflict(); }
        });
    }
}
