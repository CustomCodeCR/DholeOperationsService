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
}
