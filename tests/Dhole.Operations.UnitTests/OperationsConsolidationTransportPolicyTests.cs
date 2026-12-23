using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsConsolidationTransportPolicyTests
{
    [TestMethod]
    public void ProgressiveTransportAndDateValidation()
    {
        var schedule = new OperationsConsolidationSchedule { Modality = "LCL", Etd = new DateOnly(2027, 1, 8) };
        var transport = new OperationsConsolidationTransport { ScheduleId = schedule.Id };
        schedule.Id = Guid.NewGuid(); transport.ScheduleId = schedule.Id;
        Assert.IsTrue(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        transport.Eta = new DateOnly(2027, 1, 7);
        Assert.IsFalse(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        transport.Eta = new DateOnly(2027, 1, 10);
        transport.Vessel = "Vessel"; transport.Voyage = "001"; transport.Booking = "BK-01";
        Assert.IsTrue(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        schedule.Modality = "LTL";
        Assert.IsFalse(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        transport.Vessel = null; transport.Voyage = null;
        Assert.IsTrue(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        schedule.Modality = "FCL";
        Assert.IsFalse(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
    }

    [TestMethod]
    public void MultipleEquipmentNeverAssignedIndiscriminatelyAndIdentitySurvivesRenumbering()
    {
        var schedule = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), Modality = "LCL" };
        var transport = new OperationsConsolidationTransport { ScheduleId = schedule.Id };
        var first = new OperationsConsolidationEquipment { ScheduleId = schedule.Id, Number = "MSCU1234567", Seal = "A" };
        var second = new OperationsConsolidationEquipment { ScheduleId = schedule.Id, Number = "MAEU7654321", Seal = "B" };
        transport.Equipment.Add(first);
        Assert.IsTrue(OperationsConsolidationTransportPolicy.TryResolveEquipment(transport, [], out var only));
        Assert.AreEqual(first.Id, only.Single().Id);
        transport.Equipment.Add(second);
        Assert.IsFalse(OperationsConsolidationTransportPolicy.TryResolveEquipment(transport, [], out var unresolved));
        Assert.AreEqual(0, unresolved.Length);
        Assert.IsTrue(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        second.Number = first.Number.ToLowerInvariant();
        Assert.IsFalse(OperationsConsolidationTransportPolicy.Valid(schedule, transport));
        second.Number = "OTHER";
        Assert.IsTrue(OperationsConsolidationTransportPolicy.TryResolveEquipment(transport, [second.Id], out var selected));
        Assert.AreEqual("OTHER", selected.Single().Number);
        Assert.AreEqual("B", selected.Single().Seal);
        second.Active = false;
        Assert.IsFalse(OperationsConsolidationTransportPolicy.TryResolveEquipment(transport, [second.Id], out _));
    }

    [TestMethod]
    public void SeparateRoadHubFromMaritimeOriginAndRejectUnrelatedLeg()
    {
        var company = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = company, ModalityCode = "LCL", Status = "ACTIVE" };
        var road = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), CompanyId = company, Modality = "LTL" };
        var sea = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), Source = "PRICING", Modality = "LCL" };
        var leg = new OperationsItineraryLeg { CaseId = operation.Id, TransportCode = "ROAD", ConsolidationScheduleId = road.Id };
        Assert.IsTrue(OperationsConsolidationTransportPolicy.AppliesToLeg(road, operation, leg, "LCL"));
        Assert.IsFalse(OperationsConsolidationTransportPolicy.AppliesToLeg(sea, operation, leg, "LCL"));
        leg.ConsolidationScheduleId = Guid.NewGuid();
        Assert.IsFalse(OperationsConsolidationTransportPolicy.AppliesToLeg(road, operation, leg, "LCL"));
        leg.ConsolidationScheduleId = road.Id;
        operation.Status = "CLOSED";
        Assert.IsFalse(OperationsConsolidationTransportPolicy.AppliesToLeg(road, operation, leg, "LCL"));
    }
}
