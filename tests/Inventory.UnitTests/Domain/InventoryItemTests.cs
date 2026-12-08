using FluentAssertions;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.Events;
using Inventory.Domain.ValueObjects;
using Xunit;

namespace Inventory.UnitTests.Domain;

public sealed class InventoryItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_ShouldInitializeItemWithInitialMovementAndItemCreatedEvent()
    {
        var sku = Sku.Create("widget-001");

        var (item, movement) = InventoryItem.Create(sku, "  Widget Pro  ", 50, 10, "admin-1", Now);

        item.Id.Should().NotBeEmpty();
        item.Sku.Should().Be(sku);
        item.Name.Should().Be("Widget Pro");
        item.AvailableQuantity.Should().Be(50);
        item.ReservedQuantity.Should().Be(0);
        item.TotalQuantity.Should().Be(50);
        item.ReorderThreshold.Should().Be(10);
        item.Version.Should().Be(1);
        item.CreatedAt.Should().Be(Now);
        item.UpdatedAt.Should().Be(Now);

        movement.Should().NotBeNull();
        movement!.InventoryItemId.Should().Be(item.Id);
        movement.Sku.Should().Be(sku);
        movement.Type.Should().Be(MovementType.InitialStock);
        movement.QuantityDelta.Should().Be(50);
        movement.AvailableAfter.Should().Be(50);
        movement.ReservedAfter.Should().Be(0);
        movement.ActorId.Should().Be("admin-1");
        movement.OccurredAt.Should().Be(Now);

        item.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<ItemCreatedEvent>()
            .Which.EventType.Should().Be("inventory.item.created.v1");
    }

    [Fact]
    public void Create_ShouldNotCreateMovementAndShouldRaiseStockLow_WhenInitialQuantityIsZero()
    {
        var (item, movement) = InventoryItem.Create(Sku.Create("SKU-ZERO"), "Zero Stock Item", 0, 5, "admin-1", Now);

        movement.Should().BeNull();
        item.AvailableQuantity.Should().Be(0);
        item.DomainEvents.Should().HaveCount(2);
        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.item.created.v1");
        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.stock.low.v1");
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("A")]
    public void Create_ShouldThrowValidationException_WhenNameIsTooShort(string invalidName)
    {
        var act = () => InventoryItem.Create(Sku.Create("SKU-NAME"), invalidName, 10, 2, "admin-1", Now);

        act.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "name");
    }

    [Fact]
    public void Create_ShouldThrowValidationException_WhenInitialQuantityOrThresholdIsNegative()
    {
        var actQty = () => InventoryItem.Create(Sku.Create("SKU-NEG1"), "Valid Name", -1, 0, "admin-1", Now);
        var actThreshold = () => InventoryItem.Create(Sku.Create("SKU-NEG2"), "Valid Name", 10, -1, "admin-1", Now);

        actQty.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "initialQuantity");
        actThreshold.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "reorderThreshold");
    }

    [Fact]
    public void Restock_ShouldIncreaseAvailableIncrementVersionAndRecordMovement()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-RST"), "Restockable", 10, 5, "admin-1", Now);
        item.ClearDomainEvents();

        var movement = item.Restock(25, "Supplier delivery", "admin-2", Now.AddMinutes(5));

        item.AvailableQuantity.Should().Be(35);
        item.ReservedQuantity.Should().Be(0);
        item.TotalQuantity.Should().Be(35);
        item.Version.Should().Be(2);
        item.UpdatedAt.Should().Be(Now.AddMinutes(5));

        movement.Type.Should().Be(MovementType.Restock);
        movement.QuantityDelta.Should().Be(25);
        movement.AvailableAfter.Should().Be(35);
        movement.ReservedAfter.Should().Be(0);
        movement.Reason.Should().Be("Supplier delivery");
        movement.ActorId.Should().Be("admin-2");

        item.DomainEvents.Should().ContainSingle()
            .Which.EventType.Should().Be("inventory.stock.adjusted.v1");
    }

    [Fact]
    public void Restock_ShouldRejectNonPositiveQuantity()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-RST2"), "Restockable", 10, 5, "admin-1", Now);

        var act = () => item.Restock(0, "Invalid", "admin-1", Now.AddMinutes(1));

        act.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "quantity");
    }

    [Fact]
    public void Adjust_ShouldRejectZeroDelta()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-ADJ0"), "Adjustable", 10, 5, "admin-1", Now);

        var act = () => item.Adjust(0, "No-op", "admin-1", Now.AddMinutes(1));

        act.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "delta");
    }

    [Fact]
    public void Adjust_ShouldRejectNegativeResultingStock()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-ADJ1"), "Adjustable", 5, 2, "admin-1", Now);

        var act = () => item.Adjust(-6, "Cycle count shrinkage", "admin-1", Now.AddMinutes(1));

        var ex = act.Should().Throw<InsufficientStockException>().Which;
        ex.StatusCode.Should().Be(422);
        ex.ErrorCode.Should().Be("INSUFFICIENT_STOCK");
        item.AvailableQuantity.Should().Be(5);
        item.Version.Should().Be(1);
    }

    [Fact]
    public void Adjust_ShouldEmitStockLowEvent_WhenCrossingThresholdDownward()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-ADJ2"), "Adjustable", 10, 5, "admin-1", Now);
        item.ClearDomainEvents();

        var movement = item.Adjust(-5, "Damaged units", "admin-1", Now.AddMinutes(2));

        item.AvailableQuantity.Should().Be(5);
        item.Version.Should().Be(2);
        movement.Type.Should().Be(MovementType.Adjustment);
        movement.QuantityDelta.Should().Be(-5);
        movement.AvailableAfter.Should().Be(5);
        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.stock.adjusted.v1");
        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.stock.low.v1");
    }

    [Fact]
    public void Reserve_ShouldMoveStockToReservedAndEmitEvents()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-RES"), "Reservable", 10, 5, "admin-1", Now);
        item.ClearDomainEvents();

        var orderId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var (reservation, movement) = item.Reserve(orderId, userId, 6, ReservationTtl.Create(300), Now.AddMinutes(1));

        item.AvailableQuantity.Should().Be(4);
        item.ReservedQuantity.Should().Be(6);
        item.TotalQuantity.Should().Be(10);
        item.Version.Should().Be(2);

        reservation.Status.Should().Be(ReservationStatus.Pending);
        reservation.Quantity.Should().Be(6);
        reservation.ExpiresAt.Should().Be(Now.AddMinutes(1).AddSeconds(300));

        movement.Type.Should().Be(MovementType.Reserve);
        movement.QuantityDelta.Should().Be(-6);
        movement.AvailableAfter.Should().Be(4);
        movement.ReservedAfter.Should().Be(6);
        movement.ReferenceId.Should().Be(reservation.Id.ToString());

        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.reservation.created.v1");
        item.DomainEvents.Should().Contain(e => e.EventType == "inventory.stock.low.v1");
    }

    [Fact]
    public void Reserve_ShouldThrowInsufficientStock_WhenQuantityExceedsAvailable()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-INSUFF"), "Limited", 3, 1, "admin-1", Now);

        var act = () => item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(60), Now.AddMinutes(1));

        act.Should().Throw<InsufficientStockException>()
            .Which.ErrorCode.Should().Be("INSUFFICIENT_STOCK");
        item.AvailableQuantity.Should().Be(3);
        item.ReservedQuantity.Should().Be(0);
        item.Version.Should().Be(1);
    }

    [Fact]
    public void ConfirmReservation_ShouldDecrementReservedAndRecordMovement()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-CONF"), "Confirmable", 10, 2, "admin-1", Now);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(60), Now.AddSeconds(10));
        item.ClearDomainEvents();

        var movement = item.ConfirmReservation(reservation, "user-1", Now.AddSeconds(30));

        reservation.Status.Should().Be(ReservationStatus.Confirmed);
        item.AvailableQuantity.Should().Be(6);
        item.ReservedQuantity.Should().Be(0);
        item.TotalQuantity.Should().Be(6);
        item.Version.Should().Be(3);

        movement.Type.Should().Be(MovementType.Confirm);
        movement.QuantityDelta.Should().Be(0);
        movement.AvailableAfter.Should().Be(6);
        movement.ReservedAfter.Should().Be(0);
        movement.ReferenceId.Should().Be(reservation.Id.ToString());

        item.DomainEvents.Should().ContainSingle()
            .Which.EventType.Should().Be("inventory.reservation.confirmed.v1");
    }

    [Fact]
    public void ConfirmReservation_ShouldFailDeterministically_WhenReservationIsExpired()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-EXP-CONF"), "Expirable", 10, 2, "admin-1", Now);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(30), Now);
        item.ClearDomainEvents();

        var act = () => item.ConfirmReservation(reservation, "user-1", Now.AddSeconds(30));

        act.Should().Throw<InvalidReservationStateException>()
            .Which.ErrorCode.Should().Be("INVALID_RESERVATION_STATE");
        item.AvailableQuantity.Should().Be(6);
        item.ReservedQuantity.Should().Be(4);
        item.Version.Should().Be(2);
    }

    [Fact]
    public void ReleaseReservation_ShouldRestoreAvailableAndRecordMovement()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-REL"), "Releasable", 10, 2, "admin-1", Now);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(60), Now);
        item.ClearDomainEvents();

        var movement = item.ReleaseReservation(reservation, "Customer cancelled", "user-1", Now.AddSeconds(20));

        reservation.Status.Should().Be(ReservationStatus.Released);
        item.AvailableQuantity.Should().Be(10);
        item.ReservedQuantity.Should().Be(0);
        item.TotalQuantity.Should().Be(10);
        item.Version.Should().Be(3);

        movement.Type.Should().Be(MovementType.Release);
        movement.QuantityDelta.Should().Be(4);
        movement.AvailableAfter.Should().Be(10);
        movement.ReservedAfter.Should().Be(0);
        movement.Reason.Should().Be("Customer cancelled");

        item.DomainEvents.Should().ContainSingle()
            .Which.EventType.Should().Be("inventory.reservation.released.v1");
    }

    [Fact]
    public void ExpireReservation_ShouldRestoreAvailableAndRecordMovement()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-EXP"), "Expirable", 10, 2, "admin-1", Now);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(30), Now);
        item.ClearDomainEvents();

        var movement = item.ExpireReservation(reservation, Now.AddSeconds(35));

        reservation.Status.Should().Be(ReservationStatus.Expired);
        item.AvailableQuantity.Should().Be(10);
        item.ReservedQuantity.Should().Be(0);
        item.TotalQuantity.Should().Be(10);
        item.Version.Should().Be(3);

        movement.Type.Should().Be(MovementType.Expire);
        movement.QuantityDelta.Should().Be(4);
        movement.AvailableAfter.Should().Be(10);
        movement.ReservedAfter.Should().Be(0);
        movement.ActorId.Should().Be("system");

        item.DomainEvents.Should().ContainSingle()
            .Which.EventType.Should().Be("inventory.reservation.expired.v1");
    }

    [Fact]
    public void ReservationOperations_ShouldRejectReservationBelongingToDifferentItem()
    {
        var (itemA, _) = InventoryItem.Create(Sku.Create("SKU-A01"), "Item A", 10, 2, "admin-1", Now);
        var (itemB, _) = InventoryItem.Create(Sku.Create("SKU-B01"), "Item B", 10, 2, "admin-1", Now);
        var (reservationA, _) = itemA.Reserve(Guid.NewGuid(), Guid.NewGuid(), 2, ReservationTtl.Create(60), Now);

        var actConfirm = () => itemB.ConfirmReservation(reservationA, "user-1", Now.AddSeconds(10));
        var actRelease = () => itemB.ReleaseReservation(reservationA, "wrong item", "user-1", Now.AddSeconds(10));
        var actExpire = () => itemB.ExpireReservation(reservationA, Now.AddSeconds(120));

        actConfirm.Should().Throw<InvalidReservationStateException>();
        actRelease.Should().Throw<InvalidReservationStateException>();
        actExpire.Should().Throw<InvalidReservationStateException>();
    }

    [Fact]
    public void LedgerInvariant_SumOfMovementDeltas_ShouldAlwaysEqualAvailableQuantity()
    {
        var movements = new List<StockMovement>();
        var (item, initial) = InventoryItem.Create(Sku.Create("SKU-LEDGER"), "Ledger Item", 20, 5, "admin-1", Now);
        movements.Add(initial!);
        movements.Add(item.Restock(10, "Replenish", "admin-1", Now.AddSeconds(5)));
        movements.Add(item.Adjust(-3, "Audit fix", "admin-1", Now.AddSeconds(10)));

        var (res1, movRes1) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 7, ReservationTtl.Create(60), Now.AddSeconds(15));
        movements.Add(movRes1);
        var (res2, movRes2) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 5, ReservationTtl.Create(30), Now.AddSeconds(20));
        movements.Add(movRes2);
        var (res3, movRes3) = item.Reserve(Guid.NewGuid(), Guid.NewGuid(), 4, ReservationTtl.Create(60), Now.AddSeconds(25));
        movements.Add(movRes3);

        movements.Add(item.ConfirmReservation(res1, "user-1", Now.AddSeconds(30)));
        movements.Add(item.ReleaseReservation(res3, "Changed mind", "user-3", Now.AddSeconds(35)));
        movements.Add(item.ExpireReservation(res2, Now.AddSeconds(60)));

        // Expected: 20 + 10 - 3 - 7 - 5 - 4 + 0 + 4 + 5 = 20 available, 0 reserved
        item.AvailableQuantity.Should().Be(20);
        item.ReservedQuantity.Should().Be(0);
        movements.Sum(m => m.QuantityDelta).Should().Be(item.AvailableQuantity);
    }
}
