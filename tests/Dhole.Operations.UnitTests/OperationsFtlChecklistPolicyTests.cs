using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsFtlChecklistPolicyTests
{
    [TestMethod]
    public void FtlRulesAreStageSpecificAndDomesticCasesDoNotRequireBorderEvidence()
    {
        var origin = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN", "FTL", "CR", """{"transportType":"ROAD","shipmentType":"FTL"}""", [], "MX");
        Assert.IsTrue(origin.Any(x => x.Code == "ORIGIN_2027_TER_08"));
        Assert.IsFalse(origin.Any(x => x.Code.Contains("TER_10") || x.Code.Contains("TER_12")));
        var transit = OperationsChecklistPolicy.Rules("TRANSITO","FTL","CR","{}",[],"MX",["ROAD"]);
        Assert.IsTrue(transit.Any(x => x.Code == "TRANSIT_2027_TER_10"));
        var domestic = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","FTL","US","{}",[],"US");
        Assert.IsFalse(domestic.Any(x => x.Code == "ORIGIN_2027_TER_08"));
        var ltl = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","LTL","CR","{}",[],"MX");
        Assert.IsTrue(ltl.Any(x => x.Code == "ORIGIN_2027_TER_01"));
        Assert.IsTrue(ltl.Any(x => x.Code == "CONSOLIDATION" && x.Title.StartsWith("TER-05")));
        Assert.IsFalse(ltl.Any(x => x.Code == "EQUIPMENT"));
        Assert.AreEqual(ltl.Length, ltl.Select(x => x.Code).Distinct().Count());
    }

    [TestMethod]
    public void ContractedPickupAndDeliveryRequireTheirCanonicalAddresses()
    {
        var data = JsonNode.Parse("""{"shipmentType":"FTL","transportType":"ROAD","polCatalogId":"d0fd84f7-35db-4d02-bffb-499bedc960a4","poeCatalogId":"7a4dab32-f1be-4902-9e67-ce47fa553454","pol":"Origen","poe":"Destino","incoterm":"EXW","services":["Entrega"],"roadRouteConfirmed":true}""")!.AsObject();
        Assert.IsFalse(OperationsFtlChecklistPolicy.RouteReady(data));
        data["pickupAddress"] = "Dirección de origen";
        Assert.IsFalse(OperationsFtlChecklistPolicy.RouteReady(data));
        data["destinationAddress"] = "Dirección de entrega";
        Assert.IsTrue(OperationsFtlChecklistPolicy.RouteReady(data));
    }

    [TestMethod]
    public void LtlConsolidationUsesManualReferenceForOwnAndExternalLoads()
    {
        var data = JsonNode.Parse("""{"shipmentType":"LTL","warehouseId":"d0fd84f7-35db-4d02-bffb-499bedc960a4","warehouseEntryNumber":"WHS-1","warehouseEntryDate":"2026-12-01","actualConsolidationDate":"2026-12-02","warehouseReceivedPackageCount":3,"packageCount":3,"consolidationType":"OWN"}""")!.AsObject();
        Assert.IsFalse(OperationsFtlChecklistPolicy.ConsolidationReady(data));
        data["consolidationReference"] = "LTL-001";
        Assert.IsTrue(OperationsFtlChecklistPolicy.ConsolidationReady(data));
        data["consolidationType"] = "EXTERNAL";
        Assert.IsFalse(OperationsFtlChecklistPolicy.ConsolidationReady(data));
        data["externalConsolidationReference"] = "EXT-001";
        Assert.IsTrue(OperationsFtlChecklistPolicy.ConsolidationReady(data));
    }

    [TestMethod]
    public void DepartureAndEvidenceCannotBeCompletedByAnEmptyCheckbox()
    {
        var data = new JsonObject();
        Assert.IsFalse(OperationsFtlChecklistPolicy.DepartureReady(data));
        data["actualLoadingDate"] = "2026-12-01";
        data["tracking"] = "F123";
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureReady(data));
        Assert.IsFalse(OperationsFtlChecklistPolicy.ValidEvidence("TRANSIT_2027_TER_10", "Crossing", null));
        Assert.IsTrue(OperationsFtlChecklistPolicy.ValidEvidence("TRANSIT_2027_TER_10", "Crossing", "2020-01-01"));
        Assert.IsFalse(OperationsFtlChecklistPolicy.ValidEvidence("ORIGIN_2027_TER_07", " ", null));
    }
}
