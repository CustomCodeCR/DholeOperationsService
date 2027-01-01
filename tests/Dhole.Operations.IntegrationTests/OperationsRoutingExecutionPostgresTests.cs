using System.Net;
using System.Net.Http.Json;
using Dhole.Operations.Api.Integrations;
using System.Security.Claims;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using OpeningRouting = Dhole.Operations.Persistence.Cases.OperationsOpeningRouting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsRoutingExecutionPostgresTests
{
    private sealed class EligibleOperators : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
    }

    [TestMethod]
    [DataRow("FTL", false)]
    [DataRow("LTL", false)]
    [DataRow("AIR", false)]
    [DataRow("FTL", true)]
    [DataRow("FCL", false)]
    public async Task LegacyCorrectionPersistsCanonicalPodOnlyWhenVerified(string modality, bool explicitPod)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var pol = Guid.NewGuid();
        var poe = Guid.NewGuid();
        var canonical = Guid.NewGuid();
        var explicitId = Guid.NewGuid();
        var transport = modality == "AIR" ? "AIR" : modality == "FCL" ? "MARITIME" : "ROAD";
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            Status = "ACTIVE", ModalityCode = modality, ApertureType = "MANUAL",
            OpeningDataJson = JsonSerializer.Serialize(new { pol = "Origen", polCatalogId = pol, poe = "Entrada", poeCatalogId = poe,
                podCatalogId = explicitPod ? (Guid?)explicitId : null, shipmentType = modality, transportType = transport, incoterm = "FCA",
                booking = "histórico" }) };
        db.Cases.Add(operation);
        await db.SaveChangesAsync(ct);
        var locations = new Dictionary<Guid, OperationsItineraryPolicy.Location>
        {
            [pol] = new(pol, "Origen", "CR", "SD"),
            [poe] = new(poe, "Entrada", "SV", "SD") { CanonicalId = canonical },
            [canonical] = new(canonical, "Entrada", "SV", "SD"),
            [explicitId] = new(explicitId, "Destino", "SV", "SD")
        };
        Task<OpeningRoutingPlan> Resolve(OperationsCase c, CancellationToken _) =>
            OpeningRouting.ResolveAsync(db, c, (_, _, _) => Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(locations),
                ct, historical: true);
        var dry = await OperationsLegacyRoutingCorrection.InspectAsync(db, operation.Id, operation.Version, false, Resolve, ct);
        var shouldPersist = !explicitPod && modality != "FCL";
        Assert.AreEqual(shouldPersist, dry!.Facts.ContainsKey("podCatalogId"));
        db.ChangeTracker.Clear();
        var applied = await OperationsLegacyRoutingCorrection.InspectAsync(db, operation.Id, operation.Version, true, Resolve, ct);
        Assert.AreEqual(shouldPersist, applied!.Applied);
        db.ChangeTracker.Clear();
        var persisted = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id, ct);
        var opening = OperationsCargoMeasurements.Parse(persisted.OpeningDataJson);
        Assert.AreEqual(explicitPod ? explicitId.ToString() : shouldPersist ? canonical.ToString() : null,
            opening["podCatalogId"]?.ToString());
        Assert.AreEqual("histórico", opening["booking"]?.ToString());
        var replay = await OperationsLegacyRoutingCorrection.InspectAsync(db, operation.Id, persisted.Version, true, Resolve, ct);
        Assert.IsFalse(replay!.Applied);
        Assert.AreEqual(shouldPersist ? 1 : 0, await db.CaseAuditEntries.CountAsync(a =>
            a.CaseId == operation.Id && a.ActionCode == OperationsLegacyRoutingCorrection.AuditAction, ct));
    }

    [TestMethod]
    [DataRow("COMPLETED")]
    [DataRow("CLOSED")]
    [DataRow("CANCELLED")]
    public async Task ReconcileTerminalCaseKeepsExecutionHistoryAndIsIdempotent(string status)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            Status = status, ModalityCode = "LCL", OpeningDataJson = """{"booking":"histórico"}""" };
        var preserved = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" };
        operation.Status = "ACTIVE";
        db.AddRange(operation, preserved);
        await db.SaveChangesAsync(ct);
        operation.Status = status;
        await db.SaveChangesAsync(ct);
        var stage = new DynamicRoutingStage(Guid.NewGuid(), 1, "DESTINATION", Guid.NewGuid(), "San José", "CR",
            null, "ROAD", "LTL", "COSTA_RICA", Guid.NewGuid(), "Operaciones Costa Rica", "PLANNED",
            null, null, null, null, null, false, null);
        Task<OpeningRoutingPlan> Resolve(OperationsCase current, CancellationToken _) =>
            Task.FromResult(new OpeningRoutingPlan(new(current.Id, current.Version, [stage], [stage.TeamId!.Value], []), null, [], Guid.Empty));
        var baseline = operation.Version;
        var diagnosis = await OperationsRoutingReconciliation.ReconcileHistoricalAsync(db, operation.Id, false, Resolve, ct, baseline);
        Assert.AreEqual("RUTA_HISTORICA_INCOMPLETA", diagnosis?.Result);
        Assert.IsFalse(await db.RoutingExecutions.AnyAsync(r => r.CaseId == operation.Id, ct));

        var apply = await OperationsRoutingReconciliation.ReconcileHistoricalAsync(db, operation.Id, true, Resolve, ct, baseline);
        Assert.IsTrue(apply?.Changed);
        db.ChangeTracker.Clear();

        var persisted = await db.Cases.SingleAsync(c => c.Id == operation.Id, ct);
        Assert.AreEqual(status, persisted.Status);
        Assert.AreEqual(baseline, persisted.Version);
        Assert.AreEqual("histórico", JsonSerializer.Deserialize<JsonElement>(persisted.OpeningDataJson).GetProperty("booking").GetString());
        Assert.AreEqual("COMPLETED", (await db.CaseStages.SingleAsync(s => s.Id == preserved.Id, ct)).Status);
        Assert.IsFalse(await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == operation.Id, ct));
        Assert.IsFalse(await db.RoutingExecutions.AnyAsync(r => r.CaseId == operation.Id, ct));
        Assert.AreEqual(stage, (await OperationsRoutingReconciliation.ReadHistoricalPlanAsync(db, operation.Id, ct))!.Stages.Single());

        var replay = await OperationsRoutingReconciliation.ReconcileHistoricalAsync(db, operation.Id, true, Resolve, ct, persisted.Version);
        Assert.AreEqual("HISTORICO_CONSERVADO", replay?.Result);
        Assert.IsFalse(replay!.Changed);
        Assert.IsNull(await OperationsRoutingReconciliation.ReconcileHistoricalAsync(db, operation.Id, true, Resolve, ct, baseline + 1));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id &&
            a.ActionCode == OperationsRoutingReconciliation.HistoricalAuditAction, ct));
    }

    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public async Task ManualLegacyRouteRecoversAndReplaysWithoutReplacingStages(bool explicitPod, bool destinationCharge)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var pol = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Origen", "CR", "SD");
        var poe = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Entrada", "SV", "SD");
        var pod = explicitPod ? new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Destino", "SV", "SD") : poe;
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor, CreatedBy = actor,
            Status = "OPEN", ApertureType = "MANUAL", ModalityCode = "FTL", SourceQuoteId = Guid.NewGuid(), SourceQuoteOptionId = Guid.NewGuid(),
            OriginCountryCode = pol.CountryCode, DestinationCountryCode = pod.CountryCode,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            OpeningDataJson = JsonSerializer.Serialize(new
            {
                incoterm = "DDP", operationDirection = "EXPORT", shipmentType = "FTL", transportType = "ROAD",
                pol = pol.Label, polCatalogId = pol.Id, poe = poe.Label, poeCatalogId = poe.Id, entryCountryCode = poe.CountryCode,
                pod = explicitPod ? pod.Label : null, podCatalogId = explicitPod ? pod.Id : (Guid?)null
            })
        };
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN",
            Name = OperationsOriginRouting.CentralAmericaTeam, Members = [new() { UserId = actor }] };
        var quote = new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = operation.SourceQuoteId!.Value,
            AcceptedOptionId = operation.SourceQuoteOptionId!.Value, EventId = Guid.NewGuid(), CommercialRevision = 1,
            SnapshotJson = destinationCharge
                ? """{"costLines":[{"costDetailType":"Freight"},{"costDetailType":"DestinationCharge"}]}"""
                : """{"costLines":[{"costDetailType":"Freight"}]}""" };
        db.AddRange(operation, team, quote,
            new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = quote.QuoteId, QuoteOptionId = quote.AcceptedOptionId,
                IsPrimary = true, Status = "ACCEPTED" },
            new OperationsCaseServiceLine { CaseId = operation.Id, ServiceCode = "INT_TRANSPORT", ServiceName = "Transporte" });
        await db.SaveChangesAsync(ct);

        var points = new[] { pol, poe, pod }.DistinctBy(location => location.Id).ToDictionary(location => location.Id);
        Task<OpeningRoutingPlan> Resolve(OperationsCase record, CancellationToken token) =>
            OpeningRouting.ResolveAsync(db, record, (_, _, _) =>
                Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(points), token, historical: true);
        var recovered = await Resolve(operation, ct);
        Assert.IsFalse(recovered.Plan.RequiresReview, string.Join(",", recovered.Plan.ReviewReasons));
        var definitions = recovered.Plan.Stages;
        var kinds = destinationCharge ? new[] { "ORIGIN", "TRANSVERSAL", "DESTINATION" } : new[] { "ORIGIN", "TRANSVERSAL" };
        CollectionAssert.AreEqual(kinds, definitions.Select(s => s.Kind).ToArray());
        Assert.AreEqual(pod.Id, recovered.Plan.NormalizedPodId);
        var legacyTransit = definitions[1] with { Id = Guid.NewGuid(), Kind = "REGIONAL", Department = team.DepartmentCode };
        var oldPlan = recovered.Plan with { Stages = [definitions[0], legacyTransit], NormalizedPodId = null };
        var route = new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE", SnapshotId = quote.Id,
            Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, quote.Id), PlanJson = JsonSerializer.Serialize(oldPlan) };
        var origin = new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = definitions[0].Id, Sequence = 1,
            Kind = "ORIGIN", DepartmentCode = team.DepartmentCode, TeamId = team.Id, AssigneeId = actor,
            Status = "READY", PlanJson = JsonSerializer.Serialize(definitions[0]) };
        var transit = new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = legacyTransit.Id, Sequence = 2,
            Kind = "REGIONAL", DepartmentCode = team.DepartmentCode, TeamId = team.Id, Status = "PENDING",
            PlanJson = JsonSerializer.Serialize(legacyTransit),
            ChecklistJson = JsonSerializer.Serialize(new[] {
                new RoutingExecutionCheck("OLD_TRANSFER", "Transferencia anterior", true, true, false),
                new RoutingExecutionCheck("OLD_REPORT", "Evidencia anterior", false, false, false, "recibido", actor)
            }) };
        var task = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = transit.Id, Title = "Seguimiento", Status = "COMPLETED" };
        db.AddRange(route, origin, transit, task);
        await db.SaveChangesAsync(ct);

        var eligibility = new EligibleOperators();
        var diagnosis = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, false, Resolve, eligibility, ct);
        CollectionAssert.Contains(diagnosis!.Reasons, "DIRECT_MODE_PLAN_RECOVERY");
        var applied = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct);
        Assert.IsTrue(applied?.Changed);
        db.ChangeTracker.Clear();
        var rows = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id).OrderBy(s => s.Sequence).ToArrayAsync(ct);
        CollectionAssert.AreEqual(kinds, rows.Select(s => s.Kind).ToArray());
        Assert.AreEqual(actor, rows[0].AssigneeId);
        Assert.AreEqual(transit.Id, rows[1].Id);
        Assert.AreEqual(transit.Id, (await db.CaseTasks.SingleAsync(t => t.Id == task.Id, ct)).CaseStageId);
        if (destinationCharge)
            Assert.AreEqual(pod.Id, JsonSerializer.Deserialize<DynamicRoutingStage>(rows[2].PlanJson)!.LocationId);
        var checks = JsonSerializer.Deserialize<RoutingExecutionCheck[]>(rows[1].ChecklistJson)!;
        Assert.IsFalse(checks.Any(c => c.Code == "OLD_TRANSFER"));
        Assert.AreEqual("recibido", checks.Single(c => c.Code == "OLD_REPORT").Evidence);
        Assert.IsFalse((await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct))!.Changed);

        if (!destinationCharge) return;
        var persisted = await db.RoutingExecutions.SingleAsync(r => r.CaseId == operation.Id, ct);
        var current = JsonSerializer.Deserialize<DynamicRoutingPlan>(persisted.PlanJson)!;
        persisted.PlanJson = JsonSerializer.Serialize(current with
        {
            Stages = current.Stages.Select(stage => stage.Kind == "DESTINATION"
                ? stage with { PreviousStageId = current.Stages[1].Id }
                : stage).ToArray()
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        var stale = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, false, Resolve, eligibility, ct);
        CollectionAssert.Contains(stale!.Reasons, "DIRECT_MODE_PLAN_RECOVERY");
        Assert.IsTrue((await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct))!.Changed);
        db.ChangeTracker.Clear();
        var corrected = await db.RoutingExecutions.SingleAsync(r => r.CaseId == operation.Id, ct);
        Assert.AreEqual(definitions[0].Id, JsonSerializer.Deserialize<DynamicRoutingPlan>(corrected.PlanJson)!.Stages[2].PreviousStageId);
        Assert.IsFalse((await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct))!.Changed);
    }

    [TestMethod]
    [DataRow("EXW", "GT", "Ciudad de Guatemala", "REGIONAL")]
    [DataRow("DAP", "HN", "San Pedro Sula", "REGIONAL")]
    [DataRow("DAP", "HN", "San Pedro Sula", "ORIGIN")]
    public async Task RegionalDirectRecoveryKeepsOriginIdentityAndBypassesTransitOnTransfer(
        string incoterm, string country, string destination, string oldKind)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Operations:CommercialReconciliation:BlockOperationalTransfer"] = "false" }).Build());
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", Status = "ACTIVE",
            ModalityCode = "FTL", OriginCountryCode = "CR", DestinationCountryCode = country };
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN",
            Name = OperationsOriginRouting.CentralAmericaTeam, Members = [new() { UserId = actor }] };
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Alajuela", "", "CR");
        var poe = new RoutingScopePoint(Guid.NewGuid(), destination, "", country);
        var dap = incoterm == "DAP";
        var commercial = new QuotedRoutingScope(1, incoterm, null, "EXPORT", "FTL", "ROAD", pol, poe, poe,
            null, null, null, null, [], [], !dap, !dap, !dap, true, dap, dap, false, []);
        OperationsItineraryLeg[] legs = dap
            ? [new() { Id = Guid.NewGuid(), Sequence = 1, CaseId = operation.Id, TransportCode = "ROAD",
                FromLocationId = pol.Id, ToLocationId = poe.Id, DestinationKind = "FINAL" }]
            : [];
        var points = new Dictionary<Guid, OperationsItineraryPolicy.Location>
        {
            [pol.Id] = new(pol.Id, pol.Name, "CR", "SD"),
            [poe.Id] = new(poe.Id, poe.Name, country, "SD")
        };
        var proposed = OperationsDynamicRoutingPlan.Build(operation, OperationsCommercialRoutingScope.Resolve(commercial),
            legs, points, [team], [], new HashSet<Guid>(), opening: true);
        Assert.IsFalse(proposed.RequiresReview, string.Join(",", proposed.ReviewReasons));
        CollectionAssert.AreEqual(new[] { "ORIGIN", "TRANSVERSAL", "DESTINATION" }, proposed.Stages.Select(s => s.Kind).ToArray());
        var original = oldKind == "REGIONAL"
            ? proposed.Stages[1] with { Id = Guid.NewGuid(), Kind = oldKind, Sequence = 1, Department = team.DepartmentCode }
            : proposed.Stages[0];
        var row = new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = original.Id, Sequence = 1,
            Kind = original.Kind, DepartmentCode = team.DepartmentCode, TeamId = team.Id, AssigneeId = actor,
            Status = "IN_PROGRESS", PlanJson = JsonSerializer.Serialize(original) };
        var route = new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE",
            SnapshotId = Guid.Empty, Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, Guid.Empty),
            PlanJson = JsonSerializer.Serialize(proposed with { Stages = [original], Segments = [proposed.Segments.Single() with { Provisional = dap }] }) };
        var departedAt = DateTimeOffset.UtcNow.AddHours(-1);
        var task = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = row.Id, Title = "Evidencia histórica", Status = "COMPLETED" };
        db.AddRange(operation, team, route, row, task,
            new OperationsOriginProgress { CaseStageId = row.Id, ActualDepartureAtUtc = departedAt });
        await db.SaveChangesAsync();

        var eligibility = new EligibleOperators();
        Task<OpeningRoutingPlan> Resolve(OperationsCase _, CancellationToken __) => Task.FromResult(
            new OpeningRoutingPlan(proposed, commercial, [], Guid.Empty));
        var diagnosis = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, false, Resolve, eligibility, ct);
        Assert.IsFalse(diagnosis?.Changed);
        CollectionAssert.Contains(diagnosis!.Reasons, OperationsRoutingReconciliation.RegionalDirectStageSplit);
        Assert.AreEqual(oldKind, row.Kind);

        Assert.AreEqual(1, await db.RoutingExecutionStages.CountAsync(s => s.CaseId == operation.Id, ct));
        var recovered = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct);
        Assert.IsTrue(recovered?.Changed);
        Assert.AreEqual("ORIGIN", row.Kind);
        Assert.AreEqual(actor, row.AssigneeId);
        Assert.AreEqual(row.Id, (await db.CaseTasks.SingleAsync(t => t.Id == task.Id, ct)).CaseStageId);
        var replay = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, actor, true, Resolve, eligibility, ct);
        Assert.AreEqual("CORRECTO", replay?.Result);
        Assert.IsFalse(replay?.Changed);
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id).OrderBy(s => s.Sequence).ToArrayAsync(ct);
        CollectionAssert.AreEqual(new[] { "ORIGIN", "TRANSVERSAL", "DESTINATION" }, stages.Select(s => s.Kind).ToArray());
        Assert.AreEqual("IN_PROGRESS", stages[1].Status);
        Assert.AreEqual("PENDING", stages[2].Status);
        Assert.AreEqual(pol.Id, JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!.LocationId);
        Assert.AreEqual(poe.Id, JsonSerializer.Deserialize<DynamicRoutingStage>(stages[2].PlanJson)!.LocationId);
        Assert.AreEqual(team.Id, stages[2].TeamId);
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(m => m.EventName == "operations.case.updated.v1" &&
            EF.Functions.JsonContains(m.PayloadJson, JsonSerializer.Serialize(new { caseId = operation.Id, version = operation.Version })), ct));
        using var services = new ServiceCollection().AddSingleton<IOperationsAssignmentEligibility>(eligibility).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services, User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim("company_id", operation.CompanyId.ToString()),
            new Claim("scope", $"operations.case.read operations.origin.read operations.origin.update dhole.operations.origin.transfer operations.transit.read operations.transit.update operations.destination.read operations.destination.{country.ToLowerInvariant()} operations.workflow.transfer")
        ], "integration-test")) };
        var access = new OperationsCaseAccess(db);
        Assert.IsTrue(await access.CanAccessRoutingStageAsync(stages[2], http.User, false, ct, navigationOnly: true));
        var navigation = await OperationsRoutingExecutionEndpoints.ReadNavigationAsync(operation.Id, db, access, http, ct);
        CollectionAssert.AreEqual(new[] { "COORDINACION_ORIGEN", "TRANSITO", "DESTINO" }, navigation.Select(s => s.Tab).ToArray());
        Assert.IsFalse(navigation[2].CanEdit);
        ((ClaimsIdentity)http.User.Identity!).RemoveClaim(http.User.FindFirst("scope")!);
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim("scope", "operations.case.read operations.origin.read"));
        var restricted = await OperationsRoutingExecutionEndpoints.ReadNavigationAsync(operation.Id, db, access, http, ct);
        Assert.AreEqual(row.Id, restricted.Single().Stage.Id);
        ((ClaimsIdentity)http.User.Identity!).RemoveClaim(http.User.FindFirst("scope")!);
        ((ClaimsIdentity)http.User.Identity!).AddClaim(new Claim("scope",
            "operations.case.read operations.origin.read operations.origin.update dhole.operations.origin.transfer operations.transit.read operations.transit.update operations.workflow.transfer"));
        var (costStages, segments) = await OperationsCostResponsibility.LoadAsync(db, operation, ct);
        foreach (var category in new[] { "AgentCharge", "OriginCharge", "Freight", "Pickup", "DestinationCharge", "Delivery" })
        {
            var line = new OperationsCommercialSnapshotReader.SnapshotCost(Guid.NewGuid().ToString(), category,
                null, null, "USD", null, 1, 30, 30, null, category, "PerShipment", null, null, null, null);
            var owner = OperationsCostResponsibility.Resolve(line, costStages, segments)?.Stage;
            Assert.AreEqual(category is "DestinationCharge" or "Delivery" ? stages[2].Id : row.Id, owner?.Id);
            Assert.AreEqual(team.Id, owner?.TeamId);
        }
        var forbidden = await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, stages[1].Id,
            new(operation.Version, stages[1].Version, Guid.NewGuid(), "ADVANCE"), http, db, access, ct);
        Assert.IsInstanceOfType<Microsoft.AspNetCore.Http.HttpResults.ForbidHttpResult>(forbidden);

        row.ChecklistJson = "[]";
        await db.SaveChangesAsync(ct);
        var advanced = await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, row.Id,
            new(operation.Version, row.Version, Guid.NewGuid(), "ADVANCE"), http, db, access, ct);
        Assert.AreEqual(200, ((IStatusCodeHttpResult)advanced).StatusCode);
        Assert.AreEqual("IN_PROGRESS", stages[1].Status);
        Assert.AreEqual("READY", stages[2].Status);
        Assert.AreEqual(actor, stages[2].AssigneeId);
    }

    private sealed class ApprovalCatalog(OperationsItineraryPolicy.Location[] points, Guid service, Guid equipment)
        : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/config/operations/route-locations/resolve")
            {
                var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                var ids = payload.GetProperty("ids").Deserialize<Guid[]>()!;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(points.Where(p => ids.Contains(p.Id))) };
            }
            object? body = request.RequestUri?.AbsolutePath switch
            {
                "/api/config/catalog-items/select" when request.RequestUri.Query.Contains("pricing-services") =>
                    new[] { new { id = service, code = "DOCUMENTATION", value = "Documentación", isActive = true } },
                "/api/config/catalog-items/select" when request.RequestUri.Query.Contains("container-types") =>
                    new[] { new { id = equipment, code = "40HC", value = "40HC", isActive = true } },
                "/api/config/catalog-items/select" => points.Select(point => new
                {
                    id = point.Id, code = point.Id.ToString(), value = point.Label, isActive = true,
                    metadataJson = JsonSerializer.Serialize(new { countryCode = point.CountryCode, terminalType = point.TerminalType })
                }),
                _ => null
            };
            return body is null ? new HttpResponseMessage(HttpStatusCode.Forbidden) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task OriginPlanningSavesShanghaiAndRecoversRegionalDestinationWithoutReplacingOrigin(bool hasDraftLeg, bool departed)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var ct = CancellationToken.None;
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync(ct);
        var ningbo = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Ningbo, China", "CN", "CY");
        var shanghai = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Shanghai, China", "CN", "CY");
        var balboa = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Balboa, Panamá", "PA", "CY");
        var honduras = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "San Pedro Sula, Honduras", "HN", "SD");
        var sanJose = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "San José, Costa Rica", "CR", "SD");
        var expectedDeparture = new DateTimeOffset(2026, 11, 27, 6, 0, 0, TimeSpan.Zero);
        var departureEvent = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var quote = Guid.NewGuid();
        var option = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", Status = "ACTIVE",
            ApertureType = "AUTOMATIC", ModalityCode = "LCL", OriginCountryCode = "CN", DestinationCountryCode = "HN",
            SourceQuoteId = quote, SourceQuoteOptionId = option, Version = 11,
            OpeningDataJson = JsonSerializer.Serialize(new { shipmentType = "LCL", transportType = "MARITIME",
                incoterm = "FOB", operationDirection = "IMPORT", entryCountryCode = "PA", bookingNumber = "BOOKING-QA",
                pol = ningbo.Label, polCatalogId = ningbo.Id, poe = balboa.Label, poeCatalogId = balboa.Id,
                pod = honduras.Label, podCatalogId = honduras.Id }) };
        RoutingScopePoint Point(OperationsItineraryPolicy.Location point) => new(point.Id, point.Label, point.Id.ToString(), point.CountryCode);
        var scope = new QuotedRoutingScope(1, "FOB", null, "IMPORT", "LCL", "MARITIME", Point(ningbo), Point(balboa),
            Point(honduras), null, null, null, null, [], [], false, false, true, false, false, false, false,
            ["SERVICE_LOCATION_UNRESOLVED"]);
        var snapshot = new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = quote, AcceptedOptionId = option,
            EventId = Guid.NewGuid(), CommercialRevision = 1,
            SnapshotJson = JsonSerializer.Serialize(new { commercialRoutingScope = scope }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        var link = new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = quote, QuoteOptionId = option,
            Status = "ACCEPTED", IsPrimary = true, SnapshotVersion = 1 };
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN",
            Name = OperationsOriginRouting.LclAirTeam,
            Members = [new() { UserId = actor, IsAvailable = true, CapacityPoints = 100 }] };
        var panama = new OperationsTeam { CompanyId = company, DepartmentCode = "PANAMA", Name = "Operaciones Panamá" };
        var destination = new OperationsTeam { CompanyId = company, DepartmentCode = "DESTINO_HN", Name = "Destino Regional" };
        var regional = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = OperationsOriginRouting.CentralAmericaTeam };
        var transit = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Tránsito" };
        var documentation = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "DOCUMENTACION", Status = "COMPLETED" };
        var origin = new DynamicRoutingStage(Guid.NewGuid(), 1, "ORIGIN", ningbo.Id, ningbo.Label, "CN", null, "MARITIME",
            "LCL", originTeam.DepartmentCode, originTeam.Id, originTeam.Name, "PLANNED", null, null, null, null, null, false, null)
            { LocationRole = "POL" };
        var plan = new DynamicRoutingPlan(operation.Id, 11, [origin], [originTeam.Id], [])
            { OpeningWarnings = ["SERVICE_LOCATION_UNRESOLVED", "ONWARD_SCOPE_UNRESOLVED"] };
        var route = new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE", SnapshotId = snapshot.Id,
            PlanJson = JsonSerializer.Serialize(plan), Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, snapshot.Id) };
        var retainedCheck = new RoutingExecutionCheck("QA_CHECK", "Evidencia previa", true, false, false, "QA", actor);
        var stage = new OperationsRoutingExecutionStage { CaseId = operation.Id, Kind = "ORIGIN", Sequence = 1,
            DepartmentCode = originTeam.DepartmentCode, TeamId = originTeam.Id, Status = departed ? "IN_PROGRESS" : "READY", AssigneeId = actor,
            PlanStageId = origin.Id, PlanJson = JsonSerializer.Serialize(origin), ChecklistJson = JsonSerializer.Serialize(new[] { retainedCheck }) };
        var document = new OperationsDocument { CaseId = operation.Id, OwnerStageId = stage.Id, DocumentTypeCode = "BOOKING" };
        var task = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = stage.Id, OwnerTeamId = originTeam.Id,
            Title = "Tarea previa", CreatedBy = actor, AssignedUserId = actor };
        db.AddRange(operation, originTeam, panama, destination, regional, transit, documentation, snapshot, link, route, stage,
            new OperationsOriginProgress { CaseStageId = stage.Id, StatusCode = "BOOKING_READY",
                ActualDepartureAtUtc = departed ? expectedDeparture : null, DepartureEventId = departed ? departureEvent : null }, task, document);
        var plannedDeparture = new DateTimeOffset(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);
        var legacyTransit = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "TRANSITO",
            TeamId = transit.Id, Status = "SKIPPED" };
        var draftLeg = new OperationsItineraryLeg { CaseId = operation.Id, TransitStageId = legacyTransit.Id, Sequence = 1, Status = "DRAFT",
            FromLocationId = ningbo.Id, FromCountryCode = "CN", FromLabel = ningbo.Label,
            ToLocationId = balboa.Id, ToCountryCode = "PA", ToLabel = balboa.Label, TransportCode = "MARITIME",
            PlannedDepartureAtUtc = plannedDeparture };
        OperationsRoutingExecutionStage? oldEntryStage = null;
        if (hasDraftLeg) db.AddRange(legacyTransit, draftLeg);
        if (departed)
        {
            draftLeg.Status = "IN_TRANSIT";
            draftLeg.ActualDepartureAtUtc = expectedDeparture;
            var oldEntry = new DynamicRoutingStage(Guid.NewGuid(), 2, "DESTINATION", balboa.Id, balboa.Label, "PA",
                draftLeg.Id, "MARITIME", "LCL", panama.DepartmentCode, panama.Id, panama.Name, "PLANNED",
                null, null, null, null, origin.Id, true, null) { LocationRole = "POE" };
            oldEntryStage = new OperationsRoutingExecutionStage { CaseId = operation.Id, Kind = oldEntry.Kind,
                Sequence = oldEntry.Sequence, DepartmentCode = oldEntry.Department, TeamId = oldEntry.TeamId,
                PlanStageId = oldEntry.Id, PlanJson = JsonSerializer.Serialize(oldEntry) };
            route.PlanJson = JsonSerializer.Serialize(plan with { Stages = [origin, oldEntry],
                ParticipatingTeamIds = [originTeam.Id, panama.Id] });
            db.Add(oldEntryStage);
            db.AddRange(new[] { (balboa, sanJose), (sanJose, honduras) }.Select((leg, index) =>
                new OperationsItineraryLeg { CaseId = operation.Id, TransitStageId = legacyTransit.Id, Sequence = index + 2,
                    FromLocationId = leg.Item1.Id, FromCountryCode = leg.Item1.CountryCode, FromLabel = leg.Item1.Label,
                    ToLocationId = leg.Item2.Id, ToCountryCode = leg.Item2.CountryCode, ToLabel = leg.Item2.Label,
                    TransportCode = "ROAD", Status = "DRAFT", DestinationKind = "NONE" }));
        }
        await db.SaveChangesAsync(ct);

        using var catalog = new ApprovalCatalog([ningbo, shanghai, balboa, sanJose, honduras], Guid.NewGuid(), Guid.NewGuid());
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Config:ApiBaseUrl"] = "http://config.test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsCrmAccountResolver>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsAuthUserVerifier>();
        builder.Services.AddSingleton<IHttpClientFactory>(catalog);
        builder.Services.AddSingleton<IOperationsAssignmentEligibility, EligibleOperators>();
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, actor.ToString()), new Claim("company_id", company.ToString()),
            new Claim("scope", "operations.case.read operations.origin.read operations.origin.update dhole.operations.origin.edit-planning")
        ], "test"));
        app.Use((context, next) => { context.User = principal; return next(context); });
        app.UseAuthorization();
        app.MapOperationsCaseWorkspaceEndpoints();
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test");
        Task<HttpResponseMessage> Save(long version, string? reason = null) =>
            client.PostAsJsonAsync($"/api/operations/cases/{operation.Id}/origin/planning?stageId={stage.Id}",
                new { expectedVersion = version, routeCorrectionReason = reason, route = new { pol = new { id = shanghai.Id, code = shanghai.Id.ToString(), label = shanghai.Label } } }, ct);

        if (departed)
        {
            using var unconfirmed = await Save(11);
            Assert.AreEqual(HttpStatusCode.Conflict, unconfirmed.StatusCode);
            Assert.AreEqual("OPERATIONS_ORIGIN_ROUTE_ITINERARY_REVIEW_REQUIRED",
                (await unconfirmed.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());
        }
        using var saved = await Save(11, departed ? "Rectificación documental del puerto de salida" : null);
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync(ct));
        var receipt = await saved.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.AreEqual(12, receipt.GetProperty("version").GetInt64());
        CollectionAssert.AreEquivalent(departed ? new[] { "SERVICE_LOCATION_UNRESOLVED" } :
            new[] { "SERVICE_LOCATION_UNRESOLVED", "ONWARD_PHYSICAL_ROUTE_REQUIRED" },
            receipt.GetProperty("warnings").Deserialize<string[]>()!);
        using var stale = await Save(11);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.AreEqual("OPERATIONS_CASE_VERSION_CONFLICT", (await stale.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("code").GetString());

        db.ChangeTracker.Clear();
        var persisted = await db.Cases.SingleAsync(c => c.Id == operation.Id, ct);
        Assert.AreEqual(shanghai.Id.ToString(), OperationsCargoMeasurements.Parse(persisted.OpeningDataJson)["polCatalogId"]?.ToString());
        Assert.AreEqual(12, persisted.Version);
        Assert.AreEqual(quote, persisted.SourceQuoteId);
        Assert.IsTrue(await db.CaseQuoteLinks.AnyAsync(q => q.CaseId == operation.Id && q.QuoteOptionId == option && q.IsPrimary, ct));
        var rows = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED").OrderBy(s => s.Sequence).ToArrayAsync(ct);
        CollectionAssert.AreEqual(departed ? new[] { originTeam.Id, panama.Id, regional.Id, regional.Id, transit.Id } : new[] { originTeam.Id, panama.Id, regional.Id, transit.Id }, rows.Select(s => s.TeamId!.Value).ToArray());
        CollectionAssert.AreEqual(departed ? new[] { "ORIGIN", "HUB", "HUB", "DESTINATION", "TRANSVERSAL" } : new[] { "ORIGIN", "HUB", "DESTINATION", "TRANSVERSAL" }, rows.Select(s => s.Kind).ToArray());
        Assert.AreEqual(stage.Id, rows[0].Id);
        Assert.AreEqual(actor, rows[0].AssigneeId);
        Assert.AreEqual(departed ? "IN_PROGRESS" : "READY", rows[0].Status);
        CollectionAssert.Contains(JsonSerializer.Deserialize<RoutingExecutionCheck[]>(rows[0].ChecklistJson)!, retainedCheck);
        Assert.AreEqual("BOOKING_READY", await db.OriginProgress.Where(p => p.CaseStageId == stage.Id).Select(p => p.StatusCode).SingleAsync(ct));
        Assert.AreEqual("COMPLETED", await db.CaseStages.Where(s => s.Id == documentation.Id).Select(s => s.Status).SingleAsync(ct));
        Assert.IsTrue(await db.Documents.AnyAsync(d => d.Id == document.Id && d.OwnerStageId == stage.Id, ct));
        Assert.IsTrue(await db.CaseTasks.AnyAsync(t => t.Id == task.Id && t.CaseStageId == stage.Id && t.AssignedUserId == actor, ct));
        var persistedRoute = await db.RoutingExecutions.SingleAsync(r => r.CaseId == operation.Id, ct);
        var persistedPlan = JsonSerializer.Deserialize<DynamicRoutingPlan>(persistedRoute.PlanJson)!;
        Assert.AreEqual(shanghai.Id, persistedPlan.Stages[0].LocationId);
        Assert.AreEqual(shanghai.Id, persistedPlan.Segments[0].FromLocationId);
        Assert.AreEqual(honduras.Id, persistedPlan.Stages.Single(s => s.Kind == "DESTINATION").LocationId);
        Assert.AreEqual(departed ? honduras.Id : balboa.Id, persistedPlan.Segments[^1].ToLocationId);
        Assert.IsFalse(persistedPlan.Segments[^1].Provisional);
        if (departed)
        {
            Assert.HasCount(3, persistedPlan.Segments);
            Assert.AreEqual(oldEntryStage!.Id, rows[1].Id);
            CollectionAssert.AreEqual(new[] { "MARITIME", "ROAD", "ROAD" }, persistedPlan.Segments.Select(l => l.Transport).ToArray());
            Assert.AreEqual(sanJose.Id, persistedPlan.Stages[2].LocationId);
            Assert.AreEqual(persistedPlan.Stages[2].Id, persistedPlan.Stages[3].PreviousStageId);
            Assert.HasCount(2, new[] { rows[2].Id, rows[3].Id }.Distinct());
            var progress = await db.OriginProgress.SingleAsync(p => p.CaseStageId == stage.Id, ct);
            Assert.AreEqual(expectedDeparture, progress.ActualDepartureAtUtc);
            Assert.AreEqual(departureEvent, progress.DepartureEventId);
        }
        if (hasDraftLeg)
        {
            var registered = await db.ItineraryLegs.SingleAsync(l => l.Id == draftLeg.Id, ct);
            Assert.AreEqual(shanghai.Id, registered.FromLocationId);
            Assert.AreEqual(plannedDeparture, registered.PlannedDepartureAtUtc);
            Assert.AreEqual(departed ? "IN_TRANSIT" : "DRAFT", registered.Status);
            Assert.AreEqual(departed ? expectedDeparture : (DateTimeOffset?)null, registered.ActualDepartureAtUtc);
            Assert.AreEqual(registered.Id, persistedPlan.Segments[0].Id);
        }
        Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id &&
            a.ActionCode == "operations.routing.modification.applied", ct));
        Assert.IsTrue(await db.OutboxMessages.AnyAsync(m => m.EventName == "operations.case.updated.v1" &&
            EF.Functions.JsonContains(m.PayloadJson, JsonSerializer.Serialize(new { caseId = operation.Id, version = 12 })), ct));

        var routeVersion = persistedRoute.Version;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await OperationsStageChecklistGate.LockAsync(db, operation.Id, ct);
        var rerun = await OperationsRoutingModification.ApplyAsync(db, persisted,
            new(persistedPlan, scope, [], snapshot.Id), actor, new EligibleOperators(), ct, planning: true);
        Assert.IsNull(rerun);
        await transaction.CommitAsync(ct);
        Assert.AreEqual(routeVersion, persistedRoute.Version);
        Assert.AreEqual(departed ? 5 : 4, await db.RoutingExecutionStages.CountAsync(r => r.CaseId == operation.Id, ct));
    }

    [TestMethod]
    [DataRow("MANUAL", "FCL", false, false)]
    [DataRow("AUTOMATIC", "LCL", false, false)]
    [DataRow("AUTOMATIC", "FCL", false, true)]
    [DataRow("AUTOMATIC", "FCL", true, false)]
    [DataRow("AUTOMATIC", "FCL", true, true)]
    public async Task ApprovalRejectsMissingDocumentsThenCompletesReviewAndTransfersOnce(
        string apertureType, string modality, bool onwardWarning, bool serviceWarning)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        var ct = CancellationToken.None;
        await db.Database.MigrateAsync(ct);

        var reviewer = Guid.NewGuid();
        var operatorId = Guid.NewGuid();
        var service = Guid.NewGuid();
        var equipment = Guid.NewGuid();
        var pol = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Shanghai", "CN", "CY");
        var poe = onwardWarning
            ? new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Los Angeles", "US", "CY")
            : new OperationsItineraryPolicy.Location(Guid.NewGuid(), "Balboa", "PA", "CY");
        var pod = new OperationsItineraryPolicy.Location(Guid.NewGuid(), "San José", "CR", "SD");
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), CreatedBy = reviewer, AccountId = Guid.NewGuid(), ExecutiveUserId = reviewer,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], ApertureType = apertureType, ModalityCode = modality,
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "PENDING_VALIDATION",
            OpeningDataJson = JsonSerializer.Serialize(new
            {
                source = apertureType == "MANUAL" ? "MANUAL" : "PRICING",
                openingValidationVersion = apertureType == "MANUAL" ? 10 : 0,
                shipmentType = modality, transportType = "MARITIME", operationDirection = "IMPORT", incoterm = "FOB",
                cargoDescription = "Carga de prueba", pol = pol.Label, polCatalogId = pol.Id, polTerminalType = pol.TerminalType,
                poe = poe.Label, poeCatalogId = poe.Id, poeTerminalType = poe.TerminalType,
                pod = pod.Label, podCatalogId = pod.Id, podTerminalType = pod.TerminalType,
                equipment = modality == "FCL" ? new[] { new { quantity = 1, equipmentType = "40HC", equipmentCatalogId = equipment, equipmentCatalogCode = "40HC" } } : [],
                services = new[] { service }, serviceSelections = new[] { new { id = service, code = "DOCUMENTATION", label = "Documentación" } },
                carrierReference = "Proveedor histórico pendiente", providerSelections = Array.Empty<object>()
            })
        };
        var apertures = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "APERTURAS",
            Name = "Aperturas", Members = [new() { UserId = reviewer, IsAvailable = true }] };
        var origin = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN",
            Name = modality == "FCL" ? OperationsOriginRouting.FclTeam : OperationsOriginRouting.LclAirTeam,
            Members = [new() { UserId = operatorId, IsAvailable = true, CapacityPoints = 100 }] };
        var opening = new OperationsCaseStage { CaseId = operation.Id, TeamId = apertures.Id,
            DepartmentCode = "APERTURAS", Status = "PENDING_VALIDATION" };
        var legacy = new OperationsCaseStage { CaseId = operation.Id, TeamId = origin.Id,
            DepartmentCode = origin.DepartmentCode, Status = "PENDING" };
        var validation = new OperationsApertureValidation { CaseStageId = opening.Id, UserId = reviewer, TeamId = apertures.Id, Slot = 1 };
        db.AddRange(operation, apertures, origin, opening, legacy, validation,
            new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "PANAMA", Name = "Operaciones Panamá" },
            new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COSTA_RICA", Name = "Operaciones Costa Rica" },
            new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito" },
            new OperationsCaseTask { CaseId = operation.Id, CaseStageId = legacy.Id, Title = "Regla anterior",
                RuleCode = "OBSOLETE_ORIGIN_TEST_RULE", CreatedBy = Guid.Empty, Status = "SKIPPED" });
        if (apertureType == "AUTOMATIC")
        {
            var quote = Guid.NewGuid();
            var option = Guid.NewGuid();
            operation.SourceQuoteId = quote;
            operation.SourceQuoteOptionId = option;
            var accepted = new QuotedRoutingScope(1, "FOB", null, "IMPORT", modality, "MARITIME",
                new(pol.Id, pol.Label, "", "CN"), new(poe.Id, poe.Label, "", poe.CountryCode), new(pod.Id, pod.Label, "", "CR"),
                null, null, null, null, [], [], false, false, onwardWarning, false, false, false, false,
                serviceWarning ? ["SERVICE_LOCATION_UNRESOLVED"] : []);
            db.AddRange(new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = quote, AcceptedOptionId = option,
                    EventId = Guid.NewGuid(), CommercialRevision = 1, SnapshotJson = JsonSerializer.Serialize(
                        new { commercialRoutingScope = accepted }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) },
                new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = quote, QuoteOptionId = option,
                    Status = "ACCEPTED", IsPrimary = true, SnapshotVersion = 1 });
        }
        var rules = OperationsChecklistPolicy.Rules("APERTURAS", modality, "CR", operation.OpeningDataJson, []);
        var tasks = rules.Select(r => new OperationsCaseTask { CaseId = operation.Id, CaseStageId = opening.Id,
            RuleCode = r.Code, Title = r.Title, Status = r.Code is "OPENING_REVIEW" or "OPENING_2027_INITIAL_DOCS" ? "PENDING" : "COMPLETED" }).ToArray();
        db.AddRange(tasks);
        await db.SaveChangesAsync(ct);

        using var factory = new ApprovalCatalog([pol, poe, pod], service, equipment);
        var reviewerUser = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, reviewer.ToString()), new Claim("company_id", operation.CompanyId.ToString()),
            new Claim("scope", "operations.case.read operations.aperture.validation.review")
        ], "test"));
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Config:ApiBaseUrl"] = "http://config.test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsAuthUserVerifier>();
        builder.Services.AddSingleton<IHttpClientFactory>(factory);
        builder.Services.AddSingleton<IOperationsAssignmentEligibility, EligibleOperators>();
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.Use((context, next) => { context.User = reviewerUser; return next(context); });
        app.UseAuthorization();
        app.MapOperationsTeamValidationEndpoints();
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test");
        var path = $"/api/operations/cases/{operation.Id}/aperture-validations";
        Task<HttpResponseMessage> Approve(long version) => client.PostAsJsonAsync($"{path}/{validation.Id}/decision",
            new OperationsTeamValidationEndpoints.ReviewDecisionRequest("APPROVED", null, version), ct);
        using var blocked = await Approve(operation.Version);
        Assert.AreEqual(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.AreEqual("PENDING", await db.ApertureValidations.Where(v => v.Id == validation.Id).Select(v => v.Status).SingleAsync(ct));
        Assert.IsFalse(await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == operation.Id, ct));

        db.ChangeTracker.Clear();
        var documents = await db.CaseTasks.SingleAsync(t => t.CaseStageId == opening.Id && t.RuleCode == "OPENING_2027_INITIAL_DOCS", ct);
        documents.Status = "COMPLETED";
        documents.CompletedBy = reviewer;
        documents.CompletedAtUtc = DateTimeOffset.UtcNow;
        documents.CompletionSource = "MANUAL";
        await db.SaveChangesAsync(ct);
        var validationPair = await client.GetFromJsonAsync<JsonElement>(path, ct);
        var readiness = validationPair.GetProperty("approval");
        Assert.IsTrue(readiness.GetProperty("canApprove").GetBoolean(), readiness.ToString());
        Assert.AreEqual(origin.Id, readiness.GetProperty("receiver").GetProperty("teamId").GetGuid());
        var expectedWarnings = new List<string>();
        if (onwardWarning) expectedWarnings.Add("ONWARD_SCOPE_UNRESOLVED");
        if (serviceWarning) expectedWarnings.Add("SERVICE_LOCATION_UNRESOLVED");
        CollectionAssert.AreEquivalent(expectedWarnings, readiness.GetProperty("warnings").Deserialize<string[]>()!);
        var expectedVersion = validationPair.GetProperty("caseVersion").GetInt64();
        using var result = await Approve(expectedVersion);
        Assert.AreEqual(HttpStatusCode.OK, result.StatusCode, await result.Content.ReadAsStringAsync(ct));
        db.ChangeTracker.Clear();
        using var retry = await Approve(expectedVersion);
        Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode);
        Assert.AreEqual("COMPLETED", await db.CaseStages.Where(s => s.Id == opening.Id).Select(s => s.Status).SingleAsync(ct));
        var review = await db.CaseTasks.SingleAsync(t => t.CaseStageId == opening.Id && t.RuleCode == "OPENING_REVIEW", ct);
        Assert.AreEqual("COMPLETED", review.Status);
        Assert.AreEqual(reviewer, review.CompletedBy);
        Assert.AreEqual("AUTOMATIC", review.CompletionSource);
        var routed = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        string[] expectedStages = onwardWarning ? ["ORIGIN", "TRANSIT"] : ["ORIGIN", "HUB", "DESTINATION", OperationsDynamicRoutingPlan.Transversal];
        CollectionAssert.AreEqual(expectedStages, routed.Select(s => s.Kind).ToArray());
        Assert.AreEqual("READY", routed[0].Status);
        Assert.AreEqual(origin.Id, routed[0].TeamId);
        Assert.AreEqual(operatorId, routed[0].AssigneeId);
        Assert.IsNotEmpty(JsonSerializer.Deserialize<RoutingExecutionCheck[]>(routed[0].ChecklistJson)!);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id &&
            a.ActorUserId == reviewer && a.ActionCode == "operations.aperture.validation.reviewed", ct));
        var route = await db.RoutingExecutions.SingleAsync(r => r.CaseId == operation.Id, ct);
        var plan = JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson)!;
        CollectionAssert.AreEquivalent(expectedWarnings, plan.OpeningWarnings);
        var casePayload = JsonSerializer.Serialize(new { caseId = operation.Id });
        Assert.IsTrue(await db.OutboxMessages.AnyAsync(m => m.EventName == "operations.case.validated.v1" &&
            EF.Functions.JsonContains(m.PayloadJson, casePayload), ct));
        if (expectedWarnings.Count == 0) return;

        Assert.IsFalse(await db.ItineraryLegs.AnyAsync(leg => leg.CaseId == operation.Id, ct));
        var http = new DefaultHttpContext { RequestServices = app.Services, User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, operatorId.ToString()), new Claim("company_id", operation.CompanyId.ToString()),
            new Claim("scope", "operations.case.read operations.origin.read operations.origin.update operations.workflow.transfer dhole.operations.origin.transfer")
        ], "test")) };
        var currentVersion = await db.Cases.Where(c => c.Id == operation.Id).Select(c => c.Version).SingleAsync(ct);
        var advance = await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, routed[0].Id,
            new(currentVersion, routed[0].Version, Guid.NewGuid(), "ADVANCE"), http, db, new OperationsCaseAccess(db), ct);
        Assert.AreEqual(409, ((IStatusCodeHttpResult)advance).StatusCode);
        StringAssert.Contains(JsonSerializer.Serialize(((IValueHttpResult)advance).Value), expectedWarnings[0]);

        if (onwardWarning || !serviceWarning) return;
        // Recreate the former approval footprint without altering the active stage.
        route.PlanJson = JsonSerializer.Serialize(plan with { Stages = [plan.Stages[0]], Segments = [] });
        await db.RoutingExecutionStages.Where(stage => stage.CaseId == operation.Id && stage.Status == "PENDING")
            .ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var catalog = app.Services.GetRequiredService<IServiceScopeFactory>();
        using var resolverScope = catalog.CreateScope();
        var resolver = resolverScope.ServiceProvider.GetRequiredService<OperationsItineraryCatalog>();
        Task<OpeningRoutingPlan> Resolve(OperationsCase record, CancellationToken token) =>
            OpeningRouting.ResolveAsync(db, record,
                (ids, anchors, cancellation) => resolver.ResolveAsync(ids, "Bearer test", cancellation, anchors),
                token, historical: true);
        var recovered = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, null, true,
            Resolve, new EligibleOperators(), ct, missingInstancesOnly: true);
        Assert.IsTrue(recovered?.Changed, string.Join(",", recovered?.Reasons ?? []));
        db.ChangeTracker.Clear();
        var restored = await db.RoutingExecutionStages.Where(s => s.CaseId == operation.Id && s.Status != "SUPERSEDED")
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        CollectionAssert.AreEqual(expectedStages, restored.Select(s => s.Kind).ToArray());
        Assert.AreEqual(routed[0].Id, restored[0].Id);
        Assert.AreEqual(routed[0].Version, restored[0].Version);
        Assert.AreEqual(routed[0].AssigneeId, restored[0].AssigneeId);
        Assert.AreEqual(routed[0].ChecklistJson, restored[0].ChecklistJson);
        var repeated = await OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, null, true,
            Resolve, new EligibleOperators(), ct, missingInstancesOnly: true);
        Assert.IsFalse(repeated?.Changed);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id &&
            a.ActionCode == OperationsRoutingReconciliation.AuditAction, ct));
    }

    [TestMethod]
    [DataRow("wrong-team", "EQUIPO_INCORRECTO", "CORRECTO")]
    [DataRow("wrong-operator", "OPERATIVO_INCORRECTO", "CORRECTO")]
    [DataRow("empty-checklist", "RUTA_INCOMPLETA", "CORRECTO")]
    [DataRow("manual", "RUTA_INCOMPLETA", "CORRECTO")]
    [DataRow("canonical-origin", "RUTA_INCOMPLETA", "CORRECTO")]
    [DataRow("progress", "EQUIPO_INCORRECTO", "REVISION_POR_PROGRESO")]
    [DataRow("dynamic-progress", "EQUIPO_INCORRECTO", "CORRECTO")]
    [DataRow("legacy-progress", "EQUIPO_INCORRECTO", "CORRECTO")]
    [DataRow("legacy-single-segment", "EQUIPO_INCORRECTO", "CORRECTO")]
    [DataRow("legacy-future", "EQUIPO_INCORRECTO", "CORRECTO")]
    [DataRow("draft", "", "")]
    [DataRow("unverified-reception", "DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES")]
    [DataRow("unverified-reception-with-origin", "DATOS_INSUFICIENTES", "DATOS_INSUFICIENTES")]
    public async Task ReconciliationChecksOccupiedStagesAndIsIdempotent(string scenario, string finding, string result)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), Idtra = "QA" + Guid.NewGuid().ToString("N")[..24],
            ModalityCode = "FCL", Status = scenario == "draft" ? "DRAFT" : "ACTIVE" };
        var user = Guid.NewGuid();
        var available = Guid.NewGuid();
        var transit = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito",
            Members = [new() { UserId = available, CapacityPoints = 100 }] };
        var origin = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origen" };
        if (scenario is "manual" or "empty-checklist") transit.Members.Add(new() { UserId = user, CapacityPoints = 2 });
        var canonicalOrigin = scenario == "canonical-origin";
        if (canonicalOrigin)
        {
            origin.Name = OperationsOriginRouting.FclTeam;
            origin.Members.Add(new() { UserId = user, CapacityPoints = 2 });
        }
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Shanghai", "CNSHA", "CN");
        var poe = new RoutingScopePoint(Guid.NewGuid(), "Balboa", "PABLB", "PA");
        operation.OpeningDataJson = JsonSerializer.Serialize(new { incoterm = "CIF", operationDirection = "IMPORT",
            polCatalogId = pol.Id, poeCatalogId = poe.Id });
        var scope = OperationsCommercialRoutingScope.FromOpening(operation, []);
        var locations = new[] { pol, poe }.ToDictionary(p => p.Id, p => new OperationsItineraryPolicy.Location(p.Id, p.Name, p.Country!, "CY"));
        var canonicalPol = Guid.NewGuid();
        if (canonicalOrigin) locations[pol.Id] = locations[pol.Id] with { CanonicalId = canonicalPol };
        var singleLegacySegment = scenario == "legacy-single-segment";
        var legacyProgress = scenario is "legacy-progress" or "legacy-future" || singleLegacySegment;
        OperationsChecklistPolicy.Service[] reception = scenario switch
        {
            "legacy-future" => [new("RECEPTION", "Recepción")],
            "canonical-origin" => [new("PACKING", "Embalaje")],
            _ => []
        };
        scope = OperationsCommercialRoutingScope.FromOpening(operation, reception);
        var panama = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "PANAMA", Name = "Operaciones Panamá" };
        if (scenario == "legacy-future") panama.Members.Add(new() { UserId = available, CapacityPoints = 100 });
        var leg = new OperationsItineraryLeg { CaseId = operation.Id, Sequence = 1,
            FromLocationId = pol.Id, ToLocationId = poe.Id, TransportCode = "MARITIME",
            FromCountryCode = "CN", ToCountryCode = "PA" };
        var plan = OperationsDynamicRoutingPlan.Build(operation, scope, legacyProgress ? [leg] : [], locations,
            [origin, transit, panama], [], new HashSet<Guid>(), opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        if (scenario == "unverified-reception")
            plan = plan with { ReviewReasons = ["SERVICE_LOCATION_UNRESOLVED"] };
        if (scenario == "unverified-reception-with-origin")
        {
            plan = plan with { ReviewReasons = ["SERVICE_LOCATION_UNRESOLVED", "ONWARD_SCOPE_UNRESOLVED"] };
            scope = scope with { Commercial = scope.Commercial! with { Origin = true } };
        }
        var routing = new OpeningRoutingPlan(plan, scope.Commercial, [], Guid.Empty);
        db.AddRange(operation, transit, origin, panama);

        OperationsRoutingExecutionStage? previousStage = null;
        OperationsStageAssignment? legacyAssignment = null;
        Guid? adoptedId = null;
        Guid? futureId = null;
        if (legacyProgress)
        {
            var legacy = new OperationsCaseStage { CaseId = operation.Id, TeamId = origin.Id, DepartmentCode = "TRANSITO",
                Status = "IN_PROGRESS", StartedAtUtc = DateTimeOffset.UtcNow.AddDays(-1), TransitTrackingJson = "{}" };
            adoptedId = legacy.Id;
            operation.ApertureType = "AUTO";
            operation.SourceQuoteId = Guid.NewGuid();
            operation.SourceQuoteOptionId = Guid.NewGuid();
            operation.OpeningDataJson = JsonSerializer.Serialize(new { polCatalogId = pol.Id, poeCatalogId = poe.Id });
            db.AddRange(
                new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = operation.SourceQuoteId.Value,
                    QuoteOptionId = operation.SourceQuoteOptionId.Value, IsPrimary = true, Status = "ACCEPTED" },
                new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = operation.SourceQuoteId.Value,
                    AcceptedOptionId = operation.SourceQuoteOptionId.Value, EventId = Guid.NewGuid(), CommercialRevision = 1,
                    SnapshotJson = JsonSerializer.Serialize(new { incoterm = "INC-TEST-CATALOG", operationType = "IMPORT",
                        services = reception.Select(s => new { serviceCode = s.Code, serviceName = s.Name }) }) });
            leg.TransitStageId = legacy.Id;
            if (scenario == "legacy-future")
            {
                var future = new OperationsCaseStage { CaseId = operation.Id, TeamId = panama.Id, DepartmentCode = "PANAMA",
                    Status = "WAITING_ARRIVAL" };
                futureId = future.Id;
                leg.DestinationKind = "FINAL";
                leg.DestinationStageId = future.Id;
                db.AddRange(future, new OperationsInternalNote { CaseId = operation.Id, CaseStageId = future.Id, Body = "Nota futura" });
            }
            legacyAssignment = new OperationsStageAssignment { CaseStageId = legacy.Id, TeamId = origin.Id, UserId = user, AssignedPoints = 1 };
            db.AddRange(legacy, legacyAssignment, new OperationsInternalNote { CaseId = operation.Id, CaseStageId = legacy.Id, Body = "Evidencia" });
            if (!singleLegacySegment) db.Add(leg);
        }
        else if (scenario == "manual" || canonicalOrigin)
        {
            var team = canonicalOrigin ? origin : transit;
            var legacy = new OperationsCaseStage { CaseId = operation.Id, TeamId = team.Id, DepartmentCode = team.DepartmentCode, Status = "READY" };
            legacyAssignment = new OperationsStageAssignment { CaseStageId = legacy.Id, TeamId = team.Id, UserId = user, AssignedPoints = 1 };
            db.AddRange(legacy, legacyAssignment);
        }
        else if (scenario != "draft")
        {
            var planned = plan.Stages.Single();
            previousStage = new OperationsRoutingExecutionStage { CaseId = operation.Id, PlanStageId = planned.Id,
                Sequence = 1, Kind = planned.Kind, Status = scenario == "dynamic-progress" ? "IN_PROGRESS" : "READY", AssigneeId = user,
                TeamId = scenario is "wrong-operator" or "empty-checklist" ? transit.Id : origin.Id,
                DepartmentCode = scenario is "wrong-operator" or "dynamic-progress" or "empty-checklist" ? "TRANSITO" : "COORDINACION_ORIGEN",
                PlanJson = scenario is "dynamic-progress" or "empty-checklist" ? JsonSerializer.Serialize(planned) : "{}",
                ChecklistJson = scenario is "dynamic-progress" or "wrong-operator" ? JsonSerializer.Serialize(
                    OperationsRoutingExecutionPolicy.Checklist(planned, scope.Commercial!, [])) : "[]",
                TransitTrackingJson = scenario is "progress" or "dynamic-progress" ? "{}" : null };
            db.AddRange(previousStage, new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE",
                PlanJson = JsonSerializer.Serialize(plan), Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, Guid.Empty) });
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        async Task<OpeningRoutingPlan> Resolve(OperationsCase record, CancellationToken token, bool readOnly)
        {
            if (readOnly)
                Assert.AreEqual("on", await db.Database.SqlQueryRaw<string>(
                    """SELECT current_setting('transaction_read_only') AS "Value" """).SingleAsync(token));
            if (singleLegacySegment)
                return routing with { SnapshotId = await OperationsRoutingExecutionStore.CurrentSnapshotAsync(db, record, token) ?? Guid.Empty };
            return legacyProgress
                ? await OpeningRouting.ResolveAsync(db, record,
                    (_, _, _) => Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(locations),
                    token, historical: true, resolveIncoterms: (_, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(
                        new Dictionary<string, string> { ["INC-TEST-CATALOG"] = "CIF" }))
                : routing;
        }
        Task<OperationsRoutingReconciliation.Row?> Reconcile(bool apply, long? version = null) =>
            OperationsRoutingReconciliation.ReconcileAsync(db, operation.Id, null, apply,
                (record, token) => Resolve(record, token, !apply), new EligibleOperators(), ct, version, preserveResponsible: canonicalOrigin);

        var diagnosis = await Reconcile(false);
        Assert.IsFalse(diagnosis?.Changed ?? false);
        Assert.IsFalse(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id, ct));
        var casePayload = JsonSerializer.Serialize(new { caseId = operation.Id });
        Assert.IsFalse(await db.OutboxMessages.AnyAsync(m => EF.Functions.JsonContains(m.PayloadJson, casePayload), ct));
        db.ChangeTracker.Clear();
        Assert.IsNull(await Reconcile(true, operation.Version + 1));
        db.ChangeTracker.Clear();
        var row = await Reconcile(true, diagnosis?.Version);
        if (scenario == "draft")
        {
            Assert.IsNull(row);
            Assert.IsFalse(await db.RoutingExecutions.AnyAsync(r => r.CaseId == operation.Id, ct));
            return;
        }
        Assert.IsNotNull(row);
        Assert.AreEqual(finding, row.Finding);
        Assert.AreEqual(result, row.Result);
        if (scenario is "unverified-reception" or "unverified-reception-with-origin")
        {
            Assert.IsFalse(row.Changed);
            CollectionAssert.AreEqual(new[] { "CONTRACTED_RECEPTION_LOCATION_UNRESOLVED" }, row.Reasons);
            Assert.IsFalse(await db.CaseAuditEntries.AnyAsync(a => a.CaseId == operation.Id, ct));
            return;
        }
        if (scenario == "progress")
        {
            Assert.IsFalse(row.Changed);
            Assert.AreEqual(origin.Id, row.After.TeamId);
            return;
        }
        Assert.IsTrue(row.Changed);
        Assert.AreEqual(canonicalOrigin ? origin.Id : scenario == "legacy-future" ? panama.Id : transit.Id, row.After.TeamId);
        Assert.AreEqual(canonicalOrigin || scenario is "manual" or "empty-checklist" ? user : available, row.After.OperatorId);
        db.ChangeTracker.Clear();
        var second = await Reconcile(true);
        Assert.IsNotNull(second);
        Assert.IsFalse(second.Changed);
        Assert.AreEqual("CORRECTO", second.Result);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id &&
            a.ActionCode == OperationsRoutingReconciliation.AuditAction && a.ActorUserId == null, ct));
        var payload = JsonSerializer.Serialize(new { caseId = operation.Id, version = row.Version });
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(m => m.EventName == "operations.case.updated.v1" &&
            EF.Functions.JsonContains(m.PayloadJson, payload), ct));
        if (scenario == "empty-checklist")
        {
            var repaired = await db.RoutingExecutionStages.SingleAsync(stage => stage.Id == previousStage!.Id, ct);
            Assert.AreNotEqual("[]", repaired.ChecklistJson);
            Assert.AreEqual("READY", repaired.Status);
        }
        if (legacyAssignment is not null)
            Assert.IsNotNull((await db.StageAssignments.SingleAsync(a => a.Id == legacyAssignment.Id, ct)).ReleasedAtUtc);
        if (canonicalOrigin)
        {
            var stage = await db.RoutingExecutionStages.SingleAsync(s => s.Id == legacyAssignment!.CaseStageId, ct);
            Assert.AreEqual(canonicalPol, JsonSerializer.Deserialize<DynamicRoutingStage>(stage.PlanJson)!.LocationId);
            Assert.AreEqual(user, stage.AssigneeId);
        }
        if (adoptedId.HasValue)
        {
            Assert.AreEqual("IN_PROGRESS", (await db.RoutingExecutionStages.SingleAsync(s => s.Id == adoptedId, ct)).Status);
            if (!singleLegacySegment)
                Assert.AreEqual(adoptedId, (await db.ItineraryLegs.SingleAsync(l => l.Id == leg.Id, ct)).TransitStageId);
            else
                Assert.IsFalse(await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id, ct));
            Assert.IsTrue(await db.InternalNotes.AnyAsync(n => n.CaseStageId == adoptedId && n.Body == "Evidencia", ct));
        }
        if (futureId.HasValue)
        {
            Assert.AreEqual("READY", (await db.RoutingExecutionStages.SingleAsync(s => s.Id == futureId, ct)).Status);
            Assert.AreEqual(OperationsDynamicRoutingPlan.Transversal,
                (await db.RoutingExecutionStages.SingleAsync(s => s.Id == adoptedId, ct)).Kind);
            Assert.IsNull((await db.ItineraryLegs.SingleAsync(l => l.Id == leg.Id, ct)).ActualArrivalAtUtc);
            Assert.IsTrue(await db.InternalNotes.AnyAsync(n => n.CaseStageId == futureId && n.Body == "Nota futura", ct));
        }
        if (previousStage is not null)
            Assert.AreEqual(scenario switch { "wrong-operator" or "empty-checklist" => "READY", "dynamic-progress" => "IN_PROGRESS", _ => "SUPERSEDED" },
                (await db.RoutingExecutionStages.SingleAsync(s => s.Id == previousStage.Id, ct)).Status);
    }

    [TestMethod]
    [DataRow("MANUAL", "FCL", "FOB", "MARITIME", "CN", "CR", false)]
    [DataRow("MANUAL", "MULTIMODAL", "CPT", "MARITIME", "CN", "CR", false)]
    [DataRow("MANUAL", "LTL", "DAT", "ROAD", "HN", "NI", false)]
    [DataRow("AUTOMATIC", "LCL", "CIF", "MARITIME", "CN", "CR", false)]
    [DataRow("AUTOMATIC", "FCL", "CFR", "MARITIME", "CN", "CR", true)]
    [DataRow("MANUAL", "FTL", "CPT", "ROAD", "GT", "CR", false)]
    [DataRow("MANUAL", "LTL", "DAP", "ROAD", "HN", "NI", false)]
    [DataRow("AUTOMATIC", "AIR", "CIP", "AIR", "US", "CR", false)]
    public async Task PreparedRouteKeepsVerifiedInputAcrossOpeningTypes(string aperture, string shipment, string term,
        string transport, string from, string to, bool historical)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var pol = new RoutingScopePoint(Guid.NewGuid(), "POL", "POL", from);
        var poe = new RoutingScopePoint(Guid.NewGuid(), "POE", "POE", to);
        const string termId = "12345fca-1234-1234-1234-123456789004";
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), ModalityCode = shipment, ApertureType = aperture, Status = "APERTURA_VALIDADA",
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], OriginCountryCode = from, DestinationCountryCode = to,
            OpeningDataJson = JsonSerializer.Serialize(new { incoterm = termId, shipmentType = shipment,
                transportType = shipment == "MULTIMODAL" ? shipment : transport,
                operationDirection = transport == "ROAD" ? "REGIONAL" : "IMPORT",
                polCatalogId = pol.Id, poeCatalogId = poe.Id, services = Array.Empty<object>() })
        };
        var opening = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "APERTURAS", Status = "COMPLETED" };
        operation.Stages.Add(opening);
        db.Cases.Add(operation);
        var freight = !historical && term != "CIF";
        var service = new OperationsCaseServiceLine { CaseId = operation.Id, ServiceCode = "INT_TRANSPORT", ServiceName = "Flete", Source = "OPERATIONS_ADDED" };
        if (freight) db.CaseServiceLines.Add(service);
        if (aperture == "AUTOMATIC")
        {
            var quote = Guid.NewGuid(); var option = Guid.NewGuid();
            operation.SourceQuoteId = quote; operation.SourceQuoteOptionId = option;
            var accepted = new QuotedRoutingScope(1, term, null, "IMPORT", shipment, transport, pol, poe, null,
                null, null, null, null, freight ? ["INT_TRANSPORT"] : [], [], false, freight, freight, false, false, false, !freight, []);
            db.AddRange(new OperationsAcceptedQuoteSnapshot { CaseId = operation.Id, QuoteId = quote,
                AcceptedOptionId = option, CommercialRevision = 1, EventId = Guid.NewGuid(),
                SnapshotJson = historical ? """{"services":[]}""" : JsonSerializer.Serialize(new { commercialRoutingScope = accepted }, new JsonSerializerOptions(JsonSerializerDefaults.Web)) },
                new OperationsCaseQuoteLink { CaseId = operation.Id, QuoteId = quote, QuoteOptionId = option,
                    Status = "ACCEPTED", IsPrimary = true, SnapshotVersion = 1 });
        }
        var owners = new[] {
            ("COORDINACION_ORIGEN", OperationsOriginRouting.FclTeam),
            ("COORDINACION_ORIGEN", OperationsOriginRouting.LclAirTeam),
            ("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam),
            ("TRANSITO", "Tránsito"), ("COSTA_RICA", "Operaciones Costa Rica")
        };
        var actor = Guid.NewGuid();
        foreach (var (department, name) in owners)
            db.Teams.Add(new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = department, Name = name,
                Members = [new() { UserId = actor, IsAvailable = true, CapacityPoints = 10 }] });
        await db.SaveChangesAsync(ct);
        var terminal = transport == "AIR" ? "APT" : "CY";
        var locations = new Dictionary<Guid, OperationsItineraryPolicy.Location>
        { [pol.Id] = new(pol.Id, pol.Name, from, terminal), [poe.Id] = new(poe.Id, poe.Name, to, terminal) };
        Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> Locations(Guid[] ids,
            OperationsItineraryPolicy.RouteAnchor[] anchors, CancellationToken token) => Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(locations);
        Task<IReadOnlyDictionary<string, string>> Incoterms(CancellationToken token, string?[] documents) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { [termId] = term });
        var leg = new RoutingInputLeg(Guid.NewGuid(), pol.Id, poe.Id, transport, "NONE", null, shipment == "MULTIMODAL" ? "FCL" : shipment);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var proposal = await OpeningRouting.ResolveAsync(db, operation, Locations, ct, historical: true,
            resolveIncoterms: Incoterms, proposed: new([leg], null));
        Assert.IsFalse(proposal.Plan.RequiresReview, string.Join(",", proposal.Plan.ReviewReasons));
        Assert.AreEqual(term, proposal.Commercial?.Incoterm);
        Assert.IsNull(await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, proposal, actor, ct));
        var approval = await OpeningRouting.ResolveAsync(db, operation, Locations, ct, historical: true, resolveIncoterms: Incoterms);
        Assert.AreEqual(leg.Id, approval.Plan.Segments.Single().Id);
        Assert.IsNull(await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, approval, actor, ct, new EligibleOperators()));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        var active = await db.RoutingExecutionStages.SingleAsync(s => s.CaseId == operation.Id && s.Status == "READY", ct);
        Assert.AreEqual(actor, active.AssigneeId);
        Assert.IsNotNull(active.TeamId);
        Assert.IsNotEmpty(JsonSerializer.Deserialize<RoutingExecutionCheck[]>(active.ChecklistJson)!);
    }

    [TestMethod]
    [DataRow(false, false, "NO_AVAILABLE_MEMBER")]
    [DataRow(true, false, "NO_AUTHORIZED_MEMBER")]
    [DataRow(true, true, "AUTH_UNAVAILABLE")]
    public async Task MissingOperatorKeepsTeamAndRecordsActualCause(bool available, bool authFailure, string expected)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), Idtra = "QA" + Guid.NewGuid().ToString("N")[..24],
            ModalityCode = "LCL", Status = "OPEN" };
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito",
            Members = [new() { UserId = Guid.NewGuid(), IsAvailable = available, CapacityPoints = 10 }] };
        var stage = new OperationsRoutingExecutionStage { CaseId = operation.Id, TeamId = team.Id, Status = "READY",
            DepartmentCode = "TRANSITO", Kind = "TRANSIT", Sequence = 1, PlanStageId = Guid.NewGuid() };
        db.AddRange(operation, team, stage);
        await db.SaveChangesAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var eligibility = new UnavailableOperators(authFailure);
        Assert.IsNull(await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, stage, eligibility, ct));
        await db.SaveChangesAsync(ct);
        Assert.IsNull(await OperationsRoutingExecutionStore.AssignOperatorAsync(db, operation, stage, eligibility, ct));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Assert.AreEqual(team.Id, stage.TeamId);
        Assert.AreEqual(expected, await OperationsRoutingExecutionStore.PendingOperatorReasonAsync(db, operation.Id, stage.Id, ct));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == stage.Id, ct));
    }

    private sealed class UnavailableOperators(bool authFailure) : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => authFailure
            ? Task.FromException<bool>(new HttpRequestException("Auth unavailable")) : Task.FromResult(false);
    }

    [TestMethod]
    public async Task UnchangedPreparedRouteActivatesAndSupersedesUntouchedLegacyStagesInOneTransaction()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var operation = new OperationsCase
        {
            CompanyId = Guid.NewGuid(), ModalityCode = "FCL", Status = "APERTURA_VALIDADA",
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24]
        };
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito",
            Members = [new() { UserId = actor, CapacityPoints = 10, IsAvailable = true }] };
        var legacy = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "PENDING" };
        operation.Stages.Add(legacy);
        db.AddRange(operation, team);
        await db.SaveChangesAsync(ct);
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Shanghai", "CNSHA", "CN");
        var poe = new RoutingScopePoint(Guid.NewGuid(), "Caldera", "CRCAL", "CR");
        var stage = new DynamicRoutingStage(Guid.NewGuid(), 1, "TRANSIT", poe.Id, poe.Name, "CR", null, "MARITIME",
            "FCL", "TRANSITO", team.Id, team.Name, "PENDING", null, null, null, null, null, false, null);
        var commercial = new QuotedRoutingScope(1, "CIF", null, "IMPORT", "FCL", "MARITIME", pol, poe, null,
            null, null, null, null, [], [], false, false, true, true, false, false, false, []);
        var routing = new OpeningRoutingPlan(new(operation.Id, operation.Version, [stage], [team.Id], []), commercial, [], Guid.Empty);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        Assert.IsNull(await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, actor, ct));
        var prepared = await db.RoutingExecutionStages.SingleAsync(s => s.CaseId == operation.Id, ct);
        Assert.IsNull(await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation, routing, actor, ct, new EligibleOperators()));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        Assert.AreEqual("SKIPPED", (await db.CaseStages.SingleAsync(s => s.Id == legacy.Id, ct)).Status);
        var facet = await OperationsCaseListFilters.Project(db.Cases.Where(c => c.Id == operation.Id), db).SingleAsync(ct);
        Assert.AreEqual(prepared.Id, facet.StageId);
        Assert.AreEqual(actor, facet.OperatorId);
        Assert.IsFalse(await OperationsCaseListFilters.UnassignedStages(db).AnyAsync(s => s.CaseId == operation.Id, ct));
    }

    [TestMethod]
    public async Task CifOpeningPersistsTransitPanamaAndCostaRicaWithoutOrigin()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(
            new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options, new ConfigurationBuilder().Build());
        await db.Database.MigrateAsync();
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), ModalityCode = "FCL" };
        var weightedOperator = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito",
            Members = [new OperationsTeamMember { UserId = actor, CapacityPoints = 2 },
                new OperationsTeamMember { UserId = weightedOperator, CapacityPoints = 20 }] };
        var panama = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "PANAMA", Name = "Operaciones Panamá" };
        var costaRica = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COSTA_RICA", Name = "Operaciones Costa Rica" };
        db.Teams.AddRange(team, panama, costaRica);
        await db.SaveChangesAsync();
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Shanghai", "CNSHA", "CN");
        var poe = new RoutingScopePoint(Guid.NewGuid(), "Balboa", "PABLB", "PA");
        var pod = new RoutingScopePoint(Guid.NewGuid(), "San José", "CRSJO", "CR");
        operation.OpeningDataJson = JsonSerializer.Serialize(new { incoterm = "CIF", operationDirection = "IMPORT",
            polCatalogId = pol.Id, poeCatalogId = poe.Id, podCatalogId = pod.Id });
        var scope = OperationsCommercialRoutingScope.FromOpening(operation, []);
        var points = new[] { pol, poe, pod }.ToDictionary(p => p.Id,
            p => new OperationsItineraryPolicy.Location(p.Id, p.Name, p.Country!, p == pod ? "SD" : "CY"));
        var plan = OperationsDynamicRoutingPlan.Build(operation, scope, [], points, [team, panama, costaRica], [], new HashSet<Guid>(), opening: true);
        Assert.IsFalse(plan.RequiresReview, string.Join(",", plan.ReviewReasons));
        var created = await new OperationsCaseStore(db, new EligibleOperators()).CreateManualAsync(new CreateManualCaseCommand(
            operation.CompanyId, Guid.NewGuid(), actor, "FCL", 1, 1m, actor, "CN", "CR", operation.OpeningDataJson,
            Routing: new(plan, scope.Commercial, [], Guid.Empty)), CancellationToken.None);
        db.ChangeTracker.Clear();
        Assert.AreEqual(operation.Id, created.Id);
        var stages = await db.RoutingExecutionStages.Where(s => s.CaseId == created.Id).OrderBy(s => s.Sequence).ToArrayAsync();
        CollectionAssert.AreEqual(new[] { OperationsDynamicRoutingPlan.Transversal, "HUB", "DESTINATION" },
            stages.Select(s => s.Kind).ToArray());
        CollectionAssert.AreEqual(new[] { team.Id, panama.Id, costaRica.Id }, stages.Select(s => s.TeamId).ToArray());
        Assert.IsTrue(stages.All(s => s.Status == "PENDING" && s.AssigneeId is null));
        Assert.IsTrue(await db.CaseStages.AnyAsync(s => s.Id == created.InitialStageId && s.Status == "PENDING"));
        await using var tx = await db.Database.BeginTransactionAsync();
        var manual = await db.Cases.SingleAsync(c => c.Id == created.Id);
        Assert.IsNull(await OperationsRoutingExecutionStore.ActivateAsync(db, manual, actor, CancellationToken.None, new EligibleOperators()));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        var persisted = stages[0];
        Assert.AreEqual("READY", persisted.Status);
        Assert.AreEqual("READY", stages[1].Status);
        Assert.AreEqual("PENDING", stages[2].Status);
        Assert.IsNull(JsonSerializer.Deserialize<DynamicRoutingStage>(persisted.PlanJson)!.ActualStart);
        Assert.AreEqual(weightedOperator, persisted.AssigneeId);
        Assert.IsTrue(JsonSerializer.Deserialize<RoutingExecutionCheck[]>(persisted.ChecklistJson)!
            .Any(c => c.Code == "TRANSIT_TRACKING"));
        Assert.IsFalse(await db.CaseStages.AnyAsync(s => s.CaseId == created.Id && s.DepartmentCode == "COORDINACION_ORIGEN"));
        Assert.IsFalse(await db.AcceptedQuoteSnapshots.AnyAsync(s => s.CaseId == created.Id));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ActivatedRepeatedHubsTransferAtomicallyWithRealOwnerAndChecklist(bool authUnavailable)
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["Operations:CommercialReconciliation:BlockOperationalTransfer"]="false"}).Build());
        await db.Database.MigrateAsync();
        var actor=Guid.NewGuid(); var company=Guid.NewGuid(); var quote=Guid.NewGuid(); var option=Guid.NewGuid();
        var team=new OperationsTeam {CompanyId=company,DepartmentCode="PANAMA",Name="QA HUB "+Guid.NewGuid(),
            Members=[new OperationsTeamMember {UserId=actor}]};
        var operation=new OperationsCase {CompanyId=company,AccountId=Guid.NewGuid(),ExecutiveUserId=actor,
            CreatedBy=actor,Idtra="QA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",
            ModalityCode="FTL",OriginCountryCode="PA",DestinationCountryCode="CR",Status="APERTURA_VALIDADA",
            SourceQuoteId=quote,SourceQuoteOptionId=option,IsUrgent=true};
        var snapshot=new OperationsAcceptedQuoteSnapshot {CaseId=operation.Id,QuoteId=quote,AcceptedOptionId=option,
            CommercialRevision=1,EventId=Guid.NewGuid()};
        var route=new OperationsRoutingExecution {CaseId=operation.Id,SnapshotId=snapshot.Id,
            Fingerprint=OperationsRoutingExecutionPolicy.Fingerprint(operation,snapshot.Id),
            PlanJson=JsonSerializer.Serialize(new DynamicRoutingPlan(operation.Id,operation.Version,[],[team.Id],[]))};
        var checks=JsonSerializer.Serialize(new RoutingExecutionCheck[]{new("CHECK","Verify",true,false,false),
            new(OperationsRoutingExecutionPolicy.Handoff,"Advance",false,true,false)});
        var first=new OperationsRoutingExecutionStage {CaseId=operation.Id,PlanStageId=Guid.NewGuid(),Sequence=1,
            DepartmentCode="PANAMA",Kind="HUB",TeamId=team.Id,ChecklistJson=checks};
        var second=new OperationsRoutingExecutionStage {CaseId=operation.Id,PlanStageId=Guid.NewGuid(),Sequence=2,
            DepartmentCode="PANAMA",Kind="HUB",TeamId=team.Id,ChecklistJson=checks};
        var financeTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "FINANZAS", Name = "Finanzas",
            Members = [new() { UserId = actor, CapacityPoints = 5 }] };
        var documentation = new OperationsCaseStage { CaseId = operation.Id, Status = "COMPLETED", DepartmentCode = "DOCUMENTACION" };
        db.AddRange(team,operation,snapshot,route,first,second,financeTeam,documentation,new OperationsCaseQuoteLink{
            CaseId=operation.Id,QuoteId=quote,QuoteOptionId=option,QuoteNumber="QA",IsPrimary=true,Status="ACCEPTED",
            SnapshotVersion=1,LinkedBy=actor});
        await db.SaveChangesAsync();
        await using(var tx=await db.Database.BeginTransactionAsync())
        {
            Assert.IsNull(await OperationsRoutingExecutionStore.ActivateAsync(db,operation,actor,CancellationToken.None,new EligibleOperators()));
            await db.SaveChangesAsync(); await tx.CommitAsync();
        }
        Assert.AreEqual("READY",first.Status); Assert.AreEqual("PENDING",second.Status);
        Assert.AreEqual(actor,first.AssigneeId);
        var firstWorkspace = await db.StageInstances.SingleAsync(s => s.Id == first.Id);
        var secondWorkspace = await db.StageInstances.SingleAsync(s => s.Id == second.Id);
        Assert.AreSame(first, firstWorkspace);
        Assert.AreSame(second, secondWorkspace);
        firstWorkspace.DestinationCommonJson = """{"routing":{"fields":{"LOCAL_COORDINATION_NOTE":"Primer HUB"}}}""";
        firstWorkspace.Version++;
        await db.SaveChangesAsync();
        await db.Entry(secondWorkspace).ReloadAsync();
        Assert.IsNull(secondWorkspace.DestinationCommonJson);
        Assert.AreEqual(1L, secondWorkspace.Version);
        ClaimsPrincipal User(Guid companyId) => new(new ClaimsIdentity(new[]{
            new Claim(ClaimTypes.NameIdentifier,actor.ToString()),new Claim("company_id",companyId.ToString()),
            new Claim("scope","operations.case.read operations.destination.read operations.destination.update operations.destination.pa operations.workflow.transfer dhole.operations.collaboration.complete-task")
        },"integration-test"));
        IOperationsAssignmentEligibility financeEligibility = authUnavailable ? new UnavailableOperators(true) : new EligibleOperators();
        using var provider = new ServiceCollection().AddSingleton<IOperationsAssignmentEligibility, EligibleOperators>()
            .AddSingleton(new AssignStageHandler(new OperationsCaseStore(db, financeEligibility))).BuildServiceProvider();
        var access=new OperationsCaseAccess(db);var http=new DefaultHttpContext {User=User(company), RequestServices=provider};
        Assert.IsTrue(await access.CanReadAsync(operation.Id,http.User,CancellationToken.None));
        Assert.IsFalse(await access.CanReadAsync(operation.Id,User(Guid.NewGuid()),CancellationToken.None));
        Assert.IsTrue(await access.CanReadStageInstanceAsync(operation.Id, first.Id, http.User, CancellationToken.None));
        Assert.IsFalse(await access.CanReadStageInstanceAsync(operation.Id, second.Id, http.User, CancellationToken.None));
        Assert.IsTrue(await access.CanAccessRoutingStageAsync(second, http.User, false, CancellationToken.None, navigationOnly: true));
        Assert.IsFalse(await access.CanReadStageInstanceAsync(operation.Id, first.Id, User(Guid.NewGuid()), CancellationToken.None));
        var requestId=Guid.NewGuid();
        OperationsRoutingExecutionEndpoints.StageCommand Advance()=>new(operation.Version,first.Version,requestId,"ADVANCE");
        var blocked=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,Advance(),http,db,access,CancellationToken.None);
        Assert.AreEqual(409,((IStatusCodeHttpResult)blocked).StatusCode);
        var check=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,
            new(operation.Version,first.Version,Guid.NewGuid(),"CHECK","CHECK","Confirmed"),http,db,access,CancellationToken.None);
        Assert.AreEqual(200,((IStatusCodeHttpResult)check).StatusCode);
        var competingCommand = Advance() with { RequestId = Guid.NewGuid() };
        await using var concurrentDb = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        var responses = await Task.WhenAll(
            OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, first.Id, Advance(), http, db, access, CancellationToken.None),
            OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, first.Id, competingCommand, http, concurrentDb,
                new OperationsCaseAccess(concurrentDb), CancellationToken.None));
        CollectionAssert.AreEquivalent(new[] { 200, 409 }, responses.Cast<IStatusCodeHttpResult>()
            .Select(x => x.StatusCode!.Value).ToArray());
        await db.Entry(first).ReloadAsync();
        await db.Entry(second).ReloadAsync();
        await db.Entry(operation).ReloadAsync();
        Assert.IsTrue(operation.IsUrgent);
        await db.Entry(route).ReloadAsync();
        Assert.AreEqual("COMPLETED",first.Status); Assert.AreEqual("READY",second.Status); Assert.AreEqual(actor,second.AssigneeId);
        var replay=await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id,first.Id,Advance() with { RequestId = first.TransferRequestId!.Value },http,db,access,CancellationToken.None);
        Assert.AreEqual(200,((IStatusCodeHttpResult)replay).StatusCode);
        Assert.IsFalse(await access.CanEditAssignedStageAsync(first.Id, http.User, CancellationToken.None));
        Assert.IsTrue(await access.CanEditAssignedStageAsync(second.Id, http.User, CancellationToken.None));
        Assert.IsNull((await db.StageInstances.AsNoTracking().SingleAsync(s => s.Id == second.Id)).DestinationCommonJson);
        var facet = await OperationsCaseListFilters.Project(db.Cases.Where(c => c.Id == operation.Id), db).SingleAsync();
        Assert.AreEqual(second.Id, facet.StageId);
        Assert.AreEqual(actor, facet.OperatorId);
        Assert.IsFalse(await db.CaseStages.AnyAsync(s=>s.CaseId==operation.Id && s.DepartmentCode=="PANAMA"));
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id && a.ActionCode == "operations.routing.stage.advance"));

        var task = new OperationsCaseTask { CaseId = operation.Id, CaseStageId = second.Id, OwnerTeamId = team.Id,
            IsBlocking = true, Status = "PENDING", Title = "Revisar recepción" };
        db.Add(task);
        await db.SaveChangesAsync();
        static void AssertStatus(IResult result, int status) =>
            Assert.AreEqual(status, ((IStatusCodeHttpResult)result).StatusCode);
        var command = new OperationsRoutingExecutionEndpoints.StageCommand(operation.Version, second.Version, Guid.NewGuid(), "CHECK", "CHECK", "Recepción confirmada");
        AssertStatus(await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, second.Id, command, http, db, access, CancellationToken.None), 200);
        Assert.AreEqual("IN_PROGRESS", second.Status);
        var finish = command with { Action = "ADVANCE", ExpectedCaseVersion = operation.Version, ExpectedStageVersion = second.Version };
        AssertStatus(await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, second.Id, finish, http, db, access, CancellationToken.None), 409);
        Assert.IsFalse(await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "FINANZAS"));
        task.Status = "COMPLETED";
        await db.SaveChangesAsync();
        AssertStatus(await OperationsRoutingExecutionEndpoints.CommandAsync(operation.Id, second.Id, finish, http, db, access, CancellationToken.None), 200);
        var finance = await db.CaseStages.AsNoTracking().SingleAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "FINANZAS");
        Assert.AreEqual("READY", finance.Status);
        Assert.AreEqual(financeTeam.Id, finance.TeamId);
        Assert.AreEqual("COMPLETED", route.State);
        Assert.AreEqual(authUnavailable ? 0 : 1, await db.StageAssignments.CountAsync(a => a.CaseStageId == finance.Id && a.ReleasedAtUtc == null));
        if (authUnavailable)
        {
            var pending = await db.CaseAuditEntries.AsNoTracking()
                .Where(a => a.CaseStageId == finance.Id && a.ActionCode == "operations.workflow.assignment.pending")
                .Select(a => a.AfterJson).SingleAsync();
            using var receipt = JsonDocument.Parse(pending!);
            Assert.AreEqual("AUTH_UNAVAILABLE", receipt.RootElement.GetProperty("reason").GetString());
            await new OperationsCaseStore(db, new EligibleOperators()).AssignStageAsync(new(operation.Id, finance.Id, actor), CancellationToken.None);
            Assert.AreEqual(1, await db.StageAssignments.CountAsync(a => a.CaseStageId == finance.Id && a.ReleasedAtUtc == null));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RecoveryReleasesOnlyWrongAutomaticOwnershipWithoutOperationalProgress(bool started)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(
            new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var actor = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            CreatedBy = actor, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "OPEN" };
        var origin = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "COORDINACION_ORIGEN", Name = OperationsOriginRouting.FclTeam };
        var transit = new OperationsTeam { CompanyId = operation.CompanyId, DepartmentCode = "TRANSITO", Name = "Tránsito" };
        var legacy = new OperationsCaseStage { CaseId = operation.Id, TeamId = origin.Id, Status = "READY",
            DepartmentCode = origin.DepartmentCode, StartedAtUtc = started ? DateTimeOffset.UtcNow : null };
        var assignment = new OperationsStageAssignment { CaseStageId = legacy.Id, TeamId = origin.Id, UserId = actor,
            AssignedBy = actor, AssignedPoints = 1 };
        var receipt = new OperationsCaseAuditEntry { CaseId = operation.Id, CaseStageId = legacy.Id,
            EventId = Guid.NewGuid(), ActorUserId = actor, ActionCode = "operations.stage.assigned",
            AfterJson = JsonSerializer.Serialize(new { assignment.TeamId, assignment.UserId, assignmentSource = "OperationsPool" }) };
        db.AddRange(operation, origin, transit, legacy, assignment, receipt);
        await db.SaveChangesAsync();
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Shanghai", "", "CN");
        var poe = new RoutingScopePoint(Guid.NewGuid(), "Caldera", "", "CR");
        var scope = new QuotedRoutingScope(1, "CIF", null, "IMPORT", "FCL", "MARITIME", pol, poe, null,
            null, null, null, null, [], [], false, false, false, false, false, false, true, []);
        var points = new[] { pol, poe }.ToDictionary(p => p.Id,
            p => new OperationsItineraryPolicy.Location(p.Id, p.Name, p.Country!, "CY"));
        var plan = OperationsDynamicRoutingPlan.Build(operation, OperationsCommercialRoutingScope.Resolve(scope),
            [], points, [origin, transit], [], new HashSet<Guid>(), opening: true);
        await using var tx = await db.Database.BeginTransactionAsync();
        var error = await OperationsRoutingExecutionStore.StartOpeningAsync(db, operation,
            new(plan, scope, [], Guid.Empty), actor, CancellationToken.None, new EligibleOperators());
        if (started)
        {
            Assert.AreEqual("ROUTING_LEGACY_PROGRESS_REVIEW_REQUIRED", error);
            Assert.AreEqual("READY", legacy.Status);
            Assert.IsNull(assignment.ReleasedAtUtc);
        }
        else
        {
            Assert.IsNull(error);
            await db.SaveChangesAsync();
            Assert.AreEqual("SKIPPED", legacy.Status);
            Assert.IsNotNull(assignment.ReleasedAtUtc);
            var ready = await db.RoutingExecutionStages.SingleAsync(s => s.CaseId == operation.Id && s.Status == "READY");
            Assert.AreEqual(transit.Id, ready.TeamId);
            Assert.IsNull(ready.AssigneeId);
            Assert.IsTrue(await db.CaseAuditEntries.AnyAsync(a => a.Id == receipt.Id));
        }
        await tx.CommitAsync();
    }

    [TestMethod]
    [DataRow("DRAFT")]
    [DataRow("ACTIVE")]
    public async Task LegacyOperationalStageAndAssignmentArePreservedWhenDynamicPreparationIsRejected(string status)
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if(string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db=new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options,
            new ConfigurationBuilder().Build());
        await db.Database.MigrateAsync();
        var actor=Guid.NewGuid(); var company=Guid.NewGuid(); var quote=Guid.NewGuid(); var option=Guid.NewGuid();
        var team=new OperationsTeam {CompanyId=company,DepartmentCode="PANAMA",Name="QA legacy "+Guid.NewGuid(),
            Members=[new OperationsTeamMember {UserId=actor}]};
        var operation=new OperationsCase {CompanyId=company,AccountId=Guid.NewGuid(),ExecutiveUserId=actor,
            CreatedBy=actor,Idtra="QA"+Guid.NewGuid().ToString("N")[..24],SeriesCode="IDTRA",
            ModalityCode="FTL",OriginCountryCode="PA",DestinationCountryCode="CR",Status=status,
            SourceQuoteId=quote,SourceQuoteOptionId=option};
        var legacy=new OperationsCaseStage {CaseId=operation.Id,DepartmentCode="PANAMA",Status="READY",TeamId=team.Id};
        var assignment=new OperationsStageAssignment {CaseStageId=legacy.Id,TeamId=team.Id,UserId=actor,AssignedBy=actor,AssignedPoints=1m};
        var snapshot=new OperationsAcceptedQuoteSnapshot {CaseId=operation.Id,QuoteId=quote,AcceptedOptionId=option,
            CommercialRevision=1,EventId=Guid.NewGuid()};
        db.AddRange(team,operation,legacy,assignment,snapshot,new OperationsCaseQuoteLink{
            CaseId=operation.Id,QuoteId=quote,QuoteOptionId=option,QuoteNumber="QA",IsPrimary=true,Status="ACCEPTED",
            SnapshotVersion=1,LinkedBy=actor});
        await db.SaveChangesAsync();
        var point=new RoutingScopePoint(Guid.NewGuid(),"QA terminal","QA","PA");
        var scope=new QuotedRoutingScope(1,"CPT",null,"EXPORT","FTL","ROAD",point,point,point,null,null,null,null,[],[],
            false,true,true,true,false,false,false,[]);
        var stage=new DynamicRoutingStage(Guid.NewGuid(),1,"HUB",point.Id,point.Name,"PA",Guid.NewGuid(),"ROAD","FTL",
            "PANAMA",team.Id,team.Name,"PLANNED",null,null,null,null,null,false,null);
        var plan=new DynamicRoutingPlan(operation.Id,operation.Version,[stage],[team.Id],[]);
        var result=await OperationsRoutingExecutionEndpoints.PrepareAsync(db,operation,plan,snapshot.Id,scope,actor,new EligibleOperators(),CancellationToken.None);
        Assert.AreEqual(409,((IStatusCodeHttpResult)result).StatusCode);
        using var rejection=JsonDocument.Parse(JsonSerializer.Serialize(((IValueHttpResult)result).Value));
        Assert.AreEqual("ROUTING_LEGACY_EXECUTION_EXISTS",rejection.RootElement.GetProperty("code").GetString());
        db.ChangeTracker.Clear();
        Assert.IsFalse(await db.RoutingExecutions.AnyAsync(r=>r.CaseId==operation.Id));
        Assert.IsFalse(await db.RoutingExecutionStages.AnyAsync(s=>s.CaseId==operation.Id));
        var persisted=await db.CaseStages.SingleAsync(s=>s.Id==legacy.Id);
        Assert.AreEqual("READY",persisted.Status);
        Assert.AreEqual(team.Id,persisted.TeamId);
        Assert.AreEqual(legacy.Version,persisted.Version);
        var owner=await db.StageAssignments.SingleAsync(a=>a.Id==assignment.Id);
        Assert.AreEqual(actor,owner.UserId);
        Assert.IsNull(owner.ReleasedAtUtc);
    }
}
