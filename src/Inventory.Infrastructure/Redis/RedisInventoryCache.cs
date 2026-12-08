using System.Text.Json;
using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Inventory.Infrastructure.Redis;

public sealed class RedisInventoryCache : IInventoryCache
{
    private const string KeyPrefix = "inventory:item:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<RedisInventoryCache> _logger;

    public RedisInventoryCache(IConnectionMultiplexer redis, ILogger<RedisInventoryCache> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    public async Task<InventoryItemDto?> GetItemAsync(string sku, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ct.ThrowIfCancellationRequested();

        var key = BuildKey(sku);
        try
        {
            var db = _redis.GetDatabase();
            var value = await db.StringGetAsync(key);
            if (!value.HasValue)
            {
                return null;
            }

            return JsonSerializer.Deserialize<InventoryItemDto>(value.ToString(), JsonOptions);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException or JsonException)
        {
            _logger.LogWarning(ex, "Redis cache read failed for key {CacheKey}; falling back to database.", key);
            return null;
        }
    }

    public async Task SetItemAsync(InventoryItemDto item, TimeSpan ttl, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ct.ThrowIfCancellationRequested();

        var key = BuildKey(item.Sku);
        try
        {
            var db = _redis.GetDatabase();
            var payload = JsonSerializer.Serialize(item, JsonOptions);
            await db.StringSetAsync(key, payload, ttl);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogWarning(ex, "Redis cache write failed for key {CacheKey}; continuing without cache.", key);
        }
    }

    public async Task RemoveItemAsync(string sku, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ct.ThrowIfCancellationRequested();

        var key = BuildKey(sku);
        try
        {
            var db = _redis.GetDatabase();
            await db.KeyDeleteAsync(key);
        }
        catch (Exception ex) when (ex is RedisException or TimeoutException)
        {
            _logger.LogWarning(ex, "Redis cache invalidation failed for key {CacheKey}; continuing.", key);
        }
    }

    private static string BuildKey(string sku) => $"{KeyPrefix}{sku.Trim().ToUpperInvariant()}";
}
