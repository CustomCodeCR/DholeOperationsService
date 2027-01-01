using CustomCodeFramework.Messaging.Inbox;
using Dhole.Operations.Workers.Services;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using Dhole.Operations.Infrastructure;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsAcceptedPricingQuotePostgresTests
{
    private sealed class ReviewerEligibility(bool canReview) : IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid userId, CancellationToken ct) => Task.FromResult(true);
        public Task<OperationsAssignmentRecipient?> GetRecipientAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<OperationsAssignmentRecipient?>(new(null, canReview));
    }

    private sealed class FailFirstConfirmationSave : SaveChangesInterceptor
    {
        private int failed;
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<InboxMessage>().Any(e =>
                    e.State == EntityState.Added && e.Entity.EventName == "pricing.quote.linked.v1") &&
                Interlocked.Exchange(ref failed, 1) == 0)
                throw new DbUpdateConcurrencyException("Simulated concurrent Operations write before receipt commit.");
            return ValueTask.FromResult(result);
        }
    }

    private static OperationsDbContext Db(IConfiguration? configuration = null)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection))
            Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        return new OperationsDbContext(new DbContextOptionsBuilder<OperationsDbContext>()
            .UseNpgsql(connection).Options, configuration);
    }

    private static CreateAcceptedQuoteCaseCommand Quote(Guid eventId,
        Guid quoteId, Guid optionId, Guid accountId, Guid actor, Guid company,
        Guid executive, Guid[] serviceIds)
    {
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            rateId = optionId,
            quoteId,
            acceptedOptionId = optionId,
            acceptedByUserId = actor,
            quoteNumber = "QUO-00000-000672",
            commercialRevision = 7,
            acceptedAtUtc = DateTimeOffset.UtcNow,
            crmAccountId = accountId,
            shipmentMode = "Fcl",
            operationType = "Import",
            incoterm = "FOB",
            route = new { polId = Guid.NewGuid(), polName = "Shanghai",
                poeId = Guid.NewGuid(), poeName = "Moín",
                podId = Guid.NewGuid(), podName = "San José" },
            cargo = new { weightKg = 20000m, volumeCbm = 23.456m,
                packages = 18m, cargoLinesJson = "[{\"description\":\"Carga industrial\"}]" },
            providers = new { carrierId = Guid.NewGuid(), carrierName = "Naviera verificada",
                agentId = Guid.NewGuid(), agentName = "Agente verificado" },
            services = serviceIds.Select((id, i) => new {
                serviceId = id, serviceCode = i == 0 ? "FREIGHT" : "INLAND",
                serviceName = i == 0 ? "Flete" : "Transporte interior"
            }),
            equipment = new[] {
                new {equipmentId=Guid.NewGuid(), equipmentCode="40HC",
                    equipmentName="40 High Cube",quantity=2,unitWeightsKg=new[]{10000m,9000m}},
                new {equipmentId=Guid.NewGuid(), equipmentCode="20GP",
                    equipmentName="20 General Purpose",quantity=1,unitWeightsKg=new[]{1000m}}
            },
            costLines = new[] {
                new {rateDetailId=Guid.NewGuid(),sourceCostId=Guid.NewGuid(),
                    description="Ocean Freight",costType="Freight",currencyCode="USD",
                    quantity=2m,unitCost=100m,unitSale=150m},
                new {rateDetailId=Guid.NewGuid(),sourceCostId=Guid.NewGuid(),
                    description="Inland",costType="Inland",currencyCode="USD",
                    quantity=1m,unitCost=50m,unitSale=80m}
            }
        });
        return new CreateAcceptedQuoteCaseCommand(company,accountId,executive,actor,
            quoteId,optionId,"QUO-00000-000672",7,DateTimeOffset.UtcNow,eventId,payload,"Fcl");
    }

    private sealed class CrmIdentity(Guid account, Guid alias) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri!.Query);
            var reference = Guid.Parse(query["referenceId"].ToString());
            var canonical = reference == alias ? account : reference;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = JsonContent.Create(new { accountId = canonical, accountName = "CRM customer",
                    aliases = canonical == account ? new[] { alias } : [] })
            });
        }
    }

    [TestMethod]
    [DataRow("AirConsol")]
    [DataRow("Lcl")]
    [DataRow("LclCatalog")]
    public async Task AirHistoricalQuotePreservesVerifiedRouteAndWaitsForLocationCatalog(string mode)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var pol = Guid.NewGuid(); var poe = Guid.NewGuid();
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        var catalogEvidence = mode == "LclCatalog";
        if (catalogEvidence) mode = "Lcl";
        payload["shipmentMode"] = mode;
        if (catalogEvidence) payload["transportType"] = "MARITIME";
        payload["costLines"] = JsonSerializer.SerializeToNode(new[] { new { rateDetailId = Guid.NewGuid(), sourceCostId = Guid.NewGuid(), description = "Flete aéreo", costType = "Freight", costDetailType = "Freight", chargeBasis = "PerKg", currencyCode = "USD", quantity = 300m, unitCost = 1m, unitSale = 2m } });
        payload["incoterm"] = catalogEvidence ? "INC-QA-EXW" : "EXW";
        payload["equipment"] = new System.Text.Json.Nodes.JsonArray();
        payload["route"] = JsonSerializer.SerializeToNode(new { polId = pol, polName = catalogEvidence ? "Miami" : "Miami (MIA)", polCode = catalogEvidence ? "US_MIA_APT" : "",
            poeId = poe, poeName = catalogEvidence ? "Tocumen" : "Tocumen (PTY)", poeCode = catalogEvidence ? "PA_PTY_APT" : "" });
        input = input with { ModalityCode = mode, CommercialSnapshotJson = payload.ToJsonString() };
        var store = new OperationsCaseStore(db, routeCountries: new ExactAirRouteCountries(pol, poe));
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id, ct);
        using var opening = JsonDocument.Parse(operation.OpeningDataJson);
        Assert.AreEqual("AIR", operation.ModalityCode);
        Assert.AreEqual("AIR", opening.RootElement.GetProperty("transportType").GetString());
        Assert.AreEqual("AIR", opening.RootElement.GetProperty("shipmentType").GetString());
        if (catalogEvidence) {
            Assert.AreEqual("US_MIA_APT", opening.RootElement.GetProperty("polCatalogCode").GetString());
            Assert.AreEqual("PA_PTY_APT", opening.RootElement.GetProperty("poeCatalogCode").GetString());
        }
        Assert.AreEqual("US", operation.OriginCountryCode);
        Assert.AreEqual("PA", operation.DestinationCountryCode);
        Assert.IsTrue(opening.RootElement.GetProperty("requiresPickup").GetBoolean());
        if (catalogEvidence)
        {
            Assert.AreEqual("INC-QA-EXW", opening.RootElement.GetProperty("incoterm").GetString());
            Assert.AreEqual("EXW", opening.RootElement.GetProperty("incotermName").GetString());
        }
        var route = await db.RoutingExecutions.SingleAsync(r => r.CaseId == created.Id, ct);
        Assert.AreEqual("PREPARED", route.State);
        CollectionAssert.AreEqual(new[] { "LOCATION_CATALOG_UNAVAILABLE" },
            JsonSerializer.Deserialize<DynamicRoutingPlan>(route.PlanJson)!.ReviewReasons);
        Assert.IsFalse(await db.CaseStages.AnyAsync(s => s.CaseId == created.Id && s.DepartmentCode == "COORDINACION_ORIGEN", ct));
        Assert.IsFalse(await db.RoutingExecutionStages.AnyAsync(s => s.CaseId == created.Id, ct));
        var retry = await store.CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(created.Id, retry.Id);
        using var original = JsonDocument.Parse(await db.AcceptedQuoteSnapshots.Where(x => x.CaseId == created.Id)
            .Select(x => x.SnapshotJson).SingleAsync(ct));
        Assert.AreEqual(mode, original.RootElement.GetProperty("shipmentMode").GetString());
        var snapshot = await db.AcceptedQuoteSnapshots.SingleAsync(x => x.CaseId == created.Id, ct);
        var comparison = OperationsQuoteComparison.Compare(operation, snapshot);
        Assert.AreEqual("MATCH", comparison.Rows.Single(r => r.Field == "shipmentType").Status);
        Assert.AreEqual("MATCH", comparison.Rows.Single(r => r.Field == "transportType").Status);
    }

    [TestMethod]
    public void IndividualAirRecoveryPreservesOperatorFieldsAndRehydratesRoute()
    {
        var pol = Guid.NewGuid(); var poe = Guid.NewGuid();
        var previous = System.Text.Json.Nodes.JsonNode.Parse("""{"transportType":"MARITIME","shipmentType":"LCL","observations":"Keep exactly","packages":9}""")!.AsObject();
        using var quote = JsonDocument.Parse(JsonSerializer.Serialize(new {
            shipmentMode="Lcl", incoterm="EXW", operationType="Import",
            route=new {polId=pol, polCode="US_MIA_APT", polName="Miami", poeId=poe, poeCode="PA_PTY_APT", poeName="Tocumen"},
            cargo=new {packages=5,weightKg=200,volumeCbm=2}
        }));
        var recovered = OperationsCaseStore.RecoverAcceptedAirOpening(previous,quote.RootElement);
        Assert.AreEqual("AIR",recovered["transportType"]!.ToString());
        Assert.AreEqual("AIR",recovered["shipmentType"]!.ToString());
        Assert.AreEqual("US_MIA_APT",recovered["polCatalogCode"]!.ToString());
        Assert.AreEqual("Keep exactly",recovered["observations"]!.ToString());
        Assert.AreEqual("9",recovered["packages"]!.ToString());
        Assert.AreEqual("MARITIME",previous["transportType"]!.ToString());
        var again = OperationsCaseStore.RecoverAcceptedAirOpening(recovered,quote.RootElement);
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(recovered,again));
    }
    [TestMethod]
    public async Task ExistingAutomaticLclIsRecoveredThroughHttpInPostgresExactlyOnce()
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        if (string.IsNullOrWhiteSpace(connection)) Assert.Inconclusive("DHOLE_TEST_POSTGRES is required.");
        await using var db = Db();
        await db.Database.MigrateAsync();
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var pol=Guid.NewGuid(); var poe=Guid.NewGuid();
        var payload=System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["shipmentMode"]="Lcl"; payload["transportType"]="MARITIME"; payload["incoterm"]="EXW";
        payload["equipment"]=new System.Text.Json.Nodes.JsonArray();
        payload["route"]=JsonSerializer.SerializeToNode(new {polId=pol,polCode="US_MIA_APT",polName="Miami",poeId=poe,poeCode="PA_PTY_APT",poeName="Tocumen"});
        input=input with { ModalityCode="Lcl",CommercialSnapshotJson=payload.ToJsonString() };
        var result=await new OperationsCaseStore(db,routeCountries:new ExactAirRouteCountries(pol,poe)).CreateAcceptedQuoteAsync(input,CancellationToken.None);
        var op=await db.Cases.SingleAsync(x=>x.Id==result.Id);
        var legacy=System.Text.Json.Nodes.JsonNode.Parse(op.OpeningDataJson)!.AsObject();
        legacy["transportType"]="MARITIME";legacy["shipmentType"]="LCL";legacy["observations"]="Conservar";
        legacy.Remove("polCatalogCode"); legacy.Remove("poeCatalogCode");
        op.ModalityCode="LCL";op.OpeningDataJson=legacy.ToJsonString();
        await db.SaveChangesAsync();
        var version=op.Version;
        var builder=WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["Config:ApiBaseUrl"]="http://config.test";
        builder.Configuration["OperationsClosure:Enabled"]="true";
        builder.Services.AddDbContext<OperationsDbContext>(x=>x.UseNpgsql(connection));
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddScoped<OperationsCrmAccountResolver>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsItineraryCatalog>();
        builder.Services.AddSingleton<IOperationsAssignmentEligibility,RecoveryTestEligibility>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions,RecoveryTestAuth>("test",_=>{});
        builder.Services.AddAuthorization();
        builder.Services.AddHttpClient("config-operations-opening").ConfigurePrimaryHttpMessageHandler(()=>new RecoveryAirportCatalog(pol,poe));
        await using var app=builder.Build();
        app.UseAuthentication();app.UseAuthorization();app.MapOperationsCaseWorkspaceEndpoints();app.MapOperationsCargoDetailEndpoints();
        app.MapOperationsClosureEndpoints();
        await app.StartAsync();
        using var client=app.GetTestClient();
        client.DefaultRequestHeaders.Authorization=new("Bearer",input.ActorUserId.ToString());
        var path=$"/api/operations/cases/{op.Id}/aperture/recover-accepted-air";
        using var forbidden=app.GetTestClient();
        forbidden.DefaultRequestHeaders.Authorization=new("Bearer",Guid.NewGuid().ToString());
        forbidden.DefaultRequestHeaders.Add("X-QA-No-Role","true");
        var referencePath = $"/api/operations/cases/{op.Id}/commercial/quote-reference?caseVersion=";
        using var deniedReference = await forbidden.GetAsync(referencePath + version);
        Assert.AreEqual(HttpStatusCode.Forbidden, deniedReference.StatusCode);
        const string caseRead = "operations.case.read operations.case.read-all";
        const string legacyFinancial = "dhole.operations.costs.view operations.cost.read operations.finance.manage";
        const string quoteFinancial = "dhole.operations.quotes.view-financial-detail";
        foreach (var (scopes, company, expected) in new[]
        {
            (caseRead + " " + quoteFinancial, op.CompanyId, HttpStatusCode.OK),
            (caseRead + " " + legacyFinancial, op.CompanyId, HttpStatusCode.OK),
            (caseRead + " operations.cost.read", op.CompanyId, HttpStatusCode.Forbidden),
            (caseRead + " operations.finance.manage", op.CompanyId, HttpStatusCode.Forbidden),
            ("operations.case.read " + quoteFinancial, op.CompanyId, HttpStatusCode.Forbidden),
            (quoteFinancial, op.CompanyId, HttpStatusCode.Forbidden),
            (caseRead + " " + quoteFinancial, Guid.NewGuid(), HttpStatusCode.Forbidden),
            (caseRead, op.CompanyId, HttpStatusCode.Forbidden)
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, referencePath + version);
            request.Headers.Add("X-QA-Company", company.ToString());
            request.Headers.Add("X-QA-Scopes", scopes);
            using var scopedReference = await forbidden.SendAsync(request);
            Assert.AreEqual(expected, scopedReference.StatusCode, scopes);
        }

        foreach (var role in new[] { "SuperAdmin", "SuperUsuario", "SuperUser" })
        {
            using var adminRequest = new HttpRequestMessage(HttpMethod.Get, referencePath + version);
            adminRequest.Headers.Add("X-QA-Role", role);
            using var adminReference = await forbidden.SendAsync(adminRequest);
            Assert.AreEqual(HttpStatusCode.OK, adminReference.StatusCode, role);
        }

        forbidden.DefaultRequestHeaders.Add("X-QA-Company", op.CompanyId.ToString());
        forbidden.DefaultRequestHeaders.Add("X-QA-Scopes", caseRead + " " + quoteFinancial);
        using var costWrite = await forbidden.PutAsJsonAsync(
            $"/api/operations/cases/{op.Id}/commercial/cost-checks/{Guid.NewGuid()}",
            new OperationsCostCheckEndpoints.CheckInput(version, Guid.NewGuid(), 7, "MATCH", null, null));
        Assert.AreEqual(HttpStatusCode.Forbidden, costWrite.StatusCode);
        using var financialApproval = await forbidden.PostAsJsonAsync($"/api/operations/cases/{op.Id}/closure/approvals",
            new OperationsClosureEndpoints.ApprovalRequest(Guid.NewGuid(), version, "FINANCIAL",
                Dhole.Operations.Domain.Services.OperationsClosurePolicy.RequiredChecks("FINANCIAL"), "Validación QA"));
        Assert.AreEqual(HttpStatusCode.Forbidden, financialApproval.StatusCode);

        using var staleReference = await client.GetAsync(referencePath + (version + 1));
        Assert.AreEqual(HttpStatusCode.Conflict, staleReference.StatusCode);
        using var reference = await client.GetAsync(referencePath + version);
        Assert.AreEqual(HttpStatusCode.OK, reference.StatusCode, await reference.Content.ReadAsStringAsync());
        Assert.IsTrue(reference.Headers.CacheControl?.NoStore);
        var binding = await reference.Content.ReadFromJsonAsync<JsonElement>();
        Assert.AreEqual(input.QuoteId, binding.GetProperty("quoteId").GetGuid());
        Assert.AreEqual(input.AcceptedOptionId, binding.GetProperty("optionId").GetGuid());
        Assert.AreEqual(7, binding.GetProperty("revision").GetInt32());
        Assert.HasCount(2, binding.GetProperty("acceptedLines").EnumerateArray());

        using var denied=await forbidden.PostAsJsonAsync(path,new {expectedVersion=version});
        Assert.AreEqual(HttpStatusCode.Forbidden,denied.StatusCode);
        using var response=await client.PostAsJsonAsync(path,new {expectedVersion=version});
        Assert.AreEqual(HttpStatusCode.OK,response.StatusCode,await response.Content.ReadAsStringAsync());
        using var retry=await client.PostAsJsonAsync(path,new {expectedVersion=version});
        Assert.AreEqual(HttpStatusCode.OK,retry.StatusCode,await retry.Content.ReadAsStringAsync());
        Assert.IsFalse((await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recovered").GetBoolean());
        await db.Entry(op).ReloadAsync();
        Assert.AreEqual("AIR",op.ModalityCode);Assert.AreEqual(version+1,op.Version);
        using var correctedReference = await forbidden.GetAsync(referencePath + op.Version);
        Assert.AreEqual(HttpStatusCode.OK, correctedReference.StatusCode);

        using var opening=JsonDocument.Parse(op.OpeningDataJson);
        Assert.AreEqual("AIR",opening.RootElement.GetProperty("transportType").GetString());
        Assert.AreEqual("AIR",opening.RootElement.GetProperty("shipmentType").GetString());
        Assert.AreEqual("Conservar",opening.RootElement.GetProperty("observations").GetString());
        Assert.AreEqual("US",op.OriginCountryCode);Assert.AreEqual("PA",op.DestinationCountryCode);
        Assert.AreEqual(1,await db.Cases.CountAsync(x=>x.SourceQuoteId==input.QuoteId));
        Assert.AreEqual(1,await db.CaseAuditEntries.CountAsync(x=>x.CaseId==op.Id && x.ActionCode=="operations.aperture.accepted-air.recovered"));
        var snapshot=await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x=>x.CaseId==op.Id);
        Assert.AreEqual("Lcl",JsonDocument.Parse(snapshot.SnapshotJson).RootElement.GetProperty("shipmentMode").GetString());
        var comparison=OperationsQuoteComparison.Compare(op,snapshot);
        Assert.AreEqual("MATCH",comparison.Rows.Single(x=>x.Field=="transportType").Status);
        Assert.AreEqual("MATCH",comparison.Rows.Single(x=>x.Field=="shipmentType").Status);
    }
    private sealed class RecoveryTestEligibility:IOperationsAssignmentEligibility
    {
        public Task<bool> IsEligibleAsync(Guid id,CancellationToken ct)=>Task.FromResult(true);
    }
    private sealed class RecoveryTestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder)
        :AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var actor=Request.Headers.Authorization.ToString().Replace("Bearer ","");
            if (!Guid.TryParse(actor,out _)) return Task.FromResult(AuthenticateResult.Fail("Missing actor"));
            var claims=new List<Claim>{new("sub",actor),new("name","QA"),new("full_name","Ana Mora")};
            if (Request.Headers.TryGetValue("X-QA-Role", out var role))
                claims.Add(new("role", role.ToString()));
            else if (!Request.Headers.ContainsKey("X-QA-No-Role"))
                claims.Add(new("role", "SuperAdmin"));
            if (Request.Headers.TryGetValue("X-QA-Scopes", out var scopes))
                claims.Add(new("scope", scopes.ToString()));
            if (Guid.TryParse(Request.Headers["X-QA-Company"].ToString(), out var company))
                claims.Add(new("company_id", company.ToString()));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
    private sealed class RecoveryAirportCatalog(Guid pol,Guid poe):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new[]{
                new{id=pol,isActive=true,value="Miami",label="Miami",code="US_MIA_APT",metadataJson="{\"countryCode\":\"US\",\"terminalType\":\"APT\"}"},
                new{id=poe,isActive=true,value="Tocumen",label="Tocumen",code="PA_PTY_APT",metadataJson="{\"countryCode\":\"PA\",\"terminalType\":\"APT\"}"}
            })});
    }
    private sealed class ExactAirRouteCountries(Guid pol, Guid poe) : IOperationsRouteCountryResolver
    {
        public Task<IReadOnlyDictionary<string, string>> ResolveRoutingIncotermsAsync(CancellationToken ct, string?[] documents) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["INC-QA-EXW"] = "EXW" });

        public Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct) =>
            Task.FromResult<string?>(locationId == pol && role == "pol" ? "US" :
                locationId == poe && role == "poe" ? "PA" : null);
    }

    [TestMethod]
    public async Task AcceptedRevisionAdvancesSameIdtraAndArchivesPreviousSnapshotInPostgres()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var initial = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]);
        var store = new OperationsCaseStore(db);
        var created = await store.CreateAcceptedQuoteAsync(initial, ct);
        var operation = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == created.Id, ct);
        var revision = System.Text.Json.Nodes.JsonNode.Parse(initial.CommercialSnapshotJson)!.AsObject();
        revision["commercialRevision"] = initial.CommercialRevision + 1;
        revision["incoterm"] = "EXW";
        revision["pickupAddress"] = "Ningbo";
        revision["historicalIdtra"] = created.Idtra;
        revision["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { created.Idtra });
        revision["existingBindingOnly"] = true;
        var firstCost = revision["costLines"]!.AsArray()[0]!;
        firstCost["unitCost"] = 125;
        firstCost["unitSale"] = 175;
        var accepted = initial with { CommercialRevision = initial.CommercialRevision + 1,
            SourceEventId = Guid.NewGuid(), CommercialSnapshotJson = revision.ToJsonString() };
        db.ChangeTracker.Clear();

        var synchronized = await store.CreateAcceptedQuoteAsync(accepted, ct);
        db.ChangeTracker.Clear();
        await store.CreateAcceptedQuoteAsync(accepted, ct);
        db.ChangeTracker.Clear();
        await store.CreateAcceptedQuoteAsync(initial with { SourceEventId = Guid.NewGuid() }, ct);
        db.ChangeTracker.Clear();

        revision["historicalIdtra"] = "IDTRA999.9999999";
        revision["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { "IDTRA999.9999999" });
        var unmatched = await store.CreateAcceptedQuoteAsync(accepted with { SourceEventId = Guid.NewGuid(),
            CommercialSnapshotJson = revision.ToJsonString() }, ct);
        Assert.AreEqual(Guid.Empty, unmatched.Id);
        Assert.AreEqual(created.Id, synchronized.Id);
        Assert.AreEqual(created.Idtra, synchronized.Idtra);
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteId == initial.QuoteId, ct));
        var current = await OperationsCostRevisionReference.LoadAsync(db, created.Id, ct);
        Assert.AreEqual(accepted.CommercialRevision, current!.CommercialRevision);
        Assert.AreEqual(accepted.CommercialRevision, await db.CaseQuoteLinks.Where(x => x.CaseId == created.Id && x.IsPrimary)
            .Select(x => x.SnapshotVersion).SingleAsync(ct));
        var archived = await OperationsCostRevisionReference.LoadAsync(db, created.Id, ct, initial.CommercialRevision);
        using var original = JsonDocument.Parse(archived!.SnapshotJson);
        using var updated = JsonDocument.Parse(current.SnapshotJson);
        Assert.AreEqual("FOB", original.RootElement.GetProperty("incoterm").GetString());
        Assert.AreEqual("EXW", updated.RootElement.GetProperty("incoterm").GetString());
        Assert.AreEqual(175m, updated.RootElement.GetProperty("costLines")[0].GetProperty("unitSale").GetDecimal());
        Assert.AreEqual(operation.OpeningDataJson, (await db.Cases.AsNoTracking().SingleAsync(x => x.Id == created.Id, ct)).OpeningDataJson);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(x => x.CaseId == created.Id &&
            x.ActionCode == "operations.quote.revision-accepted", ct));
    }

    [TestMethod]
    [DataRow("CIF", false)]
    [DataRow("CIF", true)]
    [DataRow("FOB", true)]
    public async Task ManualAndAutomaticOpeningsPersistEquivalentRoutes(string term, bool viaPanama)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var company = Guid.NewGuid();
        var pol = new RoutingScopePoint(Guid.NewGuid(), "Ningbo", "CNNGB", "CN");
        var pod = new RoutingScopePoint(Guid.NewGuid(), viaPanama ? "San José" : "Moín", viaPanama ? "CRSJO" : "CRPMN", "CR");
        var poe = viaPanama ? new RoutingScopePoint(Guid.NewGuid(), "Colón", "PAONX", "PA") : pod;
        var catalog = new ApertureRouteCatalog(new[] { pol, poe, pod }.DistinctBy(p => p.Id).ToDictionary(p => p.Id,
            p => new OperationsItineraryPolicy.Location(p.Id, p.Name, p.Country!, viaPanama && p == pod ? "SD" : "CY")));
        var freight = term == "FOB";
        var shipment = freight ? "LCL" : "FCL";
        var serviceId = Guid.NewGuid();
        var code = freight ? "INT_TRANSPORT" : "CUSTOMS_CR";
        var name = freight ? "Flete internacional" : "Aduana Costa Rica";
        var command = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), company,
            Guid.NewGuid(), [serviceId]);
        db.Teams.AddRange(new() { CompanyId = company, DepartmentCode = "TRANSITO", Name = "Tránsito" },
            new() { CompanyId = company, DepartmentCode = "PANAMA", Name = "Operaciones Panamá" },
            new() { CompanyId = company, DepartmentCode = "COSTA_RICA", Name = "Operaciones Costa Rica" },
            new() { CompanyId = company, DepartmentCode = "COORDINACION_ORIGEN", Name = OperationsOriginRouting.LclAirTeam });
        await db.SaveChangesAsync(ct);

        var accepted = System.Text.Json.Nodes.JsonNode.Parse(command.CommercialSnapshotJson)!.AsObject();
        accepted["incoterm"] = term;
        accepted["shipmentMode"] = shipment;
        accepted["transportType"] = "MARITIME";
        accepted["route"] = JsonSerializer.SerializeToNode(new { polId = pol.Id, polName = pol.Name, polCode = pol.Code,
            poeId = poe.Id, poeName = poe.Name, poeCode = poe.Code, podId = pod.Id, podName = pod.Name, podCode = pod.Code,
            originCountryCode = pol.Country, destinationCountryCode = pod.Country });
        accepted["services"] = JsonSerializer.SerializeToNode(new[] { new { serviceId, serviceCode = code, serviceName = name } });
        accepted["costLines"] = new System.Text.Json.Nodes.JsonArray();
        var scope = new QuotedRoutingScope(1, term, null, "Import", shipment, "MARITIME", pol, poe, pod,
            null, null, null, null, [code], [], false, false, freight, !freight, false, false, !freight, []);
        accepted["commercialRoutingScope"] = JsonSerializer.SerializeToNode(scope, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var store = new OperationsCaseStore(db, routeCountries: catalog);
        var automatic = await store.CreateAcceptedQuoteAsync(command with { ModalityCode = shipment, CommercialSnapshotJson = accepted.ToJsonString() }, ct);

        var draft = new Dhole.Operations.Domain.Models.OperationsCase
        {
            CompanyId = company, ModalityCode = shipment, OriginCountryCode = "CN", DestinationCountryCode = "CR",
            OpeningDataJson = JsonSerializer.Serialize(new { incoterm = term, transportType = "MARITIME", shipmentType = shipment,
                operationDirection = "IMPORT", polCatalogId = pol.Id, poeCatalogId = poe.Id, podCatalogId = pod.Id,
                serviceSelections = new[] { new { id = serviceId, code, label = name } } })
        };
        var proposal = await Dhole.Operations.Persistence.Cases.OperationsOpeningRouting.ResolveAsync(db, draft, (_, _, token) => catalog.ResolveLocationsAsync([], token), ct, draft: true);
        Assert.IsFalse(proposal.Plan.RequiresReview, string.Join(",", proposal.Plan.ReviewReasons));
        var manual = await store.CreateManualAsync(new CreateManualCaseCommand(company, command.AccountId, command.ExecutiveUserId,
            shipment, 1, 1m, command.ActorUserId, "CN", "CR", draft.OpeningDataJson, Routing: proposal), ct);

        var stages = await db.RoutingExecutionStages.AsNoTracking().Where(s => s.CaseId == manual.Id || s.CaseId == automatic.Id)
            .OrderBy(s => s.Sequence).ToArrayAsync(ct);
        Assert.HasCount(freight ? 8 : viaPanama ? 6 : 4, stages);
        var saved = await db.RoutingExecutions.AsNoTracking().Where(r => r.CaseId == manual.Id || r.CaseId == automatic.Id)
            .Select(r => r.PlanJson).ToArrayAsync(ct);
        Assert.HasCount(2, saved);
        foreach (var json in saved)
        {
            var plan = JsonSerializer.Deserialize<DynamicRoutingPlan>(json)!;
            Assert.HasCount(viaPanama ? 2 : 1, plan.Segments);
            Assert.AreEqual(pod.Id, plan.Stages.Single(s => s.Kind == "DESTINATION").LocationId);
            Assert.AreEqual(freight, plan.Stages.Any(s => s.Kind == "ORIGIN"));
        }
        var normalized = stages.Select(row =>
        {
            var stage = JsonSerializer.Deserialize<DynamicRoutingStage>(row.PlanJson)!;
            var checks = JsonSerializer.Deserialize<RoutingExecutionCheck[]>(row.ChecklistJson)!;
            return (row.CaseId, Shape: (stage.Kind, stage.LocationId, stage.TeamId, stage.RequiresTeamTransfer,
                Checks: string.Join(",", checks.Select(c => c.Code))));
        }).ToArray();
        CollectionAssert.AreEqual(normalized.Where(s => s.CaseId == manual.Id).Select(s => s.Shape).ToArray(),
            normalized.Where(s => s.CaseId == automatic.Id).Select(s => s.Shape).ToArray());
    }

    private sealed class ApertureRouteCatalog(IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location> points) : IOperationsRouteCountryResolver
    {
        public Task<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?> ResolveLocationsAsync(Guid[] ids, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<Guid, OperationsItineraryPolicy.Location>?>(points);

        public Task<string?> ResolveAsync(Guid locationId, string role, CancellationToken ct) =>
            Task.FromResult(points.GetValueOrDefault(locationId)?.CountryCode);
    }

    [TestMethod]
    public async Task ExactlyOneIdtraForRepeatedEventAndSameParentQuote()
    {
        var company=Guid.NewGuid(); var quoteId=Guid.NewGuid();var option=Guid.NewGuid();
        var account=Guid.NewGuid();var actor=Guid.NewGuid();var executive=Guid.NewGuid();
        var eventId=Guid.NewGuid(); var retryEventId=Guid.NewGuid();
        var input=Quote(eventId,quoteId,option,account,actor,company,executive,
            [Guid.NewGuid(),Guid.NewGuid()]);
        var accepted = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        accepted["freeDays"] = 0;
        accepted["cargo"]!["weightKg"] = null;
        accepted["cargo"]!["volumeCbm"] = 0;
        accepted["cargo"]!["isImo"] = false;
        accepted["cargo"]!["chargeableVolumeCbm"] = 24.75m;
        input = input with { CommercialSnapshotJson = accepted.ToJsonString() };
        AcceptedQuoteCaseCreatedResult created;
        await using(var db=Db())
        {
            await db.Database.MigrateAsync();
            var migrations=await db.Database.GetAppliedMigrationsAsync();
            CollectionAssert.Contains(migrations.ToArray(),"202611232025_OperationsAcceptedQuoteSnapshot435");
            var writer=new OperationsCaseStore(db);
            created=await writer.CreateAcceptedQuoteAsync(input,CancellationToken.None);
            Assert.IsFalse(created.Existing);
            Assert.StartsWith("IDTRA", created.Idtra);
            Assert.DoesNotContain("-", created.Idtra);
            var retry=await writer.CreateAcceptedQuoteAsync(input,CancellationToken.None);
            Assert.AreEqual(created.Idtra,retry.Idtra);
            Assert.IsTrue(retry.Existing);
        }

        await using(var db=Db())
        {
            var writer=new OperationsCaseStore(db);
            var differentEvent=Quote(retryEventId,quoteId,option,account,
                actor,company,executive,[Guid.NewGuid(),Guid.NewGuid()]);
            var retry=await writer.CreateAcceptedQuoteAsync(differentEvent,CancellationToken.None);
            Assert.AreEqual(created.Idtra,retry.Idtra);
            Assert.IsTrue(retry.Existing);
        }

        await using(var db=Db())
        {
            Assert.AreEqual(1,await db.Cases.CountAsync(x=>x.SourceQuoteId==quoteId &&
                x.ApertureType=="AUTOMATIC"));
            Assert.AreEqual(1,await db.AcceptedQuoteSnapshots.CountAsync(x=>x.CaseId==created.Id));
            Assert.AreEqual(2,await db.CaseServiceLines.CountAsync(x=>x.CaseId==created.Id &&
                x.Source=="QUOTED"));
            var lines=await db.CaseEquipmentLines.Where(x=>x.CaseId==created.Id)
                .OrderBy(x=>x.EquipmentCode).ToArrayAsync();
            Assert.HasCount(2,lines);
            Assert.AreEqual(3,lines.Sum(x=>x.Quantity));
            CollectionAssert.AreEqual(new[] { 1000m }, JsonSerializer.Deserialize<decimal[]>(lines[0].UnitWeightsKgJson)!);
            CollectionAssert.AreEqual(new[] { 10000m, 9000m }, JsonSerializer.Deserialize<decimal[]>(lines[1].UnitWeightsKgJson)!);
            var operation = await db.Cases.SingleAsync(x => x.Id == created.Id);
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var fields = opening.RootElement;
            Assert.AreEqual(0m, fields.GetProperty("freeDays").GetDecimal());
            Assert.AreEqual(0m, fields.GetProperty("volumeCbm").GetDecimal());
            Assert.AreEqual(JsonValueKind.Null, fields.GetProperty("estimatedWeightKg").ValueKind);
            Assert.IsFalse(fields.GetProperty("isImo").GetBoolean());
            Assert.AreEqual(24.75m, fields.GetProperty("quotedChargeableVolumeCbm").GetDecimal());
            Assert.AreEqual(quoteId, fields.GetProperty("quoteId").GetGuid());
            Assert.AreEqual(option, fields.GetProperty("acceptedOptionId").GetGuid());
            Assert.AreEqual(7, fields.GetProperty("commercialRevision").GetInt32());
            Assert.AreEqual(2,await db.CaseQuoteCosts.CountAsync(x=>x.QuoteLink.CaseId==created.Id));
            Assert.AreEqual(2,await db.InboxMessages.CountAsync(x=>
                x.ConsumerService=="operations-pricing-quote" && x.EventName=="pricing.quote.accepted.v1" &&
                (x.EventId==eventId || x.EventId==retryEventId)));
            Assert.AreEqual("PENDING_VALIDATION",await db.Cases.Where(x=>x.Id==created.Id)
                .Select(x=>x.Status).SingleAsync());
        }
    }

    [TestMethod]
    public async Task InstitutionalExecutiveWithoutAuthUserCreatesOneIdtraAndKeepsCommercialIdentity()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, []) with
            { InstitutionalExecutive = true, ExecutiveName = "Castro Fallas" };
        var store = new OperationsCaseStore(db);
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var retry = await store.CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(created.Id, retry.Id);
        Assert.IsTrue(retry.Existing);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id, ct);
        Assert.AreEqual(Guid.Empty, operation.ExecutiveUserId);
        Assert.AreEqual(input.ActorUserId, operation.CreatedBy);
        using var opening = JsonDocument.Parse(operation.OpeningDataJson);
        Assert.IsTrue(opening.RootElement.GetProperty("institutionalExecutive").GetBoolean());
        Assert.AreEqual("Castro Fallas", opening.RootElement.GetProperty("executiveName").GetString());
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteId == input.QuoteId, ct));
    }

    [TestMethod]
    public async Task ExplicitMultipleIdtrasShareOneQuoteWithoutDuplicatingOnRetries()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        await using var db = Db(configuration);
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var number = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var ids = new[] { $"IDTRA{number + 20}", $"IDTRA999.{number + 21}" };
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        CreateAcceptedQuoteCaseCommand WithId(string id, Guid eventId)
        {
            var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
            var cost = payload["costLines"]![0]!.AsObject();
            cost["costDetailType"] = "Freight";
            cost["chargeBasis"] = "PerShipment";
            var destination = payload["costLines"]![1]!.AsObject();
            destination["costDetailType"] = "DestinationCharge";
            destination["chargeBasis"] = "PerShipment";
            destination["unitCost"] = 0m;
            payload["historicalIdtra"] = id;
            payload["historicalIdtras"] = JsonSerializer.SerializeToNode(ids);
            return input with { SourceEventId = eventId, CommercialSnapshotJson = payload.ToJsonString() };
        }
        var store = new OperationsCaseStore(db);
        var one = await store.CreateAcceptedQuoteAsync(WithId(ids[0], Guid.NewGuid()), ct);
        var two = await store.CreateAcceptedQuoteAsync(WithId(ids[1], Guid.NewGuid()), ct);
        Assert.AreNotEqual(one.Id, two.Id);
        Assert.AreEqual(ids[0], one.Idtra);
        Assert.AreEqual(ids[1], two.Idtra);
        var retry = await store.CreateAcceptedQuoteAsync(WithId(ids[0], Guid.NewGuid()), ct);
        Assert.AreEqual(one.Id, retry.Id);
        Assert.IsTrue(retry.Existing);
        Assert.AreEqual(2, await db.Cases.CountAsync(c => c.SourceQuoteId == input.QuoteId, ct));
        Assert.AreEqual(2, await db.AcceptedQuoteSnapshots.CountAsync(c => c.QuoteId == input.QuoteId, ct));

        var first = await db.Cases.SingleAsync(x => x.Id == one.Id, ct);
        var second = await db.Cases.SingleAsync(x => x.Id == two.Id, ct);
        var firstSnapshot = (await OperationsCostRevisionReference.LoadAsync(db, one.Id, ct))!;
        var secondSnapshot = (await OperationsCostRevisionReference.LoadAsync(db, two.Id, ct))!;
        var lines = OperationsCommercialSnapshotReader.Costs(firstSnapshot.SnapshotJson, false);
        var prefix = $"Operations:CostOwnership:Idtra:{input.AcceptedOptionId:D}";
        configuration[$"{prefix}:{lines[0].Id}"] = one.Idtra;
        var partial = await OperationsCostRevisionReference.ResolveAllocationAsync(db, first, firstSnapshot, ct);
        Assert.IsFalse(partial.WholeQuote);
        Assert.IsTrue(partial.Includes(lines[0].Id));
        Assert.IsFalse(partial.Includes(lines[1].Id));
        Assert.IsTrue(partial.HasMissingAssignments);

        second.DestinationCountryCode = "CR";
        var team = new Dhole.Operations.Domain.Models.OperationsTeam {
            CompanyId = input.CompanyId, DepartmentCode = "COSTA_RICA", Name = "Destino"
        };
        var sender = Guid.NewGuid();
        db.AddRange(team, new Dhole.Operations.Domain.Models.OperationsTeamMember {
            Team = team, UserId = sender
        }, new Dhole.Operations.Domain.Models.OperationsCaseStage {
            CaseId = two.Id, TeamId = team.Id, DepartmentCode = team.DepartmentCode, Status = "SKIPPED"
        }, new Dhole.Operations.Domain.Models.OperationsRoutingExecution {
            CaseId = two.Id, State = "ACTIVE",
            PlanJson = JsonSerializer.Serialize(new DynamicRoutingPlan(two.Id, second.Version, [], [], []))
        });
        await db.SaveChangesAsync(ct);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration[$"{prefix}:{lines[0].Id}"] = one.Idtra;
        builder.Services.AddDbContext<OperationsDbContext>(options =>
            options.UseNpgsql(Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES")));
        builder.Services.AddScoped<AssignStageHandler>();
        builder.Services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddHttpClient();
        OperationsAccountIdentityClient.Register(builder.Services, builder.Configuration);
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddSingleton<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, RecoveryTestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        OperationsCostCheckEndpoints.Map(app.MapGroup("/api/operations").RequireAuthorization());
        app.MapOperationsCommercialReviewEndpoints();
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", input.ActorUserId.ToString());

        var path = $"/api/operations/cases/{two.Id}/commercial/cost-checks/{lines[1].Id}";
        var assignment = new OperationsCostCheckEndpoints.CheckInput(second.Version, secondSnapshot.Id, 7,
            "ASSIGN_IDTRA", null, "Distribución confirmada");
        var unassigned = await client.GetFromJsonAsync<JsonElement>($"/api/operations/cases/{two.Id}/commercial/cost-checks", ct);
        Assert.AreEqual("ALLOCATION_REVIEW_REQUIRED", unassigned.GetProperty("state").GetString());
        var pending = unassigned.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("lineId").GetString() == lines[1].Id);
        Assert.IsTrue(pending.GetProperty("canAssign").GetBoolean());
        Assert.IsFalse(pending.GetProperty("canValidate").GetBoolean());
        using var prematureMatch = await client.PutAsJsonAsync(path, assignment with { Status = "MATCH", Reason = null }, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, prematureMatch.StatusCode);

        using var assign = await client.PutAsJsonAsync(path, assignment, ct);
        Assert.AreEqual(HttpStatusCode.OK, assign.StatusCode, await assign.Content.ReadAsStringAsync(ct));
        using var repeated = await client.PutAsJsonAsync(path, assignment, ct);
        Assert.IsTrue((await repeated.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("duplicate").GetBoolean());

        var projection = await client.GetFromJsonAsync<JsonElement>($"/api/operations/cases/{two.Id}/commercial/cost-checks", ct);
        var item = projection.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("lineId").GetString() == lines[1].Id);
        Assert.IsTrue(item.GetProperty("canValidate").GetBoolean());
        Assert.AreEqual("DESTINATION", item.GetProperty("stageKind").GetString());
        var match = assignment with { ExpectedVersion = projection.GetProperty("version").GetInt64(), Status = "MATCH", Reason = null };
        using var confirm = await client.PutAsJsonAsync(path, match, ct);
        Assert.AreEqual(HttpStatusCode.OK, confirm.StatusCode, await confirm.Content.ReadAsStringAsync(ct));
        var afterMatch = await client.GetFromJsonAsync<JsonElement>($"/api/operations/cases/{two.Id}/commercial/cost-checks", ct);
        var confirmed = afterMatch.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("lineId").GetString() == lines[1].Id);
        Assert.AreEqual(0m, confirmed.GetProperty("confirmedAmount").GetDecimal());
        Assert.AreEqual("MATCH", confirmed.GetProperty("status").GetString());
        Assert.AreEqual(input.ActorUserId, confirmed.GetProperty("checkedBy").GetGuid());
        var changed = match with { ExpectedVersion = afterMatch.GetProperty("version").GetInt64(), Status = "CHANGED", ActualAmount = 5m, Reason = "Recibo del proveedor" };
        using var withoutReason = await client.PutAsJsonAsync(path, changed with { Reason = null }, ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, withoutReason.StatusCode);
        using var difference = await client.PutAsJsonAsync(path, changed, ct);
        Assert.AreEqual(HttpStatusCode.OK, difference.StatusCode, await difference.Content.ReadAsStringAsync(ct));
        var check = await db.Set<Dhole.Operations.Domain.Models.OperationsCostCheck>().AsNoTracking()
            .SingleAsync(x => x.CaseId == two.Id && x.LineId == lines[1].Id, ct);
        Assert.AreEqual(5m, check.Difference);
        Assert.IsFalse(await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == two.Id, ct));
        await db.Entry(second).ReloadAsync(ct);
        var opening = System.Text.Json.Nodes.JsonNode.Parse(second.OpeningDataJson)!.AsObject();
        opening["incoterm"] = "EXW";
        opening["incotermName"] = "EXW";
        opening["pickupAddress"] = "Bodega operativa, andén 4";
        opening["equipment"] = JsonSerializer.SerializeToNode(new[] {
            new { equipmentType = "20DV", quantity = 1 },
            new { equipmentType = "40HC", quantity = 1 }
        });
        second.OpeningDataJson = opening.ToJsonString();
        var proposals = new[] { "Aduanas", "Entrega", "Recolecta" }.Select(service =>
            new Dhole.Operations.Domain.Models.OperationsCaseServiceLine {
                CaseId = two.Id, PricingServiceId = Guid.NewGuid(), ServiceCode = service.ToUpperInvariant(), ServiceName = service,
                Source = OperationsQuoteComparison.QuoteProposalSource, RequiresPricingReview = true,
                ReviewStatus = "PENDING_QUOTE", CreatedBy = input.ActorUserId
            }).ToArray();
        db.CaseServiceLines.AddRange(proposals);
        var historicService = new Dhole.Operations.Domain.Models.OperationsPricingReviewRequest {
            CaseId = two.Id, QuoteId = input.QuoteId, AcceptedOptionId = input.AcceptedOptionId,
            ServiceLineId = proposals[0].Id, Status = "SUPERSEDED", RequestedBy = input.ActorUserId, Reason = "Solicitud de servicio anterior."
        };
        db.PricingReviewRequests.Add(historicService);
        db.CommercialAlerts.Add(new() { CaseId = two.Id, ServiceLineId = proposals[0].Id, CreatedBy = input.ActorUserId });
        await db.SaveChangesAsync(ct);

        var reviewPath = $"/api/operations/cases/{two.Id}/commercial/comparison";
        var draft = await client.GetFromJsonAsync<JsonElement>(reviewPath, ct);
        Assert.IsFalse(draft.GetProperty("commercialReady").GetBoolean());
        Assert.AreEqual(3, draft.GetProperty("pendingServices").GetInt32());
        var expectedFields = new[] { "incoterm", "equipment", "pickupAddress", "cost:" + lines[1].Id }
            .Concat(proposals.Select(p => $"service:{p.PricingServiceId:D}")).ToArray();
        var draftRows = draft.GetProperty("draft").GetProperty("rows").EnumerateArray().ToArray();
        CollectionAssert.AreEquivalent(expectedFields, draftRows.Select(row => row.GetProperty("field").GetString()).ToArray());
        Assert.IsFalse(draft.GetProperty("pricingPending").GetBoolean());
        var pendingCost = draft.GetProperty("draft").GetProperty("rows").EnumerateArray()
            .Single(row => row.GetProperty("field").GetString() == "cost:" + lines[1].Id);
        Assert.AreEqual(5m, pendingCost.GetProperty("costValue").GetProperty("actual").GetDecimal());
        var send = new OperationsCommercialReviewEndpoints.RequestDiscrepancyReview(
            draft.GetProperty("version").GetInt64(), draft.GetProperty("fingerprint").GetString()!, null,
            ExpectedRateId: input.AcceptedOptionId);
        var historicalReview = new Dhole.Operations.Domain.Models.OperationsQuoteDiscrepancyReview {
            CaseId = two.Id, QuoteId = input.QuoteId, AcceptedOptionId = input.AcceptedOptionId,
            CommercialRevision = 7, Fingerprint = send.Fingerprint, Status = "SUPERSEDED", RequestedBy = input.ActorUserId,
            Reason = "Solicitud comercial anterior."
        };
        db.QuoteDiscrepancyReviews.Add(historicalReview);
        historicService.Status = "PENDING_PRICING";
        await db.SaveChangesAsync(ct);
        var blockedDraft = await client.GetFromJsonAsync<JsonElement>(reviewPath, ct);
        Assert.IsTrue(blockedDraft.GetProperty("pendingServiceReview").GetBoolean());
        using var blockedSend = await client.PostAsJsonAsync(reviewPath + "/review", send, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, blockedSend.StatusCode);
        historicService.Status = "SUPERSEDED";
        await db.SaveChangesAsync(ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", sender.ToString());
        using var sent = await client.PostAsJsonAsync(reviewPath + "/review", send, ct);
        Assert.AreEqual(HttpStatusCode.OK, sent.StatusCode, await sent.Content.ReadAsStringAsync(ct));
        var sentId = (await sent.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("reviewId").GetGuid();
        using var resent = await client.PostAsJsonAsync(reviewPath + "/review", send, ct);
        Assert.AreEqual(HttpStatusCode.OK, resent.StatusCode, await resent.Content.ReadAsStringAsync(ct));
        var receipt = await resent.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.AreEqual(sentId, receipt.GetProperty("reviewId").GetGuid());
        Assert.IsTrue(receipt.GetProperty("duplicate").GetBoolean());
        Assert.AreNotEqual(historicalReview.Id, sentId);
        var outbound = await db.OutboxMessages.AsNoTracking().SingleAsync(x =>
            x.EventName == "operations.pricing-review.requested.v1" && x.CorrelationId == sentId.ToString("D"), ct);
        using var commandPayload = JsonDocument.Parse(outbound.PayloadJson);
        Assert.IsTrue(commandPayload.RootElement.GetProperty("manualSubmission").GetBoolean());
        var submitted = await db.QuoteDiscrepancyReviews.AsNoTracking().SingleAsync(x => x.Id == sentId, ct);
        Assert.AreEqual(sender, submitted.SubmittedBy);
        Assert.AreEqual("Ana Mora", submitted.SubmittedByName);
        Assert.AreEqual("Destino", submitted.SubmittedByTeam);
        Assert.AreEqual(submitted.RequestedAtUtc, submitted.SubmittedAtUtc);
        Assert.AreEqual(sender, commandPayload.RootElement.GetProperty("SubmittedBy").GetGuid());
        Assert.AreEqual("Ana Mora", commandPayload.RootElement.GetProperty("SubmittedByName").GetString());
        Assert.AreEqual("Destino", commandPayload.RootElement.GetProperty("SubmittedByTeam").GetString());
        var eventDate = commandPayload.RootElement.GetProperty("SubmittedAtUtc").GetDateTimeOffset();
        Assert.AreEqual(submitted.SubmittedAtUtc!.Value.ToUnixTimeMilliseconds(), eventDate.ToUnixTimeMilliseconds());
        using var evidence = JsonDocument.Parse(commandPayload.RootElement.GetProperty("evidenceJson").GetString()!);
        CollectionAssert.AreEquivalent(expectedFields, evidence.RootElement.GetProperty("rows").EnumerateArray()
            .Select(row => row.GetProperty("Field").GetString()).ToArray());
        var persistedReview = await client.GetFromJsonAsync<JsonElement>(reviewPath, ct);
        Assert.AreEqual("PENDING_PRICING", persistedReview.GetProperty("openReview").GetProperty("status").GetString());
        Assert.AreEqual(7, persistedReview.GetProperty("openReview").GetProperty("rows").GetArrayLength());
        Assert.IsTrue(await db.QuoteDiscrepancyReviews.AsNoTracking().AnyAsync(x => x.Id == historicalReview.Id && x.Status == "SUPERSEDED", ct));
        Assert.AreEqual(secondSnapshot.SnapshotJson, await db.AcceptedQuoteSnapshots.AsNoTracking()
            .Where(x => x.Id == secondSnapshot.Id).Select(x => x.SnapshotJson).SingleAsync(ct));
        client.DefaultRequestHeaders.Authorization = new("Bearer", input.ActorUserId.ToString());
        var competing = assignment with { ExpectedVersion = first.Version, SnapshotId = firstSnapshot.Id };
        using var conflict = await client.PutAsJsonAsync($"/api/operations/cases/{one.Id}/commercial/cost-checks/{lines[1].Id}", competing, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);

        var firstAllocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, first, firstSnapshot, ct);
        var secondAllocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, second, secondSnapshot, ct);
        Assert.IsFalse(firstAllocation.HasMissingAssignments);
        CollectionAssert.AreEqual(new[] { lines[0].Id }, firstAllocation.LineIds);
        CollectionAssert.AreEqual(new[] { lines[1].Id }, secondAllocation.LineIds);

        db.Set<Dhole.Operations.Domain.Models.OperationsCostCheck>().Add(new() {
            CaseId = one.Id, SnapshotId = firstSnapshot.Id, CommercialRevision = 7, LineId = lines[0].Id,
            Status = "MATCH", QuotedAmount = lines[0].CostAmount!.Value, ActualAmount = lines[0].CostAmount!.Value,
            CurrencyCode = "USD", CheckedBy = input.ActorUserId, CheckedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
        var revision = WithId(ids[0], Guid.NewGuid());
        var payload = System.Text.Json.Nodes.JsonNode.Parse(revision.CommercialSnapshotJson)!.AsObject();
        payload["commercialRevision"] = 8;
        revision = revision with { CommercialRevision = 8, CommercialSnapshotJson = payload.ToJsonString() };
        await store.CreateAcceptedQuoteAsync(revision, ct);

        var current = (await OperationsCostRevisionReference.LoadAsync(db, one.Id, ct))!;
        Assert.AreEqual(8, current.CommercialRevision);
        var carried = await firstAllocation.Checks(db, current).SingleAsync(ct);
        Assert.AreEqual("MATCH", carried.Status);
        Assert.AreEqual(input.ActorUserId, carried.CheckedBy);
    }

    [TestMethod]
    public async Task AnotherOptionForAcceptedParentIsRejectedBeforeAllocatingNewIdtra()
    {
        var company=Guid.NewGuid();var quoteId=Guid.NewGuid();var account=Guid.NewGuid();
        var actor=Guid.NewGuid();var executive=Guid.NewGuid();
        await using var db=Db();
        await db.Database.MigrateAsync();
        var store=new OperationsCaseStore(db);
        var original=await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(),quoteId,
            Guid.NewGuid(),account,actor,company,executive,[]),CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(),quoteId,
                Guid.NewGuid(),account,actor,company,executive,[]),CancellationToken.None));
        Assert.AreEqual(1,await db.Cases.CountAsync(x=>x.SourceQuoteId==quoteId));
        Assert.AreEqual(original.Idtra,await db.Cases.Where(x=>x.SourceQuoteId==quoteId)
            .Select(x=>x.Idtra).SingleAsync());
    }

    [TestMethod]
    public async Task InvalidCrmAccountOrUnknownOptionCannotCreateCase()
    {
        await using var db=Db();
        await db.Database.MigrateAsync();
        var writer=new OperationsCaseStore(db);
        var invalid=Quote(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.Empty,
            Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),[]);
        await Assert.ThrowsAsync<InvalidOperationException>(async ()=>
            await writer.CreateAcceptedQuoteAsync(invalid,CancellationToken.None));
    }

    [TestMethod]
    public async Task HistoricalReplayNeverRenumbersExistingAutomaticCase()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var store = new OperationsCaseStore(db);
        var number = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new[] { Guid.NewGuid() });
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var historical = $"IDTRA999.{number + 1}";
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["historicalIdtra"] = historical;
        payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { historical });
        var replay = input with { SourceEventId = Guid.NewGuid(), CommercialSnapshotJson = payload.ToJsonString() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAcceptedQuoteAsync(replay, ct));
        Assert.AreEqual(created.Idtra, await db.Cases.Where(x => x.Id == created.Id).Select(x => x.Idtra).SingleAsync(ct));
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteId == input.QuoteId, ct));
        Assert.AreEqual(number + 1, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
    }

    [TestMethod]
    public async Task HistoricalDocumentReplayRecoversReferencesWithoutChangingOriginalSnapshot()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var store = new OperationsCaseStore(db);
        var number = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var historical = $"IDTRA999.{number}";
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["historicalIdtra"] = historical;
        payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { historical });
        var existingFile = Guid.NewGuid();
        var recoveredFile = Guid.NewGuid();
        payload["documentStorageIds"] = JsonSerializer.SerializeToNode(new[] { existingFile });
        input = input with { CommercialSnapshotJson = payload.ToJsonString() };
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var original = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        payload["documentStorageIds"] = JsonSerializer.SerializeToNode(new[] { existingFile, recoveredFile, recoveredFile, Guid.Empty });
        var replay = input with { SourceEventId = Guid.NewGuid(), CommercialSnapshotJson = payload.ToJsonString() };
        var result = await store.CreateAcceptedQuoteAsync(replay, ct);
        Assert.AreEqual(created.Id, result.Id);
        Assert.AreEqual(historical, result.Idtra);
        var stored = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        Assert.AreEqual(original.SnapshotJson, stored.SnapshotJson);
        CollectionAssert.AreEqual(new[] { recoveredFile }, stored.RecoveredDocumentStorageIds);
        var after = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == created.Id, ct);
        await store.CreateAcceptedQuoteAsync(replay, ct);
        await store.CreateAcceptedQuoteAsync(replay with { SourceEventId = Guid.NewGuid() }, ct);
        Assert.AreEqual(after.Version, (await db.Cases.AsNoTracking().SingleAsync(x => x.Id == created.Id, ct)).Version);
        Assert.AreEqual(1, await db.CaseAuditEntries.CountAsync(x => x.CaseId == created.Id && x.ActionCode == "operations.quote.documents.recovered", ct));
        // A different account may not append new document references to this case.
        var unrelated = Guid.NewGuid();
        payload["crmAccountId"] = JsonSerializer.SerializeToNode(unrelated);
        payload["documentStorageIds"] = JsonSerializer.SerializeToNode(new[] { Guid.NewGuid() });
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CreateAcceptedQuoteAsync(
            replay with { AccountId = unrelated, SourceEventId = Guid.NewGuid(), CommercialSnapshotJson = payload.ToJsonString() }, ct));
        CollectionAssert.AreEqual(new[] { recoveredFile }, (await db.AcceptedQuoteSnapshots.AsNoTracking()
            .SingleAsync(x => x.CaseId == created.Id, ct)).RecoveredDocumentStorageIds);
        Assert.AreEqual(number + 1, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
    }

    [TestMethod]
    public async Task LostPrimaryLinkIsRepairedWithoutChangingExistingIdtra()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var store = new OperationsCaseStore(db);
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var sequence = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var original = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        await db.CaseQuoteLinks.Where(x => x.CaseId == created.Id).ExecuteDeleteAsync(ct);
        db.ChangeTracker.Clear();
        var retry = input with { SourceEventId = Guid.NewGuid() };
        var repaired = await store.CreateAcceptedQuoteAsync(retry, ct);
        Assert.AreEqual(created.Id, repaired.Id);
        Assert.AreEqual(created.Idtra, repaired.Idtra);
        Assert.AreEqual(created.Id, (await store.CreateAcceptedQuoteAsync(retry, ct)).Id);
        Assert.AreEqual(sequence, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        Assert.AreEqual(1, await db.CaseQuoteLinks.CountAsync(x => x.CaseId == created.Id && x.IsPrimary && x.Status == "ACCEPTED", ct));
        Assert.AreEqual(original.SnapshotJson, (await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct)).SnapshotJson);
    }

    [TestMethod]
    public async Task HistoricalIdtraPreservesExactValueAndNextNumberIsConfigurable()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var originalNext = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var historicNumber = checked(originalNext + 20);
        var historicIdtra = $"IDTRA999.{historicNumber}";
        var quoteId = Guid.NewGuid(); var optionId = Guid.NewGuid();
        var actor = Guid.NewGuid(); var account = Guid.NewGuid();
        var company = Guid.NewGuid(); var executive = Guid.NewGuid();
        var input = Quote(Guid.NewGuid(), quoteId, optionId, account, actor, company, executive, []);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["historicalIdtra"] = historicIdtra;
        input = input with { CommercialSnapshotJson = payload.ToJsonString() };
        var store = new OperationsCaseStore(db);
        var historical = await store.CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(historicIdtra, historical.Idtra);
        var repeated = await store.CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(historical.Id, repeated.Id);
        Assert.IsTrue(repeated.Existing);
        Assert.AreEqual(historicNumber + 1, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        var desired = historicNumber + 10;
        Assert.AreEqual((long?)desired, await OperationsCaseStore.ConfigureNextIdtraAsync(
            db, desired, historicNumber + 1, actor, "Migration cutoff", ct));
        Assert.IsNull(await OperationsCaseStore.ConfigureNextIdtraAsync(
            db, desired - 1, desired, actor, "Unsafe rollback", ct));
        Assert.IsNull(await OperationsCaseStore.ConfigureNextIdtraAsync(
            db, desired + 1, historicNumber + 1, actor, "Stale editor", ct));
        var first = await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), account, actor, company, executive, []), ct);
        var second = await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), account, actor, company, executive, []), ct);
        Assert.AreEqual($"IDTRA{desired}", first.Idtra);
        Assert.AreEqual($"IDTRA{desired + 1}", second.Idtra);
    }

    [TestMethod]
    public async Task AcceptedQuoteWithLegacyCostDoesNotLoseSnapshotOrBlockOpening()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        var lines = payload["costLines"]!.AsArray();
        lines[0]!["quantity"] = 0;
        lines[1]!["currencyCode"] = "LEGACY";
        input = input with { CommercialSnapshotJson = payload.ToJsonString() };
        var created = await new OperationsCaseStore(db).CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(1, await db.CaseQuoteCosts.CountAsync(x => x.QuoteLink.CaseId == created.Id, ct));
        var snapshot = await db.AcceptedQuoteSnapshots.SingleAsync(x => x.CaseId == created.Id, ct);
        Assert.AreEqual(2, System.Text.Json.Nodes.JsonNode.Parse(snapshot.SnapshotJson)!["costLines"]!.AsArray().Count);
        Assert.AreEqual(1, await db.CaseTasks.CountAsync(x => x.CaseId == created.Id && x.Title == "Conciliar rubros comerciales históricos", ct));
    }

    [TestMethod]
    public async Task CaseCreationFilterTranslatesAndPaginatesInPostgres()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var account = Guid.NewGuid();
        var secondAccount = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 18, 6, 0, 0, TimeSpan.Zero);
        var prefix = Guid.NewGuid().ToString("N")[..20];
        var cases = new[] { start.AddSeconds(-1), start, start.AddDays(1).AddSeconds(-1), start.AddDays(1) }
            .Select((date, i) => new Dhole.Operations.Domain.Models.OperationsCase
            {
                Idtra = prefix + i, AccountId = i == 2 ? secondAccount : account, CompanyId = Guid.NewGuid(),
                ExecutiveUserId = Guid.NewGuid(), CreatedBy = Guid.NewGuid(),
                CreatedAtUtc = date, UpdatedAtUtc = date.AddDays(10), ModalityCode = "FCL"
            }).ToArray();
        db.Cases.AddRange(cases);
        await db.SaveChangesAsync();
        var day = new DateOnly(2026, 12, 18);
        var query = db.Cases.AsNoTracking().FilterAccounts(new[] { account, secondAccount }).FilterCreatedDates(day, day)
            .FilterUpdatedDates(day.AddDays(10), day.AddDays(10));
        Assert.AreEqual(2, await query.CountAsync());
        Assert.AreEqual(cases[2].Id, await query.OrderByCreation(true).Select(c => c.Id).FirstAsync());
        Assert.AreEqual(cases[1].Id, await query.OrderByCreation(true).Skip(1).Select(c => c.Id).FirstAsync());
        Assert.AreEqual(cases[1].Id, await query.OrderByUpdate(false).Select(c => c.Id).FirstAsync());
        Assert.AreEqual(cases[2].Id, await query.OrderByUpdate(false).Skip(1).Select(c => c.Id).FirstAsync());
    }

    [TestMethod]
    public async Task CaseListOrdersNumericIdtraAcrossPagesAndFilters()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var company = Guid.NewGuid(); var account = Guid.NewGuid();
        var actor = Guid.NewGuid(); var executive = Guid.NewGuid();
        var floor = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var first = checked(floor + 20);
        var store = new OperationsCaseStore(db);
        foreach (var number in new[] { first + 2, first, first + 1 })
        {
            var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), account, actor, company, executive, []);
            var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
            payload["historicalIdtra"] = number == first + 2 ? $"IDTRA{number}" : $"IDTRA999.{number}";
            await store.CreateAcceptedQuoteAsync(input with { CommercialSnapshotJson = payload.ToJsonString() }, ct);
        }
        var filtered = db.Cases.AsNoTracking().Where(c => c.AccountId == account && c.ApertureType == "AUTOMATIC");
        var pageOne = await filtered.OrderByIdtraDescending().Take(2).Select(c => c.SequenceNumber).ToArrayAsync(ct);
        var pageTwo = await filtered.OrderByIdtraDescending().Skip(2).Take(2).Select(c => c.SequenceNumber).ToArrayAsync(ct);
        CollectionAssert.AreEqual(new[] { first + 2, first + 1 }, pageOne);
        CollectionAssert.AreEqual(new[] { first }, pageTwo);
    }

    [TestMethod]
    public async Task AcceptedQuotePersistsReviewerAndChecklistBeforeReturning()
    {
        await using var db = Db();
        var ct = CancellationToken.None;
        await db.Database.MigrateAsync(ct);
        var company = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var team = new Dhole.Operations.Domain.Models.OperationsTeam
        {
            CompanyId = company, DepartmentCode = "APERTURAS", Name = "Aperturas",
            Members = [new() { UserId = reviewer, CapacityPoints = 10, IsAvailable = true }]
        };
        db.Teams.Add(team);
        await db.SaveChangesAsync(ct);
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            company, Guid.NewGuid(), []);
        var store = new OperationsCaseStore(db, new ReviewerEligibility(true));
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        Assert.AreEqual(created.Id, (await store.CreateAcceptedQuoteAsync(input, ct)).Id);
        await using var verify = Db();
        var stage = await verify.CaseStages.SingleAsync(s => s.CaseId == created.Id && s.DepartmentCode == "APERTURAS", ct);
        Assert.AreEqual("PENDING_VALIDATION", stage.Status);
        Assert.AreEqual(team.Id, stage.TeamId);
        Assert.AreEqual(reviewer, (await verify.ApertureValidations.SingleAsync(v => v.CaseStageId == stage.Id, ct)).UserId);
        Assert.IsTrue(await verify.CaseTasks.AnyAsync(t => t.CaseStageId == stage.Id && t.RuleCode == "OPENING_REVIEW", ct));
    }

    [TestMethod]
    public async Task AutomaticPoolRecoversHistoricalAndNewCasesWithoutDuplicateValidators()
    {
        var ct = CancellationToken.None;
        var company = Guid.NewGuid(); var actor = Guid.NewGuid();
        var account = Guid.NewGuid(); var executive = Guid.NewGuid();
        var first = Guid.NewGuid(); var second = Guid.NewGuid(); var third = Guid.NewGuid();
        Guid case1; Guid case2;
        await using (var db = Db())
        {
            await db.Database.MigrateAsync(ct);
            var team = new Dhole.Operations.Domain.Models.OperationsTeam {
                CompanyId = company, DepartmentCode = "APERTURAS", Name = "Aperturas test"
            };
            foreach (var user in new[] { first, second, third })
                team.Members.Add(new Dhole.Operations.Domain.Models.OperationsTeamMember {
                    TeamId = team.Id, UserId = user, CapacityPoints = 10m, IsAvailable = true
                });
            db.Teams.Add(team);
            db.AssignmentRules.Add(new Dhole.Operations.Domain.Models.OperationsAssignmentRule {
                TeamId = team.Id, DepartmentCode = "APERTURAS", Priority = 100
            });
            await db.SaveChangesAsync(ct);
            var store = new OperationsCaseStore(db);
            case1 = (await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                account, actor, company, executive, []), ct)).Id;
            case2 = (await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                account, actor, company, executive, []), ct)).Id;
        }
        await using (var db = Db())
        {
            Assert.IsFalse(await OperationsAutomaticAperturePool.TryAssignAsync(db, case1,
                new ReviewerEligibility(false), ct));
            Assert.AreEqual(0, await db.ApertureValidations.CountAsync(v => v.CaseStage.CaseId == case1, ct));
            Assert.IsTrue(await db.CaseStages.AnyAsync(s => s.CaseId == case1 && s.DepartmentCode == "APERTURAS" &&
                s.TeamId != null && s.StartedAtUtc != null, ct));
        }
        async Task<bool> Assign(Guid id)
        {
            await using var db = Db();
            return await OperationsAutomaticAperturePool.TryAssignAsync(db, id,
                new ReviewerEligibility(true), ct);
        }
        var concurrent = await Task.WhenAll(Assign(case1), Assign(case1));
        Assert.AreEqual(1, concurrent.Count(x => x));
        Assert.IsTrue(await Assign(case2));
        await using (var db = Db())
        {
            var rows = await db.ApertureValidations.Where(v => v.CaseStage.CaseId == case1 || v.CaseStage.CaseId == case2)
                .Select(v => new { v.UserId, v.TeamId, v.Status, v.CaseStage.CaseId }).ToArrayAsync(ct);
            Assert.HasCount(2, rows);
            Assert.AreEqual(2, rows.Select(v => v.UserId).Distinct().Count());
            Assert.AreEqual(1, rows.Select(v => v.TeamId).Distinct().Count());
            Assert.IsTrue(rows.All(v => v.Status == "PENDING"));
            Assert.AreEqual(1, rows.Where(v => v.CaseId == case1).Select(v => v.UserId).Distinct().Count());
            var initial = await db.ApertureValidations.SingleAsync(v => v.CaseStage.CaseId == case1, ct);
            initial.Status = "APPROVED";
            initial.ReviewedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        Assert.IsFalse(await Assign(case1));
        await using (var db = Db())
        {
            var reviews = await db.ApertureValidations.Where(v => v.CaseStage.CaseId == case1).OrderBy(v => v.Slot).ToArrayAsync(ct);
            Assert.HasCount(1, reviews);
            Assert.AreEqual("APPROVED", reviews[0].Status);
            Assert.AreEqual("PENDING_VALIDATION", await db.Cases.Where(c => c.Id == case1).Select(c => c.Status).SingleAsync(ct));
            Assert.IsFalse(await db.CaseStages.AnyAsync(x => x.CaseId == case1 && x.DepartmentCode == "COORDINACION_ORIGEN", ct));
        }
    }
    [TestMethod]
    public async Task PricingRevocationRestoresOnlyTheSelectedDifferenceAfterReload()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var created = await new OperationsCaseStore(db).CreateAcceptedQuoteAsync(input, ct);
        var snapshot = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        var incoterm = new OperationsQuoteComparison.Row("incoterm", "Incoterm", "FOB", "EXW", "CHANGED");
        var carrier = new OperationsQuoteComparison.Row("carrierReference", "Naviera", "Original", "Actual", "CHANGED");
        var comparison = OperationsQuoteComparison.BuildResult(snapshot, [incoterm, carrier]);
        var reviewId = Guid.NewGuid();
        foreach (var row in comparison.Differences)
            Dhole.Operations.Persistence.Audit.OperationsAuditWriter.Case(db, created.Id, null, input.ActorUserId,
                OperationsDiscrepancyDecisions.AuthorizationAction, null,
                new OperationsDiscrepancyDecisions.Authorization(snapshot.QuoteId, snapshot.AcceptedOptionId,
                    reviewId, row, snapshot.CommercialRevision, PricingVersion: 2));
        await db.SaveChangesAsync(ct);
        Assert.IsFalse((await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(db, snapshot, comparison, ct)).Differences.Any());

        Dhole.Operations.Persistence.Audit.OperationsAuditWriter.Case(db, created.Id, null, input.ActorUserId,
            OperationsDiscrepancyDecisions.RevocationAction, null,
            new OperationsDiscrepancyDecisions.Authorization(snapshot.QuoteId, snapshot.AcceptedOptionId,
                reviewId, incoterm, snapshot.CommercialRevision, PricingVersion: 3));
        await db.SaveChangesAsync(ct);

        await using var reloaded = Db();
        var visible = await OperationsDiscrepancyDecisions.ExcludeAuthorizedAsync(reloaded, snapshot, comparison, ct);
        Assert.AreEqual("incoterm", visible.Differences.Single().Field);
        Assert.AreEqual("AUTHORIZED", visible.Rows.Single(x => x.Field == "carrierReference").Status);
        Assert.AreEqual(2, await reloaded.CaseAuditEntries.CountAsync(x => x.CaseId == created.Id &&
            x.ActionCode == OperationsDiscrepancyDecisions.AuthorizationAction, ct));
    }

    [TestMethod]
    public async Task ManualQuoteLinkPreservesIdtraAndOpeningAndIsIdempotent()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        const string opening = "{\"cargoDescription\":\"Manual preserved\"}";
        var store = new OperationsCaseStore(db);
        var created = await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
            input.AccountId, input.ExecutiveUserId, "FCL", 1, 1m, input.ActorUserId, "CN", "CR",
            opening), ct);
        var link = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = created.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_LINK", LinkedBy = input.ActorUserId
        };
        db.CaseQuoteLinks.Add(link);
        await db.SaveChangesAsync(ct);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["manualCaseId"] = created.Id;
        payload["quoteLinkRequestId"] = link.Id;
        payload["historicalIdtra"] = created.Idtra;
        payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { created.Idtra });
        var linked = input with { CommercialSnapshotJson = payload.ToJsonString() };
        var next = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var result = await store.CreateAcceptedQuoteAsync(linked, ct);
        var retry = await store.CreateAcceptedQuoteAsync(linked, ct);
        Assert.AreEqual(created.Id, result.Id);
        Assert.AreEqual(created.Id, retry.Id);
        Assert.AreEqual(created.Idtra, result.Idtra);
        Assert.AreEqual(next, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        var operation = await db.Cases.AsNoTracking().SingleAsync(x => x.Id == created.Id, ct);
        Assert.AreEqual("MANUAL", operation.ApertureType);
        Assert.AreEqual("DRAFT", operation.Status);
        Assert.AreEqual("Manual preserved", JsonDocument.Parse(operation.OpeningDataJson).RootElement.GetProperty("cargoDescription").GetString());
        Assert.AreEqual<Guid?>(input.QuoteId, operation.SourceQuoteId);
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteId == input.QuoteId, ct));
        Assert.AreEqual(1, await db.AcceptedQuoteSnapshots.CountAsync(x => x.CaseId == created.Id, ct));
        Assert.AreEqual(2, await db.CaseQuoteCosts.CountAsync(x => x.QuoteLink.CaseId == created.Id, ct));
        Assert.AreEqual("ACCEPTED", await db.CaseQuoteLinks.Where(x => x.Id == link.Id).Select(x => x.Status).SingleAsync(ct));
        // A delayed acceptance event for the same parent must not allocate another case.
        var delayed = await store.CreateAcceptedQuoteAsync(input with { SourceEventId = Guid.NewGuid() }, ct);
        Assert.AreEqual(created.Id, delayed.Id);
    }

    [TestMethod]
    [DataRow(3)]
    [DataRow(10)]
    [DataRow(31)]
    public async Task AcceptedQuoteIndividualLinksPersistAndPublishWithoutChangingSiblings(int count)
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var alias = Guid.NewGuid();
        input = input with { AccountReferences = [input.AccountId, alias] };
        var store = new OperationsCaseStore(db);
        var cases = new List<CaseCreatedResult>();
        for (var i = 0; i < count; i++)
            cases.Add(await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
                i == 0 ? alias : input.AccountId, input.ExecutiveUserId, "FCL", 1, 1m, input.ActorUserId, "CN", "CR",
                "{\"cargoDescription\":\"Manual preserved\"}"), ct));
        db.OriginProgress.Add(new Dhole.Operations.Domain.Models.OperationsOriginProgress
        {
            CaseStageId = cases[0].InitialStageId, StatusCode = "BOOKING_READY"
        });
        await db.SaveChangesAsync(ct);
        var next = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var firstSave = new FailFirstConfirmationSave();
        builder.Services.AddDbContext<OperationsDbContext>(options =>
            options.UseNpgsql(Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES")).AddInterceptors(firstSave));
        builder.Services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        builder.Services.AddScoped<OperationsCaseAccess>();
        builder.Services.AddScoped<OperationsAssignedUserLabels>();
        builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
        builder.Services.AddHttpClient();
        builder.Configuration["Crm:OperationsAcceptance:ProjectionKey"] = "test";
        builder.Services.AddSingleton(new OperationsAccountIdentityClient(
            new HttpClient(new CrmIdentity(input.AccountId, alias)) { BaseAddress = new Uri("http://crm.test") },
            builder.Configuration));
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, RecoveryTestAuth>("test", _ => {});
        builder.Services.AddAuthorization();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOperationsCommercialReviewEndpoints();
        await app.StartAsync(ct);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", input.ActorUserId.ToString());
        client.DefaultRequestHeaders.Add("X-QA-Company", input.CompanyId.ToString());
        var path = $"/api/operations/pricing/idtra-candidates?rateId={input.AcceptedOptionId}&accountId={input.AccountId}&modality=FCL";
        var first = cases[0];
        var number = first.Idtra["IDTRA".Length..];
        foreach (var reference in new[] { first.Idtra, "IDTRA999." + number, number })
        {
            var lookup = await client.GetFromJsonAsync<JsonElement>(path + "&verify=true&q=" + reference, ct);
            Assert.AreEqual("IDTRA_UNLINKED", lookup.GetProperty("state").GetString());
            Assert.AreEqual("CRM_LEGACY_REFERENCE_VERIFIED", lookup.GetProperty("identityStatus").GetString());
            Assert.AreEqual(first.Id, lookup.GetProperty("candidate").GetProperty("id").GetGuid());
        }
        var rejected = await client.GetFromJsonAsync<JsonElement>(path.Replace("FCL", "LCL") + "&verify=true&q=" + number, ct);
        Assert.AreEqual("QUOTE_MODALITY_MISMATCH", rejected.GetProperty("state").GetString());
        var customer = await client.GetFromJsonAsync<JsonElement>(path.Replace(input.AccountId.ToString(), Guid.NewGuid().ToString()) +
            "&verify=true&q=" + number, ct);
        Assert.AreEqual("QUOTE_CUSTOMER_MISMATCH", customer.GetProperty("state").GetString());

        async Task<Guid> RequestLink(CaseCreatedResult item, bool fromPricing = false)
        {
            using var response = await client.PostAsJsonAsync($"/api/operations/cases/{item.Id}/quote-links",
                new { rateId = input.AcceptedOptionId, expectedVersion = 1, individual = fromPricing, reconcile = fromPricing }, ct);
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Console.WriteLine($"POST /api/operations/cases/{item.Id}/quote-links HTTP 202: {result.GetRawText()}");
            return result.GetProperty("requestId").GetGuid();
        }

        async Task Confirm(CaseCreatedResult item, Guid requestId, bool retry = false)
        {
            var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
            payload["manualCaseId"] = item.Id;
            payload["quoteLinkRequestId"] = requestId;
            payload["historicalIdtra"] = item.Idtra;
            payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[] { "IDTRA999." + item.Idtra["IDTRA".Length..] });
            var accepted = input with { SourceEventId = Guid.NewGuid(), CommercialSnapshotJson = payload.ToJsonString() };
            await using var consumerDb = Db();
            var consumer = new OperationsCaseStore(consumerDb);
            var redisPort = Environment.GetEnvironmentVariable("DHOLE_TEST_REDIS_PORT");
            if (retry && count == 3 && !string.IsNullOrWhiteSpace(redisPort))
            {
                using var redis = await ConnectionMultiplexer.ConnectAsync($"127.0.0.1:{redisPort}");
                var stream = "dhole.test.quote." + requestId.ToString("N");
                var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Redis:PricingAcceptance:StreamName"] = stream, ["Redis:PricingAcceptance:ConsumerGroup"] = "test"
                }).Build();
                var services = app.Services;
                OperationsPricingAcceptanceInboxWorker Worker() => new(services.GetRequiredService<IServiceScopeFactory>(),
                    services.GetRequiredService<IHttpClientFactory>(), redis, config,
                    NullLogger<OperationsPricingAcceptanceInboxWorker>.Instance);
                var redisDb = redis.GetDatabase();
                var entry = await redisDb.StreamAddAsync(stream, [
                    new("message_type", "pricing.quote.linked.v1"), new("payload_json", accepted.CommercialSnapshotJson),
                    new("header:source_service", "DholePricingService"), new("header:event_id", accepted.SourceEventId.ToString())
                ]);
                var incompatible = Guid.NewGuid();
                payload["manualCaseId"] = cases[1].Id;
                await redisDb.StreamAddAsync(stream, [
                    new("message_type", "pricing.quote.linked.v1"), new("payload_json", payload.ToJsonString()),
                    new("header:source_service", "DholePricingService"), new("header:event_id", incompatible.ToString())
                ]);
                payload["manualCaseId"] = item.Id;
                async Task WaitUntilAsync(Func<Task<bool>> ready)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                    while (!await ready()) await Task.Delay(100, timeout.Token);
                }
                using (var worker = Worker())
                {
                    await worker.StartAsync(ct);
                    await WaitUntilAsync(async () => await redisDb.HashExistsAsync(stream + ":test:retry", entry + ":next") &&
                        await redisDb.StreamLengthAsync(stream + ":test:quarantine") == 1);
                    await worker.StopAsync(ct);
                }
                Assert.IsFalse(await db.InboxMessages.AnyAsync(x =>
                    x.EventId == accepted.SourceEventId || x.EventId == incompatible, ct));
                Assert.AreEqual("PENDING_ACCEPTED_LINK", await db.CaseQuoteLinks.Where(l => l.Id == requestId)
                    .Select(l => l.Status).SingleAsync(ct));
                using var restarted = Worker();
                await restarted.StartAsync(ct);
                await WaitUntilAsync(async () => await db.InboxMessages.AnyAsync(x => x.EventId == accepted.SourceEventId, ct) &&
                    (await redisDb.StreamPendingAsync(stream, "test")).PendingMessageCount == 0);
                await restarted.StopAsync(ct);
                await redisDb.KeyDeleteAsync([stream, stream + ":test:retry", stream + ":test:quarantine"]);
            }
            else
                Assert.AreEqual(item.Id, (await consumer.CreateAcceptedQuoteAsync(accepted, ct)).Id);
            if (retry)
            {
                var version = await db.Cases.Where(c => c.Id == item.Id).Select(c => c.Version).SingleAsync(ct);
                Assert.AreEqual(item.Id, (await consumer.CreateAcceptedQuoteAsync(accepted, ct)).Id);
                payload["commercialRevision"] = input.CommercialRevision - 1;
                await consumer.CreateAcceptedQuoteAsync(accepted with { SourceEventId = Guid.NewGuid(),
                    CommercialRevision = input.CommercialRevision - 1, CommercialSnapshotJson = payload.ToJsonString() }, ct);
                Assert.AreEqual(version, await db.Cases.Where(c => c.Id == item.Id).Select(c => c.Version).SingleAsync(ct));
            }
        }

        var alternate = await client.GetFromJsonAsync<JsonElement>(path + "&q=" + cases[1].Idtra, ct);
        Assert.AreEqual(cases[1].Id, alternate[0].GetProperty("id").GetGuid());
        var firstRequest = await RequestLink(first);
        var pending = await client.GetFromJsonAsync<JsonElement>(path + "&currentOnly=true&manage=true", ct);
        Assert.IsTrue(pending[0].GetProperty("linkPending").GetBoolean());
        Assert.IsFalse(pending[0].GetProperty("confirmed").GetBoolean());
        var pendingPath = $"/api/operations/cases/{first.Id}/quote-links";
        for (var attempt = 0; attempt < 2; attempt++)
        using (var replay = await client.PostAsJsonAsync(pendingPath,
            new { rateId = input.AcceptedOptionId, expectedVersion = 2, reconcile = true }, ct))
        {
            Assert.AreEqual(HttpStatusCode.Accepted, replay.StatusCode);
            Assert.AreEqual(firstRequest, (await replay.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("requestId").GetGuid());
        }
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(o => o.CorrelationId != null &&
            o.CorrelationId.StartsWith($"operations-quote-replay:{firstRequest:N}:manual:"), ct));
        if (count == 3)
        {
            await db.CaseQuoteLinks.Where(l => l.Id == firstRequest)
                .ExecuteUpdateAsync(set => set.SetProperty(l => l.LinkedAtUtc, DateTimeOffset.UtcNow.AddMinutes(-10)), ct);
            using var worker = new OperationsHistoricalQuoteBindingWorker(app.Services.GetRequiredService<IServiceScopeFactory>(),
                new ConfigurationBuilder().Build(), NullLogger<OperationsHistoricalQuoteBindingWorker>.Instance);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var replayKey = $"operations-quote-replay:{firstRequest:N}:auto";
            await worker.StartAsync(ct);
            while (!await db.OutboxMessages.AnyAsync(o => o.CorrelationId == replayKey, timeout.Token))
                await Task.Delay(100, timeout.Token);
            await worker.StopAsync(ct);
        }
        var others = await Task.WhenAll(cases.Skip(1).Select((item, index) => RequestLink(item, fromPricing: index == 0)));
        await Task.WhenAll(cases.Skip(1).Select((item, index) => Confirm(item, others[index])));
        await Confirm(first, firstRequest, retry: true);
        var confirmed = await client.GetFromJsonAsync<JsonElement>(path + "&currentOnly=true&manage=true", ct);
        Assert.AreEqual(count, confirmed.GetArrayLength());
        Console.WriteLine($"GET {path}&currentOnly=true&manage=true HTTP 200, confirmed: {confirmed.GetArrayLength()}");
        Assert.IsTrue(confirmed.EnumerateArray().All(row => row.GetProperty("confirmed").GetBoolean()));
        var rows = await db.Cases.AsNoTracking().Where(c => c.SourceQuoteId == input.QuoteId).ToArrayAsync(ct);
        Assert.HasCount(count, rows);
        Assert.IsTrue(rows.All(c => c.ApertureType == "MANUAL" && c.Status == "DRAFT" && c.OpeningDataJson.Contains("Manual preserved")));
        Assert.AreEqual(count, await db.AcceptedQuoteSnapshots.CountAsync(s => s.QuoteId == input.QuoteId, ct));
        Assert.AreEqual("BOOKING_READY", await db.OriginProgress.AsNoTracking()
            .Where(progress => progress.CaseStageId == first.InitialStageId).Select(progress => progress.StatusCode).SingleAsync(ct));
        var removed = cases[1];
        var version = rows.Single(c => c.Id == removed.Id).Version;
        var linkPath = $"/api/operations/cases/{removed.Id}/quote-links";
        using var conflict = await client.PostAsJsonAsync(linkPath, new { rateId = Guid.NewGuid(), expectedVersion = version }, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        using var unlink = await client.PostAsJsonAsync(linkPath,
            new { rateId = input.AcceptedOptionId, expectedVersion = version, individual = true, unlink = true }, ct);
        Assert.AreEqual(HttpStatusCode.Accepted, unlink.StatusCode, await unlink.Content.ReadAsStringAsync(ct));
        var unlinkId = (await unlink.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("requestId").GetGuid();
        db.ChangeTracker.Clear();
        var change = await db.CaseQuoteLinks.SingleAsync(l => l.Id == unlinkId, ct);
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, change, true, ct, individual: true);
            await db.SaveChangesAsync(ct);
            await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.AcceptedOptionId, input.CompanyId,
                input.AccountId, input.ActorUserId, 0, false, ct, individual: true);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        var reloaded = await client.GetFromJsonAsync<JsonElement>(path + "&currentOnly=true&manage=true", ct);
        CollectionAssert.AreEquivalent(cases.Where(item => item.Id != removed.Id).Select(item => item.Id).ToArray(),
            reloaded.EnumerateArray().Where(row => row.GetProperty("confirmed").GetBoolean()).Select(row => row.GetProperty("id").GetGuid()).ToArray());
        Assert.AreEqual(count - 1, await db.Cases.CountAsync(c => c.SourceQuoteId == input.QuoteId, ct));
        Assert.AreEqual(count, await db.AcceptedQuoteSnapshots.CountAsync(s => s.QuoteId == input.QuoteId, ct));
        Assert.AreEqual(next, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        var latest = await db.OutboxMessages.AsNoTracking()
            .Where(message => message.EventName == "operations.quote-binding.confirmed.v1" &&
                message.CorrelationId == "operations-quote-binding:" + input.AcceptedOptionId.ToString("D"))
            .Select(message => EF.Property<string>(message, "PayloadJson")).ToArrayAsync(ct);
        Assert.IsTrue(latest.Select(payload => JsonSerializer.Deserialize<JsonElement>(payload)).Any(payload =>
            payload.GetProperty("links").GetArrayLength() == count &&
            payload.GetProperty("complete").GetBoolean()));
    }

    [TestMethod]
    public async Task AcceptanceBeforePricingReservationAcknowledgementReusesReservedCase()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var store = new OperationsCaseStore(db);
        var created = await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
            input.AccountId, input.ExecutiveUserId, "FCL", 1, 1m, input.ActorUserId, "CN", "CR",
            "{\"cargoDescription\":\"Reserved\"}"), ct);
        var reservation = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = created.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_LINK", LinkedBy = Guid.NewGuid()
        };
        db.CaseQuoteLinks.Add(reservation);
        await db.SaveChangesAsync(ct);
        var next = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var result = await store.CreateAcceptedQuoteAsync(input, ct);
        var retry = await store.CreateAcceptedQuoteAsync(input with { SourceEventId = Guid.NewGuid() }, ct);
        Assert.AreEqual(created.Id, result.Id);
        Assert.AreEqual(created.Id, retry.Id);
        Assert.AreEqual(next, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        Assert.AreEqual("ACCEPTED", (await db.CaseQuoteLinks.SingleAsync(x => x.Id == reservation.Id, ct)).Status);
    }

    [TestMethod]
    public async Task SameAirReservationUpgradeThenAcceptanceDoesNotAllocateAnotherIdtra()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var store = new OperationsCaseStore(db);
        var created = await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
            input.AccountId, input.ExecutiveUserId, "AIR", 1, 1m, input.ActorUserId, "US", "CR",
            "{\"transportType\":\"AIR\",\"cargoDescription\":\"Reserved AIR\"}"), ct);
        var prior = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = created.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_LINK", LinkedBy = input.ActorUserId
        };
        var upgrade = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = created.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_OPERATIONAL", LinkedBy = input.ActorUserId
        };
        db.CaseQuoteLinks.AddRange(prior, upgrade);
        await db.SaveChangesAsync(ct);
        await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, upgrade, false, ct);
        await db.SaveChangesAsync(ct);
        Assert.AreEqual("REPLACED", prior.Status);
        Assert.AreEqual("PENDING_LINK", upgrade.Status);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["shipmentMode"] = "AirConsol";
        payload["transportType"] = "AIR";
        payload["equipment"] = new System.Text.Json.Nodes.JsonArray();
        payload["historicalIdtra"] = created.Idtra;
        payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[]{ created.Idtra });
        var accepted = input with { ModalityCode = "AirConsol", CommercialSnapshotJson = payload.ToJsonString() };
        var next = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        Assert.AreEqual(created.Id, (await store.CreateAcceptedQuoteAsync(accepted, ct)).Id);
        Assert.AreEqual(created.Id, (await store.CreateAcceptedQuoteAsync(accepted with { SourceEventId = Guid.NewGuid() }, ct)).Id);
        Assert.AreEqual(next, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        Assert.AreEqual("ACCEPTED", (await db.CaseQuoteLinks.SingleAsync(x => x.Id == upgrade.Id, ct)).Status);
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteOptionId == input.AcceptedOptionId, ct));
    }

    [TestMethod]
    public async Task ReplacementBeforeReservationAcknowledgementKeepsBothCasesAndAcceptsOnlyNewIdtra()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), []);
        var store = new OperationsCaseStore(db);
        var prior = await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
            input.AccountId, input.ExecutiveUserId, "FCL", 1, 1m, input.ActorUserId, "CN", "CR",
            "{\"cargoDescription\":\"Previous case\"}"), ct);
        var target = await store.CreateManualAsync(new CreateManualCaseCommand(input.CompanyId,
            input.AccountId, input.ExecutiveUserId, "FCL", 1, 1m, input.ActorUserId, "CN", "CR",
            "{\"cargoDescription\":\"Chosen case\"}"), ct);
        var oldLink = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = prior.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_LINK", LinkedBy = input.ActorUserId
        };
        var newLink = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = target.Id, QuoteId = input.AcceptedOptionId, QuoteOptionId = input.AcceptedOptionId,
            Status = "PENDING_REPLACEMENT", LinkedBy = input.ActorUserId
        };
        db.CaseQuoteLinks.AddRange(oldLink, newLink);
        await db.SaveChangesAsync(ct);
        var payload = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
        payload["historicalIdtra"] = target.Idtra;
        payload["historicalIdtras"] = JsonSerializer.SerializeToNode(new[]{ target.Idtra });
        var linked = input with { CommercialSnapshotJson = payload.ToJsonString() };
        var next = await OperationsCaseStore.ReadNextIdtraAsync(db, ct);
        var result = await store.CreateAcceptedQuoteAsync(linked, ct);
        Assert.AreEqual(target.Id, result.Id);
        Assert.AreEqual(next, await OperationsCaseStore.ReadNextIdtraAsync(db, ct));
        Assert.AreEqual("REPLACED", (await db.CaseQuoteLinks.SingleAsync(x => x.Id == oldLink.Id, ct)).Status);
        Assert.AreEqual("ACCEPTED", (await db.CaseQuoteLinks.SingleAsync(x => x.Id == newLink.Id, ct)).Status);
        Assert.IsNull((await db.Cases.SingleAsync(x => x.Id == prior.Id, ct)).SourceQuoteId);
        Assert.AreEqual(1, await db.Cases.CountAsync(x => x.SourceQuoteId == input.QuoteId, ct));
        Assert.AreEqual(target.Id, (await store.CreateAcceptedQuoteAsync(linked, ct)).Id);
    }

    [TestMethod]
    public async Task CostAllocationDistinguishesOtherOptionsAndRetiredLinksFromSharedAcceptedOption()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var store = new OperationsCaseStore(db);
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            actor, Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()]);
        var created = await store.CreateAcceptedQuoteAsync(input, ct);
        var other = await store.CreateAcceptedQuoteAsync(Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            input.AccountId, actor, input.CompanyId, Guid.NewGuid(), [Guid.NewGuid()]), ct);
        var operation = await db.Cases.SingleAsync(x => x.Id == created.Id, ct);
        var snapshot = await db.AcceptedQuoteSnapshots.SingleAsync(x => x.CaseId == created.Id, ct);
        var otherCase = await db.Cases.SingleAsync(x => x.Id == other.Id, ct);
        var otherLink = await db.CaseQuoteLinks.SingleAsync(x => x.CaseId == other.Id, ct);
        otherCase.SourceQuoteId = input.QuoteId;
        otherLink.QuoteId = input.QuoteId;
        var retired = new Dhole.Operations.Domain.Models.OperationsCaseQuoteLink {
            CaseId = other.Id, QuoteId = input.QuoteId, QuoteOptionId = input.AcceptedOptionId,
            Status = "REPLACED", LinkedBy = actor
        };
        db.CaseQuoteLinks.Add(retired);
        await db.SaveChangesAsync(ct);

        Assert.IsTrue(await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct));
        retired.Status = "ACCEPTED";
        await db.SaveChangesAsync(ct);
        Assert.IsFalse(await OperationsCostRevisionReference.HasUnambiguousAllocationAsync(db, operation, snapshot, ct));
    }

    [TestMethod]
    public async Task QuoteServiceProposalPersistsOnMigratedPostgresAndRejectsDuplicateRetry()
    {
        await using var db = Db();
        await db.Database.MigrateAsync();
        var ct = CancellationToken.None;
        var actor = Guid.NewGuid();
        var input = Quote(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            actor, Guid.NewGuid(), Guid.NewGuid(), [Guid.NewGuid()]);
        var created = await new OperationsCaseStore(db).CreateAcceptedQuoteAsync(input, ct);
        var original = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        var catalogId = Guid.NewGuid();
        var idempotencyKey = Guid.NewGuid();
        Dhole.Operations.Domain.Models.OperationsCaseServiceLine Proposal(string source) => new()
        {
            CaseId = created.Id, PricingServiceId = catalogId, IdempotencyKey = idempotencyKey,
            ServiceCode = "INSURANCE", ServiceName = "Seguro", Source = source,
            RequiresPricingReview = true, ReviewStatus = "PENDING_QUOTE", CreatedBy = actor
        };
        db.CaseServiceLines.Add(Proposal(OperationsQuoteComparison.QuoteProposalSource));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var saved = await db.CaseServiceLines.AsNoTracking().SingleAsync(x =>
            x.CaseId == created.Id && x.Source == OperationsQuoteComparison.QuoteProposalSource, ct);
        Assert.AreEqual<Guid?>(catalogId, saved.PricingServiceId);
        Assert.AreEqual("PENDING_QUOTE", saved.ReviewStatus);
        Assert.IsTrue(saved.RequiresPricingReview);
        Assert.AreEqual(1, await db.CaseServiceLines.CountAsync(x => x.CaseId == created.Id && x.Source == "QUOTED", ct));
        var after = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleAsync(x => x.CaseId == created.Id, ct);
        Assert.AreEqual(original.SnapshotJson, after.SnapshotJson);

        db.CaseServiceLines.Add(Proposal(OperationsQuoteComparison.QuoteProposalSource));
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(async () => { await db.SaveChangesAsync(ct); });
        Assert.AreEqual(Npgsql.PostgresErrorCodes.UniqueViolation, (duplicate.InnerException as Npgsql.PostgresException)?.SqlState);
        db.ChangeTracker.Clear();

        db.CaseServiceLines.Add(Proposal("UNRECOGNIZED_SOURCE"));
        var invalid = await Assert.ThrowsAsync<DbUpdateException>(async () => { await db.SaveChangesAsync(ct); });
        Assert.AreEqual(Npgsql.PostgresErrorCodes.CheckViolation, (invalid.InnerException as Npgsql.PostgresException)?.SqlState);
    }
}
