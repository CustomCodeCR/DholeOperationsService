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
    [TestMethod]
    public void MultipleAccountsAndIndependentRangesRespectVisibilityAndPagination()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();
        var day = new DateOnly(2026, 12, 18);
        var start = new DateTimeOffset(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        OperationsCase New(Guid account, DateTimeOffset created, DateTimeOffset updated) => new()
        { Id = Guid.NewGuid(), AccountId = account, CreatedAtUtc = created, UpdatedAtUtc = updated };
        var first = New(a, start.AddDays(-1), start);
        var last = New(b, start, start.AddDays(1).AddTicks(-1));
        var hidden = New(a, start, start);
        var all = new[] { first, last, hidden, New(c, start, start), New(a, start, start.AddDays(1)),
            New(b, start.AddDays(1), start) };
        var authorized = all.AsQueryable().Where(x => x.Id != hidden.Id);
        var query = authorized.FilterAccounts(new[] { a, b })
            .FilterCreatedDates(null, day).FilterUpdatedDates(day, day);
        Assert.AreEqual(2, query.Count());
        Assert.AreEqual(first.Id, query.OrderByUpdate(false).First().Id);
        Assert.AreEqual(last.Id, query.OrderByUpdate(true).First().Id);
        Assert.AreEqual(first.Id, query.OrderByUpdate(true).Skip(1).Take(1).Single().Id);
        Assert.AreEqual(authorized.Count(), authorized.FilterAccounts(Array.Empty<Guid>()).Count());
    }
}
