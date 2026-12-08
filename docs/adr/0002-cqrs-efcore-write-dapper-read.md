# ADR-0002: Pragmatic CQRS with EF Core 9 for Writes and Dapper for Reads

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Alef Salu

## Context and Problem Statement

An inventory microservice has asymmetric workload characteristics:
- **Write operations** (create item, restock, adjust, reserve, confirm, release) require strict ACID transactions, aggregate invariant enforcement, optimistic concurrency checks, immutable ledger appends, and transactional outbox persistence.
- **Read operations** (lookup by SKU, paginated item catalog, paginated movement ledger, reservation lookup) are read-heavy, latency-sensitive, and benefit from flat SQL projections and caching without ORM change-tracking overhead.

Should we use EF Core for everything, Dapper for everything, full event-sourced CQRS with separate read/write databases, or pragmatic CQRS over a shared PostgreSQL database?

## Considered Options

1. **Pragmatic CQRS over shared PostgreSQL: EF Core 9 for Writes + Dapper (+ Redis read-through cache) for Reads.**
2. **EF Core 9 for both Writes and Reads** (`AsNoTracking()` queries).
3. **Full CQRS with separate read database** synchronized asynchronously via RabbitMQ projections.

## Decision Outcome

Chosen option: **Pragmatic CQRS over shared PostgreSQL: EF Core 9 for Writes + Dapper (+ Redis read-through cache) for Reads**.

- `EfInventoryWriteRepository` and `EfUnitOfWork` use EF Core 9 to track `InventoryItem` aggregates, enforce `version` concurrency tokens, persist `Reservation` and `StockMovement` records, and atomically write `OutboxMessage` rows within a single database transaction.
- `DapperInventoryReadRepository` uses Npgsql's `DbDataSource` and parameterized SQL queries to hydrate `InventoryItemDto`, `StockMovementDto`, `ReservationDto`, and `PagedResult<T>` directly without change tracking.
- `GetItemBySkuHandler` wraps reads with `RedisInventoryCache` (30-second TTL) and write handlers invalidate the cache entry immediately after a committed mutation.

### Consequences

- **Positive:**
  - Strong read-after-write consistency without the operational complexity of managing a second read store or projection lag.
  - Optimal write safety (EF Core unit-of-work + concurrency tokens + outbox) paired with predictable, low-allocation read SQL (Dapper).
  - Clean port separation (`IInventoryWriteRepository` vs `IInventoryReadRepository`) keeps read optimizations from polluting aggregate design.
- **Negative:**
  - Developers must keep Dapper SQL column names aligned with EF Core entity configurations (mitigated by `Inventory.IntegrationTests` executing all write and read paths against real PostgreSQL via Testcontainers).
