# Changelog

## [1.1.1] - 2026-12-23

### Security
- The page opens only with the link that GameSave shows. Before, every program and every account of the computer could read,
  restore and delete backups through the page while GameSave was running.

### Changed
- A second start opens the page of the running GameSave also when it uses another port.

## [1.1.0] - 2026-12-23

### Added
- Watcher that backs up after every change, once the game has finished writing. It also notices what happened while GameSave
  was closed, folders that disappear and return, and says which file is still open.
- Notes and tags, filter and search. Retention by number and by day, with a preview of what new limits would delete.
- Comparison of any two snapshots or a snapshot and the folder, down to the lines of text files.
- Restores survive errors and power loss: a journal brings the old state back.
- Recognition of files that contain only zero bytes. A suspicious snapshot can be confirmed as right.
- The audit also finds missing contents and names the affected snapshots; the next backup of the same file repairs them.
- 115 tests and 17 checks in a real browser. The package contains .NET and needs no installation.

### Changed
- A restore makes the folder exactly equal to the snapshot. Version 1.0 left newer files there, which could mix two states;
  that is still possible with a checkbox.
- Snapshots made by hand no longer count for the limit and are never deleted automatically.
- Vaults of version 1.0 are taken over; a copy of the old catalogue stays as `gamesave.db.v1.bak`. Watching starts switched off
  for old games, because the switch of 1.0 had no effect.
- Drives, whole profiles, Windows, network folders and folders of other games are refused as save folders.

### Fixed
- The safety snapshot before a restore could push out the very snapshot that was being restored.
- A failed restore could leave a mixture of old and new files.
- A damaged content was used again by every later backup of the same file.
- Files were read without checking whether the game was writing them.
- The catalogue was used by several threads at once without protection.
- `GET` requests of other websites were not refused.

## [1.0.0] - 2026-12-23
### Added
- `GameSave.Core`: SQLite WAL catalog (`VaultDatabase`), SHA-256 GZip content-addressed `BlobStore` with ZIP export and garbage collection, `SnapshotEngine` with Corrupted-Save Anomaly Guard, retention pruning (pinned-safe), and pre-verified atomic `RestoreSnapshot` with automatic `Pre-Restore` backup.
- `LauncherDiscovery`: 100% offline Steam VDF/ACF and Epic `.item` manifest parser plus 8 bundled save-path templates with Windows environment token expansion.
- `GameSave.App`: Hardened `127.0.0.1` HTTP server and Cartridge Vault UI (EN/TR, Dark/Light, SVG logo/icon).
- `GameSave.Tests`: xUnit unit and integration test suite covering deduplication, anomaly guard, pre-restore corruption abort, offline launcher parsing, and HTTP security.
- Portable build & smoke test script (`scripts/package.ps1`) and GitHub Actions CI workflow (`.github/workflows/ci.yml`).
