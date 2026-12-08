from __future__ import annotations

import asyncio
import uuid

import httpx

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


async def test_concurrent_reservations_never_oversell_and_reconcile_ledger(
    client: httpx.AsyncClient,
) -> None:
    initial_stock = 5
    burst_size = 30

    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(
        client,
        admin_token,
        sku=unique_sku("CONC"),
        name="High-Contention Limited Edition Item",
        initial_quantity=initial_stock,
        reorder_threshold=1,
    )
    sku = item["sku"]

    async def attempt_reserve() -> httpx.Response:
        return await client.post(
            "/api/v1/reservations",
            headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
            json={
                "sku": sku,
                "orderId": str(uuid.uuid4()),
                "quantity": 1,
                "ttlSeconds": 300,
            },
        )

    responses = await asyncio.gather(*(attempt_reserve() for _ in range(burst_size)))

    server_errors = [r for r in responses if r.status_code >= 500]
    assert not server_errors, (
        f"Unexpected 5xx responses: {[(r.status_code, r.text) for r in server_errors]}"
    )

    succeeded = [r for r in responses if r.status_code == 201]
    rejected = [r for r in responses if r.status_code != 201]

    assert 1 <= len(succeeded) <= initial_stock, (
        f"Expected between 1 and {initial_stock} successful reservations, got {len(succeeded)}"
    )

    for resp in rejected:
        body = resp.json()
        if resp.status_code == 422:
            assert body["code"] == "INSUFFICIENT_STOCK"
        elif resp.status_code == 409:
            assert body["code"] == "CONCURRENT_MODIFICATION"
        else:
            raise AssertionError(
                f"Unexpected non-201 status {resp.status_code} ({body.get('code')}): {resp.text}"
            )

    # Verify item state invariants after burst
    state_resp = await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
    assert state_resp.status_code == 200
    state = state_resp.json()

    assert state["reservedQuantity"] == len(succeeded)
    assert state["availableQuantity"] == initial_stock - len(succeeded)
    assert state["availableQuantity"] >= 0
    assert state["totalQuantity"] == initial_stock

    # Verify ledger reconciliation: SUM(quantityDelta) == availableQuantity
    movements_resp = await client.get(
        f"/api/v1/items/{sku}/movements",
        params={"page": 0, "size": 100},
        headers=auth_headers(user_token),
    )
    assert movements_resp.status_code == 200
    movements = movements_resp.json()["content"]
    assert sum(m["quantityDelta"] for m in movements) == state["availableQuantity"]

    # Sequentially drain any remaining availableQuantity down to 0
    remaining = state["availableQuantity"]
    for _ in range(remaining):
        drain_resp = await attempt_reserve()
        assert drain_resp.status_code == 201, (
            f"Expected 201 draining stock, got {drain_resp.status_code}: {drain_resp.text}"
        )

    final_resp = await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
    final_state = final_resp.json()
    assert final_state["availableQuantity"] == 0
    assert final_state["reservedQuantity"] == initial_stock
    assert final_state["totalQuantity"] == initial_stock

    # Next reservation must deterministically fail with 422 INSUFFICIENT_STOCK
    exhausted_resp = await attempt_reserve()
    assert exhausted_resp.status_code == 422
    assert exhausted_resp.json()["code"] == "INSUFFICIENT_STOCK"
