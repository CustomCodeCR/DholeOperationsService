using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCustomerStatusHttpPostgresTests
{
    [TestMethod]
    public async Task CaseReadersCanEditClosedCaseWithVersionedHistoryAndCompanyIsolation()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = owner,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "AIR",
            Status = "COMPLETED", CreatedBy = owner };
        db.Cases.Add(operation);
        await db.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddHttpClient();
        builder.Services.AddAuthentication("test")
            .AddScheme<AuthenticationSchemeOptions, ConsolidationItineraryHttpPostgresTests.TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperationsCollaborationEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("X-Company", company.ToString());
        client.DefaultRequestHeaders.Add("X-Scopes", "operations.case.read operations.case.read-all");
        client.DefaultRequestHeaders.Add("X-Impersonator", Guid.NewGuid().ToString());
        var path = $"/api/operations/cases/{operation.Id}/collaboration/customer-status";

        var initial = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.AreEqual(0L, initial.GetProperty("version").GetInt64());
        var responses = await Task.WhenAll(
            client.PutAsJsonAsync(path, new { body = "Confirmed", expectedVersion = 0 }),
            client.PutAsJsonAsync(path, new { body = "In transit", expectedVersion = 0 }));
        Assert.AreEqual(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.AreEqual(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        var saved = await client.GetFromJsonAsync<JsonElement>(path);
        var body = saved.GetProperty("body").GetString();
        Assert.AreEqual(1L, saved.GetProperty("version").GetInt64());
        using var retry = await client.PutAsJsonAsync(path, new { body, expectedVersion = 0 });
        Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode);
        var history = saved.GetProperty("history");
        Assert.AreEqual(1, history.GetArrayLength());
        Assert.AreEqual(actor, history[0].GetProperty("actorUserId").GetGuid());
        using var after = JsonDocument.Parse(history[0].GetProperty("afterJson").GetString()!);
        Assert.AreEqual(body, after.RootElement.GetProperty("body").GetString());
        var payload = JsonSerializer.Serialize(new { caseId = operation.Id });
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(m => m.EventName == "operations.case.collaboration.changed.v1"
            && EF.Functions.JsonContains(m.PayloadJson, payload)));

        client.DefaultRequestHeaders.Remove("X-Company");
        client.DefaultRequestHeaders.Add("X-Company", Guid.NewGuid().ToString());
        using var deniedRead = await client.GetAsync(path);
        using var deniedWrite = await client.PutAsJsonAsync(path, new { body = "Forbidden", expectedVersion = 1 });
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedRead.StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedWrite.StatusCode);
    }
}
