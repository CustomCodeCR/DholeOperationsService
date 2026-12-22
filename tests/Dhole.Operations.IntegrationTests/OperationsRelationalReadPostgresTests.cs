using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRelationalReadPostgresTests
{
    [TestMethod]
    public async Task MatchedReadUsesProjectionButDisabledStaleAndPartialFallBack()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var db = new OperationsDbContext(options);
        await db.Database.MigrateAsync();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "LCL", 1, 2m,
                Guid.NewGuid(), "CN", "CR"), CancellationToken.None);
        var c = await db.Cases.SingleAsync(x => x.Id == created.Id);
        var line = new OperationsCargoDetail.Line(Guid.NewGuid(), null, null, null, "Synthetic cargo",
            null, "BOX", "Box", 2, new OperationsCargoDetail.Measurement(12.3456789m,"KG"), null,
            new OperationsCargoDetail.Measurement(0.125m,"CBM",true),
            new OperationsCargoDetail.Dimensions(10,20,30,"CM"), false);
        var cargo=JsonSerializer.Serialize(new OperationsCargoDetail.Detail("LCL",6000,[line],
            new DateTimeOffset(2026,12,22,12,0,0,TimeSpan.FromHours(-6)),Guid.NewGuid()));
        const string opening="""{"shipmentType":"LCL","pol":"Origin"}""";
        await using (var tx=await db.Database.BeginTransactionAsync())
        {
            c.CargoDetailJson=cargo; c.OpeningDataJson=opening; c.Version++;
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_cargo_relational({c.Id},CAST({cargo} AS jsonb))");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_opening_relational({c.Id},CAST({opening} AS jsonb))");
            await tx.CommitAsync();
        }
        var disabled=await OperationsRelationalRead.CargoAsync(db,c.Id,c.Version,cargo,false,CancellationToken.None);
        Assert.IsFalse(disabled.UsedRelational);
        Assert.AreEqual(cargo,disabled.Payload);
        var matched=await OperationsRelationalRead.CargoAsync(db,c.Id,c.Version,cargo,true,CancellationToken.None);
        Assert.IsTrue(matched.UsedRelational);
        Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(cargo),JsonNode.Parse(matched.Payload!)));
        var matchedOpening=await OperationsRelationalRead.OpeningAsync(db,c.Id,c.Version,opening,true,CancellationToken.None);
        Assert.IsTrue(matchedOpening.UsedRelational);
        var staleVersion=await OperationsRelationalRead.CargoAsync(db,c.Id,c.Version-1,cargo,true,CancellationToken.None);
        Assert.IsFalse(staleVersion.UsedRelational);
        var mismatchedSource=await OperationsRelationalRead.CargoAsync(db,c.Id,c.Version,"{}",true,CancellationToken.None);
        Assert.IsFalse(mismatchedSource.UsedRelational);
        const string partial="""{"shipmentType":"LCL","originDetails":{"future":"preserve"}}""";
        await using (var tx=await db.Database.BeginTransactionAsync())
        {
            c.OpeningDataJson=partial; c.Version++;
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT operations.sync_opening_relational({c.Id},CAST({partial} AS jsonb))");
            await tx.CommitAsync();
        }
        var partialRead=await OperationsRelationalRead.OpeningAsync(db,c.Id,c.Version,partial,true,CancellationToken.None);
        Assert.IsFalse(partialRead.UsedRelational);
        Assert.AreEqual(partial,partialRead.Payload);
    }
}
