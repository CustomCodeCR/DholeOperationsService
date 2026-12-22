namespace Dhole.Operations.Domain.Services;

/// <summary>Conservative initial allowlist. Historical and commercial documents
/// are never made transversal by guessing from a file name or MIME type.</summary>
public static class OperationsDocumentPolicy
{
    public const string Operational = "OPERATIONAL";
    public const string StorageSource = "DholeOperationsService";
    public const string StorageEntityType = "OperationsCaseStageDocument";

    public static readonly string[] DocumentTypes = OperationsDocumentCatalog.Entries.Select(d => d.Code).ToArray();

    public static string? NormalizeType(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        return code is not null && DocumentTypes.Contains(code, StringComparer.Ordinal) ? code : null;
    }

    public static readonly string[] DocumentDepartments = ["APERTURAS", "DOCUMENTACION", "COORDINACION_ORIGEN", "TRANSITO", "PANAMA", "COSTA_RICA", "DESTINO_NI", "DESTINO_HN", "DESTINO_SV", "DESTINO_GT", "DESTINO_US"];

    public static string? NormalizeDepartment(string? value) => value?.Trim().ToUpperInvariant() is { } code &&
        (DocumentDepartments.Contains(code, StringComparer.Ordinal) || OperationsItineraryPolicy.DestinationCountry(code) is not null) ? code : null;

    public static bool SupportsImageMime(string? mime) => mime?.Trim().ToLowerInvariant() is "image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/tiff" or "image/bmp" or "image/heic" or "image/heif";

    public static bool SupportsMime(string? mime) => mime?.Trim().ToLowerInvariant() is "application/octet-stream" or "application/pdf" or "image/png" or "image/jpeg" or "image/webp" or "image/gif" or "image/tiff" or "image/bmp" or "image/heic" or "image/heif" or "application/msword" or "application/vnd.openxmlformats-officedocument.wordprocessingml.document" or "application/vnd.ms-excel" or "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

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
