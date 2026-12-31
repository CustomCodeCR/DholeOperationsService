namespace Dhole.Operations.Domain.Models;

/// <summary>Only Storage identifiers and metadata are retained; no binary data is stored here.</summary>
public sealed class OperationsDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public string DocumentTypeCode { get; set; } = string.Empty;
    // Historical references have no proven owner or classification; remain null.
    public Guid? OwnerStageId { get; set; }
    public OperationsCaseStage? OwnerStage { get; set; }
    public string? AccessClass { get; set; }
    // Documentary classification is independent of the workflow/security owner.
    public string? DocumentDepartmentCode { get; set; }
    public string? DocumentNumber { get; set; }
    public Guid? CurrentVersionId { get; set; }
    public Guid? MasterDocumentId { get; set; }
    public long Version { get; set; } = 1;
    public string Status { get; set; } = "PENDING_REVIEW";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<OperationsDocumentVersion> Versions { get; set; } = [];
}

public sealed class OperationsDocumentVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public OperationsDocument Document { get; set; } = null!;
    public int VersionNumber { get; set; }
    public int? CanonicalVersionNumber { get; set; }
    public Guid StorageFileId { get; set; }
    public Guid? StorageArtifactVersionId { get; init; }
    public Guid? CargoSnapshotId { get; init; }
    public Guid? StorageOwnerStageId { get; set; }
    public string? UploadedByName { get; set; }
    public string? DepartmentCode { get; set; }
    public DateTimeOffset? RemovedAtUtc { get; set; }
    public Guid? RemovedBy { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string MimeType { get; set; } = string.Empty;
    public string? Sha256 { get; set; }
    public long? SizeInBytes { get; set; }
    public string? Comment { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTimeOffset UploadedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string ReviewStatus { get; set; } = "PENDING";
}

public sealed class OperationsDocumentCaseLink
{
    public Guid DocumentId { get; set; }
    public OperationsDocument Document { get; set; } = null!;
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public Guid LinkedBy { get; set; }
    public DateTimeOffset LinkedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class OperationsDocumentExtractionJob
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocumentVersionId { get; set; }
    public OperationsDocumentVersion DocumentVersion { get; set; } = null!;
    public Guid? ExternalExtractionJobId { get; set; }
    public string Status { get; set; } = "QUEUED";
    public string? ExtractedJson { get; set; }
    public string? ValidationErrorsJson { get; set; }
    public Guid RequestedBy { get; set; }
    public Guid? ReviewedBy { get; set; }
    public DateTimeOffset RequestedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ReviewedAtUtc { get; set; }
}
