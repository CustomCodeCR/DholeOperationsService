using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.TerrestrialDocuments;
using static Dhole.Operations.Api.Endpoints.OperationsRoadDocumentDraftEndpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadDocumentDraftValidationTests
{
    [DataTestMethod]
    [DataRow("FCL", "ROAD", "FCL", true)]
    [DataRow("FCL", "MARITIME", "FCL", false)]
    [DataRow("FCL", "", "FCL", false)]
    [DataRow("FTL", "ROAD", "FTL", true)]
    [DataRow("FTL", "AIR", "FTL", false)]
    [DataRow("FTL", "ROAD", "AIR", false)]
    [DataRow("LTL", "", "LTL", true)]
    [DataRow("FCL", "MULTIMODAL", "FCL", false)]
    public void ApplicabilityUsesTransportAndShipment(string modality, string transport, string shipment, bool expected)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { transportType = transport, shipmentType = shipment });
        Assert.AreEqual(expected, Supported(modality, json));
    }

    [TestMethod]
    public void AllowsIncompleteButValidDraft()
    {
        Assert.IsTrue(IsValidDraft(new("Own", null, null, "USD", null, null, [])));
        Assert.IsTrue(IsValidDraft(new("Panama", "EXT-001", "Collect", "USD", 795m, 45m,
            [new RoadCargoLine(3, "Repuestos", 50.125m)])));
    }

    [TestMethod]
    public void RejectsMalformedDraftAndExcessPrecision()
    {
        Assert.IsFalse(IsValidDraft(null));
        var good = new DraftPayload("Own", null, "Prepaid", "USD", 795m, null, [new RoadCargoLine(1, "Carga", 10m)]);
        Assert.IsFalse(IsValidDraft(good with { Issuer = "Other" }));
        Assert.IsFalse(IsValidDraft(good with { Payment = "Unknown" }));
        Assert.IsFalse(IsValidDraft(good with { Currency = "usd" }));
        Assert.IsFalse(IsValidDraft(good with { InternationalFreight = -1m }));
        Assert.IsFalse(IsValidDraft(good with { Insurance = 10.001m }));
        Assert.IsFalse(IsValidDraft(good with { Lines = [new RoadCargoLine(0, "Carga", 10m)] }));
        Assert.IsFalse(IsValidDraft(good with { Lines = [new RoadCargoLine(1, "", 10m)] }));
        Assert.IsFalse(IsValidDraft(good with { Lines = [new RoadCargoLine(1, "Carga", 10.0001m)] }));
        Assert.IsFalse(IsValidDraft(good with { Lines = null }));
    }
}
