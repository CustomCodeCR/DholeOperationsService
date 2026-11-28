using System.Text.Json;
using Dhole.Operations.Api.Hubs;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace Dhole.Operations.Api.Realtime;

/// <summary>Case and company-scoped dashboard invalidations; REST remains the authority for data.</summary>
public sealed class OperationsRealtimeRelay(
    IConnectionMultiplexer redis,
    IHubContext<OperationsHub> hub,
    IServiceScopeFactory scopes,
    OperationsRealtimeSubscriptions subscriptions,
    ILogger<OperationsRealtimeRelay> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var subscriber = redis.GetSubscriber();
        var channel = RedisChannel.Literal("dhole.operations.realtime");
        await subscriber.SubscribeAsync(channel, async (_, message) =>
        {
            try
            {
                using var root = JsonDocument.Parse(message.ToString());
                var obj = root.RootElement;
                if (!obj.TryGetProperty("payload", out var payload) ||
                    payload.ValueKind != JsonValueKind.String) return;
                using var inner = JsonDocument.Parse(payload.GetString()!);
                if (!inner.RootElement.TryGetProperty("caseId", out var id) ||
                    !Guid.TryParse(id.GetString(), out var caseId)) return;
                var eventId = obj.TryGetProperty("eventId", out var eid) ? eid.GetString() : null;
                var eventName = obj.TryGetProperty("type", out var type) ? type.GetString() : null;
                // Group membership granted at join time cannot authorize a later
                // delivery after a team reassignment. Recheck the current database
                // ACL for each local connection; never forward the original payload.
                foreach (var subscription in subscriptions.ForCase(caseId))
                {
                    try
                    {
                        using var recipientScope = scopes.CreateScope();
                        var access = recipientScope.ServiceProvider.GetRequiredService<OperationsCaseAccess>();
                        if (!OperationsCaseAccess.HasScope(subscription.User, "operations.realtime.read") ||
                            !await access.CanReadAsync(caseId, subscription.User, stoppingToken))
                        {
                            if (subscriptions.Remove(subscription))
                                await hub.Clients.Client(subscription.ConnectionId)
                                    .SendAsync("operationsAccessRevoked", cancellationToken: stoppingToken);
                            continue;
                        }
                        if (subscriptions.IsCurrent(subscription))
                            await hub.Clients.Client(subscription.ConnectionId)
                                .SendAsync("operationsChanged", new { eventId, eventName = "operations.changed", caseId }, stoppingToken);
                    }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        // Fail closed for this connection. An ACL query outage
                        // cannot authorize delivery; REST recovery remains available.
                        logger.LogWarning("Operations recipient authorization or delivery failed ({ErrorType})", error.GetType().Name);
                    }
                }

                // A dashboard cannot subscribe to a case that does not yet exist
                // or is not yet assigned. Resolve the persisted tenant rather
                // than trusting the stream payload, and send no case metadata.
                if (eventName?.StartsWith("operations.", StringComparison.Ordinal) != true) return;
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                var company = await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
                    .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(stoppingToken);
                await hub.Clients.Group("operations:dashboard:admin")
                    .SendAsync("operationsDashboardChanged", cancellationToken: stoppingToken);
                if (company.HasValue)
                    await hub.Clients.Group($"operations:dashboard:{company.Value:N}")
                        .SendAsync("operationsDashboardChanged", cancellationToken: stoppingToken);
            }
            catch (Exception ex) { logger.LogWarning("Operations realtime invalidation failed ({ErrorType})", ex.GetType().Name); }
        });
        try { await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await subscriber.UnsubscribeAsync(channel); }
    }
}
