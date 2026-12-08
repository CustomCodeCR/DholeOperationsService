using Dhole.Operations.Domain.Services;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsChecklistPolicyTests
{
    [TestMethod]
    public void RulesDependOnShipmentServiceAndConfirmedSpecialConditions()
    {
        var rules = OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","LCL","CR","{\"transportType\":\"MARITIME\",\"isImo\":true,\"overweight\":false,\"stackable\":false}",[new("PICKUP","Recolecta")]);
        var codes = rules.Select(r => r.Code).ToArray();
        CollectionAssert.Contains(codes,"CONSOLIDATION"); CollectionAssert.Contains(codes,"PICKUP");
        CollectionAssert.Contains(codes,"IMO"); CollectionAssert.Contains(codes,"NON_STACKABLE");
        CollectionAssert.DoesNotContain(codes,"OVERWEIGHT"); CollectionAssert.DoesNotContain(codes,"EQUIPMENT");
    }
    [TestMethod]
    public void OriginChecklistDistinguishesUsaFclAirAndMexicoRoad()
    {
        string[] Codes(string shipment, string country, string json) =>
            OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN",shipment,"CR",json,[],country).Select(r => r.Code).ToArray();
        var fcl = Codes("FCL","CN","{\"transportType\":\"MARITIME\"}");
        CollectionAssert.Contains(fcl,"ORIGIN_2027_VGM");
        CollectionAssert.DoesNotContain(fcl,"ORIGIN_2027_FLIGHT");
        CollectionAssert.DoesNotContain(fcl,"PICKUP");
        var usa = Codes("LCL","US","{\"transportType\":\"MARITIME\",\"incoterm\":\"EXW\"}");
        CollectionAssert.Contains(usa,"ORIGIN_2027_USA_RECEIPT");
        CollectionAssert.Contains(usa,"ORIGIN_2027_USA_PRO");
        CollectionAssert.DoesNotContain(usa,"ORIGIN_2027_VGM");
        var air = Codes("AIR","US","{\"transportType\":\"AIR\"}");
        CollectionAssert.Contains(air,"ORIGIN_2027_FLIGHT");
        CollectionAssert.DoesNotContain(air,"ORIGIN_BOOKING");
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
        Assert.AreEqual(docs.Length - 1, assigned.Length);
        CollectionAssert.DoesNotContain(assigned.Select(r => r.Code).ToArray(),"DOC_2027_SEA_DRAFT");
        Assert.AreEqual(0, OperationsChecklistPolicy.UnregisteredRules(true,["COMPLETED"],[],docs).Length);
        Assert.AreEqual(0, OperationsChecklistPolicy.UnregisteredRules(true,["SKIPPED"],[],docs).Length);
        Assert.AreEqual(0, OperationsChecklistPolicy.UnregisteredRules(false,[],[],docs).Length);
    }
    [TestMethod]
    public void BookingRequiresAnExplicitAuditedStatusNotJustAnyStatusChange()
    {
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"ORIGIN_COORDINATION\"}"));
        Assert.IsTrue(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"BOOKING_READY\"}"));
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Weight,"operations.case.updated",null));
    }
}
