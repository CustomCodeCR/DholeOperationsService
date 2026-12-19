using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public class OperationsSummaryChecklistTests
{
    [TestMethod]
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
        Assert.AreEqual(3,result.Total); Assert.AreEqual(1,result.Completed); Assert.AreEqual(2,result.Pending);
        Assert.AreEqual(1,result.Planned); Assert.AreEqual(33,result.Percent);
        Assert.AreEqual("NOT_APPLICABLE",result.Departments.Single(x => x.DepartmentCode == "PANAMA").State);
        Assert.IsNull(result.Departments.Single(x => x.DepartmentCode == "PANAMA").Percent);
    }
    [TestMethod]
    public void SkippedStagesAndTasksAreExcludedAndUnknownRouteIsNotInvented()
    {
        var a = Guid.NewGuid();
        var result = OperationsSummaryChecklist.Build([new(a,"PANAMA","SKIPPED")],
            [new(Guid.NewGuid(),a,null,"PANAMA",null,"PENDING",null)],[],null,false,true);
        Assert.AreEqual(0,result.Total); Assert.IsNull(result.Percent);
        Assert.AreEqual("NOT_APPLICABLE",result.Departments.Single(x => x.DepartmentCode == "PANAMA").State);
        Assert.AreEqual("UNRESOLVED",result.Departments.Single(x => x.DepartmentCode == "COSTA_RICA").State);
    }
    [TestMethod]
    public void TeamProgressIsOnlyProjectedForAuthorizedTeamsAndPlansAreNotNewTasks()
    {
        var stage = Guid.NewGuid(); var visible = Guid.NewGuid(); var other = Guid.NewGuid();
        var result = OperationsSummaryChecklist.Build([new(stage,"DOCUMENTACION","READY",visible)],
            [new(Guid.NewGuid(),stage,null,"DOCUMENTACION","DRAFT","COMPLETED",null),
             new(Guid.NewGuid(),null,other,"TRANSITO",null,"PENDING",null)],
            [new(stage,"DOCUMENTACION","DRAFT","Draft"),new(stage,"DOCUMENTACION","RELEASE","Liberación"),new(stage,"DOCUMENTACION","RELEASE","Liberación")],
            null,false,true,[visible]);
        Assert.AreEqual(3,result.Total);
        Assert.AreEqual(1,result.Teams.Count());
        Assert.AreEqual(visible,result.Teams.Single().TeamId);
        Assert.AreEqual(50,result.Teams.Single().Percent);
        Assert.AreEqual("RELEASE",result.PlannedActivities.Single().Code);
        Assert.AreEqual(1,result.PlannedActivities.Single().Count);
    }
    [TestMethod]
    public void ExplicitTransferIsApplicableAndUnconfiguredDepartmentsAreNotCompleted()
    {
        var result = OperationsSummaryChecklist.Build([],[],[],"COSTA_RICA",true,true,null,["PANAMA","COSTA_RICA"]);
        Assert.AreEqual("UNCONFIGURED",result.Departments.Single(r => r.DepartmentCode == "PANAMA").State);
        Assert.AreEqual("UNCONFIGURED",result.Departments.Single(r => r.DepartmentCode == "COSTA_RICA").State);
        Assert.AreEqual("UNCONFIGURED",result.Departments.Single(r => r.DepartmentCode == "FINANZAS").State);
        Assert.AreEqual("NOT_APPLICABLE",result.Departments.Single(r => r.DepartmentCode == "REGIONAL").State);
        Assert.IsNull(result.Percent);
        Assert.AreEqual("REGIONAL",OperationsSummaryChecklist.Group("DESTINO_GT"));
        Assert.AreEqual("COSTA_RICA",OperationsSummaryChecklist.Group("DESTINO_CR"));
    }
    [TestMethod]
    public void TeamPlansOnlyExposeAssignedAuthorizedStagesAndDoNotRepeatRegisteredRules()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        var teamA = Guid.NewGuid(); var teamB = Guid.NewGuid();
        OperationsSummaryChecklist.Stage[] stages = [new(a,"COORDINACION_ORIGEN","READY",teamA),
            new(b,"COORDINACION_ORIGEN","READY",teamB),new(c,"TRANSITO","COMPLETED",teamA)];
        OperationsSummaryChecklist.Task[] tasks = [new(Guid.NewGuid(),a,teamA,"COORDINACION_ORIGEN","REGISTERED","PENDING",null)];
        OperationsSummaryChecklist.Planned[] plans = [new(a,"COORDINACION_ORIGEN","REGISTERED","Registered"),
            new(a,"COORDINACION_ORIGEN","NEW","New"),new(a,"COORDINACION_ORIGEN","NEW","New"),
            new(b,"COORDINACION_ORIGEN","NEW","Other team"),new(c,"TRANSITO","NEW","Historical"),
            new(null,"DOCUMENTACION","NEW","Unassigned")];
        var result = OperationsSummaryChecklist.TeamPlans(stages,tasks,plans,[teamA]);
        Assert.HasCount(1,result);
        Assert.AreEqual(teamA,result[0].TeamId);
        Assert.AreEqual(a,result[0].StageId);
        Assert.AreEqual("NEW",result[0].Code);
        Assert.IsEmpty(OperationsSummaryChecklist.TeamPlans(stages,tasks,plans,[]));
    }

    [TestMethod]
    public void PersistedFutureDestinationRulesRemainPlannedWithoutDuplicateCounts()
    {
        var stage = Guid.NewGuid();
        var team = Guid.NewGuid();
        var result = OperationsSummaryChecklist.Build([new(stage,"COSTA_RICA","WAITING_ARRIVAL",team)],
            [new(Guid.NewGuid(),stage,null,"COSTA_RICA","DES-02","PENDING",null)],
            [new(stage,"COSTA_RICA","DES-02","Confirmar arribo")], "COSTA_RICA", true, true, [team]);
        var row = result.Departments.Single(r => r.DepartmentCode == "COSTA_RICA");
        Assert.AreEqual("PLANNED", row.State);
        Assert.AreEqual(1,row.Planned);
        Assert.AreEqual(1,row.Total);
        Assert.AreEqual(0,row.Completed);
    }
}
