using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Common;

namespace Inventory.Application.Queries;

public sealed record ListItemsQuery(int Page = 0, int Size = 20, string? SkuFilter = null);

public sealed class ListItemsHandler
{
    public const int MinPageSize = 1;
    public const int MaxPageSize = 100;

    private readonly IInventoryReadRepository _readRepository;

    public ListItemsHandler(IInventoryReadRepository readRepository)
    {
        _readRepository = readRepository;
    }

    public Task<PagedResult<InventoryItemDto>> HandleAsync(ListItemsQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (query.Page < 0)
        {
            throw new ValidationDomainException("page", "Page must be greater than or equal to 0.");
        }

        if (query.Size < MinPageSize || query.Size > MaxPageSize)
        {
            throw new ValidationDomainException(
                "size",
                $"Size must be between {MinPageSize} and {MaxPageSize}.");
        }

        var normalizedFilter = string.IsNullOrWhiteSpace(query.SkuFilter)
            ? null
            : query.SkuFilter.Trim().ToUpperInvariant();

        return _readRepository.ListItemsAsync(query.Page, query.Size, normalizedFilter, ct);
    }
}
