using System.ComponentModel.DataAnnotations;
using Inventory.Domain.Common;

namespace Inventory.Api.Contracts;

public sealed record CreateItemRequest
{
    [Required]
    public string Sku { get; init; } = string.Empty;

    [Required]
    public string Name { get; init; } = string.Empty;

    public int InitialQuantity { get; init; }

    public int ReorderThreshold { get; init; }
}

public sealed record RestockItemRequest
{
    public int Quantity { get; init; }

    [Required]
    public string Reason { get; init; } = string.Empty;
}

public sealed record AdjustStockRequest
{
    public int Delta { get; init; }

    [Required]
    public string Reason { get; init; } = string.Empty;
}

public sealed record CreateReservationRequest
{
    [Required]
    public string Sku { get; init; } = string.Empty;

    public Guid OrderId { get; init; }

    public int Quantity { get; init; }

    public int? TtlSeconds { get; init; }
}

public sealed record ReleaseReservationRequest
{
    public string? Reason { get; init; }
}

public sealed record ApiProblemDetails(
    string Type,
    string Title,
    int Status,
    string Detail,
    string Instance,
    string Code,
    IReadOnlyList<ValidationFieldError>? Errors = null);
