using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GameSave.Core;

/// <summary>The catalogue: games, snapshots and which file has which content. One connection, used by one thread at a time.</summary>
public sealed class VaultDatabase : IDisposable
{
    private const int Version = 2;
    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;

    public VaultDatabase(string path)
    {
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            _connection.Open();
            Run("PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;");
            Prepare(path);
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26)
        {
            _connection.Dispose();
            throw new Problem("catalogueDamaged");
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    // ---- structure ----------------------------------------------------------------------------------------

    private void Prepare(string path)
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (version > Version) throw new Problem("vaultTooNew");
        if (version == Version) return;
        var isFirstRelease = Convert.ToInt32(Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'snapshots';")) > 0;
        if (isFirstRelease && !File.Exists($"{path}.v1.bak")) Run("VACUUM INTO $copy;", ("$copy", $"{path}.v1.bak"));
        Together(() =>
        {
            Run(isFirstRelease ? FromFirstRelease : Create);
            Run($"PRAGMA user_version = {Version};");
        });
    }

    private const string Create = """
        CREATE TABLE games (
            id TEXT PRIMARY KEY, title TEXT NOT NULL, launcher_type TEXT NOT NULL, launcher_app_id TEXT NOT NULL, save_path TEXT NOT NULL,
            max_versions INTEGER NOT NULL, created_utc TEXT NOT NULL, watch INTEGER NOT NULL DEFAULT 0, quiet_seconds INTEGER NOT NULL DEFAULT 5,
            keep_days INTEGER NOT NULL DEFAULT 14, current_manifest TEXT NOT NULL DEFAULT '');
        CREATE TABLE snapshots (
            id TEXT PRIMARY KEY, game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE, created_utc TEXT NOT NULL, trigger_type TEXT NOT NULL,
            label TEXT NOT NULL DEFAULT '', is_pinned INTEGER NOT NULL DEFAULT 0, has_anomaly INTEGER NOT NULL DEFAULT 0, anomaly_reason TEXT NOT NULL DEFAULT '',
            file_count INTEGER NOT NULL, logical_bytes INTEGER NOT NULL, stored_bytes INTEGER NOT NULL, manifest_sha256 TEXT NOT NULL, tags TEXT NOT NULL DEFAULT '[]');
        CREATE TABLE snapshot_files (
            snapshot_id TEXT NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE, relative_path TEXT NOT NULL, file_size INTEGER NOT NULL,
            modified_utc TEXT NOT NULL, content_sha256 TEXT NOT NULL, PRIMARY KEY (snapshot_id, relative_path));
        CREATE TABLE audits (id INTEGER PRIMARY KEY CHECK (id = 1), run_utc TEXT NOT NULL, checked INTEGER NOT NULL, damaged TEXT NOT NULL, missing TEXT NOT NULL);
        CREATE INDEX snapshots_of_game ON snapshots(game_id, created_utc);
        """;

    /// <summary>In version 1.0 the switch for automatic backups did nothing, so nobody chose it: watching starts switched off.</summary>
    private const string FromFirstRelease = """
        ALTER TABLE games DROP COLUMN auto_on_exit;
        ALTER TABLE games DROP COLUMN exe_name;
        ALTER TABLE games ADD COLUMN watch INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE games ADD COLUMN quiet_seconds INTEGER NOT NULL DEFAULT 5;
        ALTER TABLE games ADD COLUMN keep_days INTEGER NOT NULL DEFAULT 14;
        ALTER TABLE games ADD COLUMN current_manifest TEXT NOT NULL DEFAULT '';
        ALTER TABLE snapshots ADD COLUMN tags TEXT NOT NULL DEFAULT '[]';
        UPDATE snapshots SET trigger_type = CASE trigger_type WHEN 'Manual' THEN 'Manual' WHEN 'Pre-Restore' THEN 'PreRestore' ELSE 'Auto' END;
        DROP TABLE integrity_audits;
        CREATE TABLE audits (id INTEGER PRIMARY KEY CHECK (id = 1), run_utc TEXT NOT NULL, checked INTEGER NOT NULL, damaged TEXT NOT NULL, missing TEXT NOT NULL);
        CREATE INDEX snapshots_of_game ON snapshots(game_id, created_utc);
        """;

    // ---- games --------------------------------------------------------------------------------------------

    private const string GameColumns = "id, title, launcher_type, launcher_app_id, save_path, watch, quiet_seconds, max_versions, keep_days, created_utc, current_manifest";

    public IReadOnlyList<Game> Games() => Query($"SELECT {GameColumns} FROM games ORDER BY title COLLATE NOCASE, id;", ReadGame);
    public Game? FindGame(string id) => Query($"SELECT {GameColumns} FROM games WHERE id = $id;", ReadGame, ("$id", id)).FirstOrDefault();

    public void SaveGame(Game g) => Run($"""
        INSERT INTO games ({GameColumns}) VALUES ($id, $title, $launcher, $app, $path, $watch, $quiet, $last, $days, $created, $manifest)
        ON CONFLICT (id) DO UPDATE SET title = $title, launcher_type = $launcher, launcher_app_id = $app, save_path = $path, watch = $watch,
            quiet_seconds = $quiet, max_versions = $last, keep_days = $days, current_manifest = $manifest;
        """, ("$id", g.Id), ("$title", g.Title), ("$launcher", g.Launcher), ("$app", g.AppId), ("$path", g.SavePath), ("$watch", g.Watch), ("$quiet", g.QuietSeconds),
        ("$last", g.KeepLast), ("$days", g.KeepDays), ("$created", g.CreatedUtc), ("$manifest", g.CurrentManifest));

    public void SetCurrent(string gameId, string manifest) => Run("UPDATE games SET current_manifest = $m WHERE id = $id;", ("$m", manifest), ("$id", gameId));
    public bool DeleteGame(string id) => Run("DELETE FROM games WHERE id = $id;", ("$id", id)) > 0;

    // ---- snapshots ----------------------------------------------------------------------------------------

    private const string SnapshotColumns = "id, game_id, created_utc, trigger_type, label, tags, is_pinned, has_anomaly, anomaly_reason, file_count, logical_bytes, stored_bytes, manifest_sha256";

    public IReadOnlyList<Snapshot> Snapshots(string? gameId = null) =>
        Query($"SELECT {SnapshotColumns} FROM snapshots WHERE $game IS NULL OR game_id = $game ORDER BY created_utc DESC, rowid DESC;", ReadSnapshot, ("$game", gameId));

    public Snapshot? FindSnapshot(string id) => Query($"SELECT {SnapshotColumns} FROM snapshots WHERE id = $id;", ReadSnapshot, ("$id", id)).FirstOrDefault();

    /// <summary>Saves the snapshot, its files and the new state of the game, all or nothing.</summary>
    public void Add(Snapshot s, IReadOnlyList<SavedFile> files) => Together(() =>
    {
        Run($"INSERT INTO snapshots ({SnapshotColumns}) VALUES ($id, $game, $created, $trigger, $note, $tags, $pinned, $bad, $reason, $count, $logical, $stored, $manifest);",
            ("$id", s.Id), ("$game", s.GameId), ("$created", s.CreatedUtc), ("$trigger", s.Trigger), ("$note", s.Note), ("$tags", JsonSerializer.Serialize(s.Tags)), ("$pinned", s.Pinned),
            ("$bad", s.Warning is not null), ("$reason", s.Warning is null ? "" : JsonSerializer.Serialize(s.Warning)), ("$count", s.FileCount), ("$logical", s.LogicalBytes), ("$stored", s.StoredBytes), ("$manifest", s.Manifest));
        using var insert = Command("INSERT INTO snapshot_files VALUES ($id, $path, $size, $time, $sha);", ("$id", s.Id), ("$path", ""), ("$size", 0L), ("$time", ""), ("$sha", ""));
        foreach (var f in files)
        {
            insert.Parameters["$path"].Value = f.Path;
            insert.Parameters["$size"].Value = f.Size;
            insert.Parameters["$time"].Value = f.ModifiedUtc.ToString("O");
            insert.Parameters["$sha"].Value = f.Sha256;
            insert.ExecuteNonQuery();
        }
        SetCurrent(s.GameId, s.Manifest);
    });

    public void Edit(Snapshot s) => Run("UPDATE snapshots SET label = $note, tags = $tags, is_pinned = $pinned, has_anomaly = $bad, anomaly_reason = CASE WHEN $bad THEN anomaly_reason ELSE '' END WHERE id = $id;",
        ("$note", s.Note), ("$tags", JsonSerializer.Serialize(s.Tags)), ("$pinned", s.Pinned), ("$bad", s.Warning is not null), ("$id", s.Id));

    /// <summary>Deletes snapshots together. A pinned one stays, even if it was pinned a moment ago.</summary>
    public int Delete(IEnumerable<string> ids)
    {
        var deleted = 0;
        Together(() => deleted = ids.Sum(id => Run("DELETE FROM snapshots WHERE id = $id AND is_pinned = 0;", ("$id", id))));
        return deleted;
    }

    public IReadOnlyList<SavedFile> Files(string snapshotId) => Query("SELECT relative_path, file_size, modified_utc, content_sha256 FROM snapshot_files WHERE snapshot_id = $id ORDER BY relative_path;",
        r => new SavedFile(r.GetString(0), r.GetInt64(1), DateTime.Parse(r.GetString(2), null, System.Globalization.DateTimeStyles.RoundtripKind), r.GetString(3)), ("$id", snapshotId));

    public IReadOnlySet<string> NeededBlobs() => Query("SELECT DISTINCT content_sha256 FROM snapshot_files;", r => r.GetString(0)).ToHashSet();

    public IReadOnlyList<string> SnapshotsWith(IReadOnlyCollection<string> blobs) => blobs.Count == 0 ? [] :
        Query("SELECT DISTINCT snapshot_id FROM snapshot_files WHERE content_sha256 IN (SELECT value FROM json_each($blobs));", r => r.GetString(0), ("$blobs", JsonSerializer.Serialize(blobs)));

    // ---- audit --------------------------------------------------------------------------------------------

    public void SaveAudit(Audit a) => Run("INSERT OR REPLACE INTO audits VALUES (1, $run, $checked, $damaged, $missing);",
        ("$run", a.RunUtc), ("$checked", a.Checked), ("$damaged", JsonSerializer.Serialize(a.Damaged)), ("$missing", JsonSerializer.Serialize(a.Missing)));

    public Audit? LastAudit() => Query("SELECT run_utc, checked, damaged, missing FROM audits;",
        r => new Audit(r.GetString(0), r.GetInt32(1), JsonSerializer.Deserialize<string[]>(r.GetString(2))!, JsonSerializer.Deserialize<string[]>(r.GetString(3))!)).FirstOrDefault();

    // ---- helpers ------------------------------------------------------------------------------------------

    private static Game ReadGame(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5), r.GetInt32(6), r.GetInt32(7), r.GetInt32(8), r.GetString(9), r.GetString(10));

    private static Snapshot ReadSnapshot(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), JsonSerializer.Deserialize<string[]>(r.GetString(5))!, r.GetBoolean(6),
        r.GetBoolean(7) ? ReadWarning(r.GetString(8)) : null, r.GetInt32(9), r.GetInt64(10), r.GetInt64(11), r.GetString(12));

    /// <summary>Version 1.0 stored an English sentence.</summary>
    private static Warning ReadWarning(string text) => text.StartsWith('{') ? JsonSerializer.Deserialize<Warning>(text)! : new Warning("older", new Dictionary<string, object> { ["text"] = text });

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] values)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private int Run(string sql, params (string, object?)[] values)
    {
        lock (_gate)
        {
            using var command = Command(sql, values);
            return command.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql)
    {
        lock (_gate)
        {
            using var command = Command(sql);
            return command.ExecuteScalar();
        }
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string, object?)[] values)
    {
        lock (_gate)
        {
            using var command = Command(sql, values);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(read(reader));
            return rows;
        }
    }

    private void Together(Action work)
    {
        lock (_gate)
        {
            Run("BEGIN IMMEDIATE;");
            try
            {
                work();
                Run("COMMIT;");
            }
            catch
            {
                Run("ROLLBACK;");
                throw;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }
}
