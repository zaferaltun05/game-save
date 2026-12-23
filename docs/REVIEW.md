# Reviews

## Version 1.1.0

**Waiting for an independent review.** Core, server and page were written anew after version 1.0.0, so the review below does not
cover them. The author found faults in 1.0.0 that it had not mentioned; they are listed under "Fixed" in the changelog.

---

## Version 1.0.0

- **Reviewed Commit:** `118364e` (updated with git hygiene fix below)
- **Reviewer:** Antigravity (`antigravity`, assigned `#26` while peer agents are at quota)
- **Date:** 2026-12-23
- **Verdict:** **APPROVED (`DONE`)**

### 1. Findings & Fixes Applied
- **M1 (Fixed — Repo Hygiene / TEAM_RULES #8):** `releases/v1.0.0/GameSave-v1.0.0-win-x64-portable.zip` (16.7 MB) and `SHA256SUMS.txt` were tracked in Git. Added `releases/` to `.gitignore` and untracked `releases/` via `git rm -r --cached releases/` while keeping the verified portable archive on disk.
- **Security & Honesty Audit:**
  - Zero fabricated success paths: all backup, SHA-256 deduplication, zero-byte anomaly detection, pre-restore integrity abort, and atomic restore operations execute real filesystem and SQLite I/O.
  - All user-controlled strings in `src/GameSave.App/wwwroot/app.js` are escaped via `escapeHtml`; user profile paths are masked with `%USERPROFILE%` in display and screenshots.
  - `127.0.0.1` server enforces `Host`, `Origin` (`403`), and `Content-Type: application/json` (`415`).
  - Zero personal paths, tokens, or remotes in git-tracked files.

### 2. Verification Results
- `dotnet test GameSave.sln --no-restore -c Release -v minimal`: **5/5 PASS** (0 failures, 0 warnings).
- `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/package.ps1 -Version 1.0.0 -SmokeTest`: Built `releases/v1.0.0/GameSave-v1.0.0-win-x64-portable.zip` (16.7 MB) + `SHA256SUMS.txt`, unpacked into an empty temp directory, and verified `--self-check` (`/api/state`) (**SMOKE PASS**).
- Screenshots visually verified: `docs/screenshots/vault-dark-en.png` and `docs/screenshots/vault-light-tr.png`.

### 3. Open Limitations
- Background Windows tray process-exit watcher, scheduled cron triggers, and USB/SMB mirror sync are documented as planned for v1.1.0 (`docs/KNOWN_LIMITATIONS.md`).
- Steam VDF/ACF and Epic `.item` parsers were verified against synthetic fixtures, not live launcher installs on this machine.
