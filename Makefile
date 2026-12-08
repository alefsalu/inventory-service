SHELL := /bin/bash

DOTNET_IMAGE := mcr.microsoft.com/dotnet/sdk:9.0
NUGET_VOLUME := inventory-nuget-cache
ROLE ?= ADMIN

DOTNET_RUN = docker run --rm \
	-e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
	-e NUGET_PACKAGES=/root/.nuget/packages \
	-v "$(CURDIR)":/src \
	-v $(NUGET_VOLUME):/root/.nuget/packages \
	-w /src \
	$(DOTNET_IMAGE)

.PHONY: up down build keys token lint format test-unit test-integration test-e2e test ci

up: keys
	docker compose up -d --build --wait

down:
	docker compose down -v

build:
	$(DOTNET_RUN) dotnet build InventoryService.sln -c Release

keys:
	@mkdir -p keys
	@if [ ! -f keys/private.pem ] || [ ! -f keys/public.pem ]; then \
		docker run --rm -u $$(id -u):$$(id -g) -v "$(CURDIR)/keys":/keys alpine/openssl genrsa -out /keys/private.pem 2048 && \
		docker run --rm -u $$(id -u):$$(id -g) -v "$(CURDIR)/keys":/keys alpine/openssl rsa -in /keys/private.pem -pubout -out /keys/public.pem && \
		chmod 600 keys/private.pem && \
		chmod 644 keys/public.pem; \
	fi

token: keys
	@python3 scripts/generate-token.py --role $(ROLE)

format:
	$(DOTNET_RUN) dotnet format InventoryService.sln

lint:
	$(DOTNET_RUN) dotnet format InventoryService.sln --verify-no-changes
	@if [ -d tests-e2e ]; then \
		docker run --rm -v "$(CURDIR)/tests-e2e":/app -w /app ghcr.io/astral-sh/ruff:latest check . && \
		docker run --rm -v "$(CURDIR)/tests-e2e":/app -w /app ghcr.io/astral-sh/ruff:latest format --check .; \
	fi

test-unit:
	$(DOTNET_RUN) bash -c '\
		dotnet test tests/Inventory.UnitTests/Inventory.UnitTests.csproj -c Release --collect:"XPlat Code Coverage" --results-directory /src/TestResults && \
		dotnet test tests/Inventory.ArchitectureTests/Inventory.ArchitectureTests.csproj -c Release'

test-integration:
	docker run --rm \
		-e DOTNET_CLI_TELEMETRY_OPTOUT=1 \
		-e NUGET_PACKAGES=/root/.nuget/packages \
		-e TESTCONTAINERS_HOST_OVERRIDE=host.docker.internal \
		--add-host=host.docker.internal:host-gateway \
		-v /var/run/docker.sock:/var/run/docker.sock \
		-v "$(CURDIR)":/src \
		-v $(NUGET_VOLUME):/root/.nuget/packages \
		-w /src \
		$(DOTNET_IMAGE) \
		dotnet test tests/Inventory.IntegrationTests/Inventory.IntegrationTests.csproj -c Release

test-e2e:
	docker build -t inventory-e2e ./tests-e2e
	docker run --rm --network=host \
		-v "$(CURDIR)/keys":/app/keys:ro \
		-v "$(CURDIR)/openapi":/app/openapi:ro \
		-e BASE_URL=http://localhost:8083 \
		inventory-e2e

test: test-unit test-integration

ci: lint test-unit test-integration
