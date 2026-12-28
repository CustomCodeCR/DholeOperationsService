using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRelationalCargoWritePostgresTests
{
    [TestMethod]
    public async Task RelationalFirstRequiresDualWriteVersionAndTransactionAndRollsBackLossyWrites()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct=CancellationToken.None;
        var created=await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"LCL",1,2m,Guid.NewGuid(),"CN","CR"),ct);
        var c=await db.Cases.SingleAsync(x=>x.Id==created.Id,ct);
        var original=c.CargoDetailJson;
        var oldVersion=c.Version;
        var next=JsonSerializer.Serialize(new OperationsCargoDetail.Detail("LCL",6000,[]));
        Assert.IsNull(await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion,original,next,ct));
        await using (var tx=await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE operations.cargo_relational_settings SET dual_write=false",ct);
            Assert.IsNull(await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion,original,next,ct));
            await db.Database.ExecuteSqlRawAsync("UPDATE operations.cargo_relational_settings SET dual_write=true",ct);
            Assert.IsNull(await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion+1,original,next,ct));
            Assert.IsNull(await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion,original,"{}",ct));
            Assert.AreEqual(original,(await db.Cases.AsNoTracking().SingleAsync(x=>x.Id==c.Id,ct)).CargoDetailJson);
            var projected=await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion,original,next,ct);
            Assert.IsNotNull(projected);
            Assert.IsTrue(JsonNode.DeepEquals(JsonNode.Parse(next),JsonNode.Parse(projected)));
            await tx.RollbackAsync(ct);
        }
        Assert.AreEqual(original,(await db.Cases.AsNoTracking().SingleAsync(x=>x.Id==c.Id,ct)).CargoDetailJson);
        await using (var tx=await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE operations.cargo_relational_settings SET dual_write=true",ct);
            var projected=await OperationsRelationalCargoWrite.PrepareAsync(db,c.Id,oldVersion,original,next,ct);
            Assert.IsNotNull(projected);
            c.CargoDetailJson=projected;
            c.Version++;
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlRawAsync("UPDATE operations.cargo_relational_settings SET dual_write=false",ct);
            await tx.CommitAsync(ct);
        }
        var matched=await OperationsRelationalRead.CargoAsync(db,c.Id,c.Version,c.CargoDetailJson,true,ct);
        Assert.IsTrue(matched.UsedRelational);
        Assert.AreEqual(oldVersion+1,c.Version);
    }
}
