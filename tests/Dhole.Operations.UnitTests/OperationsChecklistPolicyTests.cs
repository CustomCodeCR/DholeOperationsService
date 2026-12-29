using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsChecklistPolicyTests
{
    [TestMethod]
    public void AirReceiptOnlyRequiresPickupAndWarehouseWhenApplicable()
    {
        var data = OperationsCargoMeasurements.Parse("""{"airCargoReceivedDate":"2020-01-03","incoterm":"DAP"}""");
        const string receipt = "ORIGIN_2027_AER_01";
        Assert.IsTrue(OperationsAirChecklistPolicy.CurrentFacts(receipt, data, [], []));
        OperationsChecklistPolicy.Service[] services = [new("PICKUP", "Recolección"), new("WAREHOUSE", "WHS")];
        Assert.IsFalse(OperationsAirChecklistPolicy.CurrentFacts(receipt, data, [], services));
        data["actualPickupDate"] = "2020-01-02";
        Assert.IsFalse(OperationsAirChecklistPolicy.CurrentFacts(receipt, data, [], services));
        data["warehouseEntryDate"] = "2020-01-03";
        Assert.IsTrue(OperationsAirChecklistPolicy.CurrentFacts(receipt, data, [], services));
    }

    [TestMethod]
    public void AirCutoffsAcceptStoredCalendarDatesAndSharedOffsetTimestamps()
    {
        var data = OperationsCargoMeasurements.Parse("""
            {"etm":"2020-01-03","eta":"2020-01-04","sharedScheduleDocumentCutoffAt":"2020-01-01T14:30-06:00",
             "sharedScheduleCargoCutoffAt":"2020-01-02T21:30:00Z","terminalDeliveredAt":"2020-01-03T00:00:00Z"}
            """);
        const string cutoff = "ORIGIN_2027_CUTOFF";
        Assert.IsTrue(OperationsAirChecklistPolicy.CurrentFacts(cutoff, data, [], []));
        data["sharedScheduleCargoCutoffAt"] = "2020-01-02T21:30:00";
        Assert.IsFalse(OperationsAirChecklistPolicy.CurrentFacts(cutoff, data, [], []));
        Assert.IsFalse(OperationsAirChecklistPolicy.NeedsEvidence(OperationsAirChecklistPolicy.DocumentReview));
    }

    [TestMethod]
    [DataRow("FCL","MARITIME")]
    [DataRow("LCL","MARITIME")]
    [DataRow("FTL","ROAD")]
    [DataRow("LTL","ROAD")]
    [DataRow("AIR","AIR")]
    [DataRow("AIRCONSOL","AIR")]
    public void RetiredRulesNeverGenerateOrBlockAcrossModes(string shipment, string transport)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { shipmentType = shipment, transportType = transport, incoterm = "EXW" });
        var rules = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN",shipment,"CR",json,[new("PICKUP","Recolecta")],"GT");
        Assert.IsFalse(rules.Any(r => OperationsChecklistPolicy.IsRetiredRule(r.Code)));
        var restored = rules.Where(r => OperationsChecklistPolicy.IsRecoveredOriginRule(r.Code)).ToArray();
        if (transport == "ROAD")
        {
            CollectionAssert.Contains(restored.Select(r => r.Code).ToArray(), "ORIGIN_2027_TER_04");
            CollectionAssert.Contains(restored.Select(r => r.Code).ToArray(), "ORIGIN_DEPARTURE");
            Assert.IsTrue(restored.All(r => !OperationsChecklistPolicy.IsBlockingRule(r.Code)));
        }
        else Assert.IsEmpty(restored);
        Assert.IsTrue(OperationsChecklistPolicy.RetiredRuleCodes.All(code => !OperationsChecklistPolicy.IsBlockingRule(code)));
        var oldRules = OperationsChecklistPolicy.RetiredRuleCodes.Select(code => new OperationsChecklistPolicy.Rule(code,code)).ToArray();
        var oldTasks = oldRules.Select(rule => new Dhole.Operations.Domain.Models.OperationsCaseTask { RuleCode = rule.Code, IsBlocking = true }).ToArray();
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending(oldRules,oldTasks));
        Assert.IsEmpty(OperationsChecklistPolicy.UnregisteredRules(true,[],[],oldRules));
    }
    [TestMethod]
    public void RulesDependOnShipmentServiceAndConfirmedSpecialConditions()
    {
        var rules = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","LCL","CR","{\"transportType\":\"MARITIME\",\"isImo\":true,\"overweight\":false,\"stackable\":false}",[new("PICKUP","Recolecta")]);
        var codes = rules.Select(r => r.Code).ToArray();
        CollectionAssert.DoesNotContain(codes,"CONSOLIDATION"); CollectionAssert.DoesNotContain(codes,"PICKUP");
        CollectionAssert.Contains(codes,"IMO"); CollectionAssert.Contains(codes,"NON_STACKABLE");
        CollectionAssert.DoesNotContain(codes,"OVERWEIGHT"); CollectionAssert.DoesNotContain(codes,"EQUIPMENT");
    }
    [TestMethod]
    public void OriginChecklistDistinguishesUsaFclAirAndMexicoRoad()
    {
        string[] Codes(string shipment, string country, string json, params OperationsChecklistPolicy.Service[] services) =>
            OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN",shipment,"CR",json,services,country).Select(r => r.Code).ToArray();
        var fcl = Codes("FCL","CN","{\"transportType\":\"MARITIME\"}");
        CollectionAssert.Contains(fcl,"ORIGIN_2027_VGM");
        CollectionAssert.DoesNotContain(fcl,"ORIGIN_2027_FLIGHT");
        CollectionAssert.DoesNotContain(fcl,"PICKUP");
        var usa = Codes("LCL","US","{\"transportType\":\"MARITIME\",\"incoterm\":\"EXW\"}", new OperationsChecklistPolicy.Service("PICKUP", "Recolección"));
        CollectionAssert.Contains(usa,"ORIGIN_2027_USA_RECEIPT");
        CollectionAssert.Contains(usa,"ORIGIN_2027_USA_PRO");
        CollectionAssert.DoesNotContain(usa,"ORIGIN_2027_VGM");
        var air = Codes("AIR","US","{\"transportType\":\"AIR\"}");
        CollectionAssert.Contains(air,"ORIGIN_2027_FLIGHT");
        CollectionAssert.DoesNotContain(air,"ORIGIN_BOOKING");
        CollectionAssert.DoesNotContain(air,"ORIGIN_2027_USA_PRO");
        CollectionAssert.DoesNotContain(air,"ORIGIN_2027_VGM");
        var ltl = Codes("LTL","MX","{\"transportType\":\"ROAD\",\"incoterm\":\"FCA\"}");
        CollectionAssert.Contains(ltl,"ORIGIN_2027_ROAD_CARRIER");
        CollectionAssert.Contains(ltl,"ORIGIN_2027_LCL_CHARGEABLE_WEIGHT");
        CollectionAssert.DoesNotContain(ltl,"PICKUP");
        CollectionAssert.DoesNotContain(ltl,"ORIGIN_2027_USA_RECEIPT");
        Assert.AreEqual(ltl.Length,ltl.Distinct().Count());
    }
    [TestMethod]
    public void OpeningTransitAndDocumentationUseDistinctApplicableRules()
    {
        string[] Codes(string department,string shipment,string json,string[]? legs = null) =>
            OperationsChecklistPolicy.Rules(department,shipment,"CR",json,[new("FREIGHT","Flete")],"MX",legs).Select(r => r.Code).ToArray();
        var opening = Codes("APERTURAS","FCL","{}");
        CollectionAssert.Contains(opening,"OPENING_2027_INITIAL_DOCS");
        CollectionAssert.Contains(opening,"OPENING_2027_DIGITAL_FILE");
        CollectionAssert.Contains(opening,"SERVICE:FREIGHT");
        CollectionAssert.DoesNotContain(opening,"DOC_2027_SEA_DRAFT");
        var transit = Codes("TRANSITO","FCL","{\"transportType\":\"MULTIMODAL\"}",["MARITIME","ROAD"]);
        CollectionAssert.Contains(transit,"TRANSIT_TRACKING");
        CollectionAssert.Contains(transit,"TRANSIT_2027_BIMODAL_BOOKING");
        CollectionAssert.Contains(transit,"TRANSIT_2027_CONNECTIONS");
        CollectionAssert.DoesNotContain(Codes("TRANSITO","AIR","{}"),"TRANSIT_2027_ROLLOVERS");
        CollectionAssert.DoesNotContain(Codes("TRANSITO","FCL","{\"transportType\":\"MULTIMODAL\"}"),"TRANSIT_2027_BIMODAL_BOOKING");
        var air = Codes("DOCUMENTACION","AIR","{}");
        CollectionAssert.Contains(air,"DOC_2027_AIR_DRAFT");
        CollectionAssert.DoesNotContain(air,"DOC_2027_SEA_RELEASE");
        CollectionAssert.DoesNotContain(air,"DOC_2027_ROAD_DRAFT");
        var road = Codes("DOCUMENTACION","LTL","{}");
        CollectionAssert.Contains(road,"DOC_2027_ROAD_DRAFT");
        CollectionAssert.DoesNotContain(road,"DOC_2027_AIR_DRAFT");
        var multi = Codes("DOCUMENTACION","FCL","{\"transportType\":\"MULTIMODAL\"}",["MARITIME","ROAD"]);
        CollectionAssert.Contains(multi,"DOC_2027_SEA_DRAFT");
        CollectionAssert.Contains(multi,"DOC_2027_ROAD_DRAFT");
        CollectionAssert.DoesNotContain(multi,"DOC_2027_AIR_DRAFT");
        var unknown = Codes("DOCUMENTACION","FCL","{\"transportType\":\"MULTIMODAL\"}");
        CollectionAssert.DoesNotContain(unknown,"DOC_2027_SEA_DRAFT");
        Assert.AreEqual(multi.Length,multi.Distinct().Count());
    }
    [TestMethod]
    public void FutureDepartmentShowsApplicablePlanWithoutInventingPersistedTasks()
    {
        var docs = OperationsChecklistPolicy.Rules("DOCUMENTACION","FCL","CR","{\"transportType\":\"MARITIME\"}",[],"CN");
        var future = OperationsChecklistPolicy.UnregisteredRules(true,[],[],docs);
        CollectionAssert.Contains(future.Select(r => r.Code).ToArray(),"DOC_2027_SEA_DRAFT");
        CollectionAssert.DoesNotContain(future.Select(r => r.Code).ToArray(),"DOC_2027_AIR_DRAFT");
        var transit = OperationsChecklistPolicy.Rules("TRANSITO","FCL","CR","{\"transportType\":\"MARITIME\"}",[],"CN");
        CollectionAssert.Contains(OperationsChecklistPolicy.UnregisteredRules(true,[],[],transit).Select(r => r.Code).ToArray(),"TRANSIT_TRACKING");
        var assigned = OperationsChecklistPolicy.UnregisteredRules(true,["READY"],["DOC_2027_SEA_DRAFT",null],docs);
        Assert.HasCount(docs.Length - 1, assigned);
        CollectionAssert.DoesNotContain(assigned.Select(r => r.Code).ToArray(),"DOC_2027_SEA_DRAFT");
        Assert.IsEmpty(OperationsChecklistPolicy.UnregisteredRules(true,["COMPLETED"],[],docs));
        Assert.IsEmpty(OperationsChecklistPolicy.UnregisteredRules(true,["SKIPPED"],[],docs));
        Assert.IsEmpty(OperationsChecklistPolicy.UnregisteredRules(false,[],[],docs));
    }
    [TestMethod]
    public void BookingRequiresAnExplicitAuditedStatusNotJustAnyStatusChange()
    {
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"ORIGIN_COORDINATION\"}"));
        Assert.IsTrue(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"BOOKING_READY\"}"));
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Weight,"operations.case.updated",null));
    }
    [TestMethod]
    public void OriginRulesUseAssignedTeamAndContractedPickupNotGenericCapacity()
    {
        string[] Codes(string mode, string json, string team, params OperationsChecklistPolicy.Service[] services) =>
            OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN", mode, "CR", json, services, "CN", null, team).Select(r => r.Code).ToArray();
        var own = Codes("LCL", """{"incoterm":"FOB","consolidationType":"OWN"}""", OperationsOriginRouting.LclAirTeam);
        CollectionAssert.DoesNotContain(own, "ORIGIN_2027_LCL_CAPACITY");
        CollectionAssert.DoesNotContain(own, "PICKUP");
        CollectionAssert.Contains(own, "ORIGIN_2027_ORIGIN_DOCUMENTS");
        var usa = Codes("LCL", """{"incoterm":"EXW"}""", OperationsOriginRouting.UnitedStatesTeam);
        CollectionAssert.DoesNotContain(usa, "PICKUP");
        CollectionAssert.DoesNotContain(usa, "ORIGIN_2027_USA_PRO");
        CollectionAssert.DoesNotContain(usa, "ORIGIN_2027_USA_POD");
        var fca = Codes("LCL", """{"incoterm":"FCA"}""", OperationsOriginRouting.UnitedStatesTeam);
        CollectionAssert.DoesNotContain(fca, "ORIGIN_2027_USA_PRO");
        var road = Codes("FTL", """{"incoterm":"FCA"}""", OperationsOriginRouting.FtlTeam);
        CollectionAssert.DoesNotContain(road, "ORIGIN_2027_TER_03");
        CollectionAssert.DoesNotContain(road, "LAND_DOCS");
        CollectionAssert.Contains(road, "ORIGIN_2027_TER_07");
        var air = Codes("AIR", """{"incoterm":"FCA"}""", OperationsOriginRouting.LclAirTeam);
        CollectionAssert.DoesNotContain(air, "ORIGIN_2027_AER_11");
        CollectionAssert.Contains(air, "ORIGIN_2027_AER_01");
    }
    [TestMethod]
    public void MaritimeDocumentReferencesAreConditional()
    {
        var data = System.Text.Json.Nodes.JsonNode.Parse("""{"shipmentType":"LCL","consolidationType":"OWN","hblNumber":"H1"}""")!.AsObject();
        Assert.IsFalse(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_ORIGIN_DOCUMENTS","LCL",data,DateTimeOffset.UtcNow));
        data["mblNumber"] = "M1";
        Assert.IsTrue(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_ORIGIN_DOCUMENTS","LCL",data,DateTimeOffset.UtcNow));
        data["mblNumber"] = null;
        data["consolidationType"] = "EXTERNAL";
        Assert.IsTrue(OperationsMaritimeChecklistPolicy.CurrentFacts("ORIGIN_2027_ORIGIN_DOCUMENTS","LCL",data,DateTimeOffset.UtcNow));
    }
    [TestMethod]
    [DataRow("FTL")]
    [DataRow("LTL")]
    public void RoadCutoffRuleUsesRecordedFactsWithoutBlockingLegacyCases(string mode)
    {
        var noCutoff = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN",mode,"CR", """{"transportType":"ROAD"}""",[], "GT");
        Assert.IsFalse(noCutoff.Any(r => r.Code == "ORIGIN_2027_CUTOFF"));
        var withCutoff = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN",mode,"CR", """{"transportType":"ROAD","cargoCutoffAt":"2026-12-20T15:30-06:00"}""",[], "GT");
        Assert.IsTrue(withCutoff.Any(r => r.Code == "ORIGIN_2027_CUTOFF"));
        Assert.IsTrue(OperationsFtlChecklistPolicy.CurrentFacts("ORIGIN_2027_CUTOFF", OperationsCargoMeasurements.Parse("""{"cargoCutoffAt":"2026-12-20T15:30-06:00"}"""), []));
    }
}
