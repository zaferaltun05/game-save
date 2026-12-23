# Architecture

```text
browser ── HTTP, 127.0.0.1 only ──► LocalWebServer ──► Vault ──► VaultDatabase   gamesave.db (SQLite)
                                          │             ▲  ├───► BlobStore        blobs/ab/ab….gz
game ── writes ──► save folder ──► Sentry ─┴─────────────┘  └───► Restorer        save folder
```

| Part | Job |
|---|---|
| `Vault` | All operations. Work on files runs one after the other, so cleaning up cannot delete a content that a backup is about to reuse |
| `SaveFolder` | Lists, reads and checks a save folder; decides which folders are allowed |
| `Sentry` | One `FileSystemWatcher` and one loop per game |
| `BlobStore` | Contents by SHA-256, written to a temporary file, flushed, then renamed |
| `Restorer` | Replaces files with a journal |
| `Retention`, `Health`, `Differ`, `QuietPeriod` | Pure decisions without files or clock |
| `VaultDatabase` | Catalogue and migration |
| `LocalWebServer` | Page and API. The page asks once a second; without a change the answer is an empty 204 |

## How a half-written save is avoided

An event only says that something happened. After it the sentry waits for a quiet period (5 seconds unless changed; at most
5 minutes in total, so a game that writes all the time is saved too). Then `SaveFolder.Take`:

1. lists all files with size and time, and opens each for a moment in a way that fails if somebody has it open for writing;
2. reads all files. This way of opening lets the game write, so it is never blocked;
3. repeats step 1. Any difference, or an open file, and the attempt is thrown away together with its new contents.

A failed attempt is repeated after 1, 2, 4 … quiet periods, at most 30 seconds. The page names the file. If the content equals
the last known state, no snapshot is made; so a restore is not taken for progress.

The check in step 1 holds a file for a moment. A game that opens it for writing in exactly this moment gets a sharing error, as
it does with virus scanners and cloud programs.

## How a restore stays whole

1. Every content is checked. The folder is read; if the vault does not know its state, a safety snapshot is made. It does not
   start the retention, because that could delete the snapshot being restored.
2. New files are prepared in a hidden folder inside the save folder, so that every later step is only a rename.
3. A journal with names and hashes is written. Replaced and removed files are moved aside, then the new ones into place.
4. Deleting the journal is the moment from which the new state counts.

If a step fails, everything is moved back. If the program ends, the next start, or the next backup of this game, does it. A
file that the game has written since then has another hash than the journal says and is left alone. Tests stop a restore before
each of its steps, once with an error and once with a copy of the disk at this moment.

## Retention

Never deleted: pinned snapshots, those made by hand, the newest healthy one and the one that equals the folder now. Of the others
stay the newest *n* and the last of each of the past *d* days in local time. Suspicious snapshots are counted on their own (5).

## Catalogue

`PRAGMA user_version` is 2. Version 1.0 had none; its tables are changed in one transaction after `VACUUM INTO` has made a copy.
A newer version is refused without a change. `.lock` keeps a second program out.

## API

`GET /api/state[?since=]`, `GET /api/compare?from=&to=`, `GET /api/compare/file?from=&to=&path=`, `GET /api/snapshots/{id}/zip`,
`GET /api/games/{id}/retention?keepLast=&keepDays=`, `POST /api/games[/{id}]`, `POST /api/games/{id}/backup`,
`POST /api/snapshots/{id}[/restore]`, `POST /api/audit|discover|sample`, `DELETE /api/games/{id}`, `DELETE /api/snapshots/{id}`.
Every request needs the key of this start in `X-GameSave-Key`; only the ZIP takes it as `?key=`. `to` may be `now`. Errors look like `{"error": "busy", "values": {"file": "slot1.sav"}}`.
