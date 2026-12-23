# Contributing

1. Run `dotnet test -c Release` and `npm run test:ui` before every pull request. Warnings are errors.
2. `src/GameSave.Core` knows nothing of the page. Work with files goes through `Vault`, which does one thing after the other.
3. Never open a file of a game in a way that stops the game from writing, and never store a state that was not checked twice.
4. Something a user can act on is a `Problem` with a key. It needs a text in `en.json` **and** `tr.json`; tests compare them.
5. The page builds elements with `el()`. HTML from strings is not allowed; a test looks for it.
6. A change of the catalogue needs a new `user_version`, a migration and a test that starts with the old tables.
7. A fixed bug gets a test that failed before. Tests must not touch real saves or the folder of the user.
