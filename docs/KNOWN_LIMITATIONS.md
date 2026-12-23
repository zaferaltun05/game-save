# Known limitations

**By design**

- GameSave watches only while it runs. It does not start with Windows and has no icon next to the clock.
- If a game keeps its save open for writing all the time, the backup follows only when it ends.
- A save is consistent if its files do not change during the quiet period and the reading. If a game pauses longer than that
  between two files that belong together, both states are saved, the first one incomplete. A longer quiet period helps.
- The backup is on the same disk as long as you do not choose another one with `--vault`. It is not encrypted.
- At most 20,000 files and 5 GB per game. Network folders are refused. Links inside the folder are not followed and not saved.
- Attributes and rights of files are not saved, only name, content and time.
- Saves in the registry or in the cloud of a shop are not reached.
- Of the eight known save folders none was checked with the real game.

**Not tested**

- Real games, and real installations of Steam and Epic: the watcher was tested with programs that write, hold and rename files,
  the search with invented files.
- A real power loss. It is simulated with the state of the folder before each step.
- Windows 10, Windows on ARM, other systems than Windows, Firefox and Safari, screen readers.
- The CI workflow has not run yet, because the project was never pushed.
