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
    public void BookingRequiresAnExplicitAuditedStatusNotJustAnyStatusChange()
    {
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"ORIGIN_COORDINATION\"}"));
        Assert.IsTrue(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Booking,"operations.origin.status.changed","{\"status\":\"BOOKING_READY\"}"));
        Assert.IsFalse(OperationsChecklistPolicy.MatchesEvidence(OperationsChecklistPolicy.Weight,"operations.case.updated",null));
    }
}
