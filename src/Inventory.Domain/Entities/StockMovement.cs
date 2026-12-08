using Inventory.Domain.Common;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;

namespace Inventory.Domain.Entities;

public sealed class StockMovement : Entity
{
    private StockMovement()
    {
        Sku = null!;
        ActorId = null!;
    }

    private StockMovement(
        Guid id,
        Guid inventoryItemId,
        Sku sku,
        MovementType type,
        int quantityDelta,
        int availableAfter,
        int reservedAfter,
        string? referenceId,
        string? reason,
        string actorId,
        DateTimeOffset occurredAt)
    {
        Id = id;
        InventoryItemId = inventoryItemId;
        Sku = sku;
        Type = type;
        QuantityDelta = quantityDelta;
        AvailableAfter = availableAfter;
        ReservedAfter = reservedAfter;
        ReferenceId = referenceId;
        Reason = reason;
        ActorId = actorId;
        OccurredAt = occurredAt;
    }

    public Guid InventoryItemId { get; private set; }

    public Sku Sku { get; private set; }

    public MovementType Type { get; private set; }

    public int QuantityDelta { get; private set; }

    public int AvailableAfter { get; private set; }

    public int ReservedAfter { get; private set; }

    public string? ReferenceId { get; private set; }

    public string? Reason { get; private set; }

    public string ActorId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public static StockMovement Create(
        Guid inventoryItemId,
        Sku sku,
        MovementType type,
        int quantityDelta,
        int availableAfter,
        int reservedAfter,
        string? referenceId,
        string? reason,
        string actorId,
        DateTimeOffset occurredAt)
    {
        ArgumentNullException.ThrowIfNull(sku);

        if (inventoryItemId == Guid.Empty)
        {
            throw new ValidationDomainException("inventoryItemId", "InventoryItemId is required.");
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new ValidationDomainException("actorId", "ActorId is required.");
        }

        return new StockMovement(
            Guid.NewGuid(),
            inventoryItemId,
            sku,
            type,
            quantityDelta,
            availableAfter,
            reservedAfter,
            referenceId,
            reason,
            actorId.Trim(),
            occurredAt);
    }
}
