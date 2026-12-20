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
    public async Task CargoInvalidationSurvivesWorkerRestartAndDuplicateRedisDelivery()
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
        var caseId = Guid.NewGuid();
        const string type = "operations.case.cargo.changed.v1";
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
            await using var scope = services.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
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
        try
        {
            await using (var setup = services.CreateAsyncScope())
                await setup.ServiceProvider.GetRequiredService<OperationsDbContext>().Database.MigrateAsync(ct);
            await Add(2);
            await publisher.StartAsync(ct);
            await consumer.StartAsync(ct);
            await Until(async ()=>await Receipts()==1 && published.Count==1);
            await consumer.StopAsync(ct); consumer.Dispose();
            // Replay exact message after a consumer restart; the durable receipt suppresses duplicate notification.
            var first = (await db.StreamRangeAsync(stream)).Single();
            await db.StreamAddAsync(stream,first.Values);
            // A second change occurs while the consumer is offline.
            await Add(3);
            await Until(async ()=>await db.StreamLengthAsync(stream)==3);
            consumer = new OperationsInboxConsumer(scopes,redis,config,NullLogger<OperationsInboxConsumer>.Instance);
            await consumer.StartAsync(ct);
            await Until(async ()=>await Receipts()==2 && published.Count==2 &&
                (await db.StreamPendingAsync(stream,group)).PendingMessageCount==0);
            Assert.HasCount(2,published.Distinct().ToArray());
            await using var verify = services.CreateAsyncScope();
            var context = verify.ServiceProvider.GetRequiredService<OperationsDbContext>();
            Assert.HasCount(2,await context.OutboxMessages.Where(x=>x.EventName==type && x.Status==OutboxMessageStatus.Processed).ToArrayAsync(ct));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await consumer.StopAsync(cleanup.Token); consumer.Dispose();
            await publisher.StopAsync(cleanup.Token); publisher.Dispose();
            await subscription.UnsubscribeAsync();
            await db.KeyDeleteAsync(stream);
            await using var drop = new NpgsqlCommand($"DROP DATABASE {name} WITH (FORCE)",admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
