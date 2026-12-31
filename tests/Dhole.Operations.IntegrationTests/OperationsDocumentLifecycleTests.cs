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
        var secondActor = Guid.NewGuid();
        var secondActorFile = Guid.NewGuid();
        var imageIds = Enumerable.Range(0, 8).Select(_ => Guid.NewGuid()).ToHashSet();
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
        builder.Configuration["Auth:OperationsPool:InternalServiceKey"] = "test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("operations-document-storage").ConfigurePrimaryHttpMessageHandler(() => new StorageStub(actor, imageIds, secondActorFile, secondActor));
        builder.Services.AddHttpClient("auth-operations-users").ConfigurePrimaryHttpMessageHandler(() => new DirectoryStub(actor, secondActor));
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
        Assert.AreEqual(5, (await Get())[0].GetProperty("versions")[0].GetProperty("sequenceNumber").GetInt32());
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
        foreach (var (type, files) in new[]
        {
            ("IMAGES", imageIds.Take(5).ToArray()),
            ("IMAGES", imageIds.Skip(5).ToArray()),
            ("PACKING_LIST", Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray()),
            ("COMMERCIAL_INVOICE", Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray())
        })
        {
            using var batchResult = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = files[0],
                additionalStorageFileIds = files[1..], documentTypeCode = type, expectedVersion = initial.Version,
                documentNumber = type == "COMMERCIAL_INVOICE" ? "0000-A" : null });
            Assert.AreEqual(HttpStatusCode.Created, batchResult.StatusCode, await batchResult.Content.ReadAsStringAsync());
            var results = await batchResult.Content.ReadFromJsonAsync<JsonElement>();
            Assert.AreEqual(files.Length, results.EnumerateArray().Select(r => r.GetProperty("documentId").GetGuid()).Distinct().Count());
            var persistedUploads = await seed.DocumentVersions.AsNoTracking().Where(v => files.Contains(v.StorageFileId)).ToArrayAsync();
            Assert.AreEqual(files.Length, persistedUploads.Select(v => v.DocumentId).Distinct().Count());
            Assert.IsTrue(persistedUploads.All(v => v.VersionNumber == 1 && v.CanonicalVersionNumber is null));
        }
        var images = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == "IMAGES").ToArray();
        Assert.HasCount(8, images);
        Assert.IsTrue(images.All(d => !d.GetProperty("canReplace").GetBoolean() && d.GetProperty("versions")[0].GetProperty("sequenceNumber").ValueKind == JsonValueKind.Null));
        using var addImageVersion = await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = Guid.NewGuid(),
            documentTypeCode = "IMAGES", operation = "NEW_VERSION", masterDocumentId = images[0].GetProperty("id").GetGuid(),
            expectedLatestVersionId = images[0].GetProperty("versions")[0].GetProperty("id").GetGuid(), expectedVersion = initial.Version });
        Assert.AreEqual("OPERATIONS_DOCUMENT_UNLIMITED", (await addImageVersion.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        async Task<HttpResponseMessage> Submit(Guid file, string? operation, Guid? master = null, Guid? latest = null,
            string? comment = null, string department = "DOCUMENTACION") =>
            await client.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = file,
                documentTypeCode = "CERTIFICATE_OF_ORIGIN", operation, expectedVersion = initial.Version,
                masterDocumentId = master, expectedLatestVersionId = latest, comment, documentDepartmentCode = department });
        using var familyResponse1 = await Submit(Guid.NewGuid(), "NEW_DOCUMENT");
        using var familyResponse2 = await Submit(Guid.NewGuid(), "NEW_DOCUMENT");
        Assert.AreEqual(HttpStatusCode.Created, familyResponse1.StatusCode, await familyResponse1.Content.ReadAsStringAsync());
        Assert.AreEqual(HttpStatusCode.Created, familyResponse2.StatusCode, await familyResponse2.Content.ReadAsStringAsync());
        var family1 = await familyResponse1.Content.ReadFromJsonAsync<JsonElement>();
        var family2 = await familyResponse2.Content.ReadFromJsonAsync<JsonElement>();
        var master1 = family1.GetProperty("documentId").GetGuid();
        var master2 = family2.GetProperty("documentId").GetGuid();
        var firstVersion = family1.GetProperty("versionId").GetGuid();
        Assert.AreEqual(master1, master2);
        var other = await handler.HandleAsync(new CreateManualCaseCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var foreignOwner = await seed.CaseStages.SingleAsync(stage => stage.CaseId == other.Id && stage.DepartmentCode == "DOCUMENTACION");
        var foreignFamily = new OperationsDocument { CaseId = other.Id, OwnerStageId = foreignOwner.Id,
            DocumentTypeCode = "CERTIFICATE_OF_ORIGIN", AccessClass = OperationsDocumentPolicy.Operational };
        seed.Documents.Add(foreignFamily);
        var legacy = new OperationsDocument { CaseId = created.Id, OwnerStageId = owner.Id,
            DocumentTypeCode = "DRAFT_BOOKING_REQUEST", AccessClass = OperationsDocumentPolicy.Operational };
        legacy.Versions.Add(new OperationsDocumentVersion { DocumentId = legacy.Id, VersionNumber = 1,
            StorageFileId = Guid.NewGuid(), FileName = "legacy.pdf", MimeType = "application/pdf",
            UploadedBy = actor, Comment = "Comentario histórico" });
        seed.Documents.Add(legacy);
        await seed.SaveChangesAsync();
        using var removeLegacy = await client.PostAsJsonAsync($"{path}/{legacy.Id}/review",
            new { expectedVersion = legacy.Version, decision = "REMOVED", reason = "QA" });
        Assert.AreEqual(HttpStatusCode.OK, removeLegacy.StatusCode, await removeLegacy.Content.ReadAsStringAsync());
        var retainedLegacy = await seed.DocumentVersions.AsNoTracking().SingleAsync(v => v.DocumentId == legacy.Id);
        Assert.AreEqual("Comentario histórico", retainedLegacy.Comment);
        Assert.IsNotNull(retainedLegacy.RemovedAtUtc);
        using var deniedDelete = new HttpRequestMessage(HttpMethod.Post, $"{path}/{master2}/review")
        {
            Content = JsonContent.Create(new { expectedVersion = 1, decision = "REMOVED", reason = "QA" })
        };
        deniedDelete.Headers.Add("X-Test-No-Scope", "1");
        using var deniedResponse = await client.SendAsync(deniedDelete);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedResponse.StatusCode);
        var restoredFile = Guid.NewGuid();
        const string versionComment = "Cambio de fecha";
        using var unknown = await Submit(restoredFile, "NEW_VERSION", foreignFamily.Id, firstVersion, versionComment);
        Assert.AreEqual(HttpStatusCode.NotFound, unknown.StatusCode);
        using var wrongArea = await Submit(restoredFile, "NEW_VERSION", master1, firstVersion, versionComment, "APERTURAS");
        Assert.AreEqual(HttpStatusCode.BadRequest, wrongArea.StatusCode);
        var simultaneous = await Task.WhenAll(Submit(restoredFile, null, comment: versionComment),
            Submit(restoredFile, null, comment: versionComment), Submit(Guid.NewGuid(), null));
        try
        {
            Assert.AreEqual(2, simultaneous.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.AreEqual(1, simultaneous.Count(response => response.StatusCode == HttpStatusCode.OK));
            foreach (var response in simultaneous)
                Assert.AreEqual(master2, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("documentId").GetGuid());
        }
        finally { foreach (var response in simultaneous) response.Dispose(); }
        using var separateArea = await Submit(Guid.NewGuid(), null, department: "APERTURAS");
        Assert.AreEqual(HttpStatusCode.Created, separateArea.StatusCode);
        Assert.AreEqual(1, (await separateArea.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());
        using var anotherCase = await client.PostAsJsonAsync($"/api/operations/cases/{other.Id}/documents/v2", new {
            ownerStageId = foreignOwner.Id, storageFileId = Guid.NewGuid(), documentTypeCode = "CERTIFICATE_OF_ORIGIN",
            expectedVersion = 1, documentDepartmentCode = "DOCUMENTACION"
        });
        Assert.AreEqual(HttpStatusCode.Created, anotherCase.StatusCode, await anotherCase.Content.ReadAsStringAsync());
        Assert.AreEqual(1, (await anotherCase.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("versionNumber").GetInt32());
        var otherPath = $"/api/operations/cases/{other.Id}/documents/v2";
        using var otherBooking1 = await client.PostAsJsonAsync(otherPath, new { ownerStageId = foreignOwner.Id,
            storageFileId = Guid.NewGuid(), documentTypeCode = "BOOKING", expectedVersion = 1 });
        Assert.AreEqual(HttpStatusCode.Created, otherBooking1.StatusCode);
        var booking1 = await otherBooking1.Content.ReadFromJsonAsync<JsonElement>();
        using var otherBooking2 = await client.PostAsJsonAsync(otherPath, new { ownerStageId = foreignOwner.Id,
            storageFileId = Guid.NewGuid(), documentTypeCode = "BOOKING", expectedVersion = 1, operation = "NEW_VERSION",
            masterDocumentId = booking1.GetProperty("documentId").GetGuid(), expectedLatestVersionId = booking1.GetProperty("versionId").GetGuid() });
        Assert.AreEqual(HttpStatusCode.Created, otherBooking2.StatusCode);
        using var otherBooking3 = await client.PostAsJsonAsync(otherPath, new { ownerStageId = foreignOwner.Id,
            storageFileId = Guid.NewGuid(), documentTypeCode = "BOOKING", expectedVersion = 1 });
        Assert.AreEqual(HttpStatusCode.Created, otherBooking3.StatusCode);
        var otherBookings = await seed.Documents.AsNoTracking().Include(d => d.Versions)
            .Where(d => d.CaseId == other.Id && d.DocumentTypeCode == "BOOKING").ToArrayAsync();
        Assert.HasCount(1, otherBookings);
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3 }, otherBookings[0].Versions.Select(v => v.VersionNumber).ToArray());
        var currentBeforeExplicit = (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == master1)
            .GetProperty("currentVersionId").GetGuid();
        using var secondClient = app.GetTestClient();
        secondClient.DefaultRequestHeaders.Authorization = new("Bearer", secondActor.ToString());
        using var explicitVersion = await secondClient.PostAsJsonAsync(path, new { ownerStageId = owner.Id, storageFileId = secondActorFile,
            documentTypeCode = "CERTIFICATE_OF_ORIGIN", operation = "NEW_VERSION", masterDocumentId = master1,
            expectedLatestVersionId = currentBeforeExplicit, expectedVersion = initial.Version, uploadedByName = "Nombre del cliente" });
        Assert.AreEqual(HttpStatusCode.Created, explicitVersion.StatusCode, await explicitVersion.Content.ReadAsStringAsync());
        using var stale = await Submit(Guid.NewGuid(), "NEW_VERSION", master1, currentBeforeExplicit);
        Assert.AreEqual("OPERATIONS_DOCUMENT_VERSION_CONFLICT",
            (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var family = (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == master1);
        Assert.AreEqual(6, family.GetProperty("versions").GetArrayLength());
        Assert.AreEqual("Segundo Usuario", family.GetProperty("versions")[0].GetProperty("uploadedByName").GetString());
        Assert.AreEqual("Maurice Lang", family.GetProperty("versions")[1].GetProperty("uploadedByName").GetString());
        var docVersion = family.GetProperty("version").GetInt64();
        using var discussion = await client.PostAsJsonAsync($"{path}/{master1}/comments",
            new { expectedVersion = docVersion, comment = "Revisión documental", requestId = Guid.NewGuid() });
        Assert.AreEqual(HttpStatusCode.OK, discussion.StatusCode, await discussion.Content.ReadAsStringAsync());
        using var staleDelete = await client.PostAsJsonAsync($"{path}/{master1}/review",
            new { expectedVersion = docVersion, decision = "REMOVED", reason = "QA" });
        Assert.AreEqual(HttpStatusCode.Conflict, staleDelete.StatusCode);
        var currentFamily = (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == master2);
        var withComment = currentFamily.GetProperty("versions").EnumerateArray().Single(v => v.GetProperty("storageFileId").GetGuid() == restoredFile);
        Assert.AreEqual(versionComment, withComment.GetProperty("comment").GetString());
        Assert.AreEqual("Maurice Lang", withComment.GetProperty("uploadedByName").GetString());
        using var removeCommented = await client.PostAsJsonAsync($"{path}/{master2}/versions/{withComment.GetProperty("id").GetGuid()}/remove",
            new { expectedVersion = currentFamily.GetProperty("version").GetInt64(), reason = "QA" });
        Assert.AreEqual(HttpStatusCode.OK, removeCommented.StatusCode, await removeCommented.Content.ReadAsStringAsync());
        Assert.AreEqual(versionComment, (await seed.DocumentVersions.AsNoTracking().SingleAsync(v => v.StorageFileId == restoredFile)).Comment);
        var audit = await seed.CaseAuditEntries.AsNoTracking().SingleAsync(a => a.CaseId == created.Id && a.ActionCode == "operations.document.comment.added");
        Assert.AreEqual("Revisión documental", JsonSerializer.Deserialize<JsonElement>(audit.AfterJson!).GetProperty("comment").GetString());
        Assert.IsTrue((await Get()).EnumerateArray().Any(d => d.GetProperty("id").GetGuid() == master2));
        using var replayAfterDelete = await Submit(restoredFile, null, comment: versionComment);
        Assert.AreEqual(HttpStatusCode.OK, replayAfterDelete.StatusCode);

        var now = DateTimeOffset.UtcNow;
        var legacyBooking = new OperationsDocument { CaseId = created.Id, OwnerStageId = owner.Id,
            DocumentTypeCode = "BOOKING", AccessClass = OperationsDocumentPolicy.Operational };
        var legacyBooking2 = new OperationsDocument { CaseId = created.Id, OwnerStageId = owner.Id,
            DocumentTypeCode = "BOOKING", AccessClass = OperationsDocumentPolicy.Operational };
        OperationsDocumentVersion LegacyVersion(OperationsDocument parent, int number, DateTimeOffset uploadedAt, string comment) => new()
        {
            DocumentId = parent.Id, VersionNumber = number, StorageFileId = Guid.NewGuid(), FileName = $"booking-{number}.pdf",
            MimeType = "application/pdf", UploadedBy = actor, UploadedAtUtc = uploadedAt, Comment = comment
        };
        var earlier = LegacyVersion(legacyBooking, 1, now.AddMinutes(1), "Reserva inicial");
        var later = LegacyVersion(legacyBooking2, 1, now, "Reserva corregida");
        earlier.UploadedBy = Guid.Empty;
        earlier.UploadedByName = "mlang";
        later.UploadedByName = "mlang";
        legacyBooking.Versions.Add(earlier);
        legacyBooking2.Versions.Add(later);
        seed.Documents.AddRange(legacyBooking, legacyBooking2);
        seed.CaseAuditEntries.AddRange(new OperationsCaseAuditEntry {
            CaseId = created.Id, EventId = Guid.NewGuid(), ActionCode = "operations.document.registered",
            OccurredAtUtc = now, AfterJson = JsonSerializer.Serialize(new { documentId = legacyBooking.Id, versionId = earlier.Id })
        }, new OperationsCaseAuditEntry {
            CaseId = created.Id, EventId = Guid.NewGuid(), ActionCode = "operations.document.registered",
            OccurredAtUtc = now.AddMinutes(1), AfterJson = JsonSerializer.Serialize(new { documentId = legacyBooking2.Id, versionId = later.Id })
        });
        await seed.SaveChangesAsync();
        var continued = await Register(Guid.NewGuid(), initial.Version, "BOOKING");
        Assert.AreEqual(3, continued.GetProperty("versionNumber").GetInt32());
        Assert.AreEqual(legacyBooking2.Id, continued.GetProperty("documentId").GetGuid());
        var booking = (await Get()).EnumerateArray().Where(d => d.GetProperty("documentTypeCode").GetString() == "BOOKING")
            .SelectMany(d => d.GetProperty("versions").EnumerateArray()).OrderBy(v => v.GetProperty("sequenceNumber").GetInt32()).ToArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, booking.Select(v => v.GetProperty("sequenceNumber").GetInt32()).ToArray());
        Assert.AreEqual("Reserva inicial", booking[0].GetProperty("comment").GetString());
        Assert.AreEqual("Reserva corregida", booking[1].GetProperty("comment").GetString());
        Assert.AreEqual("Maurice Lang", booking[0].GetProperty("uploadedByName").GetString());
        Assert.AreEqual("Maurice Lang", booking[1].GetProperty("uploadedByName").GetString());
        Assert.AreEqual("mlang", (await seed.DocumentVersions.AsNoTracking().SingleAsync(v => v.Id == earlier.Id)).UploadedByName);
        var generated = await Register(Guid.NewGuid(), initial.Version, "RECEIVED_DRAFT_HBL");
        Assert.AreEqual("Maurice Lang", (await Get()).EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == generated.GetProperty("documentId").GetGuid())
            .GetProperty("versions")[0].GetProperty("uploadedByName").GetString());

        var batchFiles = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var batch = new { ownerStageId = owner.Id, storageFileId = batchFiles[0], additionalStorageFileIds = batchFiles[1..],
            documentTypeCode = "BOOKING", expectedVersion = initial.Version, documentDepartmentCode = "DOCUMENTACION",
            comment = "Tres revisiones de reserva" };
        var concurrent = Register(Guid.NewGuid(), initial.Version, "BOOKING");
        using var batchResponse = await client.PostAsJsonAsync(path, batch);
        await concurrent;
        Assert.AreEqual(HttpStatusCode.Created, batchResponse.StatusCode, await batchResponse.Content.ReadAsStringAsync());
        var numbers = (await batchResponse.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Select(v => v.GetProperty("versionNumber").GetInt32()).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(numbers[0], batchFiles.Length).ToArray(), numbers);
        var storedBatch = await seed.DocumentVersions.AsNoTracking().Where(v => batchFiles.Contains(v.StorageFileId))
            .OrderBy(v => v.CanonicalVersionNumber).ToArrayAsync();
        CollectionAssert.AreEqual(batchFiles, storedBatch.Select(v => v.StorageFileId).ToArray());
        Assert.IsTrue(storedBatch.All(v => v.Comment == batch.comment));
        using var batchReplay = await client.PostAsJsonAsync(path, batch);
        Assert.AreEqual(HttpStatusCode.OK, batchReplay.StatusCode, await batchReplay.Content.ReadAsStringAsync());
        CollectionAssert.AreEqual(numbers, (await batchReplay.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Select(v => v.GetProperty("versionNumber").GetInt32()).ToArray());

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
    private sealed class StorageStub(Guid actor, HashSet<Guid> images, Guid secondActorFile, Guid secondActor) : HttpMessageHandler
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

    private sealed class DirectoryStub(Guid actor, Guid secondActor) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var users = new[] { new { id = actor, userName = "mlang", displayName = "Maurice Lang" },
                new { id = secondActor, userName = "sample", displayName = "Segundo Usuario" } };
            var directory = request.RequestUri!.AbsolutePath.EndsWith("/operations-directory");
            var items = directory ? users : users.Where(u => request.RequestUri.Query.Contains(u.id.ToString())).ToArray();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { total = items.Length, items }) });
        }
    }
}
