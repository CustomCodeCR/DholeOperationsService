using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsOriginTransferPostgresTests
{
    private sealed class EligibleUsers : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<OperationsAssignmentRecipient?> GetRecipientAsync(Guid userId, CancellationToken ct)
            => Task.FromResult<OperationsAssignmentRecipient?>(new("operator@example.test"));
    }

    private static OperationsDbContext Db()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        return new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection).Options);
    }

    [TestMethod]
    public async Task ValidatedOriginStageUsesExistingPoolWithoutDuplicateAssignmentsOrProgress()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var operatorId = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db))
            .HandleAsync(new CreateManualCaseCommand(company, Guid.NewGuid(),
                Guid.NewGuid(), "FCL", 1, 2m, reviewer, "CN", "CR"),
                CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "APERTURA_VALIDADA";
        var origin = new OperationsCaseStage {
            CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING"
        };
        db.CaseStages.Add(origin);
        var team = new OperationsTeam {
            CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN",
            Name = "Origen-" + Guid.NewGuid().ToString("N"),
            Members = [new OperationsTeamMember { UserId = operatorId,
                IsAvailable = true, CapacityPoints = 10m }]
        };
        db.Teams.Add(team);
        db.AssignmentRules.Add(new OperationsAssignmentRule {
            TeamId = team.Id, DepartmentCode = "COORDINACION_ORIGEN",
            ModalityCode = "FCL", OriginCountryCode = "CN", IsActive = true
        });
        await db.SaveChangesAsync();

        var handler = new AssignStageHandler(new OperationsCaseStore(db, new EligibleUsers()));
        var first = await handler.HandleAsync(
            new AssignStageCommand(created.Id, origin.Id, reviewer), CancellationToken.None);
        Assert.IsNotNull(first);
        Assert.AreEqual(team.Id, first.TeamId);
        Assert.AreEqual(operatorId, first.UserId);
        var second = await handler.HandleAsync(
            new AssignStageCommand(created.Id, origin.Id, reviewer), CancellationToken.None);
        Assert.IsNull(second, "Retries must not create another stage assignment.");

        await using var verify = Db();
        Assert.AreEqual(1, await verify.StageAssignments.CountAsync(x =>
            x.CaseStageId == origin.Id && x.ReleasedAtUtc == null));
        var progress = await verify.OriginProgress.SingleAsync(x => x.CaseStageId == origin.Id);
        Assert.AreEqual("ORIGIN_COORDINATION", progress.StatusCode);
        Assert.AreEqual("READY", await verify.CaseStages.Where(x => x.Id == origin.Id)
            .Select(x => x.Status).SingleAsync());
        // payload_json is PostgreSQL jsonb. A string.Contains inside the
        // EF SQL predicate becomes LIKE(jsonb), which PostgreSQL rejects.
        var events = await verify.OutboxMessages
            .Where(x => x.EventName == "operations.origin.assigned.v1")
            .Select(x => x.PayloadJson).ToArrayAsync();
        var notifications = await verify.OutboxMessages
            .Where(x => x.EventName == "notifications.notification.requested")
            .Select(x => x.PayloadJson).ToArrayAsync();
        var channels = new List<string>();
        foreach (var json in notifications)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("entityId").GetString() != created.Id.ToString("D") ||
                root.GetProperty("notificationType").GetString() != "operations.origin.assigned") continue;
            Assert.AreEqual(operatorId.ToString("D"), root.GetProperty("recipients")[0].GetProperty("userId").GetString());
            channels.Add(root.GetProperty("channel").GetString()!);
        }
        CollectionAssert.AreEquivalent(new[] { "System", "Email" }, channels.ToArray());
        Assert.AreEqual(1, events.Count(json =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.GetProperty("caseId").GetGuid() == created.Id;
        }));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FclDepartureWithOrdinaryDepartmentMembersRecoversAndAssignsTransitOnce(bool missingDocumentation)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var docUser = Guid.NewGuid(); var transitUser = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "ACTIVE";
        operation.OpeningDataJson = """{"shipmentType":"FCL","transportType":"MARITIME","pol":"Qingdao","poe":"Balboa","pod":"San Jose","incoterm":"FOB","equipment":[{"quantity":1,"equipmentType":"40HC"}],"equipmentUnits":[{"containerNumber":"ABC","sealNumber":"SEAL","equipmentLoadedDate":"2020-01-01"}],"packageCount":1,"actualWeightKg":100,"volumeCbm":1,"bookingNumber":"BK","mblNumber":"MBL-TEST","bookingConfirmedDate":"2020-01-01","shippingOrderDate":"2020-01-01","cargoReadyDate":"2020-01-01","etm":"2020-01-02","eta":"2020-01-03","cutoffSiAt":"2020-01-01T00:00Z","siSentAt":"2020-01-01T00:00Z","cutoffVgmAt":"2020-01-01T00:00Z","vgmSentAt":"2020-01-01T00:00Z","cutoffCyAt":"2020-01-01T00:00Z","terminalDeliveredAt":"2020-01-01T00:00Z"}""";
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origin", Members = [new OperationsTeamMember { UserId = actor }] };
        var docTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "DOCUMENTACION", Name = "Docs", Members = [new OperationsTeamMember { UserId = docUser }] };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit", Members = [new OperationsTeamMember { UserId = transitUser }] };
        // Two active Documentation teams without a route-specific rule previously
        // prevented prealert and therefore stranded the confirmed departure.
        var otherDocUser = Guid.NewGuid();
        var otherDocTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "DOCUMENTACION", Name = "Other Docs", Members = [new OperationsTeamMember { UserId = otherDocUser }] };
        db.Teams.AddRange(originTeam,transitTeam);
        if (!missingDocumentation) db.Teams.AddRange(docTeam,otherDocTeam);
        var origin = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS", TeamId = originTeam.Id };
        db.CaseStages.Add(origin);
        db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = origin.Id, TeamId = originTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1 });
        var eventId = Guid.NewGuid();
        db.OriginProgress.Add(new OperationsOriginProgress { CaseStageId = origin.Id, StatusCode = "IN_TRANSIT", ActualDepartureAtUtc = DateTimeOffset.UtcNow.AddDays(-1), DepartureSource = "MANUAL_DATE", DepartureEventId = eventId });
        Dhole.Operations.Persistence.Audit.OperationsAuditWriter.Case(db, created.Id, origin.Id, actor, "operations.origin.departure.confirmed", null, new { eventId });
        var rules = Dhole.Operations.Domain.Services.OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN","FCL","CR",operation.OpeningDataJson, [], "CN", []);
        foreach (var rule in rules)
        {
            var automatic = rule.Code is "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER";
            db.CaseTasks.Add(new OperationsCaseTask { CaseId = created.Id, CaseStageId = origin.Id, RuleCode = rule.Code, Title = rule.Title, AutomaticTrigger = rule.Trigger, Status = automatic ? "PENDING" : "COMPLETED", CompletedAtUtc = automatic ? null : DateTimeOffset.UtcNow, CreatedBy = actor });
        }
        await db.SaveChangesAsync();
        await using (var repair = Db())
        {
            await using var tx = await repair.Database.BeginTransactionAsync();
            await OperationsChecklistSynchronizer.ReconcileAsync(repair, created.Id, CancellationToken.None);
            await repair.SaveChangesAsync(); await tx.CommitAsync();
        }
        await using var verify = Db();
        Assert.AreEqual("COMPLETED", await verify.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
        var transit = await verify.CaseStages.SingleAsync(x => x.CaseId == created.Id && x.DepartmentCode == "TRANSITO");
        Assert.AreEqual("PENDING", transit.Status);
        var result = await new AssignStageHandler(new OperationsCaseStore(verify,new EligibleUsers())).HandleAsync(new AssignStageCommand(created.Id, transit.Id, actor), CancellationToken.None);
        Assert.IsNotNull(result); Assert.AreEqual(transitTeam.Id, result.TeamId); Assert.AreEqual(transitUser,result.UserId);
        if (missingDocumentation)
        {
            Assert.IsTrue(await verify.CaseAuditEntries.AnyAsync(x => x.CaseStageId == origin.Id && x.ActionCode == "operations.origin.prealert.documentation.routing-pending"));
            Assert.IsFalse(await verify.CaseAuditEntries.AnyAsync(x => x.CaseStageId == origin.Id && x.ActionCode == "operations.origin.prealert.queued"));
            await using var setup = Db();
            setup.Teams.AddRange(docTeam,otherDocTeam);
            await setup.SaveChangesAsync();
        }
        await using (var repair = Db())
        {
            await using var tx = await repair.Database.BeginTransactionAsync();
            await OperationsChecklistSynchronizer.ReconcileAsync(repair, created.Id, CancellationToken.None);
            await repair.SaveChangesAsync(); await tx.CommitAsync();
        }
        await using var final = Db();
        Assert.AreEqual(2, await final.CaseTasks.CountAsync(x => x.CaseStageId == origin.Id && (x.RuleCode == "ORIGIN_2027_PREALERT" || x.RuleCode == "ORIGIN_2027_HANDOVER") && x.Status == "COMPLETED"));
        Assert.AreEqual(0,await final.StageAssignments.CountAsync(x => x.CaseStageId == origin.Id && x.ReleasedAtUtc == null));
        Assert.AreEqual(1,await final.StageAssignments.CountAsync(x => x.CaseStageId == transit.Id && x.ReleasedAtUtc == null));
        var activeTransit = await final.CaseStages.SingleAsync(x => x.Id == transit.Id);
        Assert.AreEqual("IN_PROGRESS", activeTransit.Status);
        Assert.IsNotNull(activeTransit.StartedAtUtc);
        var notifications = await final.OutboxMessages.Where(x => x.EventName == "notifications.notification.requested").Select(x => x.PayloadJson).ToArrayAsync();
        var recipients = new List<string>();
        var emailRecipients = new List<string>();
        foreach(var json in notifications)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.GetProperty("entityId").GetString() == created.Id.ToString("D") && root.GetProperty("notificationType").GetString() == "operations.origin.prealert")
            {
                var user = root.GetProperty("recipients")[0].GetProperty("userId").GetString()!;
                (root.GetProperty("channel").GetString() == "Email" ? emailRecipients : recipients).Add(user);
            }
        }
        CollectionAssert.AreEquivalent(new[] {docUser.ToString("D"),otherDocUser.ToString("D"),transitUser.ToString("D")},recipients.ToArray());
        CollectionAssert.AreEquivalent(recipients.ToArray(), emailRecipients.ToArray());
        Assert.AreEqual(1, await final.CaseAuditEntries.CountAsync(x => x.CaseStageId == origin.Id && x.ActionCode == "operations.origin.prealert.queued"));
        Assert.AreEqual(1, await final.CaseAuditEntries.CountAsync(x => x.CaseStageId == origin.Id && x.ActionCode == "operations.origin.prealert.dispatch.registered"));
    }

    [TestMethod]
    [DataRow("FTL")]
    [DataRow("LTL")]
    public async Task DirectLandOriginUsesExplicitRouteAndRetainsTeamUntilOperatorAvailable(string modality)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var user = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), modality, 1, 2m, actor, "CR", "CR"),
            CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "OPEN";
        operation.OpeningDataJson = """{"openingValidationVersion":6,"operationDirection":"OTHER","transportType":"LAND","pol":"San José, Costa Rica","poe":"Heredia, Costa Rica"}""";
        var opening = await db.CaseStages.SingleAsync(x => x.CaseId == created.Id && x.DepartmentCode == "APERTURAS");
        opening.Status = "SKIPPED";
        opening.CompletedAtUtc = DateTimeOffset.UtcNow;
        var stage = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING" };
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Terrestre local",
            Members = [new OperationsTeamMember { UserId = user, IsAvailable = false }] };
        var unrelated = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Unrelated",
            Members = [new OperationsTeamMember { UserId = Guid.NewGuid() }] };
        db.CaseStages.Add(stage);
        db.Teams.AddRange(team, unrelated);
        db.AssignmentRules.AddRange(
            new OperationsAssignmentRule { TeamId = team.Id, DepartmentCode = "COORDINACION_ORIGEN", ModalityCode = modality, OriginCountryCode = "CR", DestinationCountryCode = "CR" },
            new OperationsAssignmentRule { TeamId = unrelated.Id, DepartmentCode = "COORDINACION_ORIGEN", ModalityCode = modality, OriginCountryCode = "CR" });
        await db.SaveChangesAsync();
        await using (var pending = Db())
        {
            var handler = new AssignStageHandler(new OperationsCaseStore(pending, new EligibleUsers()));
            Assert.IsNull(await handler.HandleAsync(new AssignStageCommand(created.Id, stage.Id, actor), CancellationToken.None));
            Assert.AreEqual(team.Id, (await pending.CaseStages.AsNoTracking().SingleAsync(x => x.Id == stage.Id)).TeamId);
            Assert.AreEqual("PENDING", (await pending.CaseStages.AsNoTracking().SingleAsync(x => x.Id == stage.Id)).Status);
            Assert.AreEqual(0, await pending.StageAssignments.CountAsync(x => x.CaseStageId == stage.Id));
            var member = await pending.TeamMembers.SingleAsync(x => x.TeamId == team.Id && x.UserId == user);
            member.IsAvailable = true;
            await pending.SaveChangesAsync();
        }
        await using (var assign = Db())
        {
            var handler = new AssignStageHandler(new OperationsCaseStore(assign, new EligibleUsers()));
            var result = await handler.HandleAsync(new AssignStageCommand(created.Id, stage.Id, actor), CancellationToken.None);
            Assert.IsNotNull(result);
            Assert.AreEqual(team.Id, result.TeamId);
            Assert.AreEqual(user, result.UserId);
            Assert.IsNull(await handler.HandleAsync(new AssignStageCommand(created.Id, stage.Id, actor), CancellationToken.None));
        }
        await using var verify = Db();
        Assert.AreEqual("READY", (await verify.CaseStages.SingleAsync(x => x.Id == stage.Id)).Status);
        Assert.AreEqual(1, await verify.StageAssignments.CountAsync(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null));
        Assert.IsTrue(await verify.CaseTasks.AnyAsync(x => x.CaseStageId == stage.Id && x.RuleCode != null));
        Assert.AreEqual(1, await verify.CaseAuditEntries.CountAsync(x => x.CaseStageId == stage.Id && x.ActionCode == "operations.origin.team.assigned"));
    }

    [TestMethod]
    public async Task NoPoolLeavesValidatedOriginUnassignedForLaterReconciliation()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db))
            .HandleAsync(new CreateManualCaseCommand(Guid.NewGuid(),
                Guid.NewGuid(), Guid.NewGuid(), "LTL", 1, 1m, Guid.NewGuid()),
                CancellationToken.None);
        var origin = new OperationsCaseStage {
            CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING"
        };
        db.CaseStages.Add(origin);
        await db.SaveChangesAsync();
        var result = await new AssignStageHandler(new OperationsCaseStore(db))
            .HandleAsync(new AssignStageCommand(created.Id, origin.Id, Guid.NewGuid()),
                CancellationToken.None);
        Assert.IsNull(result);
        Assert.AreEqual("PENDING", await db.CaseStages.AsNoTracking()
            .Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
    }
}
