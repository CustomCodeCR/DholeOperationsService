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
    public void DestinationDraftAllowsPartialApprovedFieldsWithoutCompletingProfile()
    {
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidDraftFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed" }));
        Assert.IsTrue(OperationsWorkflow2027Policy.ValidDraftFields(["A", "B"], new Dictionary<string,string> { ["A"]="" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidDraftFields(["A"], new Dictionary<string,string> { ["B"]="record" }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidDraftFields(["A"], new Dictionary<string,string> { ["A"]=new string('x', 2001) }));
        Assert.IsFalse(OperationsWorkflow2027Policy.ValidProfileFields(["A", "B"], new Dictionary<string,string> { ["A"]="confirmed" }));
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
