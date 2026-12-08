using Inventory.Domain.Common;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;

namespace Inventory.Domain.Entities;

public sealed class Reservation : Entity
{
    private Reservation()
    {
        Sku = null!;
    }

    private Reservation(
        Guid id,
        Guid inventoryItemId,
        Sku sku,
        Guid orderId,
        Guid userId,
        int quantity,
        DateTimeOffset expiresAt,
        DateTimeOffset createdAt)
    {
        Id = id;
        InventoryItemId = inventoryItemId;
        Sku = sku;
        OrderId = orderId;
        UserId = userId;
        Quantity = quantity;
        Status = ReservationStatus.Pending;
        ExpiresAt = expiresAt;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public Guid InventoryItemId { get; private set; }

    public Sku Sku { get; private set; }

    public Guid OrderId { get; private set; }

    public Guid UserId { get; private set; }

    public int Quantity { get; private set; }

    public ReservationStatus Status { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static Reservation Create(
        Guid inventoryItemId,
        Sku sku,
        Guid orderId,
        Guid userId,
        Quantity quantity,
        ReservationTtl ttl,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sku);
        ArgumentNullException.ThrowIfNull(quantity);
        ArgumentNullException.ThrowIfNull(ttl);

        if (inventoryItemId == Guid.Empty)
        {
            throw new ValidationDomainException("inventoryItemId", "InventoryItemId is required.");
        }

        if (orderId == Guid.Empty)
        {
            throw new ValidationDomainException("orderId", "OrderId is required.");
        }

        if (userId == Guid.Empty)
        {
            throw new ValidationDomainException("userId", "UserId is required.");
        }

        return new Reservation(
            Guid.NewGuid(),
            inventoryItemId,
            sku,
            orderId,
            userId,
            quantity.Value,
            now.Add(ttl.Duration),
            now);
    }

    public void Confirm(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' cannot be confirmed from state '{Status}'.");
        }

        if (ExpiresAt <= now)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' has expired at {ExpiresAt:O} and cannot be confirmed.");
        }

        Status = ReservationStatus.Confirmed;
        UpdatedAt = now;
    }

    public void Release(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' cannot be released from state '{Status}'.");
        }

        if (ExpiresAt <= now)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' has expired at {ExpiresAt:O} and cannot be released.");
        }

        Status = ReservationStatus.Released;
        UpdatedAt = now;
    }

    public void Expire(DateTimeOffset now)
    {
        if (Status != ReservationStatus.Pending)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' cannot be expired from state '{Status}'.");
        }

        if (ExpiresAt > now)
        {
            throw new InvalidReservationStateException(
                $"Reservation '{Id}' has not expired yet (expires at {ExpiresAt:O}).");
        }

        Status = ReservationStatus.Expired;
        UpdatedAt = now;
    }
}
