# User guide

## First steps

1. Start `GameSave.exe`. The page opens; the black window must stay open, because it does the work.
2. **Try an invented game** to look around. It has a folder of its own.
3. **Add game:** choose a known save folder or enter the path. **Find games** lists games of Steam and Epic on this computer.
   Choose only the folder with the saves, not the whole game.

If the folder is watched, the first backup is made at once.

## The coloured line

| Line | Meaning |
|---|---|
| Watching the folder | Everything is saved |
| Something changed, waiting … | The game may still be writing |
| … is still open in the game | The backup follows when the game closes the file. Some games do that only when they end |
| The save folder is not there | It is watched again as soon as it returns |
| No automatic backup | The reason is there; GameSave tries again |

## Milestones

**Back up now** makes a snapshot with a note and tags. **Pin** keeps an automatic one for ever. The search looks at notes and tags.

## Compare

**Changes** shows what a snapshot changed. **Compare** lets you choose any two states, also the folder now. Click a changed file to
look inside. Many games write binary files; then you see how many bytes are different.

## Restore

1. Close the game. Many games overwrite the folder when they end.
2. **Restore** shows which files are put back, replaced and removed.
3. After it the folder equals the snapshot. The state before is saved as "Before a restore", so you can return.

If the shop synchronises saves with a cloud, it may ask which version is right: choose the one on this computer.

## Suspicious snapshots

⚠ means that a save looks like after a crash. Restore the one before. If it is right, for example after starting a new game,
choose **This is right**; GameSave then compares with this state.

## Settings

- **Seconds of quiet:** higher if a game writes several files with pauses.
- **Automatic snapshots to keep** and **One per day:** GameSave says at once how many would be deleted.
- **Remove game** deletes its snapshots, also pinned ones. The save folder stays.

## Backups of the backups

Close GameSave and copy the folder `vault`, best to another disk. **Check backups** reads all contents and finds damage. **ZIP**
exports one snapshot, which any program can open.

## Update from version 1.0

Put the old folder `vault` next to the new program or name it with `--vault`. Then switch on watching in the settings of each game.
