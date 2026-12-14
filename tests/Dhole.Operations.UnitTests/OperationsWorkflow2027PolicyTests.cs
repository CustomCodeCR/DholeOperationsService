using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsWorkflow2027PolicyTests
{
    [TestMethod]
    public void ActualEventsRequireChronologyAndPriorTransfer()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(OperationsWorkflow2027Policy.CanDepart("DRAFT", null, null, true, false, now.AddHours(-4), now));
        Assert.IsFalse(OperationsWorkflow2027Policy.CanDepart("DRAFT", null, now.AddHours(-5), false, false, now.AddHours(-4), now));
        Assert.IsFalse(OperationsWorkflow2027Policy.CanDepart("DRAFT", null, now.AddHours(-3), false, true, now.AddHours(-4), now));
        Assert.IsTrue(OperationsWorkflow2027Policy.CanArrive("IN_PROGRESS", now.AddHours(-4), null, now.AddHours(-2), now));
        Assert.IsFalse(OperationsWorkflow2027Policy.CanArrive("DRAFT", null, null, now.AddHours(-2), now));
        Assert.IsFalse(OperationsWorkflow2027Policy.CanArrive("IN_PROGRESS", now.AddHours(-4), null, now.AddHours(2), now));
    }

    [TestMethod]
    public void DepartureBlockExplainsAuthoritativePrerequisites()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.AreEqual("OPERATIONS_ORIGIN_NOT_COMPLETED", OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, null, true, false, false, now, now));
        Assert.AreEqual("OPERATIONS_ACTUAL_IN_FUTURE", OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, null, true, false, true, now.AddMinutes(1), now));
        Assert.AreEqual("OPERATIONS_PREVIOUS_ARRIVAL_REQUIRED", OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, null, false, false, true, now, now));
        Assert.AreEqual("OPERATIONS_ACTUAL_BEFORE_PREVIOUS_ARRIVAL", OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, now, false, true, true, now.AddMinutes(-1), now));
        Assert.AreEqual("OPERATIONS_PREVIOUS_DESTINATION_REQUIRED", OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, now.AddMinutes(-1), false, false, true, now, now));
        Assert.IsNull(OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, null, true, false, true, now, now));
        Assert.IsNull(OperationsWorkflow2027Policy.DepartureBlockCode("DRAFT", null, now.AddMinutes(-1), false, true, true, now, now));
    }

    [TestMethod]
    public void DestinationDraftAllowsPartialApprovedFieldsWithoutCompletingProfile()
    {
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidDraftFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed" }));
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidDraftFields(["A", "B"], new Dictionary<string,string> { ["A"]="" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidDraftFields(["A"], new Dictionary<string,string> { ["B"]="record" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidDraftFields(["A"], new Dictionary<string,string> { ["A"]=new string('x', 2001) }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed" }));
    }

    [TestMethod]
    public void DestinationDateFieldsRejectInvalidCalendarDates()
    {
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidDraftFields(["ACTUAL_DELIVERY"], new Dictionary<string,string> { ["ACTUAL_DELIVERY"]="2026-12-11" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields(["ACTUAL_DELIVERY"], new Dictionary<string,string> { ["ACTUAL_DELIVERY"]="2026-02-30" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidDraftFields(["FREE_DAYS_START"], new Dictionary<string,string> { ["FREE_DAYS_START"]="tomorrow" }));
    }

    [TestMethod]
    public void DestinationArrivalUsesOnlyAssignedLegAndChronology()
    {
        var stage = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var leg = new OperationsItineraryLeg { DestinationStageId = stage, DestinationKind = "FINAL", ToCountryCode = "CR",
            Status = "COMPLETED", ActualDepartureAtUtc = now.AddHours(-2), ActualArrivalAtUtc = now.AddHours(-1) };
        Assert.HasCount(1, OperationsDestinationChecklistPolicy.Rules(stage, "COSTA_RICA", [leg]));
        Assert.IsTrue(OperationsDestinationChecklistPolicy.ArrivalConfirmed(stage, "COSTA_RICA", [leg], now));
        Assert.IsFalse(OperationsDestinationChecklistPolicy.ArrivalConfirmed(stage, "PANAMA", [leg], now));
        leg.ActualArrivalAtUtc = now.AddHours(1);
        Assert.IsFalse(OperationsDestinationChecklistPolicy.ArrivalConfirmed(stage, "COSTA_RICA", [leg], now));
        leg.DestinationKind = "ENTRY_TRANSFER";
        Assert.IsEmpty(OperationsDestinationChecklistPolicy.Rules(stage, "COSTA_RICA", [leg]));
    }

    [TestMethod]
    public void DestinationRequiresApprovedProfileFieldsWithoutExtras()
    {
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidProfileFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed", ["B"]="record" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields([], new Dictionary<string,string>()));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields(["A"], new Dictionary<string,string> { ["A"]=" " }));
        Assert.IsFalse(OperationsWorkflow2027Policy.SupportedDestination("US"));
        Assert.IsTrue(OperationsWorkflow2027Policy.SupportedDestination("CW"));
    }
}
