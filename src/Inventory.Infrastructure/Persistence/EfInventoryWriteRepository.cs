using Inventory.Application.Abstractions;
using Inventory.Domain.Entities;
using Inventory.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

public sealed class EfInventoryWriteRepository : IInventoryWriteRepository
{
    private readonly InventoryDbContext _dbContext;

    public EfInventoryWriteRepository(InventoryDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<InventoryItem?> GetItemBySkuAsync(Sku sku, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sku);
        return _dbContext.InventoryItems.SingleOrDefaultAsync(item => item.Sku == sku, ct);
    }

    public Task<InventoryItem?> GetItemByIdAsync(Guid id, CancellationToken ct = default)
    {
        return _dbContext.InventoryItems.SingleOrDefaultAsync(item => item.Id == id, ct);
    }

    public Task<bool> ExistsBySkuAsync(Sku sku, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sku);
        return _dbContext.InventoryItems.AnyAsync(item => item.Sku == sku, ct);
    }

    public Task AddItemAsync(InventoryItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _dbContext.InventoryItems.AddAsync(item, ct).AsTask();
    }

    public Task<Reservation?> GetReservationByIdAsync(Guid id, CancellationToken ct = default)
    {
        return _dbContext.Reservations.SingleOrDefaultAsync(reservation => reservation.Id == id, ct);
    }

    public Task AddReservationAsync(Reservation reservation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        return _dbContext.Reservations.AddAsync(reservation, ct).AsTask();
    }

    public Task AddMovementAsync(StockMovement movement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movement);
        return _dbContext.StockMovements.AddAsync(movement, ct).AsTask();
    }
}
