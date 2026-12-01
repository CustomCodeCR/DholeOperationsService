using System.Security.Claims;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsAnalyticsStagePostgresTests
{
    [TestMethod]
    public async Task AggregatesUseOwnerVisibilityAndLocalDate()
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(connection))Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx=await db.Database.BeginTransactionAsync();
        var actor=Guid.NewGuid();var company=Guid.NewGuid();
        var team=new OperationsTeam {CompanyId=company,DepartmentCode="APERTURAS",Name="Analytics-"+Guid.NewGuid()};
        db.AddRange(team,new OperationsTeamMember{Team=team,TeamId=team.Id,UserId=actor,IsSupervisor=true,RoleCode=OperationsTeamResponsibility.LogisticsManager});
        foreach(var id in new[]{company,Guid.NewGuid()})
        {
            var operation=new OperationsCase{CompanyId=id,AccountId=Guid.NewGuid(),ExecutiveUserId=actor,CreatedBy=actor,Idtra="IDTRA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",ModalityCode="FCL",Status="COMPLETED"};
            var start=new DateTimeOffset(2026,12,1,2,0,0,TimeSpan.Zero);
            db.AddRange(operation,new OperationsCaseStage{Case=operation,CaseId=operation.Id,TeamId=id==company?team.Id:null,DepartmentCode="APERTURAS",Status="COMPLETED",StartedAtUtc=start,CompletedAtUtc=start.AddHours(3)});
        }
        await db.SaveChangesAsync();
        var user=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,actor.ToString()),new Claim("company_id",company.ToString()),new Claim("scope","operations.case.read operations.case.read-all analytics.datasource.query analytics.dashboard.view")],"test"));
        var audiences=await OperationsAnalyticsEndpoints.OwnAudiencesAsync(db,user,company,default);
        Assert.HasCount(2,audiences);
        Assert.IsTrue(audiences.Any(a=>a.Kind=="team"&&a.Key==company.ToString()+"/"+team.Id.ToString()));
        Assert.IsTrue(audiences.Any(a=>a.Kind=="department"&&a.Key==company.ToString()+"/APERTURAS"));
        var rows=OperationsAnalyticsEndpoints.VisibleRows(db,new OperationsCaseAccess(db),user,company);
        var q=new OperationsAnalyticsEndpoints.StageQuery("operations.stages",["departmentCode","month"],[new("Stages","COUNT()"),new("Hours","SUM(duration_hours)")],Sort:"desc");
        var result=await OperationsAnalyticsEndpoints.AggregateAsync(rows,q,default);
        Assert.AreEqual(1,result.SourceRows);Assert.HasCount(1,result.Rows);
        Assert.AreEqual("2026-11",result.Rows[0].Dimensions[1]);Assert.AreEqual(1m,result.Rows[0].Values[0]);Assert.AreEqual(3m,result.Rows[0].Values[1]);
        var empty=await OperationsAnalyticsEndpoints.AggregateAsync(rows,q with {Dimensions=[],Filters=[new("departmentCode","NO-MATCH")]},default);
        Assert.AreEqual(0m,empty.Rows[0].Values[0]);Assert.IsNull(empty.Rows[0].Values[1]);
        var longer=await OperationsAnalyticsEndpoints.AggregateAsync(rows,q with {Dimensions=[],Filters=[new("duration_hours","2","gt")]},default);
        Assert.AreEqual(1,longer.MatchedRows);Assert.AreEqual(3m,longer.Rows[0].Values[1]);
        var shorter=await OperationsAnalyticsEndpoints.AggregateAsync(rows,q with {Dimensions=[],Filters=[new("duration_hours","3","lt")]},default);
        Assert.AreEqual(0,shorter.MatchedRows);Assert.AreEqual(0m,shorter.Rows[0].Values[0]);
        var missing=await OperationsAnalyticsEndpoints.AggregateAsync(rows,q with {Dimensions=[],Filters=[new("duration_hours","","isNull")]},default);
        Assert.AreEqual(0,missing.MatchedRows);
        Assert.IsFalse(OperationsAnalyticsEndpoints.Supports(q with {Filters=[new("departmentCode","AP","contains")]}));
        Assert.IsFalse(OperationsAnalyticsEndpoints.Supports(q with {Filters=[new("duration_hours","NaN","gt")]}));
        team.IsActive=false;await db.SaveChangesAsync();
        Assert.IsEmpty(await OperationsAnalyticsEndpoints.OwnAudiencesAsync(db,user,company,default));
        await tx.RollbackAsync();
    }
}
