from __future__ import annotations

import asyncio
import uuid

import httpx
import pytest
from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import rsa

from conftest import auth_headers, create_item_via_api, mint_token


def _generate_rogue_private_key_pem() -> str:
    private_key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    pem_bytes = private_key.private_bytes(
        encoding=serialization.Encoding.PEM,
        format=serialization.PrivateFormat.PKCS8,
        encryption_algorithm=serialization.NoEncryption(),
    )
    return pem_bytes.decode("utf-8")


def _assert_problem_details(
    response: httpx.Response,
    expected_status: int,
    expected_code: str,
) -> None:
    assert response.status_code == expected_status, (
        f"Expected {expected_status}, got {response.status_code}: {response.text}"
    )
    content_type = response.headers.get("content-type", "")
    assert "application/problem+json" in content_type
    body = response.json()
    assert body["status"] == expected_status
    assert body["code"] == expected_code
    assert body.get("title")
    assert body.get("type")


@pytest.mark.parametrize(
    ("label", "headers"),
    [
        ("missing_token", {}),
        ("malformed_token", {"Authorization": "Bearer not.a.jwt"}),
    ],
)
async def test_unauthenticated_requests_return_401_problem_details(
    client: httpx.AsyncClient,
    label: str,
    headers: dict[str, str],
) -> None:
    response = await client.get("/api/v1/items", headers=headers)
    _assert_problem_details(response, 401, "UNAUTHORIZED")


async def test_invalid_jwt_claims_and_signature_return_401(client: httpx.AsyncClient) -> None:
    rogue_key = _generate_rogue_private_key_pem()
    invalid_tokens = [
        ("wrong_signature", mint_token(private_key=rogue_key)),
        ("expired_token", mint_token(expires_in_seconds=-120)),
        ("wrong_issuer", mint_token(issuer="other-issuer")),
        ("wrong_audience", mint_token(audience="other-audience")),
    ]

    for label, token in invalid_tokens:
        response = await client.get("/api/v1/items", headers=auth_headers(token))
        assert response.status_code == 401, f"{label} expected 401, got {response.status_code}"
        _assert_problem_details(response, 401, "UNAUTHORIZED")


async def test_user_role_cannot_call_admin_item_mutations(client: httpx.AsyncClient) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)
    sku = item["sku"]

    create_resp = await client.post(
        "/api/v1/items",
        headers=auth_headers(user_token),
        json={
            "sku": f"FORB-{uuid.uuid4().hex[:8].upper()}",
            "name": "Unauthorized Item",
            "initialQuantity": 5,
            "reorderThreshold": 1,
        },
    )
    _assert_problem_details(create_resp, 403, "FORBIDDEN")

    restock_resp = await client.post(
        f"/api/v1/items/{sku}/restock",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"quantity": 5, "reason": "Unauthorized restock"},
    )
    _assert_problem_details(restock_resp, 403, "FORBIDDEN")

    adjust_resp = await client.post(
        f"/api/v1/items/{sku}/adjust",
        headers=auth_headers(user_token, idempotency_key=str(uuid.uuid4())),
        json={"delta": -1, "reason": "Unauthorized adjustment"},
    )
    _assert_problem_details(adjust_resp, 403, "FORBIDDEN")


async def test_idor_prevents_other_user_from_accessing_reservation_while_admin_can(
    client: httpx.AsyncClient,
) -> None:
    admin_token = mint_token(roles=("ADMIN",))
    user_a_token = mint_token(roles=("USER",))
    user_b_token = mint_token(roles=("USER",))

    item = await create_item_via_api(client, admin_token, initial_quantity=10)

    reserve_resp = await client.post(
        "/api/v1/reservations",
        headers=auth_headers(user_a_token, idempotency_key=str(uuid.uuid4())),
        json={
            "sku": item["sku"],
            "orderId": str(uuid.uuid4()),
            "quantity": 2,
            "ttlSeconds": 300,
        },
    )
    assert reserve_resp.status_code == 201
    reservation_id = reserve_resp.json()["id"]

    # User B must receive 403 FORBIDDEN on get, confirm, and release.
    get_b = await client.get(
        f"/api/v1/reservations/{reservation_id}",
        headers=auth_headers(user_b_token),
    )
    _assert_problem_details(get_b, 403, "FORBIDDEN")

    confirm_b = await client.post(
        f"/api/v1/reservations/{reservation_id}/confirm",
        headers=auth_headers(user_b_token, idempotency_key=str(uuid.uuid4())),
    )
    _assert_problem_details(confirm_b, 403, "FORBIDDEN")

    release_b = await client.post(
        f"/api/v1/reservations/{reservation_id}/release",
        headers=auth_headers(user_b_token, idempotency_key=str(uuid.uuid4())),
        json={"reason": "IDOR attempt"},
    )
    _assert_problem_details(release_b, 403, "FORBIDDEN")

    # ADMIN can read and manage User A's reservation.
    get_admin = await client.get(
        f"/api/v1/reservations/{reservation_id}",
        headers=auth_headers(admin_token),
    )
    assert get_admin.status_code == 200
    assert get_admin.json()["id"] == reservation_id

    release_admin = await client.post(
        f"/api/v1/reservations/{reservation_id}/release",
        headers=auth_headers(admin_token, idempotency_key=str(uuid.uuid4())),
        json={"reason": "Released by admin"},
    )
    assert release_admin.status_code == 200
    assert release_admin.json()["status"] == "RELEASED"


async def test_rate_limiting_enforces_429_with_retry_after(client: httpx.AsyncClient) -> None:
    # Fresh user triggers the default 100 req/min Redis rate limiter with 105 concurrent reads.
    burst_user_token = mint_token(roles=("USER",))

    async def call_list() -> httpx.Response:
        return await client.get(
            "/api/v1/items?page=0&size=5", headers=auth_headers(burst_user_token)
        )

    responses = await asyncio.gather(*(call_list() for _ in range(105)))

    ok_responses = [r for r in responses if r.status_code == 200]
    limited_responses = [r for r in responses if r.status_code == 429]

    assert len(ok_responses) == 100, f"Expected 100 allowed requests, got {len(ok_responses)}"
    assert len(limited_responses) == 5, (
        f"Expected 5 rate-limited requests, got {len(limited_responses)}"
    )

    sample = limited_responses[0]
    _assert_problem_details(sample, 429, "RATE_LIMITED")
    retry_after = int(sample.headers.get("retry-after", "0"))
    assert retry_after >= 1, f"Expected Retry-After >= 1, got {sample.headers.get('retry-after')}"
