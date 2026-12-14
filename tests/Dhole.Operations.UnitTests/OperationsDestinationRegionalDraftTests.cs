using Dhole.Operations.Domain.Services;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Api.Endpoints;
using Policy = Dhole.Operations.Domain.Services.OperationsDestinationCommonPolicy;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDestinationRegionalDraftTests
{
    private static readonly DateTimeOffset Now=new(2026,12,12,12,0,0,TimeSpan.Zero);
    private static Policy.Scope Scope(string country) => new("legacy",Guid.NewGuid(),null,country,"FINAL","ROAD",
        null,null,null,Now.AddDays(-1),null,false,true,false,false,false,false,false,false,[],null,[],[]);

    [TestMethod]
    public void StartingDestinationOnlyMovesReadyStagesAndPreservesFacts()
    {
        foreach(var department in new[]{"COSTA_RICA","PANAMA","DESTINO_GT"})
        {
            var stage=new OperationsCaseStage {CaseId=Guid.NewGuid(),DepartmentCode=department,Status="READY",DestinationCommonJson="{}"};
            Assert.IsTrue(OperationsDestinationCommonEndpoints.StartReadyStage(stage,Now));
            Assert.AreEqual("IN_PROGRESS",stage.Status);
            Assert.AreEqual((DateTimeOffset?)Now,stage.StartedAtUtc);
            Assert.AreEqual("{}",stage.DestinationCommonJson);
            Assert.IsFalse(OperationsDestinationCommonEndpoints.StartReadyStage(stage,Now.AddHours(1)));
            Assert.AreEqual((DateTimeOffset?)Now,stage.StartedAtUtc);
        }
        foreach(var status in new[]{"PENDING","WAITING_ARRIVAL","COMPLETED","SKIPPED","CANCELLED"})
        {
            var stage=new OperationsCaseStage {CaseId=Guid.NewGuid(),DepartmentCode="COSTA_RICA",Status=status};
            Assert.IsFalse(OperationsDestinationCommonEndpoints.StartReadyStage(stage,Now));
            Assert.AreEqual(status,stage.Status);
            Assert.IsNull(stage.StartedAtUtc);
        }
    }

    [TestMethod]
    public void RegionalFieldsAndRulesDoNotApplyToPanamaOrCostaRica()
    {
        foreach(var country in new[]{"GT","SV","HN","NI","CO","CW"})
        {
            var scope=Scope(country);
            Assert.IsTrue(Policy.Fields(scope).Any(f=>f.Code=="REG_BOOKING_REFERENCE"));
            var checks=Policy.Evaluate(scope,Policy.Empty(),[],[],[],Now);
            Assert.IsTrue(checks.Single(c=>c.Code=="REG-01").Complete);
            Assert.IsFalse(checks.Single(c=>c.Code=="REG-02").Complete);
            Assert.IsFalse(checks.Any(c=>c.Code=="REG-08" || c.Code=="REG-05" || c.Code.StartsWith("INV-")));
        }
        foreach(var country in new[]{"PA","CR"})
            Assert.IsFalse(Policy.Fields(Scope(country)).Any(f=>f.Code.StartsWith("REG_")));
    }

    [TestMethod]
    public void CostaRicaPartialIsSeparateAndNeverIncludesImportServices()
    {
        var partial=Scope("CR") with {Kind=Policy.LocalExportKind,RegionalCrPartial=true,RegionalPickup=true,Customs=true,
            Warehouse=false,Delivery=false,LocalServices=[new(Guid.NewGuid().ToString(),"Recolección")]};
        var fields=Policy.Fields(partial);
        Assert.IsTrue(fields.Any(f=>f.Code=="REG_PICKUP_PROOF"));
        Assert.IsTrue(fields.Any(f=>f.Code=="CUSTOMS_RELEASE_PROOF"));
        Assert.IsFalse(fields.Any(f=>f.Code.Contains("TAX")||f.Code.Contains("WAREHOUSE")||f.Code.Contains("DELIVERY")));
        Assert.IsFalse(Policy.ValidInput(partial,new(){["REG_TAX_AMOUNT"]="10"},[],Now));
        Assert.IsFalse(OperationsItineraryPolicy.IsDestinationForCase(Policy.RegionalCrDepartment,"CR",false));
        Assert.AreEqual("COSTA_RICA",OperationsItineraryPolicy.DestinationDepartment("CR"));
    }

    [TestMethod]
    public void BorderEvidenceIsScopedAndChronological()
    {
        var scope=Scope("GT") with {RegionalFromCountry="SV"};
        Assert.IsTrue(Policy.Fields(scope).Any(f=>f.Code=="REG_BORDER_DOCUMENT"));
        Assert.IsFalse(Policy.ValidInput(scope,new(){["REG_BORDER_ENTRY"]="2026-12-11T12:00:00Z",["REG_BORDER_EXIT"]="2026-12-11T11:00:00Z"},[],Now));
        Assert.IsFalse(Policy.ValidInput(scope,new(){["REG_BORDER_ENTRY"]="2026-12-11T12:00:00"},[],Now));
        Assert.IsFalse(Policy.Evaluate(scope,Policy.Empty(),[],[],[],Now).Single(c=>c.Code=="REG-BORDER").Complete);
    }

    [TestMethod]
    public void RegionalCoordinationCompletesFromSavedFactsWithoutFinalValidation()
    {
        var scope=Scope("GT") with {RegionalFromCountry="SV",Warehouse=false};
        var progress=new Policy.Progress(new()
        {
            ["REG_AGENT"]=Guid.NewGuid().ToString(),
            ["REG_COORDINATION_REFERENCE"]="Comunicación registrada",
            ["REG_CARRIER"]=Guid.NewGuid().ToString(),
            ["REG_BOOKING_REFERENCE"]="Reserva confirmada"
        },[],Now,false);
        var checks=Policy.Evaluate(scope,progress,[],[],[],Now);
        Assert.IsTrue(checks.Single(c=>c.Code=="REG-02").Complete);
        Assert.IsTrue(checks.Single(c=>c.Code=="REG-03").Complete);
        Assert.IsFalse(checks.Single(c=>c.Code=="REG-BORDER").Complete);
        Assert.IsFalse(checks.Single(c=>c.Code=="DES-12").Complete);
        progress.Fields.Remove("REG_AGENT");
        Assert.IsFalse(Policy.Evaluate(scope,progress,[],[],[],Now).Single(c=>c.Code=="REG-02").Complete);
    }

    [TestMethod]
    public void WarehouseCannotWithdrawMoreThanReceivedOrBeforeEntry()
    {
        var scope=Scope("GT");
        Assert.IsFalse(Policy.ValidInput(scope,new(){["REG_RECEIVED_QUANTITY"]="3",["REG_WITHDRAWN_QUANTITY"]="4"},[],Now));
        Assert.IsFalse(Policy.ValidInput(scope,new(){["ACTUAL_WAREHOUSE_ENTRY"]="2026-12-12",["REG_WAREHOUSE_EXIT"]="2026-12-11"},[],Now));
    }
}
