using System.Text.Json;
using System.Text.Json.Serialization;
using Inventory.Application.Abstractions;
using Inventory.Domain.Common;
using Inventory.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence;

public sealed class EfUnitOfWork : IUnitOfWork
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly InventoryDbContext _dbContext;
    private readonly ICorrelationContext _correlationContext;

    public EfUnitOfWork(InventoryDbContext dbContext, ICorrelationContext correlationContext)
    {
        _dbContext = dbContext;
        _correlationContext = correlationContext;
    }

    public async Task SaveChangesAsync(CancellationToken ct = default)
    {
        var correlationId = string.IsNullOrWhiteSpace(_correlationContext.CorrelationId)
            ? Guid.NewGuid().ToString()
            : _correlationContext.CorrelationId;

        var entitiesWithEvents = _dbContext.ChangeTracker
            .Entries<Entity>()
            .Select(entry => entry.Entity)
            .Where(entity => entity.DomainEvents.Count > 0)
            .ToList();

        var outboxMessages = new List<OutboxMessage>();
        foreach (var entity in entitiesWithEvents)
        {
            foreach (var domainEvent in entity.DomainEvents)
            {
                var envelope = new OutboxEnvelope(
                    domainEvent.EventId,
                    domainEvent.EventType,
                    domainEvent.OccurredAt,
                    domainEvent.AggregateType,
                    domainEvent.AggregateId,
                    correlationId,
                    JsonSerializer.SerializeToElement(domainEvent, domainEvent.GetType(), JsonOptions));

                outboxMessages.Add(new OutboxMessage
                {
                    Id = domainEvent.EventId,
                    EventType = domainEvent.EventType,
                    AggregateType = domainEvent.AggregateType,
                    AggregateId = domainEvent.AggregateId,
                    CorrelationId = correlationId,
                    Payload = JsonSerializer.Serialize(envelope, JsonOptions),
                    OccurredAt = domainEvent.OccurredAt,
                    PublishedAt = null,
                    Attempts = 0,
                });
            }

            entity.ClearDomainEvents();
        }

        if (outboxMessages.Count > 0)
        {
            await _dbContext.OutboxMessages.AddRangeAsync(outboxMessages, ct);
        }

        try
        {
            await _dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConcurrentModificationException();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx
            && string.Equals(pgEx.SqlState, PostgresErrorCodes.UniqueViolation, StringComparison.Ordinal))
        {
            var addedSku = _dbContext.ChangeTracker
                .Entries<InventoryItem>()
                .FirstOrDefault(e => e.State == EntityState.Added)?
                .Entity.Sku.Value;

            if (addedSku is not null
                || (pgEx.ConstraintName is not null && pgEx.ConstraintName.Contains("sku", StringComparison.OrdinalIgnoreCase)))
            {
                throw new SkuAlreadyExistsException(addedSku ?? "unknown");
            }

            throw;
        }
    }

    public void ResetTracking()
    {
        _dbContext.ChangeTracker.Clear();
    }

    private sealed record OutboxEnvelope(
        Guid EventId,
        string EventType,
        DateTimeOffset OccurredAt,
        string AggregateType,
        Guid AggregateId,
        string CorrelationId,
        JsonElement Payload);
}
