using System.Data;
using System.Diagnostics.Metrics;
using System.Text.Json;
using CustomCodeFramework.Messaging.Inbox;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dhole.Operations.Workers.Services;

/// <summary>At-least-once invalidation consumer. Business consumers retain
/// their independent groups and transactions. Redis ACK follows durable receipt.</summary>
public sealed class OperationsInboxConsumer(
    IServiceScopeFactory scopeFactory, IConnectionMultiplexer redis, IConfiguration config,
    ILogger<OperationsInboxConsumer> logger) : BackgroundService
{
    private const string ConsumerService = "operations-realtime";
    private const string QuarantineService = "operations-realtime-quarantine";
    private static readonly Meter Meter = new("Dhole.Operations.Realtime");
    private static readonly Counter<long> Processed = Meter.CreateCounter<long>("operations.realtime.inbox.processed");
    private static readonly Counter<long> Duplicates = Meter.CreateCounter<long>("operations.realtime.inbox.duplicates");
    private static readonly Counter<long> Quarantined = Meter.CreateCounter<long>("operations.realtime.inbox.quarantined");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("operations.realtime.inbox.failures");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var stream = config["Redis:Streams:Name"] ?? "dhole.operations.events";
        var group = config["Redis:Streams:ConsumerGroup"] ?? "dhole-operations";
        var consumer = config["Redis:Streams:ConsumerName"] ?? "operations-worker";
        var database = redis.GetDatabase();
        var failures = 0;
        RedisValue recoveryCursor = "0-0";
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                try { await database.StreamCreateConsumerGroupAsync(stream, group, "0-0", createStream: true); }
                catch (RedisServerException ex) when (ex.Message.Contains("BUSYGROUP", StringComparison.OrdinalIgnoreCase)) { }
                // Recover abandoned pending entries even when a worker's identity
                // changes. A DB lock and receipt serialize concurrent deliveries.
                var recovered = await database.StreamAutoClaimAsync(stream, group, consumer, 60000, recoveryCursor, count: 25);
                recoveryCursor = recovered.NextStartId;
                var pending = await database.StreamReadGroupAsync(stream, group, consumer, "0-0", count: 50);
                var fresh = await database.StreamReadGroupAsync(stream, group, consumer, ">", count: 50);
                var failed = false;
                foreach (var entry in recovered.ClaimedEntries.Concat(pending).Concat(fresh).DistinctBy(x => x.Id))
                {
                    try
                    {
                        await ProcessAsync(stream, entry, stoppingToken);
                        await database.StreamAcknowledgeAsync(stream, group, entry.Id);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        failed = true;
                        Failures.Add(1);
                        logger.LogWarning("Operations realtime entry {EntryId} retained for retry ({ErrorType})",
                            entry.Id, ex.GetType().Name);
                    }
                }
                failures = failed ? Math.Min(failures + 1, 5) : 0;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                failures = Math.Min(failures + 1, 5);
                Failures.Add(1);
                logger.LogWarning("Operations realtime recovery cycle failed ({ErrorType})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 2 * Math.Pow(2, failures)) +
                Random.Shared.NextDouble()), stoppingToken);
        }
    }

    private static string Field(StreamEntry entry, string name) =>
        entry.Values.FirstOrDefault(x => x.Name == name).Value.ToString() ?? "";

    private async Task ProcessAsync(string stream, StreamEntry entry, CancellationToken ct)
    {
        // Pricing results are handled by their own durable group.
        if (Field(entry, "message_type") == "pricing.operations-review.resolved.v1") return;
        var type = Field(entry, "type");
        var payload = Field(entry, "data");
        var projection = OperationsRealtimeEnvelope.Parse(type, payload);
        var validId = Guid.TryParse(Field(entry, "id"), out var eventId) && eventId != Guid.Empty;
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var lockId = validId ? eventId : OperationsRealtimeEnvelope.QuarantineId(stream, entry.Id.ToString());
        var key = "operations-realtime:" + lockId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        if (!validId || projection is null)
        {
            await QuarantineAsync(db, stream, entry.Id.ToString(), "INVALID_ENVELOPE", ct);
        }
        else
        {
            var receipt = await db.InboxMessages.AsNoTracking()
                .Where(x => x.ConsumerService == ConsumerService && x.EventId == eventId)
                .Select(x => new { x.EventName, Payload = EF.Property<string>(x, "PayloadJson") })
                .SingleOrDefaultAsync(ct);
            if (receipt is not null)
            {
                if (receipt.EventName != type ||
                    OperationsRealtimeEnvelope.ReceiptFingerprint(receipt.Payload) != projection.Fingerprint)
                    await QuarantineAsync(db, stream, entry.Id.ToString(), "EVENT_ID_CONFLICT", ct);
                else Duplicates.Add(1);
            }
            else
            {
                var safePayload = JsonSerializer.Serialize(new { projectionVersion = 1, caseId = projection.CaseId, teamId = projection.TeamId,
                    version = projection.Version, fingerprint = projection.Fingerprint });
                var message = new InboxMessage {
                    ConsumerService = ConsumerService, SourceService = "DholeOperationsService",
                    EventId = eventId, EventType = type, EventName = type, Status = InboxMessageStatus.Processed,
                    ProcessedAtUtc = DateTime.UtcNow, CreatedAtUtc = DateTime.UtcNow
                };
                db.InboxMessages.Add(message);
                db.Entry(message).Property("PayloadJson").CurrentValue = safePayload;
                // A retry may send the same invalidation again if commit fails.
                // REST reconciliation is authoritative; no domain side effect here.
                await redis.GetSubscriber().PublishAsync(RedisChannel.Literal("dhole.operations.realtime"),
                    JsonSerializer.Serialize(new { eventId, type, payload = safePayload }));
                Processed.Add(1);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task QuarantineAsync(OperationsDbContext db, string stream, string entryId, string reason, CancellationToken ct)
    {
        var id = OperationsRealtimeEnvelope.QuarantineId(stream, entryId);
        if (await db.InboxMessages.AnyAsync(x => x.ConsumerService == QuarantineService && x.EventId == id, ct)) return;
        var receipt = new InboxMessage {
            ConsumerService = QuarantineService, SourceService = "DholeOperationsService", EventId = id,
            EventType = "operations.realtime.quarantined.v1", EventName = "operations.realtime.quarantined.v1",
            Status = InboxMessageStatus.Processed, CreatedAtUtc = DateTime.UtcNow, ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        // Record the source stream locator and reason, not malformed raw data.
        db.Entry(receipt).Property("PayloadJson").CurrentValue = JsonSerializer.Serialize(new { stream, entryId, reason });
        Quarantined.Add(1);
        logger.LogWarning("Operations realtime entry {EntryId} quarantined ({Reason})", entryId, reason);
    }
}
