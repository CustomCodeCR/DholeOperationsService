using Dhole.Operations.Domain.Services;
using Xunit;

namespace Dhole.Operations.UnitTests;

public class OperationsResponsibilityPolicyTests
{
    private static OperationsResponsibilityPolicy.Stage Stage(string department, string status) =>
        new(Guid.NewGuid(), department, status, null);

    [Theory]
    [InlineData("PANAMA", "READY")]
    [InlineData("DESTINO_GT", "READY")]
    [InlineData("COSTA_RICA", "IN_PROGRESS")]
    [InlineData("TRANSITO", "IN_PROGRESS")]
    [InlineData("COORDINACION_ORIGEN", "READY")]
    public void ParallelDocumentationDoesNotReplaceCargoOwner(string department, string status)
    {
        var doc = Stage("DOCUMENTACION", "IN_PROGRESS");
        var owner = Stage(department, status);
        Assert.Equal(owner.Id, OperationsResponsibilityPolicy.Select(new[] { doc, owner }));
        Assert.Equal(owner.Id, OperationsResponsibilityPolicy.Select(new[] { owner, doc }));
    }

    [Fact]
    public void QueuedPanamaAndGuatemalaRemainVisibleWithoutAssignment()
    {
        var doc = Stage("DOCUMENTACION", "READY");
        var transit = Stage("TRANSITO", "COMPLETED");
        var panama = Stage("PANAMA", "PENDING");
        var guatemala = Stage("DESTINO_GT", "WAITING_ARRIVAL");
        Assert.Equal(panama.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit, panama, guatemala }));
        var final = guatemala with { Status = "PENDING" };
        Assert.Equal(final.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit, panama with { Status = "COMPLETED" }, final }));
    }

    [Fact]
    public void WaitingDestinationIsNotCurrentAndDocumentationRemainsAvailable()
    {
        var doc = Stage("DOCUMENTACION", "IN_PROGRESS");
        var transit = Stage("TRANSITO", "IN_PROGRESS");
        var waiting = Stage("DESTINO_GT", "WAITING_ARRIVAL");
        Assert.Equal(transit.Id, OperationsResponsibilityPolicy.Select(new[] { waiting, doc, transit }));
        Assert.Equal(doc.Id, OperationsResponsibilityPolicy.Select(new[] { doc, transit with { Status = "COMPLETED" } }));
    }

    [Fact]
    public void OpeningAndQueuedOriginRetainResponsibility()
    {
        var doc = Stage("DOCUMENTACION", "READY");
        var opening = Stage("APERTURAS", "PENDING_VALIDATION");
        var origin = Stage("COORDINACION_ORIGEN", "PENDING");
        Assert.Equal(opening.Id, OperationsResponsibilityPolicy.Select(new[] { doc, origin, opening }));
        Assert.Equal(origin.Id, OperationsResponsibilityPolicy.Select(new[] { doc, origin, opening with { Status = "COMPLETED" } }));
    }
}
