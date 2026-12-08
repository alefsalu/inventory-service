using System.Globalization;
using System.Text;
using Inventory.Api.Auth;
using Inventory.Api.Health;
using Inventory.Api.Middleware;
using Inventory.Api.Observability;
using Inventory.Api.OpenApi;
using Inventory.Application;
using Inventory.Infrastructure;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Writers;
using Prometheus;
using Serilog;
using Serilog.Events;
using Swashbuckle.AspNetCore.Swagger;

var exportOpenApiIndex = Array.FindIndex(args, a => string.Equals(a, "--export-openapi", StringComparison.Ordinal));
var exportOpenApiPath = exportOpenApiIndex >= 0 && exportOpenApiIndex + 1 < args.Length
    ? args[exportOpenApiIndex + 1]
    : null;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((_, loggerConfig) =>
{
    loggerConfig
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .WriteTo.Console(new JsonConsoleLogFormatter());
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration);

builder.Services.AddExceptionHandler<ProblemDetailsExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = ProblemDetailsWriter.CreateInvalidModelStateResult;
    });

builder.Services
    .AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<RedisHealthCheck>("redis", tags: ["ready"])
    .AddCheck<RabbitMqHealthCheck>("rabbitmq", tags: ["ready"]);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Inventory Service API",
        Version = "v1",
        Description = "Inventory & Concurrent Reservations microservice with Optimistic Concurrency, Transactional Outbox, and Distributed Idempotency.",
    });

    var bearerScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "RS256 JWT Bearer token (iss=wallet-api, aud=portfolio).",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Reference = new OpenApiReference
        {
            Type = ReferenceType.SecurityScheme,
            Id = "Bearer",
        },
    };

    options.AddSecurityDefinition("Bearer", bearerScheme);
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [bearerScheme] = [],
    });

    options.OperationFilter<IdempotencyHeaderOperationFilter>();
});

var app = builder.Build();

if (!string.IsNullOrWhiteSpace(exportOpenApiPath))
{
    var swaggerProvider = app.Services.GetRequiredService<ISwaggerProvider>();
    var document = swaggerProvider.GetSwagger("v1");

    using var stringWriter = new StringWriter(CultureInfo.InvariantCulture)
    {
        NewLine = "\n",
    };
    var yamlWriter = new OpenApiYamlWriter(stringWriter);
    document.SerializeAsV3(yamlWriter);

    var directory = Path.GetDirectoryName(exportOpenApiPath);
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }

    await File.WriteAllTextAsync(
        exportOpenApiPath,
        stringWriter.ToString(),
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    return;
}

if (!string.Equals(app.Configuration["Database:InitializeOnStartup"], "false", StringComparison.OrdinalIgnoreCase))
{
    var dbInitializer = app.Services.GetRequiredService<DatabaseInitializer>();
    await dbInitializer.InitializeAsync();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseExceptionHandler();

app.UseSwagger();
if (app.Environment.IsDevelopment())
{
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Inventory Service API v1");
    });
}

app.UseHttpMetrics();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<RateLimitingMiddleware>();
app.UseMiddleware<IdempotencyMiddleware>();

app.MapControllers();
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = HealthCheckResponseWriter.WriteLiveAsync,
});
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("ready"),
    ResponseWriter = HealthCheckResponseWriter.WriteReadyAsync,
});
app.MapMetrics("/metrics");

app.Run();

public partial class Program;
