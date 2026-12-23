using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Relational;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
[DoNotParallelize]
public sealed class OperationsRelationalAuthorityPostgresTests
{
    [TestMethod]
    public async Task EveryOperationalPayloadUsesDirectRelationalPersistenceAndHistoricColumnsStayFrozen()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["OperationsRelational:AuthorityEnabled"]="true"
        }).Build();
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options,configuration);
        await db.Database.MigrateAsync();
        await using var tx=await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE operations.operations_relational_authority_settings SET enabled=true;
            UPDATE operations.cargo_relational_settings SET dual_write=false;
            UPDATE operations.opening_relational_settings SET dual_write=false;
            UPDATE operations.transit_relational_settings SET dual_write=false;
            UPDATE operations.destination_relational_settings SET dual_write=false;
            UPDATE operations.leg_destination_relational_settings SET dual_write=false;
            UPDATE operations.equipment_weights_relational_settings SET dual_write=false;
            UPDATE operations.house_bill_relational_settings SET dual_write=false;
            UPDATE operations.road_draft_relational_settings SET dual_write=false;
            UPDATE operations.manual_draft_relational_settings SET dual_write=false;
            UPDATE operations.review_relational_settings SET dual_write=false;
            """);
        var c = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", OriginCountryCode = "CN", DestinationCountryCode = "CR",
            ModalityCode = "FCL", Status = "ACTIVE", OpeningDataJson = """{"clientName":"Original"}""", CargoDetailJson = """{"Modality":"FCL","AirFactor":167,"ConfirmedAtUtc":null,"ConfirmedBy":null,"Lines":[]}"""
        };
        const string transit = """{"Observations":[],"LegacyEta":null}""";
        const string destination = """{"final:cr":{"fields":{"CUSTOMS_STATUS":"DONE"},"units":[],"savedAt":"2026-12-22T15:00:00Z","validated":true,"labels":null,"tax":null}}""";
        const string road = """{"issuer":"Own","payment":"Collect","currency":"USD","internationalFreight":23.45,"lines":[],"reviewedFields":{},"ocrSourceVersionIds":[]}""";
        const string hbl = """{"forwardingAgent":"A","thcAmount":23.45}""";
        const string manual = """{"version":2,"step":3}""";
        const string partial = """{"version":2,"form":{"future":"preserve"}}""";
        const string legDraft = """{"ProfileId":"00000000-0000-0000-0000-000000000041","ProfileVersion":7,"fields":{"CUSTOM_DEFINED_1":"draft"}}""";
        const string legExecution = """{"ProfileId":"00000000-0000-0000-0000-000000000041","ProfileVersion":7,"fields":{"CUSTOM_DEFINED_1":"completed"},"evidence":"receipt","completedBy":"00000000-0000-0000-0000-000000000032","completedAtUtc":"2026-12-22T09:00:00-06:00"}""";
        var stage = new OperationsCaseStage { CaseId=c.Id, DepartmentCode="TRANSITO", Status="IN_PROGRESS", TransitTrackingJson=transit, DestinationCommonJson=destination };
        var draft = new OperationsManualOpeningDraft { CompanyId=c.CompanyId, CreatedBy=c.CreatedBy, PayloadJson=manual };
        var roadDraft = new OperationsRoadDocumentDraft { CaseId=c.Id, PayloadJson=road, UpdatedBy=c.CreatedBy };
        var houseBill = new OperationsHouseBillDraft { CaseId=c.Id, PayloadJson=hbl, UpdatedBy=c.CreatedBy };
        var leg = new OperationsItineraryLeg { CaseId=c.Id, PlanRequestId=Guid.NewGuid(), Sequence=1, TransportCode="MARITIME",
            FromLocationId=Guid.NewGuid(), ToLocationId=Guid.NewGuid(), FromLabel="Origin", ToLabel="Destination",
            FromCountryCode="CN", ToCountryCode="CR", TransitStageId=stage.Id, DestinationKind="NONE",
            CreatedBy=c.CreatedBy, DestinationDraftJson=legDraft, DestinationExecutionJson=legExecution };

        var equipment=new OperationsCaseEquipmentLine { CaseId=c.Id, EquipmentTypeId=Guid.NewGuid(), EquipmentCode="40", EquipmentName="40",Quantity=1,UnitWeightsKgJson="[1]" };
        var review=new OperationsQuoteDiscrepancyReview { CaseId=c.Id,QuoteId=Guid.NewGuid(),AcceptedOptionId=Guid.NewGuid(),RequestedBy=c.CreatedBy,CommercialRevision=1,Fingerprint="test",DifferencesJson="[]" };
        db.AddRange(c,stage,draft,roadDraft,houseBill,leg,equipment,review);
        await db.SaveChangesAsync();
        var oldCargo=c.CargoDetailJson;
        var oldOpening=c.OpeningDataJson;
        c.OpeningDataJson="""{"clientName":"Edited","sharedScheduleCargoCutoffAt":"2026-12-23","customerChangeBaseline":{"accountId":"original","accountName":"Original","divisionId":null,"divisionName":null}}""";
        c.CargoDetailJson=oldCargo!.Replace("167","168");
        c.Version++;
        stage.TransitTrackingJson="""{"Observations":[],"LegacyEta":null,"LegacyArrivalAt":null}""";
        stage.DestinationCommonJson=destination.Replace("DONE","PENDING");
        stage.Version++;
        draft.PayloadJson=manual.Replace("3","4"); draft.Version++;
        roadDraft.PayloadJson=road.Replace("23.45","24.45"); roadDraft.Version++;
        houseBill.PayloadJson=hbl.Replace("23.45","24.45"); houseBill.Version++;
        leg.DestinationDraftJson=legDraft.Replace("draft","changed");
        leg.DestinationExecutionJson=legExecution.Replace("receipt","updated");
        leg.Version++;
        equipment.UnitWeightsKgJson="[2,null,2]";
        review.DifferencesJson="""[{"Field":"test"}]""";
        await db.SaveChangesAsync();
        var e=await db.Set<RelationalCaseOpeningExtensions>().AsNoTracking().SingleAsync(x=>x.CaseId==c.Id);
        Assert.AreEqual("Edited",e.ClientName);
        Assert.AreEqual("2026-12-23",e.SharedScheduleCargoCutoffAt);
        Assert.AreEqual("Original",e.BaselineAccountName);
        Assert.AreEqual(168m,(await db.Set<RelationalCaseCargoDetails>().AsNoTracking().SingleAsync(x=>x.CaseId==c.Id)).AirFactor);
        static void Equal(string? expected,string? actual) =>
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(expected!),JsonNode.Parse(actual!)));
        var fresh=await db.Cases.AsNoTracking().SingleAsync(x=>x.Id==c.Id);
        Equal(c.OpeningDataJson,fresh.OpeningDataJson); Equal(c.CargoDetailJson,fresh.CargoDetailJson);
        var currentStage=await db.CaseStages.AsNoTracking().SingleAsync(x=>x.Id==stage.Id);
        Equal(stage.TransitTrackingJson,currentStage.TransitTrackingJson); Equal(stage.DestinationCommonJson,currentStage.DestinationCommonJson);
        var currentLeg=await db.ItineraryLegs.AsNoTracking().SingleAsync(x=>x.Id==leg.Id);
        Equal(leg.DestinationDraftJson,currentLeg.DestinationDraftJson); Equal(leg.DestinationExecutionJson,currentLeg.DestinationExecutionJson);
        Equal(draft.PayloadJson,(await db.ManualOpeningDrafts.AsNoTracking().SingleAsync(x=>x.Id==draft.Id)).PayloadJson);
        Equal(roadDraft.PayloadJson,(await db.RoadDocumentDrafts.AsNoTracking().SingleAsync(x=>x.CaseId==c.Id)).PayloadJson);
        Equal(houseBill.PayloadJson,(await db.HouseBillDrafts.AsNoTracking().SingleAsync(x=>x.CaseId==c.Id)).PayloadJson);
        Equal(equipment.UnitWeightsKgJson,(await db.CaseEquipmentLines.AsNoTracking().SingleAsync(x=>x.Id==equipment.Id)).UnitWeightsKgJson);
        Equal(review.DifferencesJson,(await db.QuoteDiscrepancyReviews.AsNoTracking().SingleAsync(x=>x.Id==review.Id)).DifferencesJson);
        Equal(oldOpening,await db.Database.SqlQuery<string>($"SELECT opening_data_json::text AS \"Value\" FROM operations.operations_cases WHERE id={c.Id}").SingleAsync());
        Equal(oldCargo,await db.Database.SqlQuery<string>($"SELECT cargo_detail_json::text AS \"Value\" FROM operations.operations_cases WHERE id={c.Id}").SingleAsync());
        Equal(hbl,await db.Database.SqlQuery<string>($"SELECT payload_json::text AS \"Value\" FROM operations.operations_house_bill_drafts WHERE case_id={c.Id}").SingleAsync());
        // Unsupported shape must be atomic, retaining the previous typed rows and historic source.
        var last=fresh.OpeningDataJson; c.OpeningDataJson="""{"futureUnknown":{"x":1}}"""; c.Version++;
        await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(async ()=>await db.SaveChangesAsync());
        Equal(last,(await db.Cases.AsNoTracking().SingleAsync(x=>x.Id==c.Id)).OpeningDataJson);
        await tx.RollbackAsync();
    }
}
