using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRoutingModificationPostgresTests
{
    private sealed class EligibleOperators : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task RouteSummaryIncludesEveryPlannedStageAndLegBeforeMaterialization(int hubs)
    {
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), OpeningDataJson = "{}" };
        var kinds = new[] { "ORIGIN", "TRANSIT" }.Concat(Enumerable.Repeat("HUB", hubs)).Append("DESTINATION").ToArray();
        var stages = kinds.Select((kind, index) => new DynamicRoutingStage(Guid.NewGuid(), index + 1, kind,
            Guid.NewGuid(), kind + index, "CR", null, "ROAD", "LTL", kind, null, kind, "PLANNED",
            null, null, null, null, null, false, null)).ToArray();
        var legs = stages.Skip(1).Zip(stages).Select((pair, index) => new DynamicRoutingSegment(
            Guid.NewGuid(), index + 1, pair.Second.LocationId, pair.First.LocationId, "CR", "CR", "ROAD", "LTL", false)).ToArray();
        var plan = new DynamicRoutingPlan(operation.Id, operation.Version, stages, [], []) { Segments = legs };
        db.Add(new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE", PlanJson = JsonSerializer.Serialize(plan) });
        db.Add(new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = stages[0].Id,
            Sequence = 1, Kind = "ORIGIN", DepartmentCode = "ORIGIN", Status = "COMPLETED", PlanJson = "{}" });
        await db.SaveChangesAsync();

        var actual = await OperationsRouteSummary.ReadAsync(db, operation, null!, CancellationToken.None);

        CollectionAssert.AreEqual(kinds, actual.Stages!.Select(s => s.Kind).ToArray());
        CollectionAssert.AreEqual(legs.Select(leg => leg.Id).ToArray(), actual.Legs.Select(leg => leg.Id).ToArray());
        Assert.AreEqual("COMPLETED", actual.Stages![0].Status);
        Assert.IsTrue(actual.Stages.Skip(1).All(s => s.Status == "PENDING"));
        Assert.AreEqual(1, await db.RoutingExecutionStages.CountAsync());
    }

    [TestMethod]
    public async Task ReassignsTheActiveStageAndPreservesCompletedWorkAndPriorOwnership()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), Idtra = "QA" + Guid.NewGuid().ToString("N")[..24],
            ModalityCode = "LCL", Status = "ACTIVE", CreatedBy = Guid.NewGuid() };
        var user = Guid.NewGuid();
        var previousTeam = new OperationsTeam { CompanyId = operation.CompanyId, Name = "Previous", DepartmentCode = "TRANSITO" };
        var targetTeam = new OperationsTeam { CompanyId = operation.CompanyId, Name = "Target", DepartmentCode = "TRANSITO",
            Members = [new() { UserId = user, IsAvailable = true, CapacityPoints = 10 }] };
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Origin", "ORI", "CN");
        var poe = new RoutingScopePoint(Guid.NewGuid(), "Entry", "ENT", "PA");
        var commercial = new QuotedRoutingScope(1, "CIF", null, "IMPORT", "LCL", "MARITIME", pol, poe, null,
            null, null, null, null, [], [], false, false, false, false, false, false, true, []);
        var first = new DynamicRoutingStage(Guid.NewGuid(), 1, "TRANSIT", pol.Id, pol.Name, "CN", null, "MARITIME", "LCL",
            "TRANSITO", previousTeam.Id, previousTeam.Name, "PLANNED", null, null, null, null, null, false, null);
        var next = first with { Id = Guid.NewGuid(), Sequence = 2, LocationId = poe.Id, LocationLabel = poe.Name,
            Country = "PA", PreviousStageId = first.Id };
        var before = new DynamicRoutingPlan(operation.Id, operation.Version, [first, next], [previousTeam.Id], []);
        var checklist = JsonSerializer.Serialize(new[] { new RoutingExecutionCheck("DONE", "Completed work", true,
            false, false, CompletedBy: user) });
        var finished = Stage(first, "COMPLETED");
        var active = Stage(next, "READY");
        db.AddRange(operation, previousTeam, targetTeam, finished, active, new OperationsRoutingExecution
        {
            CaseId = operation.Id, State = "ACTIVE", PlanJson = JsonSerializer.Serialize(before),
            Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, Guid.Empty)
        });
        await db.SaveChangesAsync();
        var revised = before with { Stages = [first with { TeamId = targetTeam.Id },
            next with { TeamId = targetTeam.Id, TeamName = targetTeam.Name }], ParticipatingTeamIds = [targetTeam.Id] };
        var error = await OperationsRoutingModification.ApplyAsync(db, operation, new(revised, commercial, [], Guid.Empty),
            operation.CreatedBy, new EligibleOperators(), CancellationToken.None);

        Assert.IsNull(error);
        Assert.AreEqual("COMPLETED", finished.Status);
        Assert.AreEqual(previousTeam.Id, finished.TeamId);
        Assert.AreEqual("SUPERSEDED", active.Status);
        Assert.AreEqual(checklist, active.ChecklistJson);
        var current = await db.RoutingExecutionStages.SingleAsync(s => s.CaseId == operation.Id && s.Status == "READY");
        Assert.AreEqual(targetTeam.Id, current.TeamId);
        Assert.AreEqual(user, current.AssigneeId);
        Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id &&
            a.ActionCode == "operations.routing.modification.applied" && a.BeforeJson != null && a.AfterJson != null));

        OperationsRoutingExecutionStage Stage(DynamicRoutingStage definition, string status) => new()
        {
            CaseId = operation.Id, PlanStageId = definition.Id, Sequence = definition.Sequence, DepartmentCode = "TRANSITO",
            TeamId = previousTeam.Id, Kind = definition.Kind, Status = status, AssigneeId = user,
            PlanJson = JsonSerializer.Serialize(definition), ChecklistJson = checklist
        };
    }
}
