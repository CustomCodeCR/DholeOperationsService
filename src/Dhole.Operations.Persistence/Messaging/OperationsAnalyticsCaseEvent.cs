using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Persistence.Messaging;

/// <summary>Owner-side allowlisted V1 case snapshot; no opening JSON, contacts, costs or credentials.</summary>
public static class OperationsAnalyticsCaseEvent
{
    public const string EventName = "operations.analytics.case.snapshot.v1";
    public const string StreamName = "dhole.analytics.ingestion.events";
    public const string EnableKey = "Analytics:CaseSnapshotProducer:Enabled";

    private static bool Text(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);
    private static bool OptionalText(string? value, int max) => value is null || Text(value, max);
    private static DateTimeOffset PgInstant(DateTimeOffset value) =>
        new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);

    public static OutboxMessage Create(OperationsCase item)
    {
        if (item.CompanyId == Guid.Empty || item.Id == Guid.Empty || item.AccountId == Guid.Empty ||
            item.SourceQuoteId == Guid.Empty || item.SourceQuoteOptionId == Guid.Empty ||
            item.Version <= 0 || !Text(item.Idtra,100) || !Text(item.ModalityCode,64) ||
            !Text(item.Status,64) || !Text(item.ApertureType,64) ||
            !OptionalText(item.OriginCountryCode,16) || !OptionalText(item.DestinationCountryCode,16) ||
            item.CreatedAtUtc == default || item.UpdatedAtUtc < item.CreatedAtUtc ||
            item.UpdatedAtUtc > DateTimeOffset.UtcNow)
            throw new InvalidOperationException("Invalid Operations analytics case snapshot.");

        var key = FormattableString.Invariant($"{EventName}:{item.CompanyId:D}:{item.Id:D}:{item.Version}");
        var eventId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0,16));
        var updated = PgInstant(item.UpdatedAtUtc);
        var correlationId = item.Id.ToString("D");
        var payload = JsonSerializer.Serialize(new
        {
            eventId, sourceService = "DholeOperationsService", eventName = EventName,
            schemaVersion = 1, occurredAtUtc = updated, correlationId,
            snapshot = new
            {
                companyId = item.CompanyId, caseId = item.Id, aggregateVersion = item.Version,
                idtra = item.Idtra, accountId = item.AccountId, sourceQuoteId = item.SourceQuoteId,
                sourceQuoteOptionId = item.SourceQuoteOptionId, modalityCode = item.ModalityCode,
                status = item.Status, apertureType = item.ApertureType,
                originCountryCode = item.OriginCountryCode, destinationCountryCode = item.DestinationCountryCode,
                createdAtUtc = PgInstant(item.CreatedAtUtc), updatedAtUtc = updated
            }
        });
        var message = OperationsOutboxFactory.Create(EventName, payload, correlationId);
        message.EventId = eventId;
        return message;
    }
}
