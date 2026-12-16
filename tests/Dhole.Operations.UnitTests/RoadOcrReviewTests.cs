using Dhole.Operations.Application.TerrestrialDocuments;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadOcrReviewTests
{
    [TestMethod]
    public void OnlyExplicitGrossKgCargoRowsAreProposed()
    {
        var text = "Bultos|Descripción|Peso bruto (kg)\n---|---|---\n47|Bobinas|546.000\n251|Repuestos|3010\n298|TOTAL|3556\n10|Ambiguo|1,234\nFactura: 123";
        var rows = RoadOcrReview.Rows(text);
        Assert.HasCount(2, rows);
        Assert.AreEqual(298, rows.Sum(r => r.Packages));
        Assert.AreEqual(3556m, rows.Sum(r => r.GrossWeightKg));
        Assert.IsEmpty(RoadOcrReview.Rows("Bultos|Descripción|Peso neto (kg)\n5|A|10"));
    }

    [TestMethod]
    public void LoadingOrderFieldsKeepEvidenceAndConflicts()
    {
        var fields = RoadOcrReview.AdditionalFields("Orden de carga\nPlaca cabezal: ABC123\nPlaca cabezal: XYZ999\nLugar de carga: Tibás\n");
        Assert.HasCount(2, fields.Where(f => f.Key == "tractorPlate"));
        Assert.AreEqual(4, fields.Single(f => f.Key == "loadingPlace").Line);
        Assert.IsFalse(RoadOcrReview.ValidFields(new() { ["internationalFreight"] = "999" }));
        Assert.IsTrue(RoadOcrReview.ValidFields(new() { ["invoiceNumber"] = "INV-123" }));
    }
}
