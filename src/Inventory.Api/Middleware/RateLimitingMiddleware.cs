using System.Globalization;
using System.Security.Claims;
using Inventory.Application.Abstractions;

namespace Inventory.Api.Middleware;

public sealed class RateLimitingMiddleware
{
    private const int DefaultLimitPerMinute = 100;

    private readonly RequestDelegate _next;
    private readonly int _limitPerMinute;

    public RateLimitingMiddleware(RequestDelegate next, IConfiguration configuration)
    {
        _next = next;
        _limitPerMinute = ReadLimitPerMinute(configuration);
    }

    public async Task InvokeAsync(HttpContext context, IRateLimiter rateLimiter)
    {
        if (_limitPerMinute <= 0
            || !context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || context.User.Identity?.IsAuthenticated != true)
        {
            await _next(context);
            return;
        }

        var userId = context.User.FindFirstValue("sub")
            ?? context.User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (string.IsNullOrWhiteSpace(userId))
        {
            await _next(context);
            return;
        }

        var result = await rateLimiter.CheckAsync(
            $"ratelimit:user:{userId}",
            _limitPerMinute,
            context.RequestAborted);

        context.Response.Headers["X-RateLimit-Limit"] = result.Limit.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Remaining"] = result.Remaining.ToString(CultureInfo.InvariantCulture);

        if (!result.Allowed)
        {
            var retryAfter = Math.Max(1, result.RetryAfterSeconds);
            context.Response.Headers["Retry-After"] = retryAfter.ToString(CultureInfo.InvariantCulture);

            await ProblemDetailsWriter.WriteAsync(
                context,
                StatusCodes.Status429TooManyRequests,
                "RATE_LIMITED",
                "Too Many Requests",
                $"Rate limit of {result.Limit} requests per minute exceeded. Retry after {retryAfter} seconds.",
                ct: context.RequestAborted);
            return;
        }

        await _next(context);
    }

    private static int ReadLimitPerMinute(IConfiguration configuration)
    {
        var raw = configuration["RATE_LIMIT_PER_MINUTE"]
            ?? configuration["RateLimiting:RequestsPerMinute"];

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return DefaultLimitPerMinute;
    }
}
