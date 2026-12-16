using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsGcfHistoryPostgresTests
{
    [TestMethod]
    public async Task HistoricalAndLegacyReferencesAreSearchableButCaseVisibilityIsNeverExpanded()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var handler = new CreateManualCaseHandler(new OperationsCaseStore(db));
        async Task<Guid> Create(Guid companyId) => (await handler.HandleAsync(new CreateManualCaseCommand(companyId,
            Guid.NewGuid(), Guid.NewGuid(), "LTL", 1, 1m, actor), default)).Id;
        var visibleId = await Create(company);
        var hiddenId = await Create(Guid.NewGuid());
        var scheduleId = Guid.NewGuid();
        var now = new DateTimeOffset(2073, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var token = Guid.NewGuid().ToString("N").ToUpperInvariant();
        var old = "GCF-OLD-" + token;
        var hidden = "GCF-HIDDEN-" + token;
        var legacy = "GCF-LEGACY-" + token;
        string child;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            db.ConsolidationSchedules.Add(new OperationsConsolidationSchedule { Id = scheduleId, CompanyId = company,
                Name = "Test " + token, Modality = "LTL", Origin = "CR", Destination = "HN" });
            await db.SaveChangesAsync();
            Assert.IsNotNull(await OperationsGcfStore.AssignManualAsync(db, visibleId, old, actor, now, default));
            Assert.IsNotNull(await OperationsGcfStore.AssignManualAsync(db, hiddenId, hidden, actor, now, default));
            child = (await OperationsGcfStore.EnsureChildAsync(db, scheduleId, "HN", visibleId, actor, now, default)).Code;
            var record = await db.Cases.SingleAsync(c => c.Id == visibleId);
            record.OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new { originDetails = new { gcf = legacy } });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        var authorized = db.Cases.AsNoTracking().Where(c => c.CompanyId == company);
        foreach (var term in new[] { old.ToLowerInvariant(), child, legacy })
        {
            var matched = OperationsGcfReadQuery.MatchingCaseIds(db, OperationsGcfReadQuery.Pattern(term));
            Assert.AreEqual(visibleId, await authorized.Where(c => matched.Contains(c.Id)).Select(c => c.Id).SingleAsync());
        }
        var exactMatches = OperationsGcfReadQuery.MatchingCaseIds(db, OperationsGcfReadQuery.Pattern(old.ToLowerInvariant(), exact: true));
        Assert.AreEqual(visibleId, await authorized.Where(c => exactMatches.Contains(c.Id)).Select(c => c.Id).SingleAsync());
        var hiddenMatches = OperationsGcfReadQuery.MatchingCaseIds(db, OperationsGcfReadQuery.Pattern(hidden));
        Assert.IsFalse(await authorized.AnyAsync(c => hiddenMatches.Contains(c.Id)));
        var history = OperationsGcfReadQuery.Browse(db, authorized, false, company, true, old, 2073, null, "RETIRED", null, null);
        var row = await history.SingleAsync();
        Assert.AreEqual(old, row.Code);
        Assert.AreEqual(visibleId, row.CaseId);
        Assert.AreEqual(actor, row.IssuedBy);
        Assert.AreEqual(actor, row.RetiredBy);
        var hierarchy = await OperationsGcfReadQuery.Browse(db, authorized, false, company, true,
            child.Split("-HN-")[0], 2073, null, null, null, "LTL").ToArrayAsync();
        Assert.HasCount(3, hierarchy);
        Assert.IsTrue(hierarchy.Any(r => r.Code == child && r.Country == "HN" && r.ScheduleId == scheduleId));
        Assert.IsFalse(await OperationsGcfReadQuery.Visible(db, authorized, false, company, true).AnyAsync(r => r.Code == hidden));
    }
}
