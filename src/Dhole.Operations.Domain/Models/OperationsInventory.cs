namespace Dhole.Operations.Domain.Models;

// A warehouse stock identity is independent of any IDTRA. Movements are immutable.
public sealed class OperationsInventoryItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompanyId { get; set; }
    public Guid AccountId { get; set; }
    public Guid WarehouseId { get; set; }
    public string Country { get; set; } = "";
    public string Reference { get; set; } = "";
    public string WarehouseLabel { get; set; } = "";
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public long Version { get; set; } = 1;
}
public sealed class OperationsInventoryMovement
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public Guid? CaseId { get; set; }
    public string Kind { get; set; } = "";
    public decimal Delta { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public Guid DocumentId { get; set; }
    public string DocumentName { get; set; } = "";
    public string Reason { get; set; } = "";
    public Guid ActorId { get; set; }
    public DateTimeOffset RecordedAtUtc { get; set; }
}
public sealed class OperationsInventoryCount
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public long CountVersion { get; set; }
    public decimal Registered { get; set; }
    public decimal Physical { get; set; }
    public Guid DocumentId { get; set; }
    public string DocumentName { get; set; } = "";
    public Guid CountedBy { get; set; }
    public DateTimeOffset CountedAtUtc { get; set; }
    public Guid? ReconciledBy { get; set; }
    public DateTimeOffset? ReconciledAtUtc { get; set; }
    public Guid? AdjustmentMovementId { get; set; }
    public string? Resolution { get; set; }
}
