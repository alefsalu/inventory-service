from __future__ import annotations

import uuid

import httpx

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


async def test_missing_or_invalid_idempotency_key_returns_400(client: httpx.AsyncClient) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    payload = {
        "sku": item["sku"],
        "orderId": str(uuid.uuid4()),
        "quantity": 1,
        "ttlSeconds": 300,
    }

    missing_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token),
        json=payload,
    )
    assert missing_resp.status_code == 400
    assert missing_resp.json()["code"] == "VALIDATION_ERROR"

    invalid_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key="not-a-uuid"),
        json=payload,
    )
    assert invalid_resp.status_code == 400
    assert invalid_resp.json()["code"] == "VALIDATION_ERROR"


async def test_reservation_idempotency_replay_and_payload_mismatch(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    sku = item["sku"]
    idem_key = str(uuid.uuid4())
    payload = {
        "sku": sku,
        "orderId": str(uuid.uuid4()),
        "quantity": 3,
        "ttlSeconds": 300,
    }

    first_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=idem_key),
        json=payload,
    )
    assert first_resp.status_code == 201
    assert first_resp.headers.get("Idempotent-Replayed") is None
    first_body = first_resp.json()

    replay_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=idem_key),
        json=payload,
    )
    assert replay_resp.status_code == 201
    assert replay_resp.headers.get("Idempotent-Replayed") == "true"
    assert replay_resp.json()["id"] == first_body["id"]

    # Stock must only be decremented once.
    item_after = (await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))).json()
    assert item_after["availableQuantity"] == 7
    assert item_after["reservedQuantity"] == 3

    # Reusing the same Idempotency-Key with a different payload must return 422.
    mismatch_payload = {**payload, "quantity": 4}
    mismatch_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=idem_key),
        json=mismatch_payload,
    )
    assert mismatch_resp.status_code == 422
    assert mismatch_resp.json()["code"] == "IDEMPOTENCY_KEY_REUSED"


async def test_idempotency_key_is_isolated_across_users(client: httpx.AsyncClient) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_a_token = mint_token(roles=("USER",))
    user_b_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    shared_idem_key = str(uuid.uuid4())
    order_id = str(uuid.uuid4())
    payload = {
        "sku": item["sku"],
        "orderId": order_id,
        "quantity": 2,
        "ttlSeconds": 300,
    }

    resp_a = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_a_token, idempotency_key=shared_idem_key),
        json=payload,
    )
    assert resp_a.status_code == 201

    resp_b = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_b_token, idempotency_key=shared_idem_key),
        json=payload,
    )
    assert resp_b.status_code == 201
    assert resp_b.headers.get("Idempotent-Replayed") is None
    assert resp_b.json()["id"] != resp_a.json()["id"]


async def test_create_item_optional_idempotency_key_replays_instead_of_409(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    idem_key = str(uuid.uuid4())
    payload = {
        "sku": unique_sku("IDEM"),
        "name": "Idempotent Item",
        "initialQuantity": 12,
        "reorderThreshold": 2,
    }

    first_resp = await client.post(
        "/api/v1/items",
        headers=auth_headers(admin_token, idempotency_key=idem_key),
        json=payload,
    )
    assert first_resp.status_code == 201
    first_id = first_resp.json()["id"]

    replay_resp = await client.post(
        "/api/v1/items",
        headers=auth_headers(admin_token, idempotency_key=idem_key),
        json=payload,
    )
    assert replay_resp.status_code == 201
    assert replay_resp.headers.get("Idempotent-Replayed") == "true"
    assert replay_resp.json()["id"] == first_id

    # Without the same idempotency key, creating the same SKU returns 409 SKU_ALREADY_EXISTS.
    duplicate_resp = await client.post(
        "/api/v1/items",
        headers=auth_headers(admin_token),
        json=payload,
    )
    assert duplicate_resp.status_code == 409
    assert duplicate_resp.json()["code"] == "SKU_ALREADY_EXISTS"
