using System.IO.Compression;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadPreviewPdfSafetyTests
{
    private static byte[] Package(params (string Name, string Xml)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(entry.Name).Open());
                writer.Write(entry.Xml);
            }
        }
        return stream.ToArray();
    }

    [TestMethod]
    public void RejectsExternalRelationships()
    {
        var bytes = Package(("word/_rels/document.xml.rels",
            "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship TargetMode='External' Target='https://example.invalid/'/></Relationships>"));
        Assert.ThrowsExactly<InvalidDataException>(() => RoadPreviewPdfConverter.ValidatePackage(bytes));
    }

    [TestMethod]
    public void RejectsDynamicFieldsAndEmbeddedObjects()
    {
        var fields = Package(("word/document.xml", "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:instrText>INCLUDETEXT</w:instrText></w:document>"));
        Assert.ThrowsExactly<InvalidDataException>(() => RoadPreviewPdfConverter.ValidatePackage(fields));
        var embedded = Package(("word/embeddings/oleObject1.bin", "placeholder"));
        Assert.ThrowsExactly<InvalidDataException>(() => RoadPreviewPdfConverter.ValidatePackage(embedded));
    }

    [TestMethod]
    public void AllowsPlainTextXmlPackageForSafetyCheck()
    {
        var bytes = Package(("word/document.xml", "<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body><w:p><w:r><w:t>BORRADOR</w:t></w:r></w:p></w:body></w:document>"));
        RoadPreviewPdfConverter.ValidatePackage(bytes);
    }
}
