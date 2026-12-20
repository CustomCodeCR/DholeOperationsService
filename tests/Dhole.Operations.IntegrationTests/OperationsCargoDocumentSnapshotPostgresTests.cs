using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCargoDocumentSnapshotPostgresTests
{
    [TestMethod]
    public async Task AppendOnlyRevisionsSurviveCargoChangesAndRejectMutation()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var db = new OperationsDbContext(options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(c => c.Id == created.Id);
        OperationsCargoDocumentSnapshot Capture(int version, Guid request)
        {
            var cargo = OperationsDocumentCargo.Build("PACKING_LIST", null, null, [operation]);
            var now = DateTimeOffset.UtcNow;
            var payload = JsonSerializer.Serialize(OperationsDocumentCargo.Capture(cargo, actor, now, version), OperationsDocumentCargo.Json);
            return new OperationsCargoDocumentSnapshot { CompanyId = company, AnchorCaseId = operation.Id, SourceCaseIds = [operation.Id], ScopeKey = $"case:{operation.Id:D}",
                Kind = "PACKING_LIST", VersionNumber = version, RequestId = request, CreatedBy = actor, CreatedAtUtc = now,
                CargoFingerprint = OperationsDocumentCargo.Fingerprint(cargo), PayloadJson = payload, PayloadSha256 = OperationsDocumentCargo.Hash(payload) };
        }
        var first = Capture(1, Guid.NewGuid());
        db.CargoDocumentSnapshots.Add(first); await db.SaveChangesAsync();
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        opening["cargoDescription"] = "Descripción nueva";
        operation.OpeningDataJson = opening.ToJsonString();
        var second = Capture(2, Guid.NewGuid());
        db.CargoDocumentSnapshots.Add(second); await db.SaveChangesAsync();
        Assert.AreNotEqual(first.CargoFingerprint, second.CargoFingerprint);
        db.ChangeTracker.Clear();
        var records = await db.CargoDocumentSnapshots.AsNoTracking().Where(s => s.AnchorCaseId == created.Id).OrderBy(s => s.VersionNumber).ToArrayAsync();
        Assert.AreEqual(2, records.Length);
        Assert.AreEqual(first.PayloadJson, records[0].PayloadJson);
        Assert.AreEqual(first.PayloadSha256, OperationsDocumentCargo.Hash(records[0].PayloadJson));
        await Assert.ThrowsExactlyAsync<PostgresException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE operations.operations_cargo_document_snapshots SET payload_json = 'tampered' WHERE id = {first.Id}"));
        await Assert.ThrowsExactlyAsync<PostgresException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM operations.operations_cargo_document_snapshots WHERE id = {first.Id}"));
        await using var fresh = new OperationsDbContext(options);
        fresh.CargoDocumentSnapshots.Add(Capture(2, Guid.NewGuid()));
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => fresh.SaveChangesAsync());
    }
}
