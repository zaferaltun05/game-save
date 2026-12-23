<p align="center"><img src="assets/logo.svg" alt="GameSave logo" width="96" height="96"></p>

# GameSave

Backs up your game saves by itself, on your own computer. It waits until the game has finished writing, keeps milestones for
ever, shows what is different between two saves and puts an old one back completely or not at all.

[Türkçe](README.tr.md) · [User guide](docs/USER_GUIDE.md) · [Architecture](docs/ARCHITECTURE.md) · [Limitations](docs/KNOWN_LIMITATIONS.md) · [Security](SECURITY.md) · [Changelog](CHANGELOG.md)

![Snapshots of a game with a recognised crash](docs/screenshots/vault-dark-en.png)

## What it does

- **Watches the save folder.** After a change it waits for a moment of quiet. If the game still has a file open for writing,
  or if anything changes while it is read, the attempt is thrown away and made again. A half-written state is never stored.
- **Does not disturb the game.** Files are read in a way that lets the game write, rename and delete them meanwhile.
- **Keeps what matters.** Pinned snapshots and those made by hand are never deleted automatically. Of the automatic ones stay
  the last *n*, and one per day for some days. Before you accept smaller limits, you see how many would go.
- **Notes and tags** for milestones, with search.
- **Shows differences** between two snapshots or a snapshot and the folder now: added, deleted, changed and renamed files, and
  for text files the changed lines.
- **Restores all or nothing.** You see first what would happen. All contents are checked, a state that is not saved yet is saved,
  and if anything fails in the middle, even the power, the old state comes back.
- **Recognises damaged saves:** emptied files, files full of zero bytes, sudden shrinking, missing files. They are marked and
  never push out healthy snapshots.
- **Stores every content once,** compressed and named by its SHA-256. Damaged contents are found and, if the same file still
  exists, repaired by the next backup.
- **Finds games** of Steam and Epic from their local files, and knows the save folders of eight games.
- English and Turkish, dark and light.

| Difference between two snapshots | Before a restore | Turkish, light |
|---|---|---|
| ![Difference](docs/screenshots/compare-dark-tr.png) | ![Restore](docs/screenshots/restore-light-en.png) | ![Turkish](docs/screenshots/vault-light-tr.png) |

## Start

**Package (Windows, 64 bit):** download the ZIP from the [releases page](https://github.com/zaferaltun05/game-save/releases),
compare it with `SHA256SUMS.txt`, unpack it and start `GameSave.exe`. It is not code-signed, so SmartScreen may show a warning. Nothing has to be installed. The page opens in
your browser, only with the link that GameSave shows in its window; keep the black window open, because GameSave watches only while it runs. Backups lie in the folder
`vault` next to the program.

**Source:** with the .NET 10 SDK

```powershell
dotnet run --project src/GameSave.App -c Release
```

`--help` lists the options, for example `--vault D:\Backups` or `--port 0`.

## Development

```powershell
dotnet test -c Release                      # 117 tests
npm ci                                      # only for the interface check
dotnet build -c Release; npm run test:ui    # 17 checks in a real Chrome; BROWSER_CHANNEL=msedge for Edge
powershell -File scripts/package.ps1 -SmokeTest
```

C# on .NET 10, SQLite, and a page without a framework. The only package in the program is Microsoft.Data.Sqlite.

## How it was made

GameSave was developed with AI coding agents (Claude Code and Antigravity) under human direction. The review notes are in [docs/REVIEW.md](docs/REVIEW.md).

## Licence

[MIT](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)
