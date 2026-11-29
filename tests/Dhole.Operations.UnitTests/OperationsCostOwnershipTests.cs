using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsCostOwnershipTests
{
    [TestMethod]
    [DataRow("OriginCharge", "ORIGIN")]
    [DataRow("AgentCharge", "ORIGIN")]
    [DataRow("Flete", "ORIGIN")]
    [DataRow("PickupCharge", "ORIGIN")]
    [DataRow("DestinationCharge", "DESTINATION")]
    [DataRow("DeliveryCharge", "DESTINATION")]
    [DataRow("InlandTransport", null)]
    [DataRow("CustomsCharge", null)]
    public void ExplicitOwnership(string category, string? expected) =>
        Assert.AreEqual(expected, OperationsCostOwnership.Area(category));
}
