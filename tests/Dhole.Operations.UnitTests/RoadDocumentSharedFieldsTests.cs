using Dhole.Operations.Application.TerrestrialDocuments;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadDocumentSharedFieldsTests
{
    [TestMethod]
    public void InheritsCanonicalFieldsWithoutTreatingVehiclePlateAsTractorPlate()
    {
        var json = """
            {"invoiceReference":"INV-45","pickupAddress":"Bodega A","destinationAddress":"Bodega B",
            "shippers":["a54aa76f-43d1-4c42-b0c9-12ef0d6f1655"],"roadCarrierReference":"Transportista A",
            "actualLoadingDate":"2026-12-10","equipmentUnits":[{"sealNumber":"S1","vehiclePlate":"ABC123"},{"sealNumber":"S2"}]}
            """;
        var fields = RoadDocumentSharedFields.Read(json, "CR", "HN");
        Assert.AreEqual("INV-45", fields["invoiceNumber"].Value);
        Assert.IsFalse(fields.ContainsKey("loadingPlace"));
        Assert.IsFalse(fields.ContainsKey("unloadingPlace"));
        Assert.IsFalse(fields.ContainsKey("finalDeliveryPlace"));
        Assert.AreEqual("Costa Rica", fields["cargoOrigin"].Value);
        Assert.AreEqual("Honduras", fields["destination"].Value);
        Assert.AreEqual("Equipo 1: S1 · Equipo 2: S2", fields["sealNumber"].Value);
        Assert.IsTrue(fields.ContainsKey("shipperTaxId"));
        Assert.AreEqual("", fields["tractorPlate"].Value);
        Assert.IsTrue(fields.ContainsKey("shipperAddress"));
        Assert.AreEqual("", fields["shipperAddress"].Value);
        Assert.AreEqual("", fields["driver"].Value);
    }

    [TestMethod]
    public void ExistingOriginFieldsRemainOwnedEvenWhenPendingAndLegacyIsRespected()
    {
        var fields = RoadDocumentSharedFields.Read("""{"invoiceReference":"OLD","originDetails":{"invoiceReference":"NEW"},"estimatedLoadingDate":"2026-12-10"}""", null, null);
        Assert.AreEqual("OLD", fields["invoiceNumber"].Value);
        Assert.AreEqual("", fields["loadingDate"].Value);
        Assert.IsTrue(fields.ContainsKey("shipper"));
        Assert.IsFalse(fields.ContainsKey("loadingPlace"));
    }
    [TestMethod]
    public void CountryNamesAndManualPlacesAreDistinct()
    {
        Assert.AreEqual("Guatemala", RoadCountryNames.Display("gt"));
        Assert.AreEqual("Panamá", RoadCountryNames.Display("PA"));
        Assert.AreEqual("Costa Rica", RoadCountryNames.Display("Costa Rica"));
        Assert.AreEqual("", RoadCountryNames.Display("ZZ"));
        Assert.IsTrue(RoadOcrReview.ValidFields(new()
        {
            ["loadingPlace"] = "Bodega de carga",
            ["unloadingPlace"] = "Terminal de descarga",
            ["finalDeliveryPlace"] = "Bodega final"
        }));
    }
}
