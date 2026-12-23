using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsBookingReferencePostgresTests
{
    [TestMethod]
    [DataRow("FCL", "MARITIME")]
    [DataRow("LCL", "MARITIME")]
    [DataRow("AIR", "AIR")]
    public async Task BookingReferenceOnlyIsAtomicAuditedAndDoesNotRegress(string modality, string transport)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = modality,
            Status = "APERTURA_VALIDADA", CreatedBy = actor, CustomerStatusNotes = "Unchanged" };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "READY" };
        db.AddRange(operation, stage);
        await db.SaveChangesAsync(ct);

        operation.OpeningDataJson = JsonSerializer.Serialize(new { transportType = transport, bookingNumber = "BK-123" });
        operation.Version++;
        await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor, db, false, ct, true);
        var progress = db.OriginProgress.Local.Single(x => x.CaseStageId == stage.Id);
        Assert.AreEqual("BOOKING_READY", progress.StatusCode);
        Assert.IsNull(progress.ActualDepartureAtUtc);
        var version = progress.Version;
        var message = db.OutboxMessages.Local.Single(x => x.EventName == "operations.origin.status-changed.v1");
        var eventId = message.EventId;
        using var payload = JsonDocument.Parse(message.PayloadJson);
        Assert.AreEqual(operation.Version, payload.RootElement.GetProperty("version").GetInt64());
        Assert.AreEqual(operation.Id, payload.RootElement.GetProperty("caseId").GetGuid());
        await db.SaveChangesAsync(ct);

        await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor, db, false, ct, true);
        Assert.AreEqual(version, progress.Version);
        operation.OpeningDataJson = JsonSerializer.Serialize(new { transportType = transport, bookingNumber = "" });
        await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor, db, false, ct, true);
        Assert.AreEqual("BOOKING_READY", progress.StatusCode);
        progress.StatusCode = modality == "AIR" ? "DEPARTURE_AIRPORT" : "PORT_OF_LOADING";
        operation.OpeningDataJson = JsonSerializer.Serialize(new { transportType = transport, bookingNumber = "BK-456" });
        await OperationsCaseWorkspaceEndpoints.TryAdvanceBookingAsync(operation, actor, db, false, ct, true);
        Assert.AreEqual(modality == "AIR" ? "DEPARTURE_AIRPORT" : "PORT_OF_LOADING", progress.StatusCode);
        Assert.AreEqual(version, progress.Version);
        await db.SaveChangesAsync(ct);
        var audits = await db.CaseAuditEntries.Where(x => x.CaseId == operation.Id && x.ActionCode == "operations.origin.status.changed").ToArrayAsync(ct);
        Assert.HasCount(1, audits);
        Assert.AreEqual(actor, audits[0].ActorUserId);
        StringAssert.Contains(audits[0].AfterJson!, "BOOKING_REFERENCE_SAVED");
        Assert.AreEqual("Unchanged", operation.CustomerStatusNotes);
        Assert.AreEqual("APERTURA_VALIDADA", operation.Status);
        Assert.IsFalse(await db.OriginTransfers.AnyAsync(x => x.CaseId == operation.Id, ct));
        Assert.IsTrue(await db.OutboxMessages.AnyAsync(x => x.EventId == eventId, ct));
        await tx.RollbackAsync(ct);
        db.ChangeTracker.Clear();
        Assert.IsFalse(await db.Cases.AnyAsync(x => x.Id == operation.Id, ct));
        Assert.IsFalse(await db.OutboxMessages.AnyAsync(x => x.EventId == eventId, ct));
    }
}
