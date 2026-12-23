using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCaseListFiltersPostgresTests
{
    [TestMethod]
    public async Task CurrentResponsibilityAndQuotePresenceAreRelationalAndRespectAuthorizedScope()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        OperationsCase NewCase(Guid org) => new() { CompanyId = org, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "ACTIVE" };
        OperationsCaseStage Stage(OperationsCase c, string department, string status) => new()
            { Case = c, CaseId = c.Id, DepartmentCode = department, Status = status };
        var first = NewCase(company);
        var second = NewCase(company);
        var hidden = NewCase(Guid.NewGuid());
        var empty = NewCase(company);
        var origin = Stage(first, "COORDINACION_ORIGEN", "COMPLETED");
        var transit = Stage(first, "TRANSITO", "IN_PROGRESS");
        var future = Stage(first, "DESTINO_GT", "WAITING_ARRIVAL");
        var queued = Stage(second, "COORDINACION_ORIGEN", "PENDING");
        var hiddenStage = Stage(hidden, "TRANSITO", "IN_PROGRESS");
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Test " + Guid.NewGuid() };
        db.AddRange(first, second, hidden, empty, origin, transit, future, queued, hiddenStage, team);
        db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = transit.Id, TeamId = team.Id, UserId = actor });
        db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = origin.Id, TeamId = team.Id, UserId = Guid.NewGuid(), ReleasedAtUtc = DateTimeOffset.UtcNow });
        var acceptedId = Guid.NewGuid();
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = first.Id, QuoteId = acceptedId, QuoteNumber = "QUO-ACCEPTED", Status = "ACCEPTED", IsPrimary = true, LinkedBy = actor });
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = first.Id, QuoteId = Guid.NewGuid(), QuoteNumber = "QUO-LINKED", Status = "LINKED", LinkedBy = actor });
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = first.Id, QuoteId = Guid.NewGuid(), QuoteNumber = "QUO-HISTORICAL", Status = "REPLACED_OPERATIONAL", LinkedBy = actor });
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = second.Id, QuoteId = Guid.NewGuid(), QuoteNumber = "QUO-PENDING", Status = "PENDING_LINK", LinkedBy = actor });
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = second.Id, QuoteId = Guid.NewGuid(), Status = "UNLINKED_OPERATIONAL", LinkedBy = actor });
        await db.SaveChangesAsync();

        var cases = db.Cases.AsNoTracking().Where(c => c.CompanyId == company);
        var facets = OperationsCaseListFilters.Project(cases, db);
        var actual = await facets.ToArrayAsync();
        Assert.HasCount(3, actual);
        foreach (var c in new[] { first, second, empty })
        {
            var expected = OperationsResponsibilityPolicy.Select(c.Stages.Select(s =>
                new OperationsResponsibilityPolicy.Stage(s.Id, s.DepartmentCode, s.Status, s.StartedAtUtc)));
            Assert.AreEqual(expected, actual.Single(f => f.CaseId == c.Id).StageId);
        }
        Assert.AreEqual("IN_TRANSIT", actual.Single(f => f.CaseId == first.Id).StatusCode);
        Assert.AreEqual(actor, actual.Single(f => f.CaseId == first.Id).OperatorId);
        Assert.IsNull(actual.Single(f => f.CaseId == empty.Id).OperatorId);
        var matching = facets.Where(f => f.StatusCode == "IN_TRANSIT" && f.OperatorId == actor);
        var filtered = OperationsCaseListFilters.FilterQuote(cases.Where(c => matching.Select(f => f.CaseId).Contains(c.Id)), db, "with");
        Assert.AreEqual(1, await filtered.CountAsync());
        Assert.AreEqual(first.Id, await filtered.OrderBy(c => c.Id).Take(1).Select(c => c.Id).SingleAsync());
        Assert.AreEqual(2, await OperationsCaseListFilters.FilterQuote(cases, db, "without").CountAsync());
        var current = OperationsCaseListFilters.CurrentQuoteLinks(db);
        Assert.AreEqual(2, await current.CountAsync(l => l.CaseId == first.Id));
        Assert.AreEqual(0, await current.CountAsync(l => l.CaseId == second.Id));
        Assert.AreEqual(1, await current.CountAsync(l => l.CaseId == first.Id && EF.Functions.ILike(l.QuoteNumber!, "%ACCEPTED%")));
        Assert.AreEqual(0, await current.CountAsync(l => l.CaseId == first.Id && EF.Functions.ILike(l.QuoteNumber!, "%HISTORICAL%")));
        var active = await db.CaseQuoteLinks.SingleAsync(l => l.QuoteId == acceptedId);
        active.Status = "UNLINKED_OPERATIONAL";
        await db.SaveChangesAsync();
        Assert.AreEqual(1, await current.CountAsync(l => l.CaseId == first.Id));
        Assert.AreEqual(1, await OperationsCaseListFilters.FilterQuote(cases, db, "with").CountAsync());
        var last = await db.CaseQuoteLinks.SingleAsync(l => l.CaseId == first.Id && l.Status == "LINKED");
        last.Status = "UNLINKED_OPERATIONAL";
        await db.SaveChangesAsync();
        Assert.AreEqual(0, await OperationsCaseListFilters.FilterQuote(cases, db, "with").CountAsync());
        Assert.AreEqual(3, await OperationsCaseListFilters.FilterQuote(cases, db, "without").CountAsync());
        await tx.RollbackAsync();
    }
}
