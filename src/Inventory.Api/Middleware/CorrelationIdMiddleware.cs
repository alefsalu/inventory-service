using Inventory.Application.Abstractions;
using Serilog.Context;

namespace Inventory.Api.Middleware;

public sealed class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";

    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, ICorrelationContext correlationContext)
    {
        var rawHeader = context.Request.Headers[HeaderName].FirstOrDefault();
        var correlationId = Guid.TryParse(rawHeader, out var parsed)
            ? parsed.ToString("D")
            : Guid.NewGuid().ToString("D");

        correlationContext.CorrelationId = correlationId;
        context.TraceIdentifier = correlationId;

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty("correlationId", correlationId))
        {
            await _next(context);
        }
    }
}
