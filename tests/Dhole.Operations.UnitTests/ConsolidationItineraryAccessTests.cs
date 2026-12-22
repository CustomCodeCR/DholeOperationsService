using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class ConsolidationItineraryAccessTests
{
    private static ClaimsPrincipal Actor(params string[] scopes) => new(new ClaimsIdentity(
        new[] { new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) }
            .Concat(scopes.Select(scope => new Claim("scope", scope))), "test"));

    [TestMethod]
    public void GranularCreateDoesNotRequireLegacyManageOrHead()
    {
        var company = Guid.NewGuid();
        var p = new ConsolidationItineraryAccess(Actor("operations.case.read", ConsolidationItineraryAccess.Create), company, false,
            [OperationsOriginRouting.LclAirTeam]);
        Assert.IsTrue(p.CanCreate);
        Assert.IsTrue(p.Allows(ConsolidationItineraryAccess.Create, company, "LCL", "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsTrue(p.Allows(ConsolidationItineraryAccess.Create, company, "AIR", "Shanghai, China", "San José, Costa Rica"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Create, company, "FCL", "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Create, Guid.NewGuid(), "LCL", "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Create, company, "LCL", "Unknown", "Unknown"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Edit, company, "LCL", "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Link, company, "LCL", "Shanghai, China", "Limón, Costa Rica"));
    }

    [TestMethod]
    public void EditAndLinkAreIndependentAndLeadershipNeverGrantsMissingAction()
    {
        var company = Guid.NewGuid();
        var p = new ConsolidationItineraryAccess(Actor("operations.case.read", ConsolidationItineraryAccess.Edit), company, true, []);
        Assert.IsTrue(p.Allows(ConsolidationItineraryAccess.Edit, company, "FCL", "CN", "CR"));
        Assert.IsFalse(p.CanCreate);
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Link, company, "FCL", "CN", "CR"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Edit, Guid.NewGuid(), "FCL", "CN", "CR"));
    }

    [TestMethod]
    public void EditIsCompanyWideButCreateAndLinkStillRequireTheirOwnGrants()
    {
        var company = Guid.NewGuid();
        var principal = Actor("operations.case.read", ConsolidationItineraryAccess.Edit);
        var p = new ConsolidationItineraryAccess(principal, company, false, [OperationsOriginRouting.CentralAmericaTeam]);
        Assert.IsTrue(p.Allows(ConsolidationItineraryAccess.Edit, company, "LTL", "GT", "CR"));
        Assert.IsTrue(p.Allows(ConsolidationItineraryAccess.Edit, company, "LTL", "PA", "CR"));
        Assert.IsTrue(new ConsolidationItineraryAccess(principal, company, false, []).Allows(ConsolidationItineraryAccess.Edit, company, "LTL", "GT", "CR"));
        Assert.IsFalse(new ConsolidationItineraryAccess(principal, company, false, [], false).Allows(ConsolidationItineraryAccess.Edit, company, "LTL", "GT", "CR"));
        Assert.IsFalse(p.CanCreate);
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Link, company, "LTL", "GT", "CR"));
    }

    [TestMethod]
    public void PricingCalendarEditUsesCompanyWideScopeWithoutLeadership()
    {
        var company = Guid.NewGuid();
        var user = Actor("operations.case.read", ConsolidationItineraryAccess.Edit, ConsolidationItineraryAccess.Link);
        var policy = new ConsolidationItineraryAccess(user, company, false, [OperationsOriginRouting.LclAirTeam]);
        Assert.IsTrue(policy.AllowsPricing(ConsolidationItineraryAccess.Edit, "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsTrue(policy.AllowsPricing(ConsolidationItineraryAccess.Link, "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsFalse(policy.AllowsPricing(ConsolidationItineraryAccess.Create, "Shanghai, China", "Limón, Costa Rica"));
        Assert.IsTrue(policy.AllowsPricing(ConsolidationItineraryAccess.Edit, "Miami, United States", "Limón, Costa Rica"));
        Assert.IsTrue(policy.AllowsPricingEdit(null));
        Assert.IsTrue(policy.AllowsPricingEdit(company));
        Assert.IsFalse(policy.AllowsPricingEdit(Guid.NewGuid()));
        Assert.IsTrue(new ConsolidationItineraryAccess(user, company, false, []).AllowsPricing(
            ConsolidationItineraryAccess.Edit, "Shanghai, China", "Limón, Costa Rica"));
    }

    [TestMethod]
    public void CalendarEditUsesOnlyItsOwnActionWithinCompany()
    {
        var company = Guid.NewGuid();
        var p = new ConsolidationItineraryAccess(Actor(ConsolidationItineraryAccess.View,
            ConsolidationItineraryAccess.Edit, ConsolidationItineraryAccess.ViewCases,
            ConsolidationItineraryAccess.Link), company, false, [OperationsOriginRouting.LclAirTeam]);
        Assert.IsTrue(p.AllowsPricing(ConsolidationItineraryAccess.Edit, "CN", "CR"));
        Assert.IsTrue(p.AllowsPricing(ConsolidationItineraryAccess.Edit, "PA", "CR"));
        Assert.IsFalse(p.AllowsPricing(ConsolidationItineraryAccess.ViewCases, "CN", "CR"));
        Assert.IsFalse(p.AllowsPricing(ConsolidationItineraryAccess.Link, "CN", "CR"));
    }

    [TestMethod]
    public void LegacyBundleAloneDoesNotRestoreRevokedGranularAction()
    {
        var company = Guid.NewGuid();
        var p = new ConsolidationItineraryAccess(Actor("operations.case.read", "operations.consolidation-itinerary.manage"), company, true, []);
        Assert.IsFalse(p.CanCreate);
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Edit, company, "LCL", "CN", "CR"));
        Assert.IsFalse(p.Allows(ConsolidationItineraryAccess.Link, company, "LCL", "CN", "CR"));
    }
}
