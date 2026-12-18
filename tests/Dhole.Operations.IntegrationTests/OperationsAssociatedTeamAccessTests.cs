using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsAssociatedTeamAccessTests
{
    private static ClaimsPrincipal User(Guid id, Guid company, string scopes = "operations.case.read operations.case.edit-general operations.assignment.manage") =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id.ToString()),
            new Claim("company_id", company.ToString()), new Claim("scope", scopes) }, "test"));

    private sealed class Eligible(params Guid[] users) : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(users.Contains(userId));
    }

    [TestMethod]
    public async Task TeamPoolSelectsEligibleAvailableOperatorAndRetainsManualTeamOnRouteChange()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var actor = Guid.NewGuid(); var available = Guid.NewGuid(); var unavailable = Guid.NewGuid();
        var team = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Manual-" + Guid.NewGuid(), IsActive = true };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = actor,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL",
            OriginCountryCode = "CN", DestinationCountryCode = "CR", Status = "ACTIVE", CreatedBy = actor };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, DepartmentCode = "COORDINACION_ORIGEN", Status = "IN_PROGRESS" };
        db.AddRange(team, operation, stage,
            new OperationsTeamMember { Team = team, TeamId = team.Id, UserId = available, IsAvailable = true, CapacityPoints = 10 },
            new OperationsTeamMember { Team = team, TeamId = team.Id, UserId = unavailable, IsAvailable = false, CapacityPoints = 100 });
        await db.SaveChangesAsync();
        var eligibility = new Eligible(available, unavailable);
        Assert.AreEqual(available, await OperationsRouteEditCoordinator.SelectTeamOperatorAsync(db, operation, team.Id, eligibility, default));
        Assert.IsNull(await OperationsRouteEditCoordinator.AssignExplicitAsync(db, operation, stage, actor, team.Id, null, true, eligibility, default));
        await db.SaveChangesAsync();
        Assert.AreEqual(team.Id, stage.TeamId);
        Assert.IsNull(await OperationsRouteEditCoordinator.ReconcileAsync(db, operation, stage, actor, "CR", true, null, null, true, eligibility, default));
        await db.SaveChangesAsync();
        Assert.AreEqual(team.Id, stage.TeamId);
        Assert.AreEqual(available, await db.StageAssignments.Where(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null).Select(x => x.UserId).SingleAsync());
        await tx.RollbackAsync();
    }

    [TestMethod]
    public async Task SupportingTeamVisibilityRequiresCurrentCompanyMembershipAndCannotEditPrimaryStage()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid(); var primaryUser = Guid.NewGuid(); var supportUser = Guid.NewGuid(); var unrelated = Guid.NewGuid();
        var primary = new OperationsTeam { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Primary-" + Guid.NewGuid() };
        var support = new OperationsTeam { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = "Support-" + Guid.NewGuid() };
        var operation = new OperationsCase { CompanyId = company, AccountId = Guid.NewGuid(), ExecutiveUserId = primaryUser,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "ACTIVE", CreatedBy = primaryUser };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = primary.Id, DepartmentCode = "TRANSITO", Status = "IN_PROGRESS" };
        var assigned = new OperationsStageAssignment { CaseStage = stage, CaseStageId = stage.Id, TeamId = primary.Id, UserId = primaryUser,
            AssignedBy = primaryUser, AssignedPoints = 1m };
        var association = new OperationsCaseTeamAssociation { Case = operation, CaseId = operation.Id, Team = support, TeamId = support.Id,
            UserId = supportUser, AssignedBy = primaryUser };
        db.AddRange(primary, support, operation, stage, assigned, association,
            new OperationsTeamMember { Team = primary, TeamId = primary.Id, UserId = primaryUser },
            new OperationsTeamMember { Team = support, TeamId = support.Id, UserId = supportUser },
            new OperationsTeamMember { Team = support, TeamId = support.Id, UserId = unrelated });
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        Assert.IsTrue(await access.CanReadAsync(operation.Id, User(supportUser, company), CancellationToken.None));
        Assert.IsFalse(await access.CanReadAsync(operation.Id, User(unrelated, company), CancellationToken.None));
        Assert.IsFalse(await access.CanReadAsync(operation.Id, User(supportUser, Guid.NewGuid()), CancellationToken.None));
        Assert.IsFalse(await access.CanEditAssignedStageAsync(stage.Id, User(supportUser, company), CancellationToken.None));
        Assert.IsFalse(await access.CanEditGeneralCaseAsync(operation.Id, User(supportUser, company), CancellationToken.None));
        Assert.IsTrue(await access.CanEditGeneralCaseAsync(operation.Id, User(primaryUser, company), CancellationToken.None));
        Assert.IsFalse(await access.CanEditGeneralCaseAsync(operation.Id, User(primaryUser, company, "operations.case.read"), CancellationToken.None));
        Assert.IsTrue(await access.FilterVisibleCases(db.Cases.Where(c => c.Id == operation.Id), User(supportUser, company), company, support.Id).AnyAsync());
        Assert.IsFalse(await access.FilterVisibleCases(db.Cases.Where(c => c.Id == operation.Id), User(supportUser, company), company, department: "TRANSITO").AnyAsync());
        association.ReleasedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.IsFalse(await access.CanReadAsync(operation.Id, User(supportUser, company), CancellationToken.None));
        await tx.RollbackAsync();
    }
    [TestMethod]
    public async Task SupersededItineraryHistoryDoesNotBlockReplacementSequence()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var user = Guid.NewGuid();
        var operation = new OperationsCase { CompanyId = Guid.NewGuid(), AccountId = Guid.NewGuid(), ExecutiveUserId = user,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA", ModalityCode = "FCL", Status = "ACTIVE", CreatedBy = user };
        var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, DepartmentCode = "TRANSITO", Status = "READY" };
        OperationsItineraryLeg Leg(string status) => new() { CaseId = operation.Id, PlanRequestId = Guid.NewGuid(),
            Sequence = 1, TransitStageId = stage.Id, TransportCode = "MARITIME", Status = status, CreatedBy = user,
            FromLocationId = Guid.NewGuid(), ToLocationId = Guid.NewGuid(), FromLabel = "From", ToLabel = "To",
            FromCountryCode = "US", ToCountryCode = "PA" };
        var original = Leg("DRAFT");
        db.AddRange(operation, stage, original);
        await db.SaveChangesAsync();
        original.Status = "CANCELLED";
        original.Version++;
        await db.SaveChangesAsync();
        db.ItineraryLegs.Add(Leg("DRAFT"));
        await db.SaveChangesAsync();
        Assert.AreEqual(2, await db.ItineraryLegs.CountAsync(l => l.CaseId == operation.Id && l.Sequence == 1));
        Assert.AreEqual(1, await db.ItineraryLegs.CountAsync(l => l.CaseId == operation.Id && l.Status != "CANCELLED"));
        await tx.RollbackAsync();
    }
}
