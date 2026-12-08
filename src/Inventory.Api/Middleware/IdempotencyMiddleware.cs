using System.Security.Cryptography;
using System.Text;
using Inventory.Api.Auth;
using Inventory.Application.Abstractions;
using Inventory.Domain.Common;

namespace Inventory.Api.Middleware;

public sealed class IdempotencyMiddleware
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string IdempotentReplayedHeader = "Idempotent-Replayed";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromHours(24);

    private readonly RequestDelegate _next;

    public IdempotencyMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IIdempotencyStore idempotencyStore)
    {
        if (!TryMatchIdempotentRoute(context.Request, out var requiresAdmin, out var keyRequired))
        {
            await _next(context);
            return;
        }

        // Let [Authorize] handle unauthenticated (401) or non-admin on admin-only routes (403).
        if (context.User.Identity?.IsAuthenticated != true)
        {
            await _next(context);
            return;
        }

        if (requiresAdmin && !context.User.IsAdmin())
        {
            await _next(context);
            return;
        }

        var rawKey = context.Request.Headers[IdempotencyKeyHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            if (!keyRequired)
            {
                await _next(context);
                return;
            }

            await ProblemDetailsWriter.WriteAsync(
                context,
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                "Bad Request",
                "Idempotency-Key header is required and must be a valid UUID.",
                [new ValidationFieldError(IdempotencyKeyHeader, "Idempotency-Key header is required and must be a valid UUID.")],
                context.RequestAborted);
            return;
        }

        if (!Guid.TryParse(rawKey, out var parsedKey))
        {
            await ProblemDetailsWriter.WriteAsync(
                context,
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                "Bad Request",
                "Idempotency-Key header must be a valid UUID.",
                [new ValidationFieldError(IdempotencyKeyHeader, "Idempotency-Key header must be a valid UUID.")],
                context.RequestAborted);
            return;
        }

        var userId = context.User.GetUserId();
        var normalizedKey = parsedKey.ToString("D");
        var normalizedPath = (context.Request.Path.Value ?? string.Empty).TrimEnd('/').ToLowerInvariant();
        var method = context.Request.Method.ToUpperInvariant();
        var scopeKey = $"idempotency:{userId:D}:{method}:{normalizedPath}:{normalizedKey}";

        var requestHash = await ComputeRequestBodyHashAsync(context.Request, context.RequestAborted);

        var check = await idempotencyStore.TryBeginAsync(scopeKey, requestHash, context.RequestAborted);
        switch (check)
        {
            case IdempotencyCheckResult.Replay replay:
                context.Response.StatusCode = replay.StatusCode;
                context.Response.ContentType = replay.ContentType;
                context.Response.Headers[IdempotentReplayedHeader] = "true";
                await context.Response.WriteAsync(replay.Body, context.RequestAborted);
                return;

            case IdempotencyCheckResult.PayloadMismatch:
                await ProblemDetailsWriter.WriteAsync(
                    context,
                    StatusCodes.Status422UnprocessableEntity,
                    "IDEMPOTENCY_KEY_REUSED",
                    "Unprocessable Entity",
                    "Idempotency-Key was already used with a different request payload.",
                    ct: context.RequestAborted);
                return;

            case IdempotencyCheckResult.InProgress:
                await ProblemDetailsWriter.WriteAsync(
                    context,
                    StatusCodes.Status409Conflict,
                    "CONCURRENT_MODIFICATION",
                    "Conflict",
                    "A request with this Idempotency-Key is currently being processed.",
                    ct: context.RequestAborted);
                return;

            case IdempotencyCheckResult.New:
                break;

            default:
                throw new InvalidOperationException($"Unsupported idempotency result type: {check.GetType().Name}");
        }

        var originalBody = context.Response.Body;
        await using var responseBuffer = new MemoryStream();
        context.Response.Body = responseBuffer;

        try
        {
            await _next(context);

            responseBuffer.Position = 0;
            var responseBody = await ReadStreamAsStringAsync(responseBuffer, CancellationToken.None);

            if (context.Response.StatusCode < StatusCodes.Status500InternalServerError)
            {
                var contentType = string.IsNullOrWhiteSpace(context.Response.ContentType)
                    ? "application/json; charset=utf-8"
                    : context.Response.ContentType;

                await idempotencyStore.CompleteAsync(
                    scopeKey,
                    requestHash,
                    context.Response.StatusCode,
                    responseBody,
                    contentType,
                    CacheTtl,
                    CancellationToken.None);
            }
            else
            {
                await idempotencyStore.AbandonAsync(scopeKey, CancellationToken.None);
            }

            context.Response.Body = originalBody;
            responseBuffer.Position = 0;
            await responseBuffer.CopyToAsync(originalBody, context.RequestAborted);
        }
        catch
        {
            context.Response.Body = originalBody;
            await idempotencyStore.AbandonAsync(scopeKey, CancellationToken.None);
            throw;
        }
    }

    private static bool TryMatchIdempotentRoute(
        HttpRequest request,
        out bool requiresAdmin,
        out bool keyRequired)
    {
        requiresAdmin = false;
        keyRequired = true;

        if (!HttpMethods.IsPost(request.Method))
        {
            return false;
        }

        var path = (request.Path.Value ?? string.Empty).Trim('/');
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        // POST /api/v1/items (optional Idempotency-Key)
        if (segments.Length == 3
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase)
            && segments[2].Equals("items", StringComparison.OrdinalIgnoreCase))
        {
            requiresAdmin = true;
            keyRequired = false;
            return true;
        }

        // POST /api/v1/reservations
        if (segments.Length == 3
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase)
            && segments[2].Equals("reservations", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // POST /api/v1/items/{sku}/restock | /adjust
        if (segments.Length == 5
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase)
            && segments[2].Equals("items", StringComparison.OrdinalIgnoreCase)
            && (segments[4].Equals("restock", StringComparison.OrdinalIgnoreCase)
                || segments[4].Equals("adjust", StringComparison.OrdinalIgnoreCase)))
        {
            requiresAdmin = true;
            return true;
        }

        // POST /api/v1/reservations/{id}/confirm | /release
        if (segments.Length == 5
            && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && segments[1].Equals("v1", StringComparison.OrdinalIgnoreCase)
            && segments[2].Equals("reservations", StringComparison.OrdinalIgnoreCase)
            && (segments[4].Equals("confirm", StringComparison.OrdinalIgnoreCase)
                || segments[4].Equals("release", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return false;
    }

    private static async Task<string> ComputeRequestBodyHashAsync(HttpRequest request, CancellationToken ct)
    {
        request.EnableBuffering();
        request.Body.Position = 0;

        await using var ms = new MemoryStream();
        await request.Body.CopyToAsync(ms, ct);
        request.Body.Position = 0;

        var hashBytes = SHA256.HashData(ms.ToArray());
        return Convert.ToHexStringLower(hashBytes);
    }

    private static async Task<string> ReadStreamAsStringAsync(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return await reader.ReadToEndAsync(ct);
    }
}
