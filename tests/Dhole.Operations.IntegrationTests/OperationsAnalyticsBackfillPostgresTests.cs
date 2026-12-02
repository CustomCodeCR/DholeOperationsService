using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsAnalyticsBackfillPostgresTests
{
    [TestMethod]
    public async Task BaselineIsCompanyScopedResumableAndDoesNotInventRevisions()
    {
        var cs=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(cs)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options=new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(cs!).Options;
        var company=Guid.NewGuid();var run=Guid.NewGuid();
        OperationsCase Make(Guid owner,string mode)=>new()
        {
            CompanyId=owner,AccountId=Guid.NewGuid(),ExecutiveUserId=Guid.NewGuid(),CreatedBy=Guid.NewGuid(),
            Idtra="IDTRA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",ModalityCode=mode
        };
        var valid=Make(company,"FCL");var invalid=Make(company,"");var other=Make(Guid.NewGuid(),"FCL");
        await using(var db=new OperationsDbContext(options))
        {
            await db.Database.MigrateAsync();
            db.Cases.AddRange(valid,invalid,other);
            await db.SaveChangesAsync();
        }
        var totalQueued=0;var totalRejected=0;var finished=false;
        for(var i=0;i<4;i++)
        {
            await using var db=new OperationsDbContext(options);
            var page=await OperationsAnalyticsBackfillStore.QueuePageAsync(db,company,run,1);
            totalQueued+=page.Queued;totalRejected+=page.Rejected;
            if(page.ScanFinished){finished=true;break;}
        }
        Assert.IsTrue(finished);
        Assert.AreEqual(1,totalQueued);
        Assert.AreEqual(1,totalRejected);
        await using var check=new OperationsDbContext(options);
        var again=await OperationsAnalyticsBackfillStore.QueuePageAsync(check,company,run,1);
        Assert.IsTrue(again.ScanFinished);
        Assert.AreEqual(0,again.Queued);
        var ids=new[]{valid.Id.ToString("D"),invalid.Id.ToString("D"),other.Id.ToString("D")};
        var messages=await check.OutboxMessages.AsNoTracking().Where(m=>
            m.EventName==OperationsAnalyticsCaseEvent.EventName && m.CorrelationId!=null && ids.Contains(m.CorrelationId))
            .ToListAsync();
        Assert.AreEqual(1,messages.Count);
        using var payload=JsonDocument.Parse(messages.Single().PayloadJson);
        var snapshot=payload.RootElement.GetProperty("snapshot");
        Assert.AreEqual(company,snapshot.GetProperty("companyId").GetGuid());
        Assert.AreEqual(valid.Id,snapshot.GetProperty("caseId").GetGuid());
        Assert.AreEqual(valid.Version,snapshot.GetProperty("aggregateVersion").GetInt64());
        Assert.IsFalse(snapshot.TryGetProperty("openingDataJson",out _));
        Assert.AreEqual(messages.Single().EventId,payload.RootElement.GetProperty("eventId").GetGuid());
    }
}
