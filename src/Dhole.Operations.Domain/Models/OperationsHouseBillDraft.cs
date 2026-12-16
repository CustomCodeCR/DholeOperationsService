namespace Dhole.Operations.Domain.Models;

// Only document-owned inputs are persisted here. CRM, cargo and commercial
// data are always projected from their authoritative modules, not overwritten.
public sealed class OperationsHouseBillDraft
{
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public string PayloadJson { get; set; } = "{}";
    public long Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
