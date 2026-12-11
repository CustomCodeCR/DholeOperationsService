using Dhole.Operations.Application.TerrestrialDocuments;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadDocumentRulesTests
{
    private static RoadCargo Cargo(string gcf, string country, int packages, decimal weight) =>
        new(Guid.NewGuid(), gcf, country, RoadDocumentIssuer.Own, null,
            RoadFreightPayment.Prepaid, "USD", 795m, null,
            new(true, true, true), new[] { new RoadCargoLine(packages, "Mercancía", weight) });

    [TestMethod]
    public void OwnCpDefaultsToGcfAndInsuranceIsOptional()
    {
        var cargo = Cargo("GCF-2026-0145-HN-001", "HN", 3, 10.123m);
        Assert.AreEqual(cargo.Gcf, cargo.CpNumber);
        Assert.AreEqual(795m, cargo.TotalFreightAndInsurance);
        Assert.IsEmpty(RoadDocumentRules.Validate(cargo));
        var insured = cargo with { Insurance = 45m, Payment = RoadFreightPayment.Collect };
        Assert.AreEqual(840m, insured.TotalFreightAndInsurance);
        Assert.IsEmpty(RoadDocumentRules.Validate(insured));
    }

    [TestMethod]
    public void PanamaRequiresActualExternalCpAndAllDocuments()
    {
        var cargo = Cargo("GCF-2026-0145-HN-001", "HN", 3, 10m) with
        {
            Issuer = RoadDocumentIssuer.Panama,
            Documents = new(true, false, true)
        };
        var errors = RoadDocumentRules.Validate(cargo);
        Assert.IsTrue(errors.Contains("CP_NUMBER_REQUIRED"));
        Assert.IsTrue(errors.Contains("SUPPORTING_DOCUMENTS_REQUIRED"));
        Assert.AreEqual("PA-123", (cargo with { ExternalOrManualCp = " PA-123 " }).CpNumber);
    }

    [TestMethod]
    public void GroupedTotalsDoNotDoubleCountAndKeepActualCp()
    {
        var a = Cargo("GCF-2026-0145-HN-001", "HN", 2, 100.125m);
        var b = Cargo("GCF-2026-0145-HN-002", "HN", 5, 20.375m);
        var c = Cargo("GCF-2026-0145-GT-001", "GT", 3, 50m) with
        { Issuer = RoadDocumentIssuer.Panama, ExternalOrManualCp = "PA-001" };
        var result = RoadDocumentRules.BuildManifests("GCF-2026-0145",
            new Dictionary<string, string> { ["HN"] = "GCF-2026-0145-HN", ["GT"] = "GCF-2026-0145-GT" }, new[] { a, b, c });
        Assert.HasCount(6, result);
        Assert.AreEqual(10, result[0].TotalPackages);
        Assert.AreEqual(170.500m, result[0].TotalGrossWeightKg);
        var honduras = result.Single(m => m.Level == RoadManifestLevel.Country && m.Country == "HN");
        Assert.AreEqual(7, honduras.TotalPackages);
        Assert.AreEqual(120.500m, honduras.TotalGrossWeightKg);
        Assert.AreEqual("PA-001", result.Single(m => m.Number == c.Gcf).Cargos.Single().CpNumber);
    }

    [TestMethod]
    public void MissingDocumentsAndInvalidAmountsBlockEmission()
    {
        var cargo = Cargo("GCF-2026-0145-HN-001", "HN", 0, -1m) with { Payment = null, InternationalFreight = null };
        var errors = RoadDocumentRules.Validate(cargo);
        Assert.IsTrue(errors.Contains("INVALID_CARGO_LINES"));
        Assert.IsTrue(errors.Contains("FREIGHT_PAYMENT_REQUIRED"));
        Assert.IsTrue(errors.Contains("INVALID_FREIGHT_OR_INSURANCE"));
    }

    [TestMethod]
    public void IncompleteDraftCanBePreviewedWithoutIssuanceApproval()
    {
        var draft = Cargo("", "", 3, 10m) with
        {
            Documents = new(false, false, false),
            Payment = null,
            InternationalFreight = null,
            Lines = Array.Empty<RoadCargoLine>()
        };
        Assert.IsEmpty(RoadDocumentRules.ValidatePreview(draft));
        Assert.IsTrue(RoadDocumentRules.Validate(draft).Contains("GCF_REQUIRED"));
        Assert.IsTrue(RoadDocumentRules.Validate(draft).Contains("SUPPORTING_DOCUMENTS_REQUIRED"));
        Assert.AreEqual("BORRADOR", RoadDocumentRules.PreviewReference(draft.CpNumber));
        Assert.AreEqual("BORRADOR - GCF-123", RoadDocumentRules.PreviewReference("GCF-123"));
    }

    [TestMethod]
    public void PreviewDoesNotAcceptMalformedInputs()
    {
        var draft = Cargo("", "CR", 3, 10m);
        Assert.IsTrue(RoadDocumentRules.ValidatePreview(draft with { InternationalFreight = -1m }).Contains("INVALID_FREIGHT_OR_INSURANCE"));
        Assert.IsTrue(RoadDocumentRules.ValidatePreview(draft with { Insurance = 0.001m }).Contains("INVALID_FREIGHT_OR_INSURANCE"));
        Assert.IsTrue(RoadDocumentRules.ValidatePreview(draft with { Lines = new[] { new RoadCargoLine(0, "Carga", 10m) } }).Contains("INVALID_CARGO_LINES"));
        Assert.IsTrue(RoadDocumentRules.ValidatePreview(draft with { CaseId = Guid.Empty }).Contains("CASE_REQUIRED"));
    }

    [TestMethod]
    public void GroupedPreviewAllowsPendingApprovalsButRequiresRealHierarchy()
    {
        var a = Cargo("GCF-2026-0145-HN-001", "HN", 2, 100m) with
        {
            Documents = new(false, false, false), Payment = null, InternationalFreight = null
        };
        var b = Cargo("GCF-2026-0145-GT-001", "GT", 3, 50m);
        var countries = new Dictionary<string, string> { ["HN"] = "GCF-2026-0145-HN", ["GT"] = "GCF-2026-0145-GT" };
        var previews = RoadDocumentRules.BuildPreviewManifests("GCF-2026-0145", countries, new[] { a, b });
        Assert.HasCount(5, previews);
        Assert.AreEqual(5, previews[0].TotalPackages);
        Assert.AreEqual(150m, previews[0].TotalGrossWeightKg);
        Assert.ThrowsExactly<ArgumentException>(() => RoadDocumentRules.BuildManifests("GCF-2026-0145", countries, new[] { a, b }));
        Assert.ThrowsExactly<ArgumentException>(() => RoadDocumentRules.BuildPreviewManifests("GCF-2026-0145", countries, new[] { a with { Gcf = "" }, b }));
        Assert.ThrowsExactly<ArgumentException>(() => RoadDocumentRules.BuildPreviewManifests("GCF-2026-0145", countries, new[] { a, a }));
    }

    [TestMethod]
    public void RejectsDuplicateCargoAndUnknownTemplate()
    {
        var cargo = Cargo("GCF-2026-0145-HN-001", "HN", 3, 10m);
        Assert.ThrowsExactly<ArgumentException>(() => RoadDocumentRules.BuildManifests("GCF-2026-0145",
            new Dictionary<string, string> { ["HN"] = "GCF-2026-0145-HN" }, new[] { cargo, cargo }));
        Assert.ThrowsExactly<InvalidDataException>(() => RoadDocumentTemplateIdentity.Verify(new byte[] { 1, 2, 3 }, true));
    }
}
