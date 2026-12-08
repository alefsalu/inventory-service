using System.Text.Json;
using Inventory.Application.Abstractions;
using StackExchange.Redis;

namespace Inventory.Infrastructure.Redis;

public sealed class RedisIdempotencyStore : IIdempotencyStore
{
    private const string KeyPrefix = "inventory:idempotency:";
    private static readonly TimeSpan InProgressTtl = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IConnectionMultiplexer _redis;

    public RedisIdempotencyStore(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    public async Task<IdempotencyCheckResult> TryBeginAsync(
        string scopeKey,
        string requestHash,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ct.ThrowIfCancellationRequested();

        var db = _redis.GetDatabase();
        var redisKey = BuildKey(scopeKey);
        var inProgressRecord = new IdempotencyRecord(requestHash, false, 0, null, null);
        var serialized = JsonSerializer.Serialize(inProgressRecord, JsonOptions);

        var acquired = await db.StringSetAsync(redisKey, serialized, InProgressTtl, When.NotExists);
        if (acquired)
        {
            return new IdempotencyCheckResult.New();
        }

        var existingValue = await db.StringGetAsync(redisKey);
        if (!existingValue.HasValue)
        {
            // Key expired between SET NX and GET; try once more to acquire.
            if (await db.StringSetAsync(redisKey, serialized, InProgressTtl, When.NotExists))
            {
                return new IdempotencyCheckResult.New();
            }

            existingValue = await db.StringGetAsync(redisKey);
            if (!existingValue.HasValue)
            {
                return new IdempotencyCheckResult.InProgress();
            }
        }

        var existingRecord = JsonSerializer.Deserialize<IdempotencyRecord>(existingValue.ToString(), JsonOptions);
        if (existingRecord is null)
        {
            return new IdempotencyCheckResult.InProgress();
        }

        if (!string.Equals(existingRecord.RequestHash, requestHash, StringComparison.Ordinal))
        {
            return new IdempotencyCheckResult.PayloadMismatch();
        }

        if (existingRecord.Completed)
        {
            return new IdempotencyCheckResult.Replay(
                existingRecord.StatusCode,
                existingRecord.ResponseBody ?? string.Empty,
                existingRecord.ContentType ?? "application/json");
        }

        return new IdempotencyCheckResult.InProgress();
    }

    public async Task CompleteAsync(
        string scopeKey,
        string requestHash,
        int statusCode,
        string responseBody,
        string contentType,
        TimeSpan ttl,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ct.ThrowIfCancellationRequested();

        var db = _redis.GetDatabase();
        var redisKey = BuildKey(scopeKey);
        var completedRecord = new IdempotencyRecord(requestHash, true, statusCode, responseBody, contentType);
        var serialized = JsonSerializer.Serialize(completedRecord, JsonOptions);

        await db.StringSetAsync(redisKey, serialized, ttl);
    }

    public async Task AbandonAsync(string scopeKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);
        ct.ThrowIfCancellationRequested();

        var db = _redis.GetDatabase();
        await db.KeyDeleteAsync(BuildKey(scopeKey));
    }

    private static string BuildKey(string scopeKey) => $"{KeyPrefix}{scopeKey}";

    private sealed record IdempotencyRecord(
        string RequestHash,
        bool Completed,
        int StatusCode,
        string? ResponseBody,
        string? ContentType);
}
