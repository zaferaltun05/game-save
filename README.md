# GameSave — Cartridge Vault

> Local, versioned, corruption-proof game save backup and safe restore manager built with **C# / .NET 10**, **SQLite**, and a **SHA-256 content-addressed vault**.

Türkçe dokümantasyon: [README.tr.md](README.tr.md)

![GameSave Dark UI (English)](docs/screenshots/vault-dark-en.png)

## Why GameSave?
Cloud sync services frequently overwrite healthy saves with zero-byte or crash-corrupted files and rarely provide multi-version rollback or support for standalone/modded games. **GameSave** runs 100% locally with zero external launcher API calls:
- **Content-Addressed Deduplication:** Stores files in a gzip-compressed SHA-256 blob vault (`vault/blobs/<ab>/<sha256>.gz`) so unchanged files across snapshots consume zero extra bytes.
- **Corrupted-Save Anomaly Guard:** Compares each new snapshot against the last healthy snapshot and flags zero-byte truncations, >80% size collapses, or >50% missing file counts—without ever letting an anomaly snapshot evict healthy history during retention pruning.
- **Pre-Verified Atomic Safe Restore:** Before modifying the live save folder, GameSave verifies the SHA-256 of every required blob, previews the exact file diff (`Add` / `Overwrite` / `Unchanged`), takes an automatic `Pre-Restore` safety backup of the live folder, and restores atomically.
- **Offline Launcher Discovery:** Read-only local parser for Steam (`libraryfolders.vdf`, `appmanifest_*.acf`) and Epic Games (`Manifests/*.item`) plus bundled offline save-location templates.
- **ZIP Export & Vault Integrity Audit:** Export any snapshot as a verified `.zip` archive and audit every blob in the vault on demand.
- **Bilingual & Dual Theme:** English (default) and Turkish (`EN` / `TR`), Dark and Light themes.

![GameSave Light UI (Turkish)](docs/screenshots/vault-light-tr.png)

## Tech Stack
- **Core & App:** C# / .NET 10 (`net10.0`)
- **Database:** SQLite (`Microsoft.Data.Sqlite`, WAL mode)
- **Compression & Hashing:** `System.IO.Compression` (GZip & ZIP), `System.Security.Cryptography.SHA256`
- **UI:** Local hardened `127.0.0.1` web UI (`Origin`, `Host`, and `Content-Type` enforcement)
- **Testing:** xUnit (`dotnet test`)

## Quick Start
```powershell
dotnet build GameSave.sln -c Release
dotnet test GameSave.sln -c Release
dotnet run --project src/GameSave.App/GameSave.App.csproj -- --port 43210
```
To explore with an isolated sample save folder (never touches real games):
```powershell
dotnet run --project src/GameSave.App/GameSave.App.csproj -- --port 43210 --seed-sample
```

## Packaging & Verification
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Version 1.0.0 -SmokeTest
```

## Documentation
- [Architecture](docs/ARCHITECTURE.md)
- [User Guide](docs/USER_GUIDE.md)
- [Known Limitations](docs/KNOWN_LIMITATIONS.md)
- [Publish Checklist](docs/PUBLISH.md)
- [Security Policy](SECURITY.md)
- [Contributing](CONTRIBUTING.md)
- [Changelog](CHANGELOG.md)
- [Third-Party Notices](THIRD_PARTY_NOTICES.md)

## License
[MIT](LICENSE)
