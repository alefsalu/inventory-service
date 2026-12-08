namespace Inventory.Domain.Common;

public interface IDomainEvent
{
    Guid EventId { get; }

    string EventType { get; }

    DateTimeOffset OccurredAt { get; }

    string AggregateType { get; }

    Guid AggregateId { get; }
}
