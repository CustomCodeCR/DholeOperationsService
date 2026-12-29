using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Dhole.Operations.Domain.Services.OperationsCargoDetail;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCargoDetailHttpPostgresTests
{
    private const string Cabys = "1234567890123";
    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public async Task RealCargoApiValidatesCatalogsVersionsAuditAndSnapshotHistory(string mode)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var actor = Guid.NewGuid(); var package = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var seed = new OperationsDbContext(options);
        await seed.Database.MigrateAsync();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(seed)).HandleAsync(
            new CreateManualCaseCommand(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), mode, 1, 2m, actor, "CN", "CR"), CancellationToken.None);
        var operation = await seed.Cases.SingleAsync(c => c.Id == created.Id);
        var opening = OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        opening["packageCount"] = 9;
        opening["estimatedWeightKg"] = 123;
        if (IsFull(mode)) opening["equipment"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"equipmentType":"40HC","quantity":2}]""");
        if (IsFull(mode)) opening["equipmentUnits"] = System.Text.Json.Nodes.JsonNode.Parse("""[{"containerNumber":"ABCD1","sealNumber":"M1"},{"containerNumber":"ABCD2","sealNumber":"M2"}]""");
        operation.OpeningDataJson = opening.ToJsonString();
        await seed.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["OperationsDocuments:Enabled"] = "true";
        builder.Configuration["Config:ApiBaseUrl"] = "http://config.test";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("config-operations-opening").ConfigurePrimaryHttpMessageHandler(() => new CatalogStub(package, false));
        builder.Services.AddHttpClient("pricing-hbl-freight", client => client.BaseAddress = new Uri("http://pricing.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => new CatalogStub(package, true));
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization();
        app.MapOperationsCargoDetailEndpoints();
        OperationsCargoDocumentEndpoints.Map(app.MapGroup("/api/operations").RequireAuthorization());
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
        var path = $"/api/operations/cases/{created.Id}/cargo-detail/";
        var docPath = $"/api/operations/cases/{created.Id}/documents/v2/cargo-snapshots";
        async Task<JsonElement> Get(string target)
        {
            using var response = await client.GetAsync(target);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var initial = await Get(path);
        foreach (var readonlyStage in new[] { "RESUMEN", "TRANSITO", "DESTINO", "PANAMA", "COSTA_RICA", "REGIONAL" })
        {
            var projection = await Get(path + "?stage=" + readonlyStage);
            Assert.IsFalse(projection.GetProperty("canEdit").GetBoolean());
            using var rejected = await client.PutAsJsonAsync(path,
                new { expectedVersion = initial.GetProperty("version").GetInt64(), lines = Array.Empty<Line>(), stage = readonlyStage });
            Assert.AreEqual(HttpStatusCode.Forbidden, rejected.StatusCode);
        }

        Assert.AreEqual("LEGACY", initial.GetProperty("totalsSource").GetString());
        Assert.AreEqual(9, initial.GetProperty("legacyTotals").GetProperty("packageCount").GetInt32());
        var hit = await Get("/api/operations/cargo/cabys?q=caja");
        Assert.AreEqual(Cabys, hit.GetProperty("cabys")[0].GetProperty("codigo").GetString());
        var equipment = initial.GetProperty("equipment").EnumerateArray().Select(e => e.GetProperty("equipment").GetProperty("id").GetGuid()).ToArray();
        var full = IsFull(mode);
        Line[] rows = Enumerable.Range(0, 2).Select(i => new Line(Guid.NewGuid(), full ? equipment[i] : null, Cabys, "NO CONFIAR",
            "Descripción comercial " + i, package, "WRONG", "NO CONFIAR", 2, new(100, "LB"), new(80, "LB"),
            full ? new(1, "CFT") : null, full ? null : new(100, 100, 100, "CM"), full ? null : i == 0)).ToArray();
        rows[0] = rows[0] with { CommercialDescription = "ENTREPISO", Gross = new(2368,"KG",true),
            Net = null, Volume = new(10.35m,"CBM",true), Size = null };
        long version = initial.GetProperty("version").GetInt64();
        async Task<HttpResponseMessage> Put(long expected, Line[] value, bool confirm = false) =>
            await client.PutAsJsonAsync(path, new { expectedVersion = expected, lines = value, confirm });
        using var saved = await Put(version, rows, true);
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        var data = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual("DETAIL", data.GetProperty("totalsSource").GetString());
        var total = data.GetProperty("totals");
        Assert.AreEqual(4L, total.GetProperty("packages").GetInt64());
        Assert.AreEqual(2458.718474m, total.GetProperty("grossKg").GetDecimal());
        Assert.AreEqual(JsonValueKind.Null, total.GetProperty("netKg").ValueKind);
        Assert.AreEqual(10.35m + (full ? 2 * .028316846592m : 2m), total.GetProperty("volumeCbm").GetDecimal());
        var persisted = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id);
        var savedLine = Read(persisted.CargoDetailJson)!.Lines[0];
        Assert.IsNull(savedLine.Size);
        Assert.AreEqual(10.35m, savedLine.Volume!.Value);
        Assert.AreEqual(2368m, savedLine.Gross!.Value);
        Assert.AreEqual(2, savedLine.Quantity);
        Assert.IsNotNull(Read(persisted.CargoDetailJson)!.ConfirmedAtUtc);
        if (mode == "AIR")
            Assert.AreEqual(Math.Max(total.GetProperty("volumetricKg").GetDecimal(), total.GetProperty("grossKg").GetDecimal()), total.GetProperty("chargeableKg").GetDecimal());
        Assert.AreEqual("Caja", data.GetProperty("lines")[0].GetProperty("line").GetProperty("packageName").GetString());
        Assert.AreEqual("Descripción oficial", data.GetProperty("lines")[0].GetProperty("line").GetProperty("cabysDescription").GetString());
        Assert.AreEqual(rows[0].CommercialDescription, data.GetProperty("lines")[0].GetProperty("line").GetProperty("commercialDescription").GetString());
        var prep = await Get(docPath + "?kind=PACKING_LIST");
        var fingerprint = prep.GetProperty("fingerprint").GetString();
        var requestId = Guid.NewGuid();
        using var captured = await client.PostAsJsonAsync(docPath, new { kind = "PACKING_LIST", expectedFingerprint = fingerprint, expectedVersion = 0, requestId });
        Assert.AreEqual(HttpStatusCode.OK, captured.StatusCode, await captured.Content.ReadAsStringAsync());
        var snapshotId = (await captured.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("snapshotId").GetGuid();
        version = data.GetProperty("version").GetInt64();
        var changed = rows[0] with { CommercialDescription = "Cargo corregido", EquipmentId = full ? equipment[1] : null };
        var writes = await Task.WhenAll(Put(version, [changed]), Put(version, [changed with { CommercialDescription = "Otro editor" }]));
        try { CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, writes.Select(r => r.StatusCode).ToArray()); }
        finally { foreach (var response in writes) response.Dispose(); }
        var after = await Get(path);
        Assert.AreEqual(2L, after.GetProperty("totals").GetProperty("packages").GetInt64());
        Assert.AreEqual(rows[0].Id, after.GetProperty("lines")[0].GetProperty("line").GetProperty("id").GetGuid());
        Assert.AreEqual(JsonValueKind.Null, after.GetProperty("confirmedAtUtc").ValueKind);
        var history = await Get(docPath + "?kind=PACKING_LIST");
        Assert.IsTrue(history.GetProperty("history")[0].GetProperty("potentiallyOutdated").GetBoolean());
        var original = await Get(docPath + "?snapshotId=" + snapshotId);
        Assert.AreEqual(4L, original.GetProperty("cargo").GetProperty("totals").GetProperty("packages").GetInt64());
        Assert.AreEqual(2, await seed.CaseAuditEntries.CountAsync(a => a.CaseId == created.Id && a.ActionCode == "operations.cargo.detail.updated"));
        var cargoEvents = await seed.OutboxMessages.Where(m => m.EventName == "operations.case.cargo.changed.v1").Select(m => m.PayloadJson).ToArrayAsync();
        Assert.IsTrue(cargoEvents.Any(payload => {
            using var evt = JsonDocument.Parse(payload);
            return evt.RootElement.TryGetProperty("caseId", out var eventCase) && eventCase.GetGuid() == created.Id;
        }));
        // Confirm the actual reported measurements, including optional partial dimensions,
        // through the real API and read back the JSONB from PostgreSQL.
        var exact = rows[0] with { Stackable = full ? null : true, Size = new(1, null, null, null) };
        Line[] exactRows = full ? [exact, rows[1]] : [exact];
        using var partial = await Put(after.GetProperty("version").GetInt64(), exactRows, true);
        Assert.AreEqual(HttpStatusCode.OK, partial.StatusCode, await partial.Content.ReadAsStringAsync());
        var partialData = await partial.Content.ReadFromJsonAsync<JsonElement>();
        var partialPersisted = Read((await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id)).CargoDetailJson)!;
        Assert.AreEqual(1m, partialPersisted.Lines[0].Size!.Length);
        Assert.IsNull(partialPersisted.Lines[0].Size!.Width);
        Assert.IsNull(partialPersisted.Lines[0].Size!.Unit);
        Assert.AreEqual(10.35m, partialData.GetProperty("lines")[0].GetProperty("volumeCbm").GetDecimal());
        Assert.IsNotNull(partialPersisted.ConfirmedAtUtc);
        if (!full)
        {
            Assert.AreEqual(2L, partialData.GetProperty("totals").GetProperty("packages").GetInt64());
            Assert.AreEqual(2368m, partialData.GetProperty("totals").GetProperty("grossKg").GetDecimal());
            Assert.AreEqual(10.35m, partialData.GetProperty("totals").GetProperty("volumeCbm").GetDecimal());
        }
        using var outsider = app.GetTestClient();
        outsider.DefaultRequestHeaders.Authorization = new("Bearer", Guid.NewGuid().ToString());
        outsider.DefaultRequestHeaders.Add("X-QA-No-Role", "true");
        using var denied = await outsider.GetAsync(path);
        Assert.AreEqual(HttpStatusCode.NotFound, denied.StatusCode);
    }

    [TestMethod]
    [DataRow("FCL")]
    [DataRow("FTL")]
    [DataRow("LCL")]
    [DataRow("LTL")]
    [DataRow("AIR")]
    public async Task InitialManualCargoIsSavedWithCaseAndAudit(string mode)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var db = new OperationsDbContext(options);
        await db.Database.MigrateAsync();
        var full = IsFull(mode);
        Guid[] draftIds = full ? [Guid.NewGuid(),Guid.NewGuid()] : [];
        var actor=Guid.NewGuid();
        var line = new Line(Guid.NewGuid(),full ? draftIds[1] : null,Cabys,"Oficial","Comercial",Guid.NewGuid(),"BOX","Caja",
            3,new(10,"KG"),new(8,"KG"),full ? new(2,"CBM") : null,full ? null : new(100,100,100,"CM"),full ? null : true);
        var opening = full ? """{"equipment":[{"equipmentType":"40HC","quantity":2}]}""" : "{}";
        var result = await new CreateManualCaseHandler(new OperationsCaseStore(db)).HandleAsync(
            new CreateManualCaseCommand(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),mode,1,2m,actor,
                "CN","CR",opening,InitialCargo:new(draftIds,new(mode,6000,[line]))),CancellationToken.None);
        var saved = await db.Cases.AsNoTracking().SingleAsync(c=>c.Id==result.Id);
        var detail = Read(saved.CargoDetailJson)!;
        Assert.AreEqual(line.Id,detail.Lines[0].Id);
        var ids=EquipmentFor(saved.Id,OperationsCargoMeasurements.Parse(saved.OpeningDataJson));
        Assert.AreEqual(full ? ids[1].Id : (Guid?)null,detail.Lines[0].EquipmentId);
        Assert.AreEqual(30m,Sum(Validate(detail, ids.Select(x=>x.Id).ToHashSet()),mode,6000).GrossKg);
        Assert.IsNull(detail.ConfirmedAtUtc);
        Assert.AreEqual(1,await db.CaseAuditEntries.CountAsync(x=>x.CaseId==saved.Id && x.ActionCode=="operations.cargo.detail.updated"));
        var events=await db.OutboxMessages.Where(x=>x.EventName=="operations.case.cargo.changed.v1").Select(x=>x.PayloadJson).ToListAsync();
        Assert.IsTrue(events.Any(x=>JsonDocument.Parse(x).RootElement.GetProperty("caseId").GetGuid()==saved.Id));
    }

    [TestMethod]
    [DataRow("AIR")]
    [DataRow("AIRCONSOL")]
    public async Task AirlineCanBeSavedBeforeBookingAndRemainsIndependentAcrossLegs(string modality)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var seed = new OperationsDbContext(options);
        await seed.Database.MigrateAsync();

        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var pol = Guid.NewGuid();
        var poe = Guid.NewGuid();
        var supplier = Guid.NewGuid();
        var secondSupplier = Guid.NewGuid();
        var created = await new CreateManualCaseHandler(new OperationsCaseStore(seed)).HandleAsync(
            new CreateManualCaseCommand(company, Guid.NewGuid(), Guid.NewGuid(), modality, 1, 2m, actor, "DE", "CR"), CancellationToken.None);
        var operation = await seed.Cases.SingleAsync(c => c.Id == created.Id);
        operation.Status = "ACTIVE";
        operation.OpeningDataJson = JsonSerializer.Serialize(new { transportType = "AIR", shipmentType = modality, polCatalogId = pol, poeCatalogId = poe, entryCountryCode = "CR" });
        var origin = await seed.CaseStages.SingleOrDefaultAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "COORDINACION_ORIGEN");
        if (origin is null)
        {
            origin = new() { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN" };
            seed.Add(origin);
        }
        origin.Status = "READY";
        var transit = await seed.CaseStages.SingleOrDefaultAsync(s => s.CaseId == operation.Id && s.DepartmentCode == "TRANSITO");
        if (transit is null)
        {
            transit = new() { CaseId = operation.Id, DepartmentCode = "TRANSITO" };
            seed.Add(transit);
        }
        transit.Status = "READY";
        foreach (var stage in new[] { origin, transit })
        {
            var team = new Dhole.Operations.Domain.Models.OperationsTeam
            {
                CompanyId = company, DepartmentCode = stage.DepartmentCode, Name = "QA " + stage.DepartmentCode,
                Members = [new() { UserId = actor, IsSupervisor = true }]
            };
            seed.Add(team);
            stage.TeamId = team.Id;
        }
        var first = new Dhole.Operations.Domain.Models.OperationsItineraryLeg
        {
            CaseId = operation.Id, TransitStageId = transit.Id, Sequence = 1, PlanRequestId = Guid.NewGuid(),
            TransportCode = "AIR", FromLocationId = pol, ToLocationId = poe, FromCountryCode = "DE", ToCountryCode = "CR", CreatedBy = actor
        };
        var second = new Dhole.Operations.Domain.Models.OperationsItineraryLeg
        {
            CaseId = operation.Id, TransitStageId = transit.Id, Sequence = 2, PlanRequestId = first.PlanRequestId,
            TransportCode = "AIR", FromLocationId = poe, ToLocationId = Guid.NewGuid(), FromCountryCode = "CR", ToCountryCode = "US", CreatedBy = actor
        };
        seed.AddRange(first, second);
        await seed.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Config:ApiBaseUrl"] = "http://config.test";
        builder.Configuration["OperationsItinerary:Enabled"] = "true";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsCrmAccountResolver>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        builder.Services.AddScoped<AssignStageHandler>();
        builder.Services.AddSingleton<IOperationsAssignmentEligibility, TestEligibility>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("config-operations-opening").ConfigurePrimaryHttpMessageHandler(() => new AirlineStub(supplier, secondSupplier));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperationsCaseWorkspaceEndpoints();
        app.MapOperationsItineraryEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
        client.DefaultRequestHeaders.Add("X-QA-No-Role", "true");
        client.DefaultRequestHeaders.Add("X-QA-Company", company.ToString());
        client.DefaultRequestHeaders.Add("X-QA-Scopes", "operations.case.read operations.origin.update dhole.operations.origin.edit-planning operations.transit.read operations.transit.update dhole.operations.itinerary.view dhole.operations.itinerary.edit-estimates");

        var root = $"/api/operations/cases/{operation.Id}";
        using var originSave = await client.PostAsJsonAsync(root + "/origin/planning",
            new { expectedVersion = operation.Version, originDetails = new { airlineId = supplier } });
        Assert.AreEqual(HttpStatusCode.OK, originSave.StatusCode, await originSave.Content.ReadAsStringAsync());
        var saved = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id);
        using var secondSave = await client.PutAsJsonAsync(root + $"/itinerary/{second.Id}/airline",
            new { expectedCaseVersion = saved.Version, expectedLegVersion = second.Version, airlineId = secondSupplier, stageId = transit.Id });
        Assert.AreEqual(HttpStatusCode.OK, secondSave.StatusCode, await secondSave.Content.ReadAsStringAsync());
        var itinerary = await client.GetFromJsonAsync<JsonElement>(root + "/itinerary");
        var legs = itinerary.GetProperty("transit").EnumerateArray().ToArray();
        Assert.AreEqual(supplier, legs[0].GetProperty("airline").GetProperty("airlineId").GetGuid());
        Assert.AreEqual(secondSupplier, legs[1].GetProperty("airline").GetProperty("airlineId").GetGuid());

        using var clear = await client.PutAsJsonAsync(root + $"/itinerary/{first.Id}/airline", new
        {
            expectedCaseVersion = itinerary.GetProperty("caseVersion").GetInt64(), expectedLegVersion = first.Version,
            airlineId = (Guid?)null, stageId = transit.Id,
        });
        Assert.AreEqual(HttpStatusCode.OK, clear.StatusCode, await clear.Content.ReadAsStringAsync());
        saved = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id);
        var opening = OperationsCargoMeasurements.Parse(saved.OpeningDataJson);
        Assert.IsNull(opening["airlineId"]);
        Assert.IsNull(opening["bookingNumber"]);
        Assert.AreEqual("ACTIVE", saved.Status);
        Assert.AreEqual(secondSupplier.ToString(), opening["airlinesByLeg"]?[second.Id.ToString()]?["airlineId"]?.ToString());
        Assert.AreEqual(3, await seed.CaseAuditEntries.CountAsync(a => a.CaseId == operation.Id &&
            (a.ActionCode == "operations.origin.airline.updated" || a.ActionCode == "operations.itinerary.airline.updated")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DynamicStagePersistsExactLegEstimatesThroughExistingRestContract(bool registered)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var legId = Guid.NewGuid();
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        var operation = new OperationsCase { CompanyId = company, CreatedBy = actor, ExecutiveUserId = Guid.NewGuid(),
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], ModalityCode = "LCL", Status = "ACTIVE" };
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Tránsito",
            Members = [new() { UserId = actor }] };
        var plan = new DynamicRoutingStage(Guid.NewGuid(), 1, "TRANSIT", to, "Balboa", "PA", legId, "MARITIME", "LCL",
            "TRANSITO", team.Id, team.Name, "PLANNED", null, null, null, null, null, false, null);
        var stage = new OperationsRoutingExecutionStage { CaseId = operation.Id, TeamId = team.Id, AssigneeId = actor,
            Kind = plan.Kind, Sequence = plan.Sequence, DepartmentCode = "TRANSITO", Status = "READY",
            PlanStageId = plan.Id, PlanJson = JsonSerializer.Serialize(plan) };
        stage.ChecklistJson = JsonSerializer.Serialize(new[] { new RoutingExecutionCheck("ARRIVAL", "Arribo", true, false, true) });
        db.AddRange(operation, team, stage, new OperationsRoutingExecution { CaseId = operation.Id, State = "ACTIVE",
            Fingerprint = OperationsRoutingExecutionPolicy.Fingerprint(operation, Guid.Empty), PlanJson = JsonSerializer.Serialize(new DynamicRoutingPlan(operation.Id, operation.Version, [plan], [team.Id], [])
            { Segments = [new(legId, 1, from, to, "CN", "PA", "MARITIME", "LCL", false)] }) });
        if (registered)
            db.Add(new OperationsItineraryLeg { Id = legId, CaseId = operation.Id, TransitStageId = stage.Id,
                Sequence = 1, FromLocationId = from, ToLocationId = to, FromCountryCode = "CN", ToCountryCode = "PA",
                FromLabel = "Shanghai", ToLabel = "Balboa", TransportCode = "MARITIME", CreatedBy = actor });
        await db.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["OperationsItinerary:Enabled"] = "true";
        builder.Configuration["Operations:CommercialReconciliation:BlockOperationalTransfer"] = "false";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddSingleton<IOperationsAssignmentEligibility, TestEligibility>();
        builder.Services.AddHttpClient();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization();
        app.MapOperationsItineraryEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
        client.DefaultRequestHeaders.Add("X-QA-No-Role", "true");
        client.DefaultRequestHeaders.Add("X-QA-Company", company.ToString());
        client.DefaultRequestHeaders.Add("X-QA-Scopes", "operations.case.read operations.transit.read operations.transit.update dhole.operations.itinerary.view dhole.operations.itinerary.edit-estimates operations.workflow.transfer operations.assignment.manage dhole.operations.collaboration.complete-task");
        var execution = await client.GetFromJsonAsync<JsonElement>($"/api/operations/cases/{operation.Id}/routing-execution");
        var exposed = execution.GetProperty("stages").EnumerateArray().Single();
        Assert.IsTrue(exposed.GetProperty("canEdit").GetBoolean());
        Assert.IsTrue(exposed.GetProperty("canCheck").GetBoolean());
        Assert.IsFalse(exposed.GetProperty("canAssign").GetBoolean());
        Assert.IsTrue(exposed.GetProperty("canTransfer").GetBoolean());
        Assert.AreEqual("ARRIVAL", exposed.GetProperty("transferBlockers").EnumerateArray().Single().GetString());
        var path = $"/api/operations/cases/{operation.Id}/itinerary";
        var before = await client.GetFromJsonAsync<JsonElement>(path);
        var leg = before.GetProperty("transit").EnumerateArray().Single();
        Assert.IsTrue(leg.GetProperty("canEditEstimates").GetBoolean());
        var patch = new { expectedCaseVersion = operation.Version, expectedLegVersion = leg.GetProperty("version").GetInt64(),
            etd = "2027-01-01", eta = "2027-01-03" };
        using var saved = await client.PostAsJsonAsync(path + $"/{legId}/estimates", patch);
        Assert.AreEqual(HttpStatusCode.OK, saved.StatusCode, await saved.Content.ReadAsStringAsync());
        using var stale = await client.PostAsJsonAsync(path + $"/{legId}/estimates", patch);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        var refreshed = await client.GetFromJsonAsync<JsonElement>(path);
        var persisted = refreshed.GetProperty("transit").EnumerateArray().Single();
        StringAssert.StartsWith(persisted.GetProperty("estimatedDepartureAtUtc").GetString(), "2027-01-01");
        StringAssert.StartsWith(persisted.GetProperty("estimatedArrivalAtUtc").GetString(), "2027-01-03");
        using var revised = await client.PostAsJsonAsync(path + $"/{legId}/estimates", new
        {
            expectedCaseVersion = refreshed.GetProperty("caseVersion").GetInt64(),
            expectedLegVersion = persisted.GetProperty("version").GetInt64(), eta = "2027-01-04"
        });
        Assert.AreEqual(HttpStatusCode.OK, revised.StatusCode, await revised.Content.ReadAsStringAsync());
        Assert.AreEqual(2, await db.CaseAuditEntries.CountAsync(a => a.CaseStageId == stage.Id && a.ActionCode == "operations.itinerary.estimates.updated"));
        var expectedNotice = JsonSerializer.Serialize(new
        {
            entityId = operation.Id.ToString("D"), recipients = new[] { new { userId = actor.ToString("D") } }
        });
        Assert.IsTrue(await db.OutboxMessages.AnyAsync(m => m.EventName == "notifications.notification.requested" &&
            EF.Functions.JsonContains(m.PayloadJson, expectedNotice)));
    }

    private sealed class AirlineStub(Guid first, Guid second) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.AreEqual("/api/config/srm/operations-airlines", request.RequestUri?.AbsolutePath);
            var rows = new[] { new { supplierId = first, supplierName = "Regional Air" }, new { supplierId = second, supplierName = "Continental Air" } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(rows.Where(row => request.RequestUri!.Query == $"?supplierId={row.supplierId:D}"))
            });
        }
    }

    [TestMethod]
    [DataRow("FCL","MARITIME","40HC","container-types", false)]
    [DataRow("FTL","ROAD","53","land-equipment-sizes", false)]
    [DataRow("FTL","ROAD","53","land-equipment-sizes", true)]
    public async Task OriginPlanningPersistsReportedTotalsAndNewEquipmentAtomically(
        string shipment, string transport, string size, string catalogGroup, bool dynamic)
    {
        var connection=Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var actor=Guid.NewGuid(); var catalogId=Guid.NewGuid(); var carrierId=Guid.NewGuid(); var equipmentTypeId=Guid.NewGuid();
        const string reportedCode="3611100000000";
        const string reportedDescription="Llantas (neumáticos) de caucho, para automóviles";
        var exactResponse="[{\"codigo\":\"3611100000000\",\"descripcion\":\"Llantas (neumáticos) de caucho, para automóviles\"}]";
        var options=new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection).Options;
        await using var seed=new OperationsDbContext(options);
        await seed.Database.MigrateAsync();
        var created=await new CreateManualCaseHandler(new OperationsCaseStore(seed)).HandleAsync(
            new CreateManualCaseCommand(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),shipment,1,2m,actor,shipment=="FTL" ? "GT" : "CN","CR"),CancellationToken.None);
        var operation=await seed.Cases.SingleAsync(c=>c.Id==created.Id);
        var opening=OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        opening["shipmentType"]=shipment;opening["transportType"]=transport;
        opening["equipment"]=System.Text.Json.JsonSerializer.SerializeToNode(new[] { new { equipmentType=size, quantity=1 } });
        if (dynamic)
        {
            opening["polCatalogId"] = Guid.NewGuid().ToString();
            opening["poeCatalogId"] = Guid.NewGuid().ToString();
        }
        operation.OpeningDataJson=opening.ToJsonString();
        operation.Status="ACTIVE";
        operation.Version=12;
        var stage=await seed.CaseStages.SingleOrDefaultAsync(x=>x.CaseId==operation.Id && x.DepartmentCode=="COORDINACION_ORIGEN");
        if (stage is null)
        {
            stage=new Dhole.Operations.Domain.Models.OperationsCaseStage {CaseId=operation.Id,DepartmentCode="COORDINACION_ORIGEN"};
            seed.Set<Dhole.Operations.Domain.Models.OperationsCaseStage>().Add(stage);
        }
        stage.Status="READY";
        if (shipment=="FTL")
        {
            var team = new Dhole.Operations.Domain.Models.OperationsTeam { CompanyId=operation.CompanyId,
                DepartmentCode="COORDINACION_ORIGEN", Name="Centroamérica" };
            seed.Teams.Add(team);
            stage.TeamId=team.Id;
        }
        var originInstance = new OperationsRoutingExecutionStage
        {
            CaseId = operation.Id, Kind = "ORIGIN", DepartmentCode = "COORDINACION_ORIGEN",
            Sequence = 1, Status = "READY", TeamId = stage.TeamId, PlanStageId = Guid.NewGuid()
        };
        var otherInstance = new OperationsRoutingExecutionStage
        {
            CaseId = operation.Id, Kind = "DESTINATION", DepartmentCode = "COSTA_RICA",
            Sequence = 2, Status = "PENDING", TeamId = stage.TeamId, PlanStageId = Guid.NewGuid()
        };
        if (dynamic)
        {
            stage.Status = "SKIPPED";
            seed.AddRange(originInstance, otherInstance, new OperationsRoutingExecution
            {
                CaseId = operation.Id, State = "ACTIVE"
            });
        }
        await seed.SaveChangesAsync();

        var builder=WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Config:ApiBaseUrl"]="http://config.test";
        builder.Services.AddDbContext<OperationsDbContext>(o=>o.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsCrmAccountResolver>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        builder.Services.AddScoped<AssignStageHandler>();
        builder.Services.AddSingleton<IOperationsAssignmentEligibility,TestEligibility>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions,TestAuth>("test",_=>{});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("config-operations-opening").ConfigurePrimaryHttpMessageHandler(()=>new CatalogStub(catalogId,false,carrier:carrierId,equipment:(catalogGroup,equipmentTypeId,size)));
        builder.Services.AddHttpClient("pricing-hbl-freight",client=>client.BaseAddress=new Uri("http://pricing.test/"))
            .ConfigurePrimaryHttpMessageHandler(()=>new CatalogStub(catalogId,true,exact:()=>exactResponse));
        await using var app=builder.Build();
        app.UseAuthentication();app.UseAuthorization();
        app.MapOperationsCaseWorkspaceEndpoints();
        app.MapOperationsCargoDetailEndpoints();
        await app.StartAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Authorization=new("Bearer",actor.ToString());
        var path=$"/api/operations/cases/{operation.Id}/origin/planning";
        var version=operation.Version;
        if (dynamic)
        {
            client.DefaultRequestHeaders.Add("X-QA-Role", "Supervisor Operaciones");
            client.DefaultRequestHeaders.Add("X-QA-Company", operation.CompanyId.ToString());
            client.DefaultRequestHeaders.Add("X-QA-Scopes",
                "operations.case.read operations.case.edit-all operations.origin.read operations.origin.update dhole.operations.origin.edit-planning");
            var planning = new
            {
                expectedVersion = version,
                originDetails = new
                {
                    driver = "Conductor QA", passport = "QA1234", driverLicense = "QA456",
                    driverNationality = "CR", tractorPlate = "QA123", trailerPlate = "QA456",
                    roadCarrier = carrierId, roadRouteConfirmed = false
                }
            };
            foreach (var wrong in new[] { otherInstance.Id, stage.Id, Guid.NewGuid() })
            {
                using var rejected = await client.PostAsJsonAsync(path + $"?stageId={wrong}", planning);
                Assert.AreEqual(HttpStatusCode.NotFound, rejected.StatusCode, await rejected.Content.ReadAsStringAsync());
            }
            path += $"?stageId={originInstance.Id}";
            using var planned = await client.PostAsJsonAsync(path, planning);
            Assert.AreEqual(HttpStatusCode.OK, planned.StatusCode, await planned.Content.ReadAsStringAsync());
            version = (await planned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64();
            using var stale = await client.PostAsJsonAsync(path, planning);
            Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
            var persisted = await seed.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id);
            var details = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(persisted.OpeningDataJson));
            Assert.AreEqual("Conductor QA", details["driver"]?.ToString());
            Assert.IsFalse(details["roadRouteConfirmed"]!.GetValue<bool>());
            Assert.AreEqual(carrierId.ToString(), details["roadCarrierId"]?.ToString());
            var cargoPath = $"/api/operations/cases/{operation.Id}/cargo-detail?stage=COORDINACION_ORIGEN&stageId={originInstance.Id}";
            var cargo = await client.GetFromJsonAsync<JsonElement>(cargoPath);
            Assert.IsTrue(cargo.GetProperty("canEdit").GetBoolean());

            var scopes = client.DefaultRequestHeaders.GetValues("X-QA-Scopes").Single();
            client.DefaultRequestHeaders.Remove("X-QA-Scopes");
            client.DefaultRequestHeaders.Add("X-QA-Scopes", scopes.Replace("operations.origin.update ", ""));
            var readOnly = await client.GetFromJsonAsync<JsonElement>(cargoPath);
            Assert.IsFalse(readOnly.GetProperty("canEdit").GetBoolean());
            using var denied = await client.PostAsJsonAsync(path, planning);
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
            client.DefaultRequestHeaders.Remove("X-QA-Scopes");
            client.DefaultRequestHeaders.Add("X-QA-Scopes", scopes);
        }
        var originalId=EquipmentFor(operation.Id,opening)[0].Id;
        if (shipment=="FTL")
        {
            using var duplicateEditors=await client.PostAsJsonAsync(path,new
            {
                expectedVersion=version, originDetails=new {equipment=new[]{new {containerNumber="FIRST"}}},
                cargo=new {expectedVersion=version,lines=Array.Empty<Line>(),stage="COORDINACION_ORIGEN",
                    equipment=new[]{new EquipmentEdit(originalId,equipmentTypeId,"FIRST",null,null,null,null,null)}}
            });
            Assert.AreEqual(HttpStatusCode.BadRequest,duplicateEditors.StatusCode);
            StringAssert.Contains(await duplicateEditors.Content.ReadAsStringAsync(),"OPERATIONS_ORIGIN_EQUIPMENT_INVALID");
        }
        var line=new Line(Guid.NewGuid(),originalId,reportedCode,"NO CONFIAR",reportedDescription,catalogId,"PALLET","Pallet",589,
            new(15895,"KG",true),null,new(58,"CBM",true),null,null);
        using var first=await client.PostAsJsonAsync(path,new {expectedVersion=version,carrierId=shipment=="FCL" ? carrierId : (Guid?)null,cargo=new {expectedVersion=version,teamId=(Guid?)null,lines=new[]{line},confirm=false,stage="COORDINACION_ORIGEN"}});
        Assert.AreEqual(HttpStatusCode.OK,first.StatusCode,await first.Content.ReadAsStringAsync());
        version=(await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64();
        // A malformed upstream response must return 503 and roll back both carrier and cargo.
        exactResponse="null";
        var changed=line with {Id=Guid.NewGuid()};
        using var malformed=await client.PostAsJsonAsync(path,new {expectedVersion=version,carrierId=shipment=="FCL" ? carrierId : (Guid?)null,cargo=new {expectedVersion=version,lines=new[]{changed},confirm=false,stage="COORDINACION_ORIGEN"}});
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable,malformed.StatusCode,await malformed.Content.ReadAsStringAsync());
        await using (var check=new OperationsDbContext(options))
        {
            var untouched=await check.Cases.AsNoTracking().SingleAsync(x=>x.Id==operation.Id);
            Assert.AreEqual(version,untouched.Version);
            Assert.AreEqual(line.Id,Read(untouched.CargoDetailJson)!.Lines.Single().Id);
        }
        exactResponse="[{\"codigo\":\"3611100000000\",\"descripcion\":\"Llantas (neumáticos) de caucho, para automóviles\"}]";
        var newId=Guid.NewGuid();
        var newLine=line with {Id=Guid.NewGuid(),EquipmentId=newId,Quantity=1,Gross=new(10,"KG",true),Net=null,Volume=new(1,"CBM",true)};
        EquipmentEdit[] equipment=[new(originalId,equipmentTypeId,"FIRST","A","2026-01-01",null,true,false),
            new(newId,equipmentTypeId,null,null,null,null,false,true)];
        using var progressive=await client.PostAsJsonAsync(path,new {expectedVersion=version,cargo=new {expectedVersion=version,teamId=(Guid?)null,lines=new[]{line},confirm=false,stage="COORDINACION_ORIGEN",equipment}});
        Assert.AreEqual(HttpStatusCode.OK,progressive.StatusCode,await progressive.Content.ReadAsStringAsync());
        version=(await progressive.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt64();
        equipment[1]=equipment[1] with {Number="SECOND",Seal="B",Measurements=new()
        {
            ["weightValue"]="10", ["weightUnit"]="KG", ["volumeValue"]="1", ["volumeUnit"]="CBM",
            ["packageCount"]="1", ["cargoDescription"]="Llantas"
        }};
        using var second=await client.PostAsJsonAsync(path,new {expectedVersion=version,cargo=new {expectedVersion=version,teamId=(Guid?)null,lines=new[]{line,newLine},confirm=false,stage="COORDINACION_ORIGEN",equipment}});
        Assert.AreEqual(HttpStatusCode.OK,second.StatusCode,await second.Content.ReadAsStringAsync());
        await using var verify=new OperationsDbContext(options);
        var saved=await verify.Cases.AsNoTracking().SingleAsync(x=>x.Id==operation.Id);
        var real=EquipmentFor(saved.Id,OperationsCargoMeasurements.Parse(saved.OpeningDataJson));
        CollectionAssert.AreEquivalent(new[]{originalId,newId},real.Select(e=>e.Id).ToArray());
        Assert.AreEqual(size,real[1].Type);
        Assert.AreEqual("10",real[1].Historical?["weightValue"]?.ToString());
        Assert.IsTrue(real[1].CargoReconciled);
        var projection = await client.GetFromJsonAsync<JsonElement>($"/api/operations/cases/{operation.Id}/cargo-detail?stage=COORDINACION_ORIGEN");
        Assert.AreEqual(15905m, projection.GetProperty("physicalTotals").GetProperty("grossKg").GetDecimal());
        Assert.AreEqual(59m, projection.GetProperty("physicalTotals").GetProperty("volumeCbm").GetDecimal());
        Assert.AreEqual(590, projection.GetProperty("physicalTotals").GetProperty("packages").GetInt32());
        Assert.IsTrue(real[0].Imo);Assert.IsFalse(real[0].Overweight);Assert.IsFalse(real[1].Imo);Assert.IsTrue(real[1].Overweight);
        if (shipment=="FTL" && !dynamic)
        {
            var checks=await verify.CaseTasks.AsNoTracking().Where(t=>t.CaseStageId==stage.Id).ToArrayAsync();
            Assert.AreEqual("COMPLETED",checks.Single(t=>t.RuleCode=="EQUIPMENT").Status);
            Assert.IsFalse(checks.Single(t=>t.RuleCode=="ORIGIN_2027_TER_04").IsBlocking);
            Assert.IsFalse(checks.Single(t=>t.RuleCode=="ORIGIN_DEPARTURE").IsBlocking);
        }
        var detail=Read(saved.CargoDetailJson)!;
        Assert.IsNull(detail.ConfirmedAtUtc);
        Assert.HasCount(2,detail.Lines);
        var result=Validate(detail,real.Select(e=>e.Id).ToHashSet())[0];
        Assert.AreEqual(15895m,result.GrossKg);
        Assert.AreEqual(58m,result.VolumeCbm);
        Assert.AreEqual(589,result.Line.Quantity);
        Assert.IsNull(result.NetKg);
        Assert.AreEqual(reportedDescription,result.Line.CabysDescription);
        if (shipment=="FCL") Assert.AreEqual(carrierId.ToString("D"),OperationsCargoMeasurements.Parse(saved.OpeningDataJson)["carrierId"]?.ToString());
        using var conflict=await client.PostAsJsonAsync(path,new {expectedVersion=version,cargo=new {expectedVersion=version,lines=Array.Empty<Line>(),confirm=false,stage="COORDINACION_ORIGEN"}});
        Assert.AreEqual(HttpStatusCode.Conflict,conflict.StatusCode);
    }

    private sealed class TestEligibility : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid id,CancellationToken ct)=>Task.FromResult(true);
    }

    private sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor = Request.Headers.Authorization.ToString().Replace("Bearer ", "");
            if (!Guid.TryParse(actor, out _)) return Task.FromResult(AuthenticateResult.Fail("Missing actor"));
            var claims = new List<Claim> { new("sub", actor), new("name", "QA") };
            if (Request.Headers.TryGetValue("X-QA-Role", out var role)) claims.Add(new("role", role.ToString()));
            else if (!Request.Headers.ContainsKey("X-QA-No-Role")) claims.Add(new("role", "SuperAdmin"));
            if (Request.Headers.TryGetValue("X-QA-Company", out var company)) claims.Add(new("company_id", company.ToString()));
            if (Request.Headers.TryGetValue("X-QA-Scopes", out var scopes)) claims.Add(new("scope", scopes.ToString()));
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
    private sealed class CatalogStub(Guid package, bool pricing, Func<string>? exact=null, Guid? carrier=null, (string Group, Guid Id, string Size)? equipment=null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = pricing
                ? (exact is not null && request.RequestUri!.Query.Contains("codigo=") ? new StringContent(exact(),System.Text.Encoding.UTF8,"application/json") : JsonContent.Create(new { cabys = new[] { new { codigo = Cabys, descripcion = "Descripción oficial" } } }))
                : request.RequestUri?.AbsolutePath == "/api/config/srm/operations-road-supplier-coverage"
                    ? JsonContent.Create(new[] { new { supplierId = carrier, transportMode = "land", supplierName = "Transportista QA" } })
                : equipment is { } item && request.RequestUri!.Query.Contains("catalogGroupSlug=" + item.Group, StringComparison.Ordinal)
                    ? JsonContent.Create(new[] { new { id = item.Id, isActive = true, value = item.Size, label = item.Size, code = item.Size } })
                    : JsonContent.Create(new[] { new { id = package, isActive = true, value = "Caja", label = "Caja", code = "BOX" } }.Concat(carrier.HasValue ? new[] { new { id = carrier.Value, isActive = true, value = "Naviera QA", label = "Naviera QA", code = "CARRIER_QA" } } : [])) });
    }
}
