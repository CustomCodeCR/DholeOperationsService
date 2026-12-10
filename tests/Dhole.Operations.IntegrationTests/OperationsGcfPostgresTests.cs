using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsGcfPostgresTests
{
    private static OperationsDbContext NewDb()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        return new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
    }

    [TestMethod]
    public async Task ConcurrentChildrenUseIndependentCountryCountersAndNeverRecycle()
    {
        await using (var db = NewDb()) await db.Database.MigrateAsync();
        var masterId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var now = new DateTimeOffset(2071, 12, 31, 23, 0, 0, TimeSpan.Zero);
        async Task<string> Allocate(Guid id, string country)
        {
            await using var db = NewDb();
            await using var tx = await db.Database.BeginTransactionAsync();
            var reference = await OperationsGcfStore.EnsureChildAsync(db, masterId, country, id, actor, now, default);
            await tx.CommitAsync();
            return reference.Code;
        }
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var children = await Task.WhenAll(ids.Select(id => Allocate(id, "HN")));
        Assert.AreEqual(6, children.Distinct().Count());
        var master = children[0].Split("-HN-")[0];
        CollectionAssert.AreEquivalent(Enumerable.Range(1, 6).Select(n => master + "-HN-" + n).ToArray(), children);
        Assert.AreEqual(children[0], await Allocate(ids[0], "HN"));
        Assert.AreEqual(master + "-GT-1", await Allocate(ids[0], "GT"));
        Assert.AreEqual(master + "-HN-7", await Allocate(ids[0], "HN"));
        await using var verify = NewDb();
        Assert.AreEqual(1, await verify.GcfReferences.CountAsync(x => x.Code == master));
        Assert.AreEqual(1, await verify.GcfReferences.CountAsync(x => x.Code == children[0] && x.RetiredAtUtc != null));
    }

    [TestMethod]
    public async Task ManualAndAnnualCountersShareUniquenessAndCanBeConfigured()
    {
        await using var db = NewDb();
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid();
        var now = new DateTimeOffset(2072, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var next = await OperationsGcfStore.ReadNextAsync(db, 2072, default);
        var target = next + 100;
        Assert.AreEqual(target, await OperationsGcfStore.ConfigureNextAsync(db, 2072, target, next, actor, "test migration", default));
        var reserved = OperationsGcfPolicy.Root(2072, target);
        Assert.IsNotNull(await OperationsGcfStore.AssignManualAsync(db, Guid.NewGuid(), reserved, actor, now, default));
        Assert.IsNull(await OperationsGcfStore.AssignManualAsync(db, Guid.NewGuid(), reserved.ToLowerInvariant(), actor, now, default));
        var individual = await OperationsGcfStore.EnsureIndividualAsync(db, Guid.NewGuid(), actor, now, default);
        Assert.AreEqual(OperationsGcfPolicy.Root(2072, target + 1), individual.Code);
        Assert.IsNull(await OperationsGcfStore.ConfigureNextAsync(db, 2072, target, target + 2, actor, "no reuse", default));
        await tx.RollbackAsync();
    }
}
