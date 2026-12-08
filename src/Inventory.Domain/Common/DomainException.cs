namespace Inventory.Domain.Common;

public sealed record ValidationFieldError(string Field, string Message);

public abstract class DomainException : Exception
{
    protected DomainException(
        int statusCode,
        string errorCode,
        string message,
        IReadOnlyList<ValidationFieldError>? errors = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        Errors = errors;
    }

    public int StatusCode { get; }

    public string ErrorCode { get; }

    public IReadOnlyList<ValidationFieldError>? Errors { get; }
}

public sealed class ValidationDomainException : DomainException
{
    public ValidationDomainException(string message, IReadOnlyList<ValidationFieldError>? errors = null)
        : base(400, "VALIDATION_ERROR", message, errors)
    {
    }

    public ValidationDomainException(string field, string fieldMessage)
        : base(400, "VALIDATION_ERROR", fieldMessage, [new ValidationFieldError(field, fieldMessage)])
    {
    }
}

public sealed class UnauthorizedDomainException : DomainException
{
    public UnauthorizedDomainException(string message = "Authentication is required.")
        : base(401, "UNAUTHORIZED", message)
    {
    }
}

public sealed class ForbiddenDomainException : DomainException
{
    public ForbiddenDomainException(string message = "You do not have permission to perform this action.")
        : base(403, "FORBIDDEN", message)
    {
    }
}

public sealed class ItemNotFoundException : DomainException
{
    public ItemNotFoundException(string sku)
        : base(404, "ITEM_NOT_FOUND", $"Inventory item with SKU '{sku}' was not found.")
    {
    }
}

public sealed class ReservationNotFoundException : DomainException
{
    public ReservationNotFoundException(Guid reservationId)
        : base(404, "RESERVATION_NOT_FOUND", $"Reservation '{reservationId}' was not found.")
    {
    }
}

public sealed class SkuAlreadyExistsException : DomainException
{
    public SkuAlreadyExistsException(string sku)
        : base(409, "SKU_ALREADY_EXISTS", $"Inventory item with SKU '{sku}' already exists.")
    {
    }
}

public sealed class ConcurrentModificationException : DomainException
{
    public ConcurrentModificationException(string message = "The resource was modified concurrently. Please retry.")
        : base(409, "CONCURRENT_MODIFICATION", message)
    {
    }
}

public sealed class InsufficientStockException : DomainException
{
    public InsufficientStockException(string sku, int requested, int available)
        : base(422, "INSUFFICIENT_STOCK", $"Insufficient available stock for SKU '{sku}'. Requested: {requested}, available: {available}.")
    {
    }
}

public sealed class InvalidReservationStateException : DomainException
{
    public InvalidReservationStateException(string message)
        : base(422, "INVALID_RESERVATION_STATE", message)
    {
    }
}

public sealed class IdempotencyKeyReusedException : DomainException
{
    public IdempotencyKeyReusedException(string message = "Idempotency-Key was already used with a different request payload.")
        : base(422, "IDEMPOTENCY_KEY_REUSED", message)
    {
    }
}
