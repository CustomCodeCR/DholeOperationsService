using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsTransitTrackingPolicyTests
{
    [TestMethod]
    public void DirectTransportOwnershipDoesNotInventLegsOrAssignSeaToOrigin()
    {
        Assert.IsTrue(OperationsTransportOwnership.DirectNonMaritime("ROAD", []));
        Assert.IsTrue(OperationsTransportOwnership.DirectNonMaritime("AIR", []));
        Assert.IsFalse(OperationsTransportOwnership.DirectNonMaritime("MARITIME", []));
        Assert.IsFalse(OperationsTransportOwnership.DirectNonMaritime("MULTIMODAL", ["MARITIME", "ROAD"]));
        Assert.IsFalse(OperationsTransportOwnership.DirectNonMaritime("ROAD", ["ROAD"]));
        var operation = new Dhole.Operations.Domain.Models.OperationsCase { ModalityCode = "FTL", OriginCountryCode = "CR", DestinationCountryCode = "GT", OpeningDataJson = """{"transportType":"ROAD"}""" };
        Assert.AreEqual(OperationsOriginRouting.CentralAmericaTeam, OperationsTransportOwnership.ResponsibleOriginTeam(operation));
    }
    [TestMethod]
    public void CaseLevelDatesAndTrackingRemainValidBeforeConnectionPlanning()
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new Dhole.Operations.Domain.Models.OperationsCase {
            ModalityCode = "FCL", OriginCountryCode = "CN", DestinationCountryCode = "CR",
            OpeningDataJson = """{"transportType":"MARITIME","poeCatalogId":"A","podCatalogId":"B","etm":"2026-12-04","eta":"2027-01-02"}"""
        };
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var departure = now.AddDays(-1);
        var tracking = new TransitTracking([new(Guid.NewGuid(),"IN_TRANSIT","",now,null,"TRACKING","",null,Guid.NewGuid())]);
        bool Fact(string rule, TransitTracking data, Dhole.Operations.Domain.Models.OperationsItineraryLeg[] legs) =>
            OperationsTransitTrackingPolicy.CurrentChecklistFact(rule,operation,opening,data,true,departure,legs,[],now);
        Assert.IsFalse(OperationsTransitTrackingPolicy.IsDirectRoute(operation));
        Assert.IsTrue(Fact("TRANSIT_2027_ESTIMATES", tracking, []));
        Assert.IsTrue(Fact("TRANSIT_2027_ITINERARY", tracking, []));
        Assert.IsFalse(Fact("TRANSIT_2027_ITINERARY", new TransitTracking([]), []));
        Assert.IsFalse(Fact("TRANSIT_2027_ESTIMATES", tracking, [new()]));
        Assert.IsFalse(Fact("TRANSIT_2027_DESTINATION_HANDOVER", tracking, []));
    }
    [TestMethod]
    public void MultimodalEstimatesAcceptVerifiedCompletedLegWithoutHistoricalEstimates()
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new Dhole.Operations.Domain.Models.OperationsCase();
        var first = new Dhole.Operations.Domain.Models.OperationsItineraryLeg {
            Status = "COMPLETED", Sequence = 1, ActualDepartureAtUtc = now.AddDays(-10), ActualArrivalAtUtc = now.AddDays(-7)
        };
        var second = new Dhole.Operations.Domain.Models.OperationsItineraryLeg {
            Status = "DRAFT", Sequence = 2, EstimatedDepartureAtUtc = now.AddDays(1), EstimatedArrivalAtUtc = now.AddDays(2)
        };
        bool Valid() => OperationsTransitTrackingPolicy.CurrentChecklistFact("TRANSIT_2027_ESTIMATES", operation,
            new System.Text.Json.Nodes.JsonObject(), new TransitTracking([]), true, first.ActualDepartureAtUtc, [first, second], [], now);
        Assert.IsTrue(Valid());
        Assert.IsNull(first.EstimatedDepartureAtUtc);
        Assert.IsNull(first.EstimatedArrivalAtUtc);
        second.EstimatedArrivalAtUtc = null;
        Assert.IsFalse(Valid());
        second.Status = "CANCELLED";
        Assert.IsTrue(Valid());
        first.ActualArrivalAtUtc = now.AddDays(1);
        Assert.IsFalse(Valid());
        first.ActualArrivalAtUtc = now.AddDays(-11);
        Assert.IsFalse(Valid());
        first.ActualArrivalAtUtc = null;
        Assert.IsFalse(Valid());
    }
    [TestMethod]
    public void OriginReceiptRequiresCompletedStageAndActualNonFutureDeparture()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(OperationsTransitTrackingPolicy.OriginReceived(true, now.AddDays(-1), now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.OriginReceived(false, now.AddDays(-1), now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.OriginReceived(true, null, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.OriginReceived(true, now.AddDays(1), now));
        Assert.IsTrue(OperationsTransitTrackingPolicy.FactManaged("TRANSIT_2027_DESTINATION_HANDOVER"));
        Assert.IsFalse(OperationsTransitTrackingPolicy.FactManaged("TRANSIT_TRACKING"));
        Assert.IsTrue(OperationsGeneratedChecklistEvidence.Supports("TRANSIT_TRACKING"));
    }
    [TestMethod]
    public void DomesticFinalRoadBelongsToDestinationBeforeAndAfterPortArrival()
    {
        var now = DateTimeOffset.UtcNow;
        var transit = Guid.NewGuid(); var final = Guid.NewGuid(); var port = Guid.NewGuid(); var operation = Guid.NewGuid();
        var entry = new Dhole.Operations.Domain.Models.OperationsItineraryLeg {
            CaseId = operation, Sequence = 1, TransitStageId = transit, TransportCode = "MARITIME",
            FromCountryCode = "CN", ToCountryCode = "CR", FromLocationId = Guid.NewGuid(), ToLocationId = port
        };
        var road = new Dhole.Operations.Domain.Models.OperationsItineraryLeg {
            CaseId = operation, Sequence = 2, TransitStageId = transit, TransportCode = "ROAD",
            FromCountryCode = "CR", ToCountryCode = "CR", FromLocationId = port, ToLocationId = Guid.NewGuid(),
            DestinationKind = "FINAL", DestinationStageId = final
        };
        var route = new[] { entry, road };
        Assert.AreEqual(final, OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(road, route, false, now));
        Assert.AreEqual("COSTA_RICA", OperationsPanamaHandoffPolicy.EffectiveOwnerDepartment(road, route, false, now));
        Assert.AreEqual(transit, OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(entry, route, false, now));
        CollectionAssert.AreEqual(new[] { "MARITIME" }, OperationsPanamaHandoffPolicy.ChecklistTransports("TRANSITO", route));
        entry.Status = "COMPLETED"; entry.ActualDepartureAtUtc = now.AddDays(-5); entry.ActualArrivalAtUtc = now.AddDays(-1);
        Assert.AreEqual(final, OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(road, route, false, now));
        road.FromLocationId = Guid.NewGuid();
        Assert.IsNull(OperationsPanamaHandoffPolicy.LocalDelivery(route));
        Assert.AreEqual(transit, OperationsPanamaHandoffPolicy.EffectiveOwnerStageId(road, route, false, now));
    }
    [TestMethod]
    public void DirectArrivalRequiresRealDepartureAndNoLegs()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(OperationsTransitTrackingPolicy.CanConfirmLegacyArrival("ROAD", false, now.AddDays(-1), null, now, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.CanConfirmLegacyArrival("AIR", false, null, null, now, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.CanConfirmLegacyArrival("ROAD", true, now.AddDays(-1), null, now, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.CanConfirmLegacyArrival("MULTIMODAL", false, now.AddDays(-1), null, now, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.CanConfirmLegacyArrival("ROAD", false, now.AddDays(-1), null, now.AddMinutes(1), now));
    }
    [TestMethod]
    public void OriginReviewTracksOperationalFactsNotRoutineEta()
    {
        var opening = System.Text.Json.Nodes.JsonNode.Parse("""{"pol":"Shanghai","poe":"Limon","pod":"Limon","departureVessel":"A","departureVoyage":"1","equipmentUnits":[{"containerNumber":"ABC"}],"eta":"2026-12-30"}""")!.AsObject();
        var hash = OperationsTransitTrackingPolicy.OriginFingerprint(opening);
        var review = new TransitOriginReview(hash, DateTimeOffset.UtcNow, Guid.NewGuid(), null);
        opening["eta"] = "2026-12-31";
        Assert.IsTrue(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, opening));
        opening["departureVoyage"] = "2";
        Assert.IsFalse(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, opening));
    }
    [TestMethod]
    public void OriginReviewInvalidatesWhenLinkedConsolidationIdentityChanges()
    {
        foreach (var field in new[] { "consolidationId", "sharedItineraryId" })
        {
            var opening = new System.Text.Json.Nodes.JsonObject
            {
                ["consolidationType"] = "OWN", ["consolidationReference"] = "MISMO NOMBRE",
                [field] = Guid.NewGuid().ToString("D"), ["eta"] = "2026-12-30"
            };
            var review = new TransitOriginReview(OperationsTransitTrackingPolicy.OriginFingerprint(opening), DateTimeOffset.UtcNow, Guid.NewGuid(), null);
            opening["eta"] = "2026-12-31";
            Assert.IsTrue(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, opening));
            opening[field] = Guid.NewGuid().ToString("D");
            Assert.IsFalse(OperationsTransitTrackingPolicy.ReviewIsCurrent(review, opening));
        }
    }
    [TestMethod]
    public void ArrivalNoticeNeverBlocksButRealRequirementsStillDo()
    {
        var notice = new Dhole.Operations.Domain.Models.OperationsCaseTask { RuleCode = "TRANSIT_2027_ARRIVAL_NOTICE", Status = "PENDING", IsBlocking = true };
        var rules = new[] { new OperationsChecklistPolicy.Rule("TRANSIT_2027_ARRIVAL_NOTICE", "Aviso"), new OperationsChecklistPolicy.Rule("TRANSIT_2027_ORIGIN_REVIEW", "Origen") };
        CollectionAssert.AreEqual(new[] { "TRANSIT_2027_ORIGIN_REVIEW" }, OperationsStageChecklistPolicy.Pending(rules, new[] { notice }));
        Assert.IsEmpty(OperationsStageChecklistPolicy.Pending(rules.Take(1), Array.Empty<Dhole.Operations.Domain.Models.OperationsCaseTask>()));
        Assert.IsFalse(OperationsChecklistPolicy.IsBlockingRule(notice.RuleCode));
    }
    [TestMethod]
    public void OriginReviewChecklistAppliesToMaritimeOnly()
    {
        var maritime = OperationsChecklistPolicy.Rules("TRANSITO", "FCL", "CR", """{"transportType":"MARITIME"}""", []);
        var road = OperationsChecklistPolicy.Rules("TRANSITO", "FTL", "CR", """{"transportType":"ROAD"}""", []);
        Assert.IsTrue(maritime.Any(r => r.Code == "TRANSIT_2027_ORIGIN_REVIEW"));
        Assert.IsEmpty(road);
        Assert.IsEmpty(OperationsChecklistPolicy.Rules("TRANSITO", "AIR", "CR", """{"transportType":"AIR"}""", []));
    }
    [TestMethod]
    public void RoutineMaritimeTrackingIsValidChecklistEvidence()
    {
        var maritime = System.Text.Json.Nodes.JsonNode.Parse("""{"transportType":"MARITIME"}""")!.AsObject();
        var road = System.Text.Json.Nodes.JsonNode.Parse("""{"transportType":"ROAD"}""")!.AsObject();
        const string evidence = """{"Kind":"TRACKING","Status":"IN_TRANSIT","Location":"","Detail":""}""";
        Assert.IsTrue(OperationsGeneratedChecklistEvidence.Matches("TRANSIT_TRACKING", "operations.transit.tracking.recorded", null, evidence, maritime, "IN_PROGRESS", [], []));
        Assert.IsFalse(OperationsGeneratedChecklistEvidence.Matches("TRANSIT_TRACKING", "operations.transit.tracking.recorded", null, evidence, road, "IN_PROGRESS", [], []));
    }
    [TestMethod]
    public void MaritimeRoutineTrackingDoesNotRequireLocationOrObservations()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("MARITIME", "IN_TRANSIT", "TRACKING", "", "", null, now, null, now));
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("MARITIME", "DELAYED", "TRACKING", "", "", null, now, null, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("MARITIME", "DELAYED", "INCIDENT", "", "", null, now, null, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("MARITIME", "IN_TRANSIT", "TRACKING", null, "", null, now, null, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("MARITIME", "IN_TRANSIT", "TRACKING", new string('x', 251), "", null, now, null, now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("ROAD", "IN_TRANSIT", "TRACKING", "", "", null, now, null, now));
    }
    [TestMethod]
    public void BorderAndVehicleChangesAreRoadOnlyAndEvidenceIsRequired()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("ROAD","AT_BORDER","BORDER","Peñas Blancas","Cruce registrado",null,now,null,now));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("AIR","AT_BORDER","BORDER","Peñas Blancas","Cruce registrado",null,now,null,now));
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("ROAD","IN_TRANSIT","TRACKING","Lugar","",null,now,null,now));
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("ROAD","IN_TRANSIT","TRACKING","","Observación",null,now,null,now));
        Assert.IsTrue(OperationsTransitTrackingPolicy.Valid("AIR","IN_TRANSIT","TRACKING","","",null,now,null,now,independentChange:true));
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("ROAD","AT_BORDER","BORDER","Lugar","",null,now,null,now));
    }
    [TestMethod]
    public void PersistedRouteAndTrackingCompleteDataTasksNotMovementOrHandoff()
    {
        var now = DateTimeOffset.UtcNow;
        var operation = new Dhole.Operations.Domain.Models.OperationsCase();
        var leg = new Dhole.Operations.Domain.Models.OperationsItineraryLeg {
            Sequence = 1, FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), TransportCode = "MARITIME"
        };
        var tracking = new TransitTracking([new(Guid.NewGuid(),"IN_TRANSIT","",now,null,"TRACKING","",null,Guid.NewGuid())]);
        bool Fact(string rule, TransitTracking data) => OperationsTransitTrackingPolicy.CurrentChecklistFact(rule, operation,
            new System.Text.Json.Nodes.JsonObject(), data, false, null, [leg], [], now);
        Assert.IsTrue(Fact("TRANSIT_2027_ITINERARY", new TransitTracking([])));
        Assert.IsTrue(Fact("TRANSIT_TRACKING", tracking));
        Assert.IsFalse(Fact("TRANSIT_TRACKING", new TransitTracking([])));
        Assert.IsFalse(Fact("TRANSIT_2027_DESTINATION_HANDOVER", tracking));
        Assert.IsNull(leg.ActualDepartureAtUtc);
        Assert.IsNull(leg.ActualArrivalAtUtc);
        leg.ToLocationId = leg.FromLocationId;
        Assert.IsFalse(Fact("TRANSIT_2027_ITINERARY", new TransitTracking([])));
    }
}
