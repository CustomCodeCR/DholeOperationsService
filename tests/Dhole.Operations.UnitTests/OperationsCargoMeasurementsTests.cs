using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCargoMeasurementsTests
{
    [TestMethod]
    public void PhysicalVolumeChangeRecalculatesChargeableVolume()
    {
        var previous = new OperationsCargoOverrides(PhysicalVolumeCbm: 1.280m, ChargeableVolumeCbm: 1.280m);
        var changed = (previous with { PhysicalVolumeCbm = 1.350m }).RecalculateOnPhysicalChange(previous, false);
        var cargo = OperationsCargoDetail.Sum([], "LCL", 6000m) with
        {
            VolumeCbm = 1.280m, ChargeableVolumeCbm = 1.480m, GrossKg = 600m
        };
        Assert.IsNull(changed.ChargeableVolumeCbm);
        Assert.AreEqual(1.550m, changed.Apply(cargo, "LCL", 6000m).ChargeableVolumeCbm);
        var explicitlyChanged = previous with { PhysicalVolumeCbm = 1.350m, ChargeableVolumeCbm = 2m };
        Assert.AreEqual(explicitlyChanged, explicitlyChanged.RecalculateOnPhysicalChange(previous, true));
    }

    [TestMethod]
    public void OptionalOpeningDimensionUnitDoesNotAssumeCentimetres()
    {
        var data = OperationsCargoMeasurements.Parse("""{"lengthValue":"120","lengthUnit":"","lengthCm":120,"widthValue":"","heightValue":null,"volumeValue":"10.35","volumeUnit":"CBM"}""");
        OperationsCargoMeasurements.NormalizeOpening(data);
        Assert.AreEqual("120", data["lengthValue"]!.GetValue<string>());
        Assert.IsNull(data["lengthUnit"]);
        Assert.IsNull(data["lengthCm"]);
        Assert.IsNull(data["widthValue"]);
        Assert.IsNull(data["heightValue"]);
        Assert.AreEqual(10.35m,data["volumeCbm"]!.GetValue<decimal>());
        data["lengthValue"] = -1;
        Assert.ThrowsExactly<ArgumentException>(()=>OperationsCargoMeasurements.NormalizeOpening(data));
    }

    [TestMethod]
    public void CorrectsOnlyExplicitInvoiceReferenceAndKeepsUnrelatedReferences()
    {
        var data = OperationsCargoMeasurements.Parse("""{"invoiceReference":"001-A","invoiceReferences":["001-A","002","HIST"]}""");
        Assert.IsFalse(OperationsCargoMeasurements.CorrectInvoiceReference(data, "missing", "003"));
        Assert.IsTrue(OperationsCargoMeasurements.CorrectInvoiceReference(data, "002", "003"));
        Assert.AreEqual("001-A", data["invoiceReference"]!.GetValue<string>());
        Assert.AreEqual("""["001-A","003","HIST"]""", data["invoiceReferences"]!.ToJsonString());
        Assert.IsTrue(OperationsCargoMeasurements.CorrectInvoiceReference(data, "001-A", "003"));
        Assert.AreEqual("003", data["invoiceReference"]!.GetValue<string>());
        Assert.AreEqual("""["003","HIST"]""", data["invoiceReferences"]!.ToJsonString());
    }

    [TestMethod]
    public void NormalizesOriginalMeasurementsWithoutReplacingThem()
    {
        var data = OperationsCargoMeasurements.Parse("""{"estimatedWeightValue":"100","estimatedWeightUnit":"LB","volumeValue":"35.315","volumeUnit":"CFT","lengthValue":"40","lengthUnit":"IN","widthValue":1,"widthUnit":"M","heightValue":50,"heightUnit":"IN"}""");
        OperationsCargoMeasurements.NormalizeOpening(data);
        Assert.AreEqual("100", data["estimatedWeightValue"]!.GetValue<string>());
        Assert.AreEqual(45.359237m, data["estimatedWeightKg"]!.GetValue<decimal>());
        Assert.AreEqual(101.6m, data["lengthCm"]!.GetValue<decimal>());
        Assert.AreEqual(100m, data["widthCm"]!.GetValue<decimal>());
        Assert.AreEqual(127m, data["heightCm"]!.GetValue<decimal>());
        Assert.AreEqual(35.315m * 0.028316846592m, data["volumeCbm"]!.GetValue<decimal>());
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("\"0\"")]
    public void ExistingOpeningAllowsUnknownVolumeWithoutChangingOriginWeight(string zero)
    {
        var previous = OperationsCargoMeasurements.Parse("""{"weightValue":15000,"weightUnit":"KG","quotedWeightKg":15000,"actualWeightKg":15100}""");
        var incoming = OperationsCargoMeasurements.Parse("{\"estimatedWeightValue\":\"15000\",\"estimatedWeightUnit\":\"KG\",\"volumeValue\":" + zero + ",\"volumeUnit\":\"CBM\",\"volumeCbm\":null}");
        OperationsCargoMeasurements.PreserveOriginFields(incoming, previous);
        OperationsCargoMeasurements.NormalizeOpening(incoming, allowUnspecifiedVolume: true);
        Assert.IsNull(incoming["volumeValue"]);
        Assert.IsNull(incoming["volumeCbm"]);
        Assert.AreEqual(15000m, incoming["estimatedWeightKg"]!.GetValue<decimal>());
        Assert.AreEqual(15100, incoming["actualWeightKg"]!.GetValue<int>());
        Assert.AreEqual(15000, incoming["weightValue"]!.GetValue<int>());
    }

    [TestMethod]
    public void PricingOpeningRoundTripAllowsDescriptionAndUnknownVolume()
    {
        var previous = OperationsCargoMeasurements.Parse("""{"source":"PRICING","cargoDescription":"","packageCount":0,"volumeValue":0,"volumeUnit":"CBM","quotedWeightKg":18000,"isImo":null,"overweight":null,"stackable":null,"warehouseId":"","carrierId":"e66b006a-478a-4fa9-9056-aa955ee50f67","actualWeightKg":18100,"hblNumber":"H1"}""");
        var incoming = OperationsCargoMeasurements.Parse(OperationsOriginDetails.ReadForClient(previous.ToJsonString()));
        incoming["cargoDescription"] = "qwertyuiop";
        incoming["estimatedWeightValue"] = 18000;
        incoming["estimatedWeightUnit"] = "KG";
        incoming["volumeValue"] = null;
        incoming["volumeCbm"] = null;
        OperationsCargoMeasurements.PreserveOriginFields(incoming, previous);
        OperationsCargoMeasurements.NormalizeOpening(incoming, allowUnspecifiedVolume: true);
        Assert.AreEqual("qwertyuiop", incoming["cargoDescription"]!.ToString());
        Assert.IsNull(incoming["volumeValue"]);
        Assert.IsNull(incoming["volumeCbm"]);
        Assert.AreEqual(18000m, incoming["estimatedWeightKg"]!.GetValue<decimal>());
        Assert.AreEqual("18100", incoming["actualWeightKg"]!.ToString());
        Assert.AreEqual("H1", incoming["hblNumber"]!.ToString());
        Assert.IsFalse(incoming.ContainsKey("originDetails"));
    }

    [TestMethod]
    public void RejectsModifiedReadOnlyProjectionAndPreservesLegacyOriginData()
    {
        var previous = OperationsCargoMeasurements.Parse("""{"cargoDescription":"quoted","originDetails":{"cargoDescription":"operational","hblNumber":"H1","equipment":[{"containerNumber":"ABC"}]}}""");
        var echoed = OperationsCargoMeasurements.Parse(OperationsOriginDetails.ReadForClient(previous.ToJsonString()));
        var changed = OperationsCargoMeasurements.Parse(echoed.ToJsonString());
        changed["originDetails"]!["hblNumber"] = "ALTERED";
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.PreserveOriginFields(changed, previous));
        echoed["cargoDescription"] = "updated";
        OperationsCargoMeasurements.PreserveOriginFields(echoed, previous);
        Assert.AreEqual("updated", echoed["cargoDescription"]!.ToString());
        Assert.AreEqual("H1", echoed["hblNumber"]!.ToString());
        Assert.AreEqual("ABC", echoed["equipmentUnits"]![0]!["containerNumber"]!.ToString());
        Assert.IsFalse(echoed.ContainsKey("originDetails"));
    }

    [TestMethod]
    public void CreationAndInvalidProvidedMeasurementsRemainStrict()
    {
        var zero = OperationsCargoMeasurements.Parse("""{"volumeValue":0,"volumeUnit":"CBM"}""");
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.NormalizeOpening(zero));
        foreach (var json in new[] { """{"volumeValue":-1,"volumeUnit":"CBM"}""", """{"volumeValue":"invalid","volumeUnit":"CBM"}""", """{"volumeValue":1,"volumeUnit":"invalid"}""", """{"estimatedWeightValue":0,"estimatedWeightUnit":"KG"}""" })
        {
            var data = OperationsCargoMeasurements.Parse(json);
            Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.NormalizeOpening(data, allowUnspecifiedVolume: true));
        }
    }

    [TestMethod]
    public void ConfirmedOriginWeightDoesNotReplaceEstimate()
    {
        var data = OperationsCargoMeasurements.Parse("""{"quotedWeightKg":1000,"weightValue":1000,"weightUnit":"KG"}""");
        OperationsCargoMeasurements.ConfirmWeight(data, 1150, "KG");
        Assert.AreEqual(1000m, data["estimatedWeightKg"]!.GetValue<decimal>());
        Assert.AreEqual(1150m, data["actualWeightKg"]!.GetValue<decimal>());
        Assert.AreEqual(1000m, data["quotedWeightKg"]!.GetValue<decimal>());
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.RejectOriginOnCreate(data));
    }

    [TestMethod]
    public void ManualOpeningAcceptsCommercialReferenceButNotOriginMeasurements()
    {
        var data = OperationsCargoMeasurements.Parse("""{"clientPoReference":" PO-123 ","observations":"Instrucciones"}""");
        OperationsCargoMeasurements.RejectOriginOnCreate(data);
        Assert.AreEqual("PO-123", data["clientPoReference"]!.GetValue<string>());
        Assert.AreEqual("Instrucciones", data["observations"]!.GetValue<string>());
        data["clientPoReference"] = new string('X', 251);
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.RejectOriginOnCreate(data));
    }

    [TestMethod]
    public void AperturasCannotReplaceOrEraseConfirmedWeight()
    {
        var old = OperationsCargoMeasurements.Parse("""{"estimatedWeightValue":1000,"actualWeightValue":1150,"actualWeightUnit":"KG","actualWeightKg":1150}""");
        var edit = OperationsCargoMeasurements.Parse("""{"estimatedWeightValue":900}""");
        OperationsCargoMeasurements.PreserveOriginFields(edit, old);
        Assert.AreEqual(1150m, edit["actualWeightKg"]!.GetValue<decimal>());
        var malicious = OperationsCargoMeasurements.Parse("""{"actualWeightValue":10}""");
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.PreserveOriginFields(malicious, old));
    }
    [TestMethod]
    public void OpeningEditsRetainOriginPlanning()
    {
        var old = OperationsCargoMeasurements.Parse("""{"etm":"2026-11-26","eta":"2026-12-02","consolidationReference":"REF-1"}""");
        var edit = OperationsCargoMeasurements.Parse("""{"etm":"2027-01-01","consolidationReference":"REPLACEMENT"}""");
        OperationsCargoMeasurements.PreserveOriginFields(edit, old);
        Assert.AreEqual("2026-11-26", edit["etm"]!.GetValue<string>());
        Assert.AreEqual("2026-12-02", edit["eta"]!.GetValue<string>());
        Assert.AreEqual("REPLACEMENT", edit["consolidationReference"]!.GetValue<string>());
        var olderClient = OperationsCargoMeasurements.Parse("{}");
        OperationsCargoMeasurements.PreserveOriginFields(olderClient, old);
        Assert.AreEqual("REF-1", olderClient["consolidationReference"]!.GetValue<string>());
    }

    [TestMethod]
    public void LegacyOpeningClientPreservesConsolidationIdentity()
    {
        var old = OperationsCargoMeasurements.Parse("""{"consolidationId":"11111111-1111-4111-8111-111111111111","consolidationNumber":60,"consolidationReference":"CNCA-032"}""");
        var edit = OperationsCargoMeasurements.Parse("{}");
        OperationsCargoMeasurements.PreserveOriginFields(edit, old);
        Assert.AreEqual("11111111-1111-4111-8111-111111111111", edit["consolidationId"]!.GetValue<string>());
        Assert.AreEqual(60, edit["consolidationNumber"]!.GetValue<int>());
        Assert.AreEqual("CNCA-032", edit["consolidationReference"]!.GetValue<string>());
        var cleared = OperationsCargoMeasurements.Parse("""{"consolidationId":null,"consolidationNumber":null,"consolidationReference":""}""");
        OperationsCargoMeasurements.PreserveOriginFields(cleared, old);
        Assert.IsNull(cleared["consolidationId"]);
        Assert.AreEqual("", cleared["consolidationReference"]!.GetValue<string>());
    }

    [TestMethod]
    public void OriginReferencesAreOptionalValidatedAndPreserved()
    {
        var data = OperationsCargoMeasurements.Parse("{}");
        OperationsCargoMeasurements.SetOriginReferences(data, " PO-1 ", "INV-2");
        Assert.AreEqual("PO-1", data["clientPoReference"]!.GetValue<string>());
        Assert.AreEqual("INV-2", data["invoiceReference"]!.GetValue<string>());
        OperationsCargoMeasurements.SetOriginReferences(data, null, null);
        Assert.AreEqual("PO-1", data["clientPoReference"]!.GetValue<string>());
        var edit = OperationsCargoMeasurements.Parse("""{"clientPoReference":"replacement","invoiceReference":""}""");
        OperationsCargoMeasurements.PreserveOriginFields(edit, data);
        Assert.AreEqual("PO-1", edit["clientPoReference"]!.GetValue<string>());
        Assert.AreEqual("INV-2", edit["invoiceReference"]!.GetValue<string>());
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.RejectOriginOnCreate(data));
        Assert.ThrowsExactly<ArgumentException>(() => OperationsCargoMeasurements.SetOriginReferences(data, "new", new string('X', 251)));
        Assert.AreEqual("PO-1", data["clientPoReference"]!.GetValue<string>());
        OperationsCargoMeasurements.SetOriginReferences(data, "", "");
        Assert.AreEqual("", data["clientPoReference"]!.GetValue<string>());
        Assert.AreEqual("", data["invoiceReference"]!.GetValue<string>());
    }
    [TestMethod]
    public void ProgressiveOpeningPreservesUnrelatedLegacyMeasurement()
    {
        var data=OperationsCargoMeasurements.Parse("""{"volumeValue":5,"cargoDescription":"Carga"}""");
        OperationsCargoMeasurements.NormalizeOpening(data,true,new HashSet<string>{"cargoDescription"});
        Assert.AreEqual("5",data["volumeValue"]!.ToString());
        Assert.ThrowsExactly<ArgumentException>(()=>OperationsCargoMeasurements.NormalizeOpening(data,true,new HashSet<string>{"volumeValue"}));
    }
    [TestMethod]
    public void InvoiceReferencesPreserveManualNumbersAndLeadingZerosWithoutDuplicates()
    {
        var data = OperationsCargoMeasurements.Parse("{\"invoiceReference\":\"MANUAL-1\"}");
        OperationsCargoMeasurements.AddInvoiceReference(data, " 000123-A ");
        OperationsCargoMeasurements.AddInvoiceReference(data, "000123-A");
        OperationsCargoMeasurements.AddInvoiceReference(data, "000124-B");
        Assert.AreEqual("MANUAL-1", data["invoiceReference"]!.ToString());
        CollectionAssert.AreEqual(new[] { "MANUAL-1", "000123-A", "000124-B" },
            data["invoiceReferences"]!.AsArray().Select(n => n!.ToString()).ToArray());
    }
}
