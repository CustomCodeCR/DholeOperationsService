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
    public void ItinerarySelectionUsesCanonicalNameAndDateAndSeparatesManualFromPricing()
    {
        var company = Guid.NewGuid();
        var id = Guid.NewGuid();
        var data = OperationsCargoMeasurements.Parse("""{"consolidationReference":"legacy 12","consolidationNumber":12,"actualDepartureDate":"2026-12-09"}""");
        var schedule = new OperationsConsolidationSchedule { Id=id, CompanyId=company, Modality="LTL", Name="LTL-040", Etd=new DateOnly(2026,12,15) };
        Assert.IsTrue(OperationsConsolidationSchedulePolicy.CanLink(schedule,"LTL",company));
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.CanLink(schedule,"LCL",company));
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.CanLink(schedule,"LTL",Guid.NewGuid()));
        OperationsConsolidationSchedulePolicy.Link(data,schedule);
        Assert.AreEqual(id.ToString("D"),data["sharedItineraryId"]?.ToString());
        Assert.IsNull(data["consolidationId"]);
        Assert.IsNull(data["consolidationNumber"]);
        Assert.AreEqual("LTL-040",data["consolidationReference"]?.ToString());
        Assert.AreEqual("2026-12-15",data["etm"]?.ToString());
        Assert.AreEqual("2026-12-09",data["actualDepartureDate"]?.ToString());
        schedule.Source="PRICING";schedule.Modality="LCL";schedule.CompanyId=null;
        Assert.IsTrue(OperationsConsolidationSchedulePolicy.CanLink(schedule,"LCL",company));
        OperationsConsolidationSchedulePolicy.Link(data,schedule);
        Assert.IsNull(data["sharedItineraryId"]);
        Assert.AreEqual(id.ToString("D"),data["consolidationId"]?.ToString());
        OperationsConsolidationSchedulePolicy.ClearLink(data);
        Assert.IsNull(data["consolidationId"]);
        Assert.IsNull(data["consolidationReference"]);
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
    [TestMethod]
    public void InheritedCutoffsPreserveManualFallbackAndReconcileWithoutDuplicateUpdates()
    {
        var id = Guid.NewGuid();
        var company = Guid.NewGuid();
        var data = OperationsCargoMeasurements.Parse("""{"cargoCutoffAt":"2026-12-19T08:00-06:00"}""");
        var schedule = new OperationsConsolidationSchedule {Id=id, CompanyId=company, Modality="LTL", Name="LTL-TEST",
            Cutoff=new DateOnly(2026,12,20), CargoCutoffAt="2026-12-20T12:00-06:00", DocumentCutoffAt="2026-12-19T16:00-06:00"};
        OperationsConsolidationSchedulePolicy.Link(data,schedule);
        Assert.AreEqual(schedule.CargoCutoffAt,data["sharedScheduleCargoCutoffAt"]?.ToString());
        Assert.AreEqual(schedule.DocumentCutoffAt,data["sharedScheduleDocumentCutoffAt"]?.ToString());
        var operation = new OperationsCase {CompanyId=company,ModalityCode="LTL",Status="ACTIVE",OpeningDataJson=data.ToJsonString()};
        Assert.IsFalse(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
        schedule.Version++; schedule.CargoCutoffAt=null;
        Assert.IsTrue(OperationsConsolidationSchedulePolicy.Apply(operation,schedule));
        data=OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        Assert.IsNull(data["sharedScheduleCargoCutoffAt"]);
        Assert.AreEqual("2026-12-19T08:00-06:00",data["cargoCutoffAt"]?.ToString());
        Assert.IsTrue(OperationsOriginDetails.HasCargoCutoff(data));
        Assert.IsFalse(OperationsOriginDetails.ValidCutoffInstant("2026-12-20"));
        OperationsConsolidationSchedulePolicy.ClearLink(data);
        Assert.IsNull(data["sharedScheduleDocumentCutoffAt"]);
        Assert.AreEqual("2026-12-19T08:00-06:00",data["cargoCutoffAt"]?.ToString());
    }
}
