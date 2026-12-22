using System.Security.Cryptography;
using System.Text;

namespace GameSave.Core;

public sealed class SnapshotEngine
{
    private readonly VaultDatabase _db;
    private readonly BlobStore _blobs;

    public SnapshotEngine(VaultDatabase db, BlobStore blobs)
    {
        _db = db;
        _blobs = blobs;
    }

    public SnapshotRecord CreateSnapshot(string gameId, string triggerType = "Manual", string label = "")
    {
        var game = _db.GetGame(gameId) ?? throw new KeyNotFoundException($"Game '{gameId}' not found.");
        var saveRoot = Path.GetFullPath(game.SavePath);
        if (!Directory.Exists(saveRoot))
            throw new DirectoryNotFoundException($"Save directory does not exist: {saveRoot}");

        var snapshotId = $"snap-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..27];
        var entries = new List<SnapshotFileEntry>();
        long logicalBytes = 0;
        long newlyStoredBytes = 0;

        foreach (var filePath in Directory.EnumerateFiles(saveRoot, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(saveRoot, filePath).Replace('\\', '/');
            if (rel.StartsWith(".gamesave_restore_", StringComparison.OrdinalIgnoreCase))
                continue;

            var fi = new FileInfo(filePath);
            var (sha, stored, _) = _blobs.StoreFile(filePath);
            logicalBytes += fi.Length;
            newlyStoredBytes += stored;

            entries.Add(new SnapshotFileEntry(
                SnapshotId: snapshotId,
                RelativePath: rel,
                FileSize: fi.Length,
                ModifiedUtc: fi.LastWriteTimeUtc.ToString("O"),
                ContentSha256: sha));
        }

        // Corrupted-Save Anomaly Guard: compare against last healthy (non-anomaly) snapshot
        var (hasAnomaly, anomalyReason) = DetectAnomaly(gameId, entries, logicalBytes);

        // Compute deterministic manifest SHA-256
        var manifestText = string.Join("\n", entries.Select(e => $"{e.RelativePath}|{e.FileSize}|{e.ContentSha256}"));
        var manifestSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifestText)));

        var record = new SnapshotRecord(
            Id: snapshotId,
            GameId: gameId,
            CreatedUtc: DateTime.UtcNow.ToString("O"),
            TriggerType: string.IsNullOrWhiteSpace(triggerType) ? "Manual" : triggerType.Trim(),
            Label: label?.Trim() ?? "",
            IsPinned: false,
            HasAnomaly: hasAnomaly,
            AnomalyReason: anomalyReason,
            FileCount: entries.Count,
            LogicalBytes: logicalBytes,
            StoredBytes: newlyStoredBytes,
            ManifestSha256: manifestSha);

        _db.InsertSnapshot(record, entries);
        EnforceRetention(game);
        return record;
    }

    private (bool HasAnomaly, string Reason) DetectAnomaly(
        string gameId,
        IReadOnlyList<SnapshotFileEntry> currentFiles,
        long currentTotalBytes)
    {
        var lastHealthy = _db.ListSnapshots(gameId).FirstOrDefault(s => !s.HasAnomaly);
        if (lastHealthy is null || lastHealthy.FileCount == 0)
            return (false, "");

        var prevFiles = _db.GetSnapshotFiles(lastHealthy.Id)
            .ToDictionary(f => f.RelativePath, StringComparer.OrdinalIgnoreCase);

        foreach (var cur in currentFiles)
        {
            if (cur.FileSize == 0 && prevFiles.TryGetValue(cur.RelativePath, out var prev) && prev.FileSize > 0)
            {
                return (true, $"Zero-byte truncation detected on '{cur.RelativePath}' (was {prev.FileSize} B).");
            }
        }

        if (lastHealthy.LogicalBytes >= 256 && currentTotalBytes < lastHealthy.LogicalBytes * 0.2)
        {
            return (true, $"Severe save size collapse ({lastHealthy.LogicalBytes} B -> {currentTotalBytes} B, >80% drop).");
        }

        if (lastHealthy.FileCount >= 2 && currentFiles.Count < lastHealthy.FileCount * 0.5)
        {
            return (true, $"Missing save files ({lastHealthy.FileCount} -> {currentFiles.Count}, >50% drop).");
        }

        return (false, "");
    }

    private void EnforceRetention(GameProfile game)
    {
        // Only healthy, unpinned snapshots count toward retention pruning so anomaly snapshots never evict healthy history.
        var healthyUnpinned = _db.ListSnapshots(game.Id)
            .Where(s => !s.HasAnomaly && !s.IsPinned)
            .OrderByDescending(s => s.CreatedUtc, StringComparer.Ordinal)
            .ToList();

        if (healthyUnpinned.Count <= game.MaxVersions) return;

        foreach (var old in healthyUnpinned.Skip(game.MaxVersions))
        {
            _db.DeleteSnapshot(old.Id);
        }

        _blobs.GarbageCollect(_db.GetAllReferencedHashes());
    }

    public RestorePreview PreviewRestore(string snapshotId)
    {
        var snap = _db.GetSnapshot(snapshotId) ?? throw new KeyNotFoundException($"Snapshot '{snapshotId}' not found.");
        var game = _db.GetGame(snap.GameId) ?? throw new KeyNotFoundException($"Game '{snap.GameId}' not found.");
        var snapFiles = _db.GetSnapshotFiles(snapshotId);
        var saveRoot = Path.GetFullPath(game.SavePath);

        var items = new List<RestoreDiffItem>();
        int add = 0, overwrite = 0, unchanged = 0;

        foreach (var sf in snapFiles)
        {
            var livePath = ResolveSafeChildPath(saveRoot, sf.RelativePath);
            if (!File.Exists(livePath))
            {
                add++;
                items.Add(new RestoreDiffItem(sf.RelativePath, "Add", sf.FileSize, null, sf.ContentSha256, null));
            }
            else
            {
                var liveFi = new FileInfo(livePath);
                var liveSha = BlobStore.ComputeFileSha256(livePath);
                if (string.Equals(liveSha, sf.ContentSha256, StringComparison.OrdinalIgnoreCase))
                {
                    unchanged++;
                    items.Add(new RestoreDiffItem(sf.RelativePath, "Unchanged", sf.FileSize, liveFi.Length, sf.ContentSha256, liveSha));
                }
                else
                {
                    overwrite++;
                    items.Add(new RestoreDiffItem(sf.RelativePath, "Overwrite", sf.FileSize, liveFi.Length, sf.ContentSha256, liveSha));
                }
            }
        }

        return new RestorePreview(snapshotId, game.Id, game.Title, saveRoot, add, overwrite, unchanged, items);
    }

    public RestoreResult RestoreSnapshot(string snapshotId)
    {
        var snap = _db.GetSnapshot(snapshotId) ?? throw new KeyNotFoundException($"Snapshot '{snapshotId}' not found.");
        var game = _db.GetGame(snap.GameId) ?? throw new KeyNotFoundException($"Game '{snap.GameId}' not found.");
        var snapFiles = _db.GetSnapshotFiles(snapshotId);
        var saveRoot = Path.GetFullPath(game.SavePath);

        // Step 1: Pre-verify SHA-256 of EVERY required blob BEFORE touching the live save directory!
        var verifiedPayloads = new List<(string RelativePath, byte[] Data)>();
        foreach (var sf in snapFiles)
        {
            try
            {
                var payload = _blobs.ReadBlobVerified(sf.ContentSha256);
                verifiedPayloads.Add((sf.RelativePath, payload));
            }
            catch (Exception ex)
            {
                return new RestoreResult(
                    Succeeded: false,
                    SnapshotId: snapshotId,
                    PreRestoreSnapshotId: null,
                    FilesRestored: 0,
                    Message: $"Pre-restore integrity check failed for '{sf.RelativePath}': {ex.Message}");
            }
        }

        // Step 2: Automatic Pre-Restore safety snapshot of current live directory (if it exists and has files)
        string? preRestoreId = null;
        if (Directory.Exists(saveRoot) && Directory.EnumerateFiles(saveRoot, "*", SearchOption.AllDirectories).Any())
        {
            var safety = CreateSnapshot(game.Id, triggerType: "Pre-Restore", label: $"Auto-safety before restoring {snapshotId}");
            preRestoreId = safety.Id;
        }
        else
        {
            Directory.CreateDirectory(saveRoot);
        }

        // Step 3: Stage into sibling temp folder and atomically replace files
        var stageDir = Path.Combine(saveRoot, $".gamesave_restore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDir);
        try
        {
            foreach (var (rel, data) in verifiedPayloads)
            {
                var stagedPath = ResolveSafeChildPath(stageDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                File.WriteAllBytes(stagedPath, data);
            }

            foreach (var (rel, _) in verifiedPayloads)
            {
                var stagedPath = ResolveSafeChildPath(stageDir, rel);
                var targetPath = ResolveSafeChildPath(saveRoot, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                File.Move(stagedPath, targetPath, overwrite: true);
            }

            return new RestoreResult(
                Succeeded: true,
                SnapshotId: snapshotId,
                PreRestoreSnapshotId: preRestoreId,
                FilesRestored: verifiedPayloads.Count,
                Message: $"Restored {verifiedPayloads.Count} verified file(s) safely.");
        }
        finally
        {
            if (Directory.Exists(stageDir))
            {
                try { Directory.Delete(stageDir, recursive: true); } catch { /* best-effort cleanup */ }
            }
        }
    }

    public VaultStats GetStats()
    {
        var games = _db.ListGames();
        var snaps = _db.ListSnapshots();
        var (blobCount, storedTotal) = _blobs.GetStorageUsage();
        return new VaultStats(
            GameCount: games.Count,
            SnapshotCount: snaps.Count,
            AnomalyCount: snaps.Count(s => s.HasAnomaly),
            UniqueBlobCount: blobCount,
            LogicalBytesTotal: snaps.Sum(s => s.LogicalBytes),
            StoredBytesTotal: storedTotal);
    }

    public static string ResolveSafeChildPath(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidOperationException($"Unsafe relative path: {relativePath}");

        var normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(rootDir, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        if (!candidate.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Path traversal blocked: {relativePath}");
        return candidate;
    }
}
