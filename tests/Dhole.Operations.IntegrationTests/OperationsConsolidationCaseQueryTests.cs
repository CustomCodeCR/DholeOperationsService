using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsConsolidationCaseQueryTests
{
    [TestMethod]
    public void QueryUsesExactJsonIdentityAndKeepsExistingVisibilityPredicate()
    {
        var options = new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql("Host=localhost;Database=operations_test;Username=test;Password=test").Options;
        using var db = new OperationsDbContext(options);
        var company = Guid.NewGuid();
        var id = Guid.NewGuid();
        var query = db.Cases.AsNoTracking().Where(c => c.CompanyId == company).ForConsolidation(id);
        var sql = query.ToQueryString();
        StringAssert.Contains(sql, "@>");
        StringAssert.Contains(sql, "opening_data_json");
        StringAssert.Contains(sql, "company_id");
        StringAssert.Contains(sql, id.ToString());
    }
}
