# Security Policy

## Local-Only Design
- GameSave binds strictly to `127.0.0.1` (loopback only).
- Mutating API endpoints enforce `Host` (`127.0.0.1`/`localhost`), `Origin` matching, and `Content-Type: application/json`.
- All file reads, restores, and static asset serving validate child path containment to block path traversal (`..` or rooted paths).
- Every blob is verified against its SHA-256 digest before restore or ZIP export.

## Reporting a Vulnerability
Please report security issues privately via the repository's security advisory channel instead of opening a public issue.
