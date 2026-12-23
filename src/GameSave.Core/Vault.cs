using System.IO.Compression;

namespace GameSave.Core;

/// <summary>
/// Everything that can be done with saves. Work on files is done one after the other, so that cleaning up can never delete a blob
/// that another backup has just decided to reuse. Waiting for a busy game happens outside of this queue.
/// </summary>
public sealed class Vault : IDisposable
{
    public const int LongestNote = 500;
    public const int MostTags = 8;
    public const int LongestTag = 24;
    private static readonly string[] Launchers = ["Steam", "Epic", "GOG", "Standalone"];

    private readonly SemaphoreSlim _queue = new(1, 1);
    private readonly FileStream _lock;
    private readonly VaultDatabase _db;
    private readonly BlobStore _blobs;
    private readonly TimeProvider _clock;
    private string _lastTime = "";
    private VaultStats? _stats;

    public string Root { get; }
    public string Samples { get; }

    /// <summary>Raised after anything visible has changed.</summary>
    public event Action? Changed;

    public Vault(string root, TimeProvider? clock = null)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Samples = Path.Combine(Root, "samples");
        _clock = clock ?? TimeProvider.System;
        Directory.CreateDirectory(Root);
        try
        {
            _lock = new FileStream(Path.Combine(Root, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e) when (SaveFolder.IsBusy(e))
        {
            throw new Problem("vaultInUse");
        }
        try
        {
            foreach (var file in Directory.EnumerateFiles(Root, "export-*.tmp")) File.Delete(file); // left over after a power loss
            _blobs = new BlobStore(Path.Combine(Root, "blobs"));
            _db = new VaultDatabase(Path.Combine(Root, "gamesave.db"));
        }
        catch
        {
            _lock.Dispose();
            throw;
        }
    }

    // ---- games --------------------------------------------------------------------------------------------

    public IReadOnlyList<Game> Games() => _db.Games();
    public Game Game(string id) => _db.FindGame(id) ?? throw new Problem("notFound");

    public Game AddGame(GameInput input) => Queued(() =>
    {
        var game = Read(input, new Game($"game-{Guid.NewGuid():N}"[..17], "", "", "", "", false, 0, 0, 0, Now(), ""));
        _db.SaveGame(game);
        return game;
    });

    /// <summary>Changes the rules. Smaller limits take effect at once.</summary>
    public Game UpdateGame(string id, GameInput input) => Queued(() =>
    {
        var old = Game(id);
        var game = Read(input, old);
        if (!string.Equals(game.SavePath, old.SavePath, StringComparison.OrdinalIgnoreCase)) game = game with { CurrentManifest = "" };
        _db.SaveGame(game);
        Prune(game);
        return game;
    });

    /// <summary>Forgets a game with all its snapshots. The save folder itself is not touched.</summary>
    public void DeleteGame(string id) => Queued(() =>
    {
        if (!_db.DeleteGame(id)) throw new Problem("notFound");
        return _blobs.Collect(_db.NeededBlobs());
    });

    private Game Read(GameInput input, Game game)
    {
        var title = OneLine(input.Title, 120);
        if (title.Length == 0) throw new Problem("titleNeeded");
        var path = SaveFolder.Check(input.SavePath, Root, Samples);
        if (_db.Games().FirstOrDefault(g => g.Id != game.Id && (SaveFolder.Contains(g.SavePath, path) || SaveFolder.Contains(path, g.SavePath))) is { } other) throw new Problem("pathUsed", ("title", other.Title));
        if (input.QuietSeconds is < 1 or > 600) throw new Problem("badNumber", ("field", "quietSeconds"), ("low", 1), ("high", 600));
        if (input.KeepLast is < 1 or > 500) throw new Problem("badNumber", ("field", "keepLast"), ("low", 1), ("high", 500));
        if (input.KeepDays is < 0 or > 365) throw new Problem("badNumber", ("field", "keepDays"), ("low", 0), ("high", 365));
        return game with
        {
            Title = title, Launcher = Launchers.Contains(input.Launcher) ? input.Launcher : "Standalone", AppId = OneLine(input.AppId, 60), SavePath = path,
            Watch = input.Watch, QuietSeconds = input.QuietSeconds, KeepLast = input.KeepLast, KeepDays = input.KeepDays,
        };
    }

    // ---- snapshots ----------------------------------------------------------------------------------------

    public IReadOnlyList<Snapshot> Snapshots(string? gameId = null) => _db.Snapshots(gameId);
    public Snapshot Snapshot(string id) => _db.FindSnapshot(id) ?? throw new Problem("notFound");
    public IReadOnlyList<SavedFile> Files(string snapshotId) => _db.Files(Snapshot(snapshotId).Id);

    /// <summary>A backup that a person asked for. It waits a moment if the game is just writing.</summary>
    public async Task<Snapshot> BackupAsync(string gameId, string note = "", IEnumerable<string>? tags = null, bool pinned = false, TimeSpan? patience = null, CancellationToken stop = default)
    {
        var (text, labels) = (ReadNote(note), ReadTags(tags));
        var end = _clock.GetTimestamp() + (long)((patience ?? TimeSpan.FromSeconds(10)).TotalSeconds * _clock.TimestampFrequency);
        while (true)
        {
            try
            {
                return await QueuedAsync(() => Save(Game(gameId), Triggers.Manual, text, labels, pinned, stop), stop);
            }
            catch (BusyProblem) when (_clock.GetTimestamp() < end)
            {
                await Task.Delay(250, stop);
            }
        }
    }

    /// <summary>A backup that the watcher asks for. Returns null if the folder is as the vault already knows it.</summary>
    public Task<Snapshot?> BackupIfChangedAsync(string gameId, CancellationToken stop = default) => QueuedAsync(() =>
    {
        var game = Game(gameId);
        MakeWhole(game);
        if (game.CurrentManifest.Length > 0)
        {
            var look = SaveFolder.Look(game.SavePath, stop);
            if (look.Count > 0 && SaveFolder.ManifestOf(look) == game.CurrentManifest) return null;
        }
        return Save(game, Triggers.Auto, "", [], false, stop);
    }, stop);

    private Snapshot Save(Game game, string trigger, string note, IReadOnlyList<string> tags, bool pinned, CancellationToken stop)
    {
        MakeWhole(game);
        if (!Directory.Exists(game.SavePath)) throw new Problem("folderMissing");
        var capture = SaveFolder.Take(game.SavePath, _blobs, stop);
        try
        {
            // Compare with the state the game went on from. After a restore that is not the newest snapshot.
            var healthy = _db.Snapshots(game.Id).Where(s => s.Warning is null).OrderByDescending(s => s.Manifest == game.CurrentManifest).FirstOrDefault();
            var warning = Health.Check(capture.Files, capture.Blank, healthy is null ? null : _db.Files(healthy.Id));
            var snapshot = new Snapshot($"snap-{_clock.GetUtcNow():yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..32], game.Id, Now(), trigger, note, tags, pinned, warning,
                capture.Files.Count, capture.Files.Sum(f => f.Size), capture.NewBytes, SaveFolder.ManifestOf(capture.Files));
            _db.Add(snapshot, capture.Files);
            Healed(capture.Healed);
            // Not after a safety snapshot: the one that is about to be restored could be the next to go.
            if (trigger != Triggers.PreRestore) Prune(game with { CurrentManifest = snapshot.Manifest });
            return snapshot;
        }
        catch
        {
            // The catalogue did not accept the snapshot, so its new blobs belong to nobody.
            var needed = _db.NeededBlobs();
            foreach (var sha in capture.NewBlobs.Where(sha => !needed.Contains(sha))) _blobs.Delete(sha);
            throw;
        }
    }

    /// <summary>Changes what a person may change. Null leaves a value as it is.</summary>
    public Snapshot EditSnapshot(string id, string? note = null, IEnumerable<string>? tags = null, bool? pinned = null, bool confirmHealthy = false) => Queued(() =>
    {
        var old = Snapshot(id);
        var next = old with { Note = note is null ? old.Note : ReadNote(note), Tags = tags is null ? old.Tags : ReadTags(tags), Pinned = pinned ?? old.Pinned, Warning = confirmHealthy ? null : old.Warning };
        _db.Edit(next);
        return next;
    });

    public void DeleteSnapshot(string id) => Queued(() =>
    {
        if (Snapshot(id).Pinned) throw new Problem("pinned");
        _db.Delete([id]);
        return _blobs.Collect(_db.NeededBlobs());
    });

    /// <summary>What other limits would delete right now, to be shown before somebody accepts them.</summary>
    public int WouldPrune(string gameId, int keepLast, int keepDays) =>
        Retention.Choose(_db.Snapshots(gameId), keepLast, keepDays, _clock.GetUtcNow().UtcDateTime, Game(gameId).CurrentManifest).Count;

    private void Prune(Game game)
    {
        var old = Retention.Choose(_db.Snapshots(game.Id), game.KeepLast, game.KeepDays, _clock.GetUtcNow().UtcDateTime, game.CurrentManifest);
        if (old.Count > 0 && _db.Delete(old.Select(s => s.Id)) > 0) _blobs.Collect(_db.NeededBlobs());
    }

    // ---- comparing and restoring --------------------------------------------------------------------------

    /// <summary>Compares two snapshots of a game, or one with the folder now if <paramref name="to"/> is null.</summary>
    public Comparison Compare(string from, string? to, CancellationToken stop = default)
    {
        var (a, b) = Pair(from, to);
        return Differ.Compare(_db.Files(a.Id), b is null ? SaveFolder.Look(Game(a.GameId).SavePath, stop) : _db.Files(b.Id));
    }

    public Task<FileComparison> CompareFileAsync(string from, string? to, string path, CancellationToken stop = default) => QueuedAsync(() =>
    {
        var (a, b) = Pair(from, to);
        var old = Content(_db.Files(a.Id), path);
        if (b is not null) return Differ.CompareContent(path, old, Content(_db.Files(b.Id), path));
        var full = SaveFolder.Inside(Game(a.GameId).SavePath, path);
        if (!File.Exists(full)) return Differ.CompareContent(path, old, []);
        using var live = SaveFolder.OpenShared(full, path);
        if (live.Length > MostToCompare) throw new Problem("fileTooLarge", ("megabytes", MostToCompare >> 20));
        using var memory = new MemoryStream();
        live.CopyTo(memory);
        return Differ.CompareContent(path, old, memory.ToArray());
    }, stop, silent: true);

    private const long MostToCompare = 64L << 20;

    private byte[] Content(IReadOnlyList<SavedFile> files, string path)
    {
        var file = files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
        if (file is null) return [];
        return file.Size > MostToCompare ? throw new Problem("fileTooLarge", ("megabytes", MostToCompare >> 20)) : _blobs.Read(file.Sha256);
    }

    private (Snapshot, Snapshot?) Pair(string from, string? to)
    {
        var a = Snapshot(from);
        var b = to is null ? null : Snapshot(to);
        return b is not null && b.GameId != a.GameId ? throw new Problem("otherGame") : (a, b);
    }

    /// <summary>
    /// Puts a snapshot back. If the folder has a state that the vault does not know yet, it is saved first.
    /// With <paramref name="keepExtra"/> files that the snapshot does not have stay; otherwise the folder becomes exactly the same.
    /// </summary>
    public Task<RestoreResult> RestoreAsync(string id, bool keepExtra = false, CancellationToken stop = default) => QueuedAsync(() =>
    {
        var snapshot = Snapshot(id);
        var game = Game(snapshot.GameId);
        MakeWhole(game);
        var wanted = _db.Files(id);
        foreach (var sha in wanted.Select(f => f.Sha256).Distinct())
        {
            if (!_blobs.Verify(sha, stop)) throw new Problem("snapshotDamaged", ("file", wanted.First(f => f.Sha256 == sha).Path));
        }
        var live = SaveFolder.Look(game.SavePath, stop);
        string? safety = null;
        if (live.Count > 0 && SaveFolder.ManifestOf(live) is var manifest && !_db.Snapshots(game.Id).Any(s => s.Manifest == manifest && live.All(f => _blobs.IsIntact(f.Sha256))))
        {
            safety = Save(game, Triggers.PreRestore, "", [], false, stop).Id;
        }
        var (written, removed) = Restorer.Apply(game.SavePath, wanted, live, keepExtra, _blobs);
        // The watcher compares with this value, so it does not take the restore for a new game state.
        _db.SetCurrent(game.Id, SaveFolder.ManifestOf(keepExtra ? wanted.Concat(live.ExceptBy(wanted.Select(f => f.Path), f => f.Path, StringComparer.OrdinalIgnoreCase)) : wanted));
        return new RestoreResult(id, safety, written, removed);
    }, stop);

    /// <summary>Undoes a restore that was interrupted, before anybody reads the half-finished folder.</summary>
    private static void MakeWhole(Game game)
    {
        try
        {
            Restorer.Recover(game.SavePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or BusyProblem)
        {
            throw new Problem("undoPending");
        }
    }

    /// <summary>Called once at the start.</summary>
    public int RecoverAll() => Queued(() => _db.Games().Count(game =>
    {
        try
        {
            return Restorer.Recover(game.SavePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Problem)
        {
            return false; // tried again before the next backup or restore
        }
    }));

    // ---- everything else ----------------------------------------------------------------------------------

    /// <summary>Writes a checked ZIP into a temporary file that deletes itself when it is closed.</summary>
    public Task<Stream> ExportAsync(string id, CancellationToken stop = default) => QueuedAsync<Stream>(() =>
    {
        var files = Files(id);
        var file = new FileStream(Path.Combine(Root, $"export-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        try
        {
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var f in files)
                {
                    var entry = zip.CreateEntry(f.Path, CompressionLevel.Optimal);
                    if (f.ModifiedUtc.Year is >= 1980 and <= 2107) entry.LastWriteTime = f.ModifiedUtc.ToLocalTime();
                    using var target = entry.Open();
                    _blobs.CopyTo(f.Sha256, target, stop);
                }
            }
            file.Position = 0;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }, stop, silent: true);

    /// <summary>Reads every blob that a snapshot needs and finds damaged and missing ones.</summary>
    public Task<Audit> AuditAsync(CancellationToken stop = default) => QueuedAsync(() =>
    {
        var (damaged, missing) = (new List<string>(), new List<string>());
        var needed = _db.NeededBlobs();
        foreach (var sha in needed)
        {
            if (!File.Exists(_blobs.PathOf(sha))) missing.Add(sha);
            else if (!_blobs.Verify(sha, stop)) damaged.Add(sha);
        }
        var audit = new Audit(Now(), needed.Count, damaged, missing);
        _db.SaveAudit(audit);
        return audit;
    }, stop);

    public Audit? LastAudit() => _db.LastAudit();

    /// <summary>Snapshots that cannot be restored completely, as far as the last audit knows.</summary>
    public IReadOnlyList<string> DamagedSnapshots() => _db.LastAudit() is { } a ? _db.SnapshotsWith([.. a.Damaged, .. a.Missing]) : [];

    /// <summary>A backup had the same content as a damaged blob and replaced it.</summary>
    private void Healed(IReadOnlyList<string> blobs)
    {
        if (_db.LastAudit() is not { } audit || (audit.Damaged.Count == 0 && audit.Missing.Count == 0)) return;
        var next = audit with { Damaged = audit.Damaged.Except(blobs).ToList(), Missing = audit.Missing.Where(sha => !File.Exists(_blobs.PathOf(sha))).ToList() };
        _db.SaveAudit(next);
    }

    public VaultStats Stats()
    {
        if (_stats is { } known) return known;
        var snapshots = _db.Snapshots();
        var (count, bytes) = _blobs.Usage();
        return _stats = new VaultStats(_db.Games().Count, snapshots.Count, snapshots.Count(s => s.Warning is not null), count, snapshots.Sum(s => s.LogicalBytes), bytes);
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    /// <summary>Always later than the time before, so that the order is certain even if the clock is set back a little.</summary>
    private string Now()
    {
        var now = _clock.GetUtcNow().UtcDateTime.ToString("O");
        if (string.CompareOrdinal(now, _lastTime) <= 0 && DateTime.Parse(_lastTime, null, System.Globalization.DateTimeStyles.RoundtripKind) is var last && last - _clock.GetUtcNow().UtcDateTime < TimeSpan.FromMinutes(1)) now = last.AddTicks(1).ToString("O");
        return _lastTime = now;
    }

    private static string OneLine(string? text, int most)
    {
        var clean = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
        clean = new string(clean.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= most ? clean : throw new Problem("textTooLong", ("most", most));
    }

    private static string ReadNote(string? note)
    {
        var text = (note ?? "").ReplaceLineEndings("\n").Trim();
        return text.Length <= LongestNote ? text : throw new Problem("textTooLong", ("most", LongestNote));
    }

    private static IReadOnlyList<string> ReadTags(IEnumerable<string>? tags)
    {
        var clean = (tags ?? []).Select(t => OneLine(t, LongestTag)).Where(t => t.Length > 0).DistinctBy(t => t.ToLowerInvariant()).ToList();
        return clean.Count <= MostTags ? clean : throw new Problem("tooManyTags", ("most", MostTags));
    }

    private T Queued<T>(Func<T> work)
    {
        _queue.Wait();
        return Finish(work, false);
    }

    private async Task<T> QueuedAsync<T>(Func<T> work, CancellationToken stop, bool silent = false)
    {
        await _queue.WaitAsync(stop);
        return await Task.Run(() => Finish(work, silent), CancellationToken.None);
    }

    private T Finish<T>(Func<T> work, bool silent)
    {
        try
        {
            return work();
        }
        finally
        {
            if (!silent) _stats = null;
            _queue.Release();
            if (!silent) Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _queue.Wait(); // let a running backup finish
        _db.Dispose();
        _lock.Dispose();
    }
}
