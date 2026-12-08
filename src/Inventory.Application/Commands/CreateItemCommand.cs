using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Commands;

public sealed record CreateItemCommand(
    string Sku,
    string Name,
    int InitialQuantity,
    int ReorderThreshold,
    string ActorId);

public sealed class CreateItemHandler
{
    private readonly IInventoryWriteRepository _writeRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IInventoryCache _cache;
    private readonly IClock _clock;

    public CreateItemHandler(
        IInventoryWriteRepository writeRepository,
        IUnitOfWork unitOfWork,
        IInventoryCache cache,
        IClock clock)
    {
        _writeRepository = writeRepository;
        _unitOfWork = unitOfWork;
        _cache = cache;
        _clock = clock;
    }

    public async Task<InventoryItemDto> HandleAsync(CreateItemCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var sku = Sku.Create(command.Sku);
        if (await _writeRepository.ExistsBySkuAsync(sku, ct))
        {
            throw new SkuAlreadyExistsException(sku.Value);
        }

        var (item, initialMovement) = InventoryItem.Create(
            sku,
            command.Name,
            command.InitialQuantity,
            command.ReorderThreshold,
            command.ActorId,
            _clock.UtcNow);

        await _writeRepository.AddItemAsync(item, ct);
        if (initialMovement is not null)
        {
            await _writeRepository.AddMovementAsync(initialMovement, ct);
        }

        await _unitOfWork.SaveChangesAsync(ct);
        await _cache.RemoveItemAsync(item.Sku.Value, ct);

        return item.ToDto();
    }
}
