using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsPricingIdtraModeTests
{
    [TestMethod]
    public void AliasesAndLegacyAirAreCompatibleWithoutConflatingSea()
    {
        foreach (var number in new[] { "13107", "999.13107", "IDTRA999.13107" })
        {
            Assert.IsTrue(OperationsCaseStore.TryPricingIdtraSearchNumber(number, out var sequence));
            Assert.AreEqual(13107L, sequence);
        }
        Assert.AreEqual("AIR", OperationsPricingIdtraMode.Canonical("AirConsol"));
        Assert.AreEqual("AIR", OperationsPricingIdtraMode.ForCase(new OperationsCase { ModalityCode = "LCL", OpeningDataJson = "{\"transportType\":\"AIR\"}" }));
        Assert.AreEqual("LCL", OperationsPricingIdtraMode.ForCase(new OperationsCase { ModalityCode = "LCL", OpeningDataJson = "{\"transportType\":\"MARITIME\"}" }));
    }

    [TestMethod]
    public void CandidateQueryTranslatesToPostgresJsonb()
    {
        using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql("Host=localhost;Database=operations;Username=unused;Password=unused").Options);
        var sql = OperationsPricingIdtraMode.Filter(db.Cases, "AIR").ToQueryString();
        StringAssert.Contains(sql, "@>");
        StringAssert.Contains(sql, "AIRCONSOL");
    }

    [TestMethod]
    public async Task PostgresCandidateSearchSeparatesAirAndSeaWithinCompanyAndAccount()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var account = Guid.NewGuid(); var actor = Guid.NewGuid();
        OperationsCase Case(string mode, string transport, Guid owner, Guid client, string type) => new()
        {
            CompanyId = owner, AccountId = client, ExecutiveUserId = actor, CreatedBy = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = mode, OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new { transportType = transport }),
            ApertureType = type
        };
        var air = Case("AIR", "AIR", company, account, "AUTOMATIC");
        var legacy = Case("LCL", "AIR", company, account, "MANUAL");
        var sea = Case("LCL", "MARITIME", company, account, "MANUAL");
        var foreign = Case("AIR", "AIR", Guid.NewGuid(), account, "MANUAL");
        var wrongAccount = Case("AIR", "AIR", company, Guid.NewGuid(), "MANUAL");
        db.Cases.AddRange(air, legacy, sea, foreign, wrongAccount);
        await db.SaveChangesAsync();
        var scoped = db.Cases.Where(c => c.CompanyId == company && c.AccountId == account);
        CollectionAssert.AreEquivalent(new[] { air.Id, legacy.Id }, await OperationsPricingIdtraMode.Filter(scoped, "AIR").Select(c => c.Id).ToArrayAsync());
        CollectionAssert.AreEquivalent(new[] { sea.Id }, await OperationsPricingIdtraMode.Filter(scoped, "LCL").Select(c => c.Id).ToArrayAsync());
        await tx.RollbackAsync();
    }
}
