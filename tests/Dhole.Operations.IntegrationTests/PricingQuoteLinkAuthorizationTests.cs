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

    [TestMethod]
    [DataRow("IDTRA13078", 13078L)]
    [DataRow("IDTRA999.13078", 13078L)]
    [DataRow("13078", 13078L)]
    [DataRow(" idtra999.13060 ", 13060L)]
    public void PricingSearchNormalizesExactSequence(string query, long expected)
    {
        Assert.IsTrue(Dhole.Operations.Persistence.Cases.OperationsCaseStore.TryPricingIdtraSearchNumber(query, out var number));
        Assert.AreEqual(expected, number);
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("IDTRA999.0")]
    [DataRow("13078, 13060")]
    [DataRow("IDTRA1000000000000")]
    [DataRow("IDTRA999.")]
    public void PricingSearchDoesNotTreatInvalidIdentifiersAsExactSequence(string query)
    {
        Assert.IsFalse(Dhole.Operations.Persistence.Cases.OperationsCaseStore.TryPricingIdtraSearchNumber(query, out _));
    }
}
