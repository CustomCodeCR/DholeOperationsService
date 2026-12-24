using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRoutingExecutionPolicyTests
{
    [TestMethod]
    public void OnlyBlockingChecksPreventTransfer()
    {
        var checks=new RoutingExecutionCheck[] {
            new("TRACK","Tracking",true,false,false),
            new("NOTICE","Arrival notice",false,false,false),
            new(OperationsRoutingExecutionPolicy.Handoff,"Transfer",false,true,false)
        };
        CollectionAssert.AreEqual(new[]{"TRACK"},OperationsRoutingExecutionPolicy.Pending(checks));
        checks[0]=checks[0] with {CompletedBy=Guid.NewGuid()};
        Assert.IsEmpty(OperationsRoutingExecutionPolicy.Pending(checks));
    }
    [TestMethod]
    public void ChangingAdministrativeDataDoesNotInvalidateRouteButChangingTransportDoes()
    {
        var operation=new OperationsCase { ModalityCode="FCL",OpeningDataJson="""{"transportType":"MARITIME","shipmentType":"FCL","pol":"CN","customerNotes":"A"}""" };
        var snapshot=Guid.NewGuid(); var before=OperationsRoutingExecutionPolicy.Fingerprint(operation,snapshot);
        operation.OpeningDataJson="""{"transportType":"MARITIME","shipmentType":"FCL","pol":"CN","customerNotes":"B"}""";
        Assert.AreEqual(before,OperationsRoutingExecutionPolicy.Fingerprint(operation,snapshot));
        operation.ModalityCode="AIR";
        Assert.AreNotEqual(before,OperationsRoutingExecutionPolicy.Fingerprint(operation,snapshot));
    }
    [TestMethod]
    public void ReplanCannotReplaceExecutedInstanceOrTeam()
    {
        var team=Guid.NewGuid(); var stage=new DynamicRoutingStage(Guid.NewGuid(),1,"HUB",Guid.NewGuid(),"Panama","PA",
            Guid.NewGuid(),"ROAD","FTL","PANAMA",team,"Panama","PLANNED",null,null,null,null,null,false,Guid.NewGuid());
        var row=new OperationsRoutingExecutionStage { PlanStageId=stage.Id,Sequence=1,State="COMPLETED",Kind="HUB",
            Department="PANAMA",TeamId=team,PlanJson=JsonSerializer.Serialize(stage) };
        var plan=new DynamicRoutingPlan(Guid.NewGuid(),1,[stage],[team],[]);
        Assert.IsTrue(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[stage with {TeamId=Guid.NewGuid()}]}));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[]}));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[stage with {Shipment="LTL"}]}));
    }
}
