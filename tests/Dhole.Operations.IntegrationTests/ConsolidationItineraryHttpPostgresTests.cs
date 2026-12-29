using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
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

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class ConsolidationItineraryHttpPostgresTests
{
    [TestMethod]
    public async Task OrdinaryOriginOperatorCanCreateEditReadAndLinkWithGranularGrants()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var foreign = Guid.NewGuid();
        var options = new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options;
        await using var db = new OperationsDbContext(options);
        await db.Database.MigrateAsync();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = OperationsOriginRouting.LclAirTeam };
        var member = new OperationsTeamMember { UserId = actor, TeamId = team.Id, Team = team, RoleCode = OperationsTeamResponsibility.Operator };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant(), SeriesCode = "IDTRA", ModalityCode = "LCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        var assignment = new OperationsStageAssignment { CaseStage = stage, CaseStageId = stage.Id, TeamId = team.Id,
            UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(team, member, operation, stage, assignment);
        await db.SaveChangesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Configuration["Pricing:OperationsScheduleKey"] = new string('q', 64);
        var pricingHandler = new PricingHandler();
        builder.Services.AddHttpClient("pricing-operations-schedules", c => c.BaseAddress = new Uri("http://pricing.test/"))
            .ConfigurePrimaryHttpMessageHandler(() => pricingHandler);
        builder.Services.AddScoped<PricingScheduleClient>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization(); app.MapOperationsConsolidationItineraryEndpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("X-Company", company.ToString());
        var read = "operations.case.read " + ConsolidationItineraryAccess.View;
        var write = read + " " + ConsolidationItineraryAccess.Create + " " + ConsolidationItineraryAccess.Edit + " " +
            ConsolidationItineraryAccess.Link + " " + ConsolidationItineraryAccess.ViewCases;
        void Grant(string scopes) { client.DefaultRequestHeaders.Remove("X-Scopes"); client.DefaultRequestHeaders.Add("X-Scopes", scopes); }
        Grant(write);
        const string path = "/api/operations/consolidation-itineraries";
        var name = "QA itinerary " + Guid.NewGuid();
        object Draft(string title, string mode = "LCL", long? version = null) =>
            new { name = title, modality = mode, origin = "Shanghai, China", destination = "Limón, Costa Rica",
                cutoff = "2027-01-01", etd = "2027-01-03", expectedVersion = version };
        using var forbiddenMode = await client.PostAsJsonAsync(path + "/", Draft(name, "FCL"));
        Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenMode.StatusCode);
        using var created = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode, await created.Content.ReadAsStringAsync());
        var createdJson = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = createdJson.GetProperty("id").GetGuid();
        var version = createdJson.GetProperty("version").GetInt64();
        using var edited = await client.PutAsJsonAsync(path + "/" + id, Draft(name + " edit", version: version));
        Assert.AreEqual(HttpStatusCode.OK, edited.StatusCode, await edited.Content.ReadAsStringAsync());
        using var listed = await client.GetAsync(path + "/?search=" + Uri.EscapeDataString(name));
        Assert.AreEqual(HttpStatusCode.OK, listed.StatusCode);
        var list = await listed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(list.GetProperty("canCreate").GetBoolean());
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
        Assert.IsTrue(row.GetProperty("canEdit").GetBoolean());
        Assert.AreEqual(name + " edit", row.GetProperty("name").GetString());
        var equipmentId = Guid.NewGuid();
        var transportPath = path + "/" + id + "/transport";
        var transportDraft = new { expectedScheduleVersion = version + 1, expectedTransportVersion = 0,
            eta = "2027-01-15", vessel = "QA VESSEL", voyage = "001", booking = "QA-BOOKING",
            equipment = new[] { new { id = equipmentId, number = "QA-CONTAINER", seal = "QA-SEAL" } } };
        Grant(read);
        using var deniedTransport = await client.PutAsJsonAsync(transportPath, transportDraft);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedTransport.StatusCode);
        Grant(write);
        using var savedTransport = await client.PutAsJsonAsync(transportPath, transportDraft);
        Assert.AreEqual(HttpStatusCode.OK, savedTransport.StatusCode, await savedTransport.Content.ReadAsStringAsync());
        var transportDetails = await client.GetFromJsonAsync<JsonElement>(transportPath);
        Assert.AreEqual(1L, transportDetails.GetProperty("transportVersion").GetInt64());
        Assert.AreEqual(version + 1, transportDetails.GetProperty("scheduleVersion").GetInt64());
        Assert.AreEqual("QA-BOOKING", transportDetails.GetProperty("booking").GetString());
        Assert.AreEqual(equipmentId, transportDetails.GetProperty("equipment")[0].GetProperty("id").GetGuid());
        using var staleTransport = await client.PutAsJsonAsync(transportPath, transportDraft);
        Assert.AreEqual(HttpStatusCode.Conflict, staleTransport.StatusCode);
        using var linked = await client.PostAsJsonAsync(path + "/" + id + "/cases", new { idtra = operation.Idtra });
        Assert.AreEqual(HttpStatusCode.OK, linked.StatusCode, await linked.Content.ReadAsStringAsync());
        var cases = await client.GetFromJsonAsync<JsonElement>(path + "/" + id + "/cases");
        Assert.AreEqual(1, cases.GetProperty("total").GetInt32());
        // A leg link must write its own stable identity, not the Origin case-wide link.
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "QA transit" };
        var transit = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = transitTeam.Id,
            DepartmentCode = "TRANSITO", Status = "IN_PROGRESS" };
        var transitMember = new OperationsTeamMember { UserId = actor, TeamId = transitTeam.Id, Team = transitTeam, RoleCode = OperationsTeamResponsibility.Operator };
        var transitAssignment = new OperationsStageAssignment { CaseStage = transit, CaseStageId = transit.Id,
            TeamId = transitTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        var leg = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = Guid.NewGuid(), Sequence = 1,
            FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), FromLabel = "Shanghai, China",
            ToLabel = "Limón, Costa Rica", FromCountryCode = "CN", ToCountryCode = "CR", TransportCode = "MARITIME",
            TransitStageId = transit.Id, CreatedBy = actor, CreatedAtUtc = DateTimeOffset.UtcNow };
        db.AddRange(transitTeam, transitMember, transit, transitAssignment, leg);
        await db.SaveChangesAsync();
        await db.Entry(operation).ReloadAsync();
        var originalOpening = operation.OpeningDataJson;
        // Origin-only planner can select and link a Transit-owned draft without execution privileges.
        Grant(read + " " + ConsolidationItineraryAccess.Link + " operations.origin.read operations.origin.update");
        var contextList = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" +
            Uri.EscapeDataString(name) + "&planningCaseId=" + operation.Id + "&planningLegId=" + leg.Id);
        Assert.IsTrue(contextList.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id).GetProperty("canLink").GetBoolean());
        using var legLinked = await client.PostAsJsonAsync(path + "/" + id + "/cases",
            new { idtra = operation.Idtra, legId = leg.Id, expectedCaseVersion = operation.Version, expectedLegVersion = leg.Version });
        Assert.AreEqual(HttpStatusCode.OK, legLinked.StatusCode, await legLinked.Content.ReadAsStringAsync());
        var legResponse = await legLinked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(legResponse.TryGetProperty("legId", out var linkedLeg), "The command must return the linked leg, not only the case.");
        Assert.AreEqual(leg.Id, linkedLeg.GetGuid());
        await db.Entry(operation).ReloadAsync();
        await db.Entry(leg).ReloadAsync();
        Assert.AreEqual(id, leg.ConsolidationScheduleId);
        Assert.AreEqual(name + " edit", leg.ConsolidationReferenceSnapshot);
        Assert.AreEqual(originalOpening, operation.OpeningDataJson, "Leg linking must not change Origin.");
        using (var originProjection = JsonDocument.Parse(operation.OpeningDataJson))
        {
            Assert.AreEqual("QA-BOOKING", originProjection.RootElement.GetProperty("bookingNumber").GetString());
            Assert.AreEqual("2027-01-15", originProjection.RootElement.GetProperty("eta").GetString());
            Assert.AreEqual("QA-CONTAINER", originProjection.RootElement.GetProperty("sharedTransport").GetProperty("equipment")[0].GetProperty("number").GetString());
        }
        Grant(write);
        // A second associated IDTRA must inherit its own snapshot, and both
        // cases must receive the next calendar revision without manual edits.
        var secondCase = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant(), SeriesCode = "IDTRA", ModalityCode = "LCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor };
        var secondStage = new OperationsCaseStage { Case = secondCase, CaseId = secondCase.Id, TeamId = team.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        var secondAssignment = new OperationsStageAssignment { CaseStage = secondStage, CaseStageId = secondStage.Id,
            TeamId = team.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(secondCase, secondStage, secondAssignment);
        await db.SaveChangesAsync();
        using var secondLinked = await client.PostAsJsonAsync(path + "/" + id + "/cases", new { idtra = secondCase.Idtra });
        Assert.AreEqual(HttpStatusCode.OK, secondLinked.StatusCode, await secondLinked.Content.ReadAsStringAsync());
        await db.Entry(secondCase).ReloadAsync();
        using (var secondProjection = JsonDocument.Parse(secondCase.OpeningDataJson))
            Assert.AreEqual("QA-BOOKING", secondProjection.RootElement.GetProperty("bookingNumber").GetString());
        Assert.AreEqual("BOOKING_READY", await db.OriginProgress.AsNoTracking().Where(p => p.CaseStageId == secondStage.Id)
            .Select(p => p.StatusCode).SingleAsync());
        Assert.AreEqual("BOOKING_READY", await db.OriginProgress.AsNoTracking().Where(p => p.CaseStageId == stage.Id)
            .Select(p => p.StatusCode).SingleAsync());
        using var renamedTransport = await client.PutAsJsonAsync(transportPath, new { expectedScheduleVersion = version + 1,
            expectedTransportVersion = 1, eta = "2027-01-16", vessel = "QA VESSEL II", voyage = "002", booking = "QA-BOOKING-II",
            equipment = new[] { new { id = equipmentId, number = "QA-CONTAINER-II", seal = "QA-SEAL-II" } } });
        Assert.AreEqual(HttpStatusCode.OK, renamedTransport.StatusCode, await renamedTransport.Content.ReadAsStringAsync());
        await db.Entry(operation).ReloadAsync();
        await db.Entry(leg).ReloadAsync();
        using (var originProjection = JsonDocument.Parse(operation.OpeningDataJson))
        using (var legProjection = JsonDocument.Parse(leg.ConsolidationTransportSnapshotJson!))
        {
            Assert.AreEqual("QA-BOOKING-II", originProjection.RootElement.GetProperty("bookingNumber").GetString());
            Assert.AreEqual("2027-01-16", originProjection.RootElement.GetProperty("eta").GetString());
            Assert.AreEqual("QA-SEAL-II", legProjection.RootElement.GetProperty("equipment")[0].GetProperty("seal").GetString());
            Assert.AreEqual("QA VESSEL II", legProjection.RootElement.GetProperty("vessel").GetString());
            Assert.AreEqual(new DateOnly(2027, 1, 16), OperationsItineraryCalendarPolicy.Date(leg.EstimatedArrivalAtUtc, leg.EstimatedArrivalOffsetMinutes));
            Assert.IsNull(leg.ActualDepartureAtUtc);
        }

        await db.Entry(secondCase).ReloadAsync();
        using (var secondProjection = JsonDocument.Parse(secondCase.OpeningDataJson))
        {
            Assert.AreEqual("QA-BOOKING-II", secondProjection.RootElement.GetProperty("bookingNumber").GetString());
            Assert.AreEqual("2027-01-16", secondProjection.RootElement.GetProperty("eta").GetString());
            Assert.AreEqual("QA-CONTAINER-II", secondProjection.RootElement.GetProperty("sharedTransport").GetProperty("equipment")[0].GetProperty("number").GetString());
        }
        Assert.IsTrue(await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == secondCase.Id &&
            a.ActionCode == "operations.origin.planning.updated"));
        Assert.IsTrue(await db.CaseAuditEntries.AsNoTracking().AnyAsync(a => a.CaseId == secondCase.Id &&
            a.ActionCode == "operations.origin.status.changed"));
        var invalidations = await db.OutboxMessages.AsNoTracking().Where(o => o.EventName == "operations.case.updated.v1")
            .Select(o => o.PayloadJson).ToListAsync();
        Assert.IsTrue(invalidations.Any(json => json.Contains(secondCase.Id.ToString("D"))));

        // Expand an existing consolidation without copying every equipment to every scope.
        var secondEquipmentId = Guid.NewGuid();
        using var expandedTransport = await client.PutAsJsonAsync(transportPath, new
        {
            expectedScheduleVersion = version + 1, expectedTransportVersion = 2,
            eta = "2027-01-16", vessel = "QA VESSEL II", voyage = "002", booking = "QA-BOOKING-II",
            equipment = new[] { new { id = equipmentId, number = "QA-CONTAINER-II", seal = "QA-SEAL-II" },
                new { id = secondEquipmentId, number = "QA-CONTAINER-SECOND", seal = "QA-SEAL-SECOND" } }
        });
        Assert.AreEqual(HttpStatusCode.OK, expandedTransport.StatusCode, await expandedTransport.Content.ReadAsStringAsync());
        var legAllocation = new { caseId = operation.Id, legId = leg.Id, expectedTransportVersion = 3,
            equipmentIds = new[] { secondEquipmentId } };
        Grant(read);
        using var deniedAllocation = await client.PutAsJsonAsync(transportPath + "/assignments", legAllocation);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedAllocation.StatusCode);
        Grant(write);
        using var assignedLeg = await client.PutAsJsonAsync(transportPath + "/assignments", legAllocation);
        Assert.AreEqual(HttpStatusCode.OK, assignedLeg.StatusCode, await assignedLeg.Content.ReadAsStringAsync());
        await db.Entry(operation).ReloadAsync();
        await db.Entry(leg).ReloadAsync();
        using (var originProjection = JsonDocument.Parse(operation.OpeningDataJson))
        using (var legProjection = JsonDocument.Parse(leg.ConsolidationTransportSnapshotJson!))
        {
            Assert.AreEqual(equipmentId, originProjection.RootElement.GetProperty("sharedTransport").GetProperty("equipment")[0].GetProperty("id").GetGuid());
            Assert.AreEqual(secondEquipmentId, legProjection.RootElement.GetProperty("equipment")[0].GetProperty("id").GetGuid());
            Assert.AreEqual("QA-SEAL-SECOND", legProjection.RootElement.GetProperty("equipment")[0].GetProperty("seal").GetString());
        }
        using var assignedOrigin = await client.PutAsJsonAsync(transportPath + "/assignments", new
        {
            caseId = operation.Id, legId = (Guid?)null, expectedTransportVersion = 4,
            equipmentIds = new[] { equipmentId, secondEquipmentId }
        });
        Assert.AreEqual(HttpStatusCode.OK, assignedOrigin.StatusCode, await assignedOrigin.Content.ReadAsStringAsync());
        await db.Entry(operation).ReloadAsync();
        await db.Entry(leg).ReloadAsync();
        using (var originProjection = JsonDocument.Parse(operation.OpeningDataJson))
        using (var legProjection = JsonDocument.Parse(leg.ConsolidationTransportSnapshotJson!))
        {
            Assert.AreEqual(2, originProjection.RootElement.GetProperty("sharedTransport").GetProperty("equipment").GetArrayLength());
            Assert.AreEqual(1, legProjection.RootElement.GetProperty("equipment").GetArrayLength());
            Assert.AreEqual(secondEquipmentId, legProjection.RootElement.GetProperty("equipment")[0].GetProperty("id").GetGuid());
        }

        // Keep the original visibility assertions independent of the Transit assignment.
        transitAssignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
        transit.Status = "COMPLETED";
        db.TeamMembers.Remove(transitMember);
        await db.SaveChangesAsync();
        Grant(write);
        // A Pricing-owned calendar is edited only through the restricted machine contract.
        var pricing = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), Source = "PRICING",
            Name = name + " maritime", Modality = "LCL", Origin = "Shanghai, China",
            Destination = "Limón, Costa Rica", Version = 1 };
        db.ConsolidationSchedules.Add(pricing);
        await db.Entry(operation).ReloadAsync();
        operation.OpeningDataJson = JsonSerializer.Serialize(new { consolidationId = pricing.Id });
        await db.SaveChangesAsync();
        var maritime = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(pricing.Name));
        Assert.IsTrue(maritime.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        var dates = new { expectedVersion = 1, cutoff = "2027-01-01", etd = "2027-01-03" };
        using var maritimeEdit = await client.PatchAsJsonAsync(path + "/" + pricing.Id + "/dates", dates);
        Assert.AreEqual(HttpStatusCode.OK, maritimeEdit.StatusCode, await maritimeEdit.Content.ReadAsStringAsync());
        Assert.AreEqual(1, pricingHandler.Calls);
        using var maritimeLink = await client.PostAsJsonAsync(path + "/" + pricing.Id + "/cases", new { idtra = operation.Idtra });
        Assert.AreEqual(HttpStatusCode.OK, maritimeLink.StatusCode, await maritimeLink.Content.ReadAsStringAsync());
        // A calendar must stay editable by the explicit edit scope after the linked IDTRA
        // moves to Transit and its Origin assignment is released. No case visibility
        // or edit permission is required for the calendar's estimate-only mutation.
        await db.Entry(operation).ReloadAsync();
        await db.Entry(assignment).ReloadAsync();
        await db.Entry(stage).ReloadAsync();
        assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
        stage.Status = "COMPLETED";
        operation.CreatedBy = foreign;
        pricing.Etd = new DateOnly(2020, 1, 3);
        pricing.Cutoff = new DateOnly(2020, 1, 1);
        await db.SaveChangesAsync();
        var historical = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(pricing.Name));
        Assert.IsTrue(historical.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        using var historicalEdit = await client.PatchAsJsonAsync(path + "/" + pricing.Id + "/dates",
            new { expectedVersion = 1, cutoff = "2020-01-01", etd = "2020-01-04" });
        Assert.AreEqual(HttpStatusCode.OK, historicalEdit.StatusCode);
        Assert.AreEqual(2, pricingHandler.Calls);
        var linkedAfterRelease = await client.GetFromJsonAsync<JsonElement>(path + "/" + pricing.Id + "/cases");
        Assert.AreEqual(0, linkedAfterRelease.GetProperty("total").GetInt32());
        // Impersonation uses the target's subject and grants, never its administrator's grants.
        Grant(ConsolidationItineraryAccess.View + " " + ConsolidationItineraryAccess.Edit);
        client.DefaultRequestHeaders.Add("X-Impersonator", foreign.ToString());
        var impersonated = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(pricing.Name));
        Assert.IsTrue(impersonated.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        using var impersonatedEdit = await client.PatchAsJsonAsync(path + "/" + pricing.Id + "/dates", dates);
        Assert.AreEqual(HttpStatusCode.OK, impersonatedEdit.StatusCode);
        using var invisibleCases = await client.GetAsync(path + "/" + pricing.Id + "/cases");
        Assert.AreEqual(HttpStatusCode.Forbidden, invisibleCases.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Impersonator");
        Grant(write);
        // Explicitly owned calendars need no linked IDTRA, team or route membership.
        var owned = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), CompanyId = company, Source = "OPERATIONS",
            Name = name + " company-owned", Modality = "LCL", Origin = "Miami, United States", Destination = pricing.Destination };
        db.ConsolidationSchedules.Add(owned);
        await db.SaveChangesAsync();
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", foreign.ToString());
        Grant(ConsolidationItineraryAccess.View + " " + ConsolidationItineraryAccess.Edit);
        var ownedList = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(owned.Name));
        Assert.IsTrue(ownedList.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        using var ownedEdit = await client.PutAsJsonAsync(path + "/" + owned.Id, Draft(owned.Name + " edited", version: 1));
        Assert.AreEqual(HttpStatusCode.OK, ownedEdit.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Company");
        client.DefaultRequestHeaders.Add("X-Company", Guid.NewGuid().ToString());
        using var foreignOwnedEdit = await client.PutAsJsonAsync(path + "/" + owned.Id, Draft(owned.Name, version: 2));
        Assert.AreEqual(HttpStatusCode.NotFound, foreignOwnedEdit.StatusCode);
        using var foreignManualEdit = await client.PutAsJsonAsync(path + "/" + id, Draft(name, version: version + 1));
        Assert.AreEqual(HttpStatusCode.NotFound, foreignManualEdit.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Company");
        client.DefaultRequestHeaders.Add("X-Company", company.ToString());
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        Grant(write);
        var unrelated = new OperationsConsolidationSchedule { Id = Guid.NewGuid(), Source = "PRICING",
            Name = name + " unrelated", Modality = "LCL", Origin = pricing.Origin, Destination = pricing.Destination };
        db.ConsolidationSchedules.Add(unrelated);
        await db.SaveChangesAsync();
        var globalList = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(unrelated.Name));
        Assert.IsTrue(globalList.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        using var unrelatedEdit = await client.PatchAsJsonAsync(path + "/" + unrelated.Id + "/dates", dates);
        Assert.AreEqual(HttpStatusCode.OK, unrelatedEdit.StatusCode);
        var foreignCase = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(),
            ExecutiveUserId = foreign, Idtra = "QA" + Guid.NewGuid().ToString("N")[..24].ToUpperInvariant(),
            SeriesCode = "IDTRA", ModalityCode = "LCL", Status = "ACTIVE", CreatedBy = foreign,
            OpeningDataJson = JsonSerializer.Serialize(new { consolidationId = pricing.Id }) };
        db.Cases.Add(foreignCase);
        await db.SaveChangesAsync();
        var sharedList = await client.GetFromJsonAsync<JsonElement>(path + "/?search=" + Uri.EscapeDataString(pricing.Name));
        Assert.IsTrue(sharedList.GetProperty("items").EnumerateArray().Single().GetProperty("canEdit").GetBoolean());
        using var crossCompanyEdit = await client.PatchAsJsonAsync(path + "/" + pricing.Id + "/dates", dates);
        Assert.AreEqual(HttpStatusCode.OK, crossCompanyEdit.StatusCode);
        Assert.AreEqual(5, pricingHandler.Calls);
        Grant(read);
        using var noScope = await client.PatchAsJsonAsync(path + "/" + pricing.Id + "/dates", dates);
        Assert.AreEqual(HttpStatusCode.Forbidden, noScope.StatusCode);
        using var denied = await client.PutAsJsonAsync(path + "/" + id, Draft(name, version: version + 1));
        Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        using var deniedCases = await client.GetAsync(path + "/" + id + "/cases");
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedCases.StatusCode);
        Grant(write);
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", foreign.ToString());
        using var otherDenied = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Forbidden, otherDenied.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Actor");
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        db.TeamMembers.Remove(member);
        await db.SaveChangesAsync();
        using var removed = await client.PostAsJsonAsync(path + "/", Draft(name));
        Assert.AreEqual(HttpStatusCode.Forbidden, removed.StatusCode);
    }

    [TestMethod]
    public async Task TransitOperatorCanReviewAndTransferDomesticFinalRoadWithoutExecutingIt()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var destinationActor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor,
            OpeningDataJson = """{"shipmentType":"FCL","transportType":"MULTIMODAL","pol":"Shanghai","poe":"Caldera","pod":"San Jose"}""" };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "QA Transit " + Guid.NewGuid() };
        var destinationTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COSTA_RICA", Name = "QA Destination " + Guid.NewGuid() };
        var origin = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" };
        var transit = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "TRANSITO", TeamId = transitTeam.Id, Status = "IN_PROGRESS" };
        var destination = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "COSTA_RICA", Status = "WAITING_ARRIVAL" };
        var port = Guid.NewGuid(); var plan = Guid.NewGuid();
        var sea = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = plan, Sequence = 1,
            FromLocationId = Guid.NewGuid(), ToLocationId = port, FromLabel = "Shanghai", ToLabel = "Caldera",
            FromCountryCode = "CN", ToCountryCode = "CR", TransportCode = "MARITIME", TransitStageId = transit.Id,
            ActualDepartureAtUtc = now.AddDays(-10), ActualArrivalAtUtc = now.AddDays(-1), Status = "COMPLETED", CreatedBy = actor };
        var road = new OperationsItineraryLeg { CaseId = operation.Id, PlanRequestId = plan, Sequence = 2,
            FromLocationId = port, ToLocationId = Guid.NewGuid(), FromLabel = "Caldera", ToLabel = "San Jose",
            FromCountryCode = "CR", ToCountryCode = "CR", TransportCode = "ROAD", TransitStageId = transit.Id,
            DestinationKind = "FINAL", DestinationStageId = destination.Id, CreatedBy = actor };
        db.AddRange(operation, transitTeam, destinationTeam, origin, transit, destination, sea, road,
            new OperationsOriginProgress { CaseStageId = origin.Id, ActualDepartureAtUtc = sea.ActualDepartureAtUtc, DepartureSource = "MANUAL_DATE" },
            new OperationsTeamMember { TeamId = transitTeam.Id, Team = transitTeam, UserId = actor, RoleCode = OperationsTeamResponsibility.Operator },
            new OperationsTeamMember { TeamId = destinationTeam.Id, Team = destinationTeam, UserId = destinationActor, RoleCode = OperationsTeamResponsibility.Operator },
            new OperationsStageAssignment { CaseStageId = transit.Id, TeamId = transitTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m });
        db.AssignmentRules.Add(new OperationsAssignmentRule { TeamId = destinationTeam.Id, DepartmentCode = "COSTA_RICA", IsActive = true });
        await db.SaveChangesAsync();
        async Task Reconcile()
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await Dhole.Operations.Persistence.Cases.OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, default);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        await Reconcile();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["OperationsWorkflow2027:Enabled"] = "true";
        builder.Configuration["OperationsItinerary:Enabled"] = "true";
        builder.Services.AddDbContext<OperationsDbContext>(o => o.UseNpgsql(connection!));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        builder.Services.AddScoped<AssignStageHandler>();
        builder.Services.AddSingleton<IOperationsAssignmentEligibility>(new EligibleReceiver(destinationActor));
        builder.Services.AddHttpClient();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication(); app.UseAuthorization();
        OperationsTransitTrackingEndpoints.Map(app.MapGroup("/api/operations").RequireAuthorization());
        app.MapOperationsCollaborationEndpoints(); app.MapOperationsWorkflow2027Endpoints();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Actor", actor.ToString());
        client.DefaultRequestHeaders.Add("X-Company", company.ToString());
        client.DefaultRequestHeaders.Add("X-Scopes", "operations.case.read operations.transit.read operations.transit.update dhole.operations.transit.view-tracking dhole.operations.transit.handoff dhole.operations.transit.review-origin dhole.operations.collaboration.complete-task dhole.operations.collaboration.view dhole.operations.itinerary.confirm-actuals");
        var path = "/api/operations/cases/" + operation.Id;
        async Task<OperationsCaseTask> TaskRow(string code) => await db.CaseTasks.AsNoTracking().SingleAsync(t => t.CaseStageId == transit.Id && t.RuleCode == code);
        async Task Complete(string code, bool completed = true)
        {
            var task = await TaskRow(code);
            using var response = await client.PostAsJsonAsync(path + "/collaboration/tasks/" + task.Id + "/completion",
                new { expectedVersion = task.Version, completed });
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        var tracking = await client.GetFromJsonAsync<JsonElement>(path + "/transit/tracking");
        Assert.IsTrue(tracking.GetProperty("canHandoff").GetBoolean(), "The port arrival, not the final road delivery, enables the handoff command.");
        Assert.IsTrue(tracking.GetProperty("canReviewOrigin").GetBoolean());
        using (var denied = await client.PostAsJsonAsync(path + "/itinerary/" + road.Id + "/actuals",
            new { expectedCaseVersion = operation.Version, expectedLegVersion = road.Version, kind = "DEPARTURE", actualAt = now, evidence = "QA road departure" }))
            Assert.AreEqual(HttpStatusCode.Forbidden, denied.StatusCode);
        await Complete("TRANSIT_TRACKING");
        var follow = await TaskRow("TRANSIT_TRACKING");
        Assert.AreEqual("COMPLETED", follow.Status); Assert.AreEqual("MANUAL", follow.CompletionSource); Assert.AreEqual(actor, follow.CompletedBy);
        await Complete("TRANSIT_TRACKING", false);
        Assert.AreEqual("PENDING", (await TaskRow("TRANSIT_TRACKING")).Status);
        await Complete("TRANSIT_TRACKING");
        await db.Entry(operation).ReloadAsync();
        using (var reviewed = await client.PostAsJsonAsync(path + "/transit/origin-review", new { expectedCaseVersion = operation.Version }))
            Assert.AreEqual(HttpStatusCode.OK, reviewed.StatusCode, await reviewed.Content.ReadAsStringAsync());
        Assert.AreEqual("COMPLETED", (await TaskRow("TRANSIT_2027_ORIGIN_REVIEW")).Status);
        Assert.AreEqual("PENDING", (await TaskRow("TRANSIT_2027_ARRIVAL_NOTICE")).Status);
        // Reproduce existing 7.29.1 records: posted review, stale generated task,
        // and arrival notice still marked blocking. No document or email is generated.
        await db.CaseTasks.Where(t => t.CaseStageId == transit.Id && t.RuleCode == "TRANSIT_2027_ORIGIN_REVIEW")
            .ExecuteUpdateAsync(p => p.SetProperty(t => t.Status, "PENDING").SetProperty(t => t.CompletedBy, (Guid?)null)
                .SetProperty(t => t.CompletedAtUtc, (DateTimeOffset?)null).SetProperty(t => t.CompletionSource, (string?)null));
        await db.CaseTasks.Where(t => t.CaseStageId == transit.Id && t.RuleCode == "TRANSIT_2027_ARRIVAL_NOTICE")
            .ExecuteUpdateAsync(p => p.SetProperty(t => t.IsBlocking, true));
        db.ChangeTracker.Clear();
        var persisted = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == operation.Id);
        var collaboration = await client.GetFromJsonAsync<JsonElement>(path + "/collaboration");
        var reviewedRow = collaboration.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("ruleCode").GetString() == "TRANSIT_2027_ORIGIN_REVIEW");
        Assert.AreEqual("COMPLETED", reviewedRow.GetProperty("status").GetString());
        var noticeRow = collaboration.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("ruleCode").GetString() == "TRANSIT_2027_ARRIVAL_NOTICE");
        Assert.IsFalse(noticeRow.GetProperty("isBlocking").GetBoolean());
        var initialGate = collaboration.GetProperty("stageChecklistGates").EnumerateArray().Single(g => g.GetProperty("stageId").GetGuid() == transit.Id);
        Assert.IsFalse(initialGate.GetProperty("pendingCodes").EnumerateArray().Any(p => p.GetString() is "TRANSIT_2027_ORIGIN_REVIEW" or "TRANSIT_2027_ARRIVAL_NOTICE"));
        using (var replayReview = await client.PostAsJsonAsync(path + "/transit/origin-review", new { expectedCaseVersion = persisted.Version }))
            Assert.AreEqual(HttpStatusCode.OK, replayReview.StatusCode, await replayReview.Content.ReadAsStringAsync());
        Assert.AreEqual("COMPLETED", (await TaskRow("TRANSIT_2027_ORIGIN_REVIEW")).Status);
        Assert.IsFalse((await TaskRow("TRANSIT_2027_ARRIVAL_NOTICE")).IsBlocking);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(x => x.CaseId == operation.Id && x.ActionCode == "operations.transit.origin.reviewed"));
        var pending = await db.CaseTasks.AsNoTracking().Where(t => t.CaseStageId == transit.Id && t.Status == "PENDING" &&
            t.RuleCode != "TRANSIT_2027_DESTINATION_HANDOVER" && t.RuleCode != "TRANSIT_2027_ARRIVAL_NOTICE").ToArrayAsync();
        foreach (var task in pending) await Complete(task.RuleCode!);
        Assert.AreEqual("PENDING", (await TaskRow("TRANSIT_2027_DESTINATION_HANDOVER")).Status);
        Assert.AreEqual("PENDING", (await TaskRow("TRANSIT_2027_ARRIVAL_NOTICE")).Status);
        var ready = await client.GetFromJsonAsync<JsonElement>(path + "/collaboration");
        Assert.IsTrue(ready.GetProperty("stageChecklistGates").EnumerateArray().Single(g => g.GetProperty("stageId").GetGuid() == transit.Id).GetProperty("canAdvance").GetBoolean());
        Assert.IsFalse(await db.Documents.AnyAsync(d => d.CaseId == operation.Id));
        var currentVersion = await db.Cases.AsNoTracking().Where(c => c.Id == operation.Id).Select(c => c.Version).SingleAsync();
        using (var handed = await client.PostAsJsonAsync(path + "/transit/handoff", new { expectedCaseVersion = currentVersion }))
            Assert.AreEqual(HttpStatusCode.OK, handed.StatusCode, await handed.Content.ReadAsStringAsync());
        Assert.AreEqual("COMPLETED", (await db.CaseStages.AsNoTracking().SingleAsync(x => x.Id == transit.Id)).Status);
        Assert.AreEqual("READY", (await db.CaseStages.AsNoTracking().SingleAsync(x => x.Id == destination.Id)).Status);
        Assert.AreEqual(destinationActor, (await db.StageAssignments.SingleAsync(a => a.CaseStageId == destination.Id && a.ReleasedAtUtc == null)).UserId);
        Assert.IsTrue(await db.CaseTasks.AnyAsync(t => t.CaseStageId == destination.Id && t.RuleCode != null));
        Assert.AreEqual("COMPLETED", (await TaskRow("TRANSIT_2027_DESTINATION_HANDOVER")).Status);
        Assert.AreEqual("PENDING", (await TaskRow("TRANSIT_2027_ARRIVAL_NOTICE")).Status);
        Assert.AreEqual("DRAFT", (await db.ItineraryLegs.AsNoTracking().SingleAsync(x => x.Id == road.Id)).Status);
        Assert.IsNull((await db.ItineraryLegs.AsNoTracking().SingleAsync(x => x.Id == road.Id)).ActualDepartureAtUtc);
        Assert.AreEqual(0, await db.StageAssignments.CountAsync(x => x.CaseStageId == transit.Id && x.ReleasedAtUtc == null));
        using (var retry = await client.PostAsJsonAsync(path + "/transit/handoff", new { expectedCaseVersion = currentVersion }))
            Assert.AreEqual(HttpStatusCode.OK, retry.StatusCode, await retry.Content.ReadAsStringAsync());
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(x => x.CaseId == operation.Id && x.ActionCode == "operations.transit.destination.transferred"));
    }

    private sealed class EligibleReceiver(Guid receiver) : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(userId == receiver);
    }

    private sealed class PricingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.AreEqual(HttpMethod.Patch, request.Method);
            Assert.IsNull(request.Headers.Authorization);
            Assert.AreEqual(new string('q', 64), request.Headers.GetValues("X-Dhole-Operations-Schedule-Key").Single());
            var id = Guid.Parse(request.RequestUri!.Segments[^2].TrimEnd('/'));
            var input = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new {
                id, version = input.GetProperty("expectedVersion").GetInt64() + 1,
                cutoff = input.GetProperty("cutoff").GetString(), etd = input.GetProperty("etd").GetString()
            }) };
        }
    }

    internal sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Actor"], out var actor) || !Guid.TryParse(Request.Headers["X-Company"], out var company))
                return Task.FromResult(AuthenticateResult.Fail("Missing test actor"));
            var claims = new List<Claim> { new Claim("sub", actor.ToString()), new Claim("company_id", company.ToString()),
                new Claim("scope", Request.Headers["X-Scopes"].ToString()), new Claim("role", "Operativo") };
            if (Guid.TryParse(Request.Headers["X-Impersonator"], out var impersonator))
            {
                claims.Add(new Claim("impersonation", "true"));
                claims.Add(new Claim("impersonator_user_id", impersonator.ToString()));
                claims.Add(new Claim("impersonated_user_id", actor.ToString()));
            }
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
}
