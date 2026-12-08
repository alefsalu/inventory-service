using FluentAssertions;
using Inventory.Domain.Common;
using Inventory.Domain.ValueObjects;
using Xunit;

namespace Inventory.UnitTests.Domain;

public sealed class SkuTests
{
    [Theory]
    [InlineData("sku-001", "SKU-001")]
    [InlineData("  abc_123  ", "ABC_123")]
    [InlineData("A1B", "A1B")]
    [InlineData("PROD-2026_ULTRA-99", "PROD-2026_ULTRA-99")]
    public void Create_ShouldNormalizeValidSku(string input, string expected)
    {
        var sku = Sku.Create(input);

        sku.Value.Should().Be(expected);
        sku.ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("AB")]
    [InlineData("-ABC")]
    [InlineData("_ABC")]
    [InlineData("ABC DEF")]
    [InlineData("ABC@123")]
    [InlineData("ABC/123")]
    public void Create_ShouldThrowValidationDomainException_WhenInvalid(string? input)
    {
        var act = () => Sku.Create(input!);

        var ex = act.Should().Throw<ValidationDomainException>().Which;
        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be("VALIDATION_ERROR");
        ex.Errors.Should().ContainSingle(e => e.Field == "sku");
    }

    [Fact]
    public void Create_ShouldRejectSkuLongerThan64Characters()
    {
        var tooLong = new string('A', 65);

        var act = () => Sku.Create(tooLong);

        act.Should().Throw<ValidationDomainException>()
            .Which.Errors.Should().ContainSingle(e => e.Field == "sku");
    }

    [Fact]
    public void Create_ShouldAcceptSkuOf64Characters()
    {
        var maxLen = new string('A', 64);

        var sku = Sku.Create(maxLen);

        sku.Value.Should().Be(maxLen);
    }

    [Fact]
    public void Equality_ShouldCompareNormalizedValue()
    {
        var a = Sku.Create("item-100");
        var b = Sku.Create("  ITEM-100 ");

        a.Should().Be(b);
        (a == b).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void Quantity_Positive_ShouldAcceptPositiveValues(int value)
    {
        var qty = Quantity.Positive(value);

        qty.Value.Should().Be(value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-50)]
    public void Quantity_Positive_ShouldRejectZeroOrNegative(int value)
    {
        var act = () => Quantity.Positive(value);

        var ex = act.Should().Throw<ValidationDomainException>().Which;
        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be("VALIDATION_ERROR");
        ex.Errors.Should().ContainSingle(e => e.Field == "quantity");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(42)]
    public void Quantity_NonNegative_ShouldAcceptZeroOrPositive(int value)
    {
        var qty = Quantity.NonNegative(value);

        qty.Value.Should().Be(value);
    }

    [Fact]
    public void Quantity_NonNegative_ShouldRejectNegative()
    {
        var act = () => Quantity.NonNegative(-1, "reorderThreshold");

        var ex = act.Should().Throw<ValidationDomainException>().Which;
        ex.Errors.Should().ContainSingle(e => e.Field == "reorderThreshold");
    }

    [Fact]
    public void ReservationTtl_Create_ShouldUseDefault900Seconds_WhenNull()
    {
        var ttl = ReservationTtl.Create(null);

        ttl.Seconds.Should().Be(900);
        ttl.Duration.Should().Be(TimeSpan.FromSeconds(900));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(60)]
    [InlineData(86400)]
    public void ReservationTtl_Create_ShouldAcceptValidRange(int seconds)
    {
        var ttl = ReservationTtl.Create(seconds);

        ttl.Seconds.Should().Be(seconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-10)]
    [InlineData(86401)]
    public void ReservationTtl_Create_ShouldRejectOutOfRange(int seconds)
    {
        var act = () => ReservationTtl.Create(seconds);

        var ex = act.Should().Throw<ValidationDomainException>().Which;
        ex.StatusCode.Should().Be(400);
        ex.ErrorCode.Should().Be("VALIDATION_ERROR");
        ex.Errors.Should().ContainSingle(e => e.Field == "ttlSeconds");
    }
}
