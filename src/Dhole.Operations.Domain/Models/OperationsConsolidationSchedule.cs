namespace Dhole.Operations.Domain.Models;

/// <summary>Pricing owns maritime schedules; Operations owns company-scoped manual ones.</summary>
public sealed class OperationsConsolidationSchedule
{
    public Guid Id { get; set; }
    public Guid? CompanyId { get; set; }
    public string Source { get; set; } = "OPERATIONS";
    public string Name { get; set; } = "";
    public string Modality { get; set; } = "";
    public string? Origin { get; set; }
    public string? Destination { get; set; }
    public DateOnly? Cutoff { get; set; }
    public string? CargoCutoffAt { get; set; }
    public string? DocumentCutoffAt { get; set; }
    public DateOnly? Etd { get; set; }
    public long Version { get; set; } = 1;
    public bool Active { get; set; } = true;
}
