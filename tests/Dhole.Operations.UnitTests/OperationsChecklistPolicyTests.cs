using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsChecklistPolicyTests
{
    [TestMethod]
    public void RulesDependOnShipmentServiceAndConfirmedSpecialConditions()
    {
        var rules = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","LCL","CR","{\"transportType\":\"MARITIME\",\"isImo\":true,\"overweight\":false,\"stackable\":false}",[new("PICKUP","Recolecta")]);
        var codes = rules.Select(r => r.Code).ToArray();
        CollectionAssert.Contains(codes,"CONSOLIDATION"); CollectionAssert.Contains(codes,"PICKUP");
        CollectionAssert.Contains(codes,"IMO"); CollectionAssert.Contains(codes,"NON_STACKABLE");
        CollectionAssert.DoesNotContain(codes,"OVERWEIGHT"); CollectionAssert.DoesNotContain(codes,"EQUIPMENT");
    }
    [TestMethod]
    public void BookingRequiresAnExplicitAuditedStatusNotJustAnyStatusChange()
    {
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"ORIGIN_COORDINATION\"}"));
        Assert.IsTrue(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"BOOKING_READY\"}"));
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Weight,"operations.case.updated",null));
    }
}
