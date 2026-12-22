using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Domain.Models;
using System.Text.Json.Nodes;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsDocumentLifecycleTests
{
    [TestMethod]
    public async Task AutomaticRegistrationHistoryDeletionAndConcurrentUploads()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var actor = Guid.NewGuid();
        var imageIds = Enumerable.Range(0, 10).Select(_ => Guid.NewGuid()).ToHashSet();
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var seed = new OperationsDbContext(options);
        await seed.Database.MigrateAsync();
        var handler = new CreateManualCaseHandler(new OperationsCaseStore(seed));
        var created = await handler.HandleAsync(new CreateManualCaseCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var owner = await seed.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "DOCUMENTACION");
        var initial = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["OperationsDocuments:Enabled"] = "true";
        builder.Configuration["OperationsDocuments:StorageBaseUrl"] = "http://storage.test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("operations-document-storage").ConfigurePrimaryHttpMessageHandler(() => new StorageStub(actor, imageIds));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperationsDocumentEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
        var path = $"/api/operations/cases/{created.Id}/documents/v2";
        async Task<JsonElement> Get()
        {
            using var response = await client.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
        }
        async Task<JsonElement> Register(Guid file, long expected, string type = "CERTIFICATE_OF_ORIGIN", string? documentNumber = null)
        {
            using var response = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = file,
                documentTypeCode = type, documentNumber, expectedVersion = expected, documentDepartmentCode = "DOCUMENTACION" });
            Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var file1 = Guid.NewGuid(); var file2 = Guid.NewGuid(); var file3 = Guid.NewGuid();
        var first = await Register(file1, initial.Version);
        var id = first.GetProperty("documentId").GetGuid();
        await Task.WhenAll(Register(file2, initial.Version), Register(file3, initial.Version));
        Assert.IsTrue((await Register(file1, initial.Version)).GetProperty("duplicate").GetBoolean());
        var items = await Get();
        var doc = items.EnumerateArray().Single();
        Assert.AreEqual(id, doc.GetProperty("id").GetGuid());
        var versions = doc.GetProperty("versions").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { 3, 2, 1 }, versions.Select(v => v.GetProperty("versionNumber").GetInt32()).ToArray());
        var current = versions[0].GetProperty("id").GetGuid();
        var v1 = versions[2].GetProperty("id").GetGuid();
        async Task Remove(Guid version, JsonElement snapshot)
        {
            using var response = await client.PostAsJsonAsync($"{path}/{id}/versions/{version}/remove",
                new { expectedVersion = snapshot.GetProperty("version").GetInt64(), reason = "QA" });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        await Remove(current, doc);
        doc = (await Get()).EnumerateArray().Single();
        Assert.AreEqual(2, doc.GetProperty("versions")[0].GetProperty("versionNumber").GetInt32());
        await Register(Guid.NewGuid(), initial.Version);
        doc = (await Get()).EnumerateArray().Single();
        Assert.AreEqual(4, doc.GetProperty("versions")[0].GetProperty("versionNumber").GetInt32());
        await Remove(v1, doc);
        doc = (await Get()).EnumerateArray().Single();
        CollectionAssert.AreEqual(new[] { 4, 2 }, doc.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("versionNumber").GetInt32()).ToArray());
        using var removed = await client.PostAsJsonAsync($"{path}/{id}/review", new { expectedVersion = doc.GetProperty("version").GetInt64(), decision = "REMOVED", reason = "QA" });
        Assert.AreEqual(HttpStatusCode.OK, removed.StatusCode, await removed.Content.ReadAsStringAsync());
        Assert.AreEqual(0, (await Get()).GetArrayLength());
        var newVersion = await Register(Guid.NewGuid(), initial.Version);
        Assert.AreEqual(id, newVersion.GetProperty("documentId").GetGuid());
        Assert.AreEqual(5, (await Get())[0].GetProperty("versions")[0].GetProperty("versionNumber").GetInt32());
        var stored = await seed.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == id).ToArrayAsync();
        Assert.HasCount(5, stored);
        Assert.AreEqual(4, stored.Count(v => v.RemovedAtUtc != null));
        Assert.AreEqual(file1, stored.Single(v => v.VersionNumber == 1).StorageFileId);
        using var removedRead = await client.GetAsync($"/api/operations/document-stages/{owner.Id}/files/{file1}/read-access");
        Assert.AreEqual(HttpStatusCode.Forbidden, removedRead.StatusCode);
        for (var i = 0; i < 5; i++)
        {
            var latest = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id);
            await Register(Guid.NewGuid(), latest.Version, "COMMERCIAL_INVOICE", $"000{i}-A");
        }
        var invoiceData = OperationsCargoMeasurements.Parse((await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id)).OpeningDataJson);
        Assert.AreEqual(5, invoiceData["invoiceReferences"]!.AsArray().Count);
        Assert.AreEqual("0000-A", invoiceData["invoiceReference"]!.ToString());
        var unlimited = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == "COMMERCIAL_INVOICE").ToArray();
        Assert.HasCount(5, unlimited);
        Assert.AreEqual(5, unlimited.Select(d => d.GetProperty("id").GetGuid()).Distinct().Count());
        seed.ChangeTracker.Clear();
        var correctionCase = await seed.Cases.SingleAsync(c => c.Id == created.Id);
        var correctionData = OperationsCargoMeasurements.Parse(correctionCase.OpeningDataJson);
        var correctionHttp = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", actor.ToString()), new Claim("role", "SuperAdmin")], "test"))
        };
        Assert.IsTrue(OperationsCargoMeasurements.CorrectInvoiceReference(correctionData, "0002-A", "0002-B"));
        Assert.IsNull(await OperationsDocumentEndpoints.CorrectInvoiceReferenceAsync(seed, created.Id, owner.Id, actor,
            correctionHttp, "0002-A", "0002-B", CancellationToken.None));
        correctionCase.OpeningDataJson = correctionData.ToJsonString();
        await seed.SaveChangesAsync();
        var correctedDocuments = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == "COMMERCIAL_INVOICE").ToArray();
        Assert.AreEqual(1, correctedDocuments.Count(d => d.GetProperty("documentNumber").GetString() == "0002-B"));
        Assert.AreEqual(0, correctedDocuments.Count(d => d.GetProperty("documentNumber").GetString() == "0002-A"));
        Assert.AreEqual(1, correctedDocuments.Count(d => d.GetProperty("documentNumber").GetString() == "0001-A"));
        var one = correctedDocuments[0];
        using var deleteOne = await client.PostAsJsonAsync($"{path}/{one.GetProperty("id").GetGuid()}/review", new {
            expectedVersion = one.GetProperty("version").GetInt64(), decision = "REMOVED", reason = "QA"
        });
        Assert.AreEqual(HttpStatusCode.OK, deleteOne.StatusCode);
        Assert.AreEqual(4, (await Get()).EnumerateArray().Count(d => d.GetProperty("documentTypeCode").GetString() == "COMMERCIAL_INVOICE"));
        invoiceData = OperationsCargoMeasurements.Parse((await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id)).OpeningDataJson);
        Assert.AreEqual(5, invoiceData["invoiceReferences"]!.AsArray().Count);
        using var missing = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = Guid.NewGuid(),
            documentTypeCode = "COMMERCIAL_INVOICE", expectedVersion = initial.Version, documentNumber = " " });
        Assert.AreEqual(HttpStatusCode.BadRequest, missing.StatusCode);
        using var notImage = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = Guid.NewGuid(),
            documentTypeCode = "IMAGES", expectedVersion = initial.Version });
        Assert.AreEqual(HttpStatusCode.BadRequest, notImage.StatusCode);
        var imageResults = await Task.WhenAll(imageIds.Select(file => Register(file, initial.Version, "IMAGES")));
        Assert.AreEqual(10, imageResults.Select(r => r.GetProperty("documentId").GetGuid()).Distinct().Count());
        var images = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == "IMAGES").ToArray();
        Assert.HasCount(10, images);
        Assert.IsTrue(images.All(d => d.GetProperty("versions").GetArrayLength() == 1 &&
            d.GetProperty("versions")[0].GetProperty("versionNumber").GetInt32() == 1));
        // Opening attachments can be detached; commercial snapshot IDs cannot.
        seed.ChangeTracker.Clear();
        var openingCase = await seed.Cases.SingleAsync(c => c.Id == created.Id);
        var openingFile = Guid.NewGuid();
        var quoteFile = Guid.NewGuid();
        var recoveredQuoteFile = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        openingCase.SourceQuoteId = quoteId;
        var persisted = OperationsCargoMeasurements.Parse(openingCase.OpeningDataJson);
        persisted["supportDocuments"] = new JsonArray(
            new JsonObject { ["storageId"] = openingFile.ToString(), ["fileName"] = "opening.pdf" },
            new JsonObject { ["storageId"] = quoteFile.ToString(), ["fileName"] = "quote.pdf" },
            new JsonObject { ["storageId"] = recoveredQuoteFile.ToString(), ["fileName"] = "recovered.pdf" });
        openingCase.OpeningDataJson = persisted.ToJsonString();
        seed.AcceptedQuoteSnapshots.Add(new OperationsAcceptedQuoteSnapshot
        {
            CaseId = openingCase.Id, QuoteId = quoteId, EventId = Guid.NewGuid(),
            AcceptedOptionId = Guid.NewGuid(), CommercialRevision = 1, AcceptedAtUtc = DateTimeOffset.UtcNow,
            SnapshotJson = JsonSerializer.Serialize(new { documentStorageIds = new[] { quoteFile } }),
            RecoveredDocumentStorageIds = [recoveredQuoteFile]
        });
        await seed.SaveChangesAsync();
        using var listed = await client.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        var listedJson = await listed.Content.ReadFromJsonAsync<JsonElement>();
        CollectionAssert.AreEqual(new[] { openingFile }, listedJson.GetProperty("removableOpeningStorageIds").EnumerateArray().Select(x => x.GetGuid()).ToArray());
        foreach (var protectedId in new[] { quoteFile, recoveredQuoteFile })
        {
            using var denied = await client.PostAsJsonAsync($"{path}/{protectedId}/review", new { expectedVersion = openingCase.Version, decision = "REMOVED", reason = "QA" });
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using var detached = await client.PostAsJsonAsync($"{path}/{openingFile}/review", new { expectedVersion = openingCase.Version, decision = "REMOVED", reason = "QA" });
        Assert.AreEqual(HttpStatusCode.OK, detached.StatusCode, await detached.Content.ReadAsStringAsync());
        var savedOpening = OperationsCargoMeasurements.Parse((await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id)).OpeningDataJson);
        CollectionAssert.AreEquivalent(new[] { quoteFile.ToString(), recoveredQuoteFile.ToString() },
            savedOpening["supportDocuments"]!.AsArray().Select(x => x!["storageId"]!.ToString()).ToArray());

    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor = Request.Headers.Authorization.ToString().Replace("Bearer ", "");
            if (!Guid.TryParse(actor, out _)) return Task.FromResult(AuthenticateResult.Fail("Missing actor"));
            var identity = new ClaimsIdentity([new Claim("sub", actor), new Claim("role", "SuperAdmin"), new Claim("name", "QA")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
    private sealed class StorageStub(Guid actor, HashSet<Guid> images) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var id = Guid.Parse(request.RequestUri!.Segments[^2].TrimEnd('/'));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                id, fileName = images.Contains(id) ? "same-name.png" : $"{id}.pdf", mimeType = images.Contains(id) ? "image/png" : "application/pdf", sha256 = new string('a', 64),
                sizeInBytes = 100L, uploadedByUserId = actor, createdAtUtc = DateTimeOffset.UtcNow
            }) });
        }
    }
}
