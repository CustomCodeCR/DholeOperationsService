using System.Security.Claims;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRoutingExecutionPostgresTests
{
    [TestMethod]
    public async Task ActivatedRepeatedHubsTransferAtomicallyWithRealOwnerAndChecklist()
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["Operations:CommercialReconciliation:BlockOperationalTransfer"]="false"}).Build());
        await db.Database.MigrateAsync();
        var actor=Guid.NewGuid(); var company=Guid.NewGuid(); var quote=Guid.NewGuid(); var option=Guid.NewGuid();
        var team=new OperationsTeam {CompanyId=company,DepartmentCode="PANAMA",Name="QA HUB "+Guid.NewGuid(),
            Members=[new OperationsTeamMember {UserId=actor}]};
        var operation=new OperationsCase {CompanyId=company,AccountId=Guid.NewGuid(),ExecutiveUserId=actor,
            CreatedBy=actor,Idtra="QA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",
            ModalityCode="FTL",OriginCountryCode="PA",DestinationCountryCode="CR",Status="APERTURA_VALIDADA",
            SourceQuoteId=quote,SourceQuoteOptionId=option};
        var snapshot=new OperationsAcceptedQuoteSnapshot {CaseId=operation.Id,QuoteId=quote,AcceptedOptionId=option,
            CommercialRevision=1,EventId=Guid.NewGuid()};
        var route=new OperationsRoutingExecution {CaseId=operation.Id,SnapshotId=snapshot.Id,
            Fingerprint=OperationsRoutingExecutionPolicy.Fingerprint(operation,snapshot.Id),
            PlanJson=JsonSerializer.Serialize(new DynamicRoutingPlan(operation.Id,operation.Version,[],[team.Id],[]))};
        var checks=JsonSerializer.Serialize(new RoutingExecutionCheck[]{new("CHECK","Verify",true,false,false),
            new(OperationsRoutingExecutionPolicy.Handoff,"Advance",false,true,false)});
        var first=new OperationsRoutingExecutionStage {CaseId=operation.Id,PlanStageId=Guid.NewGuid(),Sequence=1,
            Department="PANAMA",Kind="HUB",TeamId=team.Id,ChecklistJson=checks};
        var second=new OperationsRoutingExecutionStage {CaseId=operation.Id,PlanStageId=Guid.NewGuid(),Sequence=2,
            Department="PANAMA",Kind="HUB",TeamId=team.Id,ChecklistJson=checks};
        db.AddRange(team,operation,snapshot,route,first,second,new OperationsCaseQuoteLink{
            CaseId=operation.Id,QuoteId=quote,QuoteOptionId=option,QuoteNumber="QA",IsPrimary=true,Status="ACCEPTED",
            SnapshotVersion=1,LinkedBy=actor});
        await db.SaveChangesAsync();
        await using(var tx=await db.Database.BeginTransactionAsync())
        {
            Assert.IsNull(await OperationsRoutingExecutionStore.ActivateAsync(db,operation,actor,CancellationToken.None));
            await db.SaveChangesAsync(); await tx.CommitAsync();
        }
        Assert.AreEqual("READY",first.State); Assert.AreEqual("PENDING",second.State);
        Assert.AreEqual(actor,first.AssigneeId);
        ClaimsPrincipal User(Guid companyId) => new(new ClaimsIdentity(new[]{
            new Claim(ClaimTypes.NameIdentifier,actor.ToString()),new Claim("company_id",companyId.ToString()),
            new Claim("scope","operations.case.read operations.destination.read operations.destination.update operations.destination.pa operations.workflow.transfer dhole.operations.collaboration.complete-task")
        },"integration-test"));
        var access=new OperationsCaseAccess(db);var http=new DefaultHttpContext {User=User(company)};
        Assert.IsTrue(await access.CanReadAsync(operation.Id,http.User,CancellationToken.None));
        Assert.IsFalse(await access.CanReadAsync(operation.Id,User(Guid.NewGuid()),CancellationToken.None));
        var requestId=Guid.NewGuid();
        OperationsRoutingExecutionEndpoints.StageCommand Advance()=>new(operation.Version,first.Version,requestId,"ADVANCE");
        var blocked=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,Advance(),http,db,access,CancellationToken.None);
        Assert.AreEqual(409,((IStatusCodeHttpResult)blocked).StatusCode);
        var check=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,
            new(operation.Version,first.Version,Guid.NewGuid(),"CHECK","CHECK","Confirmed"),http,db,access,CancellationToken.None);
        Assert.AreEqual(200,((IStatusCodeHttpResult)check).StatusCode);
        var advanced=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,Advance(),http,db,access,CancellationToken.None);
        Assert.AreEqual(200,((IStatusCodeHttpResult)advanced).StatusCode);
        Assert.AreEqual("COMPLETED",first.State); Assert.AreEqual("READY",second.State); Assert.AreEqual(actor,second.AssigneeId);
        var replay=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,Advance(),http,db,access,CancellationToken.None);
        Assert.AreEqual(200,((IStatusCodeHttpResult)replay).StatusCode);
        Assert.IsFalse(await db.CaseStages.AnyAsync(s=>s.CaseId==operation.Id && s.DepartmentCode=="PANAMA"));
        Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a=>a.CaseId==operation.Id && a.ActionCode=="operations.routing.stage.advance"));
    }
}
