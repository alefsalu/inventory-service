using System.Text.RegularExpressions;
using Inventory.Domain.Common;

namespace Inventory.Domain.ValueObjects;

public sealed partial record Sku
{
    private Sku(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Sku Create(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ValidationDomainException("sku", "SKU is required.");
        }

        var normalized = value.Trim().ToUpperInvariant();
        if (!SkuRegex().IsMatch(normalized))
        {
            throw new ValidationDomainException(
                "sku",
                "SKU must be 3 to 64 characters long, start with an alphanumeric character, and contain only A-Z, 0-9, '-' or '_'.");
        }

        return new Sku(normalized);
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9\-_]{2,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SkuRegex();
}
