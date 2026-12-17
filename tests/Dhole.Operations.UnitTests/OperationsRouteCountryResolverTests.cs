using Dhole.Operations.Infrastructure;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsRouteCountryResolverTests
{
    [TestMethod]
    public void AcceptsOnlyExplicitValidCountryMetadataAndMatchingRole()
    {
        Assert.AreEqual("CR", OperationsRouteCountryResolver.ReadVerifiedCountry("""{"countryCode":"CR","name":"San José"}"""));
        Assert.IsNull(OperationsRouteCountryResolver.ReadVerifiedCountry("""{"name":"San José"}"""));
        Assert.IsNull(OperationsRouteCountryResolver.ReadVerifiedCountry("""{"countryCode":"Costa Rica"}"""));
        Assert.IsNull(OperationsRouteCountryResolver.ReadVerifiedCountry("{bad"));
        Assert.IsTrue(OperationsRouteCountryResolver.IsRoleGroup("pol", "land-pol"));
        Assert.IsFalse(OperationsRouteCountryResolver.IsRoleGroup("pod", "land-pol"));
        Assert.IsFalse(OperationsRouteCountryResolver.IsRoleGroup("pol", "agents"));
    }
}
