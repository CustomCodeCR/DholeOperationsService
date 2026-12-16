using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsDocumentPolicyTests
{
    [TestMethod]
    public void TransversalReadRequiresVerifiedOwnerSameCaseAndOperationalType()
    {
        var id = Guid.NewGuid();
        var stage = Guid.NewGuid();
        Assert.IsTrue(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", "HBL", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, Guid.NewGuid(), stage, id, "OPERATIONAL", "HBL", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, Guid.NewGuid(), "OPERATIONAL", "HBL", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, null, id, "OPERATIONAL", "HBL", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, null, "HBL", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", "INVOICE", "COORDINACION_ORIGEN"));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", "HBL", "FINANZAS"));
        foreach (var department in new[] { "DOCUMENTACION", "DESTINO_NI", "DESTINO_HN", "DESTINO_SV", "DESTINO_GT" })
            Assert.IsTrue(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", "HBL", department));
        Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", "HBL", "DESTINO_XX"));
    }

    [TestMethod]
    public void ExpandedTypesRemainExplicitAndOwnerBound()
    {
        var id = Guid.NewGuid();
        var stage = Guid.NewGuid();
        foreach (var type in new[] { "COMMERCIAL_INVOICE", "PACKING_LIST", "CUSTOMS_DECLARATION", "OTHER", "SHIPPING_INSTRUCTIONS", "ROAD_WAYBILL", "CARTA_PORTE", "BORDER_TRANSIT_DOCUMENT" })
        {
            Assert.AreEqual(type, OperationsDocumentPolicy.NormalizeType(type));
            Assert.IsTrue(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", type, "DOCUMENTACION"));
            Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, Guid.NewGuid(), "OPERATIONAL", type, "DOCUMENTACION"));
            Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "PRIVATE", type, "DOCUMENTACION"));
        }
        Assert.IsNull(OperationsDocumentPolicy.NormalizeType("UNRECOGNIZED"));
        Assert.AreEqual("DRAFT_HBL", OperationsDocumentPolicy.NormalizeType("draft_hbl"));
        Assert.IsNull(OperationsDocumentPolicy.NormalizeType("DRAFT_MBL"));
    }

    [TestMethod]
    public void DocumentaryClassificationIsIndependentOfStageAndMimeIsAllowlisted()
    {
        foreach (var area in OperationsDocumentPolicy.DocumentDepartments)
            Assert.AreEqual(area, OperationsDocumentPolicy.NormalizeDepartment(area.ToLowerInvariant()));
        Assert.IsNull(OperationsDocumentPolicy.NormalizeDepartment("FINANZAS"));
        Assert.IsNull(OperationsDocumentPolicy.NormalizeDepartment("UNKNOWN"));
        Assert.IsTrue(OperationsDocumentPolicy.SupportsMime("image/png"));
        Assert.IsTrue(OperationsDocumentPolicy.SupportsMime("image/jpeg"));
        Assert.IsFalse(OperationsDocumentPolicy.SupportsMime("image/svg+xml"));
        Assert.AreEqual("GENERATED_PRE_ALERT", OperationsDocumentPolicy.NormalizeType("generated_pre_alert"));
    }

    [TestMethod]
    public void DocumentationTypesRemainExplicitAndOwnerBound()
    {
        var id = Guid.NewGuid();
        var stage = Guid.NewGuid();
        foreach (var type in new[] { "VGM", "SEA_WAYBILL", "TELEX_RELEASE", "ORIGINAL_BL", "AIR_BOOKING_CONFIRMATION", "AIR_SHIPPING_INSTRUCTIONS", "ROAD_BOL", "CUSTOMS_TRANSIT_DOCUMENT", "BORDER_CROSSING_DOCUMENT", "CONSOLIDATION_DOCUMENT", "PURCHASE_ORDER", "SPECIAL_CERTIFICATE", "TRACEABILITY_LETTER", "DELAY_LETTER", "RECEIVED_DRAFT_HBL", "RECEIVED_DRAFT_MBL", "RECEIVED_DRAFT_HAWB" })
        {
            Assert.AreEqual(type, OperationsDocumentPolicy.NormalizeType(type.ToLowerInvariant()));
            Assert.IsTrue(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "OPERATIONAL", type, "DOCUMENTACION"));
            Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, Guid.NewGuid(), "OPERATIONAL", type, "DOCUMENTACION"));
            Assert.IsFalse(OperationsDocumentPolicy.CanReadTransversally(id, id, stage, id, "PRIVATE", type, "DOCUMENTACION"));
        }
    }

    [TestMethod]
    public void RegisterRejectsClosedCaseAndWrongStage()
    {
        var id = Guid.NewGuid();
        foreach (var status in new[] { "READY", "IN_PROGRESS", "PENDING_VALIDATION", "CHANGES_REQUIRED" })
            Assert.IsTrue(OperationsDocumentPolicy.CanRegister(id, id, "COORDINACION_ORIGEN", status, "APERTURA_VALIDADA", "HBL"));
        Assert.IsFalse(OperationsDocumentPolicy.CanRegister(id, id, "DOCUMENTACION", "PLANNED", "APERTURA_VALIDADA", "HBL"));
        Assert.IsFalse(OperationsDocumentPolicy.CanRegister(id, id, "DOCUMENTACION", "SKIPPED", "APERTURA_VALIDADA", "HBL"));
        Assert.IsFalse(OperationsDocumentPolicy.CanRegister(id, Guid.NewGuid(), "COORDINACION_ORIGEN", "READY", "APERTURA_VALIDADA", "HBL"));
        Assert.IsFalse(OperationsDocumentPolicy.CanRegister(id, id, "COORDINACION_ORIGEN", "COMPLETED", "APERTURA_VALIDADA", "HBL"));
        Assert.IsFalse(OperationsDocumentPolicy.CanRegister(id, id, "COORDINACION_ORIGEN", "READY", "CANCELLED", "HBL"));
        Assert.IsNull(OperationsDocumentPolicy.NormalizeType("quotation"));
        Assert.AreEqual("BOOKING", OperationsDocumentPolicy.NormalizeType(" booking "));
    }
}
