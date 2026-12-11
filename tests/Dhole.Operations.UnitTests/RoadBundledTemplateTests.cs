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

    private static XDocument ReadDocument(byte[] data)
    {
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        using var stream = archive.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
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
            "Destino de prueba", "", "", "Costa Rica", "Guatemala", "Conductor de prueba", "", "", "", "",
            "", "", "Transportista de prueba", "", "Bodega final");
        var party = new RoadPartyPrintData("Parte de prueba", "Dirección sintética", "FISCAL-TEST-001");
        var print = new RoadCargoPrintData(cargo, "FACT-TEST", party, party, party);
        var cpDoc = RoadDocxDraftBinder.CartaPorteDraft(cp, transport, print);
        var mfDoc = RoadDocxDraftBinder.ManifestDraft(mf, transport,
            new RoadManifest(cargo.Gcf, RoadManifestLevel.Cargo, "CR", new[] { cargo }),
            new Dictionary<Guid, RoadCargoPrintData> { [cargo.CaseId] = print });
        var renderDir = Environment.GetEnvironmentVariable("DHOLE_ROAD_RENDER_QA_DIR");
        if (!string.IsNullOrWhiteSpace(renderDir))
        {
            Directory.CreateDirectory(renderDir);
            File.WriteAllBytes(Path.Combine(renderDir, "carta-porte-template.docx"), cp);
            File.WriteAllBytes(Path.Combine(renderDir, "manifiesto-template.docx"), mf);
            File.WriteAllBytes(Path.Combine(renderDir, "carta-porte-filled.docx"), cpDoc);
            File.WriteAllBytes(Path.Combine(renderDir, "manifiesto-filled.docx"), mfDoc);
        }
        foreach (var (template, file) in new[] { (cp, cpDoc), (mf, mfDoc) })
        {
            RoadPreviewPdfConverter.ValidatePackage(file);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var source = ReadDocument(template);
            var filled = ReadDocument(file);
            var text = string.Join(" ", filled.Descendants(w + "t").Select(t => t.Value));
            AssertTemplateFormatting(source, filled, w);
            StringAssert.Contains(text, "BORRADOR");
            StringAssert.Contains(text, "Carga sintética");
            StringAssert.Contains(text, "18.500");
            StringAssert.Contains(text, "Conductor de prueba");
            StringAssert.Contains(text, "Parte de prueba");
            StringAssert.Contains(text, "FISCAL-TEST-001");
            StringAssert.Contains(text, "Costa Rica");
            StringAssert.Contains(text, "Origen de prueba");
            StringAssert.Contains(text, "Destino de prueba");
            if (ReferenceEquals(template, cp)) StringAssert.Contains(text, "Guatemala");
            else StringAssert.Contains(text, "Bodega final");
            Assert.IsFalse(filled.Descendants(w + "p").Any(p =>
                string.Concat(p.Descendants(w + "t").Select(t => t.Value)).Trim() == "ORIGINAL"));
            if (ReferenceEquals(template, cp))
                StringAssert.Contains(text, "ORIGINAL"); // legal text is not a copy label
        }
    }
    private static void AssertTemplateFormatting(XDocument source, XDocument filled, XNamespace w)
    {
        // One cargo preserves the original structure, including every page,
        // table, row, cell, paragraph and existing run formatting property.
        foreach (var tag in new[] { "sectPr", "tblPr", "tblGrid", "trPr", "tcPr", "pPr" })
        {
            var expected = source.Descendants(w + tag).ToArray();
            var actual = filled.Descendants(w + tag).ToArray();
            Assert.HasCount(expected.Length, actual, tag);
            for (var i = 0; i < expected.Length; i++)
                Assert.IsTrue(XNode.DeepEquals(expected[i], actual[i]), $"{tag}[{i}] changed");
        }
        // Additional runs may be necessary in empty cells, but no original
        // run style, tab, or break may be altered or removed.
        // Only the generated manifest draft label may use a smaller font.
        // Compare all other run properties, and verify that the label's
        // remaining properties are unchanged.
        var isManifest = source.Descendants(w + "t").Any(n => n.Value.Contains("MANIFIESTO DE CARGA", StringComparison.Ordinal));
        bool IsCopyLabel(XElement r, string value) => isManifest &&
            r.Elements(w + "t").Any(n => n.Value == value) &&
            string.Concat(r.Parent!.Elements(w + "r").SelectMany(x => x.Elements(w + "t")).Select(x => x.Value)).Trim() == value;
        var originalRuns = source.Descendants(w + "r").Where(r => r.Element(w + "rPr") is not null && !IsCopyLabel(r, "ORIGINAL")).ToArray();
        var newRuns = filled.Descendants(w + "r").Where(r => r.Element(w + "rPr") is not null && !IsCopyLabel(r, "BORRADOR")).ToArray();
        if (isManifest)
        {
            var oldLabel = source.Descendants(w + "r").Single(r => IsCopyLabel(r, "ORIGINAL"));
            var newLabel = filled.Descendants(w + "r").Single(r => IsCopyLabel(r, "BORRADOR"));
            var oldStyle = new XElement(oldLabel.Element(w + "rPr")!);
            var newStyle = new XElement(newLabel.Element(w + "rPr")!);
            Assert.AreEqual("40", (string?)newStyle.Element(w + "sz")?.Attribute(w + "val"));
            foreach (var name in new[] { "sz", "szCs" })
            {
                oldStyle.Elements(w + name).Remove();
                newStyle.Elements(w + name).Remove();
            }
            Assert.IsTrue(XNode.DeepEquals(oldStyle, newStyle), "Manifest draft label color or weight changed");
        }
        var position = 0;
        foreach (var original in originalRuns)
        {
            while (position < newRuns.Length && !XNode.DeepEquals(original.Element(w + "rPr"), newRuns[position].Element(w + "rPr")))
                position++;
            Assert.IsLessThan(newRuns.Length, position, "An original font/emphasis/spacing run was changed or removed");
            position++;
        }
        Assert.AreEqual(source.Descendants(w + "tab").Count(), filled.Descendants(w + "tab").Count());
        var originalStatic = source.Descendants(w + "p")
            .Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value)))
            .Where(v => !string.IsNullOrWhiteSpace(v) && v.Trim() != "ORIGINAL").ToArray();
        var filledStatic = filled.Descendants(w + "p").Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value))).ToArray();
        foreach (var label in originalStatic)
            Assert.IsTrue(filledStatic.Any(x => x.Contains(label, StringComparison.Ordinal)), $"Static label changed: {label}");
    }
}
