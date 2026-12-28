using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsPanamaHandoffPostgresTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task VerifiedArrivalClosesTransitRepairsChecklistQueuesPanamaAndIsIdempotent(bool historicallyClosed)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid(); var company = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 1m, actor, "CN", "CR"), ct);
        var operation = await db.Cases.SingleAsync(c => c.Id == created.Id, ct);
        operation.Status = "ACTIVE";
        var transit = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "TRANSITO", Status = historicallyClosed ? "COMPLETED" : "IN_PROGRESS" };
        var panama = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "PANAMA", Status = "WAITING_ARRIVAL" };
        var final = await db.CaseStages.SingleAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "COSTA_RICA", ct);
        Assert.AreEqual("WAITING_ARRIVAL", final.Status);
        var stages = new[] { transit, panama, final };
        db.Set<OperationsCaseStage>().AddRange(transit, panama);
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit-" + Guid.NewGuid() };
        db.Teams.Add(team); transit.TeamId = team.Id;
        var service = new OperationsCaseServiceLine { CaseId = operation.Id, ServiceCode = "PA-TRANSFER", ServiceName = "Panama transfer", CreatedBy = actor };
        db.CaseServiceLines.Add(service);
        var port = Guid.NewGuid(); var plan = Guid.NewGuid();
        var entry = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = plan, Sequence = 1, TransportCode = "MARITIME",
            FromCountryCode = "CN", ToCountryCode = "PA", FromLocationId = Guid.NewGuid(), ToLocationId = port,
            FromLabel = "Origin", ToLabel = "Panama", TransitStageId = transit.Id, DestinationStageId = panama.Id,
            DestinationKind = "ENTRY_TRANSFER", DestinationServiceLineId = service.Id, Status = "COMPLETED",
            ActualDepartureAtUtc = now.AddDays(-2), ActualArrivalAtUtc = now.AddDays(-1), CreatedBy = actor, CreatedAtUtc = now };
        var road = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = plan, Sequence = 2, TransportCode = "ROAD",
            FromCountryCode = "PA", ToCountryCode = "CR", FromLocationId = port, ToLocationId = Guid.NewGuid(),
            FromLabel = "Panama", ToLabel = "Final", TransitStageId = transit.Id, DestinationStageId = final.Id,
            DestinationKind = "FINAL", CreatedBy = actor, CreatedAtUtc = now };
        db.ItineraryLegs.AddRange(entry, road);
        var transfer = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = transit.Id, OwnerTeamId = team.Id,
            RuleCode = "TRANSIT_2027_DESTINATION_HANDOVER", Title = "Transfer", CreatedBy = actor };
        var unrelated = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = transit.Id, Title = "Unrelated", CreatedBy = actor };
        db.CaseTasks.AddRange(transfer, unrelated);
        if (!historicallyClosed) db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = transit.Id, TeamId = team.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m });
        await db.SaveChangesAsync(ct);
        var route = OperationsPanamaHandoffPolicy.Route([entry, road]);
        Assert.IsNotNull(route);
        Assert.IsTrue(await OperationsPanamaHandoff.ApplyAsync(db, operation, route!, stages, actor, now, ct));
        await db.SaveChangesAsync(ct);
        Assert.AreEqual("COMPLETED", transit.Status);
        Assert.AreEqual("COMPLETED", transfer.Status);
        Assert.AreEqual("PENDING", unrelated.Status);
        Assert.AreEqual("PENDING", panama.Status);
        Assert.AreEqual("WAITING_ARRIVAL", final.Status);
        Assert.AreEqual(0, await db.StageAssignments.CountAsync(a => a.CaseStageId == transit.Id && a.ReleasedAtUtc == null, ct));
        Assert.IsTrue(OperationsPanamaHandoffPolicy.TransferRecorded(route, transit.Status, panama.Status, now));
        Assert.IsFalse(await OperationsPanamaHandoff.ApplyAsync(db, operation, route!, stages, actor, now, ct));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == panama.Id && a.ActionCode == "operations.workflow.stage.queued", ct));
    }
}
