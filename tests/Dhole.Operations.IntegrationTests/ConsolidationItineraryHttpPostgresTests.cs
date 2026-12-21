using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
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
public sealed class ConsolidationItineraryHttpPostgresTests
{
    [TestMethod]
    public async Task OrdinaryOriginOperatorCanCreateEditReadAndLinkWithGranularGrants()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options;
        await using var db = new OperationsDbContext(options);
        await db.Database.MigrateAsync();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = OperationsOriginRouting.LclAirTeam };
        var member = new OperationsTeamMember { UserId = actor, TeamId = team.Id, Team = team, RoleCode = OperationsTeamResponsibility.Operator };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant(), SeriesCode = "IDTRA", ModalityCode = "LCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        var assignment = new OperationsStageAssignment { CaseStage = stage, CaseStageId = stage.Id, TeamId = team.Id,
            UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(team, member, operation, stage, assignment);
        await db.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.MapOperationsConsolidationItineraryEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("X-Company", company.ToString());
        var read = "operations.case.read " + ConsolidationItineraryAccess.View;
        var write = read + " " + ConsolidationItineraryAccess.Create + " " + ConsolidationItineraryAccess.Edit + " " +
            ConsolidationItineraryAccess.Link + " " + ConsolidationItineraryAccess.ViewCases;
        void Grant(string scopes) { client.DefaultRequestHeaders.Remove("X-Scopes"); client.DefaultRequestHeaders.Add("X-Scopes", scopes); }
        Grant(write);
        const string path = "/api/operations/consolidation-itineraries";
        var name = "QA itinerary " + Guid.NewGuid();
        object Draft(string title, string mode = "LCL", long? version = null) =>
            new { name = title, modality = mode, origin = "Shanghai, China", destination = "Limón, Costa Rica",
                cutoff = "2027-01-01", etd = "2027-01-03", expectedVersion = version };
        using var forbiddenMode = await client.PostAsJsonAsync(path + "/", Draft(name, "FCL"));
        Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenMode.StatusCode);
        using var created = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode, await created.Content.ReadAsStringAsync());
        var createdJson = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = createdJson.GetProperty("id").GetGuid();
        var version = createdJson.GetProperty("version").GetInt64();
        using var edited = await client.PutAsJsonAsync(path + "/" + id, Draft(name + " edit", version: version));
        Assert.AreEqual(HttpStatusCode.OK, edited.StatusCode, await edited.Content.ReadAsStringAsync());
        using var listed = await client.GetAsync(path + "/?search=" + Uri.EscapeDataString(name));
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        var list = await listed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(list.GetProperty("canCreate").GetBoolean());
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.IsTrue(row.GetProperty("canEdit").GetBoolean());
        Assert.AreEqual(name + " edit", row.GetProperty("name").GetString());
        using var linked = await client.PostAsJsonAsync(path + "/" + id + "/cases", new { idtra = operation.Idtra });
        Assert.AreEqual(HttpStatusCode.OK, linked.StatusCode, await linked.Content.ReadAsStringAsync());
        var cases = await client.GetFromJsonAsync<JsonElement>(path + "/" + id + "/cases");
        Assert.AreEqual(1, cases.GetProperty("total").GetInt32());
        Grant(read);
        using var denied = await client.PutAsJsonAsync(path + "/" + id, Draft(name, version: version + 1));
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedCases = await client.GetAsync(path + "/" + id + "/cases");
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedCases.StatusCode);
        Grant(write);
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", foreign.ToString());
        using var otherDenied = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Forbidden, otherDenied.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        db.TeamMembers.Remove(member);
        await db.SaveChangesAsync();
        using var removed = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Forbidden, removed.StatusCode);
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Actor"], out var actor) || !Guid.TryParse(Request.Headers["X-Company"], out var company))
                return Task.FromResult(AuthenticateResult.Fail("Missing test actor"));
            var claims = new[] { new Claim("sub", actor.ToString()), new Claim("company_id", company.ToString()),
                new Claim("scope", Request.Headers["X-Scopes"].ToString()), new Claim("role", "Operativo") };
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
