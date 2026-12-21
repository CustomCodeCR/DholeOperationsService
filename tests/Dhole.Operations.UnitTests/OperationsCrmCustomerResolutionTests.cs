using System.Net;
using System.Text.Json;
using Dhole.Operations.Api.Integrations;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.UnitTests;

[TestClass]
public sealed class OperationsCrmCustomerResolutionTests
{
    private static readonly Guid Account = Guid.NewGuid(), Division = Guid.NewGuid(),
        Contact = Guid.NewGuid(), Executive = Guid.NewGuid();

    private sealed class Handler(bool foreignContact = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            object body = request.RequestUri!.AbsolutePath.EndsWith("/contacts")
                ? new { contacts = new[] { new { id = Contact, accountId = foreignContact ? Guid.NewGuid() : Account, name = "Contacto" } } }
                : new { id = Account, displayName = "Cuenta CRM", executiveUserId = Executive,
                    executiveName = "Ejecutivo", divisions = new[] { new { id = Division, name = "División CRM" } } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(JsonSerializer.Serialize(body)) });
        }
    }

    private sealed class Factory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private static OperationsCrmAccountResolver Resolver(HttpClient client) => new(new Factory(client),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Crm:ApiBaseUrl"] = "http://crm-api:8080" }).Build());

    [TestMethod]
    public async Task ResolvesCanonicalCustomerDivisionContactAndExecutive()
    {
        using var client = new HttpClient(new Handler());
        var result = await Resolver(client).ResolveCustomerChangeAsync(Account, Division, Contact, "Bearer test", CancellationToken.None);
        Assert.IsNull(result.ErrorCode);
        Assert.AreEqual("Cuenta CRM", result.Identity!.AccountName);
        Assert.AreEqual("División CRM", result.Identity.DivisionName);
        Assert.AreEqual(Executive, result.Identity.ExecutiveUserId);
        Assert.AreEqual(Contact, result.Identity.ContactId);
    }

    [TestMethod]
    public async Task RejectsForeignContactEvenWithoutDivision()
    {
        using var client = new HttpClient(new Handler(true));
        var result = await Resolver(client).ResolveCustomerChangeAsync(Account, null, Contact, "Bearer test", CancellationToken.None);
        Assert.AreEqual("CRM_CONTACT_NOT_IN_ACCOUNT_OR_DIVISION", result.ErrorCode);
    }

    [TestMethod]
    public async Task RejectsUnknownDivision()
    {
        using var client = new HttpClient(new Handler());
        var result = await Resolver(client).ResolveCustomerChangeAsync(Account, Guid.NewGuid(), null, "Bearer test", CancellationToken.None);
        Assert.AreEqual("CRM_DIVISION_NOT_IN_ACCOUNT", result.ErrorCode);
    }
}
