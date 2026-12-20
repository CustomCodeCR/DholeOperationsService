namespace Dhole.Operations.Domain.Models;

/// <summary>Append-only documentary data. A preparation has no approved template or issued file.</summary>
public sealed class OperationsCargoDocumentSnapshot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid CompanyId { get; init; }
    public Guid AnchorCaseId { get; init; }
    public Guid[] SourceCaseIds { get; init; } = [];
    public string ScopeKey { get; init; } = "";
    public string Kind { get; init; } = "";
    public int VersionNumber { get; init; }
    public Guid RequestId { get; init; }
    public Guid CreatedBy { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public string CargoFingerprint { get; init; } = "";
    public string PayloadSha256 { get; init; } = "";
    public string PayloadJson { get; init; } = "";
}
