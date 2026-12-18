using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCaseLastUpdateTests
{
    [TestMethod]
    public async Task HistoricalAndRelatedClocksAreReadWithoutChangingCaseOrVersion()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var baseline = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var operation = new OperationsCase
        {
            Idtra = Guid.NewGuid().ToString("N"), CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(),
            ExecutiveUserId = Guid.NewGuid(), CreatedBy = Guid.NewGuid(), ModalityCode = "FCL",
            CreatedAtUtc = baseline, UpdatedAtUtc = baseline
        };
        var other = new OperationsCase
        {
            Idtra = Guid.NewGuid().ToString("N"), CompanyId = operation.CompanyId, AccountId = Guid.NewGuid(),
            ExecutiveUserId = Guid.NewGuid(), CreatedBy = operation.CreatedBy, ModalityCode = "LCL",
            CreatedAtUtc = baseline, UpdatedAtUtc = baseline
        };
        db.Cases.AddRange(operation, other);
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;
        Assert.AreEqual(baseline, await OperationsCaseLastUpdate.ReadAsync(db, operation.Id, baseline, ct));
        db.InternalNotes.Add(new OperationsInternalNote
        {
            CaseId = operation.Id, CreatedBy = operation.CreatedBy, Body = "Historical note",
            CreatedAtUtc = baseline.AddDays(1), UpdatedAtUtc = baseline.AddDays(1)
        });
        db.InternalNotes.Add(new OperationsInternalNote
        {
            CaseId = other.Id, CreatedBy = other.CreatedBy, Body = "Other case",
            CreatedAtUtc = baseline.AddDays(10), UpdatedAtUtc = baseline.AddDays(10)
        });
        await db.SaveChangesAsync();
        Assert.AreEqual(baseline.AddDays(1), await OperationsCaseLastUpdate.ReadAsync(db, operation.Id, baseline, ct));
        db.CaseTasks.Add(new OperationsCaseTask
        {
            CaseId = operation.Id, Title = "Checklist",
            CreatedBy = operation.CreatedBy, CreatedAtUtc = baseline.AddDays(1), UpdatedAtUtc = baseline.AddDays(2)
        });
        db.CaseAuditEntries.Add(new OperationsCaseAuditEntry
        {
            CaseId = operation.Id, ActorUserId = operation.CreatedBy, EventId = Guid.NewGuid(),
            ActionCode = "operations.document.registered", OccurredAtUtc = baseline.AddDays(3)
        });
        await db.SaveChangesAsync();
        Assert.AreEqual(baseline.AddDays(3), await OperationsCaseLastUpdate.ReadAsync(db, operation.Id, baseline, ct));
        Assert.AreEqual(baseline.AddDays(3), await OperationsCaseLastUpdate.ReadAsync(db, operation.Id, baseline, ct));
        operation.CustomerStatusNotes = "Carga confirmada";
        operation.CustomerStatusVersion++;
        OperationsAuditWriter.Case(db, operation.Id, null, operation.CreatedBy, "operations.customer-status.updated",
            new { body = "", version = 0 }, new { body = operation.CustomerStatusNotes, version = operation.CustomerStatusVersion });
        await db.SaveChangesAsync();
        var statusAudit = await db.CaseAuditEntries.AsNoTracking().SingleAsync(a =>
            a.CaseId == operation.Id && a.ActionCode == "operations.customer-status.updated");
        Assert.AreEqual(operation.CreatedBy, statusAudit.ActorUserId);
        Assert.AreEqual(statusAudit.OccurredAtUtc, await OperationsCaseLastUpdate.ReadAsync(db, operation.Id, baseline, ct));
        var persisted = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id);
        Assert.AreEqual("Carga confirmada", persisted.CustomerStatusNotes);
        Assert.AreEqual(1L, persisted.CustomerStatusVersion);
        Assert.AreEqual(baseline, persisted.UpdatedAtUtc);
        Assert.AreEqual(1L, persisted.Version);
        await tx.RollbackAsync();
    }
}
