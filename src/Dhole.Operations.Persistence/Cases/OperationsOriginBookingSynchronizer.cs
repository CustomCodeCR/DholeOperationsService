using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Single booking status transition for both direct origin edits and shared transport updates.</summary>
public static class OperationsOriginBookingSynchronizer
{
    public static async Task TryAdvanceAsync(OperationsCase operation, Guid actor,
        OperationsDbContext db, bool incomingShippingOrder, CancellationToken ct, bool bookingReferenceSaved = false)
    {
        if (operation.Status is "CANCELLED" or "COMPLETED") return;
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        if (bookingReferenceSaved)
        {
            // Only the authorized planning command opts in, after validating and persisting its draft.
            // The existing AIR details path also exposes a booking number.
            if (!OperationsOriginStatusPolicy.Allowed(operation.ModalityCode, operation.OpeningDataJson).Contains("BOOKING_READY") ||
                !(OperationsOriginBookingPolicy.Applies(operation.ModalityCode, data["transportType"]?.ToString()) ||
                  operation.ModalityCode == "AIR" && OperationsAirChecklistPolicy.Applies(operation.ModalityCode, data)) ||
                !OperationsOriginBookingPolicy.HasValidReference(data["bookingNumber"]?.ToString())) return;
        }
        else
        {
            // Preserve the existing evidence-driven reconciliation and document path.
            if (OperationsMaritimeChecklistPolicy.Applies(operation.ModalityCode, data)) return;
            if (!OperationsOriginBookingPolicy.Applies(operation.ModalityCode, data["transportType"]?.ToString()) ||
                !OperationsOriginBookingPolicy.HasBookingData(data["bookingNumber"]?.ToString(), data["bookingConfirmedDate"]?.ToString())) return;
        }
        var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == operation.Id &&
            s.DepartmentCode == "COORDINACION_ORIGEN", ct);
        if (stage is null || stage.Status is not ("READY" or "IN_PROGRESS")) return;
        // The same planning patch may already have created a tracked progress record.
        var progress = db.OriginProgress.Local.SingleOrDefault(x => x.CaseStageId == stage.Id) ??
            await db.OriginProgress.SingleOrDefaultAsync(x => x.CaseStageId == stage.Id, ct);
        var advanceBooking = bookingReferenceSaved
            ? OperationsOriginBookingPolicy.CanAdvanceOnReference(data["bookingNumber"]?.ToString(), progress?.StatusCode, progress?.ActualDepartureAtUtc is not null)
            : OperationsOriginBookingPolicy.CanAdvance(progress?.StatusCode, progress?.ActualDepartureAtUtc is not null);
        var advanceTerminal = !bookingReferenceSaved && progress?.ActualDepartureAtUtc is null && (advanceBooking || progress?.StatusCode == "BOOKING_READY") &&
            OperationsFclChecklistPolicy.Applies(operation.ModalityCode, data) && OperationsFclChecklistPolicy.TerminalDelivered(data, DateTimeOffset.UtcNow);
        if (!advanceBooking && !advanceTerminal) return;
        var hasRequiredEvidence = bookingReferenceSaved || incomingShippingOrder || await db.Documents.AsNoTracking().AnyAsync(d =>
            d.Status != "REMOVED" && d.CaseId == operation.Id && d.OwnerStageId != null && d.OwnerStage != null &&
            d.OwnerStage.CaseId == operation.Id && d.AccessClass == OperationsDocumentPolicy.Operational &&
            (d.DocumentTypeCode == "SHIPPING_ORDER" || d.DocumentTypeCode == "GENERATED_SHIPPING_ORDER") &&
            (d.Status != "REMOVED" && d.Status != "ANNULLED") && d.Versions.Any(v => v.RemovedAtUtc == null && v.ReviewStatus != "ANNULLED"), ct);
        if (!hasRequiredEvidence) return;
        if (progress is null)
        {
            progress = new OperationsOriginProgress { CaseStageId = stage.Id, Version = 0 };
            db.OriginProgress.Add(progress);
        }
        var before = progress.StatusCode;
        progress.StatusCode = advanceTerminal ? "PORT_OF_LOADING" : "BOOKING_READY";
        progress.UpdatedAtUtc = DateTimeOffset.UtcNow;
        progress.Version++;
        if (stage.Status == "READY")
        {
            stage.Status = "IN_PROGRESS";
            stage.StartedAtUtc ??= DateTimeOffset.UtcNow;
            stage.Version++;
        }
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, actor, "operations.origin.status.changed",
            new { status = before }, new { status = progress.StatusCode, progress.Version, source = bookingReferenceSaved ? "BOOKING_REFERENCE_SAVED" : advanceTerminal ? "TERMINAL_EVIDENCE" : "BOOKING_EVIDENCE" });
        db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.origin.status-changed.v1",
            JsonSerializer.Serialize(new { caseId = operation.Id, stageId = stage.Id,
                statusCode = progress.StatusCode, version = operation.Version })));
    }

}
