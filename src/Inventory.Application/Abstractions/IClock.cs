namespace Inventory.Application.Abstractions;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
