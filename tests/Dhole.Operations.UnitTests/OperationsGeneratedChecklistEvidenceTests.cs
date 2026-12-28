using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsGeneratedChecklistEvidenceTests
{
    private static JsonObject Data(string json) => OperationsCargoMeasurements.Parse(json);
    private static bool Match(string code, string action, string? before, string? after, string opening,
        string stage = "READY", OperationsItineraryLeg[]? legs = null, OperationsDocument[]? docs = null) =>
        OperationsGeneratedChecklistEvidence.Matches(code, action, before, after, Data(opening), stage, legs ?? [], docs ?? []);

    [TestMethod]
    public void SharedTrackingRetainsExistingUsaEvidenceAndDoesNotAcceptDeletion()
    {
        const string tracking = """{"tracking":"0001-#A/009"}""";
        Assert.IsTrue(Match("ORIGIN_2027_USA_PRO","operations.tracking-number.updated","{}",tracking,tracking));
        Assert.IsFalse(Match("ORIGIN_2027_USA_PRO","operations.tracking-number.updated",tracking,"""{"tracking":null}""","{}"));
        Assert.IsFalse(Match("ORIGIN_2027_USA_PRO","operations.tracking-number.updated","{}",tracking,"{}"));
    }

    [TestMethod]
    public void OriginRequiresChangedValidatedFieldsAndCurrentValues()
    {
        const string after = """{"cargoReadyDate":"2026-12-10","stackable":false}""";
        Assert.IsTrue(Match("ORIGIN_2027_CRD","operations.origin.details.updated","{}",after,after));
        Assert.IsFalse(Match("ORIGIN_2027_CRD","operations.origin.details.updated",after,after,after));
        Assert.IsFalse(Match("ORIGIN_2027_CRD","operations.origin.details.updated","{}",after,"{}"));
        Assert.IsFalse(Match("ORIGIN_2027_CRD","operations.case.updated","{}",after,after));
        Assert.IsTrue(Match("ORIGIN_2027_STACKABILITY","operations.origin.details.updated","{}",after,after));
        Assert.IsFalse(Match("ORIGIN_2027_STACKABILITY","operations.origin.details.updated","{}","{\"stackable\":null}","{}"));
        Assert.IsFalse(Match("ORIGIN_2027_WAREHOUSE","operations.origin.details.updated","{}",
            """{"warehouseEntryDate":"2026-12-10"}""","""{"warehouseEntryDate":"2026-12-10"}"""));
        Assert.IsTrue(Match("ORIGIN_2027_WAREHOUSE","operations.origin.details.updated","{}",
            """{"warehouseEntryDate":"2026-12-10","warehouseEntryNumber":"WH-123"}""",
            """{"warehouseEntryDate":"2026-12-10","warehouseEntryNumber":"WH-123"}"""));
        Assert.IsFalse(Match("ORIGIN_2027_CONTACT","operations.origin.details.updated","{}",after,after));
    }

    [TestMethod]
    public void OpeningNeedsActualApprovalAndSpaceNeedsBookingEvidence()
    {
        Assert.IsFalse(Match("OPENING_REVIEW","operations.aperture.validation.reviewed",null,"""{"approved":true}""","{}","COMPLETED"));
        Assert.IsFalse(Match("OPENING_REVIEW","operations.aperture.validation.reviewed",null,"""{"approved":false}""","{}","COMPLETED"));
        Assert.IsFalse(Match("OPENING_REVIEW","operations.aperture.validation.reviewed",null,"""{"approved":true}""","{}"));
        Assert.IsTrue(Match("ORIGIN_2027_SPACE","operations.origin.status.changed",null,"""{"status":"BOOKING_READY"}""",
            """{"bookingNumber":"B123","bookingConfirmedDate":"2026-12-10"}"""));
        Assert.IsFalse(Match("ORIGIN_2027_SPACE","operations.origin.status.changed",null,"""{"status":"BOOKING_READY"}""","{}"));
    }

    [TestMethod]
    public void TransitRequiresEstimatesForEveryApplicableLegAndDocumentTypesAreExact()
    {
        var leg = new OperationsItineraryLeg { EstimatedDepartureAtUtc = DateTimeOffset.UtcNow,
            EstimatedArrivalAtUtc = DateTimeOffset.UtcNow.AddDays(1) };
        var after = System.Text.Json.JsonSerializer.Serialize(new { legId = leg.Id });
        Assert.IsTrue(Match("TRANSIT_2027_ESTIMATES","operations.itinerary.estimates.updated",null,after,"{}",legs:[leg]));
        Assert.IsFalse(Match("TRANSIT_2027_ESTIMATES","operations.itinerary.estimates.updated",null,after,"{}",legs:[leg,new()]));
        var doc = new OperationsDocument { DocumentTypeCode = "DRAFT_HBL", AccessClass = OperationsDocumentPolicy.Operational,
            DocumentDepartmentCode = "DOCUMENTACION", Status = "APPROVED" };
        var review = System.Text.Json.JsonSerializer.Serialize(new { documentId = doc.Id, decision = "APPROVED" });
        Assert.IsTrue(Match("DOC_2027_SEA_DRAFT","operations.document.reviewed",null,review,"{}",docs:[doc]));
        doc.Status = "PENDING_REVIEW";
        Assert.IsTrue(Match("DOC_2027_SEA_DRAFT","operations.document.registered",null,review,"{}",docs:[doc]));
        doc.Status = "REJECTED";
        Assert.IsTrue(Match("DOC_2027_SEA_DRAFT","operations.document.reviewed",null,review,"{}",docs:[doc]));
        doc.Status = "REMOVED";
        Assert.IsFalse(Match("DOC_2027_SEA_DRAFT","operations.document.reviewed",null,review,"{}",docs:[doc]));
        doc.Status = "PENDING_REVIEW"; doc.DocumentTypeCode = "GENERATED_ARRIVAL_NOTICE"; doc.DocumentDepartmentCode = "TRANSITO";
        Assert.IsTrue(Match("TRANSIT_2027_ARRIVAL_NOTICE","operations.document.registered",null,review,"{}",docs:[doc]));
    }
    
    [TestMethod]
    public void FtlEquipmentRequiresAuditedUniqueReferencesAndCatalogAllocation()
    {
        const string after = """{"equipment":[{"containerNumber":"F-1"},{"containerNumber":"F-2"}]}""";
        var opening = Data("""{"shipmentType":"FTL","transportType":"ROAD","equipment":[{"quantity":2,"equipmentCatalogId":"d0fd84f7-35db-4d02-bffb-499bedc960a4"}],"equipmentUnits":[{"containerNumber":"F-1"},{"containerNumber":"F-2"}]}""");
        Assert.IsTrue(Match("EQUIPMENT","operations.origin.details.updated","{}",after,opening.ToJsonString()));
        Assert.IsFalse(Match("EQUIPMENT","operations.origin.details.updated",after,after,opening.ToJsonString()));
        opening["shipmentType"] = "FCL";
        Assert.IsFalse(Match("EQUIPMENT","operations.origin.details.updated","{}",after,opening.ToJsonString()));
        opening["shipmentType"] = "FTL";
        opening["equipment"]![0]!["equipmentCatalogId"] = null;
        Assert.IsFalse(Match("EQUIPMENT","operations.origin.details.updated","{}",after,opening.ToJsonString()));
    }

    [TestMethod]
    public void RoadReservationRequiresVerifiedProviderAndConfirmedCapacity()
    {
        const string id = "d0fd84f7-35db-4d02-bffb-499bedc960a4";
        var opening = Data("""{"shipmentType":"FTL","transportType":"ROAD","roadReservationReference":"R-1","roadReservationConfirmedDate":"2026-12-10","roadCapacityConfirmed":true}""");
        opening["roadCarrierId"] = id; opening["roadCarrierReference"] = "Transportista";
        var after = OperationsOriginDetails.ProjectDetails(opening).ToJsonString();
        Assert.IsTrue(Match("ORIGIN_2027_ROAD_CARRIER","operations.origin.details.updated","{}",after,opening.ToJsonString()));
        opening["roadCapacityConfirmed"] = false;
        Assert.IsFalse(Match("ORIGIN_2027_ROAD_CARRIER","operations.origin.details.updated","{}",after,opening.ToJsonString()));
    }

    [TestMethod]
    public void ManualReopenMustMatchTaskAndPendingStatus()
    {
        var id = Guid.NewGuid();
        var reopen = System.Text.Json.JsonSerializer.Serialize(new { Id = id, Status = "PENDING" });
        Assert.IsTrue(OperationsGeneratedChecklistEvidence.IsManualReopen(id,reopen));
        Assert.IsFalse(OperationsGeneratedChecklistEvidence.IsManualReopen(Guid.NewGuid(),reopen));
        Assert.IsFalse(OperationsGeneratedChecklistEvidence.IsManualReopen(id,"invalid"));
    }
}
