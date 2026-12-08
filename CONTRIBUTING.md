# Contributing to Inventory Service

Thank you for your interest in contributing to `inventory-service`.

## Commit Conventions

This repository follows [Conventional Commits](https://www.conventionalcommits.org/):

- `feat:` New features or endpoints
- `fix:` Bug fixes
- `test:` Adding or updating unit, integration, architecture, or E2E tests
- `refactor:` Code restructuring without changing external behavior
- `docs:` Documentation and ADR updates
- `ci:` GitHub Actions or CI/CD pipeline changes
- `chore:` Tooling, dependencies, and repository maintenance

## Development Workflow

All `.NET 9` and `Python` toolchains run containerized via `Makefile` — only Docker, Docker Compose, and GNU Make are required locally.

```bash
# Generate local RS256 development keys (gitignored)
make keys

# Format .NET code
make format

# Verify formatting and lint rules (.NET + Python Ruff)
make lint

# Run .NET unit tests (with Coverlet coverage) and NetArchTest architecture rules
make test-unit

# Run .NET integration tests (PostgreSQL, Redis, RabbitMQ via Testcontainers)
make test-integration

# Run the live Docker Compose stack and Python black-box E2E suite
make up
make test-e2e
make down

# Run the local CI gate (lint + unit + integration)
make ci
```

## Engineering & Testing Rules

1. **Test-Driven Development (TDD):** Write failing tests first for any new domain invariant, handler rule, or bug fix before writing production code.
2. **Clean Architecture Boundaries:** `Inventory.Domain` must have zero external NuGet or inner-layer dependencies, and `Inventory.Application` must not reference `Inventory.Infrastructure` or `Inventory.Api`. These rules are enforced automatically by `Inventory.ArchitectureTests` (NetArchTest).
3. **Coverage Gate:** Line coverage across `Inventory.Domain` + `Inventory.Application` must remain at or above **80%**.
4. **OpenAPI Contract Sync:** Any HTTP contract change must update `openapi/openapi.yaml`. Both `OpenApiDriftTests` (.NET) and `test_openapi_contract.py` (Python) fail if the committed spec drifts from the live API.
5. **Secret Hygiene:** Never commit `.env`, `keys/`, `*.pem`, or `_PESSOAL/`.

## Pull Request Checklist

- [ ] Commits follow Conventional Commits.
- [ ] `make lint` passes with zero warnings or formatting diffs.
- [ ] `make test-unit` and `make test-integration` pass with ≥ 80% coverage on Domain + Application.
- [ ] `make test-e2e` passes against the Docker Compose stack.
- [ ] `openapi/openapi.yaml` and relevant documentation/ADRs are updated if contracts or architecture changed.
