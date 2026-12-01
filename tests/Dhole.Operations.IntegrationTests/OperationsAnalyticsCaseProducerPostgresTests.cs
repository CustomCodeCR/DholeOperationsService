using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsAnalyticsCaseProducerPostgresTests
{
    [TestMethod]
    public async Task OutboxAndCaseShareTransactionAndVersions()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!)
            .AddInterceptors(new OperationsAnalyticsCaseInterceptor()).Options;
        var item = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", ModalityCode = "FCL"
        };
        var firstId = OperationsAnalyticsCaseEvent.Create(item).EventId;
        Guid secondId;
        await using (var db = new OperationsDbContext(options))
        {
            await db.Database.MigrateAsync();
            await using var tx = await db.Database.BeginTransactionAsync();
            db.Cases.Add(item);
            await db.SaveChangesAsync();
            Assert.IsTrue(await db.OutboxMessages.AnyAsync(x => x.EventId == firstId));
            item.Status = "COMPLETED";
            item.Version++;
            item.UpdatedAtUtc = DateTimeOffset.UtcNow;
            secondId = OperationsAnalyticsCaseEvent.Create(item).EventId;
            await db.SaveChangesAsync();
            Assert.IsTrue(await db.OutboxMessages.AnyAsync(x => x.EventId == secondId));
            await db.SaveChangesAsync();
            Assert.AreEqual(2, await db.OutboxMessages.CountAsync(x => x.EventId == firstId || x.EventId == secondId));
            item.Status = "PENDING_VALIDATION";
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => { await db.SaveChangesAsync(); });
            await tx.RollbackAsync();
        }
        await using var check = new OperationsDbContext(options);
        Assert.IsFalse(await check.Cases.AnyAsync(x => x.Id == item.Id));
        Assert.IsFalse(await check.OutboxMessages.AnyAsync(x => x.EventId == firstId || x.EventId == secondId));
    }
}
