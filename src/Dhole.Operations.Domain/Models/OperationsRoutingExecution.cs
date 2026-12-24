namespace Dhole.Operations.Domain.Models;

// Separate, additive execution instances. The legacy department key and historical records stay intact.
public sealed class OperationsRoutingExecution
{
    public Guid CaseId { get; set; }
    public Guid SnapshotId { get; set; }
    public string Fingerprint { get; set; } = "";
    public string State { get; set; } = "PREPARED";
    public string PlanJson { get; set; } = "{}";
    public long Version { get; set; } = 1;
}
public sealed class OperationsRoutingExecutionStage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public Guid PlanStageId { get; set; }
    public int Sequence { get; set; }
    public string Department { get; set; } = "";
    public string Kind { get; set; } = "";
    public Guid TeamId { get; set; }
    public Guid? AssigneeId { get; set; }
    public Guid? TransferRequestId { get; set; }
    public string State { get; set; } = "PENDING";
    public string PlanJson { get; set; } = "{}";
    public string ChecklistJson { get; set; } = "[]";
    public DateTimeOffset? StartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public long Version { get; set; } = 1;
}
