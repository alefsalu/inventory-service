from __future__ import annotations

import uuid

import httpx


async def test_health_live_returns_200(client: httpx.AsyncClient) -> None:
    response = await client.get("/health/live")

    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "live"


async def test_health_ready_checks_all_dependencies(client: httpx.AsyncClient) -> None:
    response = await client.get("/health/ready")

    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "ready"
    checks = body["checks"]
    for dependency in ("postgres", "redis", "rabbitmq"):
        assert dependency in checks
        assert checks[dependency]["status"] == "healthy"


async def test_metrics_exposes_prometheus_format(client: httpx.AsyncClient) -> None:
    response = await client.get("/metrics")

    assert response.status_code == 200
    text = response.text
    assert "http_requests_" in text or "process_" in text
    assert "# HELP " in text
    assert "# TYPE " in text


async def test_owasp_security_headers_and_correlation_id_echo(client: httpx.AsyncClient) -> None:
    supplied_correlation_id = str(uuid.uuid4())
    response = await client.get(
        "/health/live",
        headers={"X-Correlation-Id": supplied_correlation_id},
    )

    assert response.status_code == 200
    assert response.headers.get("X-Content-Type-Options") == "nosniff"
    assert response.headers.get("X-Frame-Options") == "DENY"
    assert response.headers.get("Referrer-Policy") == "no-referrer"
    assert response.headers.get("Content-Security-Policy") == "default-src 'none'"
    assert response.headers.get("X-Correlation-Id") == supplied_correlation_id


async def test_correlation_id_generated_when_missing_or_invalid(
    client: httpx.AsyncClient,
) -> None:
    missing_resp = await client.get("/health/live")
    assert missing_resp.status_code == 200
    generated_missing = missing_resp.headers.get("X-Correlation-Id")
    assert generated_missing is not None
    uuid.UUID(generated_missing)

    invalid_resp = await client.get(
        "/health/live",
        headers={"X-Correlation-Id": "not-a-valid-uuid"},
    )
    assert invalid_resp.status_code == 200
    generated_invalid = invalid_resp.headers.get("X-Correlation-Id")
    assert generated_invalid is not None
    assert generated_invalid != "not-a-valid-uuid"
    uuid.UUID(generated_invalid)
