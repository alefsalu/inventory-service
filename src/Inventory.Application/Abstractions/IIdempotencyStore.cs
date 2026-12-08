namespace Inventory.Application.Abstractions;

public abstract record IdempotencyCheckResult
{
    private IdempotencyCheckResult()
    {
    }

    public sealed record New : IdempotencyCheckResult;

    public sealed record Replay(int StatusCode, string Body, string ContentType) : IdempotencyCheckResult;

    public sealed record PayloadMismatch : IdempotencyCheckResult;

    public sealed record InProgress : IdempotencyCheckResult;
}

public interface IIdempotencyStore
{
    Task<IdempotencyCheckResult> TryBeginAsync(string scopeKey, string requestHash, CancellationToken ct = default);

    Task CompleteAsync(
        string scopeKey,
        string requestHash,
        int statusCode,
        string responseBody,
        string contentType,
        TimeSpan ttl,
        CancellationToken ct = default);

    Task AbandonAsync(string scopeKey, CancellationToken ct = default);
}
