from __future__ import annotations

import copy
import uuid
from typing import Any

import httpx
from jsonschema import Draft7Validator, FormatChecker

from conftest import auth_headers, create_item_via_api, mint_token, unique_sku


def _normalize_openapi_schema(node: Any) -> Any:
    """Convert OpenAPI 3.0 `nullable: true` properties into Draft 7 JSON Schema union types."""
    if isinstance(node, list):
        return [_normalize_openapi_schema(item) for item in node]
    if not isinstance(node, dict):
        return node

    converted = {k: _normalize_openapi_schema(v) for k, v in node.items() if k != "nullable"}
    if node.get("nullable") is True and "type" in converted:
        existing_type = converted["type"]
        if isinstance(existing_type, str):
            converted["type"] = [existing_type, "null"]
        elif isinstance(existing_type, list) and "null" not in existing_type:
            converted["type"] = [*existing_type, "null"]
    return converted


def _build_validator(openapi_spec: dict[str, Any], schema_name: str) -> Draft7Validator:
    components = copy.deepcopy(openapi_spec["components"])
    normalized_components = _normalize_openapi_schema(components)
    root_schema = {
        "$ref": f"#/components/schemas/{schema_name}",
        "components": normalized_components,
    }
    return Draft7Validator(root_schema, format_checker=FormatChecker())


def _assert_matches_schema(
    openapi_spec: dict[str, Any],
    schema_name: str,
    payload: Any,
) -> None:
    validator = _build_validator(openapi_spec, schema_name)
    errors = list(validator.iter_errors(payload))
    assert not errors, f"Payload failed OpenAPI schema '{schema_name}': " + "; ".join(
        f"{list(e.path)}: {e.message}" for e in errors
    )


async def test_live_responses_match_openapi_schemas(
    client: httpx.AsyncClient,
    openapi_spec: dict[str, Any],
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    # 1. InventoryItemDto (POST + GET)
    created_item = await create_item_via_api(
        client,
        admin_token,
        sku=unique_sku("CONTRACT"),
        name="Contract Validation Item",
        initial_quantity=10,
        reorder_threshold=2,
    )
    _assert_matches_schema(openapi_spec, "InventoryItemDto", created_item)

    get_item_resp = await client.get(
        f"/api/v1/items/{created_item['sku']}",
        headers=auth_headers(user_token),
    )
    assert get_item_resp.status_code == 200
    _assert_matches_schema(openapi_spec, "InventoryItemDto", get_item_resp.json())

    # 2. InventoryItemDtoPagedResult (GET /api/v1/items)
    list_items_resp = await client.get(
        "/api/v1/items",
        params={"page": 0, "size": 10},
        headers=auth_headers(user_token),
    )
    assert list_items_resp.status_code == 200
    _assert_matches_schema(openapi_spec, "InventoryItemDtoPagedResult", list_items_resp.json())

    # 3. ReservationDto (POST /api/v1/reservations)
    reserve_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": created_item["sku"],
            "orderId": str(uuid.uuid4()),
            "quantity": 2,
            "ttlSeconds": 300,
        },
    )
    assert reserve_resp.status_code == 201
    _assert_matches_schema(openapi_spec, "ReservationDto", reserve_resp.json())

    # 4. StockMovementDtoPagedResult (GET /api/v1/items/{sku}/movements)
    movements_resp = await client.get(
        f"/api/v1/items/{created_item['sku']}/movements",
        params={"page": 0, "size": 20},
        headers=auth_headers(user_token),
    )
    assert movements_resp.status_code == 200
    _assert_matches_schema(openapi_spec, "StockMovementDtoPagedResult", movements_resp.json())

    # 5. ApiProblemDetails (404 Not Found + 400 Validation Error)
    not_found_resp = await client.get(
        f"/api/v1/items/{unique_sku('MISSING')}",
        headers=auth_headers(user_token),
    )
    assert not_found_resp.status_code == 404
    _assert_matches_schema(openapi_spec, "ApiProblemDetails", not_found_resp.json())

    bad_req_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": created_item["sku"],
            "orderId": str(uuid.uuid4()),
            "quantity": 0,
            "ttlSeconds": 300,
        },
    )
    assert bad_req_resp.status_code == 400
    _assert_matches_schema(openapi_spec, "ApiProblemDetails", bad_req_resp.json())
