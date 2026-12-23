# Publishing

Published at <https://github.com/zaferaltun05/game-save>. First release: [v1.1.0](https://github.com/zaferaltun05/game-save/releases/tag/v1.1.0). Current: [v1.1.1](https://github.com/zaferaltun05/game-save/releases/tag/v1.1.1).

- **Name:** `game-save`
- **Description (EN):** Backs up game saves by itself once the game has finished writing; milestones, differences and restores that survive a power loss.
- **Description (TR):** Oyun yazmayı bitirince kayıtları kendiliğinden yedekler; dönüm noktaları, sürüm farkı ve kesintiye dayanıklı geri yükleme.
- **Topics:** `game-saves` `backup` `dotnet` `csharp` `sqlite` `filesystemwatcher` `deduplication` `windows` `local-first`

## For each release

1. `dotnet test -c Release`, `npm ci`, `npm run test:ui`, `scripts/package.ps1 -SmokeTest`; wait for the CI.
2. Attach the ZIP and `SHA256SUMS.txt` from `releases/v<version>/`. The program is not signed, so Windows will warn at the first start.
