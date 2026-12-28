using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsStageChecklistPolicyTests
{
    [TestMethod]
    public void MissingCancelledAndPendingApplicableRulesBlockHandoff()
    {
        OperationsChecklistPolicy.Rule[] rules = [new("A","A"),new("B","B")];
        OperationsCaseTask[] tasks = [new() { RuleCode = "A", Status = "CANCELLED" }, new() { RuleCode = "OLD", Status = "PENDING" }];
        CollectionAssert.AreEquivalent(new[] {"A","B"}, OperationsStageChecklistPolicy.Pending(rules,tasks));
        tasks[0].Status = "COMPLETED";
        CollectionAssert.AreEqual(new[] {"B"}, OperationsStageChecklistPolicy.Pending(rules,tasks));
    }
    [TestMethod]
    public void TransitionEvidenceOnlyExemptsItsOwnRegisteredPendingRule()
    {
        OperationsChecklistPolicy.Rule[] rules = [new("OPENING_REVIEW","Review"),new("DOC","Docs")];
        OperationsCaseTask[] tasks = [new() { RuleCode = "OPENING_REVIEW" }, new() { RuleCode = "DOC",Status = "COMPLETED" }];
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending(rules,tasks,"OPENING_REVIEW"));
        Assert.HasCount(1, OperationsStageChecklistPolicy.Pending(rules,tasks));
        Assert.HasCount(1, OperationsStageChecklistPolicy.Pending(rules,[tasks[1]],"OPENING_REVIEW"));
    }
    [TestMethod]
    public void OpeningReviewMustBeCompletedBeforeApproval()
    {
        OperationsChecklistPolicy.Rule[] rules = [new("OPENING_REVIEW", "Review")];
        var review = new OperationsCaseTask { RuleCode = "OPENING_REVIEW" };
        CollectionAssert.AreEqual(new[] { "OPENING_REVIEW" }, OperationsStageChecklistPolicy.Pending(rules, [review]));
        review.Status = "COMPLETED";
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending(rules, [review]));
    }

    [TestMethod]
    public void CustomPendingTasksBlockAndInactiveStagesAreNotEditable()
    {
        var task = new OperationsCaseTask();
        Assert.HasCount(1, OperationsStageChecklistPolicy.Pending([], [task]));
        task.IsBlocking = false;
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending([], [task]));
        task.IsBlocking = true;
        task.Status = "SKIPPED";
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending([], [task]));
        Assert.IsFalse(OperationsStageChecklistPolicy.IsActive("WAITING_ARRIVAL"));
        Assert.IsFalse(OperationsStageChecklistPolicy.IsActive("COMPLETED"));
        Assert.IsTrue(OperationsStageChecklistPolicy.IsActive("PENDING_VALIDATION"));
    }
}
