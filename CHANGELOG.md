# Changelog

## [1.0.0] - 2026-12-23
### Added
- `GameSave.Core`: SQLite WAL catalog (`VaultDatabase`), SHA-256 GZip content-addressed `BlobStore` with ZIP export and garbage collection, `SnapshotEngine` with Corrupted-Save Anomaly Guard, retention pruning (pinned-safe), and pre-verified atomic `RestoreSnapshot` with automatic `Pre-Restore` backup.
- `LauncherDiscovery`: 100% offline Steam VDF/ACF and Epic `.item` manifest parser plus 8 bundled save-path templates with Windows environment token expansion.
- `GameSave.App`: Hardened `127.0.0.1` HTTP server and Cartridge Vault UI (EN/TR, Dark/Light, SVG logo/icon).
- `GameSave.Tests`: xUnit unit and integration test suite covering deduplication, anomaly guard, pre-restore corruption abort, offline launcher parsing, and HTTP security.
- Portable build & smoke test script (`scripts/package.ps1`) and GitHub Actions CI workflow (`.github/workflows/ci.yml`).
