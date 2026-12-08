using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Application.Services;
using Inventory.Domain.Common;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Commands;

public sealed record RestockItemCommand(
    string Sku,
    int Quantity,
    string Reason,
    string ActorId);

public sealed class RestockItemHandler
{
    private readonly IInventoryWriteRepository _writeRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IInventoryCache _cache;
    private readonly IClock _clock;
    private readonly ConcurrencyRetryPolicy _retryPolicy;

    public RestockItemHandler(
        IInventoryWriteRepository writeRepository,
        IUnitOfWork unitOfWork,
        IInventoryCache cache,
        IClock clock,
        ConcurrencyRetryPolicy retryPolicy)
    {
        _writeRepository = writeRepository;
        _unitOfWork = unitOfWork;
        _cache = cache;
        _clock = clock;
        _retryPolicy = retryPolicy;
    }

    public async Task<InventoryItemDto> HandleAsync(RestockItemCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var sku = Sku.Create(command.Sku);

        var dto = await _retryPolicy.ExecuteAsync(
            async token =>
            {
                var item = await _writeRepository.GetItemBySkuAsync(sku, token)
                    ?? throw new ItemNotFoundException(sku.Value);

                var movement = item.Restock(command.Quantity, command.Reason, command.ActorId, _clock.UtcNow);
                await _writeRepository.AddMovementAsync(movement, token);
                await _unitOfWork.SaveChangesAsync(token);

                return item.ToDto();
            },
            ct);

        await _cache.RemoveItemAsync(dto.Sku, ct);
        return dto;
    }
}
