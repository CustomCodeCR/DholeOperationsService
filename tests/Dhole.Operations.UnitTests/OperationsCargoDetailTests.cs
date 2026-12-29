using Dhole.Operations.Domain.Services;
using static Dhole.Operations.Domain.Services.OperationsCargoDetail;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCargoDetailTests
{
    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void ManualCommercialMeasuresDoNotChangeThePhysicalTotals(string mode)
    {
        var source = Sum(Validate(new Detail(mode, 6000m, [NewLine()]), new HashSet<Guid>()), mode, 6000m);
        var automatic = new OperationsCargoOverrides().Apply(source, mode, 6000m);
        var manual = new OperationsCargoOverrides(ChargeableVolumeCbm: 8m, ChargeableWeightKg: 850m)
            .Apply(source, mode, 6000m);
        Assert.AreEqual(automatic.GrossKg, manual.GrossKg);
        Assert.AreEqual(automatic.VolumeCbm, manual.VolumeCbm);
        Assert.AreEqual(8m, manual.ChargeableVolumeCbm);
        Assert.AreEqual(850m, manual.ChargeableKg);
        Assert.AreEqual(automatic, new OperationsCargoOverrides().Apply(source, mode, 6000m));
    }

    [TestMethod]
    public void LineTotalsTakePrecedenceOverHistoricalPhysicalOverrides()
    {
        var line = NewLine() with { Volume = new(10m, "CBM", true), Gross = new(99m, "KG", true) };
        var raw = Sum(Validate(new Detail("AIR", 6000m, [line]), new HashSet<Guid>()), "AIR", 6000m);
        var totals = new OperationsCargoOverrides(PhysicalVolumeCbm: 8m, PhysicalWeightKg: 80m).Apply(raw, "AIR", 6000m);

        Assert.AreEqual(10m, totals.VolumeCbm);
        Assert.AreEqual(99m, totals.GrossKg);
        Assert.AreEqual(3L, totals.Packages);
        Assert.AreEqual(10_000_000m / 6000m, totals.ChargeableKg);
    }

    private static Line NewLine(Guid? equipment=null) => new(Guid.NewGuid(),equipment,null,null,"Carga",null,"BOX","Caja",
        3,new(350,"KG"),new(300,"KG"),null,new(120,100,150,"CM"),true);

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void EntrepisoWithoutDimensionsConfirmsAndRoundTrips(string mode)
    {
        var full = IsFull(mode);
        var equipment = Guid.NewGuid();
        var ids = full ? new HashSet<Guid>{equipment} : new HashSet<Guid>();
        var line = NewLine(full ? equipment : null) with { CommercialDescription = "ENTREPISO", PackageTypeId = Guid.NewGuid(),
            Quantity = 2, Gross = new(2368,"KG",true), Net = null, Volume = new(10.35m,"CBM",true), Size = null, Stackable = full ? null : true };
        var detail = new Detail(mode,6000,[line]);
        Assert.IsTrue(CanConfirm(detail,ids));
        var restored = Read(System.Text.Json.JsonSerializer.Serialize(detail))!;
        Assert.IsNull(restored.Lines[0].Size);
        Assert.AreEqual(10.35m,Validate(restored,ids)[0].VolumeCbm);
        foreach (var partial in new Dimensions[] { new(120,null,150,"CM"), new(120,100,150,null), new(null,null,null,"CM") })
        {
            var draft = detail with { Lines = [line with { Size = partial }] };
            Assert.IsTrue(CanConfirm(draft,ids));
            Assert.AreEqual(10.35m,Validate(draft,ids)[0].VolumeCbm);
            Assert.AreEqual(partial,Read(System.Text.Json.JsonSerializer.Serialize(draft))!.Lines[0].Size);
        }
        var complete = detail with { Lines = [line with { Size = new(120,100,150,"CM") }] };
        Assert.AreEqual(full ? 10.35m : 3.6m, Validate(complete, ids)[0].VolumeCbm);
        if (!full) Assert.AreEqual(10.35m,Validate(complete,ids,consolidated: true)[0].VolumeCbm);
        Assert.AreEqual(10.35m,complete.Lines[0].Volume!.Value);
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(detail with { Lines = [line with { Size = new(-1,null,null,null) }] },ids));
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(detail with { Lines = [line with { Size = new(null,null,null,"bad") }] },ids));
    }

    [TestMethod]
    [DataRow("FTL")]
    [DataRow("FCL")]
    public void DetailedCargoReplacesLegacyTotalsOncePerEquipment(string mode)
    {
        var caseId = Guid.NewGuid();
        var opening = OperationsCargoMeasurements.Parse("""
            {"equipmentUnits":[{"containerNumber":"ONE","packageCount":50,"weightValue":900,"weightUnit":"KG","cargoDescription":"Histórica"},
            {"containerNumber":"TWO","packageCount":4,"weightValue":20,"weightUnit":"LB","volumeValue":10,"volumeUnit":"CFT"}],
            "actualWeightKg":920,"estimatedWeightKg":456}
            """);
        var equipment = EquipmentFor(caseId, opening);
        var first = NewLine(equipment[0].Id) with { Quantity = 3, Gross = new(100,"LB",true), Net = null, Volume = new(20,"CFT",true), Stackable = null };
        var second = first with { Id = Guid.NewGuid(), Quantity = 2, Gross = new(5,"KG",true), Volume = new(1,"CBM",true) };
        var detail = new Detail(mode, 6000, [first, second]);
        var before = opening.ToJsonString();
        var facts = OperationalFacts(caseId, before, System.Text.Json.JsonSerializer.Serialize(detail));
        Assert.AreEqual(9L, facts["packageCount"]?.GetValue<long>());
        Assert.AreEqual(120m * 0.45359237m + 5m, facts["actualWeightKg"]?.GetValue<decimal>());
        Assert.AreEqual(30m * 0.028316846592m + 1m, facts["volumeCbm"]?.GetValue<decimal>());
        Assert.AreEqual(456m, OperationsCargoMeasurements.Positive(facts["estimatedWeightKg"]));
        Assert.AreEqual(before, opening.ToJsonString());
        Assert.IsTrue(ArchiveEquipmentCargo(caseId, opening, detail.Lines));
        Assert.IsFalse(ArchiveEquipmentCargo(caseId, opening, detail.Lines));
        var restored = EquipmentFor(caseId, opening);
        Assert.AreEqual(equipment[0].Id, restored[0].Id);
        Assert.AreEqual("Histórica", restored[0].Historical?["cargoDescription"]?.ToString());
        Assert.IsTrue(restored[0].CargoReconciled);
        var afterRemoval = OperationalFacts(caseId, opening.ToJsonString(), System.Text.Json.JsonSerializer.Serialize(detail with { Lines = [] }));
        Assert.AreEqual(4L, afterRemoval["packageCount"]?.GetValue<long>());
        Assert.IsNull(afterRemoval["actualWeightKg"]);
        Assert.IsNull(afterRemoval["volumeCbm"]);
    }

    [TestMethod]
    public void TransitReviewUsesRecordedOpeningFingerprintNotDerivedCargoTotals()
    {
        var operation = new Dhole.Operations.Domain.Models.OperationsCase {
            ModalityCode = "FCL",
            OpeningDataJson = """{"transportType":"MARITIME","equipment":[{"quantity":1,"equipmentType":"40HC"}],"equipmentUnits":[{"containerNumber":"ABC"}]}"""
        };
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var equipment = EquipmentFor(operation.Id, opening)[0].Id;
        var detail = new Detail("FCL",6000,[NewLine(equipment) with { Size=null, Stackable=null, Volume=new(12,"CBM",true) }]) with { ConfirmedAtUtc = DateTimeOffset.UtcNow };
        operation.CargoDetailJson = System.Text.Json.JsonSerializer.Serialize(detail);
        var review = new TransitOriginReview(OperationsTransitTrackingPolicy.OriginFingerprint(operation), DateTimeOffset.UtcNow, Guid.NewGuid(), null);
        Assert.IsTrue(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, operation));
        Assert.IsFalse(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, OperationalFacts(operation.Id, operation.OpeningDataJson, operation.CargoDetailJson)));
        operation.OpeningDataJson = operation.OpeningDataJson.Replace("ABC","DEF");
        Assert.IsFalse(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, operation));
    }

    [TestMethod]
    public void ReportedFclDraftUsesTotalsWithoutRequiringDimensions()
    {
        var equipment=Guid.NewGuid();
        var line=NewLine(equipment) with {Quantity=558,Gross=new(12503,"KG",true),Net=new(10589,"KG",true),
            Volume=new(35,"CBM",true),Size=null,Stackable=null};
        var totals=Sum(Validate(new Detail("FCL",6000,[line]),new HashSet<Guid>{equipment}),"FCL",6000);
        Assert.AreEqual(558L,totals.Packages);
        Assert.AreEqual(12503m,totals.GrossKg);
        Assert.AreEqual(10589m,totals.NetKg);
        Assert.AreEqual(35m,totals.VolumeCbm);
    }

    [TestMethod]
    public void PersistedEquipmentIdentitySurvivesReorderingAndConditionsRemainIndependent()
    {
        var caseId=Guid.NewGuid();
        var opening=System.Text.Json.Nodes.JsonNode.Parse("""{"equipment":[{"quantity":2,"equipmentType":"40HC"}],"equipmentUnits":[{"containerNumber":"ONE"},{"containerNumber":"TWO"}],"isImo":true}""")!.AsObject();
        var legacy=EquipmentFor(caseId,opening);
        var units=(System.Text.Json.Nodes.JsonArray)opening["equipmentUnits"]!;
        units[0]!["equipmentId"]=legacy[0].Id.ToString();
        units[1]!["equipmentId"]=legacy[1].Id.ToString();
        opening["equipmentUnits"]=new System.Text.Json.Nodes.JsonArray(units[1]!.DeepClone(),units[0]!.DeepClone());
        var reordered=EquipmentFor(caseId,opening);
        Assert.AreEqual(legacy[1].Id,reordered[0].Id);
        Assert.AreEqual(legacy[0].Id,reordered[1].Id);
        SetEquipmentConditions(opening,[new(legacy[0].Id,null,"ONE",null,null,null,true,false),
            new(legacy[1].Id,null,"TWO",null,null,null,false,true)]);
        Assert.IsTrue(opening["isImo"]!.GetValue<bool>());
        Assert.IsTrue(opening["overweight"]!.GetValue<bool>());
        Assert.IsTrue(opening["isImoHistorical"]!.GetValue<bool>());
    }

    [TestMethod]
    public void ConsolidatedDraftAcceptsManualVolumeWithoutMultiplication()
    {
        var line=NewLine() with {Size=null,Volume=new(12,"CBM",true)};
        Assert.AreEqual(12m,Validate(new Detail("LCL",6000,[line]),new HashSet<Guid>())[0].VolumeCbm);
    }

    [TestMethod]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void CalculatesDimensionsAndWeights(string mode)
    {
        var rows=Validate(new(mode,6000,[NewLine()]),new HashSet<Guid>());
        var sum=Sum(rows,mode,6000);
        Assert.AreEqual(5.4m,sum.VolumeCbm);
        Assert.AreEqual(1050m,sum.GrossKg);
        Assert.AreEqual(900m,sum.NetKg);
        Assert.AreEqual(3L,sum.Packages);
        Assert.AreEqual(3L,sum.Stackable);
        if(mode=="AIR") { Assert.AreEqual(900m,sum.VolumetricKg); Assert.AreEqual(1050m,sum.ChargeableKg); }
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    public void MovesStableLineWithoutDuplication(string mode)
    {
        var a=Guid.NewGuid(); var b=Guid.NewGuid(); var ids=new HashSet<Guid>{a,b};
        var line=NewLine(a) with { Size=null,Stackable=null,Volume=new(10,"CBM",true),Gross=new(100,"LB",true),Net=null };
        var moved=line with { EquipmentId=b };
        var rows=Validate(new(mode,6000,[moved]),ids);
        Assert.AreEqual(line.Id,rows[0].Line.Id);
        Assert.AreEqual(45.359237m,Sum(rows,mode,6000).GrossKg);
        Assert.AreEqual(10m,Sum(rows,mode,6000).VolumeCbm);
        Assert.AreEqual(0L,Sum(rows.Where(x=>x.Line.EquipmentId==a),mode,6000).Packages);
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(new(mode,6000,[line,moved]),ids));
    }

    [TestMethod]
    public void AirUsesVolumeWhenHigherAndPreservesUnknownNet()
    {
        var line=NewLine() with { Gross=new(100,"KG"),Net=null };
        var totals=Sum(Validate(new("AIR",6000,[line]),new HashSet<Guid>()),"AIR",6000);
        Assert.AreEqual(900m,totals.ChargeableKg);
        Assert.IsNull(totals.NetKg);
        Assert.ThrowsExactly<ArgumentException>(()=>Validate(new("AIR",6000,[line with { Net=new(200,"KG") }]),new HashSet<Guid>()));
    }
    [TestMethod]
    public void ConfirmationRequiresCompleteLinesAndAllEquipment()
    {
        var a=Guid.NewGuid(); var b=Guid.NewGuid(); var ids=new HashSet<Guid>{a,b};
        var line=NewLine(a) with { PackageTypeId=Guid.NewGuid(), Size=null,Stackable=null,Volume=new(10,"CBM",true) };
        Assert.IsFalse(CanConfirm(new("FCL",6000,[line]),ids));
        var second=line with { Id=Guid.NewGuid(),EquipmentId=b };
        Assert.IsTrue(CanConfirm(new("FCL",6000,[line,second]),ids));
        Assert.IsTrue(CanConfirm(new("FCL",6000,[line,second with { Net=null }]),ids));
        var air=NewLine() with { PackageTypeId=Guid.NewGuid() };
        Assert.IsTrue(CanConfirm(new("AIR",6000,[air]),new HashSet<Guid>()));
        Assert.IsFalse(CanConfirm(new("AIR",6000,[air with { Stackable=null }]),new HashSet<Guid>()));
    }
    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public void InitialDraftBindsStableLineIdentity(string mode)
    {
        var full = IsFull(mode);
        var caseId = Guid.NewGuid();
        var opening = System.Text.Json.Nodes.JsonNode.Parse(full ? """{"equipment":[{"quantity":2,"equipmentType":"40HC"}]}""" : "{}")!.AsObject();
        Guid[] draftIds = full ? [Guid.NewGuid(), Guid.NewGuid()] : [];
        var line = NewLine(full ? draftIds[1] : null);
        if (full) line = line with { Size=null,Stackable=null,Volume=new(3,"CBM") };
        var input = new InitialDetail(draftIds,new(mode,6000,[line]));
        var actual = BindInitial(input,caseId,mode,opening);
        Assert.AreEqual(line.Id,actual.Lines[0].Id);
        Assert.AreEqual(full ? EquipmentFor(caseId,opening)[1].Id : (Guid?)null,actual.Lines[0].EquipmentId);
        Assert.IsNull(actual.ConfirmedAtUtc);
        if (full) Assert.ThrowsExactly<ArgumentException>(()=>BindInitial(input with { EquipmentIds=[draftIds[0],draftIds[0]] },caseId,mode,opening));
        Assert.ThrowsExactly<ArgumentException>(()=>BindInitial(input with { Detail=input.Detail with { ConfirmedAtUtc=DateTimeOffset.UtcNow }},caseId,mode,opening));
    }
}
