#!/usr/bin/env python3
"""Generate an RS256 development JWT signed with keys/private.pem using Python stdlib + openssl."""

from __future__ import annotations

import argparse
import base64
import json
import subprocess
import sys
import time
import uuid
from pathlib import Path


def b64url_encode(data: bytes) -> str:
    return base64.urlsafe_b64encode(data).rstrip(b"=").decode("ascii")


def sign_rs256(signing_input: bytes, private_key_path: Path) -> bytes:
    proc = subprocess.run(
        ["openssl", "dgst", "-sha256", "-sign", str(private_key_path)],
        input=signing_input,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=False,
    )
    if proc.returncode != 0:
        err = proc.stderr.decode("utf-8", errors="replace").strip()
        raise RuntimeError(f"openssl signing failed: {err}")
    return proc.stdout


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate a dev RS256 JWT for inventory-service.")
    parser.add_argument(
        "--role",
        choices=["USER", "ADMIN"],
        default="ADMIN",
        help="Role claim to embed (default: ADMIN)",
    )
    parser.add_argument(
        "--sub",
        default=None,
        help="Subject UUID (default: deterministic per role)",
    )
    parser.add_argument(
        "--email",
        default=None,
        help="Email claim (default: <role>@portfolio.local)",
    )
    parser.add_argument(
        "--ttl",
        type=int,
        default=3600,
        help="Token lifetime in seconds (default: 3600)",
    )
    parser.add_argument(
        "--key",
        default="keys/private.pem",
        help="Path to RSA private key PEM (default: keys/private.pem)",
    )
    args = parser.parse_args()

    key_path = Path(args.key)
    if not key_path.is_file():
        print(f"Error: private key not found at {key_path}. Run 'make keys' first.", file=sys.stderr)
        return 1

    role = args.role
    sub = args.sub or (
        "00000000-0000-0000-0000-000000000001"
        if role == "ADMIN"
        else "00000000-0000-0000-0000-000000000002"
    )
    email = args.email or f"{role.lower()}@portfolio.local"
    now = int(time.time())

    header = {
        "alg": "RS256",
        "typ": "JWT",
        "kid": "wallet-dev-1",
    }
    payload = {
        "iss": "wallet-api",
        "aud": "portfolio",
        "sub": sub,
        "email": email,
        "roles": [role],
        "iat": now,
        "exp": now + args.ttl,
        "jti": str(uuid.uuid4()),
    }

    header_b64 = b64url_encode(json.dumps(header, separators=(",", ":")).encode("utf-8"))
    payload_b64 = b64url_encode(json.dumps(payload, separators=(",", ":")).encode("utf-8"))
    signing_input = f"{header_b64}.{payload_b64}".encode("ascii")

    signature = sign_rs256(signing_input, key_path)
    signature_b64 = b64url_encode(signature)

    print(f"{header_b64}.{payload_b64}.{signature_b64}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
