using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCommercialRoutingScopeTests
{
    private static RoutingScopePoint Point(string country) => new(Guid.NewGuid(), country, "", country);
    private static QuotedRoutingScope Quote(string term, string mode, string transport, RoutingScopePoint pol,
        RoutingScopePoint poe, RoutingScopePoint? pod = null) =>
        new(1, term, term, "Import", mode, transport, pol, poe, pod, null, null, null, null,
            [], [], false, false, false, true, false, false, true, []);

    [TestMethod]
    [DataRow("CR", "GT", true, false, false)]
    [DataRow("GT", "CR", false, true, false)]
    [DataRow("HN", "NI", false, false, true)]
    public void RegionalCustomsUsesTheVerifiedSideOfTheTransport(string from, string to,
        bool origin, bool destination, bool requiresReview)
    {
        var operation = new OperationsCase
        {
            ModalityCode = "LTL", OriginCountryCode = from, DestinationCountryCode = to,
            OpeningDataJson = JsonSerializer.Serialize(new { operationDirection = "REGIONAL", incoterm = "CPT",
                polCatalogId = Guid.NewGuid(), poeCatalogId = Guid.NewGuid() })
        };
        var scope = OperationsCommercialRoutingScope.FromOpening(operation, [new("CUSTOMS_CR", "Aduana Costa Rica")]);
        Assert.AreEqual(origin, scope.Commercial?.Origin);
        Assert.AreEqual(destination, scope.Commercial?.Destination);
        Assert.AreEqual(requiresReview, scope.ReviewReasons.Contains("SERVICE_LOCATION_UNRESOLVED"));
    }

    [TestMethod]
    [DataRow("CIF")]
    [DataRow("CFR")]
    public void ExternalFreightTracksTransitAndContinuesToDirectDestination(string term)
    {
        var quote = Quote(term, "Fcl", "MARITIME", Point("CN"), Point("CR"));
        var result = OperationsCommercialRoutingScope.Resolve(quote);
        Assert.IsFalse(result.RequiresReview);
        Assert.AreEqual("DESTINATION", result.Applicable.Last().Kind);
        Assert.AreEqual("Operaciones Costa Rica", result.Applicable.Last().TeamHint);
        Assert.AreEqual(term == "CIF" ? quote.Poe.Id : quote.Pol.Id, result.OperationalStart!.Id);
        Assert.AreEqual(quote.Poe.Id, result.OperationalEnd!.Id);
        CollectionAssert.Contains(result.NotApplicable, "ORIGIN");
        Assert.AreEqual("TRANSIT", result.Applicable.First().Kind);
    }

    [TestMethod]
    public void LocalDestinationScopeUsesPodWithoutRequiringAnInlandLeg()
    {
        var quote = Quote("CIF", "Fcl", "MARITIME", Point("CN"), Point("CR"), Point("CR"));

        var result = OperationsCommercialRoutingScope.Resolve(quote);

        Assert.IsFalse(result.RequiresReview);
        Assert.AreEqual(quote.Pod!.Id, result.OperationalEnd!.Id);
        Assert.AreEqual(quote.Poe.Id, result.Applicable.Single(stage => stage.Kind == "TRANSIT").End.Id);
    }

    [TestMethod]
    [DataRow("CIF")]
    [DataRow("CFR")]
    public void ExternalFreightWithContractedOnwardTracksTransitAndUsesHub(string term)
    {
        var quote = Quote(term, "Fcl", "MARITIME", Point("CN"), Point("PA"), Point("CR"))
            with { Delivery = true, Inland = true };
        var result = OperationsCommercialRoutingScope.Resolve(quote);
        Assert.AreEqual(term == "CIF" ? quote.Poe.Id : quote.Pol.Id, result.OperationalStart!.Id);
        Assert.AreEqual("HUB", result.Applicable[1].Kind);
        Assert.AreEqual("Operaciones Panamá", result.Applicable[1].TeamHint);
        Assert.AreEqual(quote.Pod!.Id, result.OperationalEnd!.Id);
        Assert.IsFalse(result.Applicable.Any(x => x.Kind == "ORIGIN"));
        Assert.AreEqual(quote.Pol.Id, result.Commercial!.Pol.Id);
    }

    [TestMethod]
    [DataRow("EXW", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("FCA", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("FAS", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("FOB", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("CIP", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("DAP", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("DPU", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("DDP", "Fcl", "MARITIME", "CN", "CR", OperationsOriginRouting.FclTeam)]
    [DataRow("CPT", "Fcl", "MARITIME", "CR", "CN", OperationsOriginRouting.CostaRicaOriginTeam)]
    [DataRow("CPT", "AirConsol", "AIR", "CR", "HN", OperationsOriginRouting.CostaRicaOriginTeam)]
    [DataRow("CPT", "Ftl", "ROAD", "CR", "HN", OperationsOriginRouting.CentralAmericaTeam)]
    [DataRow("CPT", "Ltl", "ROAD", "CR", "PA", OperationsOriginRouting.CentralAmericaTeam)]
    public void OriginUsesCoverageAndTransportNotIncotermAlone(string term, string mode, string transport,
        string from, string to, string expectedTeam)
    {
        var quote = Quote(term, mode, transport, Point(from), Point(to)) with
            { OperationType = from == "CR" ? "Export" : "Import", International = true, Origin = true, Pickup = term == "EXW" };
        var result = OperationsCommercialRoutingScope.Resolve(quote);
        Assert.AreEqual(expectedTeam, result.Applicable.First().TeamHint);
        Assert.AreEqual(quote.Pol.Id, result.OperationalStart!.Id);
        Assert.AreEqual(transport == "MARITIME" ? "Tránsito" : expectedTeam,
            result.Applicable.Single(x => x.Kind == "TRANSIT").TeamHint);
        Assert.AreEqual(term == "EXW", result.Commercial!.Pickup);
    }

    [TestMethod]
    public void NoHubsInventedFromCommercialRouteOrMissingHistoricalEvidence()
    {
        var quote = Quote("CIF", "Fcl", "MARITIME", Point("CN"), Point("PA"), Point("HN"));
        var result = OperationsCommercialRoutingScope.Resolve(quote);
        Assert.IsTrue(result.RequiresReview);
        Assert.IsFalse(result.Applicable.Any(x => x.Kind is "HUB" or "REGIONAL"));
        Assert.IsEmpty(result.NotApplicable);
        Assert.IsTrue(OperationsCommercialRoutingScope.ReadAcceptedSnapshot("{}").RequiresReview);
        Assert.IsTrue(OperationsCommercialRoutingScope.ReadAcceptedSnapshot("not-json").RequiresReview);
    }

    [TestMethod]
    public void ReadsAdditiveWireContractWithoutMutatingQuote()
    {
        var quote = Quote("CIF", "Fcl", "MARITIME", Point("CN"), Point("CR"));
        var json = JsonSerializer.Serialize(new { schemaVersion = 1, commercialRoutingScope = quote },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var result = OperationsCommercialRoutingScope.ReadAcceptedSnapshot(json);
        Assert.IsFalse(result.RequiresReview);
        Assert.AreEqual(quote.Pol, result.Commercial!.Pol);
        Assert.AreEqual("DESTINATION", result.Applicable.Last().Kind);
        Assert.IsTrue(OperationsCommercialRoutingScope.Resolve(quote with { SchemaVersion = 99 }).RequiresReview);
    }
}
