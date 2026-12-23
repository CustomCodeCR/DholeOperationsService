using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Endpoints;
using Microsoft.AspNetCore.Http;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsGlobalCaseAccessTests
{
    private static ClaimsPrincipal User(string role, Guid company, bool global = true) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim(ClaimTypes.Role, role), new Claim("company_id", company.ToString()),
            new Claim("scope", "operations.case.read operations.case.read-all operations.case.edit-general operations.assignment.manage operations.document.manage" +
                (global ? " operations.case.edit-all" : "")) }, "test"));

    [TestMethod]
    public void ProtectedOriginCorrectionRejectsGeneralEditorRoles()
    {
        var company = Guid.NewGuid();
        foreach (var role in new[] { "Jefe Operaciones", "Jefe de Operaciones", "SuperAdmin" })
            Assert.IsTrue(OperationsCaseAccess.HasTransferredOriginCorrectionRole(User(role, company)));
        foreach (var role in new[] { "Operativo", "Supervisor Operaciones", "Supervisor Operativo", "Gerente Logística", "Pricing" })
            Assert.IsFalse(OperationsCaseAccess.HasTransferredOriginCorrectionRole(User(role, company)));
        Assert.IsFalse(OperationsCaseAccess.HasTransferredOriginCorrectionRole(new ClaimsPrincipal()));
    }

    [TestMethod]
    public async Task LeadershipWithoutMembershipCanReadAndEditAcrossStagesButNotOtherCompaniesOrClosedCases()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>().UseNpgsql(connection!).Options);
        await db.Database.MigrateAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var company = Guid.NewGuid();
        var owner = Guid.NewGuid();
        OperationsCase Case(Guid org, string modality, string status = "ACTIVE") => new()
        {
            CompanyId = org, AccountId = Guid.NewGuid(), ExecutiveUserId = owner,
            Idtra = "IDTRA" + Guid.NewGuid().ToString("N")[..24], SeriesCode = "IDTRA",
            ModalityCode = modality, Status = status, CreatedBy = owner
        };
        var records = new List<(OperationsCase Case, OperationsCaseStage Stage)>();
        foreach (var (department, modality) in new[] { ("APERTURAS", "FCL"), ("COORDINACION_ORIGEN", "AIR"),
                     ("TRANSITO", "LCL"), ("PANAMA", "FTL"), ("COSTA_RICA", "LTL"), ("DESTINO_GT", "FTL"),
                     ("DOCUMENTACION", "FCL") })
        {
            var operation = Case(company, modality);
            var team = new OperationsTeam { CompanyId = company, DepartmentCode = department, Name = department + Guid.NewGuid() };
            var stage = new OperationsCaseStage { Case = operation, CaseId = operation.Id, TeamId = team.Id,
                DepartmentCode = department, Status = "IN_PROGRESS" };
            db.AddRange(operation, team, stage);
            records.Add((operation, stage));
        }
        var closed = Case(company, "FCL", "COMPLETED");
        var foreign = Case(Guid.NewGuid(), "FCL");
        db.AddRange(closed, foreign);
        await db.SaveChangesAsync();
        var access = new OperationsCaseAccess(db);
        var ct = CancellationToken.None;
        foreach (var role in new[] { "Jefe Operaciones", "Jefe de Operaciones", "Supervisor Operaciones", "Supervisor Operativo" })
        {
            var principal = User(role, company);
            Assert.IsFalse(OperationsCaseAccess.IsSystemAdministrator(principal));
            Assert.IsFalse(OperationsCaseAccess.HasScope(principal, "operations.case.delete"));
            Assert.IsFalse(OperationsCaseAccess.CanLinkQuote(principal));
            foreach (var (operation, stage) in records)
            {
                Assert.IsTrue(await access.CanReadAsync(operation.Id, principal, ct));
                Assert.IsTrue(await access.CanEditGeneralCaseAsync(operation.Id, principal, ct));
                Assert.IsTrue(await access.CanManageCaseTeamsAsync(operation.Id, principal, ct));
                Assert.IsTrue(await access.CanEditAssignedStageAsync(stage.Id, principal, ct));
                Assert.IsTrue(await access.CanWorkDocumentationAsync(operation.Id, principal, ct));
                var permissions = await OperationsCollaborationEndpoints.Permissions(operation.Id,new DefaultHttpContext { User = principal },access,db,ct);
                Assert.IsTrue(permissions.Any(t => t.Id == stage.TeamId && t.CanManage));
                Assert.IsTrue(await access.FilterVisibleCases(db.Cases.Where(c => c.Id == operation.Id),
                    principal, company, department: stage.DepartmentCode).AnyAsync(ct));
            }
            Assert.IsTrue(await access.CanReadAsync(closed.Id, principal, ct));
            Assert.IsFalse(await access.CanEditGeneralCaseAsync(closed.Id, principal, ct));
            Assert.IsFalse(await access.CanReadAsync(foreign.Id, principal, ct));
            Assert.IsEmpty(await OperationsCollaborationEndpoints.Permissions(foreign.Id,new DefaultHttpContext { User = principal },access,db,ct));
            Assert.IsFalse(await access.CanWorkDocumentationAsync(foreign.Id, principal, ct));
            var readOnlyLeadership = User(role, company, false);
            Assert.IsTrue(await access.CanReadAsync(records[0].Case.Id, readOnlyLeadership, ct));
            Assert.IsFalse(await access.IsCaseLeadershipAsync(records[0].Case.Id, readOnlyLeadership, ct));
            Assert.IsFalse(await access.CanEditGeneralCaseAsync(records[0].Case.Id, readOnlyLeadership, ct));
            Assert.IsFalse(await access.CanManageCaseTeamsAsync(records[0].Case.Id, readOnlyLeadership, ct));
            Assert.IsFalse(await access.CanReadAsync(foreign.Id, readOnlyLeadership, ct));
        }
        foreach (var role in new[] { "Operativo", "Supervisor Origen", "Pricing" })
        {
            var user = User(role, company);
            // Explicit read-all applies to every role; edit-all still needs signed leadership.
            Assert.IsTrue(await access.CanReadAsync(records[0].Case.Id, user, ct));
            Assert.IsFalse(await access.CanReadAsync(foreign.Id, user, ct));
            Assert.IsFalse(await access.IsCaseLeadershipAsync(records[0].Case.Id, user, ct));
            Assert.IsFalse(await access.CanEditGeneralCaseAsync(records[0].Case.Id, user, ct));
            Assert.IsFalse(await access.CanManageCaseTeamsAsync(records[0].Case.Id, user, ct));
            Assert.IsFalse(await access.CanWorkDocumentationAsync(records[0].Case.Id, user, ct));
            Assert.IsFalse(await access.CanEditAssignedStageAsync(records[0].Stage.Id, user, ct));
        }
        await tx.RollbackAsync(ct);
    }
}
