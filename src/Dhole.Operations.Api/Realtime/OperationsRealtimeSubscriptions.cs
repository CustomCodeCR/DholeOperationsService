using System.Security.Claims;

namespace Dhole.Operations.Api.Realtime;

/// <summary>Local SignalR subscriptions. Each API replica receives Redis invalidations
/// and delivers only to its own connections after a fresh resource ACL check.</summary>
public sealed class OperationsRealtimeSubscriptions
{
    public sealed record Subscription(string ConnectionId, Guid CaseId, ClaimsPrincipal User);
    private readonly object gate = new();
    private readonly Dictionary<(string ConnectionId, Guid CaseId), Subscription> subscriptions = new();

    public bool TryJoin(string connectionId, Guid caseId, ClaimsPrincipal user)
    {
        if (caseId == Guid.Empty || string.IsNullOrWhiteSpace(connectionId)) return false;
        lock (gate)
        {
            var key = (connectionId, caseId);
            if (!subscriptions.ContainsKey(key) && subscriptions.Keys.Count(x => x.ConnectionId == connectionId) >= 32)
                return false;
            subscriptions[key] = new(connectionId, caseId, user);
            return true;
        }
    }

    public Subscription[] ForCase(Guid caseId)
    {
        lock (gate) return subscriptions.Values.Where(x => x.CaseId == caseId).ToArray();
    }

    public Subscription[] All()
    {
        lock (gate) return subscriptions.Values.ToArray();
    }

    public bool IsCurrent(Subscription subscription)
    {
        lock (gate) return subscriptions.TryGetValue((subscription.ConnectionId, subscription.CaseId), out var current)
            && ReferenceEquals(current, subscription);
    }

    public bool Remove(Subscription subscription)
    {
        lock (gate)
        {
            var key = (subscription.ConnectionId, subscription.CaseId);
            return subscriptions.TryGetValue(key, out var current) && ReferenceEquals(current, subscription) &&
                subscriptions.Remove(key);
        }
    }

    public void Leave(string connectionId, Guid caseId)
    {
        lock (gate) subscriptions.Remove((connectionId, caseId));
    }

    public void Disconnect(string connectionId)
    {
        lock (gate)
            foreach (var key in subscriptions.Keys.Where(x => x.ConnectionId == connectionId).ToArray())
                subscriptions.Remove(key);
    }
}
