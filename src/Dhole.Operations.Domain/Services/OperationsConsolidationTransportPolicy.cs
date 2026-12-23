using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Validation and selection rules shared by the itinerary commands.
/// Calendar ETD is supplied by the existing schedule, never copied into a second calendar.</summary>
public static class OperationsConsolidationTransportPolicy
{
    public static bool Valid(OperationsConsolidationSchedule schedule, OperationsConsolidationTransport transport)
    {
        if (!schedule.Active || schedule.Modality is not ("LCL" or "LTL") ||
            schedule.Id == Guid.Empty || schedule.Id != transport.ScheduleId ||
            transport.Version < 1 ||
            (schedule.Etd.HasValue && transport.Eta.HasValue && transport.Eta.Value < schedule.Etd.Value) ||
            !ValidText(transport.Vessel) || !ValidText(transport.Voyage) || !ValidText(transport.Booking) ||
            (schedule.Modality == "LTL" && (transport.Vessel is not null || transport.Voyage is not null)))
            return false;

        return transport.Equipment.All(e => e.ScheduleId == schedule.Id && e.Id != Guid.Empty &&
                !string.IsNullOrWhiteSpace(e.Number) && ValidText(e.Number) && ValidText(e.Seal)) &&
            transport.Equipment.Select(e => e.Id).Distinct().Count() == transport.Equipment.Count &&
            transport.Equipment.Where(e => e.Active).Select(e => e.Number.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() == transport.Equipment.Count(e => e.Active);
    }

    private static bool ValidText(string? value) => value is null ||
        (!string.IsNullOrWhiteSpace(value) && value.Length <= 250 && value == value.Trim() && !value.Any(char.IsControl));

    /// <summary>Only an unambiguous single active equipment can be inferred.
    /// A multi-equipment consolidation requires the case/leg's explicit assignment.</summary>
    public static bool TryResolveEquipment(OperationsConsolidationTransport transport,
        IReadOnlyCollection<Guid> assignedIds, out OperationsConsolidationEquipment[] equipment)
    {
        equipment = [];
        var active = transport.Equipment.Where(e => e.Active && e.ScheduleId == transport.ScheduleId).ToArray();
        if (assignedIds.Count == 0)
        {
            if (active.Length > 1) return false;
            equipment = active;
            return true;
        }
        if (assignedIds.Any(id => id == Guid.Empty) || assignedIds.Distinct().Count() != assignedIds.Count)
            return false;
        var selected = active.Where(e => assignedIds.Contains(e.Id)).ToArray();
        if (selected.Length != assignedIds.Count) return false;
        equipment = selected;
        return true;
    }

    /// <summary>Resolve allocations only for the exact linked case/leg (null is the origin).
    /// Retired allocations do not become an implicit allocation to a different equipment.</summary>
    public static bool TryResolveAssignedEquipment(OperationsConsolidationTransport transport, Guid caseId,
        Guid? legId, IEnumerable<OperationsConsolidationEquipmentAssignment> assignments,
        out OperationsConsolidationEquipment[] equipment)
    {
        equipment = [];
        if (caseId == Guid.Empty || legId == Guid.Empty) return false;
        var relevant = assignments.Where(a => a.ScheduleId == transport.ScheduleId &&
            a.CaseId == caseId && a.LegId == legId).ToArray();
        var active = relevant.Where(a => a.RetiredAtUtc is null).Select(a => a.EquipmentId).ToArray();
        if (active.Length == 0 && relevant.Length > 0) return false;
        return TryResolveEquipment(transport, active, out equipment);
    }

    /// <summary>Existing persisted links determine the scope, never a number/name or an unrelated HUB.
    /// Do not require a case's commercial modality to equal a downstream leg's transport mode.</summary>
    public static bool AppliesToLeg(OperationsConsolidationSchedule schedule, OperationsCase operation,
        OperationsItineraryLeg leg, string? shipment)
    {
        var modality = OperationsConsolidationSchedulePolicy.LegScheduleModality(shipment, leg);
        return schedule.Active && modality is not null &&
            OperationsConsolidationSchedulePolicy.CanLink(schedule, modality, operation.CompanyId) &&
            leg.CaseId == operation.Id && leg.ConsolidationScheduleId == schedule.Id &&
            operation.Status is not ("COMPLETED" or "CANCELLED" or "CLOSED") &&
            leg.Status != "CANCELLED";
    }
}
