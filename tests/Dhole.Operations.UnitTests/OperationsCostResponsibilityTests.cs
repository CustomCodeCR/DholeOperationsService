using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCostResponsibilityTests
{
    [TestMethod]
    public void HubChargeRequiresAnUnambiguousConfiguredStage()
    {
        var pa = Guid.NewGuid();
        var cr = Guid.NewGuid();
        var service = Guid.NewGuid();
        var first = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "HUB", "PA", pa, null, service, "Equipo", false);
        var second = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "HUB", "CR", cr, null, service, "Equipo", true);
        var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Manipulación", null,
            null, "USD", null, 1, 30, 30, null, "PortCharge", "PerShipment", null, null, null, null, ServiceId: service);

        Assert.IsNull(OperationsCostResponsibility.Resolve(line, [first, second], []));
        var assigned = OperationsCostResponsibility.Resolve(line with { LocationId = pa }, [first, second], []);
        Assert.IsNotNull(assigned);
        Assert.AreEqual(first.Id, assigned.Stage.Id);
        Assert.IsFalse(assigned.Stage.CanValidate);
    }

    [TestMethod]
    public void InlandCostWithoutDirectionCannotBeClaimedByTheOnlyEditableStage()
    {
        var location = Guid.NewGuid();
        var stage = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "DESTINATION", "HN", location, null, null, CanValidate: true);
        var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Acarreo", null,
            null, "USD", null, 1, 30, 30, null, "InlandTransport", "PerShipment", null, null, null, null);
        Assert.IsNull(OperationsCostResponsibility.Resolve(line, [stage], []));
        Assert.AreEqual(stage.Id, OperationsCostResponsibility.Resolve(line with { PortRole = "Pod", LocationId = location }, [stage], [])!.Stage.Id);
    }
}
