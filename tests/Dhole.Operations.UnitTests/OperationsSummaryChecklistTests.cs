using Dhole.Operations.Domain.Services;
using Xunit;

namespace Dhole.Operations.UnitTests;

public class OperationsSummaryChecklistTests
{
    [Fact]
    public void CountsFutureRulesAndDeduplicatesWithinStageWithoutMergingDifferentLegs()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        OperationsSummaryChecklist.Stage[] stages = [new(a,"TRANSITO","IN_PROGRESS"),new(b,"TRANSITO","READY")];
        OperationsSummaryChecklist.Task[] tasks = [
            new(Guid.NewGuid(),a,null,"TRANSITO","TRACK","COMPLETED",null),
            new(Guid.NewGuid(),a,null,"TRANSITO","TRACK","PENDING",null),
            new(Guid.NewGuid(),b,null,"TRANSITO","TRACK","PENDING",null),
            new(Guid.NewGuid(),b,null,"TRANSITO","CANCELLED_RULE","CANCELLED",null)];
        OperationsSummaryChecklist.Planned[] plans = [new(a,"TRANSITO","TRACK"),new(b,"TRANSITO","TRACK"),new(b,"TRANSITO","CANCELLED_RULE"),new(null,"DOCUMENTACION","DRAFT")];
        var result = OperationsSummaryChecklist.Build(stages,tasks,plans,"COSTA_RICA",true,true);
        Assert.Equal(3,result.Total); Assert.Equal(1,result.Completed); Assert.Equal(2,result.Pending);
        Assert.Equal(1,result.Planned); Assert.Equal(33,result.Percent);
        Assert.Equal("NOT_APPLICABLE",result.Departments.Single(x => x.DepartmentCode == "PANAMA").State);
        Assert.Null(result.Departments.Single(x => x.DepartmentCode == "PANAMA").Percent);
    }
    [Fact]
    public void SkippedStagesAndTasksAreExcludedAndUnknownRouteIsNotInvented()
    {
        var a = Guid.NewGuid();
        var result = OperationsSummaryChecklist.Build([new(a,"PANAMA","SKIPPED")],
            [new(Guid.NewGuid(),a,null,"PANAMA",null,"PENDING",null)],[],null,false,true);
        Assert.Equal(0,result.Total); Assert.Null(result.Percent);
        Assert.Equal("NOT_APPLICABLE",result.Departments.Single(x => x.DepartmentCode == "PANAMA").State);
        Assert.Equal("UNRESOLVED",result.Departments.Single(x => x.DepartmentCode == "COSTA_RICA").State);
    }
    [Fact]
    public void TeamProgressIsOnlyProjectedForAuthorizedTeamsAndPlansAreNotNewTasks()
    {
        var stage = Guid.NewGuid(); var visible = Guid.NewGuid(); var other = Guid.NewGuid();
        var result = OperationsSummaryChecklist.Build([new(stage,"DOCUMENTACION","READY",visible)],
            [new(Guid.NewGuid(),stage,null,"DOCUMENTACION","DRAFT","COMPLETED",null),
             new(Guid.NewGuid(),null,other,"TRANSITO",null,"PENDING",null)],
            [new(stage,"DOCUMENTACION","DRAFT","Draft"),new(stage,"DOCUMENTACION","RELEASE","Liberación"),new(stage,"DOCUMENTACION","RELEASE","Liberación")],
            null,false,true,[visible]);
        Assert.Equal(3,result.Total);
        Assert.Single(result.Teams);
        Assert.Equal(visible,result.Teams.Single().TeamId);
        Assert.Equal(50,result.Teams.Single().Percent);
        Assert.Equal("RELEASE",result.PlannedActivities.Single().Code);
        Assert.Equal(1,result.PlannedActivities.Single().Count);
    }
}
