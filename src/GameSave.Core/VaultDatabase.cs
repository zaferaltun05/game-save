using Microsoft.Data.Sqlite;

namespace GameSave.Core;

public sealed class VaultDatabase : IDisposable
{
    public string DbPath { get; }
    private readonly SqliteConnection _conn;

    public VaultDatabase(string dbPath)
    {
        DbPath = Path.GetFullPath(dbPath);
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);

        _conn = new SqliteConnection($"Data Source={DbPath};Pooling=False");
        _conn.Open();

        using var pragma = _conn.CreateCommand();
        pragma.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            """;
        pragma.ExecuteNonQuery();

        InitSchema();
    }

    private void InitSchema()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS games (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                launcher_type TEXT NOT NULL,
                launcher_app_id TEXT NOT NULL,
                exe_name TEXT NOT NULL,
                save_path TEXT NOT NULL,
                auto_on_exit INTEGER NOT NULL DEFAULT 1,
                max_versions INTEGER NOT NULL DEFAULT 20,
                created_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS snapshots (
                id TEXT PRIMARY KEY,
                game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                created_utc TEXT NOT NULL,
                trigger_type TEXT NOT NULL,
                label TEXT NOT NULL DEFAULT '',
                is_pinned INTEGER NOT NULL DEFAULT 0,
                has_anomaly INTEGER NOT NULL DEFAULT 0,
                anomaly_reason TEXT NOT NULL DEFAULT '',
                file_count INTEGER NOT NULL,
                logical_bytes INTEGER NOT NULL,
                stored_bytes INTEGER NOT NULL,
                manifest_sha256 TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS snapshot_files (
                snapshot_id TEXT NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE,
                relative_path TEXT NOT NULL,
                file_size INTEGER NOT NULL,
                modified_utc TEXT NOT NULL,
                content_sha256 TEXT NOT NULL,
                PRIMARY KEY (snapshot_id, relative_path)
            );

            CREATE TABLE IF NOT EXISTS integrity_audits (
                id TEXT PRIMARY KEY,
                run_utc TEXT NOT NULL,
                blobs_checked INTEGER NOT NULL,
                blobs_corrupt INTEGER NOT NULL,
                corrupt_hashes_json TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public GameProfile AddGame(
        string title,
        string launcherType,
        string launcherAppId,
        string exeName,
        string savePath,
        bool autoOnExit = true,
        int maxVersions = 20)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Game title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(savePath))
            throw new ArgumentException("Save path is required.", nameof(savePath));

        var profile = new GameProfile(
            Id: $"game-{Guid.NewGuid():N}"[..13],
            Title: title.Trim(),
            LauncherType: string.IsNullOrWhiteSpace(launcherType) ? "Standalone" : launcherType.Trim(),
            LauncherAppId: launcherAppId?.Trim() ?? "",
            ExeName: exeName?.Trim() ?? "",
            SavePath: Path.GetFullPath(savePath.Trim()),
            AutoOnExit: autoOnExit,
            MaxVersions: Math.Clamp(maxVersions, 1, 200),
            CreatedUtc: DateTime.UtcNow.ToString("O"));

        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO games (id, title, launcher_type, launcher_app_id, exe_name, save_path, auto_on_exit, max_versions, created_utc)
            VALUES ($id, $title, $launcher, $appid, $exe, $path, $auto, $maxv, $created);
            """;
        cmd.Parameters.AddWithValue("$id", profile.Id);
        cmd.Parameters.AddWithValue("$title", profile.Title);
        cmd.Parameters.AddWithValue("$launcher", profile.LauncherType);
        cmd.Parameters.AddWithValue("$appid", profile.LauncherAppId);
        cmd.Parameters.AddWithValue("$exe", profile.ExeName);
        cmd.Parameters.AddWithValue("$path", profile.SavePath);
        cmd.Parameters.AddWithValue("$auto", profile.AutoOnExit ? 1 : 0);
        cmd.Parameters.AddWithValue("$maxv", profile.MaxVersions);
        cmd.Parameters.AddWithValue("$created", profile.CreatedUtc);
        cmd.ExecuteNonQuery();
        return profile;
    }

    public bool DeleteGame(string gameId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "DELETE FROM games WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", gameId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public GameProfile? GetGame(string gameId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, title, launcher_type, launcher_app_id, exe_name, save_path, auto_on_exit, max_versions, created_utc FROM games WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", gameId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadGame(r) : null;
    }

    public IReadOnlyList<GameProfile> ListGames()
    {
        var list = new List<GameProfile>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, title, launcher_type, launcher_app_id, exe_name, save_path, auto_on_exit, max_versions, created_utc FROM games ORDER BY created_utc ASC;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadGame(r));
        return list;
    }

    public void InsertSnapshot(SnapshotRecord snapshot, IReadOnlyList<SnapshotFileEntry> files)
    {
        using var tx = _conn.BeginTransaction();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO snapshots (id, game_id, created_utc, trigger_type, label, is_pinned, has_anomaly, anomaly_reason, file_count, logical_bytes, stored_bytes, manifest_sha256)
                VALUES ($id, $gid, $created, $trigger, $label, $pin, $anom, $reason, $fc, $lb, $sb, $msha);
                """;
            cmd.Parameters.AddWithValue("$id", snapshot.Id);
            cmd.Parameters.AddWithValue("$gid", snapshot.GameId);
            cmd.Parameters.AddWithValue("$created", snapshot.CreatedUtc);
            cmd.Parameters.AddWithValue("$trigger", snapshot.TriggerType);
            cmd.Parameters.AddWithValue("$label", snapshot.Label);
            cmd.Parameters.AddWithValue("$pin", snapshot.IsPinned ? 1 : 0);
            cmd.Parameters.AddWithValue("$anom", snapshot.HasAnomaly ? 1 : 0);
            cmd.Parameters.AddWithValue("$reason", snapshot.AnomalyReason);
            cmd.Parameters.AddWithValue("$fc", snapshot.FileCount);
            cmd.Parameters.AddWithValue("$lb", snapshot.LogicalBytes);
            cmd.Parameters.AddWithValue("$sb", snapshot.StoredBytes);
            cmd.Parameters.AddWithValue("$msha", snapshot.ManifestSha256);
            cmd.ExecuteNonQuery();
        }

        foreach (var f in files)
        {
            using var fcmd = _conn.CreateCommand();
            fcmd.Transaction = tx;
            fcmd.CommandText = """
                INSERT INTO snapshot_files (snapshot_id, relative_path, file_size, modified_utc, content_sha256)
                VALUES ($sid, $rp, $sz, $mod, $sha);
                """;
            fcmd.Parameters.AddWithValue("$sid", f.SnapshotId);
            fcmd.Parameters.AddWithValue("$rp", f.RelativePath);
            fcmd.Parameters.AddWithValue("$sz", f.FileSize);
            fcmd.Parameters.AddWithValue("$mod", f.ModifiedUtc);
            fcmd.Parameters.AddWithValue("$sha", f.ContentSha256);
            fcmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public SnapshotRecord? GetSnapshot(string snapshotId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, game_id, created_utc, trigger_type, label, is_pinned, has_anomaly, anomaly_reason, file_count, logical_bytes, stored_bytes, manifest_sha256 FROM snapshots WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", snapshotId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadSnapshot(r) : null;
    }

    public IReadOnlyList<SnapshotRecord> ListSnapshots(string? gameId = null)
    {
        var list = new List<SnapshotRecord>();
        using var cmd = _conn.CreateCommand();
        if (string.IsNullOrWhiteSpace(gameId))
        {
            cmd.CommandText = "SELECT id, game_id, created_utc, trigger_type, label, is_pinned, has_anomaly, anomaly_reason, file_count, logical_bytes, stored_bytes, manifest_sha256 FROM snapshots ORDER BY created_utc DESC;";
        }
        else
        {
            cmd.CommandText = "SELECT id, game_id, created_utc, trigger_type, label, is_pinned, has_anomaly, anomaly_reason, file_count, logical_bytes, stored_bytes, manifest_sha256 FROM snapshots WHERE game_id = $gid ORDER BY created_utc DESC;";
            cmd.Parameters.AddWithValue("$gid", gameId);
        }
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(ReadSnapshot(r));
        return list;
    }

    public IReadOnlyList<SnapshotFileEntry> GetSnapshotFiles(string snapshotId)
    {
        var list = new List<SnapshotFileEntry>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT snapshot_id, relative_path, file_size, modified_utc, content_sha256 FROM snapshot_files WHERE snapshot_id = $sid ORDER BY relative_path ASC;";
        cmd.Parameters.AddWithValue("$sid", snapshotId);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SnapshotFileEntry(
                r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetString(3), r.GetString(4)));
        }
        return list;
    }

    public SnapshotRecord? TogglePin(string snapshotId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE snapshots SET is_pinned = CASE WHEN is_pinned = 1 THEN 0 ELSE 1 END WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", snapshotId);
        if (cmd.ExecuteNonQuery() == 0) return null;
        return GetSnapshot(snapshotId);
    }

    public void DeleteSnapshot(string snapshotId)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "DELETE FROM snapshots WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", snapshotId);
        cmd.ExecuteNonQuery();
    }

    public HashSet<string> GetAllReferencedHashes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT content_sha256 FROM snapshot_files;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    public void RecordAudit(IntegrityAuditResult audit)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO integrity_audits (id, run_utc, blobs_checked, blobs_corrupt, corrupt_hashes_json)
            VALUES ($id, $run, $checked, $corrupt, $json);
            """;
        cmd.Parameters.AddWithValue("$id", audit.Id);
        cmd.Parameters.AddWithValue("$run", audit.RunUtc);
        cmd.Parameters.AddWithValue("$checked", audit.BlobsChecked);
        cmd.Parameters.AddWithValue("$corrupt", audit.BlobsCorrupt);
        cmd.Parameters.AddWithValue("$json", System.Text.Json.JsonSerializer.Serialize(audit.CorruptHashes));
        cmd.ExecuteNonQuery();
    }

    public IntegrityAuditResult? GetLatestAudit()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, run_utc, blobs_checked, blobs_corrupt, corrupt_hashes_json FROM integrity_audits ORDER BY run_utc DESC LIMIT 1;";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        var hashes = System.Text.Json.JsonSerializer.Deserialize<List<string>>(r.GetString(4)) ?? [];
        return new IntegrityAuditResult(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), hashes);
    }

    private static GameProfile ReadGame(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.GetString(4), r.GetString(5), r.GetInt32(6) != 0, r.GetInt32(7), r.GetString(8));

    private static SnapshotRecord ReadSnapshot(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.GetString(4), r.GetInt32(5) != 0, r.GetInt32(6) != 0, r.GetString(7),
        r.GetInt32(8), r.GetInt64(9), r.GetInt64(10), r.GetString(11));

    public void Dispose()
    {
        _conn.Dispose();
    }
}
