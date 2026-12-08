using Inventory.Domain.Entities;
using Inventory.Domain.Enums;

namespace Inventory.Application.Contracts;

public sealed record InventoryItemDto(
    Guid Id,
    string Sku,
    string Name,
    int AvailableQuantity,
    int ReservedQuantity,
    int TotalQuantity,
    int ReorderThreshold,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ReservationDto(
    Guid Id,
    Guid InventoryItemId,
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity,
    string Status,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record StockMovementDto(
    Guid Id,
    Guid InventoryItemId,
    string Sku,
    string Type,
    int QuantityDelta,
    int AvailableAfter,
    int ReservedAfter,
    string? ReferenceId,
    string? Reason,
    string ActorId,
    DateTimeOffset OccurredAt);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Content,
    int Page,
    int Size,
    long TotalElements,
    int TotalPages);

public static class InventoryMappings
{
    public static InventoryItemDto ToDto(this InventoryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        return new InventoryItemDto(
            item.Id,
            item.Sku.Value,
            item.Name,
            item.AvailableQuantity,
            item.ReservedQuantity,
            item.TotalQuantity,
            item.ReorderThreshold,
            item.Version,
            item.CreatedAt,
            item.UpdatedAt);
    }

    public static ReservationDto ToDto(this Reservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);

        return new ReservationDto(
            reservation.Id,
            reservation.InventoryItemId,
            reservation.Sku.Value,
            reservation.OrderId,
            reservation.UserId,
            reservation.Quantity,
            reservation.Status.ToWireString(),
            reservation.ExpiresAt,
            reservation.CreatedAt,
            reservation.UpdatedAt);
    }

    public static StockMovementDto ToDto(this StockMovement movement)
    {
        ArgumentNullException.ThrowIfNull(movement);

        return new StockMovementDto(
            movement.Id,
            movement.InventoryItemId,
            movement.Sku.Value,
            movement.Type.ToWireString(),
            movement.QuantityDelta,
            movement.AvailableAfter,
            movement.ReservedAfter,
            movement.ReferenceId,
            movement.Reason,
            movement.ActorId,
            movement.OccurredAt);
    }

    public static string ToWireString(this ReservationStatus status) => status switch
    {
        ReservationStatus.Pending => "PENDING",
        ReservationStatus.Confirmed => "CONFIRMED",
        ReservationStatus.Released => "RELEASED",
        ReservationStatus.Expired => "EXPIRED",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported reservation status."),
    };

    public static string ToWireString(this MovementType type) => type switch
    {
        MovementType.InitialStock => "INITIAL_STOCK",
        MovementType.Restock => "RESTOCK",
        MovementType.Adjustment => "ADJUSTMENT",
        MovementType.Reserve => "RESERVE",
        MovementType.Confirm => "CONFIRM",
        MovementType.Release => "RELEASE",
        MovementType.Expire => "EXPIRE",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported movement type."),
    };
}
