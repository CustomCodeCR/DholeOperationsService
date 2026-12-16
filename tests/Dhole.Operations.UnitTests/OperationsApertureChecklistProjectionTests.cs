using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsApertureChecklistProjectionTests
{
    [TestMethod]
    public void DraftDoesNotPretendThatIdtraAssignmentOrTransferOccurred()
    {
        var rows = OperationsApertureChecklistProjection.Build(
            [new("accountId", "CONFIRMADO"), new("executiveUserId", "CONFIRMADO"), new("contactIds", "PENDIENTE_PERMITIDO"),
             new("pol", "CONFIRMADO"), new("poe", "CONFIRMADO"), new("pod", "NO_APLICA"),
             new("estimatedWeight", "PENDIENTE_BLOQUEANTE")], "{}", OperationsApertureChecklistProjection.Facts.Empty);
        Assert.HasCount(12, rows);
        Assert.AreEqual(12, rows.Select(r => r.Code).Distinct().Count());
        Assert.AreEqual("CONFIRMADO", rows.Single(r => r.Code == "APE-05").CompletionStatus);
        foreach (var code in new[] { "APE-02", "APE-09", "APE-11", "APE-12" })
            Assert.AreEqual("PENDIENTE_PERMITIDO", rows.Single(r => r.Code == code).CompletionStatus);
        Assert.AreEqual("PENDIENTE_BLOQUEANTE", rows.Single(r => r.Code == "APE-08").CompletionStatus);
        Assert.AreEqual("PENDIENTE_PERMITIDO", rows.Single(r => r.Code == "APE-10").CompletionStatus);
        Assert.AreEqual("VALIDATE", rows.Single(r => r.Code == "APE-10").CompletionMode);
        Assert.AreEqual("AUTO", rows.Single(r => r.Code == "APE-11").CompletionMode);
        Assert.IsEmpty(rows.Single(r => r.Code == "APE-03").PendingFields);
        CollectionAssert.Contains(rows.Single(r => r.Code == "APE-03").DeferredFields!, "contactIds");
    }

    [TestMethod]
    public void PersistedFactsCompleteWorkflowWithoutInventingAssignments()
    {
        var rows = OperationsApertureChecklistProjection.Build([], "{}", new(true, true, true, false, true));
        foreach (var code in new[] { "APE-01", "APE-02", "APE-10", "APE-12" })
            Assert.AreEqual("CONFIRMADO", rows.Single(r => r.Code == code).CompletionStatus);
        Assert.AreEqual("PENDIENTE_PERMITIDO", rows.Single(r => r.Code == "APE-11").CompletionStatus);
    }
}
