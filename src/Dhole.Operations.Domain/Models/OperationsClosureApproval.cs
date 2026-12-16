namespace Dhole.Operations.Domain.Models;

/// <summary>Immutable independent sign-off for one specific operational evidence revision.</summary>
public sealed class OperationsClosureApproval
{
    public Guid RequestId { get; set; }
    public Guid CaseId { get; set; }
    public string Kind { get; set; } = "";
    public Guid ApprovedBy { get; set; }
    public long ExpectedCaseVersion { get; set; }
    public long ApprovedAtCaseVersion { get; set; }
    public string ChecklistJson { get; set; } = "[]";
    public string Evidence { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public DateTimeOffset ApprovedAtUtc { get; set; }
}
