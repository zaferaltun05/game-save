namespace GameSave.Core;

/// <summary>A game and its rules. <paramref name="CurrentManifest"/> is the state of the save folder that the vault knew last.</summary>
public sealed record Game(
    string Id, string Title, string Launcher, string AppId, string SavePath,
    bool Watch, int QuietSeconds, int KeepLast, int KeepDays, string CreatedUtc, string CurrentManifest);

public sealed record GameInput(
    string Title, string Launcher, string AppId, string SavePath,
    bool Watch = true, int QuietSeconds = 5, int KeepLast = 20, int KeepDays = 14);

public static class Triggers
{
    public const string Manual = "Manual";
    public const string Auto = "Auto";
    public const string PreRestore = "PreRestore";
}

/// <summary>Why a snapshot looks damaged, as a key and values for the page.</summary>
public sealed record Warning(string Key, IReadOnlyDictionary<string, object> Values);

public sealed record Snapshot(
    string Id, string GameId, string CreatedUtc, string Trigger, string Note, IReadOnlyList<string> Tags, bool Pinned,
    Warning? Warning, int FileCount, long LogicalBytes, long StoredBytes, string Manifest);

public sealed record SavedFile(string Path, long Size, DateTime ModifiedUtc, string Sha256);

public enum Change { Added, Removed, Changed, Moved, Same }

/// <summary>One file in two versions. <paramref name="MovedFrom"/> is set if the same content had another name before.</summary>
public sealed record FileChange(string Path, Change Change, long? OldSize, long? NewSize, string? MovedFrom = null);

public sealed record Comparison(IReadOnlyList<FileChange> Files, int Added, int Removed, int Changed, int Moved, int Same, long ByteDifference);

public sealed record DiffLine(char Kind, int? OldNumber, int? NewNumber, string Text);

/// <summary>The inside of a changed file: lines for text, the number of different bytes for everything else.</summary>
public sealed record FileComparison(string Path, bool IsText, IReadOnlyList<DiffLine> Lines, bool Shortened, long DifferentBytes, long FirstDifference, long OldSize, long NewSize);

public sealed record RestoreResult(string SnapshotId, string? SafetySnapshotId, int Written, int Removed);

public sealed record Audit(string RunUtc, int Checked, IReadOnlyList<string> Damaged, IReadOnlyList<string> Missing);

public sealed record VaultStats(int Games, int Snapshots, int Warnings, int Blobs, long LogicalBytes, long StoredBytes);
