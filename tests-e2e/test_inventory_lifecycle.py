from __future__ import annotations

import uuid

import httpx

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


async def test_full_inventory_lifecycle_and_ledger_reconciliation(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    # 1. ADMIN creates item (stock=10, threshold=3)
    created = await create_item_via_api(
        client,
        admin_token,
        sku=unique_sku("LIFE"),
        name="Lifecycle Mechanical Keyboard",
        initial_quantity=10,
        reorder_threshold=3,
    )
    sku = created["sku"]
    assert created["availableQuantity"] == 10
    assert created["reservedQuantity"] == 0
    assert created["totalQuantity"] == 10

    # 2. GET item
    get_resp = await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
    assert get_resp.status_code == 200
    assert get_resp.json()["sku"] == sku

    # 3. Restock +5 -> 15
    restock_resp = await client.post(
        f"/api/v1/items/{sku}/restock",
        headers=auth_headers(admin_token, idempotency_key=str(uuid.uuid4())),
        json={"quantity": 5, "reason": "Supplier delivery"},
    )
    assert restock_resp.status_code == 200
    assert restock_resp.json()["availableQuantity"] == 15

    # 4. Adjust -2 -> 13
    adjust_resp = await client.post(
        f"/api/v1/items/{sku}/adjust",
        headers=auth_headers(admin_token, idempotency_key=str(uuid.uuid4())),
        json={"delta": -2, "reason": "Damaged units write-off"},
    )
    assert adjust_resp.status_code == 200
    assert adjust_resp.json()["availableQuantity"] == 13

    # 5. USER reserves 4 -> available=9, reserved=4, status=PENDING
    reserve_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": sku,
            "orderId": str(uuid.uuid4()),
            "quantity": 4,
            "ttlSeconds": 300,
        },
    )
    assert reserve_resp.status_code == 201
    reservation = reserve_resp.json()
    assert reservation["status"] == "PENDING"
    assert reservation["quantity"] == 4

    after_reserve = (
        await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
    ).json()
    assert after_reserve["availableQuantity"] == 9
    assert after_reserve["reservedQuantity"] == 4
    assert after_reserve["totalQuantity"] == 13

    # 6. USER confirms -> available=9, reserved=0, status=CONFIRMED
    confirm_resp = await client.post(
        f"/api/v1/reservations/{reservation['id']}/confirm",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
    )
    assert confirm_resp.status_code == 200
    assert confirm_resp.json()["status"] == "CONFIRMED"

    after_confirm = (
        await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))
    ).json()
    assert after_confirm["availableQuantity"] == 9
    assert after_confirm["reservedQuantity"] == 0
    assert after_confirm["totalQuantity"] == 9

    # 7. GET movements paginated & verify ledger reconciliation
    movements_resp = await client.get(
        f"/api/v1/items/{sku}/movements",
        params={"page": 0, "size": 50},
        headers=auth_headers(user_token),
    )
    assert movements_resp.status_code == 200
    movements_page = movements_resp.json()
    movements = movements_page["content"]
    movement_types = {m["type"] for m in movements}
    assert {"INITIAL_STOCK", "RESTOCK", "ADJUSTMENT", "RESERVE", "CONFIRM"} <= movement_types
    assert sum(m["quantityDelta"] for m in movements) == after_confirm["availableQuantity"]


async def test_reserve_and_release_restores_stock_and_records_movement(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=8)
    sku = item["sku"]

    reserve_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": sku,
            "orderId": str(uuid.uuid4()),
            "quantity": 3,
            "ttlSeconds": 300,
        },
    )
    assert reserve_resp.status_code == 201
    reservation_id = reserve_resp.json()["id"]

    release_resp = await client.post(
        f"/api/v1/reservations/{reservation_id}/release",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"reason": "Customer cancelled checkout"},
    )
    assert release_resp.status_code == 200
    assert release_resp.json()["status"] == "RELEASED"

    item_after = (await client.get(f"/api/v1/items/{sku}", headers=auth_headers(user_token))).json()
    assert item_after["availableQuantity"] == 8
    assert item_after["reservedQuantity"] == 0

    movements = (
        await client.get(
            f"/api/v1/items/{sku}/movements",
            params={"page": 0, "size": 50},
            headers=auth_headers(user_token),
        )
    ).json()["content"]
    assert any(m["type"] == "RELEASE" and m["quantityDelta"] == 3 for m in movements)
    assert sum(m["quantityDelta"] for m in movements) == item_after["availableQuantity"]


async def test_invalid_reservation_state_transitions_return_422(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    sku = item["sku"]

    # Reservation 1: confirm then attempt confirm again & release
    res1 = (
        await client.post(
            "/api/v1/reservations",
            headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
            json={"sku": sku, "orderId": str(uuid.uuid4()), "quantity": 2, "ttlSeconds": 300},
        )
    ).json()

    confirm1 = await client.post(
        f"/api/v1/reservations/{res1['id']}/confirm",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
    )
    assert confirm1.status_code == 200

    confirm_again = await client.post(
        f"/api/v1/reservations/{res1['id']}/confirm",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
    )
    assert confirm_again.status_code == 422
    assert confirm_again.json()["code"] == "INVALID_RESERVATION_STATE"

    release_confirmed = await client.post(
        f"/api/v1/reservations/{res1['id']}/release",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"reason": "Too late"},
    )
    assert release_confirmed.status_code == 422
    assert release_confirmed.json()["code"] == "INVALID_RESERVATION_STATE"

    # Reservation 2: release then attempt confirm
    res2 = (
        await client.post(
            "/api/v1/reservations",
            headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
            json={"sku": sku, "orderId": str(uuid.uuid4()), "quantity": 2, "ttlSeconds": 300},
        )
    ).json()

    release2 = await client.post(
        f"/api/v1/reservations/{res2['id']}/release",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"reason": "Cancelled"},
    )
    assert release2.status_code == 200

    confirm_released = await client.post(
        f"/api/v1/reservations/{res2['id']}/confirm",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
    )
    assert confirm_released.status_code == 422
    assert confirm_released.json()["code"] == "INVALID_RESERVATION_STATE"


async def test_invalid_inputs_return_400_validation_error_with_errors(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    sku = item["sku"]

    # Bad SKU
    bad_sku_resp = await client.post(
        "/api/v1/items",
        headers=auth_headers(admin_token),
        json={"sku": "!!", "name": "Bad SKU Item", "initialQuantity": 5, "reorderThreshold": 1},
    )
    assert bad_sku_resp.status_code == 400
    bad_sku_body = bad_sku_resp.json()
    assert bad_sku_body["code"] == "VALIDATION_ERROR"
    assert isinstance(bad_sku_body.get("errors"), list)
    assert len(bad_sku_body["errors"]) >= 1

    # Zero delta on adjust
    zero_delta_resp = await client.post(
        f"/api/v1/items/{sku}/adjust",
        headers=auth_headers(admin_token, idempotency_key=str(uuid.uuid4())),
        json={"delta": 0, "reason": "No-op delta"},
    )
    assert zero_delta_resp.status_code == 400
    zero_delta_body = zero_delta_resp.json()
    assert zero_delta_body["code"] == "VALIDATION_ERROR"
    assert isinstance(zero_delta_body.get("errors"), list)
    assert len(zero_delta_body["errors"]) >= 1

    # Non-positive quantity on reservation
    bad_qty_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"sku": sku, "orderId": str(uuid.uuid4()), "quantity": 0, "ttlSeconds": 300},
    )
    assert bad_qty_resp.status_code == 400
    bad_qty_body = bad_qty_resp.json()
    assert bad_qty_body["code"] == "VALIDATION_ERROR"
    assert isinstance(bad_qty_body.get("errors"), list)
    assert len(bad_qty_body["errors"]) >= 1
