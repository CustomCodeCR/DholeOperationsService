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
        var imageIds = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToArray();
        var secondActor = Guid.NewGuid();
        var secondActorFile = Guid.NewGuid();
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
        builder.Configuration["Auth:OperationsPool:BaseAddress"] = "http://auth.test";
        builder.Configuration["Auth:OperationsPool:InternalServiceKey"] = "test-key";
        builder.Configuration["Auth:ApiBaseUrl"] = "http://auth.test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("operations-document-storage").ConfigurePrimaryHttpMessageHandler(() => new StorageStub(actor, imageIds.ToHashSet(), secondActor, secondActorFile));
        builder.Services.AddHttpClient("auth-operations-users").ConfigurePrimaryHttpMessageHandler(() => new AuthStub(actor, secondActor));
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
        async Task<JsonElement> Register(Guid file, long expected, string type = "CERTIFICATE_OF_ORIGIN", string? documentNumber = null, string? comment = null)
        {
            using var response = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = file,
                documentTypeCode = type, documentNumber, comment, expectedVersion = expected, documentDepartmentCode = "DOCUMENTACION" });
            Assert.IsTrue(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var file1 = Guid.NewGuid(); var file2 = Guid.NewGuid(); var file3 = Guid.NewGuid();
        var first = await Register(file1, initial.Version);
        Assert.AreEqual(1, first.GetProperty("versionNumber").GetInt32());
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
        Assert.AreNotEqual(id, newVersion.GetProperty("documentId").GetGuid());
        Assert.AreEqual(5, newVersion.GetProperty("versionNumber").GetInt32());
        var stored = await seed.DocumentVersions.AsNoTracking().Where(v => v.DocumentId == id).ToArrayAsync();
        Assert.HasCount(4, stored);
        Assert.AreEqual(4, stored.Count(v => v.RemovedAtUtc != null));
        Assert.AreEqual(file1, stored.Single(v => v.VersionNumber == 1).StorageFileId);
        using var removedRead = await client.GetAsync($"/api/operations/document-stages/{owner.Id}/files/{file1}/read-access");
        Assert.AreEqual(HttpStatusCode.Forbidden, removedRead.StatusCode);
        for (var i = 0; i < 5; i++)
            await Register(Guid.NewGuid(), initial.Version, "COMMERCIAL_INVOICE", $"000{i}-A");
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
        foreach (var (type, files) in new[] {
            ("IMAGES", imageIds[..5]),
            ("COMMERCIAL_INVOICE", Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray()),
            ("PACKING_LIST", Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray()),
            ("IMAGES", imageIds[5..])
        })
        {
            using var response = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = files[0],
                additionalStorageFileIds = files[1..], documentTypeCode = type, expectedVersion = initial.Version,
                comment = "Carga independiente" });
            Assert.AreEqual(HttpStatusCode.Created, response.StatusCode, await response.Content.ReadAsStringAsync());
            var receipts = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToArray();
            Assert.AreEqual(files.Length, receipts.Select(r => r.GetProperty("documentId").GetGuid()).Distinct().Count());
            Assert.IsTrue(receipts.All(r => r.GetProperty("versionNumber").ValueKind == JsonValueKind.Null));
            var saved = await seed.DocumentVersions.AsNoTracking().Where(v => files.Contains(v.StorageFileId)).ToArrayAsync();
            Assert.AreEqual(files.Length, saved.Select(v => v.DocumentId).Distinct().Count());
            Assert.IsTrue(saved.All(v => v.VersionNumber == 1 && v.CanonicalVersionNumber == null));
            var projected = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == type).ToArray();
            Assert.HasCount(type == "IMAGES" ? (files.Length == 5 ? 5 : 8) : type == "COMMERCIAL_INVOICE" ? 7 : 3, projected);
            Assert.IsTrue(projected.All(d => !d.GetProperty("canReplace").GetBoolean()));
        }

        var booking1 = await Register(Guid.NewGuid(), initial.Version, "BOOKING", comment: "Reserva inicial");
        var bookingId = booking1.GetProperty("documentId").GetGuid();
        var bookingVersion = booking1.GetProperty("versionId").GetGuid();
        using var alternateUser = app.GetTestClient();
        alternateUser.DefaultRequestHeaders.Authorization = new("Bearer", secondActor.ToString());
        using var explicitVersion = await alternateUser.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = secondActorFile,
            documentTypeCode = "BOOKING", documentId = bookingId, expectedLatestVersionId = bookingVersion, expectedVersion = initial.Version,
            comment = "Reserva corregida", uploadedByName = "Nombre no autorizado" });
        Assert.AreEqual(HttpStatusCode.Created, explicitVersion.StatusCode, await explicitVersion.Content.ReadAsStringAsync());
        var booking3 = await Register(Guid.NewGuid(), initial.Version, "BOOKING", comment: "Reserva final");
        Assert.AreEqual(bookingId, booking3.GetProperty("documentId").GetGuid());
        var booking = (await Get()).EnumerateArray().Single(d => d.GetProperty("documentTypeCode").GetString() == "BOOKING");
        Assert.IsTrue(booking.GetProperty("versioned").GetBoolean());
        var bookingHistory = booking.GetProperty("versions").EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { 3, 2, 1 }, bookingHistory.Select(v => v.GetProperty("versionNumber").GetInt32()).ToArray());
        CollectionAssert.AreEqual(new[] { "Maurice Lang", "Operadora de prueba", "Maurice Lang" },
            bookingHistory.Select(v => v.GetProperty("uploadedByName").GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "Reserva final", "Reserva corregida", "Reserva inicial" },
            bookingHistory.Select(v => v.GetProperty("comment").GetString()).ToArray());

        var bookingLegacy = await seed.DocumentVersions.SingleAsync(v => v.Id == bookingVersion);
        bookingLegacy.UploadedBy = Guid.Empty;
        bookingLegacy.UploadedByName = "mlang";
        await seed.SaveChangesAsync();
        booking = (await Get()).EnumerateArray().Single(d => d.GetProperty("documentTypeCode").GetString() == "BOOKING");
        Assert.AreEqual("Maurice Lang", booking.GetProperty("versions")[2].GetProperty("uploadedByName").GetString());

        var concurrentFiles = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var repeatedUploads = await Task.WhenAll(concurrentFiles.Select(file => Register(file, initial.Version, "BOOKING",
            comment: "Cambio concurrente")));
        Assert.IsTrue(repeatedUploads.All(r => r.GetProperty("documentId").GetGuid() == bookingId));
        CollectionAssert.AreEquivalent(new[] { 4, 5, 6, 7 }, repeatedUploads.Select(r => r.GetProperty("versionNumber").GetInt32()).ToArray());
        var generated = await Register(Guid.NewGuid(), initial.Version, "CLIENT_BOOKING", comment: "Borrador generado");
        Assert.AreEqual("Maurice Lang", (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() ==
            generated.GetProperty("documentId").GetGuid()).GetProperty("versions")[0].GetProperty("uploadedByName").GetString());

        using var removeCommented = await client.PostAsJsonAsync($"{path}/{bookingId}/versions/{bookingVersion}/remove",
            new { expectedVersion = (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == bookingId)
                .GetProperty("version").GetInt64(), reason = "QA" });
        Assert.AreEqual(HttpStatusCode.OK, removeCommented.StatusCode, await removeCommented.Content.ReadAsStringAsync());
        Assert.AreEqual("Reserva inicial", (await seed.DocumentVersions.AsNoTracking().SingleAsync(v => v.Id == bookingVersion)).Comment);

        var other = await handler.HandleAsync(new CreateManualCaseCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var foreignOwner = await seed.CaseStages.SingleAsync(stage => stage.CaseId == other.Id && stage.DepartmentCode == "DOCUMENTACION");
        using var anotherCase = await client.PostAsJsonAsync($"/api/operations/cases/{other.Id}/documents/v2", new {
            ownerStageId = foreignOwner.Id, storageFileId = Guid.NewGuid(), documentTypeCode = "BOOKING",
            expectedVersion = 1, documentDepartmentCode = "DOCUMENTACION"
        });
        Assert.AreEqual(HttpStatusCode.Created, anotherCase.StatusCode, await anotherCase.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await anotherCase.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());

        // Seed the historical shapes so the recovery can be exercised against a migrated database.
        OperationsDocument Historical(string type, string? reference = null, string status = "PENDING_REVIEW") => new()
        {
            CaseId = created.Id, OwnerStageId = owner.Id, DocumentTypeCode = type, DocumentNumber = reference,
            AccessClass = OperationsDocumentPolicy.Operational, Status = status, DocumentDepartmentCode = "DOCUMENTACION"
        };
        OperationsDocumentVersion Upload(OperationsDocument parent, int number, bool removed = false) => new()
        {
            DocumentId = parent.Id, VersionNumber = number, CanonicalVersionNumber = number, StorageFileId = Guid.NewGuid(),
            FileName = "histórico.pdf", MimeType = "application/pdf", UploadedBy = actor, Comment = $"Histórico {number}",
            UploadedAtUtc = DateTimeOffset.UtcNow.AddMinutes(number), RemovedAtUtc = removed ? DateTimeOffset.UtcNow : null
        };
        var historicalImages = Historical("IMAGES");
        historicalImages.Versions = [Upload(historicalImages, 1), Upload(historicalImages, 2, true), Upload(historicalImages, 3)];
        historicalImages.CurrentVersionId = historicalImages.Versions[^1].Id;
        var legacyBooking = Historical("BOOKING_REQUEST");
        var parallelBooking = Historical("BOOKING_REQUEST");
        legacyBooking.Versions = [Upload(legacyBooking, 1)];
        parallelBooking.Versions = [Upload(parallelBooking, 2)];
        var ambiguous = Historical("MSDS", "A");
        var ambiguous2 = Historical("MSDS", "B");
        ambiguous.Versions = [Upload(ambiguous, 1)];
        ambiguous2.Versions = [Upload(ambiguous2, 1)];
        var deletedHistory = Historical("OTHER", status: "REMOVED");
        deletedHistory.Versions = [Upload(deletedHistory, 1, true), Upload(deletedHistory, 2, true)];
        seed.Documents.AddRange(historicalImages, legacyBooking, parallelBooking, ambiguous, ambiguous2, deletedHistory);
        await seed.SaveChangesAsync();

        OperationsRoutingExecutionStage Transit(Guid planId, int sequence) => new()
        {
            CaseId = created.Id, DepartmentCode = "TRANSITO", Kind = "TRANSIT", Status = "READY",
            PlanStageId = planId, Sequence = sequence
        };
        var plannedStage = Guid.NewGuid();
        var originalStage = Transit(plannedStage, 1);
        seed.Add(originalStage);
        await seed.SaveChangesAsync();
        Task<HttpResponseMessage> RegisterTransit(Guid stageId, Guid file) => client.PostAsJsonAsync(path, new {
            ownerStageId = stageId, storageFileId = file, documentTypeCode = "BOOKING",
            expectedVersion = initial.Version, documentDepartmentCode = "TRANSITO"
        });
        var transitFile = Guid.NewGuid();
        using var originalTransit = await RegisterTransit(originalStage.Id, transitFile);
        Assert.AreEqual(HttpStatusCode.Created, originalTransit.StatusCode, await originalTransit.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await originalTransit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());
        originalStage.Status = "SUPERSEDED";
        await seed.SaveChangesAsync();
        var successor = Transit(plannedStage, 1);
        var otherLeg = Transit(Guid.NewGuid(), 2);
        seed.AddRange(successor, otherLeg);
        await seed.SaveChangesAsync();
        using var successorDocument = await RegisterTransit(successor.Id, Guid.NewGuid());
        Assert.AreEqual(HttpStatusCode.Created, successorDocument.StatusCode, await successorDocument.Content.ReadAsStringAsync());
        Assert.AreEqual(2, (await successorDocument.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());
        using var isolatedTransit = await RegisterTransit(otherLeg.Id, Guid.NewGuid());
        Assert.AreEqual(HttpStatusCode.Created, isolatedTransit.StatusCode, await isolatedTransit.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await isolatedTransit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());
        using var originalRead = await client.GetAsync($"/api/operations/document-stages/{originalStage.Id}/files/{transitFile}/read-access");
        Assert.AreEqual(HttpStatusCode.NoContent, originalRead.StatusCode);
        var transitItem = (await Get()).EnumerateArray().Single(d => d.GetProperty("ownerStageId").GetGuid() == originalStage.Id);
        Assert.AreEqual(successor.Id, transitItem.GetProperty("effectiveOwnerStageId").GetGuid());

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
            var identity = new ClaimsIdentity([new Claim("sub", actor), new Claim("role", Request.Headers.ContainsKey("X-Test-No-Scope") ? "User" : "SuperAdmin"), new Claim("name", "mlang")], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
    private sealed class StorageStub(Guid actor, HashSet<Guid> images, Guid secondActor, Guid secondActorFile) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var id = Guid.Parse(request.RequestUri!.Segments[^2].TrimEnd('/'));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                id, fileName = images.Contains(id) ? "same-name.png" : $"{id}.pdf", mimeType = images.Contains(id) ? "image/png" : "application/pdf", sha256 = new string('a', 64),
                sizeInBytes = 100L, uploadedByUserId = id == secondActorFile ? secondActor : actor, createdAtUtc = DateTimeOffset.UtcNow
            }) });
        }
    }
    private sealed class AuthStub(Guid actor, Guid secondActor) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var users = new[]
            {
                new { id = actor, userName = "mlang", displayName = "Maurice Lang" },
                new { id = secondActor, userName = "segundo", displayName = "Operadora de prueba" }
            };
            var uri = request.RequestUri!;
            var items = uri.AbsolutePath.EndsWith("operations-directory", StringComparison.Ordinal)
                ? users : users.Where(u => uri.Query.Contains(u.id.ToString(), StringComparison.Ordinal)).ToArray();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new { items, total = items.Length }) });
        }
    }

}
