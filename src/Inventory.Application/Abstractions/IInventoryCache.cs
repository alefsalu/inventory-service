using Inventory.Application.Contracts;

namespace Inventory.Application.Abstractions;

public interface IInventoryCache
{
    Task<InventoryItemDto?> GetItemAsync(string sku, CancellationToken ct = default);

    Task SetItemAsync(InventoryItemDto item, TimeSpan ttl, CancellationToken ct = default);

    Task RemoveItemAsync(string sku, CancellationToken ct = default);
}
