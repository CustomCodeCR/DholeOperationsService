using System.Text.Json;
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
        Assert.AreEqual(0, ids.Count);
    }
}
