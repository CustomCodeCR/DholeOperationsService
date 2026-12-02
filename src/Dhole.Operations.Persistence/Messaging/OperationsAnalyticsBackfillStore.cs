using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Messaging;

public sealed record OperationsBackfillPage(int Queued,int Rejected,bool ScanFinished);

/// <summary>Owner-side, company-scoped baseline scan. Only the existing snapshot contract is emitted.
/// The checkpoint and new outbox messages share one transaction. Scanned does not mean consumed.
/// No previously unknown historical revisions are synthesized.</summary>
public static class OperationsAnalyticsBackfillStore
{
    public static async Task<OperationsBackfillPage> QueuePageAsync(OperationsDbContext db,Guid companyId,
        Guid runId,int batchSize,CancellationToken ct=default)
    {
        if(companyId==Guid.Empty || runId==Guid.Empty || batchSize is <1 or >250)
            throw new ArgumentException("Explicit company, run and bounded page are required.");
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var lockKey=FormattableString.Invariant($"operations-analytics-backfill:{companyId:D}:{runId:D}");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey},0))",ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
INSERT INTO operations.analytics_case_backfill_jobs(company_id,run_id)
VALUES ({companyId},{runId}) ON CONFLICT (company_id,run_id) DO NOTHING
""",ct);
        var finished=await db.Database.SqlQuery<bool>($"""
SELECT scanned_at_utc IS NOT NULL AS "Value"
FROM operations.analytics_case_backfill_jobs WHERE company_id={companyId} AND run_id={runId}
""").SingleAsync(ct);
        if(finished)
        {
            await tx.CommitAsync(ct);
            return new(0,0,true);
        }
        var cursor=await db.Database.SqlQuery<Guid>($"""
SELECT last_case_id AS "Value" FROM operations.analytics_case_backfill_jobs
WHERE company_id={companyId} AND run_id={runId}
""").SingleAsync(ct);
        var ids=await db.Database.SqlQuery<Guid>($"""
SELECT id AS "Value" FROM operations.operations_cases
WHERE company_id={companyId} AND id>{cursor}
ORDER BY id LIMIT {batchSize}
""").ToArrayAsync(ct);
        if(ids.Length==0)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
UPDATE operations.analytics_case_backfill_jobs SET scanned_at_utc=now()
WHERE company_id={companyId} AND run_id={runId}
""",ct);
            await tx.CommitAsync(ct);
            return new(0,0,true);
        }
        // Project only the approved columns, never opening JSON or navigation details.
        var rows=await db.Cases.AsNoTracking().Where(c=>c.CompanyId==companyId && ids.Contains(c.Id))
            .Select(c=>new {c.Id,c.CompanyId,c.Idtra,c.AccountId,c.SourceQuoteId,c.SourceQuoteOptionId,
                c.Version,c.ModalityCode,c.Status,c.ApertureType,c.OriginCountryCode,c.DestinationCountryCode,
                c.CreatedAtUtc,c.UpdatedAtUtc}).ToArrayAsync(ct);
        var byId=rows.ToDictionary(c=>c.Id);
        var queued=0;var rejected=0;
        foreach(var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            if(!byId.TryGetValue(id,out var row))
            {
                await RejectAsync(db,companyId,runId,id,"missing-during-scan",ct);
                rejected++;continue;
            }
            var item=new OperationsCase
            {
                Id=row.Id,CompanyId=row.CompanyId,Idtra=row.Idtra,AccountId=row.AccountId,
                SourceQuoteId=row.SourceQuoteId,SourceQuoteOptionId=row.SourceQuoteOptionId,
                Version=row.Version,ModalityCode=row.ModalityCode,Status=row.Status,ApertureType=row.ApertureType,
                OriginCountryCode=row.OriginCountryCode,DestinationCountryCode=row.DestinationCountryCode,
                CreatedAtUtc=row.CreatedAtUtc,UpdatedAtUtc=row.UpdatedAtUtc
            };
            CustomCodeFramework.Messaging.Outbox.OutboxMessage message;
            try { message=OperationsAnalyticsCaseEvent.Create(item); }
            catch(InvalidOperationException)
            {
                await RejectAsync(db,companyId,runId,id,"invalid-owner-snapshot",ct);
                rejected++;continue;
            }
            // Separate replay identity per run, stable across retries, distinct from live producer.
            // Receiver still deduplicates snapshots by owner company/case/version.
            var key=FormattableString.Invariant($"operations-analytics-baseline:{runId:D}:{message.EventId:D}");
            var replayId=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0,16));
            var payload=JsonNode.Parse(message.PayloadJson)!.AsObject();
            payload["eventId"]=replayId.ToString("D");
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(OperationsAnalyticsCaseEvent.EventName,
                payload.ToJsonString(),item.Id.ToString("D"),replayId));
            queued++;
        }
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
UPDATE operations.analytics_case_backfill_jobs
SET last_case_id={ids[^1]},queued_count=queued_count+{queued},rejected_count=rejected_count+{rejected}
WHERE company_id={companyId} AND run_id={runId}
""",ct);
        await tx.CommitAsync(ct);
        return new(queued,rejected,false);
    }

    private static Task<int> RejectAsync(OperationsDbContext db,Guid company,Guid run,Guid id,string reason,CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
INSERT INTO operations.analytics_case_backfill_rejections(company_id,run_id,case_id,reason)
VALUES ({company},{run},{id},{reason}) ON CONFLICT (company_id,run_id,case_id) DO NOTHING
""",ct);
}
