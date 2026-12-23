using System.Data;
using System.Text.Json;
using CustomCodeFramework.Messaging.Inbox;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace Dhole.Operations.Workers.Services;

/// <summary>Independent consumer group avoids old acceptance workers acknowledging schedule events.
/// Inbox, projection and invalidation are persisted before ACK. Reconciliation also handles late links.</summary>
public sealed class OperationsConsolidationScheduleWorker(IServiceScopeFactory scopes, IConnectionMultiplexer redis,
    IConfiguration config, ILogger<OperationsConsolidationScheduleWorker> logger) : BackgroundService
{
    private const string EventName = "pricing.consolidation-schedule.changed.v1";
    private const string Consumer = "operations-consolidation-schedule";
    private sealed record ScheduleEvent(Guid ConsolidationId, string Name, string Modality, string? Origin,
        string? Destination, DateOnly? Cutoff, DateOnly? Etd, long Version, bool Active, string? CargoCutoffAt = null, string? DocumentCutoffAt = null);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var stream = config["Redis:PricingAcceptance:StreamName"] ?? "dhole.pricing.events";
        var group = "dhole-operations-consolidation-schedules";
        var consumer = config["Redis:ConsolidationSchedule:ConsumerName"] ?? Environment.MachineName;
        var cache = redis.GetDatabase();
        RedisValue cursor = "0-0";
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                try { await cache.StreamCreateConsumerGroupAsync(stream, group, "0-0", createStream: true); }
                catch (RedisServerException e) when (e.Message.Contains("BUSYGROUP", StringComparison.OrdinalIgnoreCase)) { }
                var claimed = await cache.StreamAutoClaimAsync(stream, group, consumer, 60000, cursor, count:25);
                cursor = claimed.NextStartId;
                var pending = await cache.StreamReadGroupAsync(stream, group, consumer, "0-0", count:50);
                var fresh = await cache.StreamReadGroupAsync(stream, group, consumer, ">", count:100);
                foreach (var entry in claimed.ClaimedEntries.Concat(pending).Concat(fresh).DistinctBy(x => x.Id))
                {
                    try
                    {
                        var type = Field(entry,"message_type");
                        if (string.IsNullOrEmpty(type)) type = Field(entry,"type");
                        if (type == EventName)
                        {
                            if (Field(entry,"header:source_service") != "DholePricingService" ||
                                !Guid.TryParse(Field(entry,"header:event_id"),out var id) || id == Guid.Empty)
                                throw new InvalidOperationException("Invalid schedule event identity.");
                            var payload=Field(entry,"payload_json");
                            if (string.IsNullOrEmpty(payload)) payload=Field(entry,"data");
                            await ConsumeAsync(id,payload,ct);
                        }
                        await cache.StreamAcknowledgeAsync(stream,group,entry.Id);
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested)
                    { logger.LogWarning(e,"Consolidation schedule entry {EntryId} retained",entry.Id); }
                }
                await ReconcileAsync(ct);
                await ReconcileTransportAsync(ct);
                failures = 0;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { failures=Math.Min(5,failures+1); logger.LogWarning(e,"Consolidation schedule recovery failed"); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(60,2*Math.Pow(2,failures))),ct);
        }
    }

    private static string Field(StreamEntry e,string key) => e.Values.FirstOrDefault(x=>x.Name==key).Value.ToString() ?? "";

    private async Task ConsumeAsync(Guid eventId,string payload,CancellationToken ct)
    {
        if (payload.Length > 10000) throw new InvalidOperationException("Schedule payload too large.");
        var input=JsonSerializer.Deserialize<ScheduleEvent>(payload,JsonOptions);
        if (input is null || input.ConsolidationId==Guid.Empty || input.Version<1 ||
            string.IsNullOrWhiteSpace(input.Name) || input.Name.Length>250 || input.Modality!="LCL" ||
            input.Origin?.Length>250 || input.Destination?.Length>250 ||
            (input.CargoCutoffAt is not null && !OperationsOriginDetails.ValidCutoffInstant(input.CargoCutoffAt)) ||
            (input.DocumentCutoffAt is not null && !OperationsOriginDetails.ValidCutoffInstant(input.DocumentCutoffAt)) ||
            (input.Cutoff.HasValue && input.Etd.HasValue && input.Cutoff.Value>input.Etd.Value))
            throw new InvalidOperationException("Invalid Pricing consolidation schedule.");
        using var scope=scopes.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var key="operations-consolidation:"+input.ConsolidationId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0));",ct);
        if (await db.InboxMessages.AnyAsync(x=>x.ConsumerService==Consumer && x.EventId==eventId,ct)) return;
        var row=await db.ConsolidationSchedules.SingleOrDefaultAsync(x=>x.Id==input.ConsolidationId,ct);
        if (row is not null && row.Source!="PRICING") throw new InvalidOperationException("Schedule identity collision.");
        if (row is null || row.Version<input.Version)
        {
            if (row is null) { row=new OperationsConsolidationSchedule { Id=input.ConsolidationId,Source="PRICING" }; db.ConsolidationSchedules.Add(row); }
            row.Name=input.Name; row.Modality=input.Modality; row.Origin=input.Origin; row.Destination=input.Destination;
            row.Cutoff=input.Cutoff; row.CargoCutoffAt=input.CargoCutoffAt; row.DocumentCutoffAt=input.DocumentCutoffAt; row.Etd=input.Etd; row.Version=input.Version; row.Active=input.Active;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.consolidation-itinerary.changed.v1",
                JsonSerializer.Serialize(new { scheduleId=row.Id,version=row.Version })));
        }
        var receipt=new InboxMessage { EventId=eventId,EventType=EventName,EventName=EventName,
            ConsumerService=Consumer,SourceService="DholePricingService",Status=InboxMessageStatus.Processed,
            CreatedAtUtc=DateTime.UtcNow,ProcessedAtUtc=DateTime.UtcNow };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue="{}";
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ReconcileAsync(CancellationToken ct)
    {
        using var scope=scopes.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        // Bounded SQL scan of links whose current projection has not yet been applied.
        // No date/time zone is fabricated for timestamp-based transit legs.
        var cases=await db.Cases.FromSqlRaw("""
            SELECT c.* FROM operations.operations_cases c
            JOIN operations.operations_consolidation_schedules s ON
              ((s.source='PRICING' AND c.opening_data_json->>'consolidationId'=s.id::text) OR
               (s.source='OPERATIONS' AND c.opening_data_json->>'sharedItineraryId'=s.id::text AND c.company_id=s.company_id))
            WHERE s.active AND c.modality_code=s.modality AND c.status NOT IN ('COMPLETED','CANCELLED','CLOSED')
              AND (c.opening_data_json->>'sharedScheduleAppliedId' IS DISTINCT FROM s.id::text OR
                   c.opening_data_json->>'sharedScheduleAppliedVersion' IS DISTINCT FROM s.version::text OR
                   c.opening_data_json->>'consolidationReference' IS DISTINCT FROM s.name OR
                   c.opening_data_json->>'consolidationCutoffDate' IS DISTINCT FROM s.cutoff::text OR
                   c.opening_data_json->>'sharedScheduleCargoCutoffAt' IS DISTINCT FROM s.cargo_cutoff_at OR
                   c.opening_data_json->>'sharedScheduleDocumentCutoffAt' IS DISTINCT FROM s.document_cutoff_at OR
                   (s.etd IS NOT NULL AND c.opening_data_json->>'etm' IS DISTINCT FROM s.etd::text))
            ORDER BY c.id LIMIT 100
            """).ToArrayAsync(ct);
        foreach(var operation in cases)
        {
            var data=OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
            if (!Guid.TryParse(data["sharedItineraryId"]?.ToString(),out var id) &&
                !Guid.TryParse(data["consolidationId"]?.ToString(),out id)) continue;
            var schedule=await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s=>s.Id==id,ct);
            if (schedule is null || !OperationsConsolidationSchedulePolicy.Apply(operation,schedule)) continue;
            operation.Version++; operation.UpdatedAtUtc=DateTimeOffset.UtcNow;
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.updated.v1",
                JsonSerializer.Serialize(new {caseId=operation.Id,version=operation.Version})));
        }
        await db.SaveChangesAsync(ct);
    }

    // Reconcile late associations and date changes from Pricing's authoritative calendar.
    // Version markers are per origin/leg; closed/cancelled cases remain historical.
    private async Task ReconcileTransportAsync(CancellationToken ct)
    {
        using var candidateScope = scopes.CreateScope();
        var candidateDb = candidateScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
        var pending = await candidateDb.ConsolidationSchedules.FromSqlRaw("""
            SELECT s.* FROM operations.operations_consolidation_schedules s
            JOIN operations.operations_consolidation_transport t ON t.schedule_id=s.id
            WHERE s.active AND s.modality IN ('LCL','LTL') AND
             (EXISTS (SELECT 1 FROM operations.operations_cases c
                 WHERE c.status NOT IN ('COMPLETED','CANCELLED','CLOSED') AND c.modality_code=s.modality
                 AND ((s.source='PRICING' AND c.opening_data_json->>'consolidationId'=s.id::text) OR
                      (s.source='OPERATIONS' AND c.opening_data_json->>'sharedItineraryId'=s.id::text AND c.company_id=s.company_id))
                 AND (c.opening_data_json->'sharedTransport'->>'scheduleId' IS DISTINCT FROM s.id::text OR
                      c.opening_data_json->'sharedTransport'->>'scheduleVersion' IS DISTINCT FROM s.version::text OR
                      c.opening_data_json->'sharedTransport'->>'transportVersion' IS DISTINCT FROM t.version::text))
              OR EXISTS (SELECT 1 FROM operations.operations_itinerary_legs l
                 JOIN operations.operations_cases c ON c.id=l.case_id
                 WHERE l.status<>'CANCELLED' AND c.status NOT IN ('COMPLETED','CANCELLED','CLOSED')
                 AND l.consolidation_schedule_id=s.id AND (s.source='PRICING' OR c.company_id=s.company_id)
                 AND ((s.modality='LTL' AND l.transport_code='ROAD') OR (s.modality='LCL' AND l.transport_code='MARITIME'))
                 AND (l.consolidation_transport_snapshot_json->>'scheduleId' IS DISTINCT FROM s.id::text OR
                      l.consolidation_transport_snapshot_json->>'scheduleVersion' IS DISTINCT FROM s.version::text OR
                      l.consolidation_transport_snapshot_json->>'transportVersion' IS DISTINCT FROM t.version::text)))
            ORDER BY s.id LIMIT 25
            """).AsNoTracking().ToArrayAsync(ct);
        foreach (var item in pending)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM operations.operations_consolidation_schedules WHERE id={item.Id} FOR UPDATE", ct);
            var schedule = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == item.Id, ct);
            var transport = await db.ConsolidationTransport.AsNoTracking().Include(t => t.Equipment).SingleOrDefaultAsync(t => t.ScheduleId == item.Id, ct);
            if (schedule is not null && transport is not null)
                await OperationsConsolidationTransportSynchronizer.SynchronizeAsync(db, schedule, transport, transport.UpdatedBy, ct);
            await tx.CommitAsync(ct);
        }
    }
}
