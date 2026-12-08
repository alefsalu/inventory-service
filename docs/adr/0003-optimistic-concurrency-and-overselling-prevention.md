# ADR-0003: Optimistic Concurrency Control and Zero Overselling

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Alef Salu

## Context and Problem Statement

Under flash-sale or checkout burst traffic, dozens of concurrent requests may attempt to reserve the last remaining units of a SKU simultaneously. Without proper concurrency control, classic read-modify-write race conditions can drive `available < 0` or `reserved > total`, causing overselling and broken customer orders.

How should `inventory-service` guarantee zero overselling while maintaining high throughput and predictable error semantics?

## Considered Options

1. **Optimistic Concurrency Control (`version` concurrency token) + Bounded Jitter Retry (`ConcurrencyRetryPolicy`).**
2. **Pessimistic Row Locking (`SELECT ... FOR UPDATE`)** held for the entire command lifecycle.
3. **Distributed Lock in Redis (Redlock)** guarding SKU mutations.

## Decision Outcome

Chosen option: **Optimistic Concurrency Control (`version` concurrency token) + Bounded Jitter Retry (`ConcurrencyRetryPolicy`)**.

- `InventoryItem` maintains an explicit `Version` integer configured with `.IsConcurrencyToken()` in `InventoryItemConfiguration`.
- Every stock mutation (`Restock`, `Adjust`, `Reserve`, `ConfirmReservation`, `ReleaseReservation`, `ExpireReservation`) increments `Version` inside the aggregate and executes an `UPDATE ... WHERE id = @id AND version = @expectedVersion` in PostgreSQL.
- If a concurrent writer commits first, EF Core throws `DbUpdateConcurrencyException`, which `EfUnitOfWork` translates into `ConcurrentModificationException`.
- `ConcurrencyRetryPolicy` transparently retries up to 2 times with small randomized jitter on fresh aggregate state.
- If contention persists after retries, the API returns HTTP `409 Conflict` with error code `CONCURRENT_MODIFICATION` (RFC 7807); if the retry observes that stock is exhausted, the domain throws `InsufficientStockException` (`422 INSUFFICIENT_STOCK`).
- Expired reservation races are guarded synchronously in the domain (`ConfirmReservation` and `ReleaseReservation` reject reservations where `ExpiresAt <= now` with `422 INVALID_RESERVATION_STATE`, even before the background expiration worker runs).

### Consequences

- **Positive:**
  - Zero overselling mathematically guaranteed by PostgreSQL's atomic row-level update predicate (`available >= 0` and `reserved <= total` always hold).
  - Avoids long-held database locks and deadlocks under mixed read/write traffic, and avoids relying on Redis availability for financial/inventory correctness.
  - Verified deterministically under parallel bursts by both `ReservationsIntegrationTests` (.NET) and `tests-e2e/test_concurrency_no_overselling.py` (Python `asyncio.gather`).
- **Negative:**
  - Under extreme hot-SKU contention, some callers may receive `409 CONCURRENT_MODIFICATION` after retry exhaustion and must retry with their `Idempotency-Key`.
