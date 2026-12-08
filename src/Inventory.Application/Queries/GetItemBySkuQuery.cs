using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Common;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Queries;

public sealed record GetItemBySkuQuery(string Sku);

public sealed class GetItemBySkuHandler
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    private readonly IInventoryReadRepository _readRepository;
    private readonly IInventoryCache _cache;

    public GetItemBySkuHandler(IInventoryReadRepository readRepository, IInventoryCache cache)
    {
        _readRepository = readRepository;
        _cache = cache;
    }

    public async Task<InventoryItemDto> HandleAsync(GetItemBySkuQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var sku = Sku.Create(query.Sku);

        var cached = await _cache.GetItemAsync(sku.Value, ct);
        if (cached is not null)
        {
            return cached;
        }

        var item = await _readRepository.GetItemBySkuAsync(sku.Value, ct)
            ?? throw new ItemNotFoundException(sku.Value);

        await _cache.SetItemAsync(item, CacheTtl, ct);
        return item;
    }
}
