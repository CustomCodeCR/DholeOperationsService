using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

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

    private static OperationsDbContext Db(bool blockCommercial = true)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        return new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection).Options, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Operations:CommercialReconciliation:BlockOperationalTransfer"] = blockCommercial.ToString() }).Build());
    }

    [TestMethod]
    [DataRow("MANUAL", "SKIPPED", true)]
    [DataRow("MANUAL", "COMPLETED", true)]
    [DataRow("MANUAL", "PENDING", false)]
    [DataRow("AUTOMATIC", "COMPLETED", false)]
    public async Task OnlyValidatedManualOpeningCanTransferWithoutQuote(string aperture, string openingStatus, bool expected)
    {
        await using var db = Db();
        var ct = CancellationToken.None;
        await db.Database.MigrateAsync(ct);
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), Idtra = "QA" + Guid.NewGuid().ToString("N")[..24],
            ModalityCode = "FCL", Status = "OPEN", ApertureType = aperture };
        operation.Stages.Add(new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "APERTURAS", Status = openingStatus });
        db.Cases.Add(operation);
        await db.SaveChangesAsync(ct);
        Assert.AreEqual(expected, await OperationsTransitCommercialGate.CanTransferAsync(db, operation, ct));
        Assert.IsFalse(await OperationsTransitCommercialGate.IsReadyAsync(db, operation, ct));
    }

    [TestMethod]
    public async Task CostBoundaryAllowsFutureDiscrepancyAndHonorsCurrentAuthorization()
    {
        await using var db = Db();
        var ct = CancellationToken.None;
        await db.Database.MigrateAsync(ct);
        var actor = Guid.NewGuid();
        var quoteId = Guid.NewGuid();
        var optionId = Guid.NewGuid();
        var originCost = Guid.NewGuid();
        var destinationCost = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), Idtra = "QA" + Guid.NewGuid().ToString("N")[..24],
            Status = "ACTIVE", ModalityCode = "FCL", OriginCountryCode = "CN", DestinationCountryCode = "HN",
            SourceQuoteId = quoteId, SourceQuoteOptionId = optionId };
        var originTeam = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origen" };
        var destinationDepartment = Dhole.Operations.Domain.Services.OperationsItineraryPolicy.DestinationDepartment("HN");
        var destinationTeam = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = destinationDepartment, Name = "Destino" };
        var origin = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = originTeam.DepartmentCode, TeamId = originTeam.Id, Status = "READY" };
        var destination = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = destinationDepartment, TeamId = destinationTeam.Id, Status = "PENDING" };
        db.Teams.AddRange(originTeam, destinationTeam);
        db.Cases.Add(operation);
        db.Set<OperationsCaseStage>().AddRange(origin, destination);
        db.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = quoteId, QuoteOptionId = optionId,
            IsPrimary = true, Status = "ACCEPTED", SnapshotVersion = 1, LinkedBy = actor });
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = quoteId, AcceptedOptionId = optionId,
            EventId = Guid.NewGuid(), CommercialRevision = 1, AcceptedAtUtc = DateTimeOffset.UtcNow,
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { shipmentMode = "FCL", costLines = new[] {
                new { rateDetailId = originCost, costDetailType = "OriginCharge", chargeBasis = "PerShipment", currencyCode = "USD", quantity = 1, unitCost = 10 },
                new { rateDetailId = destinationCost, costDetailType = "DestinationCharge", chargeBasis = "PerShipment", currencyCode = "USD", quantity = 1, unitCost = 20 }
            } }) };
        db.AcceptedQuoteSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
        var fromOrigin = new OperationsTransitCommercialGate.Boundary(origin.Id);
        Assert.AreEqual(OperationsTransitCommercialGate.CostsPending,
            await OperationsTransitCommercialGate.BlockerAsync(db, operation, fromOrigin, ct));

        var check = new OperationsCostCheck { CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = 1,
            LineId = originCost.ToString("D"), StageId = origin.Id, Status = "CHANGED", CurrencyCode = "USD",
            QuotedAmount = 10, ActualAmount = 12, Difference = 2, Reason = "Importe confirmado", CheckedBy = actor };
        var future = new OperationsCostCheck { CaseId = operation.Id, SnapshotId = snapshot.Id, CommercialRevision = 1,
            LineId = destinationCost.ToString("D"), StageId = destination.Id, Status = "CHANGED", CurrencyCode = "USD",
            QuotedAmount = 20, ActualAmount = 25, Difference = 5, Reason = "Importe confirmado", CheckedBy = actor };
        db.Set<OperationsCostCheck>().AddRange(check, future);
        var evidence = OperationsQuoteComparison.WithCostChecks(OperationsQuoteComparison.Compare(operation, snapshot), snapshot, [check, future]);
        var review = new OperationsQuoteDiscrepancyReview { CaseId = operation.Id, QuoteId = quoteId, AcceptedOptionId = optionId,
            CommercialRevision = 1, Fingerprint = evidence.Fingerprint, RequestedBy = actor,
            DifferencesJson = System.Text.Json.JsonSerializer.Serialize(evidence.Differences) };
        db.QuoteDiscrepancyReviews.Add(review);
        var row = evidence.Differences.Single(x => x.Field == "cost:" + check.LineId);
        Dhole.Operations.Persistence.Audit.OperationsAuditWriter.Case(db, operation.Id, null, actor,
            OperationsDiscrepancyDecisions.AuthorizationAction, null,
            new OperationsDiscrepancyDecisions.Authorization(quoteId, optionId, review.Id, row, 1, 0, 2));
        await db.SaveChangesAsync(ct);
        Assert.IsNull(await OperationsTransitCommercialGate.BlockerAsync(db, operation, fromOrigin, ct));
        Assert.AreEqual(OperationsTransitCommercialGate.CostsPending,
            await OperationsTransitCommercialGate.BlockerAsync(db, operation, new(AllCosts: true), ct));

        check.ActualAmount = 13;
        check.Difference = 3;
        await db.SaveChangesAsync(ct);
        Assert.AreEqual(OperationsTransitCommercialGate.CostsPending,
            await OperationsTransitCommercialGate.BlockerAsync(db, operation, fromOrigin, ct));
    }

    [TestMethod]
    [DataRow("PENDING", false, "AUTOMATIC", true, false)]
    [DataRow("IN_PROGRESS", false, "AUTOMATIC", true, false)]
    [DataRow("PENDING", true, "AUTOMATIC", true, false)]
    [DataRow("PENDING", false, "MANUAL", false, false)]
    [DataRow("IN_PROGRESS", false, "AUTOMATIC", false, false)]
    [DataRow("PENDING", false, "AUTOMATIC", false, true)]
    public async Task ValidatedAutomaticActiveOriginRecoversWithoutReplacingExistingOwnership(string status, bool existing, string apertureType, bool approved, bool historical)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var reviewer = Guid.NewGuid(); var operatorId = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, reviewer, "JP", "CR"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = historical ? "APERTURA_VALIDADA" : "ACTIVE";
        operation.ApertureType = apertureType;
        operation.OpeningDataJson = apertureType == "MANUAL"
            ? """{"openingValidationVersion":6,"operationDirection":"IMPORT","shipmentType":"FCL","transportType":"MARITIME"}"""
            : historical ? """{"source":"PRICING_HISTORICAL","shipmentType":"FCL","transportType":"MARITIME"}"""
            : """{"source":"PRICING","shipmentType":"FCL","transportType":"MARITIME"}""";
        var opening = await db.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "APERTURAS");
        opening.Status = apertureType == "MANUAL" || historical ? "SKIPPED" : "COMPLETED";
        var openingTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "APERTURAS", Name = "Reviewer" };
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN",
            Name = Dhole.Operations.Domain.Services.OperationsOriginRouting.FclTeam,
            Members = [new OperationsTeamMember { UserId = operatorId }] };
        db.Teams.AddRange(openingTeam, team);
        if (historical)
        {
            var unrelated = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Other route" };
            db.Teams.Add(unrelated);
            db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = unrelated.Id, DepartmentCode = "COORDINACION_ORIGEN",
                OriginCountryCode = "BR", ModalityCode = "FCL", Priority = 10, IsActive = true });
        }
        if (approved) db.ApertureValidations.Add(new OperationsApertureValidation { CaseStageId = opening.Id, TeamId = openingTeam.Id,
            UserId = reviewer, AssignedBy = reviewer, Slot = 1, Status = "APPROVED", ReviewedAtUtc = DateTimeOffset.UtcNow });
        var origin = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = status };
        db.Set<OperationsCaseStage>().Add(origin);
        var oldAssignment = new OperationsStageAssignment { CaseStageId = origin.Id, TeamId = team.Id, UserId = operatorId,
            AssignedBy = reviewer, AssignedPoints = 2m };
        if (existing) db.StageAssignments.Add(oldAssignment);
        await db.SaveChangesAsync();

        if (historical)
        {
            opening.Status = "PENDING_VALIDATION";
            await db.SaveChangesAsync();
            Assert.IsFalse(await OperationsOriginAssignmentRecovery.Candidates(db).AnyAsync(s => s.Id == origin.Id));
            opening.Status = "SKIPPED";
            await db.SaveChangesAsync();
        }
        Assert.IsTrue(await OperationsOriginAssignmentRecovery.Candidates(db).AnyAsync(s => s.Id == origin.Id));
        var command = new AssignStageCommand(operation.Id, origin.Id, reviewer, RecoverValidatedOrigin: true);
        var handler = new AssignStageHandler(new OperationsCaseStore(db, new EligibleUsers()));
        await handler.HandleAsync(command, CancellationToken.None);
        await handler.HandleAsync(command, CancellationToken.None);
        await using var verify = Db();
        var persisted = await verify.CaseStages.SingleAsync(s => s.Id == origin.Id);
        Assert.AreEqual(team.Id, persisted.TeamId);
        Assert.AreEqual(existing ? status : status == "PENDING" ? "READY" : status, persisted.Status);
        var assignment = await verify.StageAssignments.SingleAsync(a => a.CaseStageId == origin.Id);
        Assert.AreEqual(operatorId, assignment.UserId);
        Assert.IsNull(assignment.ReleasedAtUtc);
        if (existing) Assert.AreEqual(oldAssignment.Id, assignment.Id);
        Assert.IsFalse(await OperationsOriginAssignmentRecovery.Candidates(verify).AnyAsync(s => s.Id == origin.Id));

        // A legitimate release is historical evidence, not an invitation to reassign the case.
        assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
        await verify.SaveChangesAsync();
        Assert.IsFalse(await OperationsOriginAssignmentRecovery.Candidates(verify).AnyAsync(s => s.Id == origin.Id));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HistoricalValidatedOriginWithoutCountryUsesOnlyUniqueConfiguredWildcard(bool ambiguous)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var reviewer = Guid.NewGuid(); var operatorId = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, reviewer, "JP", "CR"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(c => c.Id == created.Id);
        operation.Status = "APERTURA_VALIDADA";
        operation.ApertureType = "AUTOMATIC";
        operation.OriginCountryCode = null;
        operation.OpeningDataJson = """{"source":"PRICING_HISTORICAL","shipmentType":"FCL","transportType":"MARITIME"}""";
        var opening = await db.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "APERTURAS");
        opening.Status = "COMPLETED";
        var origin = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING" };
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN",
            Name = Dhole.Operations.Domain.Services.OperationsOriginRouting.FclTeam,
            Members = [new OperationsTeamMember { UserId = operatorId }] };
        db.Set<OperationsCaseStage>().Add(origin);
        db.Teams.Add(team);
        db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = team.Id, DepartmentCode = "COORDINACION_ORIGEN",
            ModalityCode = "FCL", DestinationCountryCode = "CR", Priority = 10 });
        if (ambiguous)
        {
            var other = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Other FCL",
                Members = [new OperationsTeamMember { UserId = Guid.NewGuid() }] };
            db.Teams.Add(other);
            db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = other.Id, DepartmentCode = "COORDINACION_ORIGEN",
                ModalityCode = "FCL", DestinationCountryCode = "CR", Priority = 10 });
        }
        await db.SaveChangesAsync();
        var handler = new AssignStageHandler(new OperationsCaseStore(db, new EligibleUsers()));
        var command = new AssignStageCommand(operation.Id, origin.Id, reviewer, RecoverValidatedOrigin: true);
        await handler.HandleAsync(command, CancellationToken.None);
        await handler.HandleAsync(command, CancellationToken.None);
        await using var verify = Db();
        Assert.IsNull((await verify.Cases.SingleAsync(c => c.Id == operation.Id)).OriginCountryCode);
        var persisted = await verify.CaseStages.SingleAsync(s => s.Id == origin.Id);
        var assignments = await verify.StageAssignments.Where(a => a.CaseStageId == origin.Id).ToListAsync();
        if (ambiguous)
        {
            Assert.IsNull(persisted.TeamId);
            Assert.IsEmpty(assignments);
        }
        else
        {
            Assert.AreEqual(team.Id, persisted.TeamId);
            Assert.AreEqual("READY", persisted.Status);
            Assert.HasCount(1, assignments);
            Assert.AreEqual(operatorId, assignments[0].UserId);
            Assert.IsTrue((await verify.CaseAuditEntries.Where(a => a.CaseStageId == origin.Id &&
                a.ActionCode == "operations.stage.assigned").Select(a => a.AfterJson).ToListAsync()).Any(a => a?.Contains("HistoricalValidatedWildcardRule") == true));
        }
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
        db.Set<OperationsCaseStage>().Add(origin);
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
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    [DataRow(true, false)]
    public async Task FclDepartureWithOrdinaryDepartmentMembersRecoversAndAssignsTransitOnce(bool missingDocumentation, bool reconcileQuote)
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
        db.Set<OperationsCaseStage>().Add(origin);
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
        // Departure and prealert are not sufficient to hand off a manual case.
        await using (var blocked = Db(blockCommercial: reconcileQuote))
        {
            Assert.AreEqual("IN_PROGRESS", await blocked.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
            Assert.IsFalse(await blocked.CaseStages.AnyAsync(x => x.CaseId == created.Id && x.DepartmentCode == "TRANSITO"));
            var linked = await blocked.Cases.SingleAsync(x => x.Id == created.Id);
            Assert.IsFalse(await OperationsTransitCommercialGate.IsReadyAsync(blocked, linked, CancellationToken.None));
            if (reconcileQuote)
            {
            var quoteId = Guid.NewGuid(); var optionId = Guid.NewGuid();
            linked.SourceQuoteId = quoteId; linked.SourceQuoteOptionId = optionId;
            blocked.CaseQuoteLinks.Add(new OperationsCaseQuoteLink { CaseId = linked.Id, QuoteId = quoteId,
                QuoteOptionId = optionId, IsPrimary = true, Status = "ACCEPTED", SnapshotVersion = 1, LinkedBy = actor });
            blocked.AcceptedQuoteSnapshots.Add(new OperationsAcceptedQuoteSnapshot { CaseId = linked.Id,
                QuoteId = quoteId, AcceptedOptionId = optionId, EventId = Guid.NewGuid(), CommercialRevision = 1,
                AcceptedAtUtc = DateTimeOffset.UtcNow, SnapshotJson = """{"shipmentMode":"FCL","transportType":"MARITIME","incoterm":"FOB","route":{"polName":"Qingdao","poeName":"Balboa","podName":"San Jose"},"cargo":{"packages":1,"weightKg":100,"volumeCbm":1},"equipment":[{"equipmentCode":"40HC","quantity":1}]}""" });
            await blocked.SaveChangesAsync();
            Assert.IsTrue(await OperationsTransitCommercialGate.IsReadyAsync(blocked, linked, CancellationToken.None));
            }
            Assert.IsTrue(await OperationsTransitCommercialGate.CanTransferAsync(blocked, linked, CancellationToken.None));
            await using var tx = await blocked.Database.BeginTransactionAsync();
            await OperationsChecklistSynchronizer.ReconcileAsync(blocked, created.Id, CancellationToken.None);
            await blocked.SaveChangesAsync(); await tx.CommitAsync();
        }
        await using var verify = Db();
        Assert.AreEqual("COMPLETED", await verify.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
        var transit = await verify.CaseStages.SingleAsync(x => x.CaseId == created.Id && x.DepartmentCode == "TRANSITO");
        Assert.AreEqual("PENDING", transit.Status);
        var command = new AssignStageCommand(created.Id, transit.Id, actor);
        await using (var attempted = Db())
        {
            await using var transfer = await attempted.Database.BeginTransactionAsync();
            var stagedAssignment = await new OperationsCaseStore(attempted, new EligibleUsers()).AssignStageAsync(command, CancellationToken.None);
            Assert.IsNotNull(stagedAssignment);
            Assert.IsTrue(await attempted.CaseTasks.AnyAsync(t => t.CaseStageId == transit.Id && t.RuleCode != null));
            await transfer.RollbackAsync();
        }
        Assert.IsFalse(await verify.StageAssignments.AnyAsync(a => a.CaseStageId == transit.Id));
        Assert.IsFalse(await verify.CaseTasks.AnyAsync(t => t.CaseStageId == transit.Id && t.RuleCode != null));
        var result = await new OperationsCaseStore(verify, new EligibleUsers()).AssignStageAsync(command, CancellationToken.None);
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
        Assert.AreEqual(0, await final.CaseTasks.CountAsync(x => x.CaseStageId == origin.Id && (x.RuleCode == "ORIGIN_2027_PREALERT" || x.RuleCode == "ORIGIN_2027_HANDOVER")));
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
        db.Set<OperationsCaseStage>().Add(stage);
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
        var retired = Dhole.Operations.Domain.Services.OperationsChecklistPolicy.RetiredRuleCodes;
        Assert.IsFalse(await verify.CaseTasks.AnyAsync(x => x.CaseStageId == stage.Id && x.RuleCode != null && retired.Contains(x.RuleCode)));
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
        db.Set<OperationsCaseStage>().Add(origin);
        await db.SaveChangesAsync();
        var result = await new AssignStageHandler(new OperationsCaseStore(db))
            .HandleAsync(new AssignStageCommand(created.Id, origin.Id, Guid.NewGuid()),
                CancellationToken.None);
        Assert.IsNull(result);
        Assert.AreEqual("PENDING", await db.CaseStages.AsNoTracking()
            .Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
    }
    [TestMethod]
    [DataRow("FTL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public async Task DirectDepartureRetainsOriginUntilActualArrivalAndTransfersOnce(string mode)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var docUser = Guid.NewGuid(); var transitUser = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), mode, 1, 2m, actor, "CR", "GT"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "ACTIVE";
        var data = System.Text.Json.Nodes.JsonNode.Parse("""{"transportType":"ROAD","shipmentType":"FTL","incoterm":"DAP","pol":"Origen","poe":"Destino","polCatalogId":"d0fd84f7-35db-4d02-bffb-499bedc960a4","poeCatalogId":"7a4dab32-f1be-4902-9e67-ce47fa553454","roadRouteConfirmed":true,"roadCarrierId":"e53455dc-abf9-46b1-a0fd-ef5cfe1abf83","roadCarrierReference":"Carrier","roadReservationReference":"RES","roadReservationConfirmedDate":"2020-01-01","roadCapacityConfirmed":true,"equipment":[{"quantity":1,"equipmentType":"53","equipmentCatalogId":"e53455dc-abf9-46b1-a0fd-ef5cfe1abf83"}],"equipmentUnits":[{"containerNumber":"TR-1","weightValue":100,"weightUnit":"KG","volumeValue":1,"volumeUnit":"CBM","packageCount":1,"cargoDescription":"Cargo","dangerousGoods":false,"overweight":false}],"actualWeightKg":100,"volumeValue":1,"volumeUnit":"CBM","packageCount":1,"cargoDescription":"Cargo","stackable":true,"isImo":false,"actualLoadingDate":"2020-01-01","tracking":"TR-1","roadWaybillNumber":"BOL","invoiceReference":"INV","roadBorderDate":"2020-01-01","roadExportConfirmedDate":"2020-01-01","etm":"2020-01-01","eta":"2020-01-02"}""")!.AsObject();
        data["shipmentType"] = mode;
        if (mode == "LTL")
        {
            data.Remove("tracking"); // LTL may receive tracking after confirmed departure.
            data["warehouseId"] = "d0fd84f7-35db-4d02-bffb-499bedc960a4";
            data["warehouseEntryNumber"] = "WHS"; data["warehouseEntryDate"] = "2020-01-01";
            data["actualConsolidationDate"] = "2020-01-01"; data["warehouseReceivedPackageCount"] = 1;
            data["consolidationType"] = "OWN"; data["consolidationReference"] = "CON"; data["warehouseReceiptReference"] = "WR";
        }
        if (mode == "AIR")
        {
            data = System.Text.Json.Nodes.JsonNode.Parse("""{"shipmentType":"AIR","transportType":"AIR","incoterm":"DAP","polCatalogId":"d0fd84f7-35db-4d02-bffb-499bedc960a4","poeCatalogId":"7a4dab32-f1be-4902-9e67-ce47fa553454","airlineId":"e53455dc-abf9-46b1-a0fd-ef5cfe1abf83","airline":"Airline","bookingNumber":"BK","bookingConfirmedDate":"2020-01-01","spaceConfirmed":true,"flight":"F1","hawb":"H1","mawb":"M1","actualWeightKg":100,"volumeCbm":1,"packageCount":1,"airVolumetricDivisor":6000,"airChargeableWeightKg":200,"airWeightBasis":"Tarifa","isImo":false,"airCargoReceivedDate":"2020-01-01","etm":"2020-01-02T00:00:00Z","eta":"2020-01-03T00:00:00Z","cutoffSiAt":"2020-01-01T00:00:00Z","airCargoCutoffAt":"2020-01-01T00:00:00Z","terminalDeliveredAt":"2020-01-01T00:00:00Z","airTerminalAccepted":true}""")!.AsObject();
        }
        operation.OpeningDataJson = data.ToJsonString();
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origin", Members = [new OperationsTeamMember { UserId = actor }] };
        var docTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "DOCUMENTACION", Name = "Docs", Members = [new OperationsTeamMember { UserId = docUser }] };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit", Members = [new OperationsTeamMember { UserId = transitUser }] };
        db.Teams.AddRange(originTeam, docTeam, transitTeam);
        var origin = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS", TeamId = originTeam.Id };
        db.Set<OperationsCaseStage>().Add(origin);
        db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = origin.Id, TeamId = originTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1 });
        var eventId = Guid.NewGuid();
        db.OriginProgress.Add(new OperationsOriginProgress { CaseStageId = origin.Id, StatusCode = "IN_TRANSIT", ActualDepartureAtUtc = DateTimeOffset.UtcNow.AddDays(-1), DepartureSource = "MANUAL_DATE", DepartureEventId = eventId });
        Dhole.Operations.Persistence.Audit.OperationsAuditWriter.Case(db, created.Id, origin.Id, actor, "operations.origin.departure.confirmed", null, new { eventId });
        var rules = Dhole.Operations.Domain.Services.OperationsChecklistPolicy.Rules("COORDINACION_ORIGEN", mode, "GT", operation.OpeningDataJson, [], "CR", [], originTeam.Name);
        var blockedCode = mode == "AIR" ? "ORIGIN_2027_ORIGIN_DOCUMENTS" : "ORIGIN_2027_TER_07";
        foreach (var rule in rules)
        {
            var pending = rule.Code == blockedCode || rule.Code is "ORIGIN_DEPARTURE" or "ORIGIN_2027_PREALERT" or "ORIGIN_2027_HANDOVER";
            db.CaseTasks.Add(new OperationsCaseTask { CaseId = created.Id, CaseStageId = origin.Id, RuleCode = rule.Code, Title = rule.Title, AutomaticTrigger = rule.Trigger, Status = pending ? "PENDING" : "COMPLETED", CompletedAtUtc = pending ? null : DateTimeOffset.UtcNow, CreatedBy = actor });
        }
        var types = mode == "AIR" ? new[] { "HAWB", "MAWB", "SHIPPING_INSTRUCTIONS", "COMMERCIAL_INVOICE", "PACKING_LIST" } :
            mode == "LTL" ? new[] { "ROAD_WAYBILL", "COMMERCIAL_INVOICE", "PACKING_LIST", "WAREHOUSE_RECEIPT" } : new[] { "ROAD_WAYBILL", "COMMERCIAL_INVOICE", "PACKING_LIST" };
        foreach (var type in types)
            db.Documents.Add(new OperationsDocument { CaseId = created.Id, OwnerStageId = origin.Id, DocumentDepartmentCode = "COORDINACION_ORIGEN", DocumentTypeCode = type, AccessClass = Dhole.Operations.Domain.Services.OperationsDocumentPolicy.Operational, Status = "APPROVED" });
        await db.SaveChangesAsync();
        async Task Reconcile(bool explicitDeparture = false)
        {
            await using var repair = Db(); await using var tx = await repair.Database.BeginTransactionAsync();
            await OperationsChecklistSynchronizer.ReconcileAsync(repair, created.Id, CancellationToken.None, allowAirHandoff: explicitDeparture);
            await repair.SaveChangesAsync(); await tx.CommitAsync();
        }
        await Reconcile();
        await using (var verify = Db())
        {
            Assert.AreEqual("IN_PROGRESS", await verify.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
            if (mode != "AIR")
            {
                var departureTask = await verify.CaseTasks.SingleAsync(x => x.CaseStageId == origin.Id && x.RuleCode == "ORIGIN_DEPARTURE");
                Assert.AreEqual("COMPLETED", departureTask.Status);
                Assert.IsFalse(departureTask.IsBlocking);
            }
            Assert.IsTrue(await verify.OriginProgress.AnyAsync(x => x.CaseStageId == origin.Id && x.ActualDepartureAtUtc != null));
            if (mode == "AIR")
            {
                var task = await verify.CaseTasks.SingleAsync(x => x.CaseStageId == origin.Id && x.RuleCode == blockedCode);
                task.Status = "COMPLETED"; task.CompletedAtUtc = DateTimeOffset.UtcNow;
            }
            // Road document-sending remains visible with the date unset and does not gate the transfer.
            await verify.SaveChangesAsync();
        }
        await Reconcile(); await Reconcile();
        await using (var verify = Db())
        {
            Assert.AreEqual("IN_PROGRESS", await verify.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
            Assert.IsFalse(await verify.CaseStages.AnyAsync(x => x.CaseId == created.Id && x.DepartmentCode == "TRANSITO"));
            Assert.AreEqual(1, await verify.StageAssignments.CountAsync(x => x.CaseStageId == origin.Id && x.ReleasedAtUtc == null));
            var originStage = await verify.CaseStages.SingleAsync(x => x.Id == origin.Id);
            originStage.TransitTrackingJson = System.Text.Json.JsonSerializer.Serialize(new Dhole.Operations.Domain.Services.TransitTracking([], DateTimeOffset.UtcNow.AddMinutes(-1), "Llegada real verificada"));
            await verify.SaveChangesAsync();
        }
        await Reconcile(); await Reconcile();
        if (mode == "AIR")
        {
            await using var verify = Db();
            Assert.AreEqual("IN_PROGRESS", await verify.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
            await Reconcile(explicitDeparture: true);
        }
        await using var final = Db();
        Assert.AreEqual("COMPLETED", await final.CaseStages.Where(x => x.Id == origin.Id).Select(x => x.Status).SingleAsync());
        Assert.IsFalse(await final.CaseStages.AnyAsync(x => x.CaseId == created.Id && x.DepartmentCode == "TRANSITO"));
        Assert.AreEqual("PENDING", await final.CaseStages.Where(x => x.CaseId == created.Id && x.DepartmentCode == "DESTINO_GT").Select(x => x.Status).SingleAsync());
        if (mode != "AIR")
        {
            var handoffTask = await final.CaseTasks.SingleAsync(x => x.CaseStageId == origin.Id && x.RuleCode == "ORIGIN_2027_HANDOVER");
            Assert.AreEqual("COMPLETED", handoffTask.Status);
            Assert.AreEqual(actor, handoffTask.CompletedBy);
        }
        Assert.AreEqual(0, await final.StageAssignments.CountAsync(x => x.CaseStageId == origin.Id && x.ReleasedAtUtc == null));
        var notifications = await final.OutboxMessages.Where(x => x.EventName == "notifications.notification.requested").Select(x => x.PayloadJson).ToArrayAsync();
        Assert.AreEqual(2, notifications.Count(json => { using var doc = System.Text.Json.JsonDocument.Parse(json); var root = doc.RootElement; return root.GetProperty("entityId").GetString() == created.Id.ToString("D") && root.GetProperty("notificationType").GetString() == "operations.origin.prealert"; }));
    }

    [TestMethod]
    [DataRow("FTL", "ROAD")]
    [DataRow("LTL", "ROAD")]
    [DataRow("AIR", "AIR")]
    public async Task ExistingNonMaritimeTransitIsRepairedWithoutLosingHistory(string shipment, string transport)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var transitUser = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), shipment, 1, 1m, actor, "CR", "GT"), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "ACTIVE";
        operation.OpeningDataJson = System.Text.Json.JsonSerializer.Serialize(new { transportType = transport, shipmentType = shipment });
        var expectedTeam = Dhole.Operations.Domain.Services.OperationsTransportOwnership.ResponsibleOriginTeam(operation);
        Assert.IsNotNull(expectedTeam);
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = expectedTeam, Members = [new OperationsTeamMember { UserId = actor }] };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit", Members = [new OperationsTeamMember { UserId = transitUser }] };
        db.Teams.AddRange(originTeam, transitTeam);
        var now = DateTimeOffset.UtcNow;
        var origin = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED", TeamId = originTeam.Id, CompletedAtUtc = now };
        var track = System.Text.Json.JsonSerializer.Serialize(new Dhole.Operations.Domain.Services.TransitTracking([
            new(Guid.NewGuid(), "IN_TRANSIT", "Frontera", now.AddHours(-1), null, "TRACKING", "Seguimiento", null, transitUser)
        ]));
        var transit = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = "TRANSITO", Status = "IN_PROGRESS", TeamId = transitTeam.Id, TransitTrackingJson = track };
        db.Set<OperationsCaseStage>().AddRange(origin, transit);
        db.OriginProgress.Add(new OperationsOriginProgress { CaseStageId = origin.Id, StatusCode = "IN_TRANSIT", ActualDepartureAtUtc = now.AddDays(-1), DepartureSource = "MANUAL_DATE", DepartureEventId = Guid.NewGuid() });
        db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = transit.Id, TeamId = transitTeam.Id, UserId = transitUser, AssignedBy = actor, AssignedPoints = 1 });
        await db.SaveChangesAsync();
        await using (var repair = Db()) Assert.IsTrue(await OperationsDirectOwnershipRepair.RepairAsync(repair, created.Id, CancellationToken.None));
        await using (var retry = Db()) Assert.IsFalse(await OperationsDirectOwnershipRepair.RepairAsync(retry, created.Id, CancellationToken.None));
        await using var verify = Db();
        var old = await verify.CaseStages.SingleAsync(s => s.Id == transit.Id);
        var current = await verify.CaseStages.SingleAsync(s => s.Id == origin.Id);
        Assert.AreEqual("SKIPPED", old.Status);
        Assert.AreEqual("PENDING", current.Status);
        Assert.AreEqual(originTeam.Id, current.TeamId);
        Assert.AreEqual(old.TransitTrackingJson, current.TransitTrackingJson);
        Assert.AreEqual(0, await verify.StageAssignments.CountAsync(a => a.CaseStageId == transit.Id && a.ReleasedAtUtc == null));
        var assigned = await new AssignStageHandler(new OperationsCaseStore(verify, new EligibleUsers())).HandleAsync(new AssignStageCommand(created.Id, origin.Id, actor), CancellationToken.None);
        Assert.IsNotNull(assigned);
        Assert.AreEqual(originTeam.Id, assigned.TeamId);
        Assert.AreEqual("IN_PROGRESS", (await verify.CaseStages.SingleAsync(s => s.Id == origin.Id)).Status);
    }
    [TestMethod]
    [DataRow("DOCUMENTACION")]
    [DataRow("PANAMA")]
    public async Task WorkflowKeepsResponsibleTeamWhileUnstaffedAndRecoversWithoutDuplicateAssignments(string department)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var operatorId = Guid.NewGuid(); var supervisorId = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CR", "PA"),
            CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "ACTIVE";
        var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == created.Id && s.DepartmentCode == department);
        if (stage is null)
        {
            stage = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = department, Status = "PENDING" };
            db.Set<OperationsCaseStage>().Add(stage);
        }
        // This fixture exercises assignment after the stage is explicitly activated.
        stage.Status = "PENDING";
        var member = new OperationsTeamMember { UserId = operatorId, IsAvailable = false, CapacityPoints = 10m };
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = department, Name = "Responsible-" + Guid.NewGuid(),
            IsActive = true, Members = [member, new OperationsTeamMember { UserId = supervisorId,
                RoleCode = "OPERATIONS_HEAD", IsSupervisor = true, IsAvailable = false, CapacityPoints = 10m }] };
        db.Teams.Add(team);
        db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = team.Id, DepartmentCode = department, Priority = 100, IsActive = true });
        // A staffed pool from a different company is never an acceptable fallback.
        var outside = new OperationsTeam { CompanyId = Guid.NewGuid(), DepartmentCode = department, Name = "Outside",
            IsActive = true, Members = [new OperationsTeamMember { UserId = Guid.NewGuid(), IsAvailable = true, CapacityPoints = 20m }] };
        db.Teams.Add(outside);
        db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = outside.Id, DepartmentCode = department, IsActive = true });
        await db.SaveChangesAsync();

        var command = new AssignStageCommand(created.Id, stage.Id, actor);
        var store = new OperationsCaseStore(db, new EligibleUsers());
        Assert.IsNull(await store.AssignStageAsync(command, CancellationToken.None));
        Assert.IsNull(await store.AssignStageAsync(command, CancellationToken.None));
        await db.Entry(stage).ReloadAsync();
        Assert.AreEqual(team.Id, stage.TeamId);
        Assert.AreEqual("PENDING", stage.Status);
        Assert.AreEqual(0, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == stage.Id &&
            a.ActionCode == "operations.workflow.assignment.pending"));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == stage.Id &&
            a.ActionCode == "operations.workflow.assignment.pending.notified"));
        var payloads = await db.OutboxMessages.AsNoTracking().Where(m => m.EventName == "notifications.notification.requested")
            .Select(m => m.PayloadJson).ToArrayAsync();
        var notices = payloads.Select(p => System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(p))
            .Where(p => p.GetProperty("entityId").GetString() == created.Id.ToString("D") &&
                p.GetProperty("notificationType").GetString() == "operations.stage.assignment-pending").ToArray();
        Assert.HasCount(2, notices);
        Assert.IsTrue(notices.All(p => p.GetProperty("recipients")[0].GetProperty("userId").GetString() == supervisorId.ToString("D")));

        member.IsAvailable = true;
        // Simulate an existing active stage whose assignment record was missing.
        stage.Status = "IN_PROGRESS";
        await db.SaveChangesAsync();
        var recovered = await store.AssignStageAsync(command, CancellationToken.None);
        Assert.IsNotNull(recovered);
        Assert.AreEqual(team.Id, recovered.TeamId);
        Assert.AreEqual(operatorId, recovered.UserId);
        Assert.IsNull(await store.AssignStageAsync(command, CancellationToken.None));
        await db.Entry(stage).ReloadAsync();
        Assert.AreEqual("IN_PROGRESS", stage.Status);
        Assert.AreEqual(1, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null));
    }


    [TestMethod]
    [DataRow("DOCUMENTACION", "Documentación", "missing")]
    [DataRow("PANAMA", "Operaciones Panamá", "missing")]
    [DataRow("DOCUMENTACION", "Documentación", "disabled")]
    [DataRow("PANAMA", "Operaciones Panamá", "nonmatching")]
    [DataRow("PANAMA", "Operaciones Panamá", "ambiguous")]
    [DataRow("DOCUMENTACION", "Custom", "missing")]
    public async Task WorkflowCatalogRecoveryRespectsExplicitRulesAndTenant(string department, string teamName, string ruleState)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var operatorId = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), "FCL", 1, 2m, actor, "CR", "PA"),
            CancellationToken.None);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
        operation.Status = "ACTIVE";
        var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == created.Id && s.DepartmentCode == department);
        if (stage is null)
        {
            stage = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = department, Status = "PENDING" };
            db.Set<OperationsCaseStage>().Add(stage);
        }
        // This fixture exercises assignment after the stage is explicitly activated.
        stage.Status = "PENDING";
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = department, Name = teamName,
            IsActive = true, Members = [new OperationsTeamMember { UserId = operatorId, IsAvailable = true, CapacityPoints = 10m }] };
        db.Teams.Add(team);
        var outside = new OperationsTeam { CompanyId = Guid.NewGuid(), DepartmentCode = department, Name = teamName,
            IsActive = true, Members = [new OperationsTeamMember { UserId = Guid.NewGuid(), IsAvailable = true, CapacityPoints = 100m }] };
        db.Teams.Add(outside);
        db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = outside.Id, DepartmentCode = department, IsActive = true });
        if (ruleState == "disabled" || ruleState == "nonmatching")
            db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = team.Id, DepartmentCode = department,
                IsActive = ruleState != "disabled", ModalityCode = ruleState == "nonmatching" ? "AIR" : null });
        if (ruleState == "ambiguous")
            db.Teams.Add(new OperationsTeam { CompanyId = company, DepartmentCode = department,
                Name = "Other", IsActive = true });
        await db.SaveChangesAsync();

        var store = new OperationsCaseStore(db, new EligibleUsers());
        var command = new AssignStageCommand(created.Id, stage.Id, actor);
        var assigned = await store.AssignStageAsync(command, CancellationToken.None);
        if (ruleState == "missing" && teamName != "Custom")
        {
            Assert.IsNotNull(assigned);
            Assert.AreEqual(team.Id, assigned.TeamId);
            Assert.AreEqual(operatorId, assigned.UserId);
            Assert.IsNull(await store.AssignStageAsync(command, CancellationToken.None));
            Assert.AreEqual(1, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null));
        }
        else
        {
            Assert.IsNull(assigned);
            await db.Entry(stage).ReloadAsync();
            Assert.IsNull(stage.TeamId);
            Assert.AreEqual(0, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null));
        }
    }
    [TestMethod]
    [DataRow("FTL", "CR", "GT", "DESTINO_GT", true)]
    [DataRow("LTL", "CR", "BZ", "DESTINO_BZ", true)]
    [DataRow("FTL", "CR", "GT", "DESTINO_GT", false)]
    public async Task RegionalRoadRepairsDestinationWithoutResettingProgress(
        string mode, string from, string to, string department, bool started)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var user = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), mode, 1, 2m, actor, from, to), CancellationToken.None);
        var operation = await db.Cases.SingleAsync(c => c.Id == created.Id);
        operation.Status = "ACTIVE";
        var old = new OperationsTeam { CompanyId = company, Name = "Prior destination", DepartmentCode = department };
        var regional = new OperationsTeam { CompanyId = company, Name = "Origen · Centroamérica", DepartmentCode = "COORDINACION_ORIGEN",
            Members = [new OperationsTeamMember { UserId = user, CapacityPoints = 10m, IsAvailable = true }] };
        db.Teams.AddRange(old, regional);
        var stage = await db.CaseStages.SingleOrDefaultAsync(s => s.CaseId == created.Id && s.DepartmentCode == department);
        if (stage is null)
        {
            stage = new OperationsCaseStage { CaseId = created.Id, DepartmentCode = department };
            db.Set<OperationsCaseStage>().Add(stage);
        }
        stage.TeamId = old.Id;
        var status = started ? "IN_PROGRESS" : "PENDING";
        var startedAt = started ? DateTimeOffset.UtcNow.AddDays(-1) : (DateTimeOffset?)null;
        stage.Status = status;
        stage.StartedAtUtc = startedAt;
        if (started)
            db.StageAssignments.Add(new OperationsStageAssignment { CaseStageId = stage.Id, TeamId = old.Id, UserId = user, AssignedBy = actor, AssignedPoints = 2m });
        await db.SaveChangesAsync();
        var store = new OperationsCaseStore(db, new EligibleUsers());
        var command = new AssignStageCommand(created.Id, stage.Id, actor, RepairRegionalRoad: true);
        var repaired = await store.AssignStageAsync(command, CancellationToken.None);
        if (started)
        {
            Assert.IsNotNull(repaired);
            Assert.AreEqual(regional.Id, repaired.TeamId);
            Assert.AreEqual(user, repaired.UserId);
        }
        else Assert.IsNull(repaired);
        Assert.IsNull(await store.AssignStageAsync(command, CancellationToken.None));
        await db.Entry(stage).ReloadAsync();
        Assert.AreEqual(regional.Id, stage.TeamId);
        Assert.AreEqual(status, stage.Status);
        Assert.AreEqual(startedAt?.ToUnixTimeSeconds(), stage.StartedAtUtc?.ToUnixTimeSeconds());
        Assert.AreEqual(started ? 1 : 0, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc == null));
        Assert.AreEqual(started ? 1 : 0, await db.StageAssignments.CountAsync(a => a.CaseStageId == stage.Id && a.ReleasedAtUtc != null));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == stage.Id && a.ActionCode == "operations.regional.assignment.repaired"));
    }

}
