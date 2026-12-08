using Inventory.Application.Abstractions;
using StackExchange.Redis;

namespace Inventory.Infrastructure.Redis;

public sealed class RedisRateLimiter : IRateLimiter
{
    private const string KeyPrefix = "inventory:ratelimit:";
    private const long WindowMilliseconds = 60_000;

    private const string AtomicIncrementScript = """
        local current = redis.call('INCR', KEYS[1])
        if current == 1 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
        end
        local pttl = redis.call('PTTL', KEYS[1])
        if pttl < 0 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
            pttl = tonumber(ARGV[1])
        end
        return {current, pttl}
        """;

    private readonly IConnectionMultiplexer _redis;

    public RedisRateLimiter(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    public async Task<RateLimitResult> CheckAsync(string key, int limitPerMinute, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limitPerMinute, 0);
        ct.ThrowIfCancellationRequested();

        var db = _redis.GetDatabase();
        var redisKey = (RedisKey)$"{KeyPrefix}{key}";

        var result = await db.ScriptEvaluateAsync(
            AtomicIncrementScript,
            [redisKey],
            [(RedisValue)WindowMilliseconds]);

        var values = (RedisResult[]?)result;
        if (values is null || values.Length < 2)
        {
            return new RateLimitResult(true, limitPerMinute, limitPerMinute - 1, 0);
        }

        var count = (long)values[0];
        var pttlMs = (long)values[1];

        var allowed = count <= limitPerMinute;
        var remaining = (int)Math.Max(0, limitPerMinute - count);
        var retryAfterSeconds = allowed ? 0 : Math.Max(1, (int)Math.Ceiling(pttlMs / 1000.0));

        return new RateLimitResult(allowed, limitPerMinute, remaining, retryAfterSeconds);
    }
}
