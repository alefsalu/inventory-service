using Inventory.Application.Contracts;

namespace Inventory.Application.Abstractions;

public interface IInventoryReadRepository
{
    Task<InventoryItemDto?> GetItemBySkuAsync(string sku, CancellationToken ct = default);

    Task<PagedResult<InventoryItemDto>> ListItemsAsync(int page, int size, string? skuFilter, CancellationToken ct = default);

    Task<PagedResult<StockMovementDto>> ListMovementsAsync(string sku, int page, int size, CancellationToken ct = default);

    Task<ReservationDto?> GetReservationByIdAsync(Guid id, CancellationToken ct = default);
}
