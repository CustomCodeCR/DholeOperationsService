using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRoutingExecutionPolicyTests
{
    [TestMethod]
    public void OnlyRoutingInputsTriggerOperationalReassignment()
    {
        const string previous = """{"poe":"Entry","operationDirection":"IMPORT","services":[{"serviceCode":"FREIGHT","quantity":1}]}""";
        var operation = new OperationsCase { ModalityCode = "LCL", OpeningDataJson =
            """{"poe":"Entry","operationDirection":"IMPORT","services":[{"serviceCode":"FREIGHT","quantity":2}],"actualWeightValue":15,"length":2}""" };
        Assert.IsFalse(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, previous, "LCL", null, null));
        operation.OpeningDataJson = previous.Replace("IMPORT", "EXPORT", StringComparison.Ordinal);
        Assert.IsTrue(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, previous, "LCL", null, null));
    }

    [TestMethod]
    public void RecordingFclEquipmentOnAnExistingRouteDoesNotRequireReplanning()
    {
        const string before = """
            {"incoterm":"EXW","transportType":"MARITIME","shipmentType":"FCL","poe":"Caldera","equipment":[{"equipmentType":"40 High Cube","quantity":1}]}
            """;
        var operation = new OperationsCase { ModalityCode = "FCL", OpeningDataJson = """
            {"incoterm":"EXW","transportType":"MARITIME","shipmentType":"FCL","poe":"Caldera","equipment":[{"equipmentType":"40HC","quantity":1}],"equipmentUnits":[{"containerNumber":"TEST1234567"}]}
            """ };
        Assert.IsFalse(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, before, "FCL", null, null));
        operation.OpeningDataJson = operation.OpeningDataJson.Replace("Caldera", "Moín", StringComparison.Ordinal);
        Assert.IsTrue(OperationsRoutingExecutionPolicy.ModificationChangesRoute(operation, before, "FCL", null, null));
    }

    [TestMethod]
    public void RecalculationKeepsCompletedChecksAndIntroducesNewRequirements()
    {
        var completed = new RoutingExecutionCheck("OLD", "Previous", true, false, false, CompletedBy: Guid.NewGuid());
        var planned = new RoutingExecutionCheck("NEW", "New", true, false, false);
        var checks = OperationsRoutingExecutionPolicy.ReconcileChecklist([completed], [planned]);
        CollectionAssert.AreEqual(new[] { "NEW" }, OperationsRoutingExecutionPolicy.Pending(checks));
        Assert.AreEqual(completed, checks.Single(c => c.Code == "OLD"));
    }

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
    public void ModifiedOperationalRouteCannotBePreparedAgainstOldCommercialAnchors()
    {
        var pol=new RoutingScopePoint(Guid.NewGuid(),"CN","CN","CN"); var pod=new RoutingScopePoint(Guid.NewGuid(),"CR","CR","CR");
        var scope=new QuotedRoutingScope(1,"EXW",null,"IMPORT","FCL","MARITIME",pol,pod,pod,null,null,null,null,[],[],
            true,true,true,true,false,false,false,[]);
        var locations=new Dictionary<Guid,OperationsItineraryPolicy.Location> {
            [pol.Id]=new(pol.Id,"CN","CN","CY"),[pod.Id]=new(pod.Id,"CR","CR","CY") };
        var operation=new OperationsCase {ModalityCode="FCL",OriginCountryCode="CN",DestinationCountryCode="CR"};
        Assert.IsTrue(OperationsRoutingExecutionPolicy.MatchesAcceptedRoute(operation,scope,locations));
        operation.OpeningDataJson=JsonSerializer.Serialize(new {polCatalogId=Guid.NewGuid()});
        Assert.IsFalse(OperationsRoutingExecutionPolicy.MatchesAcceptedRoute(operation,scope,locations));
        operation.OpeningDataJson="{}"; operation.ModalityCode="AIR";
        Assert.IsFalse(OperationsRoutingExecutionPolicy.MatchesAcceptedRoute(operation,scope,locations));
    }
    [TestMethod]
    public void ReplanCannotReplaceExecutedInstanceOrTeam()
    {
        var team=Guid.NewGuid(); var stage=new DynamicRoutingStage(Guid.NewGuid(),1,"HUB",Guid.NewGuid(),"Panama","PA",
            Guid.NewGuid(),"ROAD","FTL","PANAMA",team,"Panama","PLANNED",null,null,null,null,null,false,Guid.NewGuid());
        var row=new OperationsRoutingExecutionStage { PlanStageId=stage.Id,Sequence=1,Status="COMPLETED",Kind="HUB",
            DepartmentCode="PANAMA",TeamId=team,PlanJson=JsonSerializer.Serialize(stage) };
        var plan=new DynamicRoutingPlan(Guid.NewGuid(),1,[stage],[team],[]);
        Assert.IsTrue(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[stage with {TeamId=Guid.NewGuid()}]}));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[]}));
        Assert.IsFalse(OperationsRoutingExecutionPolicy.PrefixPreserved([row],plan with {Stages=[stage with {Shipment="LTL"}]}));
    }
}
