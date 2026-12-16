using System.IO.Compression;
using System.Xml.Linq;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.MaritimeDocuments;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class HouseBillDocxDraftBinderTests
{
    private static byte[] Template() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,
        "Templates", "Maritime", "house-bill-draft.docx"));

    private static HouseBillCargoLine Cargo(string container, int packages, decimal kg, decimal cbm) =>
        new(container, "TEST-SEAL", null, "40NOR", packages, "CTNS", "SYNTHETIC PARTS", kg, cbm);

    private static HouseBillDraft Draft(params HouseBillCargoLine[] cargo) => new(
        "BOOKING-TEST", "GCF-2026-0145", "TEST-REFERENCE",
        new("SYNTHETIC SHIPPER", "100 TEST STREET", null, null, null),
        new("SYNTHETIC CONSIGNEE", "200 TEST STREET", "TEST-TAX", null, null),
        new("SYNTHETIC NOTIFY", "300 TEST STREET", null, null, null),
        HouseBillDraftRules.ForwardingAgent, HouseBillDraftRules.DeliveryAgent, "NINGBO, CHINA", "CY (Container Yard)", "SD (Store Door)",
        "TEST VESSEL", "001", "NINGBO, CHINA", "CALDERA, COSTA RICA", "SAN JOSE",
        "NINGBO, CHINA", "CY-SD", "Prepaid", "USD", 1000m, new DateOnly(2026, 12, 15), cargo);

    [TestMethod]
    public void OriginalLayoutSupportsMultipleContainersAndGcfWhileRemainingDraft()
    {
        var draft = Draft(Cargo("TEST0000001", 66, 16471m, 62m),
            Cargo("TEST0000002", 89, 16763m, 57.408m) with { PackageType = "PALLETS" }, Cargo("TEST0000003", 10, 1000m, 10m));
        var rendered = HouseBillDocxDraftBinder.Render(Template(), draft, "IDTRA1234");
        RoadPreviewPdfConverter.ValidatePackage(rendered);
        using var zip = new ZipArchive(new MemoryStream(rendered), ZipArchiveMode.Read);
        using var stream = zip.GetEntry("word/document.xml")!.Open();
        var xml = XDocument.Load(stream);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = xml.Root!.Element(w + "body")!;
        Assert.AreEqual(2, body.Elements(w + "p").Count());
        var printed = string.Join(" ", xml.Descendants(w + "t").Select(t => t.Value));
        StringAssert.Contains(printed, "TEST0000001");
        StringAssert.Contains(printed, "16.471,00 KGS");
        StringAssert.Contains(printed, "1.000,00");
        StringAssert.Contains(printed, "TEST0000002");
        StringAssert.Contains(printed, "66 CTNS");
        StringAssert.Contains(printed, "89 PALLETS");
        StringAssert.Contains(printed, "TEST0000003");
        StringAssert.Contains(printed, "57,408 CBM");
        StringAssert.Contains(printed, "165 (ALL)");
        StringAssert.Contains(printed, "DRAFT - NOT VALID FOR RELEASE");
        StringAssert.Contains(printed, "NOT ISSUED");
        StringAssert.Contains(printed, "GCF-2026-0145");
        StringAssert.Contains(printed, "ADUANERA CASTRO FALLAS");
        StringAssert.Contains(printed, "OFICINA REGIONAL ADUANERA CASTRO FALLAS");
        StringAssert.Contains(printed, "CY (Container Yard)");
        StringAssert.Contains(printed, "SD (Store Door)");
        StringAssert.Contains(printed, "CY-SD");
        StringAssert.Contains(printed, "1x40NOR");
        StringAssert.Contains(printed, "34.234,00 KGS");
        StringAssert.Contains(printed, "129,408 CBM");
        Assert.IsFalse(printed.Contains("[[", StringComparison.Ordinal));
    }

    [TestMethod]
    public void IncotermsDeterminePaymentAndLocation()
    {
        foreach (var code in new[] { "EXW", "FCA", "FAS", "FOB" })
            Assert.AreEqual(("Collect", "DEST"), HouseBillDraftRules.Payment(code, "ORIGIN", "DEST"));
        foreach (var code in new[] { "CFR", "CIF", "CPT", "CIP", "DPU", "DAP", "DDP" })
            Assert.AreEqual(("Prepaid", "ORIGIN"), HouseBillDraftRules.Payment(code, "ORIGIN", "DEST"));
        Assert.AreEqual(("Collect", "DEST"), HouseBillDraftRules.Payment("FOB - Free on Board", "ORIGIN", "DEST"));
        Assert.AreEqual(((string?)null, (string?)null), HouseBillDraftRules.Payment(null, "ORIGIN", "DEST"));
    }

    [TestMethod]
    public void OversizedContentDoesNotGetSilentlyTruncated()
    {
        var draft = Draft(Cargo("TEST0000001", 1, 1m, 1m)) with
        {
            PlaceOfReceipt = new string('X', 200)
        };
        var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
            HouseBillDocxDraftBinder.Render(Template(), draft, "IDTRA1234"));
        Assert.AreEqual("HBL_LAYOUT_FIELD_TOO_LONG", error.Message);
    }

    [TestMethod]
    public void DocumentInputsCannotOverrideOperationalSourceValues()
    {
        var source = Draft() with { ForwardingAgent = "AUTHORITATIVE AGENT", FreightPayment = "Collect" };
        var inputs = new HouseBillDocumentInputs("UNCONFIRMED", "TEST DELIVERY", null, null, null, "Prepaid");
        var merged = inputs.Apply(source);
        Assert.AreEqual("AUTHORITATIVE AGENT", merged.ForwardingAgent);
        Assert.AreEqual("Collect", merged.FreightPayment);
        Assert.AreEqual(source.Shipper, merged.Shipper);
        Assert.AreEqual(source.BillNumber, merged.BillNumber);
    }
    [TestMethod]
    public void OptionalChargesPrintSeparatelyWithoutChangingCargoOrIncludingUncheckedCharges()
    {
        var draft = Draft(Cargo("TEST0000001", 66, 16471m, 62m)) with
        {
            OriginCharges = new("USD", 280m), LandFreight = new("USD", 600m),
            PanamaCostaRica = true
        };
        var inputs = new HouseBillDocumentInputs(null, null, null, null, null, null,
            IncludeExw: true, IncludeThc: true, ThcAmount: 75m, ThcCurrency: "USD");
        Assert.IsTrue(inputs.IsValid());
        Assert.IsFalse((inputs with { ThcAmount = -1m }).IsValid());
        Assert.IsFalse((inputs with { ThcCurrency = null }).IsValid());
        string Print(HouseBillDraft data)
        {
            using var zip = new ZipArchive(new MemoryStream(HouseBillDocxDraftBinder.Render(Template(), data, "IDTRA1234")), ZipArchiveMode.Read);
            using var stream = zip.GetEntry("word/document.xml")!.Open();
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            return string.Join(" ", XDocument.Load(stream).Descendants(w + "t").Select(t => t.Value));
        }
        var printed = Print(inputs.Normalize().ApplyCharges(draft));
        StringAssert.Contains(printed, "CARGOS EXW USD 280,00");
        StringAssert.Contains(printed, "CARGOS THC/D USD 75,00");
        StringAssert.Contains(printed, "FLETE INTERNACIONAL TERRESTRE");
        StringAssert.Contains(printed, "PTY - CRC USD 600,00");
        StringAssert.Contains(printed, "16.471,00 KGS");
        var uncheckedText = Print((inputs with { IncludeExw = false, IncludeThc = false }).Normalize().ApplyCharges(draft));
        Assert.IsFalse(uncheckedText.Contains("CARGOS EXW", StringComparison.Ordinal));
        Assert.IsFalse(uncheckedText.Contains("CARGOS THC/D", StringComparison.Ordinal));
        StringAssert.Contains(uncheckedText, "FLETE INTERNACIONAL TERRESTRE");
    }

}
