using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Projection contains execution references, never cargo quantities or commercial fields.
/// A historical snapshot is retained after unlinking; only the current link grants updates.</summary>
public static class OperationsConsolidationTransportProjection
{
    public sealed record EquipmentReference(Guid Id, string Number, string? Seal);
    public sealed record Snapshot(Guid ScheduleId, long ScheduleVersion, long TransportVersion, string Modality,
        string? Etd, string? Eta, string? Vessel, string? Voyage, string? Booking,
        bool EquipmentResolved, EquipmentReference[] Equipment);
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static bool OwnsOrigin(OperationsConsolidationSchedule schedule, OperationsCase operation)
    {
        if (operation.Status is "COMPLETED" or "CANCELLED" or "CLOSED" ||
            !OperationsConsolidationSchedulePolicy.CanLink(schedule, operation.ModalityCode, operation.CompanyId)) return false;
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        return Guid.TryParse(data[schedule.Source == "PRICING" ? "consolidationId" : "sharedItineraryId"]?.ToString(), out var id)
            && id == schedule.Id;
    }

    public static Snapshot Build(OperationsConsolidationSchedule schedule, OperationsConsolidationTransport transport,
        Guid caseId, Guid? legId, IEnumerable<OperationsConsolidationEquipmentAssignment> assignments)
    {
        var resolved = OperationsConsolidationTransportPolicy.TryResolveAssignedEquipment(transport, caseId, legId, assignments, out var equipment);
        return new(schedule.Id, schedule.Version, transport.Version, schedule.Modality,
            schedule.Etd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            transport.Eta?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            transport.Vessel, transport.Voyage, transport.Booking, resolved,
            equipment.OrderBy(e => e.Id).Select(e => new EquipmentReference(e.Id, e.Number, e.Seal)).ToArray());
    }

    public static string Serialize(Snapshot snapshot) => JsonSerializer.Serialize(snapshot, Options);

    public static bool ApplyOrigin(OperationsCase operation, Snapshot snapshot)
    {
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var next = JsonSerializer.SerializeToNode(snapshot, Options)!;
        var previous = data["sharedTransport"] as JsonObject;
        var sameSchedule = previous?["scheduleId"]?.ToString() == snapshot.ScheduleId.ToString("D");
        var changed = !JsonNode.DeepEquals(previous, next);
        // Only owned fields are changed. Blank new data does not erase a pre-existing
        // manual reference; clearing a previously inherited value clears that field.
        void Assign(string key, string? value, string oldKey)
        {
            if (value is null && !(sameSchedule && previous?[oldKey] is not null)) return;
            if (data[key]?.ToString() == value) return;
            data[key] = value; changed = true;
        }
        Assign("etm", snapshot.Etd, "etd");
        Assign("eta", snapshot.Eta, "eta");
        if (snapshot.Modality == "LCL")
        {
            Assign("departureVessel", snapshot.Vessel, "vessel");
            Assign("departureVoyage", snapshot.Voyage, "voyage");
            Assign("bookingNumber", snapshot.Booking, "booking");
        }
        else
        {
            Assign("roadReservationReference", snapshot.Booking, "booking");
        }
        // Equipment stays in the distinct transport projection instead of creating
        // fictitious cargo/equipment lines or altering shipments' measured quantities.
        if (!changed) return false;
        data["sharedTransport"] = next;
        operation.OpeningDataJson = data.ToJsonString();
        return true;
    }

    /// <summary>Case edits cannot overwrite an itinerary-owned value or forge a transport snapshot.
    /// A change of association retains the previous snapshot only as history.</summary>
    public static void PreserveInheritedOrigin(JsonObject data, JsonObject previous)
    {
        var snapshot = previous["sharedTransport"] as JsonObject;
        if (snapshot is null) { data.Remove("sharedTransport"); return; }
        data["sharedTransport"] = snapshot.DeepClone();
        var scheduleId = snapshot["scheduleId"]?.ToString();
        if (!Guid.TryParse(scheduleId, out var owningId) ||
            !(Guid.TryParse(data["sharedItineraryId"]?.ToString(), out var shared) && shared == owningId ||
              Guid.TryParse(data["consolidationId"]?.ToString(), out var pricing) && pricing == owningId)) return;
        void Restore(string field, string snapshotField)
        {
            if (snapshot[snapshotField] is not null)
                data[field] = snapshot[snapshotField]!.DeepClone();
        }
        Restore("etm", "etd"); Restore("eta", "eta");
        if (snapshot["modality"]?.ToString() == "LCL")
        {
            Restore("departureVessel", "vessel"); Restore("departureVoyage", "voyage");
            Restore("bookingNumber", "booking");
        }
        else Restore("roadReservationReference", "booking");
    }

    public static bool ApplyLeg(OperationsItineraryLeg leg, Snapshot snapshot)
    {
        var json = Serialize(snapshot);
        var previous = leg.ConsolidationTransportSnapshotJson is null ? null : JsonNode.Parse(leg.ConsolidationTransportSnapshotJson);
        var changed = !JsonNode.DeepEquals(previous, JsonNode.Parse(json));
        leg.ConsolidationTransportSnapshotJson = json;
        // The existing itinerary calendar policy encodes dates, never actual movement times.
        if (leg.Status is "COMPLETED" or "CANCELLED") return changed;
        var sameSchedule = previous?["scheduleId"]?.ToString() == snapshot.ScheduleId.ToString("D");
        var ownsDeparture = snapshot.Etd is not null || sameSchedule && previous?["etd"] is not null;
        var ownsArrival = snapshot.Eta is not null || sameSchedule && previous?["eta"] is not null;
        var etd = ownsDeparture ? OperationsItineraryCalendarPolicy.Date(snapshot.Etd)
            : OperationsItineraryCalendarPolicy.Date(leg.EstimatedDepartureAtUtc, leg.EstimatedDepartureOffsetMinutes);
        var eta = ownsArrival ? OperationsItineraryCalendarPolicy.Date(snapshot.Eta)
            : OperationsItineraryCalendarPolicy.Date(leg.EstimatedArrivalAtUtc, leg.EstimatedArrivalOffsetMinutes);
        if (OperationsItineraryCalendarPolicy.Valid(etd, eta))
        {
            if (ownsDeparture) changed |= OperationsItineraryCalendarPolicy.SetDeparture(leg, etd, "CONSOLIDATION");
            if (ownsArrival) changed |= OperationsItineraryCalendarPolicy.SetArrival(leg, eta, "CONSOLIDATION");
        }
        return changed;
    }
}
