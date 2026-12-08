using System.Globalization;
using Inventory.Domain.Common;

namespace Inventory.Domain.ValueObjects;

public sealed record Quantity
{
    private Quantity(int value)
    {
        Value = value;
    }

    public int Value { get; }

    public static Quantity Positive(int value, string fieldName = "quantity")
    {
        if (value <= 0)
        {
            throw new ValidationDomainException(fieldName, $"'{fieldName}' must be greater than zero.");
        }

        return new Quantity(value);
    }

    public static Quantity NonNegative(int value, string fieldName = "quantity")
    {
        if (value < 0)
        {
            throw new ValidationDomainException(fieldName, $"'{fieldName}' must be zero or greater.");
        }

        return new Quantity(value);
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}
