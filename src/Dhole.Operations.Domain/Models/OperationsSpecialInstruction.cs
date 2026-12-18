namespace Dhole.Operations.Domain.Models;

public sealed class OperationsSpecialInstruction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GroupId { get; set; }
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public Guid TeamId { get; set; }
    public OperationsTeam Team { get; set; } = null!;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = "PENDING";
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UpdatedBy { get; set; }
    public DateTimeOffset? UpdatedAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public long Version { get; set; } = 1;
    public List<OperationsInstructionFollowup> Followups { get; set; } = [];
}

public sealed class OperationsInstructionFollowup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InstructionId { get; set; }
    public OperationsSpecialInstruction Instruction { get; set; } = null!;
    public string Body { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
