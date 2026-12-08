using Inventory.Infrastructure.Persistence;

namespace Inventory.Infrastructure.Messaging;

public interface IRabbitMqEventPublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken ct = default);
}
