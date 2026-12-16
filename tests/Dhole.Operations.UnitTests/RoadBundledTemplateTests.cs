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
            null, RoadFreightPayment.Prepaid, "USD", 50.25m, 12m,
            new(false, false, false), new[] { new RoadCargoLine(2, "Carga sintética", 18.567m), new RoadCargoLine(3, "Segunda línea", 5m) });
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
            StringAssert.Contains(text, "Segunda línea");
            AssertUniformFont(filled, w);
            AssertPackageFontFormatting(file, w);
            foreach (var oldNumber in new[] { "18.567", "18.500", "5.000", "23.500", "50.00", "12.00", "62.00" })
                Assert.IsFalse(filled.Descendants(w + "t").Any(n => n.Value.Trim() == oldNumber), oldNumber);
            if (ReferenceEquals(template, cp))
            {
                foreach (var value in new[] { "2", "3", "18,57", "5", "23,57" })
                    AssertField(filled, w, value, "center", "24", false);
                foreach (var value in new[] { "Carga sintética", "Segunda línea" })
                    AssertField(filled, w, value, "left", "24", false);
                foreach (var value in new[] { "SEGURO", "50,25", "12", "62,25" })
                    AssertField(filled, w, value, "center", "24", true);
            }
            else
            {
                foreach (var value in new[] { "23,57", "5", "GCF-TEST-001" })
                    AssertField(filled, w, value, "center", "20", false);
                AssertField(filled, w, "23,57 KGS", "center", "20", true);
                AssertField(filled, w, "5 PIEZAS", "center", "20", true);
            }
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
    private static void AssertPackageFontFormatting(byte[] data, XNamespace w)
    {
        using var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        foreach (var entry in archive.Entries.Where(e =>
            e.FullName == "word/document.xml" || e.FullName == "word/styles.xml" ||
            e.FullName == "word/numbering.xml" ||
            e.FullName.StartsWith("word/theme/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal)))
        {
            using var stream = entry.Open();
            var xml = XDocument.Load(stream);
            foreach (var properties in xml.Descendants(w + "rPr"))
            {
                var fonts = properties.Element(w + "rFonts");
                Assert.IsNotNull(fonts, entry.FullName);
                foreach (var script in new[] { "ascii", "hAnsi", "eastAsia", "cs" })
                    Assert.AreEqual("Calibri", (string?)fonts.Attribute(w + script), entry.FullName);
                Assert.IsFalse(fonts.Attributes().Any(x => x.Name.LocalName.EndsWith("Theme", StringComparison.OrdinalIgnoreCase)));
            }
            foreach (var paragraph in xml.Descendants(w + "p"))
                Assert.IsNotNull(paragraph.Element(w + "pPr")?.Element(w + "rPr")?.Element(w + "rFonts"), entry.FullName);
            foreach (var face in xml.Descendants().Where(e => e.Name.Namespace == a && e.Attribute("typeface") is not null))
                Assert.AreEqual("Calibri", (string?)face.Attribute("typeface"), entry.FullName);
        }
    }

    private static void AssertUniformFont(XDocument document, XNamespace w)
    {
        foreach (var run in document.Descendants(w + "r")
            .Where(r => r.Elements(w + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value))))
        {
            var font = run.Element(w + "rPr")?.Element(w + "rFonts");
            Assert.IsNotNull(font);
            foreach (var script in new[] { "ascii", "hAnsi", "eastAsia", "cs" })
                Assert.AreEqual("Calibri", (string?)font.Attribute(w + script));
            Assert.IsFalse(font.Attributes().Any(a => a.Name.LocalName.EndsWith("Theme", StringComparison.OrdinalIgnoreCase)));
        }
    }

    private static void AssertField(XDocument document, XNamespace w, string value, string alignment, string size, bool bold)
    {
        var paragraph = document.Descendants(w + "p").First(p =>
            string.Concat(p.Descendants(w + "t").Select(t => t.Value)).Trim() == value);
        Assert.AreEqual(alignment, (string?)paragraph.Element(w + "pPr")?.Element(w + "jc")?.Attribute(w + "val"), value);
        foreach (var run in paragraph.Elements(w + "r").Where(r => r.Elements(w + "t").Any(t => !string.IsNullOrWhiteSpace(t.Value))))
        {
            var properties = run.Element(w + "rPr")!;
            Assert.AreEqual(size, (string?)properties.Element(w + "sz")?.Attribute(w + "val"), value);
            Assert.AreEqual(bold ? "1" : "0", (string?)properties.Element(w + "b")?.Attribute(w + "val"), value);
        }
    }

    private static XElement ComparableProperties(XElement element, XNamespace w)
    {
        var copy = new XElement(element);
        var permitted = element.Name == w + "pPr"
            ? new[] { "jc", "ind" }
            : new[] { "rFonts", "sz", "szCs", "b", "bCs" };
        foreach (var property in permitted) copy.Elements(w + property).Remove();
        return copy;
    }

    private static void AssertTemplateFormatting(XDocument source, XDocument filled, XNamespace w)
    {
        // One cargo preserves the original structure, including every page,
        // table, row, cell, paragraph and existing run formatting property.
        foreach (var tag in new[] { "sectPr", "tblPr", "tblGrid", "trPr", "tcPr" })
        {
            var expected = source.Descendants(w + tag).ToArray();
            var actual = filled.Descendants(w + tag).ToArray();
            Assert.HasCount(expected.Length, actual, tag);
            for (var i = 0; i < expected.Length; i++)
                Assert.IsTrue(XNode.DeepEquals(expected[i], actual[i]), $"{tag}[{i}] changed");
        }
        // Text slots may now gain explicit alignment and indentation properties.
        // Original page, row, table and cell geometry must remain unchanged.
        // Run properties unrelated to the uniform typography stay intact.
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
            foreach (var name in new[] { "sz", "szCs", "rFonts" })
            {
                oldStyle.Elements(w + name).Remove();
                newStyle.Elements(w + name).Remove();
            }
            Assert.IsTrue(XNode.DeepEquals(oldStyle, newStyle), "Manifest draft label color or weight changed");
        }
        var position = 0;
        foreach (var original in originalRuns)
        {
            while (position < newRuns.Length && !XNode.DeepEquals(ComparableProperties(original.Element(w + "rPr")!, w), ComparableProperties(newRuns[position].Element(w + "rPr")!, w)))
                position++;
            Assert.IsLessThan(newRuns.Length, position, "An original font/emphasis/spacing run was changed or removed");
            position++;
        }
        Assert.IsLessThanOrEqualTo(source.Descendants(w + "tab").Count(), filled.Descendants(w + "tab").Count(), "No extra tab offsets may be added");
        var originalStatic = source.Descendants(w + "p")
            .Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value)))
            .Where(v => !string.IsNullOrWhiteSpace(v) && v.Trim() != "ORIGINAL").ToArray();
        var filledStatic = filled.Descendants(w + "p").Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value))).ToArray();
        foreach (var label in originalStatic)
            Assert.IsTrue(filledStatic.Any(x => x.Contains(label, StringComparison.Ordinal)), $"Static label changed: {label}");
    }
}
