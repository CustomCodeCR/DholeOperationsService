using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsDestinationPlanningPostgresTests
{
    [TestMethod]
    public async Task DiagnosisAndRepairAreIdempotentAndPreserveActiveOrigin()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", OriginCountryCode = "CN", DestinationCountryCode = "CR",
            ModalityCode = "FCL", Status = "ACTIVE",
            OpeningDataJson = """{"shipmentType":"FCL","transportType":"MARITIME","pol":"Shanghai","poe":"Caldera","pod":"San José","entryCountryCode":"CR"}"""
        };
        var origin = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COSTA_RICA", Name = "Operaciones Costa Rica" };
        db.AddRange(operation, origin, team);
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;
        var count = await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, false, ct);
        Assert.IsGreaterThan(1, count);
        Assert.IsFalse(await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "COSTA_RICA"));
        Assert.IsFalse(await db.CaseTasks.AnyAsync(t => t.CaseId == operation.Id));
        Assert.AreEqual(count, await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct));
        await db.SaveChangesAsync();
        var destination = await db.CaseStages.AsNoTracking().SingleAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "COSTA_RICA");
        Assert.AreEqual("WAITING_ARRIVAL", destination.Status);
        Assert.AreEqual(team.Id, destination.TeamId);
        Assert.IsNull(destination.StartedAtUtc);
        var tasks = await db.CaseTasks.AsNoTracking().Where(t => t.CaseStageId == destination.Id).ToArrayAsync();
        Assert.HasCount(count - 1, tasks);
        Assert.IsTrue(tasks.All(t => t.Status == "PENDING"));
        Assert.AreEqual(0, await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct));
        await db.SaveChangesAsync();
        Assert.AreEqual("ACTIVE", (await db.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id)).Status);
        Assert.AreEqual("IN_PROGRESS", (await db.CaseStages.AsNoTracking().SingleAsync(s => s.Id == origin.Id)).Status);
        Assert.HasCount(tasks.Length, await db.CaseTasks.AsNoTracking().Where(t => t.CaseStageId == destination.Id).ToArrayAsync());
        await transaction.RollbackAsync();
    }

    [TestMethod]
    public async Task UnassignedDestinationRetainsPlannedRulesAndCannotStart()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", OriginCountryCode = "CN", DestinationCountryCode = "CR",
            ModalityCode = "FCL", Status = "ACTIVE",
            OpeningDataJson = """{"shipmentType":"FCL","transportType":"MARITIME","entryCountryCode":"CR"}"""
        };
        db.Add(operation);
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;
        Assert.IsGreaterThan(1, await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct));
        await db.SaveChangesAsync();
        var destination = await db.CaseStages.AsNoTracking().SingleAsync(s => s.CaseId == operation.Id);
        Assert.IsNull(destination.TeamId);
        Assert.IsNull(destination.StartedAtUtc);
        Assert.AreEqual("WAITING_ARRIVAL", destination.Status);
        Assert.IsTrue(await db.CaseTasks.AnyAsync(t => t.CaseStageId == destination.Id && t.Status == "PENDING"));
        Assert.AreEqual(0, await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct));
        await transaction.RollbackAsync();
    }

    [DataRow("FTL", "GT", "CR", "CR", true)]
    [DataRow("LTL", "BZ", "CR", "CR", true)]
    [DataRow("FTL", "PA", "CR", "CR", false)]
    [DataRow("LTL", "HN", "CR", "PA", false)]
    [DataRow("FTL", "CR", "CR", "CR", false)]
    [DataRow("FCL", "GT", "CR", "CR", false)]
    [TestMethod]
    public async Task PlannedCostaRicaDestinationUsesLocalOwnerWithoutStartingStage(string mode, string from, string to, string entry, bool previouslyRegional)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            CreatedBy = Guid.NewGuid(), Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24],
            SeriesCode = "IDTRA", OriginCountryCode = from, DestinationCountryCode = to,
            ModalityCode = mode, Status = "ACTIVE",
            OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new { shipmentType = mode, entryCountryCode = entry })
        };
        var local = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COSTA_RICA", Name = "Operaciones Costa Rica" };
        var regionalTeam = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN",
            Name = Dhole.Operations.Domain.Services.OperationsOriginRouting.CentralAmericaTeam };
        var previousTeam = previouslyRegional ? regionalTeam.Id : local.Id;
        var destination = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COSTA_RICA", Status = "WAITING_ARRIVAL", TeamId = previousTeam };
        var task = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = destination.Id, Title = "Existing task",
            Status = "PENDING", OwnerTeamId = previousTeam, CreatedBy = operation.CreatedBy };
        db.AddRange(operation, local, regionalTeam, destination, task);
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;
        await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, false, ct);
        Assert.AreEqual(previousTeam, (await db.CaseStages.AsNoTracking().SingleAsync(s => s.Id == destination.Id)).TeamId);
        await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct);
        await db.SaveChangesAsync();
        var result = await db.CaseStages.AsNoTracking().SingleAsync(s => s.Id == destination.Id);
        Assert.AreEqual(local.Id, result.TeamId);
        Assert.AreEqual("WAITING_ARRIVAL", result.Status);
        Assert.IsNull(result.StartedAtUtc);
        Assert.AreEqual(local.Id, (await db.CaseTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id)).OwnerTeamId);
        Assert.IsFalse(await db.StageAssignments.AnyAsync(a => a.CaseStageId == destination.Id));
        Assert.AreEqual(0, await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct));
        await transaction.RollbackAsync();
    }
}
