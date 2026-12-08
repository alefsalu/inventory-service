from __future__ import annotations

import asyncio
import math
import time
import uuid

import httpx

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


def _percentile(values: list[float], pct: float) -> float:
    ordered = sorted(values)
    index = max(0, math.ceil((pct / 100.0) * len(ordered)) - 1)
    return ordered[index]


async def test_mixed_read_write_burst_latency_smoke(client: httpx.AsyncClient) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    # Use a dedicated fresh user so 50 requests stay comfortably below RATE_LIMIT_PER_MINUTE (100).
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(
        client,
        admin_token,
        sku=unique_sku("LAT"),
        name="Latency Smoke Test Item",
        initial_quantity=50,
        reorder_threshold=5,
    )
    sku = item["sku"]

    async def timed_read() -> tuple[int, float]:
        start = time.perf_counter()
        resp = await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
        elapsed_ms = (time.perf_counter() - start) * 1000.0
        return resp.status_code, elapsed_ms

    async def timed_write() -> tuple[int, float]:
        start = time.perf_counter()
        resp = await client.post(
            "/api/v1/reservations",
            headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
            json={
                "sku": sku,
                "orderId": str(uuid.uuid4()),
                "quantity": 1,
                "ttlSeconds": 300,
            },
        )
        elapsed_ms = (time.perf_counter() - start) * 1000.0
        return resp.status_code, elapsed_ms

    read_tasks = [timed_read() for _ in range(40)]
    write_tasks = [timed_write() for _ in range(10)]
    results = await asyncio.gather(*read_tasks, *write_tasks)

    read_results = results[:40]
    write_results = results[40:]

    read_statuses = [status for status, _ in read_results]
    write_statuses = [status for status, _ in write_results]
    latencies_ms = [elapsed for _, elapsed in results]

    assert all(s == 200 for s in read_statuses), f"Unexpected read statuses: {read_statuses}"
    assert all(s in (201, 409) for s in write_statuses), (
        f"Unexpected write statuses: {write_statuses}"
    )
    assert any(s == 201 for s in write_statuses), "Expected at least one successful 201 reservation"

    p95_ms = _percentile(latencies_ms, 95.0)
    assert p95_ms < 1500.0, f"p95 latency {p95_ms:.1f}ms exceeded 1500ms budget"
