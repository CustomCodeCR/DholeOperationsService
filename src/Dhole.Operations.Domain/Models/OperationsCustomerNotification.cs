namespace Dhole.Operations.Domain.Models;

/// <summary>Immutable customer-facing status and recipient snapshot. Notification delivery
/// remains owned by DholeNotificationsService; a queued request is not proof of sending.</summary>
public sealed class OperationsCustomerNotification
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public OperationsCase Case { get; set; } = null!;
    public Guid NotificationId { get; set; }
    public string StatusCode { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    public string RecipientsJson { get; set; } = "[]";
    public string AttachmentsJson { get; set; } = "[]";
    public string Fingerprint { get; set; } = string.Empty;
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
