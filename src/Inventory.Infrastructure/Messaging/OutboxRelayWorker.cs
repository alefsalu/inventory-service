using Inventory.Application.Abstractions;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Inventory.Infrastructure.Messaging;

public sealed class OutboxRelayWorker : BackgroundService
{
    private const int DefaultPollIntervalMs = 1000;
    private const int BatchSize = 100;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxRelayWorker> _logger;
    private readonly TimeSpan _pollInterval;

    public OutboxRelayWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<OutboxRelayWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pollInterval = ResolvePollInterval(configuration);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "OutboxRelayWorker started with poll interval {PollIntervalMs}ms.",
            (int)_pollInterval.TotalMilliseconds);

        using var timer = new PeriodicTimer(_pollInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error while relaying outbox messages.");
            }

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    internal async Task<int> ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var publisher = scope.ServiceProvider.GetRequiredService<IRabbitMqEventPublisher>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

        var messages = await dbContext.OutboxMessages
            .FromSqlInterpolated(
                $"""
                SELECT
                    id,
                    event_type,
                    aggregate_type,
                    aggregate_id,
                    correlation_id,
                    payload,
                    occurred_at,
                    published_at,
                    attempts
                FROM outbox_messages
                WHERE published_at IS NULL
                ORDER BY occurred_at ASC
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        if (messages.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return 0;
        }

        var publishedCount = 0;
        foreach (var message in messages)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                await publisher.PublishAsync(message, ct);
                message.PublishedAt = clock.UtcNow;
                message.Attempts++;
                publishedCount++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                message.Attempts++;
                _logger.LogError(
                    ex,
                    "Failed to publish outbox message {EventId} ({EventType}) on attempt {Attempts}. Stopping batch to preserve order.",
                    message.Id,
                    message.EventType,
                    message.Attempts);
                break;
            }
        }

        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (publishedCount > 0)
        {
            _logger.LogInformation("Published {PublishedCount} outbox message(s) to RabbitMQ.", publishedCount);
        }

        return publishedCount;
    }

    private static TimeSpan ResolvePollInterval(IConfiguration configuration)
    {
        if (int.TryParse(configuration["Workers:OutboxPollIntervalMs"], out var intervalMs) && intervalMs > 0)
        {
            return TimeSpan.FromMilliseconds(intervalMs);
        }

        if (int.TryParse(configuration["OUTBOX_RELAY_INTERVAL_SECONDS"], out var intervalSeconds) && intervalSeconds > 0)
        {
            return TimeSpan.FromSeconds(intervalSeconds);
        }

        return TimeSpan.FromMilliseconds(DefaultPollIntervalMs);
    }
}
