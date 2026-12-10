namespace Dhole.Operations.Domain.Models;

public sealed class OperationsGcfAnnualSequence
{
    public int Year { get; set; }
    public long LastNumber { get; set; }
}

public sealed class OperationsGcfReference
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = "";
    public string OwnerKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? ParentCode { get; set; }
    public long? ChildNumber { get; set; }
    public DateTimeOffset IssuedAtUtc { get; set; }
    public DateTimeOffset? RetiredAtUtc { get; set; }
    public Guid? IssuedBy { get; set; }
    public Guid? RetiredBy { get; set; }
}
