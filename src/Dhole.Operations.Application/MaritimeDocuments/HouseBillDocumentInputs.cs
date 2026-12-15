namespace Dhole.Operations.Application.MaritimeDocuments;

// Only fields not owned by the operational or commercial source modules.
// Number and issue date are intentionally excluded until the issuance workflow.
public sealed record HouseBillDocumentInputs(string? ForwardingAgent, string? DeliveryAgent,
    string? InitialCarriage, string? FreightPayableAt, string? MovementType, string? FreightPayment)
{
    public bool IsValid() =>
        (FreightPayment is null or "Collect" or "Prepaid") &&
        new[] { ForwardingAgent, DeliveryAgent, InitialCarriage, FreightPayableAt, MovementType }
            .All(value => value is null || value.Length <= 1000);

    public HouseBillDocumentInputs Normalize() => this with
    {
        ForwardingAgent = Clean(ForwardingAgent), DeliveryAgent = Clean(DeliveryAgent),
        InitialCarriage = Clean(InitialCarriage), FreightPayableAt = Clean(FreightPayableAt),
        MovementType = Clean(MovementType)
    };

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public HouseBillDraft Apply(HouseBillDraft inherited) => inherited with
    {
        ForwardingAgent = inherited.ForwardingAgent ?? ForwardingAgent,
        DeliveryAgent = inherited.DeliveryAgent ?? DeliveryAgent,
        InitialCarriage = inherited.InitialCarriage ?? InitialCarriage,
        FreightPayableAt = inherited.FreightPayableAt ?? FreightPayableAt,
        MovementType = inherited.MovementType ?? MovementType,
        FreightPayment = inherited.FreightPayment ?? FreightPayment
    };
}
