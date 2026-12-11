namespace Dhole.Operations.Domain.Models;

// Draft inputs are separate from OpeningDataJson so edits in Origin/Aperturas
// cannot overwrite them. An issued document must instead be an immutable version.
public sealed class OperationsRoadDocumentDraft
{
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public string PayloadJson { get; set; } = "{}";
    public long Version { get; set; } = 1;
    public Guid UpdatedBy { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
