using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCancellationPostgresTests
{
    [TestMethod]
    public async Task CancelledAggregateCannotBeReactivatedOrModified()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(),
            ExecutiveUserId = Guid.NewGuid(), CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "ACTIVE" };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        db.AddRange(operation, stage);
        await db.SaveChangesAsync();
        operation.Status = "CANCELLED";
        operation.CancellationReason = "Prueba de cancelación";
        operation.CancelledBy = operation.CreatedBy;
        operation.CancelledByName = "QA";
        operation.CancelledAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        await tx.CreateSavepointAsync("guard");
        await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE operations.operations_cases SET status='ACTIVE' WHERE id={operation.Id}"));
        await tx.RollbackToSavepointAsync("guard");
        await Assert.ThrowsExactlyAsync<Npgsql.PostgresException>(async () =>
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE operations.operations_case_stages SET status='COMPLETED' WHERE id={stage.Id}"));
        await tx.RollbackToSavepointAsync("guard");
        Assert.AreEqual("CANCELLED", await db.Cases.Where(x => x.Id == operation.Id).Select(x => x.Status).SingleAsync());
        Assert.AreEqual("IN_PROGRESS", await db.CaseStages.Where(x => x.Id == stage.Id).Select(x => x.Status).SingleAsync());
        await tx.RollbackAsync();
    }
}
