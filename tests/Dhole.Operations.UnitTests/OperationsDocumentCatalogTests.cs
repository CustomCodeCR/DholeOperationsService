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
        Assert.HasCount(71, official);
        Assert.AreEqual(60, official.Count(e => e.Versioned));
        Assert.AreEqual(11, official.Count(e => !e.Versioned));
        Assert.AreEqual(11, official.Count(e => e.GeneratedBySystem));
        Assert.AreEqual(OperationsDocumentCatalog.Entries.Length, OperationsDocumentCatalog.Entries.Select(e => e.Code).Distinct().Count());
        Assert.AreEqual("Booking (Interno)", OperationsDocumentCatalog.Find("BOOKING")!.Label);
        Assert.AreEqual("Sea Waybill/Original BL(Naviera)", OperationsDocumentCatalog.Find("SEA_WAYBILL")!.Label);
        Assert.AreEqual("Original MAWB (Aerolinea)", OperationsDocumentCatalog.Find("EXTERNAL_ORIGINAL_MAWB")!.Label);
        Assert.IsTrue(OperationsDocumentCatalog.Find("GENERATED_PRE_ALERT")!.Legacy);
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("COMMERCIAL_INVOICE"));
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("IMAGES"));
        Assert.AreEqual("Información contacto Shipper", OperationsDocumentCatalog.Find("SHIPPER_CONTACT_INFORMATION")!.Label);
        Assert.IsTrue(OperationsDocumentCatalog.IsVersioned("SHIPPER_CONTACT_INFORMATION"));
        Assert.IsTrue(OperationsDocumentPolicy.SupportsMime("application/octet-stream"));
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("PACKING_LIST"));
        Assert.IsTrue(OperationsDocumentCatalog.IsVersioned("BOOKING"));
        Assert.IsFalse(OperationsDocumentCatalog.IsVersioned("UNKNOWN"));
        CollectionAssert.AreEquivalent(new[]
        {
            "COMMERCIAL_INVOICE", "PACKING_LIST", "PURCHASE_ORDER", "CUSTOMS_DECLARATION", "CUSTOMS_RELEASE",
            "DOCUMENTARY_RELEASE", "PA_EXTRA_COST_AUTHORIZATION", "OTHER", "IMAGES",
            "DRAFT_CERTIFICATE_OF_ORIGIN", "DRAFT_REEXPORT_CERTIFICATE"
        }, official.Where(e => !e.Versioned).Select(e => e.Code).ToArray());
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
        Assert.AreEqual(rejected.Id, fallback!.Id);
        document.CurrentVersionId = fallback.Id;
        Assert.AreEqual(rejected.Id, OperationsDocumentCatalog.CurrentVersion(document)!.Id);
        first.RemovedAtUtc = DateTimeOffset.UtcNow;
        rejected.RemovedAtUtc = DateTimeOffset.UtcNow;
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
        Assert.IsTrue(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? false);
        child.Status = "REMOVED";
        Assert.IsFalse(OperationsDocumentCatalog.ChecklistFact("DOC_2027_SEA_RELEASE", [master, child]) ?? true);
        Assert.IsNull(OperationsDocumentCatalog.ChecklistFact("DOC_2027_COORDINATION", [master, child]));
    }

    [TestMethod]
    public void VersionLifecycleKeepsStableIdentityAndNeverReusesRemovedNumbers()
    {
        var doc = new OperationsDocument { DocumentTypeCode = "CERTIFICATE_OF_ORIGIN" };
        var id = doc.Id;
        var actor = Guid.NewGuid();
        OperationsDocumentVersion Add() {
            var version = new OperationsDocumentVersion { DocumentId = doc.Id, StorageFileId = Guid.NewGuid(),
                VersionNumber = OperationsDocumentCatalog.NextVersionNumber(doc) };
            doc.Versions.Add(version);
            doc.CurrentVersionId = version.Id;
            doc.Status = "PENDING_REVIEW";
            return version;
        }
        var v1 = Add(); var v2 = Add(); var v3 = Add();
        Assert.AreEqual(1, v1.VersionNumber);
        Assert.AreEqual(2, v2.VersionNumber);
        Assert.AreEqual(3, v3.VersionNumber);
        OperationsDocumentCatalog.RemoveVersion(doc, v3, actor, DateTimeOffset.UtcNow);
        Assert.AreEqual(v2.Id, OperationsDocumentCatalog.CurrentVersion(doc)!.Id);
        var v4 = Add();
        Assert.AreEqual(4, v4.VersionNumber);
        OperationsDocumentCatalog.RemoveVersion(doc, v1, actor, DateTimeOffset.UtcNow);
        Assert.AreEqual(v4.Id, OperationsDocumentCatalog.CurrentVersion(doc)!.Id);
        CollectionAssert.AreEqual(new[] { 2, 4 }, doc.Versions.Where(v => v.RemovedAtUtc is null).Select(v => v.VersionNumber).ToArray());
        OperationsDocumentCatalog.RemoveVersion(doc, v4, actor, DateTimeOffset.UtcNow);
        OperationsDocumentCatalog.RemoveVersion(doc, v2, actor, DateTimeOffset.UtcNow);
        Assert.AreEqual("REMOVED", doc.Status);
        Assert.IsNull(OperationsDocumentCatalog.CurrentVersion(doc));
        Assert.AreEqual(5, Add().VersionNumber);
        Assert.AreEqual(id, doc.Id);
        Assert.AreEqual(actor, v3.RemovedBy);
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
