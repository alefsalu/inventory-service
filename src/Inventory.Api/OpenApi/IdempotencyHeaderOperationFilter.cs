using Inventory.Api.Middleware;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Inventory.Api.OpenApi;

public sealed class IdempotencyHeaderOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        var httpMethod = context.ApiDescription.HttpMethod;
        var relativePath = (context.ApiDescription.RelativePath ?? string.Empty).Trim('/');

        if (!string.Equals(httpMethod, HttpMethods.Post, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var isRequired = relativePath.Equals("api/v1/reservations", StringComparison.OrdinalIgnoreCase)
            || relativePath.EndsWith("/restock", StringComparison.OrdinalIgnoreCase)
            || relativePath.EndsWith("/adjust", StringComparison.OrdinalIgnoreCase)
            || relativePath.EndsWith("/confirm", StringComparison.OrdinalIgnoreCase)
            || relativePath.EndsWith("/release", StringComparison.OrdinalIgnoreCase);

        var isOptional = relativePath.Equals("api/v1/items", StringComparison.OrdinalIgnoreCase);

        if (!isRequired && !isOptional)
        {
            return;
        }

        operation.Parameters ??= [];
        operation.Parameters.Add(new OpenApiParameter
        {
            Name = IdempotencyMiddleware.IdempotencyKeyHeader,
            In = ParameterLocation.Header,
            Required = isRequired,
            Description = isRequired
                ? "Unique UUID v4 key enforcing idempotent processing (scoped per user, method, and route)."
                : "Optional UUID v4 idempotency key.",
            Schema = new OpenApiSchema
            {
                Type = "string",
                Format = "uuid",
            },
        });
    }
}
