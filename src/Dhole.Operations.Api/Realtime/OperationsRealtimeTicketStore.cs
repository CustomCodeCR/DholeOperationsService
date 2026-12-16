using System.Security.Cryptography;
using StackExchange.Redis;

namespace Dhole.Operations.Api.Realtime;

/// <summary>Opaque, short-lived, Operations-only WebSocket credentials. Redeeming
/// a ticket atomically deletes it; the original JWT is revalidated by JwtBearer.</summary>
public sealed class OperationsRealtimeTicketStore(IConnectionMultiplexer redis)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);
    private const string Prefix = "dhole:operations:realtime:ticket:v1:";
    public static bool IsSupportedToken(string? token) =>
        !string.IsNullOrWhiteSpace(token) && token.Length <= 32768;
    public static bool IsValidTicket(string? ticket) =>
        ticket is { Length: 64 } && ticket.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    public async Task<string> IssueAsync(string token)
    {
        if (!IsSupportedToken(token)) throw new ArgumentException("Unsupported credential.", nameof(token));
        var db = redis.GetDatabase();
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            if (await db.StringSetAsync(Prefix + ticket, token, Lifetime, When.NotExists))
                return ticket;
        }
        throw new InvalidOperationException("Unable to allocate realtime ticket.");
    }
    public async Task<string?> RedeemAsync(string? ticket)
    {
        if (!IsValidTicket(ticket)) return null;
        // Atomic GET+DEL works across multiple API replicas; never read then delete.
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            "local v=redis.call('GET',KEYS[1]); if v then redis.call('DEL',KEYS[1]); end; return v",
            new RedisKey[] { Prefix + ticket }, Array.Empty<RedisValue>());
        return result.IsNull ? null : (string?)result;
    }
}
