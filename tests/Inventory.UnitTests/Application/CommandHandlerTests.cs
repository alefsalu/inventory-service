using FluentAssertions;
using Inventory.Application.Abstractions;
using Inventory.Application.Commands;
using Inventory.Application.Services;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;
using NSubstitute;
using Xunit;

namespace Inventory.UnitTests.Application;

public sealed class CommandHandlerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly IInventoryWriteRepository _writeRepository = Substitute.For<IInventoryWriteRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly IInventoryCache _cache = Substitute.For<IInventoryCache>();
    private readonly IClock _clock = Substitute.For<IClock>();
    private readonly ConcurrencyRetryPolicy _retryPolicy;

    public CommandHandlerTests()
    {
        _clock.UtcNow.Returns(FixedNow);
        _retryPolicy = new ConcurrencyRetryPolicy(_unitOfWork, (_, _) => Task.CompletedTask);
    }

    [Fact]
    public async Task CreateItemHandler_Should_Create_Item_Add_Initial_Movement_And_Invalidate_Cache()
    {
        _writeRepository.ExistsBySkuAsync(Arg.Any<Sku>(), Arg.Any<CancellationToken>()).Returns(false);

        var handler = new CreateItemHandler(_writeRepository, _unitOfWork, _cache, _clock);
        var result = await handler.HandleAsync(
            new CreateItemCommand("  sku-abc-1  ", "Mechanical Keyboard", 25, 5, "admin-1"));

        result.Sku.Should().Be("SKU-ABC-1");
        result.Name.Should().Be("Mechanical Keyboard");
        result.AvailableQuantity.Should().Be(25);
        result.ReservedQuantity.Should().Be(0);
        result.TotalQuantity.Should().Be(25);
        result.ReorderThreshold.Should().Be(5);
        result.Version.Should().Be(1);
        result.CreatedAt.Should().Be(FixedNow);

        await _writeRepository.Received(1).AddItemAsync(
            Arg.Is<InventoryItem>(i => i.Sku.Value == "SKU-ABC-1"),
            Arg.Any<CancellationToken>());
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.InitialStock && m.QuantityDelta == 25),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-ABC-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateItemHandler_With_Zero_Initial_Quantity_Should_Not_Add_Movement()
    {
        _writeRepository.ExistsBySkuAsync(Arg.Any<Sku>(), Arg.Any<CancellationToken>()).Returns(false);

        var handler = new CreateItemHandler(_writeRepository, _unitOfWork, _cache, _clock);
        var result = await handler.HandleAsync(
            new CreateItemCommand("SKU-ZERO-1", "Empty Item", 0, 5, "admin-1"));

        result.AvailableQuantity.Should().Be(0);
        await _writeRepository.DidNotReceive().AddMovementAsync(Arg.Any<StockMovement>(), Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateItemHandler_When_Sku_Exists_Should_Throw_SkuAlreadyExistsException()
    {
        _writeRepository.ExistsBySkuAsync(Sku.Create("SKU-DUP-1"), Arg.Any<CancellationToken>()).Returns(true);

        var handler = new CreateItemHandler(_writeRepository, _unitOfWork, _cache, _clock);
        var act = () => handler.HandleAsync(new CreateItemCommand("sku-dup-1", "Duplicate", 10, 2, "admin-1"));

        await act.Should().ThrowAsync<SkuAlreadyExistsException>();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.DidNotReceive().RemoveItemAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestockItemHandler_Should_Increase_Stock_And_Invalidate_Cache()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-RES-1"), "Mouse", 10, 2, "admin-1", FixedNow);
        _writeRepository.GetItemBySkuAsync(Sku.Create("SKU-RES-1"), Arg.Any<CancellationToken>()).Returns(item);

        var handler = new RestockItemHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new RestockItemCommand("sku-res-1", 15, "Supplier delivery", "admin-1"));

        result.AvailableQuantity.Should().Be(25);
        result.Version.Should().Be(2);
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.Restock && m.QuantityDelta == 15),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-RES-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RestockItemHandler_When_Item_Not_Found_Should_Throw_ItemNotFoundException()
    {
        _writeRepository.GetItemBySkuAsync(Arg.Any<Sku>(), Arg.Any<CancellationToken>()).Returns((InventoryItem?)null);

        var handler = new RestockItemHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(new RestockItemCommand("SKU-MISS-1", 5, "Restock", "admin-1"));

        await act.Should().ThrowAsync<ItemNotFoundException>();
    }

    [Fact]
    public async Task AdjustStockHandler_Should_Adjust_Stock_And_Invalidate_Cache()
    {
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-ADJ-1"), "Monitor", 20, 5, "admin-1", FixedNow);
        _writeRepository.GetItemBySkuAsync(Sku.Create("SKU-ADJ-1"), Arg.Any<CancellationToken>()).Returns(item);

        var handler = new AdjustStockHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new AdjustStockCommand("sku-adj-1", -4, "Damaged units", "admin-1"));

        result.AvailableQuantity.Should().Be(16);
        result.Version.Should().Be(2);
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.Adjustment && m.QuantityDelta == -4),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-ADJ-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AdjustStockHandler_When_Item_Not_Found_Should_Throw_ItemNotFoundException()
    {
        _writeRepository.GetItemBySkuAsync(Arg.Any<Sku>(), Arg.Any<CancellationToken>()).Returns((InventoryItem?)null);

        var handler = new AdjustStockHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(new AdjustStockCommand("SKU-MISS-2", 5, "Correction", "admin-1"));

        await act.Should().ThrowAsync<ItemNotFoundException>();
    }

    [Fact]
    public async Task CreateReservationHandler_Should_Reserve_And_Return_Uppercase_Status()
    {
        var orderId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-RSV-1"), "Laptop", 10, 2, "admin-1", FixedNow);
        _writeRepository.GetItemBySkuAsync(Sku.Create("SKU-RSV-1"), Arg.Any<CancellationToken>()).Returns(item);

        var handler = new CreateReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new CreateReservationCommand("sku-rsv-1", orderId, userId, 3, 600));

        result.Sku.Should().Be("SKU-RSV-1");
        result.OrderId.Should().Be(orderId);
        result.UserId.Should().Be(userId);
        result.Quantity.Should().Be(3);
        result.Status.Should().Be("PENDING");
        result.ExpiresAt.Should().Be(FixedNow.AddSeconds(600));

        await _writeRepository.Received(1).AddReservationAsync(Arg.Any<Reservation>(), Arg.Any<CancellationToken>());
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.Reserve && m.QuantityDelta == -3),
            Arg.Any<CancellationToken>());
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-RSV-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateReservationHandler_Should_Retry_On_ConcurrentModification_And_Succeed()
    {
        var orderId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var sku = Sku.Create("SKU-CONC-1");

        _writeRepository.GetItemBySkuAsync(sku, Arg.Any<CancellationToken>())
            .Returns(_ => InventoryItem.Create(sku, "GPU", 10, 2, "admin-1", FixedNow).Item);

        var saveAttempts = 0;
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                saveAttempts++;
                if (saveAttempts < 3)
                {
                    throw new ConcurrentModificationException();
                }

                return Task.CompletedTask;
            });

        var handler = new CreateReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new CreateReservationCommand("SKU-CONC-1", orderId, userId, 2, null));

        result.Status.Should().Be("PENDING");
        result.ExpiresAt.Should().Be(FixedNow.AddSeconds(ReservationTtl.DefaultSeconds));
        saveAttempts.Should().Be(3);
        _unitOfWork.Received(2).ResetTracking();
        await _cache.Received(1).RemoveItemAsync("SKU-CONC-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CreateReservationHandler_When_Retries_Exhausted_Should_Throw_ConcurrentModificationException()
    {
        var sku = Sku.Create("SKU-CONC-2");
        _writeRepository.GetItemBySkuAsync(sku, Arg.Any<CancellationToken>())
            .Returns(_ => InventoryItem.Create(sku, "CPU", 10, 2, "admin-1", FixedNow).Item);

        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<Task>(_ => throw new ConcurrentModificationException());

        var handler = new CreateReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(
            new CreateReservationCommand("SKU-CONC-2", Guid.NewGuid(), Guid.NewGuid(), 1, 60));

        await act.Should().ThrowAsync<ConcurrentModificationException>();
        await _unitOfWork.Received(3).SaveChangesAsync(Arg.Any<CancellationToken>());
        _unitOfWork.Received(2).ResetTracking();
        await _cache.DidNotReceive().RemoveItemAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmReservationHandler_Should_Confirm_For_Owner()
    {
        var ownerId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-CFM-1"), "Desk", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 4, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ConfirmReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new ConfirmReservationCommand(reservation.Id, ownerId, IsAdmin: false));

        result.Status.Should().Be("CONFIRMED");
        item.ReservedQuantity.Should().Be(0);
        item.AvailableQuantity.Should().Be(6);
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.Confirm),
            Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-CFM-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmReservationHandler_Should_Allow_Admin_For_Another_Users_Reservation()
    {
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-CFM-2"), "Chair", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ConfirmReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(new ConfirmReservationCommand(reservation.Id, adminId, IsAdmin: true));

        result.Status.Should().Be("CONFIRMED");
    }

    [Fact]
    public async Task ConfirmReservationHandler_Should_Throw_Forbidden_For_Different_NonAdmin_User()
    {
        var ownerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-CFM-3"), "Lamp", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);

        var handler = new ConfirmReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(new ConfirmReservationCommand(reservation.Id, otherUserId, IsAdmin: false));

        await act.Should().ThrowAsync<ForbiddenDomainException>();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmReservationHandler_When_Expired_Should_Throw_InvalidReservationStateException()
    {
        var ownerId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-CFM-4"), "Cable", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(60), FixedNow);
        _clock.UtcNow.Returns(FixedNow.AddSeconds(61));

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ConfirmReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(new ConfirmReservationCommand(reservation.Id, ownerId, IsAdmin: false));

        await act.Should().ThrowAsync<InvalidReservationStateException>();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmReservationHandler_When_Not_Found_Should_Throw_ReservationNotFoundException()
    {
        _writeRepository.GetReservationByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((Reservation?)null);

        var handler = new ConfirmReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(new ConfirmReservationCommand(Guid.NewGuid(), Guid.NewGuid(), IsAdmin: false));

        await act.Should().ThrowAsync<ReservationNotFoundException>();
    }

    [Fact]
    public async Task ReleaseReservationHandler_Should_Release_Restore_Stock_And_Invalidate_Cache()
    {
        var ownerId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-REL-1"), "Headset", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 4, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ReleaseReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(
            new ReleaseReservationCommand(reservation.Id, ownerId, IsAdmin: false, "Order cancelled"));

        result.Status.Should().Be("RELEASED");
        item.AvailableQuantity.Should().Be(10);
        item.ReservedQuantity.Should().Be(0);
        await _writeRepository.Received(1).AddMovementAsync(
            Arg.Is<StockMovement>(m => m.Type == MovementType.Release && m.QuantityDelta == 4),
            Arg.Any<CancellationToken>());
        await _cache.Received(1).RemoveItemAsync("SKU-REL-1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReleaseReservationHandler_Should_Throw_Forbidden_For_Different_NonAdmin_User()
    {
        var ownerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-REL-2"), "Webcam", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);

        var handler = new ReleaseReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(
            new ReleaseReservationCommand(reservation.Id, otherUserId, IsAdmin: false, "Cancel"));

        await act.Should().ThrowAsync<ForbiddenDomainException>();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ReleaseReservationHandler_Should_Allow_Admin_For_Another_Users_Reservation()
    {
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-REL-3"), "Mic", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(300), FixedNow);

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ReleaseReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var result = await handler.HandleAsync(
            new ReleaseReservationCommand(reservation.Id, adminId, IsAdmin: true, null));

        result.Status.Should().Be("RELEASED");
    }

    [Fact]
    public async Task ReleaseReservationHandler_When_Expired_Should_Throw_InvalidReservationStateException()
    {
        var ownerId = Guid.NewGuid();
        var (item, _) = InventoryItem.Create(Sku.Create("SKU-REL-4"), "Hub", 10, 2, "admin-1", FixedNow);
        var (reservation, _) = item.Reserve(Guid.NewGuid(), ownerId, 2, ReservationTtl.Create(60), FixedNow);
        _clock.UtcNow.Returns(FixedNow.AddSeconds(60));

        _writeRepository.GetReservationByIdAsync(reservation.Id, Arg.Any<CancellationToken>()).Returns(reservation);
        _writeRepository.GetItemByIdAsync(item.Id, Arg.Any<CancellationToken>()).Returns(item);

        var handler = new ReleaseReservationHandler(_writeRepository, _unitOfWork, _cache, _clock, _retryPolicy);
        var act = () => handler.HandleAsync(
            new ReleaseReservationCommand(reservation.Id, ownerId, IsAdmin: false, "Too late"));

        await act.Should().ThrowAsync<InvalidReservationStateException>();
    }
}
