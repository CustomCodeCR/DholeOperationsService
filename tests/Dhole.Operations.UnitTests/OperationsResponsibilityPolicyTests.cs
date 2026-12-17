using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public class OperationsResponsibilityPolicyTests
{
    private static OperationsResponsibilityPolicy.Stage Stage(string department, string status) =>
        new(Guid.NewGuid(), department, status, null);

    [TestMethod]
    [DataRow("PANAMA", "READY")]
    [DataRow("DESTINO_GT", "READY")]
    [DataRow("COSTA_RICA", "IN_PROGRESS")]
    [DataRow("TRANSITO", "IN_PROGRESS")]
    [DataRow("COORDINACION_ORIGEN", "READY")]
    public void ParallelDocumentationDoesNotReplaceCargoOwner(string department, string status)
    {
        var doc = Stage("DOCUMENTACION", "IN_PROGRESS");
        var owner = Stage(department, status);
        Assert.AreEqual<Guid?>(owner.Id, OperationsResponsibilityPolicy.Select(new[] { doc, owner }));
        Assert.AreEqual<Guid?>(owner.Id, OperationsResponsibilityPolicy.Select(new[] { owner, doc }));
    }

    [TestMethod]
    public void QueuedPanamaAndGuatemalaRemainVisibleWithoutAssignment()
    {
        var doc = Stage("DOCUMENTACION", "READY");
        var transit = Stage("TRANSITO", "COMPLETED");
        var panama = Stage("PANAMA", "PENDING");
        var guatemala = Stage("DESTINO_GT", "WAITING_ARRIVAL");
        Assert.AreEqual<Guid?>(panama.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit, panama, guatemala }));
        var final = guatemala with { Status = "PENDING" };
        Assert.AreEqual<Guid?>(final.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit, panama with { Status = "COMPLETED" }, final }));
    }

    [TestMethod]
    public void WaitingDestinationIsNotCurrentAndDocumentationRemainsAvailable()
    {
        var doc = Stage("DOCUMENTACION", "IN_PROGRESS");
        var transit = Stage("TRANSITO", "IN_PROGRESS");
        var waiting = Stage("DESTINO_GT", "WAITING_ARRIVAL");
        Assert.AreEqual<Guid?>(transit.Id, OperationsResponsibilityPolicy.Select(new[] { waiting, doc, transit }));
        Assert.AreEqual<Guid?>(transit.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit with { Status = "COMPLETED" } }));
    }

    [TestMethod]
    public void OpeningAndQueuedOriginRetainResponsibility()
    {
        var doc = Stage("DOCUMENTACION", "READY");
        var opening = Stage("APERTURAS", "PENDING_VALIDATION");
        var origin = Stage("COORDINACION_ORIGEN", "PENDING");
        Assert.AreEqual<Guid?>(opening.Id, OperationsResponsibilityPolicy.Select(new[] { doc, origin, opening }));
        Assert.AreEqual<Guid?>(origin.Id, OperationsResponsibilityPolicy.Select(new[] { doc, origin, opening with { Status = "COMPLETED" } }));
    }
}
