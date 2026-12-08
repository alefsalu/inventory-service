using Inventory.Application.Abstractions;

namespace Inventory.Infrastructure.Context;

public sealed class CorrelationContext : ICorrelationContext
{
    public string CorrelationId { get; set; } = Guid.NewGuid().ToString();
}
