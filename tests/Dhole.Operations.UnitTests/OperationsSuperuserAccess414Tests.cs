using System.Security.Claims;
using Dhole.Operations.Api.Security;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsSuperuserAccess414Tests
{
    [TestMethod]
    public void SuperusuarioInRawJwtRoleClaimHasReadAllScopes()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("roles", "SuperUsuario")
        ], "test"));

        Assert.IsTrue(OperationsCaseAccess.IsSystemAdministrator(principal));
        Assert.IsTrue(OperationsCaseAccess.HasScope(principal, "operations.case.read"));
        Assert.IsTrue(OperationsCaseAccess.HasScope(principal, "operations.origin.read"));
    }

    [TestMethod]
    public void ApertureReviewAuthorityRequiresScopeAndAssignedOrExplicitLeadership()
    {
        Assert.IsFalse(Dhole.Operations.Api.Endpoints.OperationsTeamValidationEndpoints.MayDecide(false, true, true, true));
        Assert.IsFalse(Dhole.Operations.Api.Endpoints.OperationsTeamValidationEndpoints.MayDecide(true, false, false, false));
        Assert.IsTrue(Dhole.Operations.Api.Endpoints.OperationsTeamValidationEndpoints.MayDecide(true, true, false, false));
        Assert.IsTrue(Dhole.Operations.Api.Endpoints.OperationsTeamValidationEndpoints.MayDecide(true, false, true, false));
        Assert.IsTrue(Dhole.Operations.Api.Endpoints.OperationsTeamValidationEndpoints.MayDecide(true, false, false, true));
    }

    [TestMethod]
    public void AdminCanInspectUnstartedDepartmentWithoutGrantingWorkflowWrites()
    {
        Assert.AreEqual("READ_ONLY", Dhole.Operations.Api.Endpoints.OperationsCaseWorkspaceEndpoints.DepartmentNavigationLevel(true, false, false));
        Assert.AreEqual("LOCKED", Dhole.Operations.Api.Endpoints.OperationsCaseWorkspaceEndpoints.DepartmentNavigationLevel(false, false, false));
        Assert.AreEqual("READ_ONLY", Dhole.Operations.Api.Endpoints.OperationsCaseWorkspaceEndpoints.DepartmentNavigationLevel(false, true, false));
        Assert.AreEqual("EDITABLE", Dhole.Operations.Api.Endpoints.OperationsCaseWorkspaceEndpoints.DepartmentNavigationLevel(true, true, true));
    }

    [TestMethod]
    public void NormalUserDoesNotInheritAdministrativeScopes()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
            new Claim("roles", "Operador Logístico"),
            new Claim("scope", "operations.case.read")
        ], "test"));

        Assert.IsFalse(OperationsCaseAccess.IsSystemAdministrator(principal));
        Assert.IsTrue(OperationsCaseAccess.HasScope(principal, "operations.case.read"));
        Assert.IsFalse(OperationsCaseAccess.HasScope(principal, "operations.finance.manage"));
    }
}
