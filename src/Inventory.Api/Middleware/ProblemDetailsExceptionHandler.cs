using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Api.Contracts;
using Inventory.Domain.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.Api.Middleware;

public static class ProblemDetailsWriter
{
    public const string ContentType = "application/problem+json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ApiProblemDetails Create(
        HttpContext context,
        int statusCode,
        string code,
        string title,
        string detail,
        IReadOnlyList<ValidationFieldError>? errors = null)
    {
        var typeSlug = code.ToLowerInvariant().Replace('_', '-');
        var instance = context.Request.Path.HasValue
            ? context.Request.Path.Value!
            : "/";

        return new ApiProblemDetails(
            Type: $"https://inventory-service.local/errors/{typeSlug}",
            Title: title,
            Status: statusCode,
            Detail: detail,
            Instance: instance,
            Code: code,
            Errors: errors is { Count: > 0 } ? errors : null);
    }

    public static async Task WriteAsync(
        HttpContext context,
        int statusCode,
        string code,
        string title,
        string detail,
        IReadOnlyList<ValidationFieldError>? errors = null,
        CancellationToken ct = default)
    {
        var problem = Create(context, statusCode, code, title, detail, errors);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = ContentType;

        await context.Response.WriteAsync(
            JsonSerializer.Serialize(problem, SerializerOptions),
            ct);
    }

    public static IActionResult CreateInvalidModelStateResult(ActionContext context)
    {
        var errors = new List<ValidationFieldError>();

        foreach (var (key, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            var fieldName = NormalizeFieldName(key);
            foreach (var modelError in entry.Errors)
            {
                var message = string.IsNullOrWhiteSpace(modelError.ErrorMessage)
                    ? "The value is invalid."
                    : modelError.ErrorMessage;

                errors.Add(new ValidationFieldError(fieldName, message));
            }
        }

        var problem = Create(
            context.HttpContext,
            StatusCodes.Status400BadRequest,
            "VALIDATION_ERROR",
            "Validation Failed",
            "One or more validation errors occurred.",
            errors);

        var result = new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
        };
        result.ContentTypes.Add(ContentType);

        return result;
    }

    public static string GetDefaultTitle(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "Bad Request",
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        StatusCodes.Status404NotFound => "Not Found",
        StatusCodes.Status409Conflict => "Conflict",
        StatusCodes.Status422UnprocessableEntity => "Unprocessable Entity",
        StatusCodes.Status429TooManyRequests => "Too Many Requests",
        _ => "Internal Server Error",
    };

    private static string NormalizeFieldName(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return "body";
        }

        var cleaned = rawKey.StartsWith("$.", StringComparison.Ordinal)
            ? rawKey[2..]
            : rawKey;

        if (cleaned.Length == 0)
        {
            return "body";
        }

        return char.ToLowerInvariant(cleaned[0]) + cleaned[1..];
    }
}

public sealed class ProblemDetailsExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ProblemDetailsExceptionHandler> _logger;

    public ProblemDetailsExceptionHandler(ILogger<ProblemDetailsExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is DomainException domainEx)
        {
            _logger.LogWarning(
                "Domain exception {ErrorCode} ({StatusCode}): {Message}",
                domainEx.ErrorCode,
                domainEx.StatusCode,
                domainEx.Message);

            await ProblemDetailsWriter.WriteAsync(
                httpContext,
                domainEx.StatusCode,
                domainEx.ErrorCode,
                ProblemDetailsWriter.GetDefaultTitle(domainEx.StatusCode),
                domainEx.Message,
                domainEx.Errors,
                cancellationToken);

            return true;
        }

        if (exception is BadHttpRequestException badRequestEx)
        {
            _logger.LogWarning(badRequestEx, "Bad HTTP request: {Message}", badRequestEx.Message);

            await ProblemDetailsWriter.WriteAsync(
                httpContext,
                StatusCodes.Status400BadRequest,
                "VALIDATION_ERROR",
                "Bad Request",
                "The request payload is malformed.",
                [new ValidationFieldError("body", "The request payload is malformed.")],
                cancellationToken);

            return true;
        }

        _logger.LogError(exception, "Unhandled exception while processing request {Path}", httpContext.Request.Path);

        await ProblemDetailsWriter.WriteAsync(
            httpContext,
            StatusCodes.Status500InternalServerError,
            "INTERNAL_ERROR",
            "Internal Server Error",
            "An unexpected error occurred while processing the request.",
            ct: cancellationToken);

        return true;
    }
}
