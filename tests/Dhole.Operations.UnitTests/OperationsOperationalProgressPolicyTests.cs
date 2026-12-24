using Dhole.Operations.Domain.Services;
using Common = Dhole.Operations.Domain.Services.OperationsDestinationCommonPolicy;
using Progress = Dhole.Operations.Domain.Services.OperationsOperationalProgressPolicy;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOperationalProgressPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026,12,24,18,0,0,TimeSpan.Zero);
    private static Common.Scope Scope(string kind = "FINAL", string transport = "AIR", DateTimeOffset? arrival = null,
        bool warehouse = false, bool customs = false, bool delivery = false, bool equipment = false, string? onward = null) =>
        new("scope",Guid.NewGuid(),Guid.NewGuid(),"CR",kind,transport,null,null,null,arrival,null,true,
            warehouse,false,false,customs,delivery,equipment,false,[],null,[],[],OutboundTransport:onward);

    [TestMethod]
    public void ActualArrivalIsNotEtaAndDoesNotFinishDestination()
    {
        Assert.AreEqual("DEST_ARRIVAL_COORDINATION",Progress.Destination(Scope(),Common.Empty(),[],Now));
        Assert.AreEqual("DEST_CARGO_ARRIVED",Progress.Destination(Scope(arrival:Now),Common.Empty(),[],Now));
        Assert.AreEqual("DEST_OPERATION_COMPLETED",Progress.Destination(Scope(arrival:Now),Common.Empty(),[],Now,true));
    }

    [TestMethod]
    public void HubNeverCompletesFinalOperationAndRequiresValidatedChecks()
    {
        var scope=Scope("ENTRY_TRANSFER","MARITIME",Now.AddDays(-1),onward:"ROAD");
        Assert.AreEqual("DEST_CARGO_ARRIVED",Progress.Destination(scope,Common.Empty(),[],Now));
        var data=Common.Empty() with {Validated=true};
        Assert.AreEqual("DEST_READY_TO_TRANSFER",Progress.Destination(scope,data,[new("DES-12","Validar",true)],Now));
        Assert.AreEqual("DEST_READY_TO_TRANSFER",Progress.Destination(scope,data,[],Now,true));
        Assert.IsNull(Progress.Destination(scope with {Kind="LOCAL_EXPORT"},data,[],Now,true));
    }

    [TestMethod]
    public void DestinationFactsAreIndependentAndRoutineSaveCannotRegress()
    {
        var scope=Scope(arrival:Now.AddDays(-1),warehouse:true);
        var data=Common.Empty() with { Fields=new() {["ACTUAL_WAREHOUSE_ENTRY"]="2026-12-24",["WAREHOUSE_ENTRY_REFERENCE"]="recepción"} };
        Assert.AreEqual("DEST_WAREHOUSE",Progress.Destination(scope,data,[],Now));
        var prior=data with {OperationalStatusCode="DEST_WAREHOUSE",Fields=new()};
        Assert.AreEqual("DEST_WAREHOUSE",Progress.Destination(scope,prior,[],Now));
        Assert.AreEqual("DEST_CARGO_ARRIVED",Progress.Destination(scope with {Warehouse=false},data,[],Now));
    }

    [TestMethod]
    public void FinanceCannotBypassReconciliationOrReopenCancelledCase()
    {
        Assert.IsTrue(Progress.CanRecordFinance(null,"FIN_SUPPLIER_INVOICES_PENDING","ACTIVE"));
        Assert.IsTrue(Progress.CanRecordFinance("FIN_PRESETTLEMENT","FIN_BILLING","ACTIVE"));
        Assert.IsFalse(Progress.CanRecordFinance("FIN_DOCUMENTS_PENDING","FIN_BILLING","ACTIVE"));
        Assert.IsFalse(Progress.CanRecordFinance("FIN_BILLING","FIN_SETTLED","ACTIVE"));
        Assert.IsTrue(Progress.CanRecordFinance("FIN_SETTLED","FIN_ARCHIVED","COMPLETED"));
        Assert.IsFalse(Progress.CanRecordFinance("FIN_BILLING","FIN_PAYMENT_PENDING","CANCELLED"));
    }
}
