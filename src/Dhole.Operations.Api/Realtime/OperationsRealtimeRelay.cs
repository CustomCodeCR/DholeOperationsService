using System.Text.Json;
using Dhole.Operations.Api.Hubs;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace Dhole.Operations.Api.Realtime;

/// <summary>Case and company-scoped invalidations; REST remains authoritative.
/// Case delivery is authorized against current memberships, not a stale group.</summary>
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
        async void Relay(RedisChannel _, RedisValue message)
        {
            try
            {
                using var root = JsonDocument.Parse(message.ToString());
                var obj = root.RootElement;
                if (obj.ValueKind != JsonValueKind.Object ||
                    !obj.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.String ||
                    !obj.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String ||
                    !obj.TryGetProperty("eventId", out var eid) || eid.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(eid.GetString(), out var eventId) || eventId == Guid.Empty) return;
                var projection = Dhole.Operations.Domain.Services.OperationsRealtimeEnvelope.Parse(type.GetString()!, payload.GetString()!);
                if (projection is null) return;
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
                Guid? company = null;
                if (projection.CaseId is Guid caseId)
                {
                    company = await db.Cases.AsNoTracking().Where(c => c.Id == caseId)
                        .Select(c => (Guid?)c.CompanyId).SingleOrDefaultAsync(stoppingToken);
                    foreach (var subscription in subscriptions.ForCase(caseId))
                        await DeliverAsync(subscription, eventId, true, stoppingToken, projection.Version, type.GetString(), projection.CostOnly, projection.CommercialOnly, projection.CostLineId);
                }
                else if (projection.TeamId is Guid teamId)
                {
                    company = await db.Teams.AsNoTracking().Where(t => t.Id == teamId)
                        .Select(t => (Guid?)t.CompanyId).SingleOrDefaultAsync(stoppingToken);
                    // Team membership can alter visibility of cases other than
                    // those currently assigned to that team (supervisors/heads).
                    // Recheck, but never send unrelated case or team identifiers.
                    foreach (var subscription in subscriptions.All())
                        await DeliverAsync(subscription, eventId, false, stoppingToken);
                }
                else if (projection.InventoryId is Guid inventoryId)
                    company=await db.InventoryItems.AsNoTracking().Where(x=>x.Id==inventoryId).Select(x=>(Guid?)x.CompanyId).SingleOrDefaultAsync(stoppingToken);
                else if (projection.ScheduleId is Guid scheduleId)
                {
                    var schedule = await db.ConsolidationSchedules.AsNoTracking().Where(s => s.Id == scheduleId)
                        .Select(s => new { s.CompanyId, s.Source }).SingleOrDefaultAsync(stoppingToken);
                    if (schedule is null) return;
                    if (schedule.Source == "PRICING")
                    {
                        // Shared maritime catalog contains only non-commercial logistics metadata.
                        var companies = await db.Teams.AsNoTracking().Select(t => t.CompanyId)
                            .Union(db.Cases.AsNoTracking().Select(c => c.CompanyId)).Distinct().ToArrayAsync(stoppingToken);
                        foreach (var tenant in companies)
                            await hub.Clients.Group($"operations:dashboard:{tenant:N}").SendAsync("operationsDashboardChanged", new { eventId }, cancellationToken: stoppingToken);
                        await hub.Clients.Group("operations:dashboard:admin").SendAsync("operationsDashboardChanged", new { eventId }, cancellationToken: stoppingToken);
                        return;
                    }
                    company = schedule.CompanyId;
                }
                // Dashboard events intentionally carry no case or team details.
                // Tenant comes from the persisted resource, not the producer payload.
                if (!company.HasValue) return;
                await hub.Clients.Group("operations:dashboard:admin")
                    .SendAsync("operationsDashboardChanged", new { eventId }, cancellationToken: stoppingToken);
                await hub.Clients.Group($"operations:dashboard:{company.Value:N}")
                    .SendAsync("operationsDashboardChanged", new { eventId }, cancellationToken: stoppingToken);
            }
            catch (Exception ex)
            {
                if (!stoppingToken.IsCancellationRequested)
                    logger.LogWarning("Operations realtime invalidation failed ({ErrorType})", ex.GetType().Name);
            }
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await subscriber.SubscribeAsync(channel, Relay);
                break;
            }
            catch (RedisException error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Operations realtime subscription will retry ({ErrorType})", error.GetType().Name);
                await subscriber.UnsubscribeAsync(channel, Relay, CommandFlags.FireAndForget);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        try { await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await subscriber.UnsubscribeAsync(channel, Relay, CommandFlags.FireAndForget); }
    }

    private async Task DeliverAsync(OperationsRealtimeSubscriptions.Subscription subscription, Guid eventId,
        bool notifyChange, CancellationToken ct, long? version = null, string? eventName = null, bool costOnly = false, bool commercialOnly = false, Guid? costLineId = null)
    {
        try
        {
            using var recipientScope = scopes.CreateScope();
            var access = recipientScope.ServiceProvider.GetRequiredService<OperationsCaseAccess>();
            if (!OperationsCaseAccess.HasScope(subscription.User, "operations.realtime.read") ||
                !await access.CanReadDocumentAsync(subscription.CaseId, subscription.User, ct))
            {
                if (subscriptions.Remove(subscription))
                    await hub.Clients.Client(subscription.ConnectionId)
                        .SendAsync("operationsAccessRevoked", cancellationToken: ct);
                return;
            }
            if (notifyChange && subscriptions.IsCurrent(subscription))
                await hub.Clients.Client(subscription.ConnectionId)
                    .SendAsync("operationsChanged", new { eventId, eventName = "operations.changed", sourceEventName = eventName, caseId = subscription.CaseId, version, costOnly, commercialOnly,
                        costLineId = OperationsCaseAccess.HasScope(subscription.User, "operations.cost.read") ? costLineId : null }, ct);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            // Fail closed if the ACL query or delivery fails.
            logger.LogWarning("Operations recipient authorization or delivery failed ({ErrorType})", error.GetType().Name);
        }
    }
}
