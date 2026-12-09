using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.UnitTests;

[TestClass]
public class OperationsFclChecklistPolicyTests
{
    [TestMethod]
    public void CutoffsAndActualActionsAreDistinct()
    {
        var now = DateTimeOffset.Parse("2026-12-09T12:00:00Z");
        var data = JsonNode.Parse("""{"shipmentType":"FCL","transportType":"MARITIME","cutoffSiAt":"2026-12-10T14:00+08:00","cutoffVgmAt":"2026-12-10T14:00+08:00","cutoffCyAt":"2026-12-10T14:00+08:00","siSentAt":"2026-12-09T10:00+08:00","vgmSentAt":"2026-12-10T10:00+08:00"}""")!.AsObject();
        Assert.IsTrue(OperationsFclChecklistPolicy.Applies("FCL", data));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_CUTOFF", data, now));
        Assert.IsTrue(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_SI", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_VGM", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.TerminalDelivered(data, now));
        data["cutoffSiAt"] = null;
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_CUTOFF", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.CurrentFacts("ORIGIN_2027_SI", data, now));
        Assert.IsFalse(OperationsFclChecklistPolicy.FactAutomatic("ORIGIN_2027_ON_BOARD"));
    }
}
