using System.Security.Claims;
using Dhole.Operations.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsStageAccessPostgresTests
{
    private static ClaimsPrincipal User(Guid userId, Guid companyId, string scopes = "operations.case.read operations.origin.update") =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("company_id", companyId.ToString()),
            new Claim("scope", scopes)
        }, "integration-test"));



    [TestMethod]
    [DataRow("COORDINACION_ORIGEN", "operations.origin.read operations.origin.update")]
    [DataRow("TRANSITO", "operations.transit.read operations.transit.update")]
    [DataRow("COSTA_RICA", "operations.destination.read operations.destination.update operations.destination.cr")]
    [DataRow("PANAMA", "operations.destination.read operations.destination.update operations.destination.pa")]
    [DataRow("DESTINO_CR", "operations.destination.read operations.destination.update operations.destination.regional-cr")]
    public async Task AssignedOperationalPlannerNeedsNoAdminGrant(string department, string stageScopes)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid(); var company = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = department, Name = "QA plan " + Guid.NewGuid() };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "QA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "LCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
            DepartmentCode = department, Status = "READY" };
        var assignment = new OperationsStageAssignment { CaseStage = stage, CaseStageId = stage.Id, TeamId = team.Id,
            UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(team, operation, stage, assignment, new OperationsTeamMember { UserId = actor, Team = team, TeamId = team.Id });
        await db.SaveChangesAsync();
        var claims = "operations.case.read dhole.operations.workflow.prepare dhole.operations.itinerary.save-draft " + stageScopes;
        var http = new DefaultHttpContext { User = User(actor, company, claims) };
        Assert.IsTrue(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, CancellationToken.None));
        http.User = User(actor, Guid.NewGuid(), claims);
        Assert.IsFalse(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, CancellationToken.None));
        http.User = User(actor, company, claims);
        assignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.IsFalse(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, CancellationToken.None));
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task GlobalCaseReaderAssignedOnlyToTransitCannotReadOriginStage()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origin-" + Guid.NewGuid() };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit-" + Guid.NewGuid() };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL",
            Status = "APERTURA_VALIDADA", CreatedBy = actor };
        var origin = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = originTeam.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "COMPLETED" };
        var transit = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = transitTeam.Id,
            DepartmentCode = "TRANSITO", Status = "READY" };
        var member = new OperationsTeamMember { UserId = actor, Team = transitTeam, TeamId = transitTeam.Id };
        var assignment = new OperationsStageAssignment { CaseStage = transit, CaseStageId = transit.Id,
            TeamId = transitTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(operation, originTeam, transitTeam, origin, transit, member, assignment);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        var user = User(actor, company, "operations.case.read operations.case.read-all operations.origin.read operations.transit.read");
        var ct = CancellationToken.None;
        Assert.IsTrue(await access.CanReadAsync(operation.Id, user, ct));
        Assert.IsTrue(await access.CanReadTrackingStageAsync(operation.Id, "TRANSITO", user, ct));
        Assert.IsFalse(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", user, ct));
        // Being the case executive/creator (without read-all) must not leak an
        // unrelated department's tracking history through the case-list authorization.
        var ordinary = User(actor, company, "operations.case.read operations.origin.read operations.transit.read");
        Assert.IsTrue(await access.CanReadAsync(operation.Id, ordinary, ct));
        Assert.IsTrue(await access.CanReadTrackingStageAsync(operation.Id, "TRANSITO", ordinary, ct));
        Assert.IsFalse(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", ordinary, ct));
        Assert.IsTrue(await access.CanReadStageInstanceAsync(operation.Id, transit.Id, user, ct));
        Assert.IsFalse(await access.CanReadStageInstanceAsync(operation.Id, origin.Id, user, ct));
        Assert.IsFalse(await access.CanReadStageInstanceAsync(Guid.NewGuid(), transit.Id, user, ct));
        Assert.IsFalse(await access.CanReadStageInstanceAsync(operation.Id, transit.Id, User(actor, Guid.NewGuid()), ct));
        var noteUser = new DefaultHttpContext { User = User(actor, company,
            "operations.case.read operations.case.read-all operations.internal-note.read operations.internal-note.create dhole.operations.collaboration.create-note operations.transit.update") };
        var teams = await OperationsCollaborationEndpoints.Permissions(operation.Id, noteUser, access, db, ct);
        var notes = await OperationsCollaborationEndpoints.NoteStagesAsync(operation.Id, noteUser, access, db, teams, ct);
        Assert.HasCount(1, notes);
        Assert.AreEqual(transit.Id, notes[0].StageId);
        Assert.IsTrue(notes[0].CanCreate);
        var originNote = new OperationsInternalNote { CaseId = operation.Id, CaseStageId = origin.Id, OwnerTeamId = originTeam.Id, CreatedBy = actor, Body = "private" };
        var transitNote = new OperationsInternalNote { CaseId = operation.Id, CaseStageId = transit.Id, OwnerTeamId = transitTeam.Id, CreatedBy = actor, Body = "private" };
        db.AddRange(originNote, transitNote);
        await db.SaveChangesAsync();
        Assert.IsFalse(await OperationsCollaborationEndpoints.CanAccessNoteAsync(originNote.Id, null, false, noteUser, access, db, ct));
        Assert.IsTrue(await OperationsCollaborationEndpoints.CanAccessNoteAsync(transitNote.Id, null, false, noteUser, access, db, ct));
        var http = new DefaultHttpContext { User = user };
        Assert.IsFalse(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct));
        http.User = User(actor, company, "operations.case.read operations.case.read-all operations.transit.read operations.transit.update dhole.operations.itinerary.save-draft dhole.operations.workflow.prepare");
        Assert.IsTrue(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct),
            "An assigned Transit operator may plan the shared route without access to Origin or Destination.");
        Assert.IsFalse(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", http.User, ct));
        transit.Status = "PENDING";
        await db.SaveChangesAsync();
        Assert.IsTrue(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct), "Planning must not wait for execution.");
        transit.Status = "READY";
        await db.SaveChangesAsync();
        http.User = User(actor, company, "operations.case.read operations.case.read-all operations.origin.read operations.origin.update operations.itinerary.configure");
        Assert.IsFalse(await OperationsWorkflow2027Endpoints.CanPlanAsync(http, db, operation, ct),
            "A scope without an active owning assignment cannot grant route planning.");
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task ExplicitGlobalCaseReadDoesNotRequireTeamOrGrantWrites()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var foreignCompany = Guid.NewGuid();
        OperationsCase MakeCase(Guid owner, string modality) => new()
        {
            CompanyId = owner, AccountId = Guid.NewGuid(), ExecutiveUserId = Guid.NewGuid(),
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = modality, Status = "APERTURA_VALIDADA", CreatedBy = Guid.NewGuid()
        };
        var assigned = MakeCase(company, "FCL");
        var unassigned = MakeCase(company, "LCL");
        var foreign = MakeCase(foreignCompany, "FCL");
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "APERTURAS", Name = "Read-" + Guid.NewGuid() };
        var stage = new OperationsCaseStage { Case = assigned, CaseId = assigned.Id, TeamId = team.Id,
            DepartmentCode = "APERTURAS", Status = "READY" };
        db.AddRange(assigned, unassigned, foreign, team, stage);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        var ct = CancellationToken.None;
        var user = User(actor, company, "operations.case.read operations.case.read-all");
        var ids = new[] { assigned.Id, unassigned.Id, foreign.Id };
        var query = db.Cases.Where(c => ids.Contains(c.Id));
        CollectionAssert.AreEquivalent(new[] { assigned.Id, unassigned.Id },
            await access.FilterVisibleCases(query, user, company).Select(c => c.Id).ToArrayAsync(ct));
        CollectionAssert.AreEqual(new[] { assigned.Id },
            await access.FilterVisibleCases(query, user, company, teamId: team.Id, department: "APERTURAS").Select(c => c.Id).ToArrayAsync(ct));
        CollectionAssert.AreEquivalent(new[] { assigned.Id, unassigned.Id },
            await access.AccessibleCaseIdsAsync(ids, user, ct));
        Assert.IsTrue(await access.CanReadAsync(unassigned.Id, user, ct));
        // The same signed read-only reader must be able to load each of the four
        // mandatory navigation projections without grants derived from team membership.
        foreach (var endpointScope in new[] { "dhole.operations.cases.view-detail",
                     "dhole.operations.cases.view-tabs", "dhole.operations.cases.view-tabs-v2",
                     "dhole.operations.cases.view-workspace" })
        {
            Assert.IsTrue(await access.CanReadCaseNavigationAsync(unassigned.Id, user, endpointScope, ct));
            Assert.IsTrue(await access.CanReadCaseNavigationAsync(assigned.Id, user, endpointScope, ct));
            Assert.IsFalse(await access.CanReadCaseNavigationAsync(foreign.Id, user, endpointScope, ct));
            Assert.IsFalse(await access.CanReadCaseNavigationAsync(assigned.Id,
                User(actor, company, "operations.case.read"), endpointScope, ct));
            Assert.IsFalse(await access.CanReadCaseNavigationAsync(assigned.Id,
                User(actor, company, "operations.case.read-all"), endpointScope, ct));
        }
        foreach (var unrelatedScope in new[] { "dhole.operations.costs.view", "dhole.operations.documents.view",
                     "dhole.operations.origin.edit-progress" })
            Assert.IsFalse(await access.CanReadCaseNavigationAsync(assigned.Id, user, unrelatedScope, ct));

        Assert.IsFalse(await access.CanReadAsync(foreign.Id, user, ct));
        Assert.IsFalse(await access.FilterVisibleCases(query, user, null).AnyAsync(ct));
        Assert.IsFalse(await access.FilterVisibleCases(query, User(actor, company, "operations.case.read"), company).AnyAsync(ct));
        Assert.IsFalse(await access.FilterVisibleCases(query, User(actor, company, "operations.case.read-all"), company).AnyAsync(ct));
        Assert.IsFalse(await access.IsCaseLeadershipAsync(assigned.Id, user, ct));
        Assert.IsFalse(await access.CanEditGeneralCaseAsync(assigned.Id, user, ct));
        Assert.IsFalse(await access.CanEditGeneralCaseAsync(assigned.Id,
            User(actor, company, "operations.case.read operations.case.read-all operations.case.update"), ct));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(stage.Id, user, ct));
        Assert.IsFalse(await access.CanConfirmOriginDepartureAsync(stage.Id, user, ct));
        Assert.IsFalse(OperationsCaseAccess.CanCancelCase(user));
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task AutomaticOpeningChecklistRequiresTheCurrentAssignedReviewer()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "APERTURAS", Name = "Opening-" + Guid.NewGuid() };
        var member = new OperationsTeamMember { UserId = actor, Team = team, TeamId = team.Id };
        var otherMember = new OperationsTeamMember { UserId = other, Team = team, TeamId = team.Id };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = "LTL", Status = "PENDING_VALIDATION", ApertureType = "AUTOMATIC", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
            DepartmentCode = "APERTURAS", Status = "PENDING_VALIDATION" };
        var first = new OperationsApertureValidation { CaseStageId = stage.Id, TeamId = team.Id, UserId = actor, Slot = 1, AssignedBy = actor };
        var second = new OperationsApertureValidation { CaseStageId = stage.Id, TeamId = team.Id, UserId = other, Slot = 2, AssignedBy = actor };
        db.AddRange(team, member, otherMember, operation, stage, first, second);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        const string reviewScopes = "operations.case.read operations.aperture.validation.review dhole.operations.collaboration.complete-task";
        Assert.IsTrue(await access.CanEditAssignedStageAsync(stage.Id, User(actor, company, reviewScopes), CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(stage.Id, User(other, company, reviewScopes), CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(stage.Id, User(actor, company, "operations.case.read"), CancellationToken.None));
        db.TeamMembers.Remove(member);
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanEditAssignedStageAsync(stage.Id, User(actor, company, reviewScopes), CancellationToken.None));
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task StageEditRequiresCurrentTeamMembershipEvenWhenAnotherStageKeepsCaseVisible()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();

        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var originTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origin-" + Guid.NewGuid() };
        var transitTeam = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Transit-" + Guid.NewGuid() };
        var originMember = new OperationsTeamMember { UserId = actor, Team = originTeam, TeamId = originTeam.Id };
        var transitMember = new OperationsTeamMember { UserId = actor, Team = transitTeam, TeamId = transitTeam.Id };
        var operation = new OperationsCase
        {
            CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = "FCL", Status = "APERTURA_VALIDADA", CreatedBy = actor
        };
        var origin = new OperationsCaseStage { Case = operation, CaseId = operation.Id,
            TeamId = originTeam.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "READY" };
        var transit = new OperationsCaseStage { Case = operation, CaseId = operation.Id,
            TeamId = transitTeam.Id, DepartmentCode = "TRANSITO", Status = "READY" };
        var originAssignment = new OperationsStageAssignment { CaseStage = origin, CaseStageId = origin.Id,
            TeamId = originTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        var transitAssignment = new OperationsStageAssignment { CaseStage = transit, CaseStageId = transit.Id,
            TeamId = transitTeam.Id, UserId = actor, AssignedBy = actor, AssignedPoints = 1m };
        db.AddRange(originTeam, transitTeam, originMember, transitMember, operation, origin, transit, originAssignment, transitAssignment);
        await db.SaveChangesAsync();

        var access = new OperationsCaseAccess(db);
        var user = User(actor, company);
        Assert.IsTrue(await access.CanEditAssignedStageAsync(origin.Id, user, CancellationToken.None));
        const string departureScopes = "operations.case.read operations.origin.departure.confirm";
        Assert.IsTrue(await access.CanConfirmOriginDepartureAsync(origin.Id, User(actor, company, departureScopes), CancellationToken.None));
        Assert.IsFalse(await access.CanConfirmOriginDepartureAsync(origin.Id, user, CancellationToken.None));
        Assert.IsFalse(await access.CanConfirmOriginDepartureAsync(origin.Id, User(actor, Guid.NewGuid(), departureScopes), CancellationToken.None));
        Assert.IsFalse(await access.CanConfirmOriginDepartureAsync(transit.Id, User(actor, company, departureScopes), CancellationToken.None));
        var context = new DefaultHttpContext { User = User(actor, company, "operations.case.read operations.internal-note.read operations.internal-note.create dhole.operations.collaboration.create-note") };
        var permissions = await OperationsCollaborationEndpoints.Permissions(operation.Id, context, access, db, CancellationToken.None);
        Assert.IsTrue(permissions.Single(t => t.Id == originTeam.Id).CanCreateNote, "Assigned operator can post an internal note.");
        Assert.IsFalse(permissions.Single(t => t.Id == originTeam.Id).CanNote, "Posting does not grant private attachment access.");
        var noteStages = await OperationsCollaborationEndpoints.NoteStagesAsync(operation.Id, context, access, db, permissions, CancellationToken.None);
        Assert.IsTrue(noteStages.Any(s => s.StageId == origin.Id && s.TeamId == originTeam.Id && s.CanCreate));
        Assert.IsTrue(noteStages.Any(s => s.StageId == transit.Id && s.TeamId == transitTeam.Id && s.CanCreate));
        Assert.IsFalse(await access.CanAccessLegacyOriginNotesAsync(operation.Id, user, CancellationToken.None),
            "An assigned operator must not read leadership-only Origin notes.");
        originMember.RoleCode = OperationsTeamResponsibility.OriginSupervisor;
        originMember.IsSupervisor = true;
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanAccessLegacyOriginNotesAsync(operation.Id, user, CancellationToken.None));
        Assert.IsFalse(await access.CanAccessLegacyOriginNotesAsync(operation.Id, User(actor, Guid.NewGuid()), CancellationToken.None));
        originMember.RoleCode = OperationsTeamResponsibility.Operator;
        originMember.IsSupervisor = false;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, User(actor, Guid.NewGuid()), CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, User(actor, company, "operations.origin.update"), CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(Guid.NewGuid(), user, CancellationToken.None));

        originTeam.IsActive = false;
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanReadAsync(operation.Id, user, CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, user, CancellationToken.None));

        originTeam.IsActive = true;
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanEditAssignedStageAsync(origin.Id, user, CancellationToken.None));

        // A completed stage cannot become editable solely because an old assignment survives.
        origin.Status = "COMPLETED";
        originAssignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, user, CancellationToken.None));
        Assert.IsTrue(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", user, CancellationToken.None));
        var admin = User(actor, company);
        ((ClaimsIdentity)admin.Identity!).AddClaim(new Claim(ClaimTypes.Role, "SuperAdmin"));
        Assert.IsTrue(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", admin, CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, admin, CancellationToken.None));
        Assert.IsFalse(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", User(actor, Guid.NewGuid()), CancellationToken.None));
        originTeam.IsActive = false;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanReadTrackingStageAsync(operation.Id, "COORDINACION_ORIGEN", user, CancellationToken.None));
        originTeam.IsActive = true;
        origin.Status = "READY";
        originAssignment.ReleasedAtUtc = null;
        await db.SaveChangesAsync();

        db.TeamMembers.Remove(originMember);
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanReadAsync(operation.Id, user, CancellationToken.None),
            "The transit assignment still grants legitimate access to the IDTRA.");
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id, user, CancellationToken.None),
            "Revoked membership must defeat the stale origin assignment.");

        Assert.IsFalse(await access.CanConfirmOriginDepartureAsync(origin.Id, User(actor, company, departureScopes), CancellationToken.None));
        await tx.RollbackAsync();
    }
    [TestMethod]
    public async Task CollaborationCatalogIncludesFutureTeamsWithoutExpandingCaseOrTenantAccess()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var opening = new OperationsTeam { CompanyId = company, DepartmentCode = "APERTURAS", Name = "Aperturas" };
        var future = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Origen" };
        var disabled = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Disabled", IsActive = false };
        var foreign = new OperationsTeam { CompanyId = Guid.NewGuid(), DepartmentCode = "TRANSITO", Name = "Foreign" };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "APERTURA_VALIDADA", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = opening.Id, DepartmentCode = "APERTURAS", Status = "READY" };
        var member = new OperationsTeamMember { UserId = actor, Team = opening, TeamId = opening.Id, IsSupervisor = true, RoleCode = OperationsTeamResponsibility.LogisticsManager };
        db.AddRange(opening, future, disabled, foreign, operation, stage, member);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        var http = new DefaultHttpContext { User = User(actor,company,"operations.case.read operations.case.read-all") };
        var catalog = await OperationsCollaborationEndpoints.Permissions(operation.Id,http,access,db,CancellationToken.None);
        CollectionAssert.AreEquivalent(new[] {opening.Id,future.Id},catalog.Select(t => t.Id).ToArray());
        var origin = catalog.Single(t => t.Id == future.Id);
        Assert.IsTrue(origin.CanManage && origin.CanNote && origin.CanFollow);
        Assert.IsEmpty(origin.StageIds);
        var task = new OperationsCaseTask { CaseId = operation.Id, OwnerTeamId = future.Id, Title = "Future team task", CreatedBy = actor };
        db.CaseTasks.Add(task); await db.SaveChangesAsync();
        Assert.IsNull(task.CaseStageId);
        Assert.AreEqual(1,await db.CaseStages.CountAsync(t => t.CaseId == operation.Id));
        http.User = User(actor,Guid.NewGuid(),"operations.case.read operations.case.read-all");
        Assert.IsEmpty(await OperationsCollaborationEndpoints.Permissions(operation.Id,http,access,db,CancellationToken.None));
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task CostLeadershipAccessDoesNotRequireStageButRequiresActiveCompanyResponsibility()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var actor = Guid.NewGuid(); var company = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "APERTURAS", Name = "Cost-lead-" + Guid.NewGuid() };
        var member = new OperationsTeamMember { UserId = actor, Team = team, TeamId = team.Id,
            RoleCode = OperationsTeamResponsibility.LogisticsManager, IsSupervisor = true };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL",
            Status = "APERTURA_VALIDADA", CreatedBy = actor };
        db.AddRange(team, member, operation); await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        const string scopes = "operations.case.read operations.case.read-all operations.cost.read operations.cost.validate";
        var user = User(actor, company, scopes);
        var ct = CancellationToken.None;
        Assert.IsTrue(await access.CanValidateAllCostsAsync(operation.Id, user, ct));
        Assert.IsFalse(await db.CaseStages.AnyAsync(s => s.CaseId == operation.Id));
        member.RoleCode = OperationsTeamResponsibility.OperationsHead;
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanValidateAllCostsAsync(operation.Id, user, ct));
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, User(actor, Guid.NewGuid(), scopes), ct));
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, User(actor, company, "operations.case.read operations.case.read-all operations.cost.read"), ct));
        member.RoleCode = OperationsTeamResponsibility.Operator;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, user, ct));
        member.RoleCode = OperationsTeamResponsibility.OriginSupervisor;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, user, ct));
        member.RoleCode = OperationsTeamResponsibility.OperationsHead; team.IsActive = false;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, user, ct));
        var admin = User(actor, company);
        ((ClaimsIdentity)admin.Identity!).AddClaim(new Claim(ClaimTypes.Role, "SuperAdmin"));
        Assert.IsTrue(await access.CanValidateAllCostsAsync(operation.Id, admin, ct));
        operation.Status = "COMPLETED"; await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanValidateAllCostsAsync(operation.Id, admin, ct));
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task RoadDocumentPreparationUsesRealAuthorizedOwnerBeforeDocumentationStageExists()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Road-origin-" + Guid.NewGuid() };
        var member = new OperationsTeamMember { UserId = actor, Team = team, TeamId = team.Id, IsSupervisor = true };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FTL", Status = "APERTURA_VALIDADA", CreatedBy = actor };
        var origin = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
            DepartmentCode = "COORDINACION_ORIGEN", Status = "READY" };
        db.AddRange(team, member, operation, origin); await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db); var ct = CancellationToken.None;
        const string scopes = "operations.case.read operations.document.upload";
        var user = User(actor, company, scopes);
        Assert.AreEqual(origin.Id, (await OperationsRoadDocumentAccess.EditOwnerAsync(operation.Id, user, access, db, ct))?.Id);
        Assert.IsTrue(await OperationsRoadDocumentAccess.CanReadAsync(operation.Id, user, access, db, ct));
        Assert.IsNull(await OperationsRoadDocumentAccess.EditOwnerAsync(operation.Id, User(actor, company), access, db, ct));
        Assert.IsNull(await OperationsRoadDocumentAccess.EditOwnerAsync(operation.Id, User(actor, Guid.NewGuid(), scopes), access, db, ct));
        var documentation = new OperationsCaseStage { Case = operation, CaseId = operation.Id, DepartmentCode = "DOCUMENTACION", Status = "READY" };
        db.Set<OperationsCaseStage>().Add(documentation); await db.SaveChangesAsync();
        Assert.AreEqual(origin.Id, (await OperationsRoadDocumentAccess.EditOwnerAsync(operation.Id, user, access, db, ct))?.Id,
            "An authorized active origin owner remains eligible even when a separate documentation stage exists.");
        var admin = User(actor, company);
        ((ClaimsIdentity)admin.Identity!).AddClaim(new Claim(ClaimTypes.Role, "SuperAdmin"));
        Assert.IsTrue(await OperationsRoadDocumentAccess.CanReadAsync(operation.Id, admin, access, db, ct));
        Assert.AreEqual(documentation.Id, (await OperationsRoadDocumentAccess.EditOwnerAsync(operation.Id, admin, access, db, ct))?.Id);
        await tx.RollbackAsync();
    }
    [TestMethod]
    public async Task DocumentaryMembershipIsTransversalWithoutGrantingOperationalAccess()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "DOCUMENTACION", Name = "Docs" };
        var member = new OperationsTeamMember { TeamId = team.Id, Team = team, UserId = actor };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = "FTL", Status = "ACTIVE", CreatedBy = actor };
        var origin = new OperationsCaseStage { Case = operation, CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "READY" };
        db.AddRange(team,member,operation,origin);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        var user = User(actor, company, "operations.case.read operations.document.manage");
        Assert.IsTrue(await access.CanReadDocumentAsync(operation.Id,user,CancellationToken.None));
        Assert.AreEqual(1, await access.FilterVisibleCases(db.Cases.Where(c => c.Id == operation.Id), user, company, team.Id, includeDocumentation: true).CountAsync());
        Assert.AreEqual(1, await access.FilterVisibleCases(db.Cases.Where(c => c.Id == operation.Id), user, company, includeDocumentation: true).CountAsync());
        Assert.IsTrue(await access.CanWorkDocumentationAsync(operation.Id,user,CancellationToken.None));
        Assert.IsFalse(await access.CanReadAsync(operation.Id,user,CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(origin.Id,user,CancellationToken.None));
        Assert.IsFalse(await access.CanReadDocumentAsync(operation.Id,User(actor,Guid.NewGuid(),"operations.case.read operations.document.manage"),CancellationToken.None));
        operation.Status = "COMPLETED";
        await db.SaveChangesAsync();
        Assert.IsTrue(await access.CanReadDocumentAsync(operation.Id,user,CancellationToken.None));
        Assert.IsFalse(await access.CanWorkDocumentationAsync(operation.Id,user,CancellationToken.None));
        team.IsActive = false;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanReadDocumentAsync(operation.Id,user,CancellationToken.None));
        await tx.RollbackAsync();
    }
}
