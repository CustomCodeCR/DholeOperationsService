using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using static Dhole.Operations.Domain.Services.OperationsCargoDetail;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCargoCommercialComparisonTests
{
    private static Line Cargo(Guid? equipment = null) => new(Guid.NewGuid(),equipment,null,null,"Carga",null,null,null,
        2,new(50,"KG"),new(49,"KG"),equipment.HasValue ? new(1,"CBM",true) : null,
        equipment.HasValue ? null : new(100,100,100,"CM"),equipment.HasValue ? null : true);

    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void DetailedMeasurementsOverrideLegacyAndDescriptionDoesNotChangeFingerprint(string mode)
    {
        var row = Cargo();
        var operation = new OperationsCase { ModalityCode=mode, OpeningDataJson="""{"weightKg":999,"packageCount":999,"volumeCbm":999}""",
            CargoDetailJson=JsonSerializer.Serialize(new Detail(mode,6000,[row])) };
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson=JsonSerializer.Serialize(new {
            shipmentMode=mode,cargo=new { weightKg=100,volumeCbm=2,packages=2,airChargeableWeightKg=300,
                cargoLinesJson="""[{"packages":2,"lengthCm":100,"widthCm":100,"heightCm":100,"isStackable":true}]""" }}) };
        var original = OperationsQuoteComparison.Compare(operation,snapshot);
        foreach(var field in new[]{"packageCount","weightValue","volumeValue","cargoDimensions","cargoStackability"})
            Assert.AreEqual("MATCH",original.Rows.Single(r=>r.Field==field).Status);
        operation.CargoDetailJson=JsonSerializer.Serialize(new Detail(mode,6000,[row with { CommercialDescription="Nuevo texto", CabysCode="1234567890123" }]));
        Assert.AreEqual(original.Fingerprint,OperationsQuoteComparison.Compare(operation,snapshot).Fingerprint);
        operation.CargoDetailJson=JsonSerializer.Serialize(new Detail(mode,6000,[row with { Size=new(200,100,100,"CM"),Stackable=false,Gross=null }]));
        var change=OperationsQuoteComparison.Compare(operation,snapshot);
        Assert.AreEqual("UNCONFIRMED",change.Rows.Single(r=>r.Field=="weightValue").Status);
        Assert.AreEqual("CHANGED",change.Rows.Single(r=>r.Field=="cargoDimensions").Status);
        Assert.AreEqual("CHANGED",change.Rows.Single(r=>r.Field=="cargoStackability").Status);
        if(mode=="AIR") Assert.AreEqual("UNCONFIRMED",change.Rows.Single(r=>r.Field=="cargoChargeableKg").Status);
        Assert.AreNotEqual(original.Fingerprint,change.Fingerprint);
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    public void FullEquipmentOnlyWeightRelatedToQuotedChargeOrExplicitLimit(string mode)
    {
        var operation = new OperationsCase { Id=Guid.NewGuid(),ModalityCode=mode,
            OpeningDataJson="""{"equipment":[{"equipmentType":"40HC","quantity":1}]}""" };
        var equipment=EquipmentFor(operation.Id,OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson)))[0];
        var row=Cargo(equipment.Id) with { Gross=new(23000,"KG",true) };
        operation.CargoDetailJson=JsonSerializer.Serialize(new Detail(mode,6000,[row]));
        var snapshot=new OperationsAcceptedQuoteSnapshot { SnapshotJson=JsonSerializer.Serialize(new {
            shipmentMode=mode,equipment=new[]{new { equipmentCode="40HC",quantity=1 }},
            cargo=new { weightKg=20000,volumeCbm=3,packages=10,overweightThresholdKg=21500,overweightUnits=0 } })};
        var result=OperationsQuoteComparison.Compare(operation,snapshot);
        Assert.IsFalse(result.Rows.Any(x=>x.Field is "packageCount" or "weightValue" or "volumeValue" or "cargoDescription"));
        Assert.AreEqual("CHANGED",result.Rows.Single(x=>x.Field=="cargoOverweightUnits").Status);
        Assert.AreEqual("MATCH",result.Rows.Single(x=>x.Field=="equipment").Status);
    }
    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void AcceptedCargoRevisionReconcilesDimensionsAndChargeableWeight(string mode)
    {
        var operation = new OperationsCase { Id=Guid.NewGuid(),ModalityCode=mode, OpeningDataJson="{}",
            CargoDetailJson=JsonSerializer.Serialize(new Detail(mode,6000,[Cargo() with { Size=new(200,100,100,"CM"),Stackable=false }])) };
        var quoteId=Guid.NewGuid();var optionId=Guid.NewGuid();
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId=operation.Id,QuoteId=quoteId,AcceptedOptionId=optionId,CommercialRevision=1,
            SnapshotJson=JsonSerializer.Serialize(new { shipmentMode=mode,cargo=new {weightKg=100,volumeCbm=2,packages=2,
                airChargeableWeightKg=100,cargoLinesJson="""[{"packages":2,"lengthCm":100,"widthCm":100,"heightCm":100,"isStackable":true}]"""},costLines=Array.Empty<object>() }) };
        var comparison=OperationsQuoteComparison.Compare(operation,snapshot);
        var review=new OperationsQuoteDiscrepancyReview {CaseId=operation.Id,QuoteId=quoteId,AcceptedOptionId=optionId,
            CommercialRevision=1,Fingerprint=comparison.Fingerprint};
        var saved=JsonSerializer.Serialize(new {quoteId,acceptedOptionId=optionId,commercialRevision=2,shipmentMode=mode,
            cargo=new {weightKg=100,volumeCbm=4,packages=2,airChargeableWeightKg=4000000m/6000m,
                cargoLinesJson="""[{"packages":2,"lengthCm":200,"widthCm":100,"heightCm":100,"isStackable":false}]"""},costLines=Array.Empty<object>()});
        var original=snapshot.SnapshotJson;
        Assert.IsTrue(OperationsCostRevisionReference.TryBuildSavedSnapshot(operation,snapshot,review,2,[],[],saved,
            out var reconciled,out var reason,commerciallyAccepted:true),reason);
        Assert.AreEqual(original,snapshot.SnapshotJson);
        var accepted=new OperationsAcceptedQuoteSnapshot {CaseId=operation.Id,QuoteId=quoteId,AcceptedOptionId=optionId,CommercialRevision=2,SnapshotJson=reconciled!};
        Assert.IsFalse(OperationsQuoteComparison.Compare(operation,accepted).Differences.Any());
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    public void LegacyFullLoadMeasurementsAreNotCommercialWithoutChargeBasis(string mode)
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = JsonSerializer.Serialize(new {
            shipmentMode = mode, cargo = new { weightKg = 10000, volumeCbm = 40, packages = 100 },
            equipment = new[] { new { equipmentCode = "40HC", quantity = 1 } }
        }) };
        var operation = new OperationsCase { ModalityCode = mode,
            OpeningDataJson = """{"actualWeightKg":12000,"volumeCbm":45,"packageCount":150,"equipment":[{"equipmentType":"40HC","quantity":1}]}""" };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.IsFalse(result.Differences.Any());
        Assert.IsFalse(result.Rows.Any(x => x.Field is "weightValue" or "volumeValue" or "packageCount"));
        Assert.AreEqual("MATCH", result.Rows.Single(x => x.Field == "equipment").Status);

        operation.OpeningDataJson = operation.OpeningDataJson.Replace("\"quantity\":1", "\"quantity\":2");
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "equipment").Status);
        operation.OpeningDataJson = operation.OpeningDataJson.Replace("40HC", "40RF");
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "equipment").Status);
    }

    [TestMethod]
    [DataRow("FCL", "PerKg", "weightValue")]
    [DataRow("FTL", "PerCbm", "volumeValue")]
    [DataRow("FCL", "PerPackage", "packageCount")]
    public void FullLoadWithExplicitChargeBasisStillDetectsCommercialImpact(string mode, string basis, string field)
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = JsonSerializer.Serialize(new {
            shipmentMode = mode, cargo = new { weightKg = 10000, volumeCbm = 40, packages = 100 },
            costLines = new[] { new { chargeBasis = basis } }
        }) };
        var operation = new OperationsCase { ModalityCode = mode,
            OpeningDataJson = """{"actualWeightKg":12000,"volumeCbm":45,"packageCount":150}""" };
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == field).Status);
    }

    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void ConsolidatedEquipmentChangeIsNotCommercialButCargoChangesAre(string mode)
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = JsonSerializer.Serialize(new {
            shipmentMode = mode, cargo = new { weightKg = 100, volumeCbm = 5, packages = 4 },
            equipment = new[] { new { equipmentCode = "40HC", quantity = 1 } }
        }) };
        var operation = new OperationsCase { ModalityCode = mode,
            OpeningDataJson = """{"actualWeightKg":100,"volumeCbm":5,"packageCount":4,"equipment":[{"equipmentType":"40RF","quantity":2}]}""" };
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.IsFalse(result.Rows.Any(x => x.Field == "equipment"));
        Assert.IsFalse(result.Differences.Any());
        operation.OpeningDataJson = operation.OpeningDataJson.Replace("\"volumeCbm\":5", "\"volumeCbm\":7");
        Assert.AreEqual("CHANGED", OperationsQuoteComparison.Compare(operation, snapshot).Rows.Single(x => x.Field == "volumeValue").Status);
    }
}
