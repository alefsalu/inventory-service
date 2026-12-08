using Inventory.Domain.Entities;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Abstractions;

public interface IInventoryWriteRepository
{
    Task<InventoryItem?> GetItemBySkuAsync(Sku sku, CancellationToken ct = default);

    Task<InventoryItem?> GetItemByIdAsync(Guid id, CancellationToken ct = default);

    Task<bool> ExistsBySkuAsync(Sku sku, CancellationToken ct = default);

    Task AddItemAsync(InventoryItem item, CancellationToken ct = default);

    Task<Reservation?> GetReservationByIdAsync(Guid id, CancellationToken ct = default);

    Task AddReservationAsync(Reservation reservation, CancellationToken ct = default);

    Task AddMovementAsync(StockMovement movement, CancellationToken ct = default);
}
