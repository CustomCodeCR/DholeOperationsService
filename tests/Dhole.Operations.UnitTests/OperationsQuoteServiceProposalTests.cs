using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsQuoteServiceProposalTests
{
    [TestMethod]
    public void ProposalUsesExactCatalogIdentityAndDoesNotChangeTheAcceptedSnapshot()
    {
        var service = Guid.NewGuid();
        var operation = new OperationsCase { ModalityCode = "FCL", OpeningDataJson = "{}" };
        var snapshot = new OperationsAcceptedQuoteSnapshot {
            CaseId = operation.Id, QuoteId = Guid.NewGuid(), AcceptedOptionId = Guid.NewGuid(),
            CommercialRevision = 1, SnapshotJson = """{"services":[]}"""
        };
        var proposal = new OperationsCaseServiceLine {
            CaseId = operation.Id, PricingServiceId = service, ServiceName = "Seguro de carga",
            ServiceCode = "INSURANCE", Source = OperationsQuoteComparison.QuoteProposalSource
        };
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot, [proposal]);
        var changed = comparison.Differences.Single(x => x.Field == "service:" + service.ToString("D"));
        Assert.IsNull(changed.Quoted);
        Assert.AreEqual("Seguro de carga", changed.Current);
        Assert.AreEqual("""{"services":[]}""", snapshot.SnapshotJson);
        snapshot.SnapshotJson = JsonSerializer.Serialize(new { services = new[] { new { serviceId = service, serviceName = "Renamed" } } });
        Assert.AreEqual("MATCH", OperationsQuoteComparison.Compare(operation, snapshot, [proposal]).Rows.Single(x => x.Field == changed.Field).Status);
    }

    [TestMethod]
    public void MissingOrAmbiguousServiceCatalogIsNotTreatedAsEmpty()
    {
        Assert.IsFalse(OperationsQuoteComparison.TryReadQuotedServiceIds("{}", out _));
        Assert.IsFalse(OperationsQuoteComparison.TryReadQuotedServiceIds("""{"services":[{}]}""", out _));
        Assert.IsTrue(OperationsQuoteComparison.TryReadQuotedServiceIds("""{"services":[]}""", out var ids));
        Assert.IsEmpty(ids);
    }

    [TestMethod]
    public void BatchAcceptsDistinctServiceAndRetryKeysAndPreservesSingleContract()
    {
        var first = new OperationsCommercialReviewEndpoints.QuoteProposalItem(Guid.NewGuid(), Guid.NewGuid());
        var second = new OperationsCommercialReviewEndpoints.QuoteProposalItem(Guid.NewGuid(), Guid.NewGuid());
        var request = new OperationsCommercialReviewEndpoints.AddServiceRequest(Guid.Empty, "", "", "Cliente solicita servicios", ExpectedVersion: 29,
            QuoteProposal: true, QuoteProposalItems: [first, second]);
        Assert.IsTrue(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request, out var items));
        CollectionAssert.AreEqual(new[] { first, second }, items);
        Assert.IsFalse(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request with { QuoteProposalItems = [first, first] }, out _));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request with { QuoteProposalItems = [first, second with { IdempotencyKey = first.IdempotencyKey }] }, out _));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request with { QuoteProposalItems = [first, null] }, out _));
        Assert.IsFalse(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request with { QuoteProposalItems = [] }, out _));
        Assert.IsTrue(OperationsCommercialReviewEndpoints.TryGetQuoteProposalItems(request with {
            QuoteProposalItems = null, CatalogServiceId = first.CatalogServiceId, IdempotencyKey = first.IdempotencyKey
        }, out var single));
        Assert.HasCount(1, single);
        Assert.AreEqual(first, single[0]);
    }
}
