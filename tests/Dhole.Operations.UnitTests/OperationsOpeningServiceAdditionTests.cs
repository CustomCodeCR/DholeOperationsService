using System.Text.Json.Nodes;
using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsOpeningServiceAdditionTests
{
    [TestMethod]
    public void AppendingCatalogServicePreservesLegacyAndIsIdempotent()
    {
        var opening = JsonNode.Parse("""{"services":[{"serviceCode":"ORIGINAL","serviceName":"Original"}],"cargoDescription":"Carga"}""")!.AsObject();
        var id = Guid.NewGuid();
        OperationsCommercialReviewEndpoints.AppendOpeningService(opening, id, "NEW", "Nuevo");
        OperationsCommercialReviewEndpoints.AppendOpeningService(opening, id, "NEW", "Nuevo");
        Assert.HasCount(2, opening["services"]!.AsArray());
        Assert.HasCount(1, opening["serviceSelections"]!.AsArray());
        Assert.AreEqual("ORIGINAL", opening["services"]![0]!["serviceCode"]!.ToString());
        Assert.AreEqual(id.ToString("D"), opening["services"]![1]!.ToString());
        Assert.AreEqual("Carga", opening["cargoDescription"]!.ToString());
    }
}
