namespace Dhole.Operations.Application.MaritimeDocuments;

// Preparation model only. An external MBL, an existing HBL and a new own
// HBL are different identities; this model never allocates an official number.
public sealed record HouseBillParty(string? Name, string? Address, string? TaxId,
    string? Phone, string? Email);

public sealed record HouseBillCargoLine(string? ContainerNumber, string? SealNumber,
    string? Marks, string? EquipmentType, int? Packages, string? PackageType,
    string? Description, decimal? GrossWeightKg, decimal? MeasurementCbm);

public sealed record HouseBillChargeAmount(string Currency, decimal Amount);

public sealed record HouseBillDraft(
    string? BookingNumber, string? BillNumber, string? ExportReferences,
    HouseBillParty? Shipper, HouseBillParty? Consignee, HouseBillParty? NotifyParty,
    string? ForwardingAgent, string? DeliveryAgent, string? OriginCountry,
    string? InitialCarriage, string? PlaceOfReceipt, string? Vessel, string? Voyage,
    string? PortOfLoading, string? PortOfDischarge, string? PlaceOfDelivery,
    string? FreightPayableAt, string? MovementType, string? FreightPayment,
    string? Currency, decimal? InternationalFreight, DateOnly? IssueDate,
    IReadOnlyList<HouseBillCargoLine>? Lines,
    HouseBillChargeAmount? OriginCharges = null, HouseBillChargeAmount? ThcCharges = null,
    HouseBillChargeAmount? LandFreight = null, bool IncludeExw = false, bool IncludeThc = false,
    bool PanamaCostaRica = false);

public sealed record HouseBillTotals(long? Packages, decimal? GrossWeightKg, decimal? MeasurementCbm);

public static class HouseBillDraftRules
{
    public const string ForwardingAgent = "ADUANERA CASTRO FALLAS\nAGENTE DE CARGA MULTIMODALTRANSPORTATION\n+506 2272-6772\nCASA MATRIZ COSTA RICA";
    public const string DeliveryAgent = "OFICINA REGIONAL ADUANERA CASTRO FALLAS\nAGENTE DE CARGA MULTIMODALTRANSPORTATION\n+506 2272-6772\nCASA MATRIZ COSTA RICA";

    public static (string? Payment, string? PayableAt) Payment(string? incoterm, string? pol, string? pod)
    {
        var code = incoterm is null ? null : System.Text.RegularExpressions.Regex.Match(incoterm.Trim().ToUpperInvariant(), @"^[A-Z]{3}\b").Value;
        return code switch
        {
            "EXW" or "FCA" or "FAS" or "FOB" => ("Collect", pod),
            "CFR" or "CIF" or "CPT" or "CIP" or "DPU" or "DAP" or "DDP" => ("Prepaid", pol),
            _ => (null, null)
        };
    }

    // Null means not confirmed. Never silently turn unknown quantities into zero.
    // Totals are computed from the same per-cargo rows that will be printed.
    public static HouseBillTotals Totals(HouseBillDraft draft)
    {
        var lines = draft.Lines ?? [];
        if (lines.Count == 0 || lines.Count > 200 || lines.Any(l => l is null))
            return new(null, null, null);
        return new(
            lines.All(l => l.Packages is >= 1 and <= 10000000) ? lines.Sum(l => (long)l.Packages!.Value) : null,
            lines.All(l => ValidPositiveMeasure(l.GrossWeightKg)) ? lines.Sum(l => l.GrossWeightKg!.Value) : null,
            lines.All(l => ValidPositiveMeasure(l.MeasurementCbm)) ? lines.Sum(l => l.MeasurementCbm!.Value) : null);
    }

    private static bool ValidPositiveMeasure(decimal? value) =>
        value is > 0 and <= 1000000000m && decimal.Round(value.Value, 3) == value.Value;

    private static bool ValidAmount(decimal? value) => value is null ||
        (value is >= 0 and <= 1000000000m && decimal.Round(value.Value, 2) == value.Value);

    public static bool ValidCharge(HouseBillChargeAmount? charge) => charge is null ||
        (charge.Currency is { Length: 3 } && charge.Currency.All(c => c is >= 'A' and <= 'Z') && ValidAmount(charge.Amount));

    private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);
    private static bool Fits(string? value, int limit) => value is null || value.Length <= limit;
    private static bool ValidParty(HouseBillParty? p) => p is null ||
        (Fits(p.Name, 300) && Fits(p.Address, 1000) && Fits(p.TaxId, 120) &&
        Fits(p.Phone, 120) && Fits(p.Email, 320));

    // Drafts may be incomplete, not malformed. Source records remain authoritative.
    public static IReadOnlyList<string> ValidateDraft(HouseBillDraft draft)
    {
        var errors = new List<string>();
        if (draft.FreightPayment is not (null or "Collect" or "Prepaid"))
            errors.Add("INVALID_FREIGHT_PAYMENT");
        if (draft.Currency is not null && (draft.Currency.Length != 3 ||
            !draft.Currency.All(c => c is >= 'A' and <= 'Z')))
            errors.Add("INVALID_CURRENCY");
        if (!ValidAmount(draft.InternationalFreight)) errors.Add("INVALID_FREIGHT");
        if (!ValidCharge(draft.OriginCharges) || !ValidCharge(draft.ThcCharges) || !ValidCharge(draft.LandFreight) ||
            (!draft.PanamaCostaRica && draft.LandFreight is not null)) errors.Add("INVALID_DOCUMENT_CHARGES");
        if (draft.InternationalFreight.HasValue && !Present(draft.Currency))
            errors.Add("FREIGHT_CURRENCY_REQUIRED");
        if (!ValidParty(draft.Shipper) || !ValidParty(draft.Consignee) || !ValidParty(draft.NotifyParty))
            errors.Add("INVALID_PARTY");
        if (new[] { draft.BookingNumber, draft.BillNumber, draft.ExportReferences, draft.ForwardingAgent,
            draft.DeliveryAgent, draft.OriginCountry, draft.InitialCarriage, draft.PlaceOfReceipt,
            draft.Vessel, draft.Voyage, draft.PortOfLoading, draft.PortOfDischarge, draft.PlaceOfDelivery,
            draft.FreightPayableAt, draft.MovementType }.Any(v => !Fits(v, 1000)))
            errors.Add("INVALID_HEADER");
        var lines = draft.Lines;
        if (lines is null || lines.Count > 200 || lines.Any(l => l is null ||
            l.Packages is <= 0 or > 10000000 ||
            (l.GrossWeightKg.HasValue && !ValidPositiveMeasure(l.GrossWeightKg)) ||
            (l.MeasurementCbm.HasValue && !ValidPositiveMeasure(l.MeasurementCbm)) ||
            !Fits(l.ContainerNumber, 64) || !Fits(l.SealNumber, 128) ||
            !Fits(l.Marks, 500) || !Fits(l.EquipmentType, 120) ||
            !Fits(l.PackageType, 120) || !Fits(l.Description, 2000)))
            errors.Add("INVALID_CARGO_LINES");
        return errors;
    }

    // These are minimum preparation blockers, not an issuance authorization.
    // Number reservation, evidence, permissions, legal template approval and
    // immutable document registration must be verified by the issuing workflow.
    public static IReadOnlyList<string> ReadinessBlockers(HouseBillDraft draft, bool fullContainer)
    {
        var errors = ValidateDraft(draft).ToList();
        if (!Present(draft.BillNumber)) errors.Add("HBL_NUMBER_REQUIRED");
        if (!Present(draft.BookingNumber)) errors.Add("BOOKING_REQUIRED");
        if (!Present(draft.Shipper?.Name) || !Present(draft.Shipper?.Address))
            errors.Add("SHIPPER_REQUIRED");
        if (!Present(draft.Consignee?.Name) || !Present(draft.Consignee?.Address))
            errors.Add("CONSIGNEE_REQUIRED");
        if (!Present(draft.NotifyParty?.Name) || !Present(draft.NotifyParty?.Address))
            errors.Add("NOTIFY_REQUIRED");
        if (!Present(draft.OriginCountry) || !Present(draft.PortOfLoading) ||
            !Present(draft.PortOfDischarge) || !Present(draft.PlaceOfDelivery))
            errors.Add("ROUTE_REQUIRED");
        if (!Present(draft.Vessel) || !Present(draft.Voyage)) errors.Add("VESSEL_VOYAGE_REQUIRED");
        if (!Present(draft.FreightPayment)) errors.Add("FREIGHT_PAYMENT_REQUIRED");
        if (!draft.IssueDate.HasValue) errors.Add("ISSUE_DATE_REQUIRED");
        if (draft.IncludeExw && draft.OriginCharges is null) errors.Add("EXW_CHARGES_REQUIRED");
        if (draft.IncludeThc && draft.ThcCharges is null) errors.Add("THC_CHARGES_REQUIRED");
        if (draft.PanamaCostaRica && draft.LandFreight is null) errors.Add("LAND_FREIGHT_REQUIRED");
        var lines = draft.Lines ?? [];
        if (lines.Count == 0 || lines.Any(l => l is null || !Present(l.Description) ||
            (fullContainer && (!Present(l.ContainerNumber) || !Present(l.SealNumber) || !Present(l.EquipmentType)))))
            errors.Add("CARGO_DETAILS_REQUIRED");
        if (fullContainer && lines.Any(l => l is not null && !Present(l.PackageType)))
            errors.Add("PACKAGE_TYPE_REQUIRED");
        var totals = Totals(draft);
        if (totals.Packages is null || totals.GrossWeightKg is null || totals.MeasurementCbm is null)
            errors.Add("CARGO_TOTALS_INCOMPLETE");
        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }
}
