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
        var retry = OperationsOutboxFactory.Create(initial.EventName, initial.PayloadJson, initial.CorrelationId);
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
    [TestMethod]
    public void HistoricalReplayEnrichesOriginalRowsWithoutChangingTheBusinessRequest()
    {
        var operation = new OperationsCase { Idtra = "IDTRA123", CompanyId = Guid.NewGuid() };
        var review = new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            RequestedBy = Guid.NewGuid(), Reason = "Requested change to freight", CommercialRevision = 3,
            DifferencesJson = """[{"Field":"incoterm","Label":"Incoterm","Quoted":"FOB","Current":"EXW","Status":"CHANGED"}]"""
        };
        var first = OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review);
        var legacy = System.Text.Json.Nodes.JsonNode.Parse(first.PayloadJson)!.AsObject();
        legacy.Remove("evidenceJson");
        var retry = OperationsOutboxFactory.ReplayQuoteDiscrepancyReview(operation, review, null, legacy.ToJsonString());
        using var payload = JsonDocument.Parse(retry.PayloadJson);
        Assert.AreEqual(review.Id, payload.RootElement.GetProperty("reviewRequestId").GetGuid());
        using var evidence = JsonDocument.Parse(payload.RootElement.GetProperty("evidenceJson").GetString()!);
        Assert.AreEqual(3, evidence.RootElement.GetProperty("commercialRevision").GetInt32());
        Assert.AreEqual("EXW", evidence.RootElement.GetProperty("rows")[0].GetProperty("Current").GetString());
        var again = OperationsOutboxFactory.ReplayQuoteDiscrepancyReview(operation, review, null, retry.PayloadJson);
        Assert.AreEqual(retry.PayloadJson, again.PayloadJson);
        Assert.AreNotEqual(retry.EventId, again.EventId);
    }

}
