using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsItineraryEditPolicyTests
{
    [TestMethod]
    public void DraftCanReplanWithoutReplacingLegIdentity()
    {
        var leg = new OperationsItineraryLeg { FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(),
            TransportCode = "MARITIME", Status = "DRAFT" };
        Assert.IsTrue(OperationsItineraryEditPolicy.CanRevise(leg, Guid.NewGuid(), Guid.NewGuid(), "ROAD"));
    }

    [TestMethod]
    public void InTransitMayOnlyChangeFutureArrivalAnchor()
    {
        var leg = new OperationsItineraryLeg { FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(),
            TransportCode = "MARITIME", Status = "IN_PROGRESS", ActualDepartureAtUtc = DateTimeOffset.UtcNow.AddDays(-1) };
        Assert.IsTrue(OperationsItineraryEditPolicy.CanRevise(leg, leg.FromLocationId, Guid.NewGuid(), "MARITIME"));
        Assert.IsFalse(OperationsItineraryEditPolicy.CanRevise(leg, Guid.NewGuid(), leg.ToLocationId, "MARITIME"));
        Assert.IsFalse(OperationsItineraryEditPolicy.CanRevise(leg, leg.FromLocationId, leg.ToLocationId, "ROAD"));
    }

    [TestMethod]
    public void ArrivedAndCompletedLegsDoNotLoseHistoricalFacts()
    {
        var leg = new OperationsItineraryLeg { FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(),
            TransportCode = "MARITIME", Status = "COMPLETED", ActualArrivalAtUtc = DateTimeOffset.UtcNow };
        Assert.IsTrue(OperationsItineraryEditPolicy.CanRevise(leg, leg.FromLocationId, leg.ToLocationId, "MARITIME"));
        Assert.IsFalse(OperationsItineraryEditPolicy.CanRevise(leg, leg.FromLocationId, Guid.NewGuid(), "MARITIME"));
    }

    [TestMethod]
    public void DestinationExecutionEvidenceCannotBeRelabeled()
    {
        var leg = new OperationsItineraryLeg { FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(),
            TransportCode = "ROAD", Status = "DRAFT", DestinationDraftJson = "{}" };
        Assert.IsFalse(OperationsItineraryEditPolicy.CanRevise(leg, leg.FromLocationId, Guid.NewGuid(), "ROAD"));
    }
    [TestMethod]
    public void SupersededDraftCannotContainExecutedOrDestinationEvidence()
    {
        var leg = new OperationsItineraryLeg { Status = "DRAFT" };
        Assert.IsTrue(OperationsItineraryEditPolicy.CanSupersedeDraft(leg));
        leg.ActualDepartureAtUtc = DateTimeOffset.UtcNow;
        Assert.IsFalse(OperationsItineraryEditPolicy.CanSupersedeDraft(leg));
        leg.ActualDepartureAtUtc = null;
        leg.DestinationDraftJson = "{}";
        Assert.IsFalse(OperationsItineraryEditPolicy.CanSupersedeDraft(leg));
        leg.DestinationDraftJson = null;
        leg.Status = "IN_PROGRESS";
        Assert.IsFalse(OperationsItineraryEditPolicy.CanSupersedeDraft(leg));
    }
    [TestMethod]
    public void SharedPlanningNeverRewritesLinkedOrExecutedLegs()
    {
        var leg = new OperationsItineraryLeg();
        Assert.IsTrue(OperationsItineraryEditPolicy.CanReviseSharedDraft(leg));
        leg.ConsolidationScheduleId = Guid.NewGuid();
        Assert.IsFalse(OperationsItineraryEditPolicy.CanReviseSharedDraft(leg));
        leg.ConsolidationScheduleId = null;
        leg.SrmProviderId = Guid.NewGuid();
        Assert.IsFalse(OperationsItineraryEditPolicy.CanReviseSharedDraft(leg));
        leg.SrmProviderId = null;
        leg.ActualDepartureAtUtc = DateTimeOffset.UtcNow;
        Assert.IsFalse(OperationsItineraryEditPolicy.CanReviseSharedDraft(leg));
    }
}
