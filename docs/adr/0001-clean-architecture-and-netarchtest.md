# ADR-0001: Clean Architecture and NetArchTest Boundary Enforcement

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Alef Salu

## Context and Problem Statement

Inventory management rules — stock non-negativity, reservation state transitions, low-stock threshold detection, and SKU normalization — are core business invariants that must remain correct independent of HTTP transport, ORM mapping, caching, or message broker details. In typical ASP.NET Core services, Entity Framework attributes, ASP.NET Core types, and Redis clients leak directly into domain models over time, making unit testing slow and refactoring brittle.

How should we structure the `.NET 9` solution and guarantee that architectural boundaries do not erode as the codebase evolves?

## Considered Options

1. **4-project Clean / Hexagonal Architecture + NetArchTest automated rules** (`Inventory.Domain`, `Inventory.Application`, `Inventory.Infrastructure`, `Inventory.Api`).
2. **N-Tier Layered Architecture** (Controllers → Services → Repositories sharing EF Core entity classes).
3. **Vertical Slice Architecture** in a single project without hard assembly boundaries.

## Decision Outcome

Chosen option: **4-project Clean / Hexagonal Architecture + NetArchTest automated rules**.

- `Inventory.Domain` contains pure aggregates (`InventoryItem`), entities (`Reservation`, `StockMovement`), value objects (`Sku`, `Quantity`, `ReservationTtl`), enums, domain events, and typed `DomainException` subclasses with **zero** NuGet dependencies.
- `Inventory.Application` depends only on `Inventory.Domain` and defines explicit output ports (`IInventoryWriteRepository`, `IInventoryReadRepository`, `IUnitOfWork`, `IInventoryCache`, `IIdempotencyStore`, `IRateLimiter`, `IClock`, `ICorrelationContext`), DTOs, and CQRS handlers.
- `Inventory.Infrastructure` implements all output ports (EF Core 9, Dapper, StackExchange.Redis, RabbitMQ.Client, background workers).
- `Inventory.Api` handles HTTP transport, RS256 JWT auth, middlewares, health checks, Prometheus metrics, and OpenAPI.
- `tests/Inventory.ArchitectureTests/ArchitectureTests.cs` uses `NetArchTest.Rules` to fail the build immediately if `Inventory.Domain` or `Inventory.Application` ever references forbidden namespaces or outer assemblies.

### Consequences

- **Positive:**
  - Domain and Application unit tests run in milliseconds with zero infrastructure mocks for the domain model and straightforward `NSubstitute` mocks for application ports.
  - Architectural drift is caught automatically in `make test-unit` and GitHub Actions CI.
  - Clear separation makes the codebase easy to navigate and reason about.
- **Negative:**
  - Requires explicit mapping between domain entities and application DTOs, adding modest boilerplate compared to returning EF Core entities directly.
- **Neutral:**
  - Infrastructure persistence configurations (`IEntityTypeConfiguration<T>`) live outside the domain using fluent mapping rather than data annotations.
