using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDocumentCargoTests
{
    private static readonly Guid Company = Guid.NewGuid(), Schedule = Guid.NewGuid(), Package = Guid.NewGuid();
    private static OperationsCase Cargo(string country, string mode = "AIR", int quantity = 2)
    {
        var c = new OperationsCase { CompanyId = Company, Idtra = "IDTRA-" + country, ModalityCode = mode, DestinationCountryCode = country,
            OpeningDataJson = JsonSerializer.Serialize(new { consolidationId = Schedule }) };
        var row = new OperationsCargoDetail.Line(Guid.NewGuid(), null, "1234567890123", "CABYS", "Carga comercial",
            Package, "BOX", "Caja", quantity, new(1.25m, "LB"), new(1m, "LB"), null, new(100, 50, 20, "CM"), true);
        c.CargoDetailJson = JsonSerializer.Serialize(new OperationsCargoDetail.Detail(mode, 6000m, [row], DateTimeOffset.UtcNow, Guid.NewGuid()));
        return c;
    }
    [TestMethod]
    public void MasterUsesUniqueShipmentsAndExactDecimalTotals()
    {
        var a = Cargo("CR"); var b = Cargo("HN", quantity: 3);
        var p = OperationsDocumentCargo.Build("MANIFEST_MASTER", Schedule, null, [b, a]);
        Assert.AreEqual(5L, p.Totals.Packages);
        Assert.AreEqual(5 * 1.25m * 0.45359237m, p.Totals.GrossKg);
        Assert.AreEqual(.5m, p.Totals.VolumeCbm);
        Assert.AreEqual(p.Shipments.Sum(s => s.Totals.ChargeableKg), p.Totals.ChargeableKg);
        Assert.HasCount(2, p.ByCountry);
        Assert.HasCount(1, p.ByPackage);
        Assert.HasCount(1, p.ByCommodity);
        Assert.ThrowsExactly<ArgumentException>(() => OperationsDocumentCargo.Build("MANIFEST_MASTER", Schedule, null, [a,a]));
        Assert.ThrowsExactly<ArgumentException>(() => OperationsDocumentCargo.Build("MANIFEST_COUNTRY", Schedule, "CR", [a,b]));
        Assert.AreEqual(OperationsDocumentCargo.Fingerprint(p), OperationsDocumentCargo.Fingerprint(OperationsDocumentCargo.Build("MANIFEST_MASTER", Schedule, null, [a,b])));
    }

    [TestMethod]
    public void LegacyDoesNotInventLinesOrActualFromEstimate()
    {
        var c = Cargo("CR");
        c.CargoDetailJson = null;
        c.OpeningDataJson = """{"packageCount":4,"estimatedWeightKg":100,"volumeCbm":1.2}""";
        var p = OperationsDocumentCargo.Build("PACKING_LIST", null, null, [c]);
        Assert.AreEqual(4L, p.Totals.Packages);
        Assert.IsNull(p.Totals.GrossKg);
        Assert.IsNull(p.Totals.ChargeableKg);
        Assert.IsEmpty(p.Shipments[0].Lines);
        Assert.AreEqual(100m, p.Shipments[0].EstimatedGrossKg);
        Assert.IsNotEmpty(p.Blockers);
    }

    [TestMethod]
    public void SnapshotRoundTripRemainsImmutableAndDetectsChangedCargo()
    {
        var c = Cargo("CR"); var p = OperationsDocumentCargo.Build("HAWB", Schedule, null, [c]);
        var actor = Guid.NewGuid();
        var envelope = OperationsDocumentCargo.Capture(p, actor, DateTimeOffset.UtcNow, 1);
        var bytes = JsonSerializer.Serialize(envelope, OperationsDocumentCargo.Json);
        var hash = OperationsDocumentCargo.Hash(bytes);
        var stored = JsonSerializer.Deserialize<OperationsDocumentCargo.Envelope>(bytes, OperationsDocumentCargo.Json)!;
        Assert.AreEqual(OperationsDocumentCargo.Fingerprint(p), OperationsDocumentCargo.Fingerprint(stored.Cargo));
        Assert.AreEqual(actor, stored.UserId); Assert.AreEqual(1, stored.Version); Assert.IsNull(stored.TemplateVersion);
        c.CargoDetailJson = JsonSerializer.Serialize(OperationsCargoDetail.Read(c.CargoDetailJson)! with
            { Lines = [OperationsCargoDetail.Read(c.CargoDetailJson)!.Lines[0] with { CommercialDescription = "Nueva descripción" }] });
        var changed = OperationsDocumentCargo.Build("HAWB", Schedule, null, [c]);
        Assert.AreNotEqual(OperationsDocumentCargo.Fingerprint(p), OperationsDocumentCargo.Fingerprint(changed));
        Assert.AreEqual(hash, OperationsDocumentCargo.Hash(bytes));
        Assert.AreEqual("Carga comercial", stored.Cargo.Shipments[0].Lines[0].Line.CommercialDescription);
        Assert.AreEqual(2, OperationsDocumentCargo.Capture(changed, actor, DateTimeOffset.UtcNow, 2).Version);
    }

    [TestMethod]
    public void IssuanceRequiresTemplateSpecificRequiredFields()
    {
        var p = OperationsDocumentCargo.Build("HAWB", Schedule, null, [Cargo("CR")]);
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsDocumentCargo.CaptureForIssuance(p, Guid.NewGuid(), DateTimeOffset.UtcNow, 1,
            "v1", new string('A',64), _ => ["AWB_NUMBER_REQUIRED"]));
        var issued = OperationsDocumentCargo.CaptureForIssuance(p, Guid.NewGuid(), DateTimeOffset.UtcNow, 1,
            "v1", new string('A',64), _ => []);
        Assert.AreEqual("v1", issued.TemplateVersion);
    }

    [TestMethod]
    public void EquipmentIdentifiersAndSealsSurviveGrouping()
    {
        var c = Cargo("CR", "FCL");
        c.OpeningDataJson = """{"equipment":[{"quantity":2,"equipmentType":"40HC"}],"equipmentUnits":[{"containerNumber":"A","sealNumber":"M1"},{"containerNumber":"B","sealNumber":"M2"}]}""";
        var opening = OperationsCargoMeasurements.Parse(c.OpeningDataJson);
        var ids = OperationsCargoDetail.EquipmentFor(c.Id, opening);
        var row = OperationsCargoDetail.Read(c.CargoDetailJson)!.Lines[0] with { Size = null, Stackable = null, Volume = new(2m,"CBM"), EquipmentId = ids[1].Id };
        c.CargoDetailJson = JsonSerializer.Serialize(new OperationsCargoDetail.Detail("FCL", 6000, [row], DateTimeOffset.UtcNow, Guid.NewGuid()));
        var p = OperationsDocumentCargo.Build("BL", null, null, [c]);
        Assert.AreEqual("M2", p.Shipments[0].Equipment[1].Seal);
        Assert.AreEqual("40HC", p.Shipments[0].Equipment[1].Type);
        Assert.AreEqual(ids[1].Id.ToString("D"), p.ByEquipment.Single().Key);
        Assert.AreEqual(4m, p.ByEquipment.Single().Totals.VolumeCbm);
        Assert.IsNull(p.Totals.VolumeCbm);
    }
}
