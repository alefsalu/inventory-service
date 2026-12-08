using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Common;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Queries;

public sealed record ListMovementsQuery(string Sku, int Page = 0, int Size = 20);

public sealed class ListMovementsHandler
{
    private readonly IInventoryReadRepository _readRepository;

    public ListMovementsHandler(IInventoryReadRepository readRepository)
    {
        _readRepository = readRepository;
    }

    public async Task<PagedResult<StockMovementDto>> HandleAsync(ListMovementsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var sku = Sku.Create(query.Sku);

        if (query.Page < 0)
        {
            throw new ValidationDomainException("page", "Page must be greater than or equal to 0.");
        }

        if (query.Size < ListItemsHandler.MinPageSize || query.Size > ListItemsHandler.MaxPageSize)
        {
            throw new ValidationDomainException(
                "size",
                $"Size must be between {ListItemsHandler.MinPageSize} and {ListItemsHandler.MaxPageSize}.");
        }

        var item = await _readRepository.GetItemBySkuAsync(sku.Value, ct);
        if (item is null)
        {
            throw new ItemNotFoundException(sku.Value);
        }

        return await _readRepository.ListMovementsAsync(sku.Value, query.Page, query.Size, ct);
    }
}
