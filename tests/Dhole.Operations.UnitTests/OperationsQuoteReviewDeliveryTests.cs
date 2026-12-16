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
    public void CostOnlyReviewUsesScreenSevenAndMixedReviewUsesScreenFive()
    {
        var operation = new OperationsCase { Idtra = "IDTRA123", CompanyId = Guid.NewGuid() };
        var review = new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            RequestedBy = Guid.NewGuid(), CommercialRevision = 3,
            Reason = "Recotización integral requerida: costos",
            DifferencesJson = """[{"Field":"cost:freight","Label":"Flete","Quoted":"100","Current":"150","Status":"CHANGED"}]"""
        };
        var original = OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review);
        using var payload = JsonDocument.Parse(original.PayloadJson);
        Assert.AreEqual(7, payload.RootElement.GetProperty("preferredPricingStep").GetInt32());
        Assert.AreEqual(original.PayloadJson, OperationsOutboxFactory.ReplayQuoteDiscrepancyReview(operation, review, null, original.PayloadJson).PayloadJson);
        review.DifferencesJson = """[{"Field":"cost:freight","Status":"CHANGED"},{"Field":"incoterm","Status":"CHANGED"}]""";
        using var mixed = JsonDocument.Parse(OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review).PayloadJson);
        Assert.AreEqual(5, mixed.RootElement.GetProperty("preferredPricingStep").GetInt32());
    }

    [TestMethod]
    public void CostOnlySubmissionIgnoresUnrelatedOperationalDiscrepancies()
    {
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = Guid.NewGuid(), QuoteId = Guid.NewGuid(),
            AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 2, SnapshotJson = "{}" };
        var confirmed = Guid.NewGuid().ToString("D");
        var term = new Dhole.Operations.Persistence.OperationsQuoteComparison.Row("incoterm", "Incoterm", "FOB", "EXW", "CHANGED", ConfirmedCostIds: [confirmed]);
        var cost = new Dhole.Operations.Persistence.OperationsQuoteComparison.Row("cost:freight", "Flete", "USD 100", "USD 150", "CHANGED");
        var mixed = new Dhole.Operations.Persistence.OperationsQuoteComparison.Result(true, "full", [term, cost]);
        var scoped = Dhole.Operations.Persistence.OperationsQuoteComparison.CostsOnly(mixed, snapshot);
        Assert.AreEqual(1, scoped.Differences.Count());
        Assert.AreEqual("cost:freight", scoped.Differences.Single().Field);
        CollectionAssert.AreEqual(new[] { confirmed }, scoped.Differences.Single().ConfirmedCostIds);
        var differentTerm = mixed with { Rows = [term with { Current = "FCA" }, cost] };
        Assert.AreEqual(scoped.Fingerprint, Dhole.Operations.Persistence.OperationsQuoteComparison.CostsOnly(differentTerm, snapshot).Fingerprint);
        Assert.AreNotEqual(scoped.Fingerprint, Dhole.Operations.Persistence.OperationsQuoteComparison.CostsOnly(mixed with { Rows = [term, cost with { Current = "USD 175" }] }, snapshot).Fingerprint);
        Assert.IsTrue(Dhole.Operations.Persistence.OperationsQuoteComparison.IsCostOnlyDifferences(JsonSerializer.Serialize(scoped.Differences)));
        Assert.IsFalse(Dhole.Operations.Persistence.OperationsQuoteComparison.IsCostOnlyDifferences(JsonSerializer.Serialize(mixed.Differences)));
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

    [TestMethod]
    public void LegacyExwRecoveryPublishesCanonicalIdentityWithExplicitOriginalService()
    {
        var operation = new OperationsCase { Idtra = "IDTRA123", CompanyId = Guid.NewGuid() };
        var review = new OperationsQuoteDiscrepancyReview
        {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            RequestedBy = Guid.NewGuid(), CommercialRevision = 3,
            Reason = "Recotización integral requerida: Incoterm FOB → EXW",
            DifferencesJson = """[{"Field":"incoterm","Label":"Incoterm","Quoted":"FOB","Current":"EXW","Status":"CHANGED"}]"""
        };
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = review.QuoteId,
            AcceptedOptionId = review.AcceptedOptionId, CommercialRevision = 3, SnapshotJson = "{}" };
        var service = Guid.NewGuid();
        var recovered = OperationsOutboxFactory.CreateRecoveredExwReview(operation, review, snapshot, service, "PICKUP", 1);
        using var document = JsonDocument.Parse(recovered.PayloadJson);
        Assert.AreEqual(review.Id, document.RootElement.GetProperty("reviewRequestId").GetGuid());
        Assert.AreEqual(review.Id, document.RootElement.GetProperty("serviceId").GetGuid());
        Assert.AreEqual(service, document.RootElement.GetProperty("legacyServiceId").GetGuid());
        Assert.AreEqual("PICKUP", document.RootElement.GetProperty("legacyServiceCode").GetString());
        Assert.AreEqual(1L, document.RootElement.GetProperty("recoveryPricingVersion").GetInt64());
        Assert.ThrowsExactly<ArgumentException>(() => OperationsOutboxFactory.CreateRecoveredExwReview(operation, review, snapshot, review.Id, "PICKUP", 1));
    }

    [TestMethod]
    public void AmendmentPreservesReviewIdentityAndPublishesCompleteNewEvidence()
    {
        var operation = new OperationsCase { Idtra = "IDTRA999.12957", CompanyId = Guid.NewGuid() };
        var review = new OperationsQuoteDiscrepancyReview {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1, RequestedBy = Guid.NewGuid(), Reason = "Original commercial differences",
            DifferencesJson = """[{"Field":"cost:freight","Label":"Flete","Quoted":"5803","Current":"5850","Status":"CHANGED"}]"""
        };
        var original = OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review);
        review.AmendmentVersion = 1;
        review.AmendedAtUtc = DateTimeOffset.UtcNow;
        review.DifferencesJson = """[{"Field":"cost:freight","Label":"Flete","Quoted":"5803","Current":"5850","Status":"CHANGED"},{"Field":"weight","Label":"Peso","Quoted":"18000","Current":"23000","Status":"CHANGED"}]""";
        var updated = OperationsOutboxFactory.CreateQuoteDiscrepancyReview(operation, review);
        using var payload = JsonDocument.Parse(updated.PayloadJson);
        using var evidence = JsonDocument.Parse(payload.RootElement.GetProperty("evidenceJson").GetString()!);
        Assert.AreEqual(review.Id, payload.RootElement.GetProperty("reviewRequestId").GetGuid());
        Assert.AreEqual(review.RequestedBy, payload.RootElement.GetProperty("requestedBy").GetGuid());
        Assert.AreEqual(1L, evidence.RootElement.GetProperty("amendmentVersion").GetInt64());
        Assert.AreEqual(2, evidence.RootElement.GetProperty("rows").GetArrayLength());
        Assert.AreEqual("23000", evidence.RootElement.GetProperty("rows")[1].GetProperty("Current").GetString());
        Assert.AreNotEqual(original.EventId, updated.EventId);
        Assert.AreNotEqual(original.PayloadJson, updated.PayloadJson);
        var retry = OperationsOutboxFactory.ReplayQuoteDiscrepancyReview(operation, review, null, updated.PayloadJson);
        Assert.AreEqual(updated.PayloadJson, retry.PayloadJson);
    }
}
