from __future__ import annotations

import os
import time
import uuid
from collections.abc import AsyncIterator, Sequence
from pathlib import Path
from typing import Any

import httpx
import jwt
import pytest
import yaml

BASE_URL = os.environ.get("BASE_URL", "http://localhost:8083").rstrip("/")
DEFAULT_ISSUER = os.environ.get("JWT_ISSUER", "wallet-api")
DEFAULT_AUDIENCE = os.environ.get("JWT_AUDIENCE", "portfolio")
DEFAULT_KID = "wallet-dev-1"


def _resolve_existing_path(env_var: str, candidates: Sequence[Path], label: str) -> Path:
    env_value = os.environ.get(env_var)
    if env_value:
        path = Path(env_value)
        if path.is_file():
            return path
        raise FileNotFoundError(f"{label} specified by {env_var} not found: {path}")

    for candidate in candidates:
        if candidate.is_file():
            return candidate

    searched = ", ".join(str(p) for p in candidates)
    raise FileNotFoundError(f"{label} not found. Searched: {searched}")


def get_private_key_pem() -> str:
    root = Path(__file__).resolve().parent
    key_path = _resolve_existing_path(
        "JWT_PRIVATE_KEY_PATH",
        [
            Path("/app/keys/private.pem"),
            Path("/keys/private.pem"),
            root.parent / "keys" / "private.pem",
        ],
        "RSA private key",
    )
    return key_path.read_text(encoding="utf-8")


def get_openapi_spec() -> dict[str, Any]:
    root = Path(__file__).resolve().parent
    spec_path = _resolve_existing_path(
        "OPENAPI_SPEC_PATH",
        [
            Path("/app/openapi/openapi.yaml"),
            Path("/openapi/openapi.yaml"),
            root.parent / "openapi" / "openapi.yaml",
        ],
        "OpenAPI specification",
    )
    with spec_path.open("r", encoding="utf-8") as handle:
        loaded = yaml.safe_load(handle)
    if not isinstance(loaded, dict):
        raise ValueError(f"Expected mapping in OpenAPI spec at {spec_path}")
    return loaded


def mint_token(
    user_id: str | None = None,
    roles: Sequence[str] = ("USER",),
    issuer: str = DEFAULT_ISSUER,
    audience: str = DEFAULT_AUDIENCE,
    expires_in_seconds: int = 900,
    private_key: str | None = None,
    kid: str = DEFAULT_KID,
) -> str:
    """Sign an RS256 JWT compatible with inventory-service's resource server config."""
    now = int(time.time())
    sub = user_id or str(uuid.uuid4())
    key_pem = private_key if private_key is not None else get_private_key_pem()

    payload: dict[str, Any] = {
        "iss": issuer,
        "aud": audience,
        "sub": sub,
        "email": f"{sub}@portfolio.local",
        "roles": list(roles),
        "iat": now,
        "exp": now + expires_in_seconds,
        "jti": str(uuid.uuid4()),
    }
    return jwt.encode(
        payload,
        key_pem,
        algorithm="RS256",
        headers={"kid": kid},
    )


def auth_headers(
    token: str,
    idempotency_key: str | None = None,
    correlation_id: str | None = None,
) -> dict[str, str]:
    headers: dict[str, str] = {
        "Authorization": f"Bearer {token}",
        "Accept": "application/json",
    }
    if idempotency_key is not None:
        headers["Idempotency-Key"] = idempotency_key
    if correlation_id is not None:
        headers["X-Correlation-Id"] = correlation_id
    return headers


def unique_sku(prefix: str = "SKU") -> str:
    clean_prefix = "".join(ch for ch in prefix.upper() if ch.isalnum() or ch in "-_")
    if not clean_prefix or not clean_prefix[0].isalnum():
        clean_prefix = "SKU"
    suffix = uuid.uuid4().hex[:12].upper()
    return f"{clean_prefix}-{suffix}"


@pytest.fixture(scope="session", autouse=True)
def wait_for_service_ready() -> None:
    """Block until GET /health/ready returns 200 (up to 30 seconds)."""
    deadline = time.monotonic() + 30.0
    last_error = "no response"

    with httpx.Client(base_url=BASE_URL, timeout=5.0) as client:
        while time.monotonic() < deadline:
            try:
                response = client.get("/health/ready")
                if response.status_code == 200:
                    return
                last_error = f"HTTP {response.status_code}: {response.text}"
            except httpx.HTTPError as exc:
                last_error = str(exc)
            time.sleep(0.5)

    pytest.fail(f"Service at {BASE_URL} did not become ready within 30s ({last_error})")


@pytest.fixture(scope="session")
def private_key_pem() -> str:
    return get_private_key_pem()


@pytest.fixture(scope="session")
def openapi_spec() -> dict[str, Any]:
    return get_openapi_spec()


@pytest.fixture
async def client() -> AsyncIterator[httpx.AsyncClient]:
    async with httpx.AsyncClient(base_url=BASE_URL, timeout=15.0) as async_client:
        yield async_client


async def create_item_via_api(
    client: httpx.AsyncClient,
    admin_token: str,
    *,
    sku: str | None = None,
    name: str = "Test Inventory Item",
    initial_quantity: int = 10,
    reorder_threshold: int = 2,
    idempotency_key: str | None = None,
) -> dict[str, Any]:
    target_sku = sku or unique_sku("ITEM")
    response = await client.post(
        "/api/v1/items",
        headers=auth_headers(admin_token, idempotency_key=idempotency_key),
        json={
            "sku": target_sku,
            "name": name,
            "initialQuantity": initial_quantity,
            "reorderThreshold": reorder_threshold,
        },
    )
    assert response.status_code == 201, (
        f"Expected 201 creating item, got {response.status_code}: {response.text}"
    )
    return response.json()
