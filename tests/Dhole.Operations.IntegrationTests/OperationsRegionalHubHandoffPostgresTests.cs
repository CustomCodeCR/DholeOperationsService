using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;
[TestClass]
public sealed class OperationsRegionalHubHandoffPostgresTests
{
    [TestMethod]
    public async Task ThreeLegLclTransfersSequentiallyWithoutClosingFinalDestinationEarly()
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx=await db.Database.BeginTransactionAsync();
        var actor=Guid.NewGuid(); var now=DateTimeOffset.UtcNow;
        var operation=new OperationsCase { CompanyId=Guid.NewGuid(),AccountId=Guid.NewGuid(),ExecutiveUserId=actor,CreatedBy=actor,
            Idtra="QA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",ModalityCode="LCL",Status="ACTIVE",
            OriginCountryCode="CN",DestinationCountryCode="HN",OpeningDataJson="""{"shipmentType":"LCL","transportType":"MULTIMODAL","entryCountryCode":"PA"}""" };
        OperationsCaseStage Stage(string department,string status)=>new(){CaseId=operation.Id,DepartmentCode=department,Status=status};
        var transit=Stage("TRANSITO","IN_PROGRESS"); var pa=Stage("PANAMA","WAITING_ARRIVAL");
        var cr=Stage("COSTA_RICA","WAITING_ARRIVAL"); var hn=Stage("DESTINO_HN","WAITING_ARRIVAL");
        var stages=new[]{transit,pa,cr,hn};
        OperationsCaseServiceLine Service(string code)=>new(){CaseId=operation.Id,ServiceCode=code,ServiceName=code,CreatedBy=actor};
        var servicePa=Service("QA-PA");var serviceCr=Service("QA-CR");
        var locations=new[]{Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid()};
        OperationsItineraryLeg Leg(int i,string from,string to,string mode,OperationsCaseStage receiver,Guid? service)=>
            new(){CaseId=operation.Id,PlanRequestId=Guid.NewGuid(),Sequence=i,FromLocationId=locations[i-1],ToLocationId=locations[i],
                FromCountryCode=from,ToCountryCode=to,FromLabel=from,ToLabel=to,TransportCode=mode,TransitStageId=transit.Id,
                DestinationKind=service.HasValue?"ENTRY_TRANSFER":"FINAL",DestinationStageId=receiver.Id,DestinationServiceLineId=service,CreatedBy=actor};
        var legs=new[]{Leg(1,"CN","PA","MARITIME",pa,servicePa.Id),Leg(2,"PA","CR","ROAD",cr,serviceCr.Id),
            Leg(3,"CR","HN","ROAD",hn,null)};
        db.AddRange(operation,servicePa,serviceCr);db.AddRange(stages);db.AddRange(legs);await db.SaveChangesAsync();
        void Arrive(OperationsItineraryLeg leg,int days) { leg.ActualDepartureAtUtc=now.AddDays(-days-1);leg.ActualArrivalAtUtc=now.AddDays(-days);leg.Status="COMPLETED"; }
        Arrive(legs[0],5);
        Assert.IsTrue(await OperationsRegionalHubHandoff.ApplyAsync(db,operation,legs,legs[0],stages,actor,now,default));
        Assert.AreEqual("COMPLETED",transit.Status);Assert.AreEqual("PENDING",pa.Status);
        Assert.AreEqual("WAITING_ARRIVAL",cr.Status);Assert.AreEqual("WAITING_ARRIVAL",hn.Status);
        await db.SaveChangesAsync();
        var audits=await db.CaseAuditEntries.CountAsync(a=>a.CaseId==operation.Id&&a.ActionCode=="operations.hub.destination.transferred");
        Assert.IsTrue(await OperationsRegionalHubHandoff.ApplyAsync(db,operation,legs,legs[0],stages,actor,now,default));
        await db.SaveChangesAsync();
        Assert.AreEqual(audits,await db.CaseAuditEntries.CountAsync(a=>a.CaseId==operation.Id&&a.ActionCode=="operations.hub.destination.transferred"));
        pa.Status="IN_PROGRESS";Arrive(legs[1],3);
        Assert.IsFalse(await OperationsRegionalHubHandoff.ApplyAsync(db,operation,legs,legs[1],stages,actor,now,default));
        Assert.AreEqual("WAITING_ARRIVAL",cr.Status);
        legs[0].DestinationExecutionJson="""{"evidence":"QA accepted"}""";
        Assert.IsTrue(await OperationsRegionalHubHandoff.ApplyAsync(db,operation,legs,legs[1],stages,actor,now,default));
        Assert.AreEqual("COMPLETED",pa.Status);Assert.AreEqual("PENDING",cr.Status);Assert.AreEqual("WAITING_ARRIVAL",hn.Status);
        cr.Status="IN_PROGRESS";legs[1].DestinationExecutionJson="""{"evidence":"QA accepted"}""";
        Arrive(legs[2],1);
        Assert.IsTrue(await OperationsRegionalHubHandoff.ApplyAsync(db,operation,legs,legs[2],stages,actor,now,default));
        Assert.AreEqual("COMPLETED",cr.Status);Assert.AreEqual("PENDING",hn.Status);
        Assert.AreEqual("ACTIVE",operation.Status);
        await db.SaveChangesAsync();await tx.RollbackAsync();
    }
}
