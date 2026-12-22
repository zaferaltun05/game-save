# GameSave — User Guide

## Running Locally
```powershell
dotnet run --project src/GameSave.App/GameSave.App.csproj -- --port 43210
```
Open `http://127.0.0.1:43210` in your browser.

## Core Workflows
1. **Add a Game or Try Sample Vault:** Click **+ Add Game** to register any save directory, or click **Create Sample Vault** to test with an isolated sample folder inside the vault.
2. **Scan Local Launchers:** Click **Scan Local Launchers** to parse local Steam/Epic manifests offline (read-only).
3. **Manual Backup & Pinning:** Click **Backup Now** to create a deduplicated SHA-256 snapshot. Click **Pin** on important milestones so retention pruning never deletes them.
4. **Restore Preview & Safe Rollback:** Click **Restore Preview** on any snapshot to inspect `Add` / `Overwrite` / `Unchanged` files. Confirming automatically creates a `Pre-Restore` backup of your live save folder first.
5. **SHA-256 Integrity Audit & ZIP Export:** Click **Run SHA-256 Audit** to verify every stored blob, or **Export ZIP** on any snapshot to download a standalone archive.
