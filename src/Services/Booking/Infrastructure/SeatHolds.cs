using StackExchange.Redis;

namespace Ticketing.Booking.Infrastructure;

/// <summary>
/// Short-lived claims on seats. This is a fast first gate, not the final word:
/// a hold can expire while a payment is still running, so SQL decides who gets a ticket.
/// </summary>
public sealed class SeatHolds(IConnectionMultiplexer redis, string keyPrefix)
{
    // All or nothing. A script runs as one step, so no other buyer can slip between the check and the writes.
    // (Redis guarantees this; Garnet only with --lua-transaction-mode.)
    private const string Acquire = """
        for i = 1, #KEYS do
          if redis.call('exists', KEYS[i]) == 1 then return 0 end
        end
        for i = 1, #KEYS do
          redis.call('set', KEYS[i], ARGV[1], 'PX', ARGV[2])
        end
        return 1
        """;

    // Compare and delete: remove a key only if it is still ours. A plain DEL could remove
    // a hold that expired and was then taken by someone else.
    private const string Release = """
        local released = 0
        for i = 1, #KEYS do
          if redis.call('get', KEYS[i]) == ARGV[1] then
            released = released + redis.call('del', KEYS[i])
          end
        end
        return released
        """;

    public async Task<bool> TryHoldAsync(Guid eventId, IEnumerable<Guid> seatIds, Guid holderId, TimeSpan ttl)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            Acquire, Keys(eventId, seatIds), [holderId.ToString(), (long)ttl.TotalMilliseconds]);
        return (int)result == 1;
    }

    public async Task<int> ReleaseAsync(Guid eventId, IEnumerable<Guid> seatIds, Guid holderId)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            Release, Keys(eventId, seatIds), [holderId.ToString()]);
        return (int)result;
    }

    /// <summary>
    /// For clean-up after the real work is saved. If Redis is down the hold simply runs out by itself, and the
    /// SQL tables, not Redis, decide who owns a seat. Returns false when the release did not happen.
    /// </summary>
    public async Task<bool> TryReleaseAsync(Guid eventId, IEnumerable<Guid> seatIds, Guid holderId)
    {
        try
        {
            await ReleaseAsync(eventId, seatIds, holderId);
            return true;
        }
        catch (RedisException)
        {
            return false;
        }
    }

    // A marker saying "this request is being worked on", so a double click is not mistaken for a rival buyer.
    // The same two scripts, on one key. The customer's length keeps "a:b" + "c" apart from "a" + "b:c".
    public async Task<bool> TryStartRequestAsync(string customerId, string requestKey, Guid holderId, TimeSpan ttl)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            Acquire, [Request(customerId, requestKey)], [holderId.ToString(), (long)ttl.TotalMilliseconds]);
        return (int)result == 1;
    }

    public async Task FinishRequestAsync(string customerId, string requestKey, Guid holderId)
    {
        try
        {
            await redis.GetDatabase().ScriptEvaluateAsync(
                Release, [Request(customerId, requestKey)], [holderId.ToString()]);
        }
        catch (RedisException)
        {
            // The marker expires by itself.
        }
    }

    private RedisKey Request(string customerId, string requestKey) =>
        $"{keyPrefix}:request:{customerId.Length}:{customerId}:{requestKey}";

    // The {braces} make Redis Cluster put all seats of one event on one node, which a multi-key script needs.
    private RedisKey[] Keys(Guid eventId, IEnumerable<Guid> seatIds) =>
        [.. seatIds.Select(seatId => (RedisKey)$"{keyPrefix}:{{{eventId}}}:{seatId}")];
}
