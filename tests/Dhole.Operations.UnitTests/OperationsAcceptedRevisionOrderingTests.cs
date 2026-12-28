using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsAcceptedRevisionOrderingTests
{
    [TestMethod]
    [DataRow("REVIEWING", 4, true)]
    [DataRow("REVIEWING", 3, false)]
    [DataRow("REVIEWING", 5, false)]
    [DataRow("RESOLVED_MODIFIED", 4, false)]
    [DataRow("SUPERSEDED", 4, false)]
    public void EarlierAcceptanceCanCloseOnlyAnOpenRequestAtTheSameAmendment(
        string status, int amendment, bool expected)
    {
        var review = new OperationsQuoteDiscrepancyReview
        {
            Status = status,
            AmendmentVersion = 4,
            LatestPricingVersion = 8
        };

        Assert.AreEqual(expected, review.CanApplyAcceptedRevision(7, amendment));
    }
}
