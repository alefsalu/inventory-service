using Inventory.Application.Abstractions;
using Inventory.Infrastructure.Context;
using Inventory.Infrastructure.Messaging;
using Inventory.Infrastructure.Persistence;
using Inventory.Infrastructure.Redis;
using Inventory.Infrastructure.Time;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using StackExchange.Redis;

namespace Inventory.Infrastructure;

public static class DependencyInjection
{
    private const string DefaultPostgresConnection =
        "Host=localhost;Port=5433;Database=inventory;Username=inventory;Password=inventory_dev_pass";

    private const string DefaultRedisConnection = "localhost:6381";

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var postgresConnectionString = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            postgresConnectionString = DefaultPostgresConnection;
        }

        services.AddSingleton(_ => NpgsqlDataSource.Create(postgresConnectionString));

        services.AddDbContext<InventoryDbContext>((sp, options) =>
        {
            var dataSource = sp.GetRequiredService<NpgsqlDataSource>();
            options.UseNpgsql(dataSource);
        });

        services.AddSingleton<DatabaseInitializer>();
        services.AddScoped<IInventoryWriteRepository, EfInventoryWriteRepository>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork>();
        services.AddScoped<IInventoryReadRepository, DapperInventoryReadRepository>();

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(redisConnectionString))
        {
            redisConnectionString = DefaultRedisConnection;
        }

        services.AddSingleton<IConnectionMultiplexer>(_ =>
        {
            var options = ConfigurationOptions.Parse(redisConnectionString);
            options.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(options);
        });

        services.AddSingleton<IIdempotencyStore, RedisIdempotencyStore>();
        services.AddSingleton<IInventoryCache, RedisInventoryCache>();
        services.AddSingleton<IRateLimiter, RedisRateLimiter>();

        var rabbitOptions = ReadRabbitMqOptions(configuration);
        services.AddSingleton(rabbitOptions);
        services.AddSingleton<IRabbitMqEventPublisher, RabbitMqEventPublisher>();

        services.AddSingleton<IClock, SystemClock>();
        services.AddScoped<ICorrelationContext, CorrelationContext>();

        if (!string.Equals(configuration["Workers:Enabled"], "false", StringComparison.OrdinalIgnoreCase))
        {
            services.AddHostedService<OutboxRelayWorker>();
            services.AddHostedService<ReservationExpirationWorker>();
        }

        return services;
    }

    private static RabbitMqOptions ReadRabbitMqOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection(RabbitMqOptions.SectionName);
        var options = new RabbitMqOptions();

        if (!string.IsNullOrWhiteSpace(section["Host"]))
        {
            options.Host = section["Host"]!;
        }

        if (int.TryParse(section["Port"], out var port) && port > 0)
        {
            options.Port = port;
        }

        if (!string.IsNullOrWhiteSpace(section["Username"]))
        {
            options.Username = section["Username"]!;
        }

        if (!string.IsNullOrWhiteSpace(section["Password"]))
        {
            options.Password = section["Password"]!;
        }

        if (!string.IsNullOrWhiteSpace(section["VirtualHost"]))
        {
            options.VirtualHost = section["VirtualHost"]!;
        }

        if (!string.IsNullOrWhiteSpace(section["ExchangeName"]))
        {
            options.ExchangeName = section["ExchangeName"]!;
        }

        return options;
    }
}
