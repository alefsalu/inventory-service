namespace Inventory.Api.Middleware;

public sealed class SecurityHeadersMiddleware
{
    private readonly RequestDelegate _next;

    public SecurityHeadersMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";

            var path = context.Request.Path.Value ?? string.Empty;
            var isSwaggerUi = path.StartsWith("/swagger", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

            headers["Content-Security-Policy"] = isSwaggerUi
                ? "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:"
                : "default-src 'none'";

            return Task.CompletedTask;
        });

        return _next(context);
    }
}
