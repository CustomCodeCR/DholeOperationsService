using Dhole.Operations.Application.MaritimeDocuments;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class HouseBillDraftRulesTests
{
    private static HouseBillDraft Draft(params HouseBillCargoLine[] lines) => new(
        "BOOKING-1", null, "INV-1", null, null, null, null, null, "China",
        null, null, "Vessel", "001", "Ningbo", "Caldera", "San José",
        null, null, "Collect", "USD", null, null, lines);

    private static HouseBillCargoLine Line(string container, int? packages, decimal? kg, decimal? cbm) =>
        new(container, "SEAL", null, "40NOR", packages, "CTNS", "Parts", kg, cbm);

    [TestMethod]
    public void TwoContainersSumActualRowsRatherThanCopyFirstRow()
    {
        var draft = Draft(Line("TEST-CONTAINER-1", 66, 16471, 62),
            Line("TEST-CONTAINER-2", 89, 16763, 57.408m));
        var totals = HouseBillDraftRules.Totals(draft);
        Assert.AreEqual((long?)155, totals.Packages);
        Assert.AreEqual((decimal?)33234m, totals.GrossWeightKg);
        Assert.AreEqual((decimal?)119.408m, totals.MeasurementCbm);
        Assert.AreEqual(0, HouseBillDraftRules.ValidateDraft(draft).Count);
    }

    [TestMethod]
    public void MissingMeasurementsAreNeverRenderedAsZeroOrPartialTotals()
    {
        var draft = Draft(Line("A", 66, 16471, 62), Line("B", null, null, 57.408m));
        var totals = HouseBillDraftRules.Totals(draft);
        Assert.IsNull(totals.Packages);
        Assert.IsNull(totals.GrossWeightKg);
        Assert.AreEqual((decimal?)119.408m, totals.MeasurementCbm);
        CollectionAssert.Contains(HouseBillDraftRules.ReadinessBlockers(draft, true).ToArray(), "CARGO_TOTALS_INCOMPLETE");
    }

    [TestMethod]
    public void DraftMayBeIncompleteButNotMalformed()
    {
        var draft = Draft(Line("A", 0, -1, 62)) with { FreightPayment = "Unknown" };
        var errors = HouseBillDraftRules.ValidateDraft(draft).ToArray();
        CollectionAssert.Contains(errors, "INVALID_CARGO_LINES");
        CollectionAssert.Contains(errors, "INVALID_FREIGHT_PAYMENT");
        var incomplete = Draft();
        Assert.AreEqual(0, HouseBillDraftRules.ValidateDraft(incomplete).Count);
        CollectionAssert.Contains(HouseBillDraftRules.ReadinessBlockers(incomplete, true).ToArray(), "HBL_NUMBER_REQUIRED");
    }

    [TestMethod]
    public void FclRequiresContainerAndSealButLclDoesNotInventThem()
    {
        var draft = Draft(new HouseBillCargoLine(null, null, null, null, 3, "CTNS", "Parts", 100, 2));
        CollectionAssert.Contains(HouseBillDraftRules.ReadinessBlockers(draft, true).ToArray(), "CARGO_DETAILS_REQUIRED");
        CollectionAssert.DoesNotContain(HouseBillDraftRules.ReadinessBlockers(draft, false).ToArray(), "CARGO_DETAILS_REQUIRED");
    }
}
