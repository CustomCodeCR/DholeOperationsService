using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsStageChecklistGateTests
{
    [TestMethod]
    public void MissingApplicableRulesAndPendingCustomTasksBlockButObsoleteRulesDoNot()
    {
        OperationsChecklistPolicy.Rule[] rules = [new("A", "A"), new("B", "B"), new("C", "C")];
        OperationsStageChecklistGate.TaskFact[] tasks = [
            new("A", "A", "COMPLETED"), new("B", "B", "SKIPPED"),
            new("OLD", "Obsolete", "PENDING"), new(null, "Custom", "PENDING")];
        CollectionAssert.AreEquivalent(new[] { "B", "C", "Custom" }, OperationsStageChecklistGate.Pending(rules, tasks));
    }
    [TestMethod]
    public void EvidenceCompletedByCurrentCommandDoesNotCreateACircularDependency()
    {
        OperationsChecklistPolicy.Rule[] rules = [new("ORIGIN_DEPARTURE", "Salida")];
        Assert.AreEqual(0, OperationsStageChecklistGate.Pending(rules, [], ["ORIGIN_DEPARTURE"]).Length);
        Assert.AreEqual(1, OperationsStageChecklistGate.Pending(rules, []).Length);
    }
}
