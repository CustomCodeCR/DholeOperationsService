using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOriginTransportTests
{
    [TestMethod]
    public void AcceptedQuoteClassificationKeepsAirSeparateFromMaritimeConsolidation()
    {
        Assert.AreEqual(("AIR", "AIR"), OperationsOriginTransport.AcceptedExecution(null, "Air"));
        Assert.AreEqual(("AIR", "AIR"), OperationsOriginTransport.AcceptedExecution(null, "AirConsol"));
        Assert.AreEqual(("AIR", "AIR"), OperationsOriginTransport.AcceptedExecution("Air", "LCL"));
        Assert.AreEqual(("MARITIME", "LCL"), OperationsOriginTransport.AcceptedExecution("Sea", "LCL"));
        Assert.AreEqual(("MARITIME", "FCL"), OperationsOriginTransport.AcceptedExecution(null, "Fcl"));
        Assert.AreEqual(("ROAD", "FTL"), OperationsOriginTransport.AcceptedExecution(null, "Ftl"));
        Assert.AreEqual(("ROAD", "LTL"), OperationsOriginTransport.AcceptedExecution(null, "Ltl"));
        Assert.AreEqual(("MULTIMODAL", "LCL"), OperationsOriginTransport.AcceptedExecution("Multimodal", "Lcl"));
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsOriginTransport.AcceptedExecution("Sea", "Air"));
        Assert.ThrowsExactly<InvalidOperationException>(() => OperationsOriginTransport.AcceptedExecution("unknown", "LCL"));
    }

    [TestMethod]
    public void CarrierAndPodRespectOriginModality()
    {
        Assert.IsTrue(OperationsOriginTransport.UsesMaritimeCarrier("MARITIME", "FCL", null));
        Assert.IsTrue(OperationsOriginTransport.UsesMaritimeCarrier("MARITIME", "LCL", "OWN"));
        Assert.IsFalse(OperationsOriginTransport.UsesMaritimeCarrier("MARITIME", "LCL", "EXTERNAL"));
        Assert.IsFalse(OperationsOriginTransport.UsesMaritimeCarrier("MARITIME", "LCL", null));
        Assert.IsFalse(OperationsOriginTransport.UsesMaritimeCarrier("AIR", "AIR", "OWN"));
        Assert.IsFalse(OperationsOriginTransport.UsesPod("AIR"));
        Assert.IsTrue(OperationsOriginTransport.UsesPod("MARITIME"));
    }

    [TestMethod]
    public void ClassificationMatchesOpeningModes()
    {
        Assert.IsTrue(OperationsOriginTransport.IsValid("MARITIME", "FCL"));
        Assert.IsTrue(OperationsOriginTransport.IsValid("MARITIME", "LCL"));
        Assert.IsTrue(OperationsOriginTransport.IsValid("ROAD", "FTL"));
        Assert.IsTrue(OperationsOriginTransport.IsValid("AIR", "AIR"));
        Assert.IsFalse(OperationsOriginTransport.IsValid("ROAD", "FCL"));
        Assert.IsFalse(OperationsOriginTransport.IsValid("AIR", "LCL"));
        Assert.AreEqual("MULTIMODAL", OperationsOriginTransport.Modality("MULTIMODAL", "FCL"));
        Assert.AreEqual("MARITIME", OperationsOriginTransport.Normalize(null, "FCL"));
        Assert.AreEqual("APT", OperationsOriginTransport.Terminal("AIR"));
    }
}
