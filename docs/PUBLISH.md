# Publish & Release Checklist

- **Proposed GitHub Repository Name:** `game-save`
- **License:** MIT (`LICENSE`)
- **CI:** `.github/workflows/ci.yml` (`dotnet build` + `dotnet test` on `windows-latest`)
- **Verification Before Publishing:**
  1. `dotnet test GameSave.sln -c Release` passes all unit & integration tests.
  2. `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Version 1.0.0 -SmokeTest` produces `releases/v1.0.0/GameSave-v1.0.0-win-x64-portable.zip` and `SHA256SUMS.txt` and passes the empty-directory self-check.
  3. Screenshots in `docs/screenshots/` are up to date (EN Dark + TR Light).
  4. No personal save paths, usernames, tokens, or `.db` runtime files are tracked in Git.
