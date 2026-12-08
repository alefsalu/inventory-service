# Architecture Documentation

This document describes the system context, container architecture, read/write data flows, concurrency and outbox mechanics, and security/observability design of `inventory-service`.

---

## 1. C4 System Context

`inventory-service` is an inventory and reservation bounded context within the portfolio microservices ecosystem. It trusts asymmetric RS256 JWTs issued by `wallet-api`, serves stock and reservation operations to clients and upstream services (such as `orders-service`), and publishes domain events asynchronously via RabbitMQ.

```mermaid
flowchart LR
    ADMIN["Admin / Operations User"]
    CLIENT["Customer / Orders Service"]
    WALLET["wallet-api\n(RS256 JWT Issuer)"]
    INV["inventory-service\n(.NET 9 Microservice)"]
    CONSUMERS["Downstream Event Consumers\n(Orders / Notifications / Analytics)"]

    ADMIN -->|"Manage SKUs, Restock, Adjust\n(HTTPS + RS256 ADMIN JWT)"| INV
    CLIENT -->|"Query Stock, Reserve, Confirm, Release\n(HTTPS + RS256 USER JWT)"| INV
    WALLET -.->|"Public Key / JWKS Trust\n(iss=wallet-api, aud=portfolio)"| INV
    INV -->|"Domain Events\n(inventory.events topic exchange)"| CONSUMERS
```

---

## 2. C4 Container Diagram

All runtime components are isolated inside containers orchestrated via Docker Compose locally and verified with Testcontainers and black-box E2E tests in CI.

```mermaid
flowchart TB
    subgraph External ["Clients & Upstream"]
        HTTP["HTTP Clients / API Gateway"]
        SUB["RabbitMQ Subscribers"]
    end

    subgraph System ["inventory-service Boundary"]
        API["Inventory.Api\nASP.NET Core 9\nREST API, RS256 Auth, Middlewares,\nOutboxRelayWorker, ReservationExpirationWorker"]
        PG[("PostgreSQL 16\ninventory_items, reservations,\nstock_movements, outbox_messages")]
        REDIS[("Redis 7\nIdempotency Keys (24h),\nRate Limit Counters (1m),\nSKU Read Cache (30s)")]
        RMQ[["RabbitMQ 3.13\nTopic Exchange:\ninventory.events"]]
    end

    HTTP -->|"JSON/HTTP :8083"| API
    API -->|"EF Core 9 Writes (ACID)\nDapper Parameterized Reads"| PG
    API -->|"StackExchange.Redis"| REDIS
    API -->|"OutboxRelayWorker\n(Publisher Confirms)"| RMQ
    RMQ -->|"Routing Keys:\ninventory.*.v1"| SUB
```

---

## 3. Pragmatic CQRS: Write Path vs. Read Path

`inventory-service` separates write and read paths at the application and persistence levels while sharing a single PostgreSQL database (no unnecessary eventual consistency between writes and reads):

- **Write Path (Commands):**
  1. HTTP request passes through `CorrelationIdMiddleware`, `SecurityHeadersMiddleware`, RS256 JWT Authentication/Authorization, `RateLimitingMiddleware`, and `IdempotencyMiddleware`.
  2. Command handler invokes `ConcurrencyRetryPolicy` (up to 2 retries with random jitter on `ConcurrentModificationException`).
  3. `EfInventoryWriteRepository` loads the `InventoryItem` aggregate via EF Core 9.
  4. Domain methods (`Restock`, `Adjust`, `Reserve`, `ConfirmReservation`, `ReleaseReservation`) enforce all invariants, append an immutable `StockMovement`, and raise domain events.
  5. `EfUnitOfWork` persists the aggregate, movement, reservation, and `OutboxMessage` rows inside a single PostgreSQL transaction, validating the `version` concurrency token.
  6. Upon commit, the handler invalidates the item's Redis cache entry (`IInventoryCache.InvalidateAsync(sku)`).

- **Read Path (Queries):**
  1. `GetItemBySkuHandler` first checks `RedisInventoryCache` (30s TTL).
  2. On cache miss (or for paginated queries `ListItemsHandler`, `ListMovementsHandler`, and `GetReservationByIdHandler`), `DapperInventoryReadRepository` executes lightweight parameterized SQL directly into immutable DTOs with zero EF Core change-tracking overhead.

---

## 4. Concurrency, Optimistic Locking & Outbox Sequence

The diagram below illustrates how concurrent reservation requests contend safely without overselling and how domain events are delivered reliably via the Transactional Outbox.

```mermaid
sequenceDiagram
    autonumber
    participant C1 as Client A (POST /reservations)
    participant C2 as Client B (POST /reservations)
    participant API as Inventory.Api + Idempotency
    participant PG as PostgreSQL 16
    participant RELAY as OutboxRelayWorker
    participant RMQ as RabbitMQ (inventory.events)

    par Concurrent Reservation Requests
        C1->>API: Reserve 1 unit (Idempotency-Key: K1)
        C2->>API: Reserve 1 unit (Idempotency-Key: K2)
    end

    API->>PG: BEGIN TX (Client A): Load item (available=1, version=5)
    API->>PG: BEGIN TX (Client B): Load item (available=1, version=5)

    API->>PG: Client A: UPDATE inventory_items SET reserved=1, version=6 WHERE id=? AND version=5
    API->>PG: Client A: INSERT reservation + stock_movement + outbox_message; COMMIT
    PG-->>API: Client A committed (1 row affected)
    API-->>C1: 201 Created (Reservation ACTIVE)

    API->>PG: Client B: UPDATE inventory_items SET reserved=1, version=6 WHERE id=? AND version=5
    PG-->>API: 0 rows affected (DbUpdateConcurrencyException)
    Note over API: ConcurrencyRetryPolicy retries Client B with jitter
    API->>PG: Client B retry: Load item (available=0, version=6)
    Note over API: Domain throws InsufficientStockException (422)
    API-->>C2: 422 Unprocessable Entity (INSUFFICIENT_STOCK)

    loop Every 1s (batch 100)
        RELAY->>PG: SELECT ... FROM outbox_messages WHERE published_at IS NULL FOR UPDATE SKIP LOCKED
        RELAY->>RMQ: Publish JSON envelope (routingKey = eventType, persistent, confirm)
        RMQ-->>RELAY: BasicAck
        RELAY->>PG: UPDATE outbox_messages SET published_at = NOW()
    end
```

---

## 5. Background Workers

| Worker | Interval | Concurrency Safety | Responsibility |
| :--- | :--- | :--- | :--- |
| `OutboxRelayWorker` | 1s (`OUTBOX_RELAY_INTERVAL_SECONDS`) | `FOR UPDATE SKIP LOCKED` (batch 100) | Publishes unpublished `outbox_messages` to RabbitMQ `inventory.events` with publisher confirms and marks `published_at`. |
| `ReservationExpirationWorker` | 2s (`RESERVATION_EXPIRATION_INTERVAL_SECONDS`) | `FOR UPDATE SKIP LOCKED` (batch 50) | Finds `ACTIVE` reservations where `expires_at <= NOW()`, restores stock on `InventoryItem`, writes `StockMovement(EXPIRE)` + `OutboxMessage`, and invalidates Redis cache. |

---

## 6. Security & Observability Summary

### Security Controls
- **Authentication:** RS256 JWT Bearer validation (`JWT_PUBLIC_KEY_PATH`, `iss="wallet-api"`, `aud="portfolio"`, `ClockSkew=30s`).
- **Authorization:** Role-based policies (`ADMIN` for catalog/stock mutations, `USER` or `ADMIN` for reads and reservations) plus strict ownership checks on reservation endpoints to prevent IDOR.
- **Idempotency:** Scoped by `userId + method + path + Idempotency-Key` in Redis (24h TTL) with SHA-256 request body fingerprinting.
- **Rate Limiting:** Atomic Redis `INCR` + `EXPIRE` per authenticated user per minute (`RATE_LIMIT_PER_MINUTE`, default `100`), returning `429 RATE_LIMITED` with `Retry-After`.
- **Error Contract:** All 4xx/5xx responses return RFC 7807 `application/problem+json` with `{type, title, status, detail, instance, code, errors?}`.
- **OWASP Headers:** `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Content-Security-Policy: default-src 'none'`.

### Observability
- **Correlation:** `X-Correlation-Id` (UUID) is accepted from callers or generated per request, echoed in response headers, attached to all Serilog JSON log entries, and embedded in every Outbox event envelope.
- **Structured Logging:** Single-line JSON logs to `stdout` containing `timestamp`, `level`, `message`, `correlationId`, and `service` (`inventory-service`).
- **Health Probes:** `GET /health/live` (process liveness) and `GET /health/ready` (active connectivity checks against PostgreSQL, Redis, and RabbitMQ).
- **Metrics:** Prometheus exposition format at `GET /metrics` (`prometheus-net`).
