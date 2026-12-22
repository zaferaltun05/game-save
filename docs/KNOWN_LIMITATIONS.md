# GameSave — Known Limitations

- **No Automatic Background Tray Watcher / Process Exit Hook Yet:** v1.0.0 focuses on reliable manual backups, pre-restore safety backups, anomaly detection, offline launcher discovery, and SHA-256 verification via the local web console. Background Windows tray process-exit polling and scheduled cron triggers are planned for v1.1.0.
- **No External USB / SMB Mirror Sync Yet:** v1.0.0 stores snapshots in a single local vault directory; secondary mirror sync is planned for a future release.
- **Live Launcher Testing:** Offline Steam VDF/ACF and Epic `.item` parsers were verified against synthetic manifest fixtures in automated unit tests, not against live Steam/Epic game installs on this machine.
- **Portable Package Runtime:** `GameSave-v1.0.0-win-x64-portable.zip` is framework-dependent on .NET 10 Runtime (keeping package size small and fast to verify).
