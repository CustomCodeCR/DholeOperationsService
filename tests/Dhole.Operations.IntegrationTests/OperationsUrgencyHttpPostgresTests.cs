using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.DependencyInjection;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsUrgencyHttpPostgresTests
{
    [TestMethod]
    public async Task ListsAuthorizedCasesInOperationalOrderAndAuditsOnlyActualUrgencyChanges()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var seed = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await seed.Database.MigrateAsync();

        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var sequence = 0;
        OperationsCase AddCase(string mode, string department, string stageStatus, string status = "ACTIVE",
            string? originStatus = null, string opening = "{}", bool urgent = false, Guid? owner = null)
        {
            var operation = new OperationsCase
            {
                CompanyId = owner ?? company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor, CreatedBy = actor,
                Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", SequenceNumber = ++sequence,
                ModalityCode = mode, Status = status, OpeningDataJson = opening, IsUrgent = urgent
            };
            var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, Status = stageStatus, DepartmentCode = department };
            seed.AddRange(operation, stage);
            if (originStatus is not null)
                seed.OriginProgress.Add(new OperationsOriginProgress { CaseStage = stage, CaseStageId = stage.Id, StatusCode = originStatus });
            return operation;
        }

        var aperture = AddCase("FCL", "APERTURAS", "PENDING_VALIDATION", "PENDING_VALIDATION");
        var late = AddCase("FCL", "COORDINACION_ORIGEN", "READY", originStatus: "ORIGIN_COORDINATION",
            opening: """{"cargoReadyDate":"2027-01-01","originDetails":{"cargoReadyDate":"2026-01-02"}}""");
        var future = AddCase("FTL", "COORDINACION_ORIGEN", "READY", originStatus: "ORIGIN_COORDINATION",
            opening: """{"cargoReadyDate":"2027-03-01"}""");
        var missing = AddCase("AIR", "COORDINACION_ORIGEN", "READY", originStatus: "ORIGIN_COORDINATION",
            opening: """{"cargoReadyDate":"2027-02-30"}""");
        var warehouse = AddCase("LTL", "COORDINACION_ORIGEN", "IN_PROGRESS", originStatus: "ORIGIN_WAREHOUSE");
        var booking = AddCase("LCL", "COORDINACION_ORIGEN", "IN_PROGRESS", originStatus: "BOOKING_READY",
            opening: """{"etm":"2027-01-20"}""");
        var pickup = AddCase("AIR", "COORDINACION_ORIGEN", "IN_PROGRESS", originStatus: "CARGO_PICKUP");
        var departed = AddCase("LCL", "COORDINACION_ORIGEN", "IN_PROGRESS", originStatus: "IN_TRANSIT");
        var finance = AddCase("MULTIMODAL", "FINANZAS", "READY", urgent: true);
        var hub = AddCase("AIR", "PANAMA", "READY");
        var cancelled = AddCase("LCL", "COORDINACION_ORIGEN", "IN_PROGRESS", urgent: true);
        var hidden = AddCase("FTL", "FINANZAS", "READY", urgent: true, owner: Guid.NewGuid());

        OperationsItineraryLeg Leg(OperationsCase c, Guid transit, int n, string status, int day) => new()
        {
            CaseId = c.Id, TransitStageId = transit, Sequence = n, PlanRequestId = Guid.NewGuid(),
            FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), TransportCode = "MARITIME",
            Status = status, CreatedBy = actor, EstimatedArrivalAtUtc = new DateTimeOffset(2027, 1, day, 0, 0, 0, TimeSpan.Zero)
        };
        OperationsCase Transit(string stageStatus, int currentEta, int finalEta)
        {
            var operation = AddCase("MULTIMODAL", "TRANSITO", stageStatus);
            var transit = seed.ChangeTracker.Entries<OperationsCaseStage>().Single(e => e.Entity.CaseId == operation.Id).Entity;
            seed.Add(new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" });
            seed.AddRange(Leg(operation, transit.Id, 1, stageStatus == "READY" ? "DRAFT" : "IN_PROGRESS", currentEta),
                Leg(operation, transit.Id, 2, "DRAFT", finalEta));
            return operation;
        }
        var ready = Transit("READY", 9, 10);
        var transitNear = Transit("IN_PROGRESS", 3, 29);
        var transitFar = Transit("IN_PROGRESS", 5, 7);
        await seed.SaveChangesAsync();
        cancelled.Status = "CANCELLED";
        cancelled.CancellationReason = "QA";
        cancelled.CancelledBy = actor;
        cancelled.CancelledByName = "QA";
        cancelled.CancelledAtUtc = DateTimeOffset.UtcNow;
        await seed.SaveChangesAsync();

        await using var app = await StartApp(connection);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("Test-Company", company.ToString());
        client.DefaultRequestHeaders.Add("Test-Urgency", "true");
        client.DefaultRequestHeaders.Add("Test-Role", "Jefe Operaciones");

        async Task<JsonElement> List(string filter = "")
        {
            using var response = await client.GetAsync($"/api/operations/cases?includeFilterOptions=true&{filter}");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        static Guid[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray()
            .Select(row => row.GetProperty("id").GetGuid()).ToArray();
        async Task<HttpStatusCode> Set(Guid id, bool urgent, long version)
        {
            using var response = await client.PatchAsJsonAsync($"/api/operations/cases/{id}/urgency",
                new { isUrgent = urgent, expectedVersion = version });
            return response.StatusCode;
        }

        var firstPage = await List("pageSize=4");
        CollectionAssert.AreEqual(new[] { "PENDING_VALIDATION", "ORIGIN_COORDINATION", "CARGO_PICKUP" },
            firstPage.GetProperty("availableStatuses").EnumerateArray().Take(3).Select(x => x.GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { finance.Id, aperture.Id, late.Id, future.Id }, Ids(firstPage));
        var secondPage = await List("pageSize=4&page=2");
        CollectionAssert.AreEqual(new[] { missing.Id, pickup.Id, warehouse.Id, booking.Id }, Ids(secondPage));
        var all = Ids(await List());
        Assert.AreEqual(all.Length, all.Distinct().Count());
        Assert.IsLessThan(Array.IndexOf(all, ready.Id), Array.IndexOf(all, departed.Id));
        Assert.IsLessThan(Array.IndexOf(all, transitNear.Id), Array.IndexOf(all, ready.Id));
        Assert.IsLessThan(Array.IndexOf(all, transitFar.Id), Array.IndexOf(all, transitNear.Id));
        Assert.AreEqual(cancelled.Id, all[^1]);
        Assert.Contains(hub.Id, all);
        Assert.DoesNotContain(hidden.Id, all);
        CollectionAssert.AreEqual(new[] { late.Id }, Ids(await List("cargoReadyFrom=2026-01-01&cargoReadyTo=2026-12-31")));
        CollectionAssert.AreEqual(new[] { finance.Id, cancelled.Id }, Ids(await List("urgency=urgent")));
        Assert.AreEqual(finance.Id, Ids(await List("createdSort=asc"))[0]);

        Assert.AreEqual(HttpStatusCode.NotFound, await Set(hidden.Id, false, hidden.Version));
        using (var detail = await client.GetAsync($"/api/operations/cases/{cancelled.Id}"))
        {
            Assert.AreEqual(HttpStatusCode.OK, detail.StatusCode);
            Assert.IsFalse((await detail.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("canManageUrgency").GetBoolean());
        }
        Assert.AreEqual(HttpStatusCode.Conflict, await Set(cancelled.Id, false, cancelled.Version));
        client.DefaultRequestHeaders.Remove("Test-Urgency");
        Assert.AreEqual(HttpStatusCode.Forbidden, await Set(aperture.Id, true, aperture.Version));
        client.DefaultRequestHeaders.Remove("Test-Role");
        client.DefaultRequestHeaders.Add("Test-Role", "SuperAdmin");
        Assert.AreEqual(HttpStatusCode.Forbidden, await Set(aperture.Id, true, aperture.Version));
        client.DefaultRequestHeaders.Add("Test-Urgency", "true");
        client.DefaultRequestHeaders.Remove("Test-Role");
        foreach (var role in new[] { "Administrador", "Operativo", "Supervisor Origen", "Gerencia Logística" })
        {
            client.DefaultRequestHeaders.Add("Test-Role", role);
            Assert.AreEqual(HttpStatusCode.Forbidden, await Set(aperture.Id, true, aperture.Version));
            client.DefaultRequestHeaders.Remove("Test-Role");
        }
        client.DefaultRequestHeaders.Add("Test-Role", "Supervisor Operaciones");
        client.DefaultRequestHeaders.Add("Test-Impersonation", "true");
        Assert.AreEqual(HttpStatusCode.Forbidden, await Set(aperture.Id, true, aperture.Version));
        client.DefaultRequestHeaders.Remove("Test-Impersonation");

        Assert.AreEqual(HttpStatusCode.OK, await Set(aperture.Id, true, aperture.Version));
        Assert.AreEqual(HttpStatusCode.OK, await Set(aperture.Id, true, aperture.Version));
        CollectionAssert.AreEqual(new[] { aperture.Id, finance.Id, cancelled.Id }, Ids(await List("urgency=urgent")));
        Assert.AreEqual(1, await seed.CaseAuditEntries.CountAsync(e => e.CaseId == aperture.Id && e.ActionCode == "operations.case.urgency.changed"));
        Assert.IsTrue(await seed.Cases.Where(c => c.Id == aperture.Id).Select(c => c.IsUrgent).SingleAsync());
        Assert.AreEqual(HttpStatusCode.Conflict, await Set(aperture.Id, false, aperture.Version));
        client.DefaultRequestHeaders.Remove("Test-Role");
        client.DefaultRequestHeaders.Add("Test-Role", "SuperAdmin");
        Assert.AreEqual(HttpStatusCode.NotFound, await Set(hidden.Id, false, hidden.Version));
        Assert.AreEqual(HttpStatusCode.OK, await Set(aperture.Id, false, aperture.Version + 1));
        client.DefaultRequestHeaders.Remove("Test-Role");
        client.DefaultRequestHeaders.Add("Test-Role", "Jefe Operaciones");
        Assert.AreEqual(finance.Id, Ids(await List())[0]);
        Assert.AreEqual(2, await seed.CaseAuditEntries.CountAsync(e => e.CaseId == aperture.Id && e.ActionCode == "operations.case.urgency.changed"));
    }

    [TestMethod]
    public async Task SearchesOperationalReferencesBeforePaginationAndPreservesCompanyAndResourceAcl()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var schedule = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), CompanyId = company, Modality = "LCL" };
        db.AddRange(schedule, new OperationsConsolidationTransport { ScheduleId = schedule.Id, Booking = "SHARED-BKG-789" });
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "DESTINO_CR", Name = "Destino" };
        db.Add(team);

        OperationsCase AddCase(Guid owner, string mode, int sequence, string opening)
        {
            var operation = new OperationsCase
            {
                CompanyId = owner, AccountId = Guid.NewGuid(), CreatedBy = actor, ExecutiveUserId = actor,
                Idtra = "IDTRA-SEARCH-" + Guid.NewGuid().ToString("N")[..18], SeriesCode = "IDTRA", SequenceNumber = sequence,
                ModalityCode = mode, Status = "ACTIVE", OpeningDataJson = opening
            };
            db.AddRange(operation, new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "READY" });
            return operation;
        }

        var first = AddCase(company, "LCL", 1, $$"""
            {"sharedItineraryId":"{{schedule.Id}}","originDetails":{"clientPoReference":"PO-Ab%_23","mblNumber":"Local-MBL-111"},
             "equipmentUnits":[{"containerNumber":"CONT-ONE"},{"containerNumber":"CONT-TWO"}],"bookingNumber":"LOCAL-BKG-123"}
            """);
        var second = AddCase(company, "AIR", 2, """{"mawb":"Air-MAWB-222","equipmentUnits":"invalid legacy value"}""");
        var foreign = AddCase(Guid.NewGuid(), "LCL", 3, $$"""
            {"sharedItineraryId":"{{schedule.Id}}","equipmentUnits":[{"containerNumber":"CONT-TWO"}],"bookingNumber":"SHARED-BKG-789"}
            """);
        var origin = db.Set<OperationsCaseStage>().Local.Single(s => s.CaseId == first.Id);
        var destination = new OperationsCaseStage
        {
            CaseId = first.Id, TeamId = team.Id, DepartmentCode = "DESTINO_CR", Status = "READY",
            DestinationCommonJson = """{"scope":{"fields":{"REG_BOOKING_REFERENCE":"STAGE-BKG-123","REG_TAX_REFERENCE":"PRIVATE-TAX"},"units":[{"number":"STAGE-CONT"}]}}"""
        };
        db.Add(destination);
        var transit = new OperationsCaseStage { CaseId = second.Id, DepartmentCode = "TRANSITO", Status = "READY" };
        db.Add(transit);
        for (var sequence = 1; sequence <= 2; sequence++)
            db.Add(new OperationsItineraryLeg
            {
                CaseId = second.Id, TransitStageId = transit.Id, Sequence = sequence, TransportCode = "MARITIME",
                PlanRequestId = Guid.NewGuid(), FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), CreatedBy = actor,
                ConsolidationScheduleId = schedule.Id, ConsolidationReferenceSnapshot = "LEG-GCF-701",
                ConsolidationTransportSnapshotJson = $$"""{"booking":"SHARED-BKG-789","equipment":[{"number":"LEG-CONT-{{sequence}}"}]}"""
            });
        var caseGcf = $"GCF-2026-{Guid.NewGuid():N}";
        var scheduleGcf = $"GCF-2026-{Guid.NewGuid():N}";
        db.AddRange(
            new OperationsGcfReference { OwnerKey = "case:" + first.Id, Code = caseGcf, Kind = "INDIVIDUAL" },
            new OperationsGcfReference { OwnerKey = "schedule:" + schedule.Id, Code = scheduleGcf, Kind = "MASTER" },
            new OperationsCaseQuoteLink { CaseId = first.Id, QuoteId = Guid.NewGuid(), QuoteNumber = "QUO-SEARCH-9876", LinkedBy = actor });
        var master = new OperationsDocument
        {
            CaseId = first.Id, OwnerStageId = origin.Id, AccessClass = "OPERATIONAL", DocumentTypeCode = "MBL", DocumentNumber = "SHARED-MBL-333"
        };
        db.AddRange(master, new OperationsDocumentCaseLink { DocumentId = master.Id, CaseId = second.Id, LinkedBy = actor },
            new OperationsDocumentCaseLink { DocumentId = master.Id, CaseId = foreign.Id, LinkedBy = actor });
        await db.SaveChangesAsync();

        await using var app = await StartApp(connection);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("Test-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("Test-Company", company.ToString());
        async Task<Guid[]> Search(string value, string filters = "", int? total = null, bool operational = true)
        {
            using var response = await client.GetAsync($"/api/operations/cases?q={Uri.EscapeDataString(value)}&includeOperationalReferences={operational}&{filters}");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (total.HasValue) Assert.AreEqual(total.Value, page.GetProperty("total").GetInt32(), value);
            return page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
        }
        foreach (var (value, id) in new[]
        {
            (first.Idtra[6..].ToUpperInvariant(), first.Id), ("search-987", first.Id), ("lc", first.Id),
            ("cont-one", first.Id), ("cont-two", first.Id), (caseGcf[4..], first.Id), ("mbl-11", first.Id),
            ("mawb-22", second.Id), ("ab%_", first.Id), ("local-bkg", first.Id),
            ("leg-cont-2", second.Id), ("leg-gcf", second.Id)
        })
            CollectionAssert.AreEqual(new[] { id }, await Search(value), value);
        CollectionAssert.AreEquivalent(new[] { first.Id, second.Id }, await Search(scheduleGcf[4..]));
        var pageOne = await Search("shared-bkg", "pageSize=1&page=1", 2);
        var pageTwo = await Search("shared-bkg", "pageSize=1&page=2", 2);
        CollectionAssert.AreEquivalent(new[] { first.Id, second.Id }, pageOne.Concat(pageTwo).ToArray());
        CollectionAssert.AreEqual(new[] { first.Id }, await Search("shared-bkg", "quotePresence=with", 1));
        Assert.IsEmpty(await Search("shared-mbl"));
        client.DefaultRequestHeaders.Add("Test-Documents", "true");
        CollectionAssert.AreEquivalent(new[] { first.Id, second.Id }, await Search("shared-mbl", total: 2));
        Assert.IsEmpty(await Search("stage-bkg"));
        db.TeamMembers.Add(new OperationsTeamMember { TeamId = team.Id, UserId = actor, IsSupervisor = true });
        await db.SaveChangesAsync();
        CollectionAssert.AreEqual(new[] { first.Id }, await Search("stage-bkg"));
        CollectionAssert.AreEqual(new[] { first.Id }, await Search("stage-cont"));
        Assert.IsEmpty(await Search("private-tax"));
        Assert.IsEmpty(await Search("cont-two", operational: false));
        CollectionAssert.AreEqual(new[] { first.Id }, await Search("search-987", operational: false));
    }

    private static async Task<WebApplication> StartApp(string connection)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<OperationsDbContext>(options => options.UseNpgsql(connection));
        builder.Services.AddOperationsApplication();
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsAuthUserVerifier>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<OperationsCrmAccountResolver>();
        builder.Services.AddHttpClient();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Configuration["OperationsDocuments:Enabled"] = "true";
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperationsEndpoints();
        await app.StartAsync();
        return app;
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, Request.Headers["Test-Actor"].ToString()),
                new("company_id", Request.Headers["Test-Company"].ToString()),
                new("scope", "operations.case.read operations.case.read-all dhole.operations.cases.view-detail")
            };
            if (Request.Headers.ContainsKey("Test-Documents")) claims.Add(new("scope", "dhole.operations.documents.view"));
            if (Request.Headers.ContainsKey("Test-Urgency")) claims.Add(new("scope", "dhole.operations.cases.manage-urgency"));
            if (Request.Headers.TryGetValue("Test-Role", out var role)) claims.Add(new(ClaimTypes.Role, role.ToString()));
            if (Request.Headers.ContainsKey("Test-Impersonation")) claims.Add(new("impersonation", "true"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(
                new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
