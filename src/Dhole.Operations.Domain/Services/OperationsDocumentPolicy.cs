namespace Dhole.Operations.Domain.Services;

/// <summary>Conservative initial allowlist. Historical and commercial documents
/// are never made transversal by guessing from a file name or MIME type.</summary>
public static class OperationsDocumentPolicy
{
    public const string Operational = "OPERATIONAL";
    public const string StorageSource = "DholeOperationsService";
    public const string StorageEntityType = "OperationsCaseStageDocument";

    public static readonly string[] DocumentTypes = ["HBL", "MBL", "HAWB", "MAWB", "MSDS", "DG_ACCEPTANCE", "BOOKING", "SHIPPING_ORDER", "BOOKING_REQUEST", "SHIPPING_INSTRUCTIONS", "COMMERCIAL_INVOICE", "PACKING_LIST", "LOADING_ORDER", "CERTIFICATE_OF_ORIGIN", "CUSTOMS_DECLARATION", "DELIVERY_ORDER", "ARRIVAL_NOTICE", "PRE_ALERT", "PROOF_OF_DELIVERY", "CUSTOMS_RELEASE", "DOCUMENTARY_RELEASE", "EQUIPMENT_RETURN_PROOF", "FREE_DAYS_CONDITION", "INSURANCE_CERTIFICATE", "TRANSPORT_INSTRUCTIONS", "CARGO_MANIFEST", "WAREHOUSE_RECEIPT", "ROAD_WAYBILL", "CARTA_PORTE", "BORDER_TRANSIT_DOCUMENT", "OTHER", "VGM", "SEA_WAYBILL", "TELEX_RELEASE", "ORIGINAL_BL", "AIR_BOOKING_CONFIRMATION", "AIR_SHIPPING_INSTRUCTIONS", "ROAD_BOL", "CUSTOMS_TRANSIT_DOCUMENT", "BORDER_CROSSING_DOCUMENT", "CONSOLIDATION_DOCUMENT", "PURCHASE_ORDER", "SPECIAL_CERTIFICATE", "TRACEABILITY_LETTER", "DELAY_LETTER", "RECEIVED_DRAFT_HBL", "RECEIVED_DRAFT_MBL", "RECEIVED_DRAFT_HAWB", "DRAFT_BOOKING_REQUEST", "DRAFT_SHIPPING_ORDER", "DRAFT_SHIPPING_INSTRUCTIONS", "DRAFT_HBL", "DRAFT_PACKING_LIST", "DRAFT_PRE_ALERT", "DRAFT_ARRIVAL_NOTICE", "DRAFT_DELIVERY_ORDER", "DRAFT_TRANSPORT_INSTRUCTIONS", "DRAFT_CARGO_MANIFEST", "GENERATED_BOOKING_REQUEST", "GENERATED_SHIPPING_ORDER", "GENERATED_SHIPPING_INSTRUCTIONS", "GENERATED_HBL", "GENERATED_PACKING_LIST", "GENERATED_PRE_ALERT", "GENERATED_ARRIVAL_NOTICE", "GENERATED_DELIVERY_ORDER", "GENERATED_TRANSPORT_INSTRUCTIONS", "GENERATED_CARGO_MANIFEST", "PA_ZONE_EXIT", "PA_INTERNAL_TRANSIT", "PA_DMC_ENTRY", "PA_TRANSFER_PROOF", "PA_SUPPLIER_INVOICE", "PA_SETTLEMENT_SUPPORT", "PA_EXTRA_COST_AUTHORIZATION","REG_TAX_PAYMENT_RECEIPT","CR_DUA_ANTICIPATED","CR_DUA_REDESTINATION","PA_DMC_EXIT","DUCA_T","DUCA_F","REEXPORT_CERTIFICATE"];

    public static string? NormalizeType(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        return code is not null && DocumentTypes.Contains(code, StringComparer.Ordinal) ? code : null;
    }

    public static readonly string[] DocumentDepartments = ["APERTURAS", "DOCUMENTACION", "COORDINACION_ORIGEN", "TRANSITO", "PANAMA", "COSTA_RICA", "DESTINO_NI", "DESTINO_HN", "DESTINO_SV", "DESTINO_GT", "DESTINO_US"];

    public static string? NormalizeDepartment(string? value) => value?.Trim().ToUpperInvariant() is { } code &&
        (DocumentDepartments.Contains(code, StringComparer.Ordinal) || OperationsItineraryPolicy.DestinationCountry(code) is not null) ? code : null;

    public static bool SupportsMime(string? mime) => mime is "application/pdf" or "image/png" or "image/jpeg" or "image/webp" or "image/gif";

    public static bool SupportsOwner(string? department) =>
        department is "APERTURAS" or "COORDINACION_ORIGEN" or "DOCUMENTACION" or "TRANSITO" ||
        OperationsItineraryPolicy.DestinationCountry(department) is not null;

    public static bool CanReadTransversally(Guid caseId, Guid documentCaseId, Guid? ownerStageId,
        Guid? ownerCaseId, string? accessClass, string? type, string? department) =>
        caseId != Guid.Empty && caseId == documentCaseId && ownerStageId.HasValue &&
        ownerStageId.Value != Guid.Empty && ownerCaseId == caseId && accessClass == Operational &&
        NormalizeType(type) == type && type is not null && SupportsOwner(department);

    public static bool IsOpenOwnerStatus(string? status) => status is "READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED";

    public static bool CanRegister(Guid caseId, Guid ownerCaseId, string? department, string? stageStatus,
        string? caseStatus, string? type) =>
        caseId != Guid.Empty && caseId == ownerCaseId && SupportsOwner(department) &&
        IsOpenOwnerStatus(stageStatus) &&
        caseStatus is not ("CANCELLED" or "COMPLETED") && NormalizeType(type) is not null;
}
