using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Domain.Common;

namespace Inventory.Application.Queries;

public sealed record GetReservationByIdQuery(Guid ReservationId, Guid ActorUserId, bool IsAdmin);

public sealed class GetReservationByIdHandler
{
    private readonly IInventoryReadRepository _readRepository;

    public GetReservationByIdHandler(IInventoryReadRepository readRepository)
    {
        _readRepository = readRepository;
    }

    public async Task<ReservationDto> HandleAsync(GetReservationByIdQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var reservation = await _readRepository.GetReservationByIdAsync(query.ReservationId, ct)
            ?? throw new ReservationNotFoundException(query.ReservationId);

        if (!query.IsAdmin && reservation.UserId != query.ActorUserId)
        {
            throw new ForbiddenDomainException("You do not have permission to view this reservation.");
        }

        return reservation;
    }
}
