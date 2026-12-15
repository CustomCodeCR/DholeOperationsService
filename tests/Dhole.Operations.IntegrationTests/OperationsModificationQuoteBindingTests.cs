using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsModificationQuoteBindingTests
{
    [TestMethod]
    public void SharedSubmissionRequiresBothCaseLinkAndAcceptedSnapshot()
    {
        var accepted = Guid.NewGuid();
        var other = Guid.NewGuid();
        Assert.IsTrue(OperationsCommercialReviewEndpoints.MatchesModificationQuote(accepted, accepted, accepted));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(other, accepted, accepted));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(accepted, other, accepted));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(accepted, accepted, other));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(accepted, null, accepted));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(accepted, accepted, null));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.MatchesModificationQuote(Guid.Empty, Guid.Empty, Guid.Empty));
    }
}
