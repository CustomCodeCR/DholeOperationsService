using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsTrackingMigrationPostgresTests
{
    [TestMethod]
    public async Task BackfillRetainsCancelledTrackingAndRestoresCancellationGuard()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var dbName = "ops_tracking_" + Guid.NewGuid().ToString("N")[..12];
        var adminBuilder = new NpgsqlConnectionStringBuilder(connection!) { Database = "postgres" };
        var testBuilder = new NpgsqlConnectionStringBuilder(connection!) { Database = dbName };
        await using var admin = new NpgsqlConnection(adminBuilder.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {dbName}", admin))
            await create.ExecuteNonQueryAsync();

        try
        {
            await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
                .UseNpgsql(testBuilder.ConnectionString).Options);
            await db.Database.MigrateAsync();
            var operation = new OperationsCase
            {
                CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
                CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
                SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "ACTIVE",
                OpeningDataJson = """{"originDetails":{"tracking":"000-#ABC/9"}}"""
            };
            db.Cases.Add(operation);
            await db.SaveChangesAsync();
            operation.Status = "CANCELLED";
            operation.CancellationReason = "Synthetic QA";
            operation.CancelledBy = operation.CreatedBy;
            operation.CancelledByName = "QA";
            operation.CancelledAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            // Recreate the pre-tracking schema only in this disposable database.
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await db.Database.ExecuteSqlRawAsync("""
                    ALTER TABLE operations.operations_cases DROP COLUMN tracking_number, DROP COLUMN tracking_number_version;
                    """);
                var migration = new OperationsTrackingNumber20261219();
                foreach (var sql in migration.UpOperations.OfType<SqlOperation>())
                {
                    // EF ExecuteSqlRaw parses JSON path braces as format placeholders.
                    await using var command = db.Database.GetDbConnection().CreateCommand();
                    command.Transaction = tx.GetDbTransaction();
                    command.CommandText = sql.Sql;
                    await command.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            }
            var restored = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == operation.Id);
            Assert.AreEqual("000-#ABC/9", restored.TrackingNumber);
            Assert.AreEqual("CANCELLED", restored.Status);
            Assert.AreEqual("Synthetic QA", restored.CancellationReason);
            var error = await Assert.ThrowsExactlyAsync<PostgresException>(async () =>
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE operations.operations_cases SET tracking_number='forbidden' WHERE id={operation.Id}"));
            Assert.AreEqual("P0001", error.SqlState);
            Assert.AreEqual("OPERATIONS_CASE_CANCELLED", error.MessageText);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
