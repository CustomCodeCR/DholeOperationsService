using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Messaging;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsQuoteReviewDeliveryTests
{
    [TestMethod]
    public void ReplayRetainsBusinessIdentityAndOriginalRequesterWithFreshTransportIdentity()
    {
        var operation = new OperationsCase { Idtra = "IDTRA123", CompanyId = Guid.NewGuid() };
        var review = new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            RequestedBy = Guid.NewGuid(), Reason = "Requested change to freight",
            CommercialRevision = 1
        };
        var initial = OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review);
        var retry = OperationsOutboxFactory.Create(initial.EventName, initial.PayloadJson);
        retry.CorrelationId = initial.CorrelationId;
        Assert.AreNotEqual(initial.EventId, retry.EventId);
        Assert.AreEqual(initial.PayloadJson, retry.PayloadJson);
        Assert.AreEqual(review.Id.ToString("D"), retry.CorrelationId);
        using var document = JsonDocument.Parse(retry.PayloadJson);
        Assert.AreEqual(review.Id, document.RootElement.GetProperty("reviewRequestId").GetGuid());
        Assert.AreEqual(review.RequestedBy, document.RootElement.GetProperty("requestedBy").GetGuid());
        Assert.AreEqual(review.AcceptedOptionId, document.RootElement.GetProperty("acceptedOptionId").GetGuid());
        Assert.ThrowsExactly<ArgumentException>(() =>
            OperationsOutboxFactory.CreateQuoteDiscrepancyReview(new OperationsCase(), review));
    }
}
