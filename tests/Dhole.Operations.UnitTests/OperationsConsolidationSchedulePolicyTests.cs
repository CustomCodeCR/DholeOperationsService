using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsConsolidationSchedulePolicyTests
{
    [TestMethod]
    public void NewerScheduleChangesPlanningButPreservesActualsAndRejectsReplay()
    {
        var id=Guid.NewGuid();
        var operation=new OperationsCase {ModalityCode="LCL",Status="ACTIVE",OpeningDataJson=JsonSerializer.Serialize(new {
            consolidationId=id,etm="2026-12-10",actualDepartureDate="2026-12-09"})};
        var schedule=new OperationsConsolidationSchedule {Id=id,Source="PRICING",Name="Consolidado",Modality="LCL",
            Cutoff=new DateOnly(2026,12,12),Etd=new DateOnly(2026,12,14),Version=2};
        Assert.IsTrue(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
        using var json=JsonDocument.Parse(operation.OpeningDataJson);
        Assert.AreEqual("2026-12-14",json.RootElement.GetProperty("etm").GetString());
        Assert.AreEqual("2026-12-09",json.RootElement.GetProperty("actualDepartureDate").GetString());
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
        schedule.Version=1;
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
    }

    [TestMethod]
    public void ManualScheduleCannotCrossCompanyOrModifyClosedCase()
    {
        var id=Guid.NewGuid();
        var operation=new OperationsCase {CompanyId=Guid.NewGuid(),ModalityCode="LTL",Status="ACTIVE",
            OpeningDataJson=JsonSerializer.Serialize(new {sharedItineraryId=id})};
        var schedule=new OperationsConsolidationSchedule {Id=id,CompanyId=Guid.NewGuid(),Modality="LTL",Name="Regional"};
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
        schedule.CompanyId=operation.CompanyId;operation.Status="COMPLETED";
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
    }
}
