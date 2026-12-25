namespace Dhole.Operations.Domain.Models;

public sealed class OperationsRoutingExecution
{
    public Guid CaseId { get; set; }
    public Guid SnapshotId { get; set; }
    public string Fingerprint { get; set; } = "";
    public string State { get; set; } = "PREPARED";
    public string PlanJson { get; set; } = "{}";
    public long Version { get; set; } = 1;
}
public sealed class OperationsRoutingExecutionStage : OperationsCaseStage
{
    public Guid PlanStageId { get; set; }
    public int Sequence { get; set; }
    public string Kind { get; set; } = "";
    public Guid? AssigneeId { get; set; }
    public Guid? TransferRequestId { get; set; }
    public string PlanJson { get; set; } = "{}";
    public string ChecklistJson { get; set; } = "[]";
}
