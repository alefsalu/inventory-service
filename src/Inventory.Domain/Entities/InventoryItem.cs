using Inventory.Domain.Common;
using Inventory.Domain.Enums;
using Inventory.Domain.Events;
using Inventory.Domain.ValueObjects;

namespace Inventory.Domain.Entities;

public sealed class InventoryItem : Entity
{
    public const int MinNameLength = 2;
    public const int MaxNameLength = 120;
    public const int MaxReasonLength = 500;

    private InventoryItem()
    {
        Sku = null!;
        Name = null!;
    }

    private InventoryItem(
        Guid id,
        Sku sku,
        string name,
        int availableQuantity,
        int reorderThreshold,
        DateTimeOffset now)
    {
        Id = id;
        Sku = sku;
        Name = name;
        AvailableQuantity = availableQuantity;
        ReservedQuantity = 0;
        ReorderThreshold = reorderThreshold;
        Version = 1;
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Sku Sku { get; private set; }

    public string Name { get; private set; }

    public int AvailableQuantity { get; private set; }

    public int ReservedQuantity { get; private set; }

    public int ReorderThreshold { get; private set; }

    public int Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public int TotalQuantity => AvailableQuantity + ReservedQuantity;

    public static (InventoryItem Item, StockMovement? InitialMovement) Create(
        Sku sku,
        string name,
        int initialQuantity,
        int reorderThreshold,
        string actorId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sku);

        var trimmedName = ValidateName(name);
        var initialQty = Quantity.NonNegative(initialQuantity, "initialQuantity");
        var threshold = Quantity.NonNegative(reorderThreshold, "reorderThreshold");
        var validatedActor = ValidateActor(actorId);

        var item = new InventoryItem(
            Guid.NewGuid(),
            sku,
            trimmedName,
            initialQty.Value,
            threshold.Value,
            now);

        StockMovement? initialMovement = null;
        if (initialQty.Value > 0)
        {
            initialMovement = StockMovement.Create(
                item.Id,
                item.Sku,
                MovementType.InitialStock,
                initialQty.Value,
                item.AvailableQuantity,
                item.ReservedQuantity,
                null,
                "Initial stock",
                validatedActor,
                now);
        }

        item.RaiseDomainEvent(new ItemCreatedEvent(
            Guid.NewGuid(),
            now,
            item.Id,
            item.Sku.Value,
            item.Name,
            initialQty.Value,
            threshold.Value,
            validatedActor));

        if (item.AvailableQuantity <= item.ReorderThreshold)
        {
            item.RaiseDomainEvent(new StockLowEvent(
                Guid.NewGuid(),
                now,
                item.Id,
                item.Sku.Value,
                item.AvailableQuantity,
                item.ReorderThreshold));
        }

        return (item, initialMovement);
    }

    public StockMovement Restock(int quantity, string reason, string actorId, DateTimeOffset now)
    {
        var qty = Quantity.Positive(quantity, "quantity");
        var validatedReason = ValidateReason(reason);
        var validatedActor = ValidateActor(actorId);

        AvailableQuantity += qty.Value;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Restock,
            qty.Value,
            AvailableQuantity,
            ReservedQuantity,
            null,
            validatedReason,
            validatedActor,
            now);

        RaiseDomainEvent(new StockAdjustedEvent(
            Guid.NewGuid(),
            now,
            Id,
            Sku.Value,
            MovementType.Restock,
            qty.Value,
            AvailableQuantity,
            ReservedQuantity,
            validatedReason,
            validatedActor));

        return movement;
    }

    public StockMovement Adjust(int delta, string reason, string actorId, DateTimeOffset now)
    {
        if (delta == 0)
        {
            throw new ValidationDomainException("delta", "Adjustment delta must be non-zero.");
        }

        var validatedReason = ValidateReason(reason);
        var validatedActor = ValidateActor(actorId);

        var previousAvailable = AvailableQuantity;
        var nextAvailable = AvailableQuantity + delta;
        if (nextAvailable < 0)
        {
            throw new InsufficientStockException(Sku.Value, Math.Abs(delta), AvailableQuantity);
        }

        AvailableQuantity = nextAvailable;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Adjustment,
            delta,
            AvailableQuantity,
            ReservedQuantity,
            null,
            validatedReason,
            validatedActor,
            now);

        RaiseDomainEvent(new StockAdjustedEvent(
            Guid.NewGuid(),
            now,
            Id,
            Sku.Value,
            MovementType.Adjustment,
            delta,
            AvailableQuantity,
            ReservedQuantity,
            validatedReason,
            validatedActor));

        if (previousAvailable > ReorderThreshold && AvailableQuantity <= ReorderThreshold)
        {
            RaiseDomainEvent(new StockLowEvent(
                Guid.NewGuid(),
                now,
                Id,
                Sku.Value,
                AvailableQuantity,
                ReorderThreshold));
        }

        return movement;
    }

    public (Reservation Reservation, StockMovement Movement) Reserve(
        Guid orderId,
        Guid userId,
        int quantity,
        ReservationTtl ttl,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ttl);

        if (orderId == Guid.Empty)
        {
            throw new ValidationDomainException("orderId", "OrderId is required.");
        }

        if (userId == Guid.Empty)
        {
            throw new ValidationDomainException("userId", "UserId is required.");
        }

        var qty = Quantity.Positive(quantity, "quantity");
        if (AvailableQuantity < qty.Value)
        {
            throw new InsufficientStockException(Sku.Value, qty.Value, AvailableQuantity);
        }

        var previousAvailable = AvailableQuantity;
        var reservation = Reservation.Create(Id, Sku, orderId, userId, qty, ttl, now);

        AvailableQuantity -= qty.Value;
        ReservedQuantity += qty.Value;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Reserve,
            -qty.Value,
            AvailableQuantity,
            ReservedQuantity,
            reservation.Id.ToString(),
            $"Reservation for order {orderId}",
            userId.ToString(),
            now);

        RaiseDomainEvent(new ReservationCreatedEvent(
            Guid.NewGuid(),
            now,
            Id,
            reservation.Id,
            Sku.Value,
            orderId,
            userId,
            qty.Value,
            reservation.ExpiresAt));

        if (previousAvailable > ReorderThreshold && AvailableQuantity <= ReorderThreshold)
        {
            RaiseDomainEvent(new StockLowEvent(
                Guid.NewGuid(),
                now,
                Id,
                Sku.Value,
                AvailableQuantity,
                ReorderThreshold));
        }

        return (reservation, movement);
    }

    public StockMovement ConfirmReservation(Reservation reservation, string actorId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        var validatedActor = ValidateActor(actorId);
        EnsureReservationBelongsToItem(reservation);

        reservation.Confirm(now);

        if (ReservedQuantity < reservation.Quantity)
        {
            throw new InvalidReservationStateException(
                $"Reserved quantity ({ReservedQuantity}) is insufficient to confirm reservation '{reservation.Id}' ({reservation.Quantity}).");
        }

        ReservedQuantity -= reservation.Quantity;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Confirm,
            0,
            AvailableQuantity,
            ReservedQuantity,
            reservation.Id.ToString(),
            $"Confirmed reservation for order {reservation.OrderId}",
            validatedActor,
            now);

        RaiseDomainEvent(new ReservationConfirmedEvent(
            Guid.NewGuid(),
            now,
            Id,
            reservation.Id,
            Sku.Value,
            reservation.OrderId,
            reservation.UserId,
            reservation.Quantity,
            validatedActor));

        return movement;
    }

    public StockMovement ReleaseReservation(
        Reservation reservation,
        string? reason,
        string actorId,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        var validatedActor = ValidateActor(actorId);
        EnsureReservationBelongsToItem(reservation);

        var resolvedReason = string.IsNullOrWhiteSpace(reason) ? "Reservation released" : reason.Trim();
        if (resolvedReason.Length > MaxReasonLength)
        {
            throw new ValidationDomainException("reason", $"Reason must be at most {MaxReasonLength} characters.");
        }

        reservation.Release(now);

        if (ReservedQuantity < reservation.Quantity)
        {
            throw new InvalidReservationStateException(
                $"Reserved quantity ({ReservedQuantity}) is insufficient to release reservation '{reservation.Id}' ({reservation.Quantity}).");
        }

        ReservedQuantity -= reservation.Quantity;
        AvailableQuantity += reservation.Quantity;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Release,
            reservation.Quantity,
            AvailableQuantity,
            ReservedQuantity,
            reservation.Id.ToString(),
            resolvedReason,
            validatedActor,
            now);

        RaiseDomainEvent(new ReservationReleasedEvent(
            Guid.NewGuid(),
            now,
            Id,
            reservation.Id,
            Sku.Value,
            reservation.OrderId,
            reservation.UserId,
            reservation.Quantity,
            resolvedReason,
            validatedActor));

        return movement;
    }

    public StockMovement ExpireReservation(Reservation reservation, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        EnsureReservationBelongsToItem(reservation);

        reservation.Expire(now);

        if (ReservedQuantity < reservation.Quantity)
        {
            throw new InvalidReservationStateException(
                $"Reserved quantity ({ReservedQuantity}) is insufficient to expire reservation '{reservation.Id}' ({reservation.Quantity}).");
        }

        ReservedQuantity -= reservation.Quantity;
        AvailableQuantity += reservation.Quantity;
        Version++;
        UpdatedAt = now;

        var movement = StockMovement.Create(
            Id,
            Sku,
            MovementType.Expire,
            reservation.Quantity,
            AvailableQuantity,
            ReservedQuantity,
            reservation.Id.ToString(),
            "Reservation expired",
            "system",
            now);

        RaiseDomainEvent(new ReservationExpiredEvent(
            Guid.NewGuid(),
            now,
            Id,
            reservation.Id,
            Sku.Value,
            reservation.OrderId,
            reservation.UserId,
            reservation.Quantity));

        return movement;
    }

    private void EnsureReservationBelongsToItem(Reservation reservation)
    {
        if (reservation.InventoryItemId != Id)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{reservation.Id}' does not belong to inventory item '{Id}'.");
        }
    }

    private static string ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ValidationDomainException("name", "Name is required.");
        }

        var trimmed = name.Trim();
        if (trimmed.Length < MinNameLength || trimmed.Length > MaxNameLength)
        {
            throw new ValidationDomainException(
                "name",
                $"Name must be between {MinNameLength} and {MaxNameLength} characters.");
        }

        return trimmed;
    }

    private static string ValidateReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationDomainException("reason", "Reason is required.");
        }

        var trimmed = reason.Trim();
        if (trimmed.Length > MaxReasonLength)
        {
            throw new ValidationDomainException(
                "reason",
                $"Reason must be at most {MaxReasonLength} characters.");
        }

        return trimmed;
    }

    private static string ValidateActor(string? actorId)
    {
        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new ValidationDomainException("actorId", "ActorId is required.");
        }

        return actorId.Trim();
    }
}
