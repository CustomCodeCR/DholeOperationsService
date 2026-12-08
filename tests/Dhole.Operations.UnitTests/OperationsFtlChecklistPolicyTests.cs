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
        Assert.IsFalse(OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","LTL","CR","{}",[],"MX").Any(x => x.Code.Contains("TER_")));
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
