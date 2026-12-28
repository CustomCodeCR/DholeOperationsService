using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using CustomCodeFramework.Messaging.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Messaging;

/// <summary>Config-compatible transactional outbox factory; explicit source and event ID.</summary>
public static class OperationsOutboxFactory
{
    public const string NotificationRequested = "notifications.notification.requested";

    public static OutboxMessage CreateOpeningAssignedNotification(
        Guid caseId, string idtra, Guid assignmentId, Guid userId, string? email = null)
    {
        if (caseId == Guid.Empty || assignmentId == Guid.Empty || userId == Guid.Empty)
            throw new ArgumentException("Opening notification requires a persisted assignment and recipient.");
        var channel = email is null ? "System" : "Email";
        if (email is not null && !System.Net.Mail.MailAddress.TryCreate(email, out _))
            throw new ArgumentException("Invalid registered recipient email.", nameof(email));
        return Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = "operations.aperture.validation.assigned",
            channel,
            entityType = "OperationsCase",
            entityId = caseId.ToString("D"),
            subject = $"Nueva apertura asignada: {idtra}",
            body = $"Se te asignó el expediente {idtra} para revisar y validar su apertura.",
            idempotencyKey = $"operations:opening-assignment:{assignmentId:D}:{userId:D}:{channel.ToLowerInvariant()}",
            recipients = new[] { new { userId = userId.ToString("D"), address = email } },
            payload = new { caseId, idtra, action = "review-operations-opening",
                route = $"/operations/cases/{caseId:D}" }
        }));
    }

    public static OutboxMessage CreateOriginAssignedNotification(
        Guid caseId, string idtra, Guid assignmentId, Guid userId, string? email = null)
    {
        if (caseId == Guid.Empty || assignmentId == Guid.Empty || userId == Guid.Empty)
            throw new ArgumentException("Origin notification requires a persisted assignment and recipient.");
        var channel = email is null ? "System" : "Email";
        if (email is not null && !System.Net.Mail.MailAddress.TryCreate(email, out _))
            throw new ArgumentException("Invalid registered recipient email.", nameof(email));
        return Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = "operations.origin.assigned",
            channel,
            entityType = "OperationsCase",
            entityId = caseId.ToString("D"),
            subject = $"Nuevo trámite asignado: {idtra}",
            body = $"El expediente {idtra} fue asignado a tu equipo de Coordinación Origen. Ingresa a DHOLE para continuar el trámite.",
            idempotencyKey = $"operations:origin-assignment:{assignmentId:D}:{userId:D}:{channel.ToLowerInvariant()}",
            recipients = new[] { new { userId = userId.ToString("D"), address = email } },
            payload = new { caseId, idtra, action = "open-operations-case",
                route = $"/operations/cases/{caseId:D}" }
        }));
    }

    public static OutboxMessage CreateFclPrealert(Guid caseId, string idtra, Guid departureEventId, Guid userId, string department, string departureDate, string mode = "fcl")
    {
        if (caseId == Guid.Empty || departureEventId == Guid.Empty || userId == Guid.Empty) throw new ArgumentException("Prealert requires persisted departure and recipient.");
        return Create(NotificationRequested, JsonSerializer.Serialize(new {
            notificationType = "operations.origin.prealert", channel = "System", entityType = "OperationsCase", entityId = caseId.ToString("D"),
            subject = $"Prealerta de {(mode is "road" or "air" ? "salida" : "zarpe")}: {idtra}", body = $"El expediente {idtra} confirmó salida el {departureDate}. Revisa el expediente en DHOLE.",
            idempotencyKey = $"operations:fcl:prealert:{departureEventId:D}:{department}:{userId:D}", recipients = new[] { new { userId = userId.ToString("D"), address = (string?)null } },
            payload = new { caseId, idtra, department, route = $"/operations/cases/{caseId:D}" }
        }));
    }

    // The System event retains its historic business key. The email intent
    // uses an independent stable key and is resolved against Auth before publish.
    public static OutboxMessage CreateFclPrealertEmail(Guid caseId, string idtra, Guid departureEventId, Guid userId, string department, string departureDate, string mode = "fcl")
    {
        var system = CreateFclPrealert(caseId, idtra, departureEventId, userId, department, departureDate, mode);
        var payload = JsonNode.Parse(system.PayloadJson)!.AsObject();
        payload["channel"] = "Email";
        payload["idempotencyKey"] = payload["idempotencyKey"]!.GetValue<string>() + ":email";
        return Create(NotificationRequested, payload.ToJsonString());
    }

    public static bool IsPrealertEmail(JsonObject payload) =>
        payload["notificationType"]?.ToString() == "operations.origin.prealert" &&
        payload["channel"]?.ToString() == "Email";

    public static string ResolvePrealertEmail(JsonObject payload, string? registeredEmail)
    {
        if (!IsPrealertEmail(payload) || !System.Net.Mail.MailAddress.TryCreate(registeredEmail, out var address))
            throw new InvalidOperationException("Prealert requires a verified email from Auth.");
        if (payload["recipients"] is not JsonArray { Count: 1 } recipients || recipients[0] is not JsonObject recipient ||
            !Guid.TryParse(recipient["userId"]?.ToString(), out var userId) || userId == Guid.Empty)
            throw new InvalidOperationException("Prealert recipient is invalid.");
        recipient["address"] = address.Address;
        return payload.ToJsonString();
    }

    public static OutboxMessage CreateTransitNotification(Guid caseId, string idtra, Guid referenceId,
        Guid userId, bool pending, string? email = null)
    {
        if (caseId == Guid.Empty || referenceId == Guid.Empty || userId == Guid.Empty ||
            (email is not null && !System.Net.Mail.MailAddress.TryCreate(email, out _)))
            throw new ArgumentException("Transit notification requires an authorized persisted recipient.");
        var channel = email is null ? "System" : "Email";
        var action = pending ? "assignment-pending" : "assigned";
        return Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = $"operations.transit.{action}",
            channel, entityType = "OperationsCase", entityId = caseId.ToString("D"),
            subject = pending ? $"Tránsito pendiente de asignación: {idtra}" : $"Nuevo trámite de Tránsito: {idtra}",
            body = pending ? $"Revisa el pool autorizado de Tránsito para el expediente {idtra}."
                : $"El expediente {idtra} fue asignado a tu equipo de Tránsito.",
            idempotencyKey = $"operations:transit:{action}:{referenceId:D}:{userId:D}:{channel.ToLowerInvariant()}",
            recipients = new[] { new { userId = userId.ToString("D"), address = email } },
            payload = new { caseId, action, route = $"/operations/cases/{caseId:D}" }
        }));
    }

    public static OutboxMessage CreateRoutingChangedNotification(Guid caseId, string idtra, long routeVersion, Guid userId) =>
        Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = "operations.routing.changed", channel = "System", entityType = "OperationsCase",
            entityId = caseId.ToString("D"), subject = $"Ruta operativa actualizada: {idtra}",
            body = $"Cambió la estructura operativa del expediente {idtra}.",
            idempotencyKey = $"operations:routing:changed:{caseId:D}:{routeVersion}:{userId:D}",
            recipients = new[] { new { userId = userId.ToString("D") } },
            payload = new { caseId, route = $"/operations/cases/{caseId:D}" }
        }));

    public static OutboxMessage CreateWorkflowPendingNotification(Guid caseId, string idtra, string department,
        Guid stageId, Guid userId, string? email = null)
    {
        if (caseId == Guid.Empty || stageId == Guid.Empty || userId == Guid.Empty ||
            (email is not null && !System.Net.Mail.MailAddress.TryCreate(email, out _)))
            throw new ArgumentException("Workflow notification requires an authorized persisted recipient.");
        var channel = email is null ? "System" : "Email";
        return Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = "operations.stage.assignment-pending", channel, entityType = "OperationsCase",
            entityId = caseId.ToString("D"), subject = $"Etapa pendiente de asignación: {idtra}",
            body = $"Revisa la asignación de {department} para el expediente {idtra}.",
            idempotencyKey = $"operations:stage:assignment-pending:{stageId:D}:{userId:D}:{channel.ToLowerInvariant()}",
            recipients = new[] { new { userId = userId.ToString("D"), address = email } },
            payload = new { caseId, stageId, department, route = $"/operations/cases/{caseId:D}" }
        }));
    }

    public static OutboxMessage CreateWorkflowAssignedNotification(Guid caseId, string idtra, string department,
        Guid assignmentId, Guid userId, string? email = null)
    {
        if (caseId == Guid.Empty || assignmentId == Guid.Empty || userId == Guid.Empty ||
            (email is not null && !System.Net.Mail.MailAddress.TryCreate(email, out _)))
            throw new ArgumentException("Workflow notification requires an authorized persisted recipient.");
        var channel = email is null ? "System" : "Email";
        return Create(NotificationRequested, JsonSerializer.Serialize(new
        {
            notificationType = "operations.stage.assigned", channel, entityType = "OperationsCase",
            entityId = caseId.ToString("D"), subject = $"Nueva etapa asignada: {idtra}",
            body = $"El expediente {idtra} fue asignado a tu equipo ({department}).",
            idempotencyKey = $"operations:stage:{assignmentId:D}:{userId:D}:{channel.ToLowerInvariant()}",
            recipients = new[] { new { userId = userId.ToString("D"), address = email } },
            payload = new { caseId, department, route = $"/operations/cases/{caseId:D}" }
        }));
    }

    public static OutboxMessage CreateQuoteDiscrepancyReview(OperationsCase operation, OperationsQuoteDiscrepancyReview review,
        OperationsAcceptedQuoteSnapshot? snapshot = null, Guid? supersededPickupRequestId = null, bool manualSubmission = false, bool respondsToCorrection = false, bool preserveWork = false)
    {
        if (operation.Id != review.CaseId) throw new ArgumentException("Review belongs to another case.");
        return Create("operations.pricing-review.requested.v1", JsonSerializer.Serialize(new
        {
            caseId = operation.Id, operation.Idtra, operation.CompanyId, reviewRequestId = review.Id,
            serviceId = review.Id, serviceCode = "QUOTE_DISCREPANCY", review.Reason,
            requestedBy = review.RequestedBy, requestedAtUtc = review.RequestedAtUtc,
            review.SubmittedBy, review.SubmittedByName, review.SubmittedByTeam, review.SubmittedAtUtc,
            quoteId = review.QuoteId, acceptedOptionId = review.AcceptedOptionId,
            preferredPricingStep = PreferredPricingStep(review.DifferencesJson),
            version = operation.Version, costOnly = PreferredPricingStep(review.DifferencesJson) == 7,
            evidenceJson = QuoteReviewEvidence(review, snapshot), supersededPickupRequestId, manualSubmission, respondsToCorrection, preserveWork
        }), review.Id.ToString("D"));
    }

    // Upgrade the same business request, never create a second work item in Pricing.
    public static OutboxMessage CreateRecoveredExwReview(OperationsCase operation, OperationsQuoteDiscrepancyReview review,
        OperationsAcceptedQuoteSnapshot snapshot, Guid legacyServiceId, string legacyServiceCode, long recoveryPricingVersion)
    {
        if (legacyServiceId == Guid.Empty || legacyServiceId == review.Id || string.IsNullOrWhiteSpace(legacyServiceCode) ||
            recoveryPricingVersion < 1 || snapshot.CaseId != operation.Id || snapshot.CommercialRevision != review.CommercialRevision ||
            snapshot.QuoteId != review.QuoteId || snapshot.AcceptedOptionId != review.AcceptedOptionId)
            throw new ArgumentException("Recovery requires the original service identity and exact accepted reference.");
        var original = CreateQuoteDiscrepancyReview(operation, review, snapshot);
        var payload = JsonNode.Parse(original.PayloadJson)!.AsObject();
        payload["legacyServiceId"] = legacyServiceId.ToString("D");
        payload["legacyServiceCode"] = legacyServiceCode;
        payload["recoveryPricingVersion"] = recoveryPricingVersion;
        return Create(original.EventName, payload.ToJsonString(), original.CorrelationId);
    }

    // Classify the persisted differences, never the free-text reason or urgency.
    // A request may require urgent commercial review and still only change costs.
    private static int? PreferredPricingStep(string? differencesJson)
    {
        using var doc = JsonDocument.Parse(differencesJson ?? "[]");
        var rows = doc.RootElement;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0) return null;
        var costOnly = true;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("Field", out var field) || field.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(field.GetString()) ||
                !row.TryGetProperty("Status", out var status) || status.ValueKind != JsonValueKind.String ||
                status.GetString() != "CHANGED") return null;
            costOnly &= field.GetString()!.StartsWith("cost:", StringComparison.Ordinal);
        }
        return costOnly ? 7 : 5;
    }

    // Only immutable evidence from the original request and exact accepted snapshot.
    // Never rebuild it from the current (possibly changed) operational cost checks.
    public static string QuoteReviewEvidence(OperationsQuoteDiscrepancyReview review, OperationsAcceptedQuoteSnapshot? snapshot)
    {
        using var rows = JsonDocument.Parse(review.DifferencesJson ?? "[]");
        var costs = snapshot is not null && snapshot.CaseId == review.CaseId &&
            snapshot.CommercialRevision == review.CommercialRevision && snapshot.QuoteId == review.QuoteId &&
            snapshot.AcceptedOptionId == review.AcceptedOptionId
            ? OperationsCommercialSnapshotReader.Costs(snapshot.SnapshotJson, false)
                .GroupBy(x => x.Id).Where(g => g.Count() == 1).Select(g => g.Single())
                .Select(x => new { lineId = x.Id, x.CurrencyCode, x.CurrencyName, x.Quantity, x.ChargeBasis, x.UnitCost, x.CostDetailType, x.SupplierName }).ToArray()
            : null;
        // Preserve the exact original v1 evidence shape for legacy retries.
        if (review.AmendmentVersion == 0)
            return JsonSerializer.Serialize(new { schemaVersion = 1, commercialRevision = review.CommercialRevision,
                rows = rows.RootElement, costs });
        return JsonSerializer.Serialize(new { schemaVersion = 1, commercialRevision = review.CommercialRevision,
            amendmentVersion = review.AmendmentVersion, amendedAtUtc = review.AmendedAtUtc,
            rows = rows.RootElement, costs,
            resolvedInOperations = review.Status == "RESOLVED_NO_PRICE_CHANGE" && rows.RootElement.GetArrayLength() == 0 });
    }

    public static OutboxMessage ReplayQuoteDiscrepancyReview(OperationsCase operation, OperationsQuoteDiscrepancyReview review,
        OperationsAcceptedQuoteSnapshot? snapshot, string? originalPayload)
    {
        if (originalPayload is null) return CreateQuoteDiscrepancyReview(operation, review, snapshot);
        if (operation.Id != review.CaseId) throw new ArgumentException("Review belongs to another case.");
        var payload = JsonNode.Parse(originalPayload)?.AsObject() ?? throw new InvalidOperationException("Invalid original review event.");
        // Old events may not contain evidence. Preserve original business fields and
        // existing evidence exactly. Enrich only from the immutable stored request.
        if (payload["evidenceJson"] is not null && !review.SubmittedBy.HasValue)
            return Create("operations.pricing-review.requested.v1", originalPayload, review.Id.ToString("D"));
        payload["evidenceJson"] ??= QuoteReviewEvidence(review, snapshot);
        if (review.SubmittedBy.HasValue)
        {
            payload["SubmittedBy"] = JsonValue.Create(review.SubmittedBy);
            payload["SubmittedByName"] = review.SubmittedByName;
            payload["SubmittedByTeam"] = review.SubmittedByTeam;
            payload["SubmittedAtUtc"] = JsonValue.Create(review.SubmittedAtUtc);
        }
        return Create("operations.pricing-review.requested.v1", payload.ToJsonString(), review.Id.ToString("D"));
    }

    // Queue real internal schedule-change notifications in the same transaction
    // as the business mutation; do not infer an external client's address.
    public static async Task QueueScheduleChangeAsync(OperationsDbContext db, OperationsCase operation,
        string field, string? previous, string? current, string source, CancellationToken ct, Guid? legId = null)
    {
        if (string.IsNullOrWhiteSpace(previous) || string.Equals(previous, current, StringComparison.Ordinal)) return;
        if (field is not ("ETA" or "ETD")) throw new ArgumentException("Unsupported schedule field.", nameof(field));
        var assigned = await db.StageAssignments.AsNoTracking()
            .Where(a => a.CaseStage.CaseId == operation.Id && a.CaseStage.Case.CompanyId == operation.CompanyId &&
                a.ReleasedAtUtc == null && a.CaseStage.Status != "COMPLETED" && a.CaseStage.Status != "SKIPPED")
            .Select(a => a.UserId)
            .Union(db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == operation.Id && s.AssigneeId != null &&
                (s.Status == "READY" || s.Status == "IN_PROGRESS")).Select(s => s.AssigneeId!.Value))
            .ToArrayAsync(ct);
        foreach (var recipient in assigned.Append(operation.ExecutiveUserId).Where(x => x != Guid.Empty).Distinct())
        {
            db.OutboxMessages.Add(Create(NotificationRequested, JsonSerializer.Serialize(new
            {
                notificationType = "operations.schedule.changed", channel = "System",
                entityType = "OperationsCase", entityId = operation.Id.ToString("D"),
                subject = $"Cambio de {field}: {operation.Idtra}",
                body = $"El expediente {operation.Idtra} cambió su {field}: {previous} → {current ?? "Por confirmar"}. Fuente: {source}.",
                idempotencyKey = $"operations:schedule:{operation.Id:D}:{operation.Version}:{field}:{legId?.ToString("D") ?? "case"}:{recipient:D}",
                recipients = new[] { new { userId = recipient.ToString("D"), address = (string?)null } },
                payload = new { caseId = operation.Id, operation.Idtra, field, previous, current, source, legId,
                    route = $"/operations/cases/{operation.Id:D}" }
            })));
        }
    }

    public static OutboxMessage Create(string eventName, string payloadJson, string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(eventName))
            throw new ArgumentException("Event name is required.", nameof(eventName));
        using var parsed = JsonDocument.Parse(payloadJson);
        return new OutboxMessage
        {
            EventId = Guid.NewGuid(),
            EventType = eventName,
            EventName = eventName,
            SourceService = "DholeOperationsService",
            PayloadJson = payloadJson,
            CorrelationId = correlationId,
            Status = OutboxMessageStatus.Pending,
            RetryCount = 0,
            CreatedAtUtc = DateTime.UtcNow
        };
    }
}
