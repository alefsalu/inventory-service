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
		rm -rf /src/TestResults && \
		dotnet test tests/Inventory.UnitTests/Inventory.UnitTests.csproj -c Release --collect:"XPlat Code Coverage" --results-directory /src/TestResults && \
		dotnet test tests/Inventory.ArchitectureTests/Inventory.ArchitectureTests.csproj -c Release'
	@python3 -c 'import glob, sys, xml.etree.ElementTree as ET; \
		files = glob.glob("TestResults/**/coverage.cobertura.xml", recursive=True); \
		assert files, "No coverage.cobertura.xml found"; \
		pkgs = {p.attrib["name"]: p for f in files for p in ET.parse(f).getroot().findall(".//package")}; \
		targets = ["Inventory.Domain", "Inventory.Application"]; \
		lines_valid = sum(int(p.attrib.get("lines-valid", 0)) or sum(1 for _ in p.findall(".//line")) for k, p in pkgs.items() if k in targets); \
		lines_covered = sum(int(p.attrib.get("lines-covered", 0)) or sum(1 for l in p.findall(".//line") if int(l.attrib.get("hits", 0)) > 0) for k, p in pkgs.items() if k in targets); \
		pct = (lines_covered / lines_valid * 100.0) if lines_valid else 0.0; \
		print(f"Combined Domain+Application line coverage: {pct:.2f}% ({lines_covered}/{lines_valid})"); \
		sys.exit(0 if pct >= 80.0 else 1)'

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
