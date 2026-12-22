# Contributing to GameSave

1. Fork the repository and create a feature branch from `main`.
2. Keep core backup/restore/hashing logic inside `src/GameSave.Core` so it remains UI-independent and unit-testable.
3. Run `dotnet test GameSave.sln -c Release` before opening a pull request.
4. Keep English (`en.json`) and Turkish (`tr.json`) locale keys 100% in sync.
5. Never add external cloud API calls, telemetry, or personal data to tests or sample vaults.
