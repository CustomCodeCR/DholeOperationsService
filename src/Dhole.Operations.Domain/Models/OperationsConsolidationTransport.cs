namespace Dhole.Operations.Domain.Models;

/// <summary>Operational transport data for the existing shared calendar identity.
/// Its revision is independent of Pricing's authoritative calendar revision.</summary>
public sealed class OperationsConsolidationTransport
{
    public Guid ScheduleId { get; set; }
    public long Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateOnly? Eta { get; set; }
    public string? Vessel { get; set; }
    public string? Voyage { get; set; }
    public string? Booking { get; set; }
    public List<OperationsConsolidationEquipment> Equipment { get; set; } = [];
}

public sealed class OperationsConsolidationEquipment
{
    public Guid ScheduleId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Number { get; set; } = string.Empty;
    public string? Seal { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>Explicit allocation of an equipment to an original case or one distinct HUB leg.
/// Retired rows retain the assignment history; identifiers are never recycled.</summary>
public sealed class OperationsConsolidationEquipmentAssignment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ScheduleId { get; set; }
    public Guid EquipmentId { get; set; }
    public Guid CaseId { get; set; }
    public Guid? LegId { get; set; }
    public DateTimeOffset? RetiredAtUtc { get; set; }
}
