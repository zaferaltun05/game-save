# GameSave — Architecture

## Solution Layout
- `src/GameSave.Core`: UI-independent domain library (`net10.0`) containing:
  - `VaultDatabase`: SQLite WAL catalog (`games`, `snapshots`, `snapshot_files`, `integrity_audits`).
  - `BlobStore`: Content-addressed GZip blob store (`vault/blobs/<ab>/<sha256>.gz`), SHA-256 verification on every read, vault-wide integrity audit, garbage collection, and snapshot ZIP export.
  - `SnapshotEngine`: Deduplicated snapshot capture, Corrupted-Save Anomaly Guard (0-byte truncation, >80% size collapse, >50% file drop), retention pruning (never evicting pinned snapshots or letting anomaly snapshots evict healthy history), restore diff preview, and pre-verified atomic restore with automatic `Pre-Restore` backup.
  - `LauncherDiscovery`: 100% offline, read-only local Steam (`libraryfolders.vdf`, `appmanifest_*.acf`) and Epic (`Manifests/*.item`) parser + bundled save-path template catalog.
- `src/GameSave.App`: Console/Web host (`net10.0`) with `LocalWebServer` (`127.0.0.1`, `Host`/`Origin`/`Content-Type` enforcement) and static Cartridge Vault UI (`wwwroot/`).
- `tests/GameSave.Tests`: xUnit unit & integration test suite.

## Safe Restore Algorithm
1. Pre-verify SHA-256 of every required blob from `BlobStore` **before** touching the live save directory.
2. Create an automatic `Pre-Restore` safety snapshot of the current live save folder.
3. Stage verified files into a sibling `.gamesave_restore_<guid>` directory and atomically move them into place.
