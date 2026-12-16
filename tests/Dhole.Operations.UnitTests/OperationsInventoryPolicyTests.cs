using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsInventoryPolicyTests
{
    [TestMethod] public void MovementAndAccuracyAreCalculatedWithoutIdtra()
    {
        Assert.IsTrue(OperationsInventoryPolicy.Covered("PA"));
        Assert.IsTrue(OperationsInventoryPolicy.Covered("CR"));
        Assert.IsFalse(OperationsInventoryPolicy.Covered("US"));
        Assert.IsFalse(OperationsInventoryPolicy.CanMove(5,"OUT",-6));
        Assert.IsTrue(OperationsInventoryPolicy.CanMove(5,"OUT",-5));
        Assert.IsFalse(OperationsInventoryPolicy.CanMove(5,"IN",-1));
        Assert.AreEqual(99m,OperationsInventoryPolicy.Accuracy(100,99));
        Assert.AreEqual(100m,OperationsInventoryPolicy.Accuracy(0,0));
        Assert.AreEqual(0m,OperationsInventoryPolicy.Accuracy(5,0));
    }
}
