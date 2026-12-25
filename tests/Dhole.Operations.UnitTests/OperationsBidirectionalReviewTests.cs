using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsBidirectionalReviewTests
{
    [TestMethod]
    public void QuotedServiceRemovalRemainsPendingUntilAbsentFromAcceptedRevision()
    {
        var caseId = Guid.NewGuid();
        var serviceId = Guid.NewGuid();
        var proposal = new OperationsCaseServiceLine { CaseId = caseId, PricingServiceId = serviceId,
            ServiceName = "Entrega", Source = OperationsQuoteComparison.QuoteProposalSource,
            ReviewStatus = OperationsQuoteComparison.QuoteRemovalPending, CreatedBy = Guid.NewGuid() };
        var quote = new OperationsAcceptedQuoteSnapshot { SnapshotJson = JsonSerializer.Serialize(new
            { services = new[] { new { serviceId } } }) };
        var operation = new OperationsCase { Id = caseId };
        var field = "service:" + serviceId.ToString("D");
        var row = OperationsQuoteComparison.Compare(operation, quote, [proposal]).Rows.Single(x => x.Field == field);
        Assert.AreEqual("CHANGED", row.Status);
        Assert.AreEqual("Entrega", row.Quoted);
        Assert.IsNull(row.Current);
        Assert.AreEqual(proposal.CreatedBy, row.Change?.ActorId);

        quote.SnapshotJson = "{\"services\":[]}";
        Assert.AreEqual("MATCH", OperationsQuoteComparison.Compare(operation, quote, [proposal]).Rows.Single(x => x.Field == field).Status);
    }

    [TestMethod]
    public void CorrectionUnlocksOnlyTheSelectedCostLine()
    {
        var decision = new OperationsReviewCorrections.Decision(Guid.NewGuid(), "CORRECTION_REQUESTED", 2, ["cost:one"], "Revisar");
        Assert.IsTrue(OperationsReviewCorrections.CanCorrectCost(decision, "one"));
        Assert.IsFalse(OperationsReviewCorrections.CanCorrectCost(decision, "two"));
        Assert.IsFalse(OperationsReviewCorrections.CanCorrectCost(null, "one"));
    }
}
