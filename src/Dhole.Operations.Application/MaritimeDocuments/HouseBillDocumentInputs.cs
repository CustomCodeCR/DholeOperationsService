namespace Dhole.Operations.Application.MaritimeDocuments;

// Only fields not owned by the operational or commercial source modules.
// Number and issue date are intentionally excluded until the issuance workflow.
public sealed record HouseBillDocumentInputs(string? ForwardingAgent, string? DeliveryAgent,
    string? InitialCarriage, string? FreightPayableAt, string? MovementType, string? FreightPayment,
    bool IncludeExw = false, bool IncludeThc = false, decimal? ThcAmount = null, string? ThcCurrency = null)
{
    public bool IsValid() =>
        (FreightPayment is null or "Collect" or "Prepaid") &&
        (!IncludeThc || (ThcAmount is null || (ThcAmount is >= 0 and <= 1000000000m &&
            decimal.Round(ThcAmount.Value, 2) == ThcAmount.Value && ThcCurrency?.Trim() is { Length: 3 } iso &&
            iso.ToUpperInvariant().All(c => c is >= 'A' and <= 'Z')))) &&
        new[] { ForwardingAgent, DeliveryAgent, InitialCarriage, FreightPayableAt, MovementType }
            .All(value => value is null || value.Length <= 1000);

    public HouseBillDocumentInputs Normalize() => this with
    {
        ForwardingAgent = Clean(ForwardingAgent), DeliveryAgent = Clean(DeliveryAgent),
        InitialCarriage = Clean(InitialCarriage), FreightPayableAt = Clean(FreightPayableAt),
        MovementType = Clean(MovementType),
        ThcAmount = IncludeThc ? ThcAmount : null,
        ThcCurrency = IncludeThc && ThcAmount.HasValue ? Clean(ThcCurrency)?.ToUpperInvariant() : null
    };

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Only these selections and the manually recorded THC/D amount are document-owned.
    public HouseBillDraft ApplyCharges(HouseBillDraft inherited) => inherited with
    {
        IncludeExw = IncludeExw, IncludeThc = IncludeThc,
        ThcCharges = IncludeThc && ThcAmount.HasValue && ThcCurrency is { Length: 3 }
            ? new HouseBillChargeAmount(ThcCurrency.ToUpperInvariant(), ThcAmount.Value) : null
    };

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
