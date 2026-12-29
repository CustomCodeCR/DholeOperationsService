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
            null, "USD", null, 1, 30, 30, null, "DestinationCharge", "PerShipment", null, null, null, null, ServiceId: service);

        Assert.IsNull(OperationsCostResponsibility.Resolve(line, [first, second], []));
        var assigned = OperationsCostResponsibility.Resolve(line with { LocationId = pa }, [first, second], []);
        Assert.IsNotNull(assigned);
        Assert.AreEqual(first.Id, assigned.Stage.Id);
        Assert.IsFalse(assigned.Stage.CanValidate);
        var onward = new DynamicRoutingSegment(Guid.NewGuid(), 2, pa, cr, "PA", "CR", "ROAD", "LTL", false);
        var transport = line with { ServiceId = null, CostDetailType = "Freight", FromLocationId = pa, ToLocationId = cr };
        var outbound = OperationsCostResponsibility.Resolve(transport, [first, second], [onward]);
        Assert.IsNotNull(outbound);
        Assert.AreEqual(first.Id, outbound.Stage.Id);
        Assert.AreEqual(onward.Id, outbound.SegmentId);
    }

    [TestMethod]
    public void InlandCostWithoutDirectionCannotBeClaimedByTheOnlyEditableStage()
    {
        var location = Guid.NewGuid();
        var stage = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "DESTINATION", "HN", location, null, null, CanValidate: true);
        var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Acarreo", null,
            null, "USD", null, 1, 30, 30, null, "InlandTransport", "PerShipment", null, null, null, null);
        Assert.IsNull(OperationsCostResponsibility.Resolve(line, [stage], []));
        Assert.IsNull(OperationsCostResponsibility.Resolve(line with { PortRole = "Pod", LocationId = location }, [stage], []));
    }

    [TestMethod]
    public void DestinationOwnsVerifiedPortAndLocalDeliveryCostsWhenThereIsNoHub()
    {
        var port = Guid.NewGuid();
        var pod = Guid.NewGuid();
        var segment = new DynamicRoutingSegment(Guid.NewGuid(), 1, Guid.NewGuid(), port, "IN", "CR", "MARITIME", "FCL", false);
        var destination = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "DESTINATION", "CR", pod, segment.Id, null);
        var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Manejo", null,
            null, "USD", null, 1, 50, 50, null, "DestinationCharge", "PerShipment", null, null, null, null,
            PortRole: "Poe", LocationId: port);

        Assert.AreEqual(destination.Id, OperationsCostResponsibility.Resolve(line, [destination], [segment])!.Stage.Id);
        Assert.AreEqual(destination.Id, OperationsCostResponsibility.Resolve(line with { LocationId = Guid.NewGuid() }, [destination], [segment])!.Stage.Id);
        Assert.IsNull(OperationsCostResponsibility.Resolve(line with { CostDetailType = "OriginCharge" }, [destination], [segment]));
        var inland = line with { CostDetailType = "InlandTransport", CommercialCategory = "delivery_destination", PortRole = null, LocationId = null,
            FromLocationId = port, ToLocationId = pod };
        Assert.AreEqual(destination.Id, OperationsCostResponsibility.Resolve(inland, [destination], [segment])!.Stage.Id);
        Assert.AreEqual(destination.Id, OperationsCostResponsibility.Resolve(inland with { ToLocationId = Guid.NewGuid() }, [destination], [segment])!.Stage.Id);

        var hub = destination with { Id = Guid.NewGuid(), Kind = "HUB", LocationId = port };
        Assert.AreEqual(hub.Id, OperationsCostResponsibility.Resolve(line, [destination, hub], [segment])!.Stage.Id);
    }

    [TestMethod]
    public void AgentAndFreightBelongToOriginEvenOnAMultiLegQuote()
    {
        var pol = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var first = new DynamicRoutingSegment(Guid.NewGuid(), 1, pol, connection, "CN", "PA", "MARITIME", "FCL", false);
        var second = new DynamicRoutingSegment(Guid.NewGuid(), 2, connection, Guid.NewGuid(), "PA", "CR", "ROAD", "FTL", false);
        var origin = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "ORIGIN", "CN", pol, null, null);
        var transit = new OperationsCostResponsibility.Stage(Guid.NewGuid(), Guid.NewGuid(), "TRANSIT", "CR", second.ToLocationId, second.Id, null);
        var agent = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Agente", null,
            null, "USD", null, 1, 30, 30, null, "AgentCharge", "PerShipment", null, null, null, null);

        Assert.AreEqual(origin.Id, OperationsCostResponsibility.Resolve(agent, [origin, transit], [first, second])!.Stage.Id);
        var hub = transit with { Kind = "HUB", LocationId = second.ToLocationId };
        Assert.AreEqual(origin.Id, OperationsCostResponsibility.Resolve(agent with
        {
            CostDetailType = "Freight", FromLocationId = connection, ToLocationId = second.ToLocationId
        }, [origin, hub], [first, second])!.Stage.Id);
        Assert.AreEqual(origin.Id, OperationsCostResponsibility.Resolve(agent with
        {
            CostDetailType = "Freight", FromLocationId = connection, ToLocationId = second.ToLocationId
        }, [origin, transit], [first, second])!.Stage.Id);
    }
    [DataRow("AgentCharge", "ORIGIN")]
    [DataRow("OriginCharge", "ORIGIN")]
    [DataRow("Freight", "ORIGIN")]
    [DataRow("pickup_origin", "ORIGIN")]
    [DataRow("DestinationCharge", "DESTINATION")]
    [DataRow("delivery_destination", "DESTINATION")]
    [DataRow("3", "DESTINATION")]
    [TestMethod]
    public void QuotedCategoryOwnsZeroCostWithoutSupplierOrActiveStage(string category, string area)
    {
        var stage = new OperationsCostResponsibility.Stage(Guid.NewGuid(), null, area, null, null, null, null, Active: false);
        var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), "Rubro",
            null, null, "USD", null, 1, 0, 0, null, category, "PerShipment", null, null, null, null);

        Assert.IsTrue(OperationsCostResponsibility.ValidLine(line));
        Assert.AreEqual(area, OperationsCostResponsibility.Area(line));
        Assert.AreEqual(stage.Id, OperationsCostResponsibility.Resolve(line, [stage], [])!.Stage.Id);
    }
}
