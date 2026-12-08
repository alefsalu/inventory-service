using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Application.Services;
using Inventory.Domain.Common;
using Inventory.Domain.ValueObjects;

namespace Inventory.Application.Commands;

public sealed record CreateReservationCommand(
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity,
    int? TtlSeconds);

public sealed class CreateReservationHandler
{
    private readonly IInventoryWriteRepository _writeRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IInventoryCache _cache;
    private readonly IClock _clock;
    private readonly ConcurrencyRetryPolicy _retryPolicy;

    public CreateReservationHandler(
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

    public async Task<ReservationDto> HandleAsync(CreateReservationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var sku = Sku.Create(command.Sku);
        var ttl = ReservationTtl.Create(command.TtlSeconds);

        var dto = await _retryPolicy.ExecuteAsync(
            async token =>
            {
                var item = await _writeRepository.GetItemBySkuAsync(sku, token)
                    ?? throw new ItemNotFoundException(sku.Value);

                var (reservation, movement) = item.Reserve(
                    command.OrderId,
                    command.UserId,
                    command.Quantity,
                    ttl,
                    _clock.UtcNow);

                await _writeRepository.AddReservationAsync(reservation, token);
                await _writeRepository.AddMovementAsync(movement, token);
                await _unitOfWork.SaveChangesAsync(token);

                return reservation.ToDto();
            },
            ct);

        await _cache.RemoveItemAsync(dto.Sku, ct);
        return dto;
    }
}
