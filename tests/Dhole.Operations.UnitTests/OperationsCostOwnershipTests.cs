using Dhole.Operations.Domain.Services;
using Xunit;
namespace Dhole.Operations.UnitTests;
public class OperationsCostOwnershipTests
{
    [Theory]
    [InlineData("OriginCharge", "ORIGIN")]
    [InlineData("AgentCharge", "ORIGIN")]
    [InlineData("Flete", "ORIGIN")]
    [InlineData("PickupCharge", "ORIGIN")]
    [InlineData("DestinationCharge", "DESTINATION")]
    [InlineData("DeliveryCharge", "DESTINATION")]
    [InlineData("InlandTransport", null)]
    [InlineData("CustomsCharge", null)]
    public void ExplicitOwnership(string category, string? expected) =>
        Assert.Equal(expected, OperationsCostOwnership.Area(category));
}
