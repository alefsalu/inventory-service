using FluentAssertions;
using Inventory.Application;
using Inventory.Application.Abstractions;
using Inventory.Application.Contracts;
using Inventory.Application.Queries;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Inventory.UnitTests.Application;

public sealed class QueryHandlerTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly IInventoryReadRepository _readRepository = Substitute.For<IInventoryReadRepository>();
    private readonly IInventoryCache _cache = Substitute.For<IInventoryCache>();

    private static InventoryItemDto SampleItemDto(string sku = "SKU-QRY-1") =>
        new(Guid.NewGuid(), sku, "Sample Item", 10, 2, 12, 3, 1, FixedNow, FixedNow);

    [Fact]
    public async Task GetItemBySkuHandler_When_Cache_Hit_Should_Return_Cached_Without_Querying_Db()
    {
        var cached = SampleItemDto("SKU-HIT-1");
        _cache.GetItemAsync("SKU-HIT-1", Arg.Any<CancellationToken>()).Returns(cached);

        var handler = new GetItemBySkuHandler(_readRepository, _cache);
        var result = await handler.HandleAsync(new GetItemBySkuQuery("  sku-hit-1 "));

        result.Should().Be(cached);
        await _readRepository.DidNotReceive().GetItemBySkuAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await _cache.DidNotReceive().SetItemAsync(Arg.Any<InventoryItemDto>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetItemBySkuHandler_When_Cache_Miss_Should_Query_Db_And_Populate_Cache()
    {
        var dbItem = SampleItemDto("SKU-MISS-1");
        _cache.GetItemAsync("SKU-MISS-1", Arg.Any<CancellationToken>()).Returns((InventoryItemDto?)null);
        _readRepository.GetItemBySkuAsync("SKU-MISS-1", Arg.Any<CancellationToken>()).Returns(dbItem);

        var handler = new GetItemBySkuHandler(_readRepository, _cache);
        var result = await handler.HandleAsync(new GetItemBySkuQuery("sku-miss-1"));

        result.Should().Be(dbItem);
        await _cache.Received(1).SetItemAsync(dbItem, TimeSpan.FromSeconds(30), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetItemBySkuHandler_When_Not_Found_Should_Throw_ItemNotFoundException()
    {
        _cache.GetItemAsync("SKU-404-1", Arg.Any<CancellationToken>()).Returns((InventoryItemDto?)null);
        _readRepository.GetItemBySkuAsync("SKU-404-1", Arg.Any<CancellationToken>()).Returns((InventoryItemDto?)null);

        var handler = new GetItemBySkuHandler(_readRepository, _cache);
        var act = () => handler.HandleAsync(new GetItemBySkuQuery("SKU-404-1"));

        await act.Should().ThrowAsync<ItemNotFoundException>();
    }

    [Fact]
    public async Task ListItemsHandler_Should_Return_Paged_Result_With_Normalized_Filter()
    {
        var expected = new PagedResult<InventoryItemDto>([SampleItemDto()], 0, 20, 1, 1);
        _readRepository.ListItemsAsync(0, 20, "LAPTOP", Arg.Any<CancellationToken>()).Returns(expected);

        var handler = new ListItemsHandler(_readRepository);
        var result = await handler.HandleAsync(new ListItemsQuery(0, 20, "  laptop "));

        result.Should().Be(expected);
    }

    [Theory]
    [InlineData(-1, 20)]
    [InlineData(0, 0)]
    [InlineData(0, -5)]
    [InlineData(0, 101)]
    public async Task ListItemsHandler_With_Invalid_Pagination_Should_Throw_ValidationDomainException(int page, int size)
    {
        var handler = new ListItemsHandler(_readRepository);
        var act = () => handler.HandleAsync(new ListItemsQuery(page, size, null));

        await act.Should().ThrowAsync<ValidationDomainException>();
        await _readRepository.DidNotReceive().ListItemsAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ListMovementsHandler_Should_Return_Movements_When_Item_Exists()
    {
        var itemDto = SampleItemDto("SKU-MOV-1");
        var movementDto = new StockMovementDto(
            Guid.NewGuid(),
            itemDto.Id,
            "SKU-MOV-1",
            "INITIAL_STOCK",
            10,
            10,
            0,
            null,
            "Initial stock",
            "admin-1",
            FixedNow);
        var expected = new PagedResult<StockMovementDto>([movementDto], 0, 10, 1, 1);

        _readRepository.GetItemBySkuAsync("SKU-MOV-1", Arg.Any<CancellationToken>()).Returns(itemDto);
        _readRepository.ListMovementsAsync("SKU-MOV-1", 0, 10, Arg.Any<CancellationToken>()).Returns(expected);

        var handler = new ListMovementsHandler(_readRepository);
        var result = await handler.HandleAsync(new ListMovementsQuery("sku-mov-1", 0, 10));

        result.Should().Be(expected);
    }

    [Fact]
    public async Task ListMovementsHandler_When_Item_Not_Found_Should_Throw_ItemNotFoundException()
    {
        _readRepository.GetItemBySkuAsync("SKU-NONE-1", Arg.Any<CancellationToken>()).Returns((InventoryItemDto?)null);

        var handler = new ListMovementsHandler(_readRepository);
        var act = () => handler.HandleAsync(new ListMovementsQuery("SKU-NONE-1", 0, 10));

        await act.Should().ThrowAsync<ItemNotFoundException>();
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(0, 0)]
    [InlineData(0, 101)]
    public async Task ListMovementsHandler_With_Invalid_Pagination_Should_Throw_ValidationDomainException(int page, int size)
    {
        var handler = new ListMovementsHandler(_readRepository);
        var act = () => handler.HandleAsync(new ListMovementsQuery("SKU-MOV-1", page, size));

        await act.Should().ThrowAsync<ValidationDomainException>();
    }

    [Fact]
    public async Task GetReservationByIdHandler_Should_Return_Reservation_For_Owner()
    {
        var ownerId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();
        var dto = new ReservationDto(
            reservationId,
            Guid.NewGuid(),
            "SKU-QRY-1",
            Guid.NewGuid(),
            ownerId,
            3,
            "PENDING",
            FixedNow.AddMinutes(15),
            FixedNow,
            FixedNow);

        _readRepository.GetReservationByIdAsync(reservationId, Arg.Any<CancellationToken>()).Returns(dto);

        var handler = new GetReservationByIdHandler(_readRepository);
        var result = await handler.HandleAsync(new GetReservationByIdQuery(reservationId, ownerId, IsAdmin: false));

        result.Should().Be(dto);
    }

    [Fact]
    public async Task GetReservationByIdHandler_Should_Allow_Admin_For_Another_Users_Reservation()
    {
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();
        var dto = new ReservationDto(
            reservationId,
            Guid.NewGuid(),
            "SKU-QRY-1",
            Guid.NewGuid(),
            ownerId,
            3,
            "PENDING",
            FixedNow.AddMinutes(15),
            FixedNow,
            FixedNow);

        _readRepository.GetReservationByIdAsync(reservationId, Arg.Any<CancellationToken>()).Returns(dto);

        var handler = new GetReservationByIdHandler(_readRepository);
        var result = await handler.HandleAsync(new GetReservationByIdQuery(reservationId, adminId, IsAdmin: true));

        result.Should().Be(dto);
    }

    [Fact]
    public async Task GetReservationByIdHandler_Should_Throw_Forbidden_For_Different_NonAdmin_User()
    {
        var ownerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var reservationId = Guid.NewGuid();
        var dto = new ReservationDto(
            reservationId,
            Guid.NewGuid(),
            "SKU-QRY-1",
            Guid.NewGuid(),
            ownerId,
            3,
            "PENDING",
            FixedNow.AddMinutes(15),
            FixedNow,
            FixedNow);

        _readRepository.GetReservationByIdAsync(reservationId, Arg.Any<CancellationToken>()).Returns(dto);

        var handler = new GetReservationByIdHandler(_readRepository);
        var act = () => handler.HandleAsync(new GetReservationByIdQuery(reservationId, otherUserId, IsAdmin: false));

        await act.Should().ThrowAsync<ForbiddenDomainException>();
    }

    [Fact]
    public async Task GetReservationByIdHandler_When_Not_Found_Should_Throw_ReservationNotFoundException()
    {
        _readRepository.GetReservationByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns((ReservationDto?)null);

        var handler = new GetReservationByIdHandler(_readRepository);
        var act = () => handler.HandleAsync(new GetReservationByIdQuery(Guid.NewGuid(), Guid.NewGuid(), IsAdmin: false));

        await act.Should().ThrowAsync<ReservationNotFoundException>();
    }

    [Fact]
    public void Mappings_Should_Serialize_All_ReservationStatus_And_MovementType_Values_Correctly()
    {
        ReservationStatus.Pending.ToWireString().Should().Be("PENDING");
        ReservationStatus.Confirmed.ToWireString().Should().Be("CONFIRMED");
        ReservationStatus.Released.ToWireString().Should().Be("RELEASED");
        ReservationStatus.Expired.ToWireString().Should().Be("EXPIRED");

        MovementType.InitialStock.ToWireString().Should().Be("INITIAL_STOCK");
        MovementType.Restock.ToWireString().Should().Be("RESTOCK");
        MovementType.Adjustment.ToWireString().Should().Be("ADJUSTMENT");
        MovementType.Reserve.ToWireString().Should().Be("RESERVE");
        MovementType.Confirm.ToWireString().Should().Be("CONFIRM");
        MovementType.Release.ToWireString().Should().Be("RELEASE");
        MovementType.Expire.ToWireString().Should().Be("EXPIRE");

        var (item, initialMovement) = InventoryItem.Create(Sku.Create("SKU-MAP-1"), "Item", 5, 1, "admin", FixedNow);
        var movementDto = initialMovement!.ToDto();
        movementDto.Type.Should().Be("INITIAL_STOCK");
        movementDto.Sku.Should().Be("SKU-MAP-1");
        movementDto.QuantityDelta.Should().Be(5);
    }

    [Fact]
    public void AddApplication_Should_Register_All_Handlers_And_RetryPolicy()
    {
        var services = new TestServiceCollection();
        services.AddApplication();

        var registeredTypes = services.Select(d => d.ServiceType).ToHashSet();

        registeredTypes.Should().Contain(typeof(Inventory.Application.Services.ConcurrencyRetryPolicy));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.CreateItemHandler));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.RestockItemHandler));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.AdjustStockHandler));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.CreateReservationHandler));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.ConfirmReservationHandler));
        registeredTypes.Should().Contain(typeof(Inventory.Application.Commands.ReleaseReservationHandler));
        registeredTypes.Should().Contain(typeof(GetItemBySkuHandler));
        registeredTypes.Should().Contain(typeof(ListItemsHandler));
        registeredTypes.Should().Contain(typeof(ListMovementsHandler));
        registeredTypes.Should().Contain(typeof(GetReservationByIdHandler));
    }

    private sealed class TestServiceCollection : List<ServiceDescriptor>, IServiceCollection;
}
