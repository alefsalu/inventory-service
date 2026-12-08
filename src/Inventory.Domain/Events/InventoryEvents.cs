using Inventory.Domain.Common;
using Inventory.Domain.Enums;

namespace Inventory.Domain.Events;

public static class InventoryEventTypes
{
    public const string ItemCreated = "inventory.item.created.v1";
    public const string StockAdjusted = "inventory.stock.adjusted.v1";
    public const string StockLow = "inventory.stock.low.v1";
    public const string ReservationCreated = "inventory.reservation.created.v1";
    public const string ReservationConfirmed = "inventory.reservation.confirmed.v1";
    public const string ReservationReleased = "inventory.reservation.released.v1";
    public const string ReservationExpired = "inventory.reservation.expired.v1";
}

public sealed record ItemCreatedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    string Sku,
    string Name,
    int InitialQuantity,
    int ReorderThreshold,
    string ActorId) : IDomainEvent
{
    public string EventType => InventoryEventTypes.ItemCreated;

    public string AggregateType => "InventoryItem";
}

public sealed record StockAdjustedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    string Sku,
    MovementType MovementType,
    int QuantityDelta,
    int AvailableQuantity,
    int ReservedQuantity,
    string Reason,
    string ActorId) : IDomainEvent
{
    public string EventType => InventoryEventTypes.StockAdjusted;

    public string AggregateType => "InventoryItem";
}

public sealed record StockLowEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    string Sku,
    int AvailableQuantity,
    int ReorderThreshold) : IDomainEvent
{
    public string EventType => InventoryEventTypes.StockLow;

    public string AggregateType => "InventoryItem";
}

public sealed record ReservationCreatedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    Guid ReservationId,
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity,
    DateTimeOffset ExpiresAt) : IDomainEvent
{
    public string EventType => InventoryEventTypes.ReservationCreated;

    public string AggregateType => "InventoryItem";
}

public sealed record ReservationConfirmedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    Guid ReservationId,
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity,
    string ActorId) : IDomainEvent
{
    public string EventType => InventoryEventTypes.ReservationConfirmed;

    public string AggregateType => "InventoryItem";
}

public sealed record ReservationReleasedEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    Guid ReservationId,
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity,
    string Reason,
    string ActorId) : IDomainEvent
{
    public string EventType => InventoryEventTypes.ReservationReleased;

    public string AggregateType => "InventoryItem";
}

public sealed record ReservationExpiredEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid AggregateId,
    Guid ReservationId,
    string Sku,
    Guid OrderId,
    Guid UserId,
    int Quantity) : IDomainEvent
{
    public string EventType => InventoryEventTypes.ReservationExpired;

    public string AggregateType => "InventoryItem";
}
