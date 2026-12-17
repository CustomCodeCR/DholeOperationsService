using Dhole.Operations.Api.Endpoints;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsDynamicsBindingAuthorizationTests
{
    [TestMethod]
    public void OnlyDedicatedNonEmptyStrongCredentialAuthorizesResolution()
    {
        var key = new string('x', 40);
        Assert.IsTrue(OperationsDynamicsBindingEndpoints.Authorized(key, key));
        Assert.IsFalse(OperationsDynamicsBindingEndpoints.Authorized(null, key));
        Assert.IsFalse(OperationsDynamicsBindingEndpoints.Authorized(key, null));
        Assert.IsFalse(OperationsDynamicsBindingEndpoints.Authorized(key, new string('y', 40)));
        Assert.IsFalse(OperationsDynamicsBindingEndpoints.Authorized("short", "short"));
    }
}
