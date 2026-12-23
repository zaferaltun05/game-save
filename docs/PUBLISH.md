# Publishing

Nothing has been published. This page prepares it for the owner of the repository.

- **Name:** `game-save`
- **Description (EN):** Backs up game saves by itself once the game has finished writing; milestones, differences and restores that survive a power loss.
- **Description (TR):** Oyun yazmayı bitirince kayıtları kendiliğinden yedekler; dönüm noktaları, sürüm farkı ve kesintiye dayanıklı geri yükleme.
- **Topics:** `game-saves` `backup` `dotnet` `csharp` `sqlite` `filesystemwatcher` `deduplication` `windows` `local-first`

## Before the first release

1. An independent review of version 1.1.0 in `docs/REVIEW.md`.
2. `dotnet test -c Release`, `npm ci`, `npm run test:ui`, `scripts/package.ps1 -SmokeTest`.
3. After the push: wait for the CI, which will be its first run.
4. Turn on private vulnerability reporting; `SECURITY.md` refers to it.
5. Attach the ZIP and `SHA256SUMS.txt` from `releases/v1.1.0/`. The program is not signed, so Windows will warn at the first start.
