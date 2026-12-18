using System.Security.Claims;
using Dhole.Operations.Api.Security;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCancellationAuthorizationTests
{
    private static ClaimsPrincipal Actor(string role, bool grant = true) => new(new ClaimsIdentity([
        new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()),
        new Claim("role", role),
        new Claim("scope", grant ? "operations.cases.cancel" : "operations.case.edit-all")
    ], "test"));

    [TestMethod]
    [DataRow("SuperAdmin")]
    [DataRow("SuperUsuario")]
    [DataRow("Jefe Operaciones")]
    [DataRow("Jefe de Operaciones")]
    [DataRow("Supervisor Operativo")]
    [DataRow("Supervisor Operaciones")]
    public void AuthorizedRoleCanCancel(string role) => Assert.IsTrue(OperationsCaseAccess.CanCancelCase(Actor(role)));

    [TestMethod]
    [DataRow("Pricing")]
    [DataRow("Operativo")]
    [DataRow("Supervisor Origen")]
    [DataRow("Gerente Logistica")]
    [DataRow("Administrador")]
    public void OtherRolesCannotCancelEvenWithScope(string role) => Assert.IsFalse(OperationsCaseAccess.CanCancelCase(Actor(role)));

    [TestMethod]
    public void LeadershipNeedsExplicitScope() => Assert.IsFalse(OperationsCaseAccess.CanCancelCase(Actor("Supervisor Operativo", false)));
}
