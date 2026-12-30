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
    [DataRow(1350, 1350, true)]
    [DataRow(1100, 1120, true)]
    [DataRow(1350, 1350, false)]
    [DataRow(1100, 1120, false)]
    public void LclReviewUsesConfirmedVolumeAndClearsInheritedChargeableVolume(int physicalMilliCbm, int chargeableMilliCbm,
        bool quoteHasManualMetadata)
    {
        var physical = physicalMilliCbm / 1000m;
        var operation = new OperationsCase { ModalityCode = "LCL", OpeningDataJson = JsonSerializer.Serialize(new
        {
            actualWeightKg = 560m, volumeCbm = physical, cargoLengthCm = 100m,
            cargoMeasurementOverrides = new OperationsCargoOverrides(ChargeableVolumeCbm: 1.280m)
        }) };
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = """
            {"shipmentMode":"LCL","cargo":{"weightKg":560,"volumeCbm":1.280,"chargeableVolumeCbm":1.280,
            "kgPerCbm":500,"measurementOverrides":{"chargeableVolumeCbm":1.280}}}
            """ };
        if (!quoteHasManualMetadata)
            snapshot.SnapshotJson = snapshot.SnapshotJson.Replace("""
                ,"measurementOverrides":{"chargeableVolumeCbm":1.280}
                """, "").Replace("\"chargeableVolumeCbm\"", "\"chargeableQuantity\"");
        var result = OperationsQuoteComparison.Compare(operation, snapshot);
        var volume = result.Differences.Single(row => row.Field == "volumeValue").CargoVolumes;
        Assert.AreEqual(physical, volume!.PhysicalCbm);
        Assert.AreEqual(chargeableMilliCbm / 1000m, volume.ChargeableCbm);
        Assert.AreEqual(560m, volume.PhysicalWeightKg);
        Assert.AreEqual(0m, volume.ReservedExtraCbm);
        Assert.IsFalse(result.Differences.Any(row => row.Field == "cargoChargeableCbm"));
    }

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
        foreach (var field in new[] { "packageCount", "weightValue", "volumeValue" })
            Assert.AreEqual("INFORMATIONAL", result.Rows.Single(x => x.Field == field).Status);
        Assert.IsFalse(result.Differences.Any(x => x.Field is "packageCount" or "weightValue" or "volumeValue"));
        Assert.AreEqual("CHANGED",result.Rows.Single(x=>OperationsQuoteComparison.IsEquipmentOverweight(x.Field)).Status);
        Assert.AreEqual("MATCH",result.Rows.Single(x=>x.Field=="equipment").Status);
    }
    [TestMethod]
    public void OverweightChangesInBothDirectionsWithTheSameShipmentWeight()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var type = Guid.NewGuid();
        var operation = new OperationsCase { Id = Guid.NewGuid(), ModalityCode = "FCL",
            OpeningDataJson = JsonSerializer.Serialize(new {
                equipment = new[] { new { equipmentType = "40HC", equipmentCatalogId = type, quantity = 2 } },
                equipmentUnits = new[] {
                    new { equipmentId = first, containerNumber = "FIRST", overweight = true },
                    new { equipmentId = second, containerNumber = "SECOND", overweight = false }
                }
            }),
            CargoDetailJson = JsonSerializer.Serialize(new Detail("FCL", 6000, [
                Cargo(first) with { Gross = new(23000, "KG", true) },
                Cargo(second) with { Gross = new(20000, "KG", true) }
            ])) };
        var snapshot = new OperationsAcceptedQuoteSnapshot { SnapshotJson = JsonSerializer.Serialize(new {
            shipmentMode = "FCL",
            equipment = new[] { new { equipmentId = type, equipmentCode = "40HC", quantity = 2, unitWeightsKg = new[] { 20000, 23000 } } },
            cargo = new { weightKg = 43000, overweightThresholdKg = 21500, overweightUnits = 1,
                cargoLinesJson = JsonSerializer.Serialize(new[] {
                    new { operationsCargo = new { id = first, equipmentTypeId = type, type = "40HC", grossKg = 20000, overweight = false } },
                    new { operationsCargo = new { id = second, equipmentTypeId = type, type = "40HC", grossKg = 23000, overweight = true } }
                }) }
        }) };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        var rows = comparison.Differences.Where(row => OperationsQuoteComparison.IsEquipmentOverweight(row.Field)).ToArray();
        CollectionAssert.AreEquivalent(new[] { (first, "No", "Sí"), (second, "Sí", "No") },
            rows.Select(row => (Guid.Parse(row.Field[11..]), row.Quoted, row.Current)).ToArray());
        StringAssert.Contains(rows.Single(row => row.Field.EndsWith(first.ToString("D"))).Label, "FIRST · 40HC · 23000 kg");
        Assert.AreEqual(1, rows.Count(row => row.EquipmentWeightDraft is not null));
        var weights = comparison.Differences.Where(row => row.Field.StartsWith("equipment-unit:")).ToArray();
        Assert.HasCount(2, weights);
        Assert.AreEqual(20000m, weights.Single(row => row.EquipmentAfter?.Id == first).EquipmentBefore!.GrossKg);
        Assert.AreEqual(20000m, weights.Single(row => row.EquipmentAfter?.Id == second).EquipmentAfter!.GrossKg);
        Assert.IsFalse(OperationsQuoteComparison.PendingDraft(comparison, rows)
            .Any(row => OperationsQuoteComparison.IsEquipmentOverweight(row.Field)));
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
}
