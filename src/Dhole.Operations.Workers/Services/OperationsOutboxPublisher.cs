using System.Diagnostics.Metrics;
using CustomCodeFramework.Messaging.Outbox;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dhole.Operations.Workers.Services;

/// <summary>At-least-once publisher: a crash between XADD and DB commit is safe for idempotent consumers.</summary>
public sealed class OperationsOutboxPublisher(
    IServiceScopeFactory scopeFactory,
    IConnectionMultiplexer redis,
    IConfiguration config,
    ILogger<OperationsOutboxPublisher> logger) : BackgroundService
{
    private static readonly Meter Meter = new("Dhole.Operations.Outbox");
    private static readonly Counter<long> Published = Meter.CreateCounter<long>("operations.outbox.published");
    private static readonly Counter<long> Failed = Meter.CreateCounter<long>("operations.outbox.failed");
    private static readonly Histogram<double> PublishAge = Meter.CreateHistogram<double>("operations.outbox.publish.age", "s");
    private static readonly Histogram<long> Backlog = Meter.CreateHistogram<long>("operations.outbox.pending");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var stream = config["Redis:Streams:Name"] ?? "dhole.operations.events";
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var pending = db.OutboxMessages.AsNoTracking().Where(x => x.Status == OutboxMessageStatus.Pending);
                Backlog.Record(await pending.LongCountAsync(stoppingToken));
                var ids = await pending.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.EventId)
                    .Take(50).Select(x => x.EventId).ToArrayAsync(stoppingToken);
                var failed = false;
                foreach (var id in ids)
                {
                    using var entryScope = scopeFactory.CreateScope();
                    var entryDb = entryScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                    await using var tx = await entryDb.Database.BeginTransactionAsync(stoppingToken);
                    var key = "operations-outbox:" + id.ToString("N");
                    await entryDb.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", stoppingToken);
                    var entry = await entryDb.OutboxMessages.SingleOrDefaultAsync(x =>
                        x.EventId == id && x.Status == OutboxMessageStatus.Pending, stoppingToken);
                    if (entry is null) continue;
                    try
                    {
                        if (entry.EventName == "audit.event.registered")
                        {
                            // CustomCodeFramework.Redis.Streams wire format consumed by DholeAuditLogs.
                            await redis.GetDatabase().StreamAddAsync(
                                config["Redis:Streams:AuditStreamName"] ?? "dhole.audit.events",
                                new NameValueEntry[] {
                                    new("message_type", "audit.event.registered"),
                                    new("payload_json", entry.PayloadJson),
                                    new("header:source_service", "DholeOperationsService"),
                                    new("header:message_id", entry.EventId.ToString("D"))
                                });
                        }
                        else if (entry.EventName == Dhole.Operations.Persistence.Messaging.OperationsAnalyticsCaseEvent.EventName)
                        {
                            // Never send warehouse snapshots to the realtime/user-facing stream.
                            var ingestionStream = config["Redis:AnalyticsIngestion:StreamName"] ??
                                Dhole.Operations.Persistence.Messaging.OperationsAnalyticsCaseEvent.StreamName;
                            if (string.IsNullOrWhiteSpace(ingestionStream) ||
                                ingestionStream == stream ||
                                ingestionStream == (config["Redis:Streams:AuditStreamName"] ?? "dhole.audit.events") ||
                                ingestionStream == (config["Redis:Streams:NotificationsStreamName"] ?? "dhole.notifications.events") ||
                                ingestionStream == (config["Redis:PricingAcceptance:StreamName"] ?? "dhole.pricing.events"))
                                throw new InvalidOperationException("Analytics ingestion requires an isolated stream.");
                            await redis.GetDatabase().StreamAddAsync(ingestionStream, new NameValueEntry[] {
                                new("message_type", entry.EventName),
                                new("payload_json", entry.PayloadJson),
                                new("header:source_service", "DholeOperationsService"),
                                new("header:message_id", entry.EventId.ToString("D")),
                                new("header:event_id", entry.EventId.ToString("D"))
                            });
                        }
                        else if (entry.EventName == Dhole.Operations.Persistence.Messaging.OperationsOutboxFactory.NotificationRequested)
                        {
                            await redis.GetDatabase().StreamAddAsync(
                                config["Redis:Streams:NotificationsStreamName"] ?? "dhole.notifications.events",
                                new NameValueEntry[] {
                                    new("message_type", entry.EventName),
                                    new("payload_json", entry.PayloadJson),
                                    new("header:source_service", "DholeOperationsService"),
                                    new("header:message_id", entry.EventId.ToString("D")),
                                    new("header:event_id", entry.EventId.ToString("D"))
                                });
                        }
                        else if (entry.EventName is "operations.pricing-review.requested.v1" or "operations.pricing-review.reconciled.v1" or "operations.quote-link.requested.v1")
                        {
                            // The Pricing worker consumes framework-style stream
                            // envelopes, not Operations' realtime envelope.
                            await redis.GetDatabase().StreamAddAsync(
                                config["Redis:PricingAcceptance:StreamName"] ?? "dhole.pricing.events",
                                new NameValueEntry[] {
                                    new("message_type", entry.EventName),
                                    new("payload_json", entry.PayloadJson),
                                    new("header:source_service", "DholeOperationsService"),
                                    new("header:message_id", entry.EventId.ToString("D")),
                                    new("header:event_id", entry.EventId.ToString("D"))
                                });
                        }
                        else
                        {
                            await redis.GetDatabase().StreamAddAsync(stream, new NameValueEntry[]
                            {
                                new("id", entry.EventId.ToString("D")),
                                new("type", entry.EventName),
                                new("data", entry.PayloadJson),
                                new("occurredAt", entry.CreatedAtUtc.ToString("O")),
                                new("sourceService", "DholeOperationsService")
                            });
                        }
                        entry.Status = OutboxMessageStatus.Processed;
                        entry.ProcessedAtUtc = DateTime.UtcNow;
                        entry.ErrorMessage = null;
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        entry.RetryCount++;
                        entry.ErrorMessage = ex.GetType().Name;
                        Failed.Add(1);
                        failed = true;
                        logger.LogWarning("Publishing Operations event {EventId} failed ({ErrorType})", entry.EventId, ex.GetType().Name);
                    }
                    // Commit each receipt independently. A later failed event must
                    // not make the already-published batch repeat unnecessarily.
                    await entryDb.SaveChangesAsync(stoppingToken);
                    await tx.CommitAsync(stoppingToken);
                    if (entry.Status == OutboxMessageStatus.Processed)
                    {
                        Published.Add(1);
                        PublishAge.Record(Math.Max(0, (DateTime.UtcNow - entry.CreatedAtUtc).TotalSeconds));
                    }
                }
                failures = failed ? Math.Min(failures + 1, 4) : 0;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                failures = Math.Min(failures + 1, 4);
                Failed.Add(1);
                logger.LogWarning("Operations Outbox cycle failed ({ErrorType})", ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, failures)) + Random.Shared.NextDouble()), stoppingToken);
        }
    }
}
