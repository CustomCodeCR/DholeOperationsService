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
        first.FinancialStatusCode = "FIN_SUPPLIER_INVOICES_PENDING";
        var second = NewCase(company);
        var hidden = NewCase(Guid.NewGuid());
        var empty = NewCase(company);
        var origin = Stage(first, "COORDINACION_ORIGEN", "COMPLETED");
        var transit = Stage(first, "TRANSITO", "IN_PROGRESS");
        var future = Stage(first, "DESTINO_GT", "WAITING_ARRIVAL");
        var queued = Stage(second, "COORDINACION_ORIGEN", "PENDING");
        var hiddenStage = Stage(hidden, "TRANSITO", "IN_PROGRESS");
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Test " + Guid.NewGuid() };
        var otherTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Test " + Guid.NewGuid() };
        transit.TeamId = team.Id;
        transit.ManagementValidationPending = true;
        hiddenStage.ManagementValidationPending = true;
        origin.TeamId = otherTeam.Id;
        db.AddRange(first, second, hidden, empty, origin, transit, future, queued, hiddenStage, team, otherTeam);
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
        Assert.AreEqual(origin.Id,(await OperationsCaseListFilters.Project(cases,db,otherTeam.Id).SingleAsync(f=>f.CaseId==first.Id)).StageId);
        Assert.AreEqual(transit.Id,(await OperationsCaseListFilters.Project(cases,db,team.Id).SingleAsync(f=>f.CaseId==first.Id)).StageId);
        Assert.AreEqual("FIN_SUPPLIER_INVOICES_PENDING", actual.Single(f => f.CaseId == first.Id).FinancialStatusCode);
        Assert.AreEqual(1, await facets.CountAsync(f => f.FinancialStatusCode == "FIN_SUPPLIER_INVOICES_PENDING"));
        var readableStages = db.CaseStages.AsNoTracking().Where(s=>s.Case.CompanyId==company);
        var management = OperationsCaseListFilters.PendingManagementValidations(readableStages);
        Assert.AreEqual(transit.Id, await management.Select(s=>s.Id).SingleAsync());
        Assert.AreEqual(first.Id, await OperationsCaseListFilters.PendingManagementValidations(readableStages,team.Id).Select(s=>s.CaseId).SingleAsync());
        Assert.IsFalse(await OperationsCaseListFilters.PendingManagementValidations(readableStages,otherTeam.Id).AnyAsync());
        transit.ManagementValidationPending=false;
        await db.SaveChangesAsync();
        Assert.IsFalse(await management.AnyAsync());
        Assert.AreEqual("IN_TRANSIT",(await facets.SingleAsync(f=>f.CaseId==first.Id)).StatusCode);
        Assert.AreEqual("FIN_SUPPLIER_INVOICES_PENDING",(await facets.SingleAsync(f=>f.CaseId==first.Id)).FinancialStatusCode);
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
    [TestMethod]
    public async Task ScheduleDatesUseRouteBoundariesAndFilterBeforePaging()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        OperationsCase NewCase(Guid org, string mode, string opening) => new() {
            CompanyId = org, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", ModalityCode = mode, Status = "ACTIVE", OpeningDataJson = opening
        };
        var multi = NewCase(company, "LCL", """{"etm":"2027-01-02","eta":"2027-01-10","poe":"Panama","pod":"Costa Rica"}""");
        var direct = NewCase(company, "AIR", """{"etm":"2027-01-03","eta":"2027-01-25","poe":"SJO","pod":"SJO"}""");
        var unknown = NewCase(company, "FTL", """{"etm":"2027-02-30","eta":"2027-01-10","poe":"Panama","pod":"Costa Rica"}""");
        var hidden = NewCase(Guid.NewGuid(), "FCL", direct.OpeningDataJson);
        var stage = new OperationsCaseStage { Case = multi, CaseId = multi.Id, DepartmentCode = "TRANSITO", Status = "IN_PROGRESS" };
        var destination = new OperationsCaseStage { Case = multi, CaseId = multi.Id, DepartmentCode = "DESTINO_CR", Status = "PENDING" };
        OperationsItineraryLeg Leg(int sequence, string kind, string status, DateTimeOffset etd, DateTimeOffset eta) => new() {
            CaseId = multi.Id, PlanRequestId = Guid.NewGuid(), Sequence = sequence, TransitStageId = stage.Id,
            FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), TransportCode = "MARITIME",
            FromCountryCode = "CN", ToCountryCode = "PA", FromLabel = "Origin", ToLabel = "Destination",
            DestinationKind = kind, DestinationStageId = kind == "FINAL" ? destination.Id : null, Status = status, CreatedBy = actor, CreatedAtUtc = DateTimeOffset.UtcNow,
            EstimatedDepartureAtUtc = etd, EstimatedArrivalAtUtc = eta
        };
        var first = Leg(1, "NONE", "DRAFT", new(2027, 1, 3, 1, 0, 0, TimeSpan.Zero),
            new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero));
        first.EstimatedDepartureOffsetMinutes = -360;
        var last = Leg(2, "FINAL", "DRAFT", new(2027, 1, 11, 0, 0, 0, TimeSpan.Zero),
            new(2027, 1, 20, 0, 0, 0, TimeSpan.Zero));
        var cancelled = Leg(3, "FINAL", "CANCELLED", new(2027, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new(2027, 2, 10, 0, 0, 0, TimeSpan.Zero));
        db.AddRange(multi, direct, unknown, hidden, stage, destination, first, last, cancelled);
        await db.SaveChangesAsync();
        var dates = OperationsCaseScheduleDates.Project(db);
        var authorized = db.Cases.AsNoTracking().Where(c => c.CompanyId == company);
        var visibleDates = dates.Where(d => authorized.Any(c => c.Id == d.CaseId));
        var rows = await visibleDates.ToArrayAsync();
        Assert.HasCount(3, rows);
        Assert.AreEqual(new DateOnly(2027, 1, 2), rows.Single(d => d.CaseId == multi.Id).Etd);
        Assert.AreEqual(new DateOnly(2027, 1, 20), rows.Single(d => d.CaseId == multi.Id).Eta);
        Assert.AreEqual(new DateOnly(2027, 1, 25), rows.Single(d => d.CaseId == direct.Id).Eta);
        Assert.IsNull(rows.Single(d => d.CaseId == unknown.Id).Etd);
        Assert.IsNull(rows.Single(d => d.CaseId == unknown.Id).Eta);
        var matches = OperationsCaseScheduleDates.Filter(dates, new(2027, 1, 2), new(2027, 1, 3),
            new(2027, 1, 20), new(2027, 1, 20));
        var filtered = authorized.Where(c => matches.Any(d => d.CaseId == c.Id));
        Assert.AreEqual(1, await filtered.CountAsync());
        Assert.AreEqual(multi.Id, await filtered.OrderBy(c => c.Id).Take(1).Select(c => c.Id).SingleAsync());
        var ordered = authorized.OrderBy(c => dates.Where(d => d.CaseId == c.Id).Select(d => d.Eta).FirstOrDefault() == null)
            .ThenByDescending(c => dates.Where(d => d.CaseId == c.Id).Select(d => d.Eta).FirstOrDefault()).ThenBy(c => c.Id);
        Assert.AreEqual(direct.Id, await ordered.Take(1).Select(c => c.Id).SingleAsync());
        last.EstimatedArrivalAtUtc = OperationsItineraryCalendarPolicy.Encode(new(2027, 1, 21));
        await db.SaveChangesAsync();
        Assert.AreEqual(0, await filtered.CountAsync());
        stage.Status="COMPLETED";
        destination.Status="IN_PROGRESS";
        last.Status="COMPLETED";
        last.ActualArrivalAtUtc=DateTimeOffset.UtcNow.AddHours(-1);
        last.ActualDepartureAtUtc=DateTimeOffset.UtcNow.AddHours(-2);
        destination.DestinationCommonJson=System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,object>
            { [last.Id.ToString("D")]=new {operationalStatusCode="DEST_WAREHOUSE"} });
        await db.SaveChangesAsync();
        Assert.AreEqual("DEST_WAREHOUSE", (await OperationsCaseListFilters.Project(authorized,db).SingleAsync(f=>f.CaseId==multi.Id)).StatusCode);
        await tx.RollbackAsync();
    }
}

