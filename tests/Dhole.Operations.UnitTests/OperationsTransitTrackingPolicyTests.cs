using Dhole.Operations.Domain.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace Dhole.Operations.UnitTests;
[TestClass]
public sealed class OperationsTransitTrackingPolicyTests
{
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
        Assert.IsFalse(OperationsTransitTrackingPolicy.Valid("ROAD","IN_TRANSIT","TRACKING","Lugar","",null,now,null,now));
    }
}
