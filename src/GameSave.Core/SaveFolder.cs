using System.Security.Cryptography;
using System.Text;

namespace GameSave.Core;

/// <summary>Reads the folder of a game without disturbing the game and without ever accepting a half-written state.</summary>
public static class SaveFolder
{
    /// <summary>Folder for a running restore, inside the save folder because only there a rename is a single step.</summary>
    public const string WorkPrefix = ".gamesave-restore-";
    public const int MostFiles = 20_000;
    public const long MostBytes = 5L << 30;

    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    public sealed record Entry(string Path, string FullPath, long Size, DateTime ModifiedUtc);
    public sealed record Capture(IReadOnlyList<SavedFile> Files, IReadOnlySet<string> Blank, long NewBytes, IReadOnlyList<string> NewBlobs, IReadOnlyList<string> Healed);

    // ---- looking ------------------------------------------------------------------------------------------

    /// <summary>All files, sorted. Links are not followed: they could lead out of the folder or in a circle.</summary>
    public static IReadOnlyList<Entry> List(string root)
    {
        var found = new List<Entry>();
        var bytes = 0L;
        var folders = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        try
        {
            while (folders.TryPop(out var folder))
            {
                foreach (var item in folder.EnumerateFileSystemInfos())
                {
                    if (item.Attributes.HasFlag(FileAttributes.ReparsePoint) && item.LinkTarget is not null) continue;
                    if (item is DirectoryInfo inner)
                    {
                        if (!IsWork(inner.Name)) folders.Push(inner);
                        continue;
                    }
                    item.Refresh(); // the listing of a folder may show an old size while a file is open
                    var file = (FileInfo)item;
                    found.Add(new Entry(System.IO.Path.GetRelativePath(root, file.FullName).Replace('\\', '/'), file.FullName, file.Length, file.LastWriteTimeUtc));
                    bytes += file.Length;
                    if (found.Count > MostFiles || bytes > MostBytes) throw new Problem("folderTooLarge", ("files", MostFiles), ("gigabytes", MostBytes >> 30));
                }
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!Directory.Exists(root)) throw new Problem("folderMissing");
            throw new BusyProblem(System.IO.Path.GetFileName((e as FileNotFoundException)?.FileName ?? "")); // something disappeared while looking
        }
        catch (UnauthorizedAccessException)
        {
            throw new Problem("noAccess", ("file", "."));
        }
        return found.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    public static bool IsWork(string name) => name.StartsWith(WorkPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens for reading and lets the game write, rename and delete meanwhile.</summary>
    internal static FileStream OpenShared(string path, string name) => Open(path, name, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Throws if a program has the file open for writing. The file is closed again at once, so the game can go on.</summary>
    internal static void Probe(string path, string name) => Open(path, name, FileShare.Read | FileShare.Delete).Dispose();

    private static FileStream Open(string path, string name, FileShare share)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, share, 1);
        }
        catch (Exception e) when (IsBusy(e) || e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new BusyProblem(name);
        }
        catch (UnauthorizedAccessException)
        {
            throw new Problem("noAccess", ("file", name));
        }
    }

    internal static bool IsBusy(Exception e) => e is IOException && e.HResult is SharingViolation or LockViolation;

    // ---- reading ------------------------------------------------------------------------------------------

    /// <summary>
    /// Stores the folder as one consistent state. Nobody may be writing before and after, and no file may have changed in between;
    /// otherwise the attempt is thrown away with <see cref="BusyProblem"/>.
    /// </summary>
    /// <param name="beforeCheck">Only for tests: called after reading, before the folder is looked at again.</param>
    public static Capture Take(string root, BlobStore blobs, CancellationToken stop = default, Action? beforeCheck = null)
    {
        var before = Settled(root);
        if (before.Count == 0) throw new Problem("folderEmpty");
        foreach (var file in before) Inside(root, file.Path); // what could not be restored later must not look saved
        var files = new List<SavedFile>(before.Count);
        var blank = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (added, healed, newBytes) = (new List<string>(), new List<string>(), 0L);
        try
        {
            foreach (var file in before)
            {
                stop.ThrowIfCancellationRequested();
                BlobStore.Stored stored;
                try
                {
                    stored = blobs.Store(file.FullPath, file.Path, stop);
                }
                catch (IOException e) when (IsBusy(e))
                {
                    throw new BusyProblem(file.Path); // a part of the file is locked
                }
                if (stored.Healed) healed.Add(stored.Sha256);
                else if (stored.NewBytes > 0) added.Add(stored.Sha256);
                newBytes += stored.NewBytes;
                if (stored.IsBlank) blank.Add(file.Path);
                files.Add(new SavedFile(file.Path, stored.Size, file.ModifiedUtc, stored.Sha256));
            }
            beforeCheck?.Invoke();
            RequireSame(before, Settled(root));
            return new Capture(files, blank, newBytes, added, healed);
        }
        catch
        {
            foreach (var sha in added) blobs.Delete(sha);
            throw;
        }
    }

    /// <summary>The state of the folder now, without storing it.</summary>
    public static IReadOnlyList<SavedFile> Look(string root, CancellationToken stop = default)
    {
        if (!Directory.Exists(root)) return [];
        var before = Settled(root);
        var files = before.Select(file =>
        {
            using var source = OpenShared(file.FullPath, file.Path);
            var (sha, size, _) = BlobStore.Digest(source, null, stop);
            return new SavedFile(file.Path, size, file.ModifiedUtc, sha);
        }).ToList();
        RequireSame(before, Settled(root));
        return files;
    }

    private static IReadOnlyList<Entry> Settled(string root)
    {
        var files = List(root);
        foreach (var file in files) Probe(file.FullPath, file.Path);
        return files;
    }

    private static void RequireSame(IReadOnlyList<Entry> before, IReadOnlyList<Entry> after)
    {
        var different = before.Except(after).Concat(after.Except(before)).FirstOrDefault();
        if (different is not null) throw new BusyProblem(different.Path);
    }

    /// <summary>One value for the whole state: names and contents, not times.</summary>
    public static string ManifestOf(IEnumerable<SavedFile> files) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join('\n', files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => $"{f.Path}|{f.Size}|{f.Sha256}")))));

    // ---- paths --------------------------------------------------------------------------------------------

    /// <summary>Turns a stored name into a path that is certainly inside the folder.</summary>
    public static string Inside(string root, string name)
    {
        var parts = name.Split('/', '\\');
        // A colon would name a drive or a hidden stream; Windows drops dots and spaces at the end and so meets another file.
        if (parts.Any(p => p.Length == 0 || p.Contains(':') || p.Contains('\0') || p is "." or ".." || (OperatingSystem.IsWindows() && p[^1] is '.' or ' '))) throw new Problem("unsafePath", ("file", name));
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine([root, .. parts]));
        var start = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root)) + System.IO.Path.DirectorySeparatorChar;
        if (!full.StartsWith(start, StringComparison.OrdinalIgnoreCase)) throw new Problem("unsafePath", ("file", name));
        return full;
    }

    /// <summary>Whether <paramref name="path"/> is the folder itself or something inside it.</summary>
    public static bool Contains(string folder, string path) =>
        (System.IO.Path.TrimEndingDirectorySeparator(path) + System.IO.Path.DirectorySeparatorChar).StartsWith(System.IO.Path.TrimEndingDirectorySeparator(folder) + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Accepts only a folder that can sensibly hold saves; a restore removes files there, so a whole drive or profile is refused.</summary>
    public static string Check(string? input, string vault, string samples)
    {
        var text = Environment.ExpandEnvironmentVariables((input ?? "").Trim().Trim('"'));
        if (text.Length == 0) throw new Problem("pathNeeded");
        if (text.StartsWith(@"\\", StringComparison.Ordinal) || text.StartsWith("//", StringComparison.Ordinal)) throw new Problem("networkPath");
        if (text.Contains('\0') || !System.IO.Path.IsPathFullyQualified(text)) throw new Problem("pathNotFull");
        var path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(text));
        var forbidden = new[]
        {
            Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory,
        }.Select(f => Environment.GetFolderPath(f)).Where(f => f.Length > 0);
        // Also every folder above them, which includes the drive itself.
        if (System.IO.Path.GetPathRoot(path) == path || forbidden.Any(f => Contains(path, f)) || Contains(Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } w ? w : "\0", path)) throw new Problem("pathTooWide");
        if (Contains(path, vault) || (Contains(vault, path) && !(Contains(samples, path) && !Contains(path, samples)))) throw new Problem("pathIsVault");
        if (!Directory.Exists(path)) throw new Problem("folderMissing");
        return path;
    }
}
