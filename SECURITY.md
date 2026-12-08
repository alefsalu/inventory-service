# Security Policy

## Supported Versions

| Version | Supported |
| ------- | --------- |
| 1.x     | Yes       |

## Reporting a Vulnerability

If you discover a security vulnerability in `inventory-service`, please report it responsibly rather than opening a public issue.

Contact the maintainer via GitHub Security Advisories (preferred) or directly through the maintainer's GitHub profile (`@alef-salu`).

Please include:
- A clear description of the vulnerability and its potential impact.
- Step-by-step reproduction instructions or a minimal proof of concept.
- Any suggested remediation or patch, if available.

We aim to acknowledge reports within 48 hours and provide a remediation timeline after triage.

## Security Design & Hygiene

- **RS256 Asymmetric JWT Validation:** `inventory-service` operates strictly as an OAuth2/JWT Resource Server. It only requires the RSA public key (`JWT_PUBLIC_KEY_PATH`) and validates `iss="wallet-api"`, `aud="portfolio"`, signature, expiration (30s clock skew), and `roles` claims (`USER` / `ADMIN`).
- **Key Hygiene:** Private keys (`keys/private.pem`, `*.pem`) and `.env` files are gitignored, excluded in `.git/info/exclude`, and actively blocked from being committed by the CI `guard` job. Local development keys are generated ephemerally via `make keys`.
- **IDOR Protection:** Reservation reads, confirmations, and releases enforce strict ownership checks (`reservation.UserId == callerUserId`) unless the caller holds the `ADMIN` role.
- **OWASP Security Headers:** Every HTTP response includes:
  - `X-Content-Type-Options: nosniff`
  - `X-Frame-Options: DENY`
  - `Referrer-Policy: no-referrer`
  - `Content-Security-Policy: default-src 'none'`
- **Container & Dependency Scanning:** The production Docker image runs as a non-root user (`appuser`) on `mcr.microsoft.com/dotnet/aspnet:9.0-alpine`. CI runs Trivy filesystem and container image scans (`HIGH,CRITICAL`, `ignore-unfixed: true`) on every push and pull request, and Dependabot tracks weekly updates for NuGet, pip, Docker, and GitHub Actions.
