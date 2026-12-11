using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.TerrestrialDocuments;
using static Dhole.Operations.Api.Endpoints.OperationsRoadDocumentDraftEndpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class RoadDocumentDraftValidationTests
{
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
