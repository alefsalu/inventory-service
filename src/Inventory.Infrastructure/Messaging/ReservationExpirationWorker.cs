using Inventory.Application.Abstractions;
using Inventory.Domain.Common;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Inventory.Infrastructure.Messaging;

public sealed class ReservationExpirationWorker : BackgroundService
{
    private const int DefaultPollIntervalMs = 2000;
    private const int BatchSize = 50;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReservationExpirationWorker> _logger;
    private readonly TimeSpan _pollInterval;

    public ReservationExpirationWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<ReservationExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _pollInterval = ResolvePollInterval(configuration);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "ReservationExpirationWorker started with poll interval {PollIntervalMs}ms.",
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
                _logger.LogError(ex, "Unexpected error while expiring reservations.");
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
        var writeRepository = scope.ServiceProvider.GetRequiredService<IInventoryWriteRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var cache = scope.ServiceProvider.GetRequiredService<IInventoryCache>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var correlationContext = scope.ServiceProvider.GetRequiredService<ICorrelationContext>();

        correlationContext.CorrelationId = Guid.NewGuid().ToString();

        var now = clock.UtcNow;
        var affectedSkus = new HashSet<string>(StringComparer.Ordinal);
        var expiredCount = 0;

        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

        var expiredReservations = await dbContext.Reservations
            .FromSqlInterpolated(
                $"""
                SELECT
                    id,
                    inventory_item_id,
                    sku,
                    order_id,
                    user_id,
                    quantity,
                    status,
                    expires_at,
                    created_at,
                    updated_at
                FROM reservations
                WHERE status = 'Pending' AND expires_at <= {now}
                ORDER BY expires_at ASC
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);

        if (expiredReservations.Count == 0)
        {
            await transaction.CommitAsync(ct);
            return 0;
        }

        foreach (var reservation in expiredReservations)
        {
            var item = await writeRepository.GetItemByIdAsync(reservation.InventoryItemId, ct);
            if (item is null)
            {
                _logger.LogWarning(
                    "Inventory item {InventoryItemId} not found while expiring reservation {ReservationId}.",
                    reservation.InventoryItemId,
                    reservation.Id);
                continue;
            }

            var movement = item.ExpireReservation(reservation, now);
            await writeRepository.AddMovementAsync(movement, ct);
            affectedSkus.Add(item.Sku.Value);
            expiredCount++;
        }

        try
        {
            await unitOfWork.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (ConcurrentModificationException ex)
        {
            await transaction.RollbackAsync(ct);
            _logger.LogWarning(
                ex,
                "Concurrency conflict while expiring {Count} reservation(s); will retry on next poll.",
                expiredCount);
            return 0;
        }

        foreach (var sku in affectedSkus)
        {
            await cache.RemoveItemAsync(sku, ct);
        }

        if (expiredCount > 0)
        {
            _logger.LogInformation("Expired {ExpiredCount} reservation(s) and restored stock.", expiredCount);
        }

        return expiredCount;
    }

    private static TimeSpan ResolvePollInterval(IConfiguration configuration)
    {
        if (int.TryParse(configuration["Workers:ExpirationPollIntervalMs"], out var intervalMs) && intervalMs > 0)
        {
            return TimeSpan.FromMilliseconds(intervalMs);
        }

        if (int.TryParse(configuration["RESERVATION_EXPIRATION_INTERVAL_SECONDS"], out var intervalSeconds) && intervalSeconds > 0)
        {
            return TimeSpan.FromSeconds(intervalSeconds);
        }

        return TimeSpan.FromMilliseconds(DefaultPollIntervalMs);
    }
}
