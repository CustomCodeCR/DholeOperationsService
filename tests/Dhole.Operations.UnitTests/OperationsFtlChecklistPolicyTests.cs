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
        Assert.IsTrue(ltl.Any(x => x.Code == "CONSOLIDATION"));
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
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureReady(data));
        Assert.IsTrue(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_DEPARTURE", data, []));
        data["consolidationType"] = "EXTERNAL";
        Assert.IsFalse(OperationsFtlChecklistPolicy.ConsolidationReady(data));
        Assert.IsFalse(OperationsFtlChecklistPolicy.DepartureReady(data));
        data["externalConsolidationReference"] = "EXT-001";
        Assert.IsTrue(OperationsFtlChecklistPolicy.ConsolidationReady(data));
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureReady(data));
    }

    [TestMethod]
    public void ActualLtlDepartureDoesNotRequireRetiredWarehouseAndConsolidationChecklist()
    {
        var sparse = new JsonObject { ["shipmentType"] = "LTL" };
        Assert.IsFalse(OperationsFtlChecklistPolicy.ConsolidationReady(sparse));
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureCommandReady("LTL", sparse));
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureCommandReady("LTL", new JsonObject()));
        Assert.IsFalse(OperationsFtlChecklistPolicy.DepartureCommandReady("FTL", new JsonObject()));
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureCommandReady("FTL", new JsonObject { ["actualLoadingDate"] = "2026-12-01" }));
    }

    [TestMethod]
    public void LtlMeasurementsIgnoreMissingAndHistoricalPartialDimensions()
    {
        var data = JsonNode.Parse("""{"shipmentType":"LTL","actualWeightKg":185.5,"volumeValue":2.07,"volumeUnit":"CBM","packageCount":1,"cargoDescription":"Carga","stackable":true,"isImo":false}""")!.AsObject();
        Assert.IsTrue(OperationsFtlChecklistPolicy.MeasurementsReady(data));
        data["cargoLengthCm"] = 10;
        Assert.IsTrue(OperationsFtlChecklistPolicy.MeasurementsReady(data));
        data.Remove("actualWeightKg");
        Assert.IsFalse(OperationsFtlChecklistPolicy.MeasurementsReady(data));
    }

    [TestMethod]
    public void DepartureAndEvidenceCannotBeCompletedByAnEmptyCheckbox()
    {
        var data = new JsonObject();
        Assert.IsFalse(OperationsFtlChecklistPolicy.DepartureReady(data));
        data["actualLoadingDate"] = "2026-12-01";
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureReady(data), "Tracking is optional.");
        data["tracking"] = "F123";
        Assert.IsTrue(OperationsFtlChecklistPolicy.DepartureReady(data));
        Assert.IsFalse(OperationsFtlChecklistPolicy.ValidEvidence("TRANSIT_2027_TER_10", "Crossing", null));
        Assert.IsTrue(OperationsFtlChecklistPolicy.ValidEvidence("TRANSIT_2027_TER_10", "Crossing", "2020-01-01"));
        Assert.IsTrue(OperationsFtlChecklistPolicy.ValidEvidence("ORIGIN_2027_TER_07", null, null));
        Assert.IsTrue(OperationsFtlChecklistPolicy.AutomaticOnly("ORIGIN_2027_TER_07"));
        Assert.IsFalse(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_07", data, []));
    }
    [TestMethod]
    public void FtlEvaluatesEachTrailerAndSeparatesLoadingFromActualDeparture()
    {
        var data = JsonNode.Parse("""
            {"shipmentType":"FTL","actualLoadingDate":"2020-01-01","etm":"2020-01-01","equipmentUnits":[
                {"equipmentType":"53","containerNumber":"TRA1900","sealNumber":"CR003017816","equipmentLoadedDate":"2020-01-01","packageCount":892,"weightValue":8462,"weightUnit":"KG","volumeValue":12,"volumeUnit":"CBM"},
                {"equipmentType":"53","containerNumber":"TRA1901","sealNumber":"CR003017817","equipmentLoadedDate":"2020-01-01","packageCount":10,"weightValue":50,"weightUnit":"KG","volumeValue":1,"volumeUnit":"CBM"}
            ]}
            """)!.AsObject();
        Assert.IsTrue(OperationsFtlChecklistPolicy.EquipmentReady(data));
        Assert.IsTrue(OperationsFtlChecklistPolicy.MeasurementsReady(data));
        CollectionAssert.AreEqual(new[] { "Confirmar la fecha real de salida" },
            OperationsFtlChecklistPolicy.MissingFacts("ORIGIN_DEPARTURE", data, [], false));
        Assert.IsEmpty(OperationsFtlChecklistPolicy.MissingFacts("ORIGIN_DEPARTURE", data, [], true));
        data["equipmentUnits"]![1]!["sealNumber"] = null;
        data["equipmentUnits"]![1]!["equipmentLoadedDate"] = null;
        Assert.IsTrue(OperationsFtlChecklistPolicy.EquipmentReady(data));
        CollectionAssert.AreEqual(new[] { "TRA1901: registrar fecha real de cargue" },
            OperationsFtlChecklistPolicy.MissingFacts("ORIGIN_DEPARTURE", data, [], true));
        data["equipmentUnits"]![1]!["volumeValue"] = null;
        CollectionAssert.AreEqual(new[] { "TRA1901: registrar volumen positivo (CBM o CFT)" },
            OperationsFtlChecklistPolicy.MissingFacts("ORIGIN_2027_TER_04", data, [], false));
    }

    [TestMethod]
    public void RoadCoordinationRequiresActualDatesNotModalEvidence()
    {
        var data = JsonNode.Parse("""{"shipmentType":"FTL","incoterm":"DAP","roadWaybillNumber":"BOL","invoiceReference":"INV","roadDocumentsSentDate":"2020-01-01","roadBorderDate":"2020-01-01"}""")!.AsObject();
        var docs = new[] { "ROAD_WAYBILL", "COMMERCIAL_INVOICE", "PACKING_LIST" }.Select(type => new Dhole.Operations.Domain.Models.OperationsDocument { DocumentTypeCode = type, AccessClass = OperationsDocumentPolicy.Operational, Status = "APPROVED" }).ToArray();
        Assert.IsTrue(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_07", data, []));
        data["roadDocumentsSentDate"] = "2999-01-01";
        Assert.IsFalse(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_07", data, docs));
        Assert.IsFalse(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_08", data, docs));
        data["roadExportConfirmedDate"] = "2020-01-01";
        Assert.IsTrue(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_08", data, docs));
        data["incoterm"] = "EXW"; data.Remove("roadExportConfirmedDate");
        Assert.IsTrue(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_08", data, docs));
        data["services"] = new JsonArray(JsonValue.Create("Despacho de exportación"));
        Assert.IsFalse(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_TER_08", data, docs));
        Assert.IsTrue(OperationsFtlChecklistPolicy.AutomaticOnly("ORIGIN_2027_TER_08"));
        Assert.IsFalse(OperationsFtlChecklistPolicy.NeedsEvidence("ORIGIN_2027_TER_08"));
    }
}
