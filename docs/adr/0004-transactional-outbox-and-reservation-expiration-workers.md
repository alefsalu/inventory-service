# ADR-0004: Transactional Outbox and `FOR UPDATE SKIP LOCKED` Expiration Workers

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Alef Salu

## Context and Problem Statement

`inventory-service` has two critical asynchronous responsibilities:
1. **Reliable Event Publishing:** Downstream services need domain events (`inventory.item.created.v1`, `inventory.stock.restocked.v1`, `inventory.stock.adjusted.v1`, `inventory.stock.low.v1`, `inventory.reservation.created.v1`, `inventory.reservation.confirmed.v1`, `inventory.reservation.released.v1`, `inventory.reservation.expired.v1`) published to RabbitMQ (`inventory.events`). Publishing directly inside an HTTP handler creates the classic dual-write problem: a crash after DB commit loses the event, or a DB rollback after RabbitMQ publish emits a phantom event.
2. **Automatic Reservation Expiration:** Unconfirmed reservations must automatically release held stock once their TTL elapses, even if the client never calls `/release`, and must work safely when multiple replicas of `inventory-service` run concurrently.

## Considered Options

1. **PostgreSQL Transactional Outbox (`OutboxRelayWorker`) + Polling `ReservationExpirationWorker`, both using `FOR UPDATE SKIP LOCKED`.**
2. **Direct RabbitMQ publish in handlers + RabbitMQ Dead-Letter Exchange (DLX) TTL timers.**
3. **Change Data Capture (Debezium + Kafka Connect)** streaming the PostgreSQL WAL.

## Decision Outcome

Chosen option: **PostgreSQL Transactional Outbox (`OutboxRelayWorker`) + Polling `ReservationExpirationWorker`, both using `FOR UPDATE SKIP LOCKED`**.

- **Transactional Outbox:** `EfUnitOfWork` collects domain events from tracked aggregates and inserts `OutboxMessage` records (`id`, `event_type`, `aggregate_type`, `aggregate_id`, `correlation_id`, `payload`, `occurred_at`, `published_at`, `attempts`) in the **exact same PostgreSQL transaction** as the stock mutation.
- **Outbox Relay:** `OutboxRelayWorker` polls every 1s (configurable via `OUTBOX_RELAY_INTERVAL_SECONDS`), claims up to 100 unpublished rows using `SELECT ... FOR UPDATE SKIP LOCKED`, publishes persistent JSON envelopes to RabbitMQ `inventory.events` with publisher confirms, and sets `published_at`. Delivery is at-least-once; consumers deduplicate by `eventId`.
- **Reservation Expiration:** `ReservationExpirationWorker` polls every 2s (configurable via `RESERVATION_EXPIRATION_INTERVAL_SECONDS`), claims up to 50 expired `ACTIVE` reservations (`expires_at <= NOW()`) with `FOR UPDATE SKIP LOCKED`, restores available stock on `InventoryItem`, appends a `StockMovement(EXPIRE)` and `OutboxMessage`, commits atomically, and invalidates the SKU's Redis cache.

### Consequences

- **Positive:**
  - Eliminates dual-write anomalies without requiring extra infrastructure like Debezium/Kafka.
  - `FOR UPDATE SKIP LOCKED` allows horizontal scaling across multiple API replicas without duplicate expiration work or lock contention between workers.
  - Both workers are verified end-to-end against real PostgreSQL and RabbitMQ in `OutboxAndExpirationIntegrationTests` and `tests-e2e/test_reservation_expiration.py`.
- **Negative:**
  - Adds a small sub-second to 2-second polling latency for event dispatch and background stock reclamation (acceptable for asynchronous consumers; synchronous API callers already enforce `ExpiresAt <= now` immediately).
