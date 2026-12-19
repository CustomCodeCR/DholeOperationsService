using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsUnifiedDocumentPostgresTests
{
    [TestMethod]
    public async Task ReferenceEditsPreserveStorageAuditAndRefuseSharedMasterMutation()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var handler = new CreateManualCaseHandler(new OperationsCaseStore(db));
        var created = await handler.HandleAsync(new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var linked = await handler.HandleAsync(new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var owner = await db.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "DOCUMENTACION");
        var file = Guid.NewGuid();
        var document = new OperationsDocument { CaseId = created.Id, OwnerStageId = owner.Id, AccessClass = OperationsDocumentPolicy.Operational,
            DocumentDepartmentCode = "DOCUMENTACION", DocumentTypeCode = "SEA_WAYBILL", DocumentNumber = "MBL-A", Status = "APPROVED" };
        var version = new OperationsDocumentVersion { StorageFileId = file, StorageOwnerStageId = owner.Id, DocumentId = document.Id,
            VersionNumber = 1, UploadedBy = actor, FileName = "master.pdf", MimeType = "application/pdf", ReviewStatus = "APPROVED" };
        document.Versions.Add(version); document.CurrentVersionId = version.Id;
        db.Documents.Add(document); await db.SaveChangesAsync();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("scope", "operations.document.manage")], "test")) };
        var before = new JsonObject { ["mblNumber"] = "MBL-A" }; var after = new JsonObject { ["mblNumber"] = "MBL-B" };
        var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(after.ToJsonString())!;
        Assert.IsNull(await OperationsDocumentEndpoints.SyncOperationalNumbersAsync(db, created.Id, owner.Id, actor, http, patch, before, after, CancellationToken.None));
        await db.SaveChangesAsync();
        Assert.AreEqual("MBL-B", document.DocumentNumber);
        Assert.AreEqual("PENDING_REVIEW", document.Status);
        Assert.AreEqual("PENDING", version.ReviewStatus);
        Assert.AreEqual(file, version.StorageFileId);
        Assert.AreEqual(2L, document.Version);
        Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == created.Id && a.ActionCode == "operations.document.reference.updated"));
        db.DocumentCaseLinks.Add(new OperationsDocumentCaseLink { DocumentId = document.Id, CaseId = linked.Id, LinkedBy = actor });
        await db.SaveChangesAsync();
        before = after; after = new JsonObject { ["mblNumber"] = "MBL-C" };
        patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(after.ToJsonString())!;
        Assert.AreEqual("OPERATIONS_DOCUMENT_LINKED_NUMBER_IMMUTABLE",
            await OperationsDocumentEndpoints.SyncOperationalNumbersAsync(db, created.Id, owner.Id, actor, http, patch, before, after, CancellationToken.None));
        Assert.AreEqual("MBL-B", document.DocumentNumber);
        Assert.AreEqual(2L, document.Version);
    }

    [TestMethod]
    [DataRow("CANCELLED")]
    [DataRow("COMPLETED")]
    [DataRow("CLOSED")]
    public async Task SharedMasterUpdateInvalidatesTerminalProjectionWithoutMutatingCase(string status)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var handler = new CreateManualCaseHandler(new OperationsCaseStore(db));
        var created = await handler.HandleAsync(new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var linked = await handler.HandleAsync(new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var owner = await db.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "DOCUMENTACION");
        var document = new OperationsDocument { CaseId = created.Id, OwnerStageId = owner.Id, AccessClass = OperationsDocumentPolicy.Operational,
            DocumentDepartmentCode = "DOCUMENTACION", DocumentTypeCode = "SEA_WAYBILL", DocumentNumber = "MBL-A", Status = "APPROVED" };
        var version = new OperationsDocumentVersion { StorageFileId = Guid.NewGuid(), StorageOwnerStageId = owner.Id, DocumentId = document.Id,
            VersionNumber = 1, UploadedBy = actor, FileName = "master.pdf", MimeType = "application/pdf", ReviewStatus = "APPROVED" };
        document.Versions.Add(version); document.CurrentVersionId = version.Id;
        db.Documents.Add(document);
        db.DocumentCaseLinks.Add(new OperationsDocumentCaseLink { DocumentId = document.Id, CaseId = linked.Id, LinkedBy = actor });
        var terminal = await db.Cases.SingleAsync(c => c.Id == linked.Id);
        terminal.Status = status;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var before = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == linked.Id);
        var auditCount = await db.CaseAuditEntries.CountAsync(a => a.CaseId == linked.Id);
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var current = await db.Documents.SingleAsync(d => d.Id == document.Id);
            current.DocumentNumber = "MBL-B"; current.Version++;
            var reconcile = await OperationsDocumentEndpoints.NotifyLinkedCases(db, current, "mblNumber", actor, CancellationToken.None);
            Assert.AreEqual(0, reconcile.Length);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        var after = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == linked.Id);
        Assert.AreEqual(before.Status, after.Status);
        Assert.AreEqual(before.Version, after.Version);
        Assert.AreEqual(before.UpdatedAtUtc, after.UpdatedAtUtc);
        Assert.AreEqual(before.OpeningDataJson, after.OpeningDataJson);
        Assert.AreEqual(auditCount, await db.CaseAuditEntries.CountAsync(a => a.CaseId == linked.Id));
        Assert.AreEqual("MBL-B", (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == document.Id)).DocumentNumber);
        var messages = await db.OutboxMessages.AsNoTracking().Where(m => m.EventName == "operations.document.master.updated.v1")
            .Select(m => m.PayloadJson).ToArrayAsync();
        Assert.IsTrue(messages.Select(m => JsonNode.Parse(m)).Any(m => m?["caseId"]?.GetValue<Guid>() == linked.Id &&
            m?["documentId"]?.GetValue<Guid>() == document.Id));
    }
}
