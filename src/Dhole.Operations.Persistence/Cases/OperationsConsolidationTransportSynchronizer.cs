using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsConsolidationTransportSynchronizer
{
    /// <summary>Caller owns the transaction. Persist the transport revision first, then all
    /// current links, audit, checklist and outbox before committing. The same logic is used
    /// by the late-link reconciler; no case-level edit grant is needed to inherit an authorized schedule.</summary>
    public static async Task<int> SynchronizeAsync(OperationsDbContext db,
        OperationsConsolidationSchedule schedule, OperationsConsolidationTransport transport,
        Guid actor, CancellationToken ct, Guid? onlyCase = null)
    {
        if (!schedule.Active || schedule.Id != transport.ScheduleId || actor == Guid.Empty) return 0;
        var original = db.Cases.AsNoTracking().ForConsolidation(schedule.Id).Select(c => c.Id);
        var linked = db.ItineraryLegs.AsNoTracking().Where(l => l.ConsolidationScheduleId == schedule.Id && l.Status != "CANCELLED").Select(l => l.CaseId);
        var ids = await db.Cases.AsNoTracking().Where(c => (original.Contains(c.Id) || linked.Contains(c.Id)) &&
            c.Status != "COMPLETED" && c.Status != "CANCELLED" && c.Status != "CLOSED" &&
            (schedule.Source == "PRICING" || c.CompanyId == schedule.CompanyId) &&
            (!onlyCase.HasValue || c.Id == onlyCase.Value)).OrderBy(c => c.Id).Select(c => c.Id).ToArrayAsync(ct);
        var assignments = await db.ConsolidationEquipmentAssignments.AsNoTracking().Where(a => a.ScheduleId == schedule.Id).ToArrayAsync(ct);
        void PersistSingleAllocation(OperationsConsolidationTransportProjection.Snapshot snapshot, Guid caseId, Guid? legId)
        {
            if (snapshot.EquipmentResolved && snapshot.Equipment.Length == 1 &&
                !assignments.Any(a => a.CaseId == caseId && a.LegId == legId))
                db.ConsolidationEquipmentAssignments.Add(new OperationsConsolidationEquipmentAssignment
                    { ScheduleId = schedule.Id, CaseId = caseId, LegId = legId, EquipmentId = snapshot.Equipment[0].Id });
        }
        int count = 0;
        foreach (var id in ids)
        {
            var key = "operations-collaboration:" + id.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
            var operation = await db.Cases.SingleAsync(c => c.Id == id, ct);
            await db.Entry(operation).ReloadAsync(ct);
            if (operation.Status is "COMPLETED" or "CANCELLED" or "CLOSED") continue;
            bool changed = false, origin = false;
            var previousOpening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            if (OperationsConsolidationTransportProjection.OwnsOrigin(schedule, operation))
            {
                var before = OperationsCargoMeasurements.Parse(operation.OpeningDataJson)["sharedTransport"]?.DeepClone();
                var snapshot = OperationsConsolidationTransportProjection.Build(schedule, transport, id, null, assignments);
                PersistSingleAllocation(snapshot, id, null);
                var calendarChanged = OperationsConsolidationSchedulePolicy.Apply(operation, schedule);
                origin = OperationsConsolidationTransportProjection.ApplyOrigin(operation, snapshot) || calendarChanged;
                if (origin)
                {
                    changed = true;
                    OperationsAuditWriter.Case(db, id, null, actor, "operations.origin.planning.updated", before,
                        new { source = "CONSOLIDATION_TRANSPORT", snapshot });
                }
            }
            var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
            var shipment = opening["shipmentType"]?.ToString()?.Trim().ToUpperInvariant() ?? operation.ModalityCode;
            if (origin)
            {
                var route = await db.ItineraryLegs.Where(l => l.CaseId == id && l.Status != "CANCELLED").ToArrayAsync(ct);
                var (departure, arrival) = OperationsItineraryCalendarPolicy.OriginLegs(opening, route);
                var departureChanged = previousOpening["etm"]?.ToString() != opening["etm"]?.ToString();
                var arrivalChanged = previousOpening["eta"]?.ToString() != opening["eta"]?.ToString();
                // No implicit allocation or cross-HUB synchronization: only unlinked
                // origin boundaries inherit these dates. Explicit linked legs are handled below.
                foreach (var leg in route.Where(l => l.Status != "COMPLETED" && l.ConsolidationScheduleId == null &&
                    (departureChanged && l.Id == departure?.Id || arrivalChanged && l.Id == arrival?.Id)))
                {
                    var before = new { leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc, leg.Version };
                    var etd = departureChanged && leg.Id == departure?.Id ? OperationsItineraryCalendarPolicy.Date(opening["etm"]?.ToString())
                        : OperationsItineraryCalendarPolicy.Date(leg.EstimatedDepartureAtUtc, leg.EstimatedDepartureOffsetMinutes);
                    var eta = arrivalChanged && leg.Id == arrival?.Id ? OperationsItineraryCalendarPolicy.Date(opening["eta"]?.ToString())
                        : OperationsItineraryCalendarPolicy.Date(leg.EstimatedArrivalAtUtc, leg.EstimatedArrivalOffsetMinutes);
                    if (!OperationsItineraryCalendarPolicy.Valid(etd, eta)) continue;
                    var dateChanged = departureChanged && leg.Id == departure?.Id && OperationsItineraryCalendarPolicy.SetDeparture(leg, etd, "CONSOLIDATION");
                    dateChanged |= arrivalChanged && leg.Id == arrival?.Id && OperationsItineraryCalendarPolicy.SetArrival(leg, eta, "CONSOLIDATION");
                    if (!dateChanged) continue;
                    leg.Version++;
                    OperationsAuditWriter.Case(db, id, leg.TransitStageId, actor, "operations.itinerary.estimates.synchronized",
                        before, new { leg.Id, leg.EstimatedDepartureAtUtc, leg.EstimatedArrivalAtUtc, leg.Version });
                    db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                        JsonSerializer.Serialize(new { caseId = id, legId = leg.Id, version = operation.Version + 1 })));
                }
            }
            var legs = await db.ItineraryLegs.Where(l => l.CaseId == id && l.ConsolidationScheduleId == schedule.Id && l.Status != "CANCELLED").ToArrayAsync(ct);
            foreach (var leg in legs)
            {
                if (!OperationsConsolidationTransportPolicy.AppliesToLeg(schedule, operation, leg, shipment)) continue;
                var before = leg.ConsolidationTransportSnapshotJson;
                var snapshot = OperationsConsolidationTransportProjection.Build(schedule, transport, id, leg.Id, assignments);
                PersistSingleAllocation(snapshot, id, leg.Id);
                if (!OperationsConsolidationTransportProjection.ApplyLeg(leg, snapshot)) continue;
                leg.Version++; changed = true;
                OperationsAuditWriter.Case(db, id, leg.TransitStageId, actor, "operations.itinerary.transport.synchronized",
                    before is null ? null : JsonSerializer.Deserialize<JsonElement>(before), new { legId = leg.Id, snapshot });
                db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.itinerary.changed.v1",
                    JsonSerializer.Serialize(new { caseId = id, legId = leg.Id, version = operation.Version + 1 })));
            }
            if (!changed) continue;
            operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            if (origin && schedule.Modality == "LCL" && OperationsOriginBookingPolicy.HasValidReference(transport.Booking))
                await OperationsOriginBookingSynchronizer.TryAdvanceAsync(operation, actor, db, false, ct, true);
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new { caseId = id, version = operation.Version })));
            await db.SaveChangesAsync(ct);
            await OperationsChecklistSynchronizer.ReconcileAsync(db, id, ct);
            await db.SaveChangesAsync(ct);
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }
}
