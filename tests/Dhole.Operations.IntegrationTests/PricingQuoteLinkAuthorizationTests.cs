using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class PricingQuoteLinkAuthorizationTests
{
    private static ClaimsPrincipal User(string role, params string[] scopes) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }
            .Concat(scopes.Select(scope => new Claim("scope", scope))), "test"));

    [TestMethod]
    [DataRow("Operations")]
    [DataRow("Operativo")]
    [DataRow("Administrador")]
    public void LegacyOrExplicitGrantsDoNotAuthorizeNonPricing(string role) =>
        Assert.IsFalse(OperationsCaseAccess.CanLinkQuote(User(role, "operations.pricing.quote.link", "pricing.idtra.link")));

    [TestMethod]
    public void PricingNeedsBothScopes() {
        Assert.IsFalse(OperationsCaseAccess.CanLinkQuote(User("Pricing", "operations.pricing.quote.link")));
        Assert.IsTrue(OperationsCaseAccess.CanLinkQuote(User("Pricing", "operations.pricing.quote.link", "pricing.idtra.link")));
    }

    [TestMethod]
    public void SuperAdminRemainsAuthorized() =>
        Assert.IsTrue(OperationsCaseAccess.CanLinkQuote(User("SuperAdmin")));
}
