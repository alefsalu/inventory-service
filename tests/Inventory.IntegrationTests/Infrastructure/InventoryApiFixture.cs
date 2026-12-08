using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;
using Xunit;

namespace Inventory.IntegrationTests.Infrastructure;

[CollectionDefinition(InventoryApiFixture.CollectionName)]
public sealed class InventoryApiCollection : ICollectionFixture<InventoryApiFixture>
{
}

public sealed class InventoryApiFixture : IAsyncLifetime
{
    public const string CollectionName = "InventoryApi";
    public const string RabbitMqUsernameValue = "guest";
    public const string RabbitMqPasswordValue = "guest";
    public const string RabbitMqExchangeNameValue = "inventory.events";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("inventory_test")
        .WithUsername("inventory")
        .WithPassword("inventory_test_pass")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder()
        .WithImage("redis:7-alpine")
        .Build();

    private readonly RabbitMqContainer _rabbitMq = new RabbitMqBuilder()
        .WithImage("rabbitmq:3.13-management-alpine")
        .WithUsername(RabbitMqUsernameValue)
        .WithPassword(RabbitMqPasswordValue)
        .Build();

    private InventoryWebApplicationFactory? _factory;

    public JwtTestTokenGenerator Tokens { get; } = new();

    public string RabbitMqHost => _rabbitMq.Hostname;

    public int RabbitMqPort => _rabbitMq.GetMappedPublicPort(5672);

    public string RabbitMqUsername => RabbitMqUsernameValue;

    public string RabbitMqPassword => RabbitMqPasswordValue;

    public string RabbitMqExchangeName => RabbitMqExchangeNameValue;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(
            _postgres.StartAsync(),
            _redis.StartAsync(),
            _rabbitMq.StartAsync());

        var configurationOverrides = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = _postgres.GetConnectionString(),
            ["ConnectionStrings:Redis"] = _redis.GetConnectionString(),
            ["RabbitMQ:Host"] = RabbitMqHost,
            ["RabbitMQ:Port"] = RabbitMqPort.ToString(CultureInfo.InvariantCulture),
            ["RabbitMQ:Username"] = RabbitMqUsername,
            ["RabbitMQ:Password"] = RabbitMqPassword,
            ["RabbitMQ:VirtualHost"] = "/",
            ["RabbitMQ:ExchangeName"] = RabbitMqExchangeName,
            ["Jwt:PublicKeyPem"] = Tokens.PublicKeyPem,
            ["Jwt:Issuer"] = JwtTestTokenGenerator.DefaultIssuer,
            ["Jwt:Audience"] = JwtTestTokenGenerator.DefaultAudience,
            ["Workers:Enabled"] = "true",
            ["Workers:OutboxPollIntervalMs"] = "250",
            ["Workers:ExpirationPollIntervalMs"] = "500",
            ["RATE_LIMIT_PER_MINUTE"] = "1000",
        };

        _factory = new InventoryWebApplicationFactory(configurationOverrides);

        // Warm up the host and ensure DatabaseInitializer completes before tests run.
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync("/health/live");
        response.EnsureSuccessStatusCode();
    }

    public HttpClient CreateClient()
    {
        if (_factory is null)
        {
            throw new InvalidOperationException("InventoryApiFixture has not been initialized.");
        }

        return _factory.CreateClient();
    }

    public HttpClient CreateAuthenticatedClient(Guid userId, params string[] roles)
    {
        var token = Tokens.CreateValidToken(userId, roles);
        return CreateClientWithToken(token);
    }

    public HttpClient CreateClientWithToken(string bearerToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        Tokens.Dispose();

        await Task.WhenAll(
            _postgres.DisposeAsync().AsTask(),
            _redis.DisposeAsync().AsTask(),
            _rabbitMq.DisposeAsync().AsTask());
    }

    private sealed class InventoryWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly IReadOnlyDictionary<string, string?> _configurationOverrides;

        public InventoryWebApplicationFactory(IReadOnlyDictionary<string, string?> configurationOverrides)
        {
            _configurationOverrides = configurationOverrides;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");

            foreach (var (key, value) in _configurationOverrides)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(_configurationOverrides);
            });
        }
    }
}
