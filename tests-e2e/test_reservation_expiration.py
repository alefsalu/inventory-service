from __future__ import annotations

import asyncio
import time
import uuid

import httpx

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


async def test_reservation_expires_automatically_and_restores_stock(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(
        client,
        admin_token,
        sku=unique_sku("EXP"),
        name="Expiring Reservation Item",
        initial_quantity=10,
        reorder_threshold=2,
    )
    sku = item["sku"]

    reserve_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": sku,
            "orderId": str(uuid.uuid4()),
            "quantity": 3,
            "ttlSeconds": 5,
        },
    )
    assert reserve_resp.status_code == 201
    reservation_id = reserve_resp.json()["id"]
    assert reserve_resp.json()["status"] == "PENDING"

    # Poll until ReservationExpirationWorker marks the reservation EXPIRED (up to 15s)
    deadline = time.monotonic() + 15.0
    final_status = "PENDING"
    while time.monotonic() < deadline:
        poll_resp = await client.get(
            f"/api/v1/reservations/{reservation_id}",
            headers=auth_headers(user_token),
        )
        assert poll_resp.status_code == 200
        final_status = poll_resp.json()["status"]
        if final_status == "EXPIRED":
            break
        await asyncio.sleep(0.5)

    assert final_status == "EXPIRED", (
        f"Reservation {reservation_id} did not expire within 15s (last status={final_status})"
    )

    # Stock must be fully restored
    item_after = (await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))).json()
    assert item_after["availableQuantity"] == 10
    assert item_after["reservedQuantity"] == 0

    # EXPIRE movement must be recorded in the ledger
    movements = (
        await client.get(
            f"/api/v1/items/{sku}/movements",
            params={"page": 0, "size": 50},
            headers=auth_headers(user_token),
        )
    ).json()["content"]
    assert any(m["type"] == "EXPIRE" and m["quantityDelta"] == 3 for m in movements)
    assert sum(m["quantityDelta"] for m in movements) == item_after["availableQuantity"]

    # Confirming an expired reservation must fail with 422 INVALID_RESERVATION_STATE
    confirm_expired = await client.post(
        f"/api/v1/reservations/{reservation_id}/confirm",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
    )
    assert confirm_expired.status_code == 422
    assert confirm_expired.json()["code"] == "INVALID_RESERVATION_STATE"
