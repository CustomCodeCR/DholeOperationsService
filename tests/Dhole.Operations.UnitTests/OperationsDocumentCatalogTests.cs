using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDocumentCatalogTests
{
    [TestMethod]
    public void OfficialCatalogHasAllRowsAndPreservesExistingCodes()
    {
        var official = OperationsDocumentCatalog.Entries.Where(e => !e.Legacy).ToArray();
        Assert.HasCount(69, official);
        Assert.AreEqual(59, official.Count(e => e.Versioned));
        Assert.AreEqual(10, official.Count(e => !e.Versioned));
        Assert.AreEqual(11, official.Count(e => e.GeneratedBySystem));
        Assert.AreEqual(OperationsDocumentCatalog.Entries.Length, OperationsDocumentCatalog.Entries.Select(e => e.Code).Distinct().Count());
        Assert.AreEqual("Booking (Interno)", OperationsDocumentCatalog.Find("BOOKING")!.Label);
        Assert.AreEqual("Sea Waybill/Original BL(Naviera)", OperationsDocumentCatalog.Find("SEA_WAYBILL")!.Label);
        Assert.AreEqual("Original MAWB (Aerolinea)", OperationsDocumentCatalog.Find("EXTERNAL_ORIGINAL_MAWB")!.Label);
        Assert.IsTrue(OperationsDocumentCatalog.Find("GENERATED_PRE_ALERT")!.Legacy);
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("COMMERCIAL_INVOICE"));
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("PACKING_LIST"));
        Assert.IsTrue(OperationsDocumentCatalog.IsVersioned("BOOKING"));
    }

    [TestMethod]
    public void DefinitiveTransportNumbersNeverInheritFromDrafts()
    {
        Assert.AreEqual("mblNumber", OperationsDocumentCatalog.NumberField("SEA_WAYBILL"));
        Assert.AreEqual("hblNumber", OperationsDocumentCatalog.NumberField("TELEX_RELEASE"));
        Assert.AreEqual("mawb", OperationsDocumentCatalog.NumberField("EXTERNAL_ORIGINAL_MAWB"));
        Assert.AreEqual("hawb", OperationsDocumentCatalog.NumberField("EXTERNAL_ORIGINAL_HAWB"));
        Assert.IsNull(OperationsDocumentCatalog.NumberField("RECEIVED_DRAFT_MBL"));
        Assert.IsNull(OperationsDocumentCatalog.NumberField("ORIGINAL_BL"));
    }

    [TestMethod]
    public void RemovedCurrentVersionReturnsOnlyLatestValidHistoricalVersion()
    {
        var first = new OperationsDocumentVersion { VersionNumber = 1, ReviewStatus = "APPROVED" };
        var rejected = new OperationsDocumentVersion { VersionNumber = 2, ReviewStatus = "REJECTED" };
        var annulled = new OperationsDocumentVersion { VersionNumber = 3, ReviewStatus = "ANNULLED" };
        var current = new OperationsDocumentVersion { VersionNumber = 4, ReviewStatus = "PENDING" };
        var document = new OperationsDocument { CurrentVersionId = current.Id, Versions = [first, rejected, annulled, current] };
        Assert.AreEqual(current.Id, OperationsDocumentCatalog.CurrentVersion(document)!.Id);
        current.RemovedAtUtc = DateTimeOffset.UtcNow;
        var fallback = OperationsDocumentCatalog.LatestValidVersion(document);
        Assert.AreEqual(first.Id, fallback!.Id);
        document.CurrentVersionId = fallback.Id;
        Assert.AreEqual(first.Id, OperationsDocumentCatalog.CurrentVersion(document)!.Id);
        first.RemovedAtUtc = DateTimeOffset.UtcNow;
        Assert.IsNull(OperationsDocumentCatalog.LatestValidVersion(document));
    }

    [TestMethod]
    public void ExternalDefinitiveChecklistWorksAcrossDepartmentsAndRejectsDrafts()
    {
        OperationsDocument Doc(string code, string department, string status = "PENDING_REVIEW") => new() {
            DocumentTypeCode = code, DocumentDepartmentCode = department, Status = status, AccessClass = OperationsDocumentPolicy.Operational
        };
        var master = Doc("SEA_WAYBILL", "COORDINACION_ORIGEN");
        var child = Doc("TELEX_RELEASE", "DOCUMENTACION");
        var draft = Doc("ORIGINAL_BL", "TRANSITO");
        Assert.IsTrue(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? false);
        Assert.IsFalse(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, draft]) ?? true);
        child.Status = "APPROVED";
        Assert.IsTrue(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? false);
        child.Status = "REJECTED";
        Assert.IsFalse(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? true);
        child.Status = "REMOVED";
        Assert.IsFalse(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? true);
        Assert.IsNull(OperationsDocumentCatalog.ChecklistFact("DOC_2027_COORDINATION", [master, child]));
    }

    [TestMethod]
    public void OriginalOfficeAndImageMimeTypesAreAllowedButActiveFormatsAreNot()
    {
        foreach (var mime in new [] { "application/msword", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", "application/vnd.ms-excel",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/pdf", "image/tiff", "image/bmp", "image/heic", "image/heif", "image/webp" })
            Assert.IsTrue(OperationsDocumentPolicy.SupportsMime(mime), mime);
        foreach (var mime in new[] { "text/html", "image/svg+xml", "application/x-msdownload", "application/vnd.ms-word.document.macroEnabled.12" })
            Assert.IsFalse(OperationsDocumentPolicy.SupportsMime(mime), mime);
    }
}
