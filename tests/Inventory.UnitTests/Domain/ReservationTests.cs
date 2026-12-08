using FluentAssertions;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Inventory.Domain.Enums;
using Inventory.Domain.ValueObjects;
using Xunit;

namespace Inventory.UnitTests.Domain;

public sealed class ReservationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private static Reservation CreatePendingReservation(int ttlSeconds = 60)
    {
        return Reservation.Create(
            Guid.NewGuid(),
            Sku.Create("SKU-RES-01"),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Quantity.Positive(3),
            ReservationTtl.Create(ttlSeconds),
            Now);
    }

    [Fact]
    public void Create_ShouldInitializePendingReservationWithComputedExpiry()
    {
        var itemId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var sku = Sku.Create("sku-res-01");

        var reservation = Reservation.Create(
            itemId,
            sku,
            orderId,
            userId,
            Quantity.Positive(5),
            ReservationTtl.Create(120),
            Now);

        reservation.Id.Should().NotBeEmpty();
        reservation.InventoryItemId.Should().Be(itemId);
        reservation.Sku.Should().Be(sku);
        reservation.OrderId.Should().Be(orderId);
        reservation.UserId.Should().Be(userId);
        reservation.Quantity.Should().Be(5);
        reservation.Status.Should().Be(ReservationStatus.Pending);
        reservation.CreatedAt.Should().Be(Now);
        reservation.UpdatedAt.Should().Be(Now);
        reservation.ExpiresAt.Should().Be(Now.AddSeconds(120));
    }

    [Fact]
    public void Confirm_ShouldTransitionToConfirmed_WhenPendingAndNotExpired()
    {
        var reservation = CreatePendingReservation(60);
        var confirmTime = Now.AddSeconds(30);

        reservation.Confirm(confirmTime);

        reservation.Status.Should().Be(ReservationStatus.Confirmed);
        reservation.UpdatedAt.Should().Be(confirmTime);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(61)]
    public void Confirm_ShouldThrowInvalidReservationState_WhenExpired(int elapsedSeconds)
    {
        var reservation = CreatePendingReservation(60);

        var act = () => reservation.Confirm(Now.AddSeconds(elapsedSeconds));

        var ex = act.Should().Throw<InvalidReservationStateException>().Which;
        ex.StatusCode.Should().Be(422);
        ex.ErrorCode.Should().Be("INVALID_RESERVATION_STATE");
        reservation.Status.Should().Be(ReservationStatus.Pending);
    }

    [Fact]
    public void Confirm_ShouldThrowInvalidReservationState_WhenAlreadyConfirmed()
    {
        var reservation = CreatePendingReservation(60);
        reservation.Confirm(Now.AddSeconds(10));

        var act = () => reservation.Confirm(Now.AddSeconds(20));

        act.Should().Throw<InvalidReservationStateException>()
            .Which.ErrorCode.Should().Be("INVALID_RESERVATION_STATE");
    }

    [Fact]
    public void Release_ShouldTransitionToReleased_WhenPendingAndNotExpired()
    {
        var reservation = CreatePendingReservation(60);
        var releaseTime = Now.AddSeconds(15);

        reservation.Release(releaseTime);

        reservation.Status.Should().Be(ReservationStatus.Released);
        reservation.UpdatedAt.Should().Be(releaseTime);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(90)]
    public void Release_ShouldThrowInvalidReservationState_WhenExpired(int elapsedSeconds)
    {
        var reservation = CreatePendingReservation(60);

        var act = () => reservation.Release(Now.AddSeconds(elapsedSeconds));

        act.Should().Throw<InvalidReservationStateException>()
            .Which.ErrorCode.Should().Be("INVALID_RESERVATION_STATE");
    }

    [Fact]
    public void Release_ShouldThrowInvalidReservationState_WhenAlreadyConfirmed()
    {
        var reservation = CreatePendingReservation(60);
        reservation.Confirm(Now.AddSeconds(10));

        var act = () => reservation.Release(Now.AddSeconds(20));

        act.Should().Throw<InvalidReservationStateException>();
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    public void Expire_ShouldTransitionToExpired_WhenPendingAndAtOrPastExpiry(int elapsedSeconds)
    {
        var reservation = CreatePendingReservation(60);
        var expireTime = Now.AddSeconds(elapsedSeconds);

        reservation.Expire(expireTime);

        reservation.Status.Should().Be(ReservationStatus.Expired);
        reservation.UpdatedAt.Should().Be(expireTime);
    }

    [Fact]
    public void Expire_ShouldThrowInvalidReservationState_WhenNotYetExpired()
    {
        var reservation = CreatePendingReservation(60);

        var act = () => reservation.Expire(Now.AddSeconds(59));

        act.Should().Throw<InvalidReservationStateException>()
            .Which.ErrorCode.Should().Be("INVALID_RESERVATION_STATE");
        reservation.Status.Should().Be(ReservationStatus.Pending);
    }

    [Fact]
    public void Expire_ShouldThrowInvalidReservationState_WhenAlreadyReleased()
    {
        var reservation = CreatePendingReservation(60);
        reservation.Release(Now.AddSeconds(10));

        var act = () => reservation.Expire(Now.AddSeconds(120));

        act.Should().Throw<InvalidReservationStateException>();
    }
}
