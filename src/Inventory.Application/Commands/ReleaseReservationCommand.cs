using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Application.Services;
using Inventory.Domain.Common;

namespace Inventory.Application.Commands;

public sealed record ReleaseReservationCommand(
    Guid ReservationId,
    Guid ActorUserId,
    bool IsAdmin,
    string? Reason);

public sealed class ReleaseReservationHandler
{
    private readonly IInventoryWriteRepository _writeRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IInventoryCache _cache;
    private readonly IClock _clock;
    private readonly ConcurrencyRetryPolicy _retryPolicy;

    public ReleaseReservationHandler(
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

    public async Task<ReservationDto> HandleAsync(ReleaseReservationCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var dto = await _retryPolicy.ExecuteAsync(
            async token =>
            {
                var reservation = await _writeRepository.GetReservationByIdAsync(command.ReservationId, token)
                    ?? throw new ReservationNotFoundException(command.ReservationId);

                if (!command.IsAdmin && reservation.UserId != command.ActorUserId)
                {
                    throw new ForbiddenDomainException("You do not have permission to release this reservation.");
                }

                var item = await _writeRepository.GetItemByIdAsync(reservation.InventoryItemId, token)
                    ?? throw new ItemNotFoundException(reservation.Sku.Value);

                var movement = item.ReleaseReservation(
                    reservation,
                    command.Reason,
                    command.ActorUserId.ToString(),
                    _clock.UtcNow);

                await _writeRepository.AddMovementAsync(movement, token);
                await _unitOfWork.SaveChangesAsync(token);

                return reservation.ToDto();
            },
            ct);

        await _cache.RemoveItemAsync(dto.Sku, ct);
        return dto;
    }
}
