# ADR-0005: Python Black-Box E2E, Concurrency, and Contract Test Suite

- **Status:** Accepted
- **Date:** 2026-12-08
- **Deciders:** Alef Salu

## Context and Problem Statement

In-process integration tests (`WebApplicationFactory<Program>` + Testcontainers) provide fast, thorough feedback on `.NET` application wiring, but they execute inside the same runtime and language as the service under test. They do not validate the production `Dockerfile`, container networking, Docker Compose startup ordering, real HTTP serialization/headers over TCP, or cross-language API ergonomics.

How should we verify the shipped container image as a true black box before publishing?

## Considered Options

1. **Standalone Python 3.12 Black-Box Test Suite (`tests-e2e/`)** using `pytest`, `httpx`, `pytest-asyncio`, `pyjwt`, `pyyaml`, and `jsonschema` against the live Docker Compose stack.
2. **Additional `.NET` xUnit tests** targeting `localhost:8083`.
3. **Postman / Newman** JSON collections.

## Decision Outcome

Chosen option: **Standalone Python 3.12 Black-Box Test Suite (`tests-e2e/`)**.

The suite is completely decoupled from `.NET` internals, containerized via `tests-e2e/Dockerfile`, linted with `ruff`, and executed both locally (`make test-e2e`) and in GitHub Actions (`test-e2e-python` job). It covers 8 focused test modules:
- `test_health_and_observability.py` — `/health/live`, `/health/ready`, `/metrics`, correlation IDs, OWASP headers.
- `test_security_and_rbac.py` — RS256 signature/issuer/audience validation, `USER` vs `ADMIN` RBAC, IDOR 403 checks, RFC 7807 error structure.
- `test_inventory_lifecycle.py` — full SKU creation, restock, adjust, reserve, confirm, release, pagination, and ledger verification.
- `test_idempotency.py` — replay (`Idempotent-Replayed: true`), cross-user isolation, and payload mismatch (`422 IDEMPOTENCY_KEY_REUSED`).
- `test_concurrency_no_overselling.py` — high-concurrency `asyncio.gather` reservation bursts asserting zero overselling and zero 5xx responses.
- `test_reservation_expiration.py` — real 5-second TTL reservation expiration and automatic stock restoration.
- `test_openapi_contract.py` — validates live HTTP responses against committed `openapi/openapi.yaml` schemas using `jsonschema`.
- `test_latency_smoke.py` — verifies p95 latency stays within healthy smoke bounds.

### Consequences

- **Positive:**
  - Tests the exact production Docker image and Docker Compose topology over real HTTP, catching containerization, environment variable, and contract regressions that in-process tests can miss.
  - Demonstrates polyglot engineering fluency (`.NET 9` service + idiomatic async `Python` QA/automation suite).
  - Concise, readable test code with `httpx.AsyncClient` and `pytest-asyncio`.
- **Negative:**
  - Requires maintaining a second small dependency manifest (`tests-e2e/pyproject.toml`), kept up to date automatically via Dependabot.
