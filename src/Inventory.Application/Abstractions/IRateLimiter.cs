namespace Inventory.Application.Abstractions;

public sealed record RateLimitResult(bool Allowed, int Limit, int Remaining, int RetryAfterSeconds);

public interface IRateLimiter
{
    Task<RateLimitResult> CheckAsync(string key, int limitPerMinute, CancellationToken ct = default);
}
