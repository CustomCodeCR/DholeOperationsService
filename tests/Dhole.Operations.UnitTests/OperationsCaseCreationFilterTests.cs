using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCaseCreationFilterTests
{
    [TestMethod]
    public void CreationDateUsesInclusiveCostaRicanDayAndStableOrdering()
    {
        var account = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(1);
        OperationsCase New(DateTimeOffset date, bool match = true) => new()
        {
            CreatedAtUtc = date, AccountId = match ? account : Guid.NewGuid()
        };
        var first = New(start);
        var last = New(end.AddTicks(-1));
        var all = new[] { New(start.AddTicks(-1)), last, New(end), first, New(start, false) };
        var authorized = all.AsQueryable().Where(c => c.AccountId == account);
        var date = new DateOnly(2026, 12, 18);
        var filtered = authorized.FilterCreatedDates(date, date);
        Assert.AreEqual(2, filtered.Count());
        Assert.AreEqual(first.Id, filtered.OrderByCreation(false).First().Id);
        Assert.AreEqual(last.Id, filtered.OrderByCreation(true).First().Id);
        Assert.AreEqual(first.Id, filtered.OrderByCreation(true).Skip(1).First().Id);
    }
}
