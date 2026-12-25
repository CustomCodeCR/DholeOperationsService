using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Net.Http.Json;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Application.DependencyInjection;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Api.Hubs;
using Dhole.Operations.Api.Realtime;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Integrations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Text.Json;
using CustomCodeFramework.Messaging.Outbox;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Workers.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using StackExchange.Redis;

namespace Dhole.Operations.IntegrationTests;

[TestClass]
public sealed class OperationsCargoRealtimePostgresTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task CaseInvalidationSurvivesWorkerRestartAndDuplicateRedisDelivery(bool urgency)
    {
        var connection = Environment.GetEnvironmentVariable("DHOLE_TEST_POSTGRES");
        var redisPort = Environment.GetEnvironmentVariable("DHOLE_TEST_REDIS_PORT");
        if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(redisPort))
            Assert.Inconclusive("PostgreSQL and Redis are required.");
        var name = "cargo_qa_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {name}",admin)) await create.ExecuteNonQueryAsync();
        using var redis = await ConnectionMultiplexer.ConnectAsync("127.0.0.1:"+redisPort+",abortConnect=true");
        var stream = "dhole.qa."+name; var group = "cargo-qa";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["Redis:Streams:Name"] = stream, ["Redis:Streams:ConsumerGroup"] = group,
            ["Redis:Streams:ConsumerName"] = "owner", ["OperationsChecklist:Enabled"] = "false"
        }).Build();
        var connectionBuilder = new NpgsqlConnectionStringBuilder(connection) { Database = name, Pooling = false };
        var services = new ServiceCollection().AddDbContext<OperationsDbContext>(o=>o.UseNpgsql(connectionBuilder.ConnectionString)).BuildServiceProvider();
        await using var ownedServices = services;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var caseId = Guid.Empty;
        var actor=Guid.NewGuid();
        var type = urgency ? "operations.case.updated.v1" : "operations.case.cargo.changed.v1";
        WebApplication? app = null;
        var published = new ConcurrentQueue<Guid>();
        var channel = RedisChannel.Literal("dhole.operations.realtime");
        var subscription = await redis.GetSubscriber().SubscribeAsync(channel);
        subscription.OnMessage(message =>
        {
            using var document = JsonDocument.Parse(message.Message.ToString());
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() != type) return;
            using var data = JsonDocument.Parse(root.GetProperty("payload").GetString()!);
            if (data.RootElement.GetProperty("caseId").GetGuid() == caseId)
                published.Enqueue(root.GetProperty("eventId").GetGuid());
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = timeout.Token;
        var db = redis.GetDatabase();
        async Task Add(long version)
        {
            if (urgency)
            {
                using var http = app!.GetTestClient();
                http.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
                using var response = await http.PatchAsJsonAsync($"/api/operations/cases/{caseId}/urgency",
                    new { isUrgent = version % 2 == 0, expectedVersion = version - 1 }, ct);
                response.EnsureSuccessStatusCode();
                return;
            }

            await using var scope = services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            var operation=await context.Cases.SingleAsync(x=>x.Id==caseId,ct);
            operation.Version=version;
            operation.OpeningDataJson = JsonSerializer.Serialize(new
            {
                equipmentUnits = new[] { new { containerNumber = $"REALTIME-CONT-{version}" } }
            });
            context.OutboxMessages.Add(OperationsOutboxFactory.Create(type,JsonSerializer.Serialize(new {caseId,version})));
            await context.SaveChangesAsync(ct);
        }
        async Task Until(Func<Task<bool>> condition)
        {
            while (!await condition()) await Task.Delay(100,ct);
        }
        async Task<int> Receipts()
        {
            await using var scope = services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<OperationsDbContext>().InboxMessages
                .CountAsync(x=>x.EventName==type,ct);
        }
        var publisher = new OperationsOutboxPublisher(scopes,redis,config,NullLogger<OperationsOutboxPublisher>.Instance);
        var consumer = new OperationsInboxConsumer(scopes,redis,config,NullLogger<OperationsInboxConsumer>.Instance);
        HubConnection? client=null;
        try
        {
            await using (var setup = services.CreateAsyncScope())
            {
                var seedContext=setup.ServiceProvider.GetRequiredService<OperationsDbContext>();
                await seedContext.Database.MigrateAsync(ct);
                caseId=(await new CreateManualCaseHandler(new OperationsCaseStore(seedContext)).HandleAsync(
                    new CreateManualCaseCommand(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),"LCL",1,1m,actor),ct)).Id;
            }
            var builder=WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddDbContext<OperationsDbContext>(o=>o.UseNpgsql(connectionBuilder.ConnectionString));
            builder.Services.AddScoped<OperationsCaseAccess>();
            builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
            builder.Services.AddScoped<OperationsItineraryCatalog>();
            builder.Services.AddOperationsApplication();
            builder.Services.AddScoped<OperationsAssignedUserLabels>();
            builder.Services.AddScoped<OperationsAuthUserVerifier>();
            builder.Services.AddScoped<OperationsCrmAccountResolver>();
            builder.Services.AddHttpClient();
            builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
            builder.Services.AddSingleton<OperationsRealtimeSubscriptions>();
            builder.Services.AddSignalR();
            builder.Services.AddHostedService<OperationsRealtimeRelay>();
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions,RealtimeAuth>("test",_=>{});
            builder.Services.AddAuthorization(o=>o.AddPolicy("OperationsRealtimeRead",p=>p.RequireAssertion(c=>OperationsCaseAccess.HasScope(c.User,"operations.realtime.read"))));
            app=builder.Build();
            app.UseAuthentication();app.UseAuthorization();
            app.MapHub<OperationsHub>("/hub");
            app.MapOperationsCargoDetailEndpoints();
            app.MapOperationsEndpoints();
            await app.StartAsync(ct);
            HubConnection Connect(string token) => new HubConnectionBuilder().WithUrl("http://localhost/hub",o=>{
                o.Transports=HttpTransportType.LongPolling;
                o.AccessTokenProvider=()=>Task.FromResult<string?>(token);
                o.HttpMessageHandlerFactory=_=>app!.GetTestServer().CreateHandler();
            }).WithAutomaticReconnect().Build();
            // Use the real hub protocol and HTTP authorization, not a mocked hub context.
            client=Connect(actor.ToString());
            var received=new ConcurrentQueue<long>();
            using var registration=client.On<JsonElement>("operationsChanged",message=>{
                if(message.GetProperty("caseId").GetGuid()==caseId && message.GetProperty("sourceEventName").GetString()==type)
                    received.Enqueue(message.GetProperty("version").GetInt64());
            });
            await client.StartAsync(ct);
            await client.InvokeAsync("JoinCase",caseId,ct);
            await using (var unauthorized=Connect("denied"))
            {
                await unauthorized.StartAsync(ct);
                await Assert.ThrowsExactlyAsync<HubException>(()=>unauthorized.InvokeAsync("JoinCase",caseId,ct));
            }
            await Add(2);
            await using var faultScope = services.CreateAsyncScope();
            var faultDb = faultScope.ServiceProvider.GetRequiredService<OperationsDbContext>();
            await faultDb.Database.ExecuteSqlRawAsync(
                "ALTER TABLE operations.inbox_messages ADD CONSTRAINT test_transient_receipt_failure CHECK (false);", ct);
            await db.StreamCreateConsumerGroupAsync(stream, group, "0-0", createStream: true);
            await publisher.StartAsync(ct);
            await consumer.StartAsync(ct);
            await Until(async () => (await db.StreamPendingMessagesAsync(stream, group, 1, "owner"))
                .Any(entry => entry.DeliveryCount >= 2));
            Assert.IsEmpty(published);
            Assert.AreEqual(0, await Receipts());
            await faultDb.Database.ExecuteSqlRawAsync(
                "ALTER TABLE operations.inbox_messages DROP CONSTRAINT test_transient_receipt_failure;", ct);
            await Until(async ()=>await Receipts()==1 && published.Count==1 && received.Contains(2));
            await client.StopAsync(ct);
            await consumer.StopAsync(ct); consumer.Dispose();
            // Replay exact message after a consumer restart; the durable receipt suppresses duplicate notification.
            var first = (await db.StreamRangeAsync(stream)).Single(e=>e.Values.Any(v=>v.Value.ToString()==type));
            await db.StreamAddAsync(stream,first.Values);
            // A second change occurs while the consumer is offline.
            await Add(3);
            await Until(async ()=>(await db.StreamRangeAsync(stream)).Count(e=>e.Values.Any(v=>v.Value.ToString()==type))==3);
            consumer = new OperationsInboxConsumer(scopes,redis,config,NullLogger<OperationsInboxConsumer>.Instance);
            await consumer.StartAsync(ct);
            await Until(async ()=>await Receipts()==2 && published.Count==2 &&
                (await db.StreamPendingAsync(stream,group)).PendingMessageCount==0);
            Assert.HasCount(2,published.Distinct().ToArray());
            // Rejoining after a disconnect recovers from the current REST snapshot;
            // subsequent changes arrive over the authenticated SignalR connection.
            await client.StartAsync(ct);
            await client.InvokeAsync("JoinCase",caseId,ct);
            using (var http=app.GetTestClient())
            {
                http.DefaultRequestHeaders.Authorization=new("Bearer",actor.ToString());
                var path = urgency ? $"/api/operations/cases/{caseId}" : $"/api/operations/cases/{caseId}/cargo-detail/";
                var snapshot = await http.GetFromJsonAsync<JsonElement>(path, ct);
                Assert.AreEqual(3L, snapshot.GetProperty("version").GetInt64());
                if (urgency) Assert.IsFalse(snapshot.GetProperty("isUrgent").GetBoolean());
            }
            await Add(4);
            await Until(async ()=>{
                await using var check=services.CreateAsyncScope();
                var receiptContext=check.ServiceProvider.GetRequiredService<OperationsDbContext>();
                return await Receipts()==3 && received.Contains(4) &&
                    await receiptContext.OutboxMessages.CountAsync(x=>x.EventName==type && x.Status==OutboxMessageStatus.Processed,ct)==3;
            });
            Assert.AreEqual(1,received.Count(x=>x==2));
            if (!urgency)
            {
                using var http = app.GetTestClient();
                http.DefaultRequestHeaders.Authorization = new("Bearer", actor.ToString());
                var current = await http.GetFromJsonAsync<JsonElement>("/api/operations/cases?includeOperationalReferences=true&q=realtime-cont-4", ct);
                Assert.AreEqual(caseId, current.GetProperty("items").EnumerateArray().Single().GetProperty("id").GetGuid());
                var previous = await http.GetFromJsonAsync<JsonElement>("/api/operations/cases?includeOperationalReferences=true&q=realtime-cont-3", ct);
                Assert.AreEqual(0, previous.GetProperty("total").GetInt32());
            }
            await using var verify = services.CreateAsyncScope();
            var context = verify.ServiceProvider.GetRequiredService<OperationsDbContext>();
            Assert.HasCount(3,await context.OutboxMessages.Where(x=>x.EventName==type && x.Status==OutboxMessageStatus.Processed).ToArrayAsync(ct));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if(client is not null) await client.DisposeAsync();
            if(app is not null) {await app.StopAsync(cleanup.Token);await app.DisposeAsync();}
            await consumer.StopAsync(cleanup.Token); consumer.Dispose();
            await publisher.StopAsync(cleanup.Token); publisher.Dispose();
            await subscription.UnsubscribeAsync();
            await db.KeyDeleteAsync(stream);
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name} WITH (FORCE)",admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
    private sealed class RealtimeAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var token=Request.Headers.Authorization.ToString().Replace("Bearer ","");
            var allowed=Guid.TryParse(token,out var id);
            var claims=new List<Claim>{new("sub",allowed?id.ToString():"8bee8cbf-e2f8-41ff-9b11-90ebf42a09b6"),new("scope","operations.realtime.read operations.case.read")};
            if (allowed)
            {
                claims.Add(new("role", "SuperAdmin"));
                claims.Add(new("scope", "dhole.operations.cases.manage-urgency"));
            }
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name)),Scheme.Name)));
        }
    }
}
