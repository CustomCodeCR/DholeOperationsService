using System.Security.Claims;
using Dhole.Operations.Api.Authorization;
using Microsoft.AspNetCore.Http;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class RouteCatalogAuthorizationTests
{
    [TestMethod]
    [DataRow(true, true, true, "operations", "dhole-route-discovery", "", true)]
    [DataRow(false, true, true, "operations", "dhole-route-discovery", "", false)]
    [DataRow(true, false, true, "operations", "dhole-route-discovery", "", false)]
    [DataRow(true, true, false, "operations", "dhole-route-discovery", "", false)]
    [DataRow(true, true, true, "auth", "dhole-route-discovery", "", false)]
    [DataRow(true, true, true, "operations", "other-service", "", false)]
    [DataRow(true, true, true, "operations", "", "", false)]
    [DataRow(true, true, true, "operations", "dhole-route-discovery", "session_id", false)]
    [DataRow(true, true, true, "operations", "dhole-route-discovery", "sid", false)]
    [DataRow(true, true, true, "operations", "dhole-route-discovery", "impersonation", false)]
    public void RequiresDedicatedMachineCapability(bool authenticated, bool machine, bool exactScope,
        string target, string source, string extraClaim, bool expected)
    {
        var claims = new List<Claim>
        {
            new("sub", machine ? "31b0f3f4-9187-4667-b85c-b871ce6399ab" : Guid.NewGuid().ToString()),
            new("scope", exactScope ? RouteCatalogAuthorization.Scope : "integrations.thirdparty.manage * dhole.operations.internal.*"),
            new("integration_target", target),
            new("integration_source", source)
        };
        if (extraClaim.Length > 0) claims.Add(new(extraClaim, "true"));
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticated ? "jwt" : null)) };
        Assert.AreEqual(expected, RouteCatalogAuthorization.Allows(http));
    }

    [TestMethod]
    public void AcceptsMappedSubjectButRejectsConflictingIdentityClaims()
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "31b0f3f4-9187-4667-b85c-b871ce6399ab"),
            new("scp", RouteCatalogAuthorization.Scope),
            new("integration_target", "operations"),
            new("integration_source", "dhole-route-discovery")
        };
        var identity = new ClaimsIdentity(claims, "jwt");
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        Assert.IsTrue(RouteCatalogAuthorization.Allows(http));
        identity.AddClaim(new Claim("user_id", Guid.NewGuid().ToString()));
        Assert.IsFalse(RouteCatalogAuthorization.Allows(http));
    }
}
