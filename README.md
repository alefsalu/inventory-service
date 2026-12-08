# Inventory Service

[![CI](https://github.com/alef-salu/inventory-service/actions/workflows/ci.yml/badge.svg)](https://github.com/alef-salu/inventory-service/actions/workflows/ci.yml)
[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4.svg)](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)
[![Python 3.12](https://img.shields.io/badge/Python-3.12-3776AB.svg)](https://www.python.org/)
[![Coverage](https://img.shields.io/badge/coverage-80%25%2B-brightgreen.svg)](.github/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

Production-grade **Inventory & Concurrent Reservations** microservice built with **.NET 9 (C# 13)** using **Clean / Hexagonal Architecture** and **Pragmatic CQRS**, paired with a standalone black-box **Python (`pytest` + `httpx` + `asyncio`)** E2E, concurrency, contract, and latency test suite.

Designed to prevent overselling under high concurrency via optimistic locking (`version` concurrency tokens + bounded jitter retries), guarantee reliable event delivery through a **Transactional Outbox** (`FOR UPDATE SKIP LOCKED`) to RabbitMQ, and automatically reclaim abandoned reservations via a background expiration worker.

---

## Architecture Overview

```mermaid
graph TD
    subgraph Primary Adapters ["Primary Adapters (Inventory.Api)"]
        REST["REST Controllers (/api/v1)"]
        MW["Middleware Pipeline (Correlation, Security, Rate Limit, Idempotency, RFC 7807)"]
        OBS["Health & Metrics (/health/live, /health/ready, /metrics)"]
    end

    subgraph Application Core ["Application Core (Inventory.Application)"]
        CMD["Command Handlers (Write Path)"]
        QRY["Query Handlers (Read Path)"]
        RETRY["ConcurrencyRetryPolicy"]
        PORTS["Output Ports (Abstractions)"]
    end

    subgraph Domain Model ["Domain Model (Inventory.Domain)"]
        AGG["InventoryItem Aggregate Root"]
        RES["Reservation Entity (State Machine)"]
        LEDGER["StockMovement Ledger"]
        VO["Value Objects (Sku, Quantity, ReservationTtl)"]
        EVT["Domain Events (v1)"]
    end

    subgraph Secondary Adapters ["Secondary Adapters (Inventory.Infrastructure)"]
        EF["EF Core 9 Write Adapter + Outbox (PostgreSQL 16)"]
        DAPPER["Dapper Read Adapter (PostgreSQL 16)"]
        REDIS["Redis 7 (Idempotency, Rate Limit, Read Cache)"]
        WORKERS["Background Workers (OutboxRelay, ReservationExpiration)"]
        RMQ["RabbitMQ 3.13 (inventory.events topic exchange)"]
    end

    REST --> MW
    MW --> CMD
    MW --> QRY
    CMD --> RETRY
    RETRY --> AGG
    AGG --> RES
    AGG --> LEDGER
    AGG --> VO
    AGG --> EVT
    CMD --> PORTS
    QRY --> PORTS
    PORTS --> EF
    PORTS --> DAPPER
    PORTS --> REDIS
    EF --> WORKERS
    WORKERS --> RMQ
```

See [docs/architecture.md](docs/architecture.md) for full C4 Context, C4 Container, and concurrency/outbox sequence diagrams.

---

## Key Engineering Highlights

1. **Clean Architecture & Automated Boundary Enforcement (`NetArchTest`)**: `Inventory.Domain` has zero NuGet or framework dependencies. `Inventory.Application` depends exclusively on `Inventory.Domain`. Architectural rules are enforced on every build by `Inventory.ArchitectureTests`.
2. **Pragmatic CQRS (EF Core 9 Writes + Dapper Reads)**: Commands run through EF Core 9 for ACID aggregate persistence, optimistic concurrency tokens, and atomic outbox insertion; queries bypass ORM change tracking using parameterized Dapper SQL backed by a 30s Redis read-through cache.
3. **Optimistic Concurrency & Zero Overselling**: Every `InventoryItem` carries an explicit `version` concurrency token. Contention triggers a bounded retry with random jitter (`ConcurrencyRetryPolicy`) and cleanly surfaces `409 CONCURRENT_MODIFICATION` when exhausted — guaranteeing `available >= 0` and `reserved <= total` with zero 5xx errors under parallel bursts.
4. **Transactional Outbox & `SKIP LOCKED` Expiration Worker**: Domain events are written to `outbox_messages` in the same PostgreSQL transaction as stock mutations. `OutboxRelayWorker` publishes envelopes to the `inventory.events` RabbitMQ topic exchange with publisher confirms, while `ReservationExpirationWorker` reclaims expired reservations using `FOR UPDATE SKIP LOCKED` to support multi-replica deployments safely.
5. **RS256 JWT, Distributed Idempotency & Rate Limiting**: Acts as an RS256 Resource Server (`iss="wallet-api"`, `aud="portfolio"`, `USER`/`ADMIN` RBAC + IDOR protection), enforces `Idempotency-Key` (SHA-256 payload hashing, 24h Redis TTL, `Idempotent-Replayed: true`, `422 IDEMPOTENCY_KEY_REUSED`), applies per-user Redis rate limiting (`429 RATE_LIMITED` + `Retry-After`), and returns RFC 7807 `application/problem+json` errors with OWASP headers.
6. **Python Black-Box E2E, Concurrency & Contract Suite**: Independent `tests-e2e/` suite (`pytest`, `httpx`, `asyncio`, `jsonschema`) validates the live containerized stack end-to-end — including simultaneous burst overselling invariants, real 5s TTL expiration recovery, OpenAPI contract validation, and p95 latency checks.

---

## API Endpoints

Base path: `/api/v1`. All responses include `X-Correlation-Id` and OWASP security headers. Errors follow RFC 7807 (`application/problem+json`).

| Method | Path | Auth Role | Idempotency-Key | Success | Description |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/items` | `ADMIN` | Optional | `201 Created` | Create a new inventory SKU with initial stock and reorder threshold |
| `GET` | `/api/v1/items` | `USER`, `ADMIN` | — | `200 OK` | List items with pagination (`page`, `size`, optional `sku` prefix filter) |
| `GET` | `/api/v1/items/{sku}` | `USER`, `ADMIN` | — | `200 OK` | Fetch item stock summary by SKU (Redis read-through cached) |
| `POST` | `/api/v1/items/{sku}/restock` | `ADMIN` | Required | `200 OK` | Add positive stock quantity and record a `RESTOCK` movement |
| `POST` | `/api/v1/items/{sku}/adjust` | `ADMIN` | Required | `200 OK` | Apply a non-zero stock delta (cannot drive available stock below 0) |
| `GET` | `/api/v1/items/{sku}/movements` | `USER`, `ADMIN` | — | `200 OK` | Paginated immutable stock movement ledger for an item |
| `POST` | `/api/v1/reservations` | `USER`, `ADMIN` | Required | `201 Created` | Reserve stock for an order with configurable TTL (`5..86400`s, default `900`s) |
| `GET` | `/api/v1/reservations/{id}` | `USER`, `ADMIN` | — | `200 OK` | Fetch reservation details (owner-only for `USER`, unrestricted for `ADMIN`) |
| `POST` | `/api/v1/reservations/{id}/confirm` | `USER`, `ADMIN` | Required | `200 OK` | Permanently deduct reserved stock and mark reservation `CONFIRMED` |
| `POST` | `/api/v1/reservations/{id}/release` | `USER`, `ADMIN` | Required | `200 OK` | Cancel an active reservation and restore available stock |
| `GET` | `/health/live` | Public | — | `200 OK` | Process liveness probe |
| `GET` | `/health/ready` | Public | — | `200 OK` | Dependency readiness probe (PostgreSQL, Redis, RabbitMQ) |
| `GET` | `/metrics` | Public | — | `200 OK` | Prometheus metrics endpoint |

Interactive Swagger UI (in Development): `http://localhost:8083/swagger`  
Committed OpenAPI contract: [`openapi/openapi.yaml`](openapi/openapi.yaml)

---

## Quick Start

### Prerequisites
- Docker 24+ and Docker Compose v2+
- GNU Make
- Python 3 (only for `make token` helper; all `.NET` and `E2E` runs are containerized)

*(No local `.NET` SDK installation is required.)*

### 1. Generate Local RS256 Keypair
```bash
make keys
```
Generates `keys/private.pem` and `keys/public.pem` (gitignored, RSA 2048).

### 2. Start the Full Stack
```bash
make up
```
Services exposed on dedicated portfolio ports:
- **Inventory API**: `http://localhost:8083`
- **PostgreSQL 16**: `localhost:5433`
- **Redis 7**: `localhost:6381`
- **RabbitMQ 3.13**: `localhost:5675` (Management UI: `http://localhost:15675`)

### 3. Mint a Local Dev JWT & Call the API
```bash
# Mint an ADMIN token (or pass ROLE=USER)
TOKEN=$(make token ROLE=ADMIN)

# Verify readiness
curl -s http://localhost:8083/health/ready

# Create an item
curl -s -X POST http://localhost:8083/api/v1/items \
  -H "Authorization: Bearer $TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"sku":"KB-MECH-001","name":"Mechanical Keyboard","initialQuantity":50,"reorderThreshold":10}'
```

### 4. Stop & Clean Up
```bash
make down
```

---

## Testing & Quality Gates

```bash
# Run .NET unit tests (Coverlet coverage) + NetArchTest architecture boundary rules
make test-unit

# Run .NET integration tests with real PostgreSQL, Redis, and RabbitMQ via Testcontainers
make test-integration

# Run Python black-box E2E, concurrency, contract, and latency suite against the live stack
make up
make test-e2e
make down

# Verify .NET formatting (dotnet format) and Python lint/format (ruff)
make lint

# Run local CI gate (lint + unit + integration)
make ci
```

---

## Project Structure

```text
inventory-service/
├── .github/
│   ├── workflows/ci.yml              # guard -> lint -> test-dotnet + test-e2e-python -> security -> build-image
│   └── dependabot.yml                # Weekly updates (NuGet, pip, Docker, GitHub Actions)
├── docs/
│   ├── architecture.md               # C4 Context, C4 Container, CQRS & Outbox diagrams
│   └── adr/                          # Architecture Decision Records (MADR)
├── openapi/
│   └── openapi.yaml                  # Committed OpenAPI 3.0 contract (drift-tested)
├── scripts/
│   └── generate-token.py             # Local RS256 JWT generator for development
├── src/
│   ├── Inventory.Domain/             # Pure DDD aggregates, entities, value objects, domain events
│   ├── Inventory.Application/        # CQRS command/query handlers, ports, ConcurrencyRetryPolicy
│   ├── Inventory.Infrastructure/     # EF Core 9 writes, Dapper reads, Redis, RabbitMQ & background workers
│   └── Inventory.Api/                # ASP.NET Core controllers, RS256 auth, middlewares, health & metrics
├── tests/
│   ├── Inventory.UnitTests/          # xUnit + FluentAssertions + NSubstitute + Coverlet (>= 80% gate)
│   ├── Inventory.ArchitectureTests/  # NetArchTest layer boundary enforcement
│   └── Inventory.IntegrationTests/   # WebApplicationFactory + Testcontainers + OpenAPI drift check
├── tests-e2e/                        # Standalone Python pytest + httpx + asyncio black-box suite
├── Dockerfile                        # Multi-stage .NET 9 Alpine build (non-root user + HEALTHCHECK)
├── docker-compose.yml                # Local full stack (API, PostgreSQL 16, Redis 7, RabbitMQ 3.13)
└── Makefile                          # Containerized build, test, lint, and dev workflow
```

---

## Architecture Decision Records (ADRs)

| ADR | Title |
| :--- | :--- |
| [ADR-0001](docs/adr/0001-clean-architecture-and-netarchtest.md) | Clean Architecture and NetArchTest Boundary Enforcement |
| [ADR-0002](docs/adr/0002-cqrs-efcore-write-dapper-read.md) | Pragmatic CQRS with EF Core 9 for Writes and Dapper for Reads |
| [ADR-0003](docs/adr/0003-optimistic-concurrency-and-overselling-prevention.md) | Optimistic Concurrency Control and Zero Overselling |
| [ADR-0004](docs/adr/0004-transactional-outbox-and-reservation-expiration-workers.md) | Transactional Outbox and `FOR UPDATE SKIP LOCKED` Expiration Workers |
| [ADR-0005](docs/adr/0005-python-blackbox-e2e-and-concurrency-test-suite.md) | Python Black-Box E2E, Concurrency, and Contract Test Suite |

---

## Contributing & Security

- See [CONTRIBUTING.md](CONTRIBUTING.md) for commit conventions, testing rules, and the PR checklist.
- See [SECURITY.md](SECURITY.md) for vulnerability reporting and security design details.

## License

This project is licensed under the MIT License — see the [LICENSE](LICENSE) file for details.  
Copyright (c) 2026 Alef Salu.
