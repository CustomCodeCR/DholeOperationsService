using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Xunit;

namespace Dhole.Operations.IntegrationTests;

public sealed class PricingQuoteLinkAuthorizationTests
{
    private static ClaimsPrincipal User(string role, params string[] scopes) =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }
            .Concat(scopes.Select(scope => new Claim("scope", scope))), "test"));

    [Theory]
    [InlineData("Operations")]
    [InlineData("Operativo")]
    [InlineData("Administrador")]
    public void LegacyOrExplicitGrantsDoNotAuthorizeNonPricing(string role) =>
        Assert.False(OperationsCaseAccess.CanLinkQuote(User(role, "operations.pricing.quote.link", "pricing.idtra.link")));

    [Fact]
    public void PricingNeedsBothScopes() {
        Assert.False(OperationsCaseAccess.CanLinkQuote(User("Pricing", "operations.pricing.quote.link")));
        Assert.True(OperationsCaseAccess.CanLinkQuote(User("Pricing", "operations.pricing.quote.link", "pricing.idtra.link")));
    }

    [Fact]
    public void SuperAdminRemainsAuthorized() =>
        Assert.True(OperationsCaseAccess.CanLinkQuote(User("SuperAdmin")));
}
