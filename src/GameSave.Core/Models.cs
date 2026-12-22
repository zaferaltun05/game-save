namespace GameSave.Core;

public sealed record GameProfile(
    string Id,
    string Title,
    string LauncherType,
    string LauncherAppId,
    string ExeName,
    string SavePath,
    bool AutoOnExit,
    int MaxVersions,
    string CreatedUtc);

public sealed record SnapshotRecord(
    string Id,
    string GameId,
    string CreatedUtc,
    string TriggerType,
    string Label,
    bool IsPinned,
    bool HasAnomaly,
    string AnomalyReason,
    int FileCount,
    long LogicalBytes,
    long StoredBytes,
    string ManifestSha256);

public sealed record SnapshotFileEntry(
    string SnapshotId,
    string RelativePath,
    long FileSize,
    string ModifiedUtc,
    string ContentSha256);

public sealed record RestoreDiffItem(
    string RelativePath,
    string Action, // "Add" | "Overwrite" | "Unchanged"
    long SnapshotSize,
    long? LiveSize,
    string SnapshotSha256,
    string? LiveSha256);

public sealed record RestorePreview(
    string SnapshotId,
    string GameId,
    string GameTitle,
    string SavePath,
    int AddCount,
    int OverwriteCount,
    int UnchangedCount,
    IReadOnlyList<RestoreDiffItem> Items);

public sealed record RestoreResult(
    bool Succeeded,
    string SnapshotId,
    string? PreRestoreSnapshotId,
    int FilesRestored,
    string Message);

public sealed record IntegrityAuditResult(
    string Id,
    string RunUtc,
    int BlobsChecked,
    int BlobsCorrupt,
    IReadOnlyList<string> CorruptHashes);

public sealed record DiscoveredGame(
    string Title,
    string LauncherType,
    string LauncherAppId,
    string InstallPath,
    string SuggestedSavePath,
    bool SavePathExists);

public sealed record SaveTemplate(
    string Id,
    string Title,
    string LauncherType,
    string AppId,
    string ExeName,
    string PathTemplate,
    string ResolvedPath);

public sealed record VaultStats(
    int GameCount,
    int SnapshotCount,
    int AnomalyCount,
    int UniqueBlobCount,
    long LogicalBytesTotal,
    long StoredBytesTotal);
