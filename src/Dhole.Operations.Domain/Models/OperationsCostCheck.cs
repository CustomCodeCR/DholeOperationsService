namespace Dhole.Operations.Domain.Models;

// Independent validation of a specific immutable accepted line and revision.
public sealed class OperationsCostCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public Guid SnapshotId { get; set; }
    public int CommercialRevision { get; set; }
    public string LineId { get; set; } = "";
    public Guid? StageId { get; set; }
    public string Status { get; set; } = "PENDING";
    public string CurrencyCode { get; set; } = "";
    public decimal QuotedAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public decimal Difference { get; set; }
    public string? Reason { get; set; }
    // Generic requested manual charge. Null metadata preserves legacy checks.
    public string? AdditionalName { get; set; }
    public string? AdditionalSection { get; set; }
    public string? AdditionalChargeBasis { get; set; }
    public Guid? AdditionalCatalogItemId { get; set; }
    public string? AdditionalDetailType { get; set; }
    public Guid CheckedBy { get; set; }
    public DateTimeOffset CheckedAtUtc { get; set; }
}
