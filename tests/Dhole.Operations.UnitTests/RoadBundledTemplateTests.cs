using System.IO.Compression;
using System.Xml.Linq;
using Dhole.Operations.Application.TerrestrialDocuments;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadBundledTemplateTests
{
    private static byte[] Template(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Templates", "Road", name));

    private static string DocumentText(byte[] data)
    {
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        using var stream = archive.GetEntry("word/document.xml")!.Open();
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        return string.Join(" ", XDocument.Load(stream).Descendants(w + "t").Select(t => t.Value));
    }

    [TestMethod]
    public void BundledTemplatesArePinnedSafeAndRenderSyntheticDrafts()
    {
        var cp = Template("carta-porte.docx");
        var mf = Template("manifiesto.docx");
        RoadDocumentTemplateIdentity.Verify(cp, true);
        RoadDocumentTemplateIdentity.Verify(mf, false);
        RoadPreviewPdfConverter.ValidatePackage(cp);
        RoadPreviewPdfConverter.ValidatePackage(mf);
        var cargo = new RoadCargo(Guid.NewGuid(), "GCF-TEST-001", "CR", RoadDocumentIssuer.Own,
            null, RoadFreightPayment.Prepaid, "USD", 50m, 12m,
            new(false, false, false), new[] { new RoadCargoLine(2, "Carga sintética", 18.5m) });
        var transport = new RoadTransportPrintData("01/01/2026", "01/01/2026", "Origen de prueba",
            "Destino de prueba", "", "", "CR", "CR", "Conductor de prueba", "", "", "", "",
            "", "", "Transportista de prueba", "");
        var party = new RoadPartyPrintData("Parte de prueba", "Dirección sintética", "FISCAL-TEST-001");
        var print = new RoadCargoPrintData(cargo, "FACT-TEST", party, party, party);
        var cpDoc = RoadDocxDraftBinder.CartaPorteDraft(cp, transport, print);
        var mfDoc = RoadDocxDraftBinder.ManifestDraft(mf, transport,
            new RoadManifest(cargo.Gcf, RoadManifestLevel.Cargo, "CR", new[] { cargo }),
            new Dictionary<Guid, RoadCargoPrintData> { [cargo.CaseId] = print });
        foreach (var file in new[] { cpDoc, mfDoc })
        {
            RoadPreviewPdfConverter.ValidatePackage(file);
            var text = DocumentText(file);
            StringAssert.Contains(text, "BORRADOR");
            StringAssert.Contains(text, "Carga sintética");
            StringAssert.Contains(text, "18.500");
            StringAssert.Contains(text, "Conductor de prueba");
            StringAssert.Contains(text, "Parte de prueba");
            StringAssert.Contains(text, "FISCAL-TEST-001");
            Assert.IsFalse(text.Split(' ').Contains("ORIGINAL"));
        }
    }
}
