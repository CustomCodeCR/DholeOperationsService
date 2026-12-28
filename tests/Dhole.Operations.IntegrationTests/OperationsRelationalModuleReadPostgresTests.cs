using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRelationalModuleReadPostgresTests
{
    private static void Matched(OperationsRelationalRead.Result result, string original)
    {
        Assert.IsTrue(result.UsedRelational, result.State);
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(original),JsonNode.Parse(result.Payload!)));
    }

    [TestMethod]
    public async Task ModuleReadsCheckSourceOwnerVersionAndTransactionBoundary()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var c = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", OriginCountryCode = "CN", DestinationCountryCode = "CR",
            ModalityCode = "FCL", Status = "ACTIVE", OpeningDataJson = "{}"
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
        await using (var tx=await db.Database.BeginTransactionAsync())
        {
            db.AddRange(c,stage,draft,roadDraft,houseBill,leg);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_transit_relational({stage.Id},CAST({transit} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_destination_relational({stage.Id},CAST({destination} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_road_draft_relational({c.Id},CAST({road} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_house_bill_relational({c.Id},CAST({hbl} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_manual_draft_relational({draft.Id},CAST({manual} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_leg_destination_relational({leg.Id},'draft',CAST({legDraft} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_leg_destination_relational({leg.Id},'execution',CAST({legExecution} AS jsonb))");
            Matched(await OperationsRelationalRead.HouseBillAsync(db,c.Id,houseBill.Version,hbl,true,ct),hbl);
            Assert.AreEqual("transaction-legacy",(await OperationsRelationalRead.TransitAsync(db,c.Id,stage.Id,stage.Version,transit,true,ct)).State);
            await tx.CommitAsync();
        }
        Matched(await OperationsRelationalRead.TransitAsync(db,c.Id,stage.Id,stage.Version,transit,true,ct),transit);
        Matched(await OperationsRelationalRead.DestinationAsync(db,c.Id,stage.Id,stage.Version,destination,true,ct),destination);
        Matched(await OperationsRelationalRead.RoadDraftAsync(db,c.Id,roadDraft.Version,road,true,ct),road);
        Matched(await OperationsRelationalRead.HouseBillAsync(db,c.Id,houseBill.Version,hbl,true,ct),hbl);
        Matched(await OperationsRelationalRead.ManualDraftAsync(db,c.CompanyId,c.CreatedBy,draft.Id,draft.Version,manual,true,ct),manual);
        Matched(await OperationsRelationalRead.LegDestinationAsync(db,c.Id,leg.Id,leg.Version,false,legDraft,true,ct),legDraft);
        Matched(await OperationsRelationalRead.LegDestinationAsync(db,c.Id,leg.Id,leg.Version,true,legExecution,true,ct),legExecution);
        Assert.IsFalse((await OperationsRelationalRead.TransitAsync(db,Guid.NewGuid(),stage.Id,stage.Version,transit,true,ct)).UsedRelational);
        Assert.IsFalse((await OperationsRelationalRead.DestinationAsync(db,c.Id,stage.Id,stage.Version+1,destination,true,ct)).UsedRelational);
        Assert.IsFalse((await OperationsRelationalRead.ManualDraftAsync(db,c.CompanyId,Guid.NewGuid(),draft.Id,draft.Version,manual,true,ct)).UsedRelational);
        Assert.IsFalse((await OperationsRelationalRead.LegDestinationAsync(db,c.Id,leg.Id,leg.Version,true,legDraft,true,ct)).UsedRelational);
        Assert.AreEqual("disabled",(await OperationsRelationalRead.RoadDraftAsync(db,c.Id,roadDraft.Version,road,false,ct)).State);
        await using (var tx=await db.Database.BeginTransactionAsync())
        {
            draft.PayloadJson=partial; draft.Version++;
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_manual_draft_relational({draft.Id},CAST({partial} AS jsonb))");
            await tx.CommitAsync();
        }
        var fallback=await OperationsRelationalRead.ManualDraftAsync(db,c.CompanyId,c.CreatedBy,draft.Id,draft.Version,partial,true,ct);
        Assert.IsFalse(fallback.UsedRelational);
        Assert.AreEqual(partial,fallback.Payload);
    }
}
