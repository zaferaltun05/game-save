using System.Text.Json;

namespace GameSave.Core;

/// <summary>
/// Puts a state into a save folder: completely or not at all. All files are prepared and checked first. A journal on the disk then
/// says what is put where, and every replaced file is only moved aside; so the old state comes back after an error, and also if
/// the program or the computer stops in the middle.
/// </summary>
public static class Restorer
{
    private const string Journal = "journal.json";
    private sealed record Step(string Name, string Sha256);

    /// <param name="beforeStep">Only for tests: called before each file is moved.</param>
    public static (int Written, int Removed) Apply(string root, IReadOnlyList<SavedFile> wanted, IReadOnlyList<SavedFile> live, bool keepExtra, BlobStore blobs, Action<string>? beforeStep = null)
    {
        var now = live.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var names = wanted.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var write = wanted.Where(f => !now.TryGetValue(f.Path, out var l) || l.Sha256 != f.Sha256).ToList();
        var remove = keepExtra ? [] : live.Where(f => !names.Contains(f.Path)).Select(f => f.Path).ToList();
        foreach (var file in wanted) SaveFolder.Inside(root, file.Path); // refuse a bad name before anything happens
        if (write.Count + remove.Count == 0) return (0, 0);

        Directory.CreateDirectory(root);
        var work = Path.Combine(root, $"{SaveFolder.WorkPrefix}{Guid.NewGuid():N}");
        var (fresh, aside) = (Path.Combine(work, "new"), Path.Combine(work, "old"));
        Directory.CreateDirectory(fresh);
        Directory.CreateDirectory(aside);
        File.SetAttributes(work, FileAttributes.Hidden | FileAttributes.Directory);
        try
        {
            foreach (var file in write)
            {
                var path = SaveFolder.Inside(fresh, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    blobs.CopyTo(file.Sha256, target);
                    target.Flush(flushToDisk: true);
                }
                File.SetLastWriteTimeUtc(path, file.ModifiedUtc);
            }
            WriteJournal(work, write.Select(f => new Step(f.Path, f.Sha256)));

            foreach (var name in remove.Concat(write.Where(f => now.ContainsKey(f.Path)).Select(f => f.Path)))
            {
                beforeStep?.Invoke(name);
                Move(SaveFolder.Inside(root, name), SaveFolder.Inside(aside, name), name);
            }
            foreach (var file in write)
            {
                beforeStep?.Invoke(file.Path);
                Move(SaveFolder.Inside(fresh, file.Path), SaveFolder.Inside(root, file.Path), file.Path);
            }
            File.Delete(Path.Combine(work, Journal)); // from here on the new state counts
        }
        catch
        {
            try
            {
                Undo(root, work);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Problem)
            {
                throw new Problem("undoPending"); // the journal is still there; Recover goes on as soon as the files are free
            }
            throw;
        }
        DeleteTree(work);
        DeleteEmptyFolders(root, remove);
        return (write.Count, remove.Count);
    }

    /// <summary>Finishes what an interrupted restore left behind. Returns true if the old state had to be brought back.</summary>
    public static bool Recover(string root)
    {
        if (!Directory.Exists(root)) return false;
        var recovered = false;
        foreach (var work in Directory.EnumerateDirectories(root, $"{SaveFolder.WorkPrefix}*").ToList())
        {
            recovered |= File.Exists(Path.Combine(work, Journal));
            Undo(root, work);
        }
        return recovered;
    }

    private static void WriteJournal(string work, IEnumerable<Step> steps)
    {
        var path = Path.Combine(work, Journal);
        using (var file = new FileStream($"{path}.tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, steps);
            file.Flush(flushToDisk: true);
        }
        File.Move($"{path}.tmp", path);
    }

    /// <summary>
    /// May run again after it was interrupted itself: it only moves what is still aside. A file that is no longer as the restore
    /// left it was written by the game since then and stays; its older version is in the safety snapshot.
    /// </summary>
    private static void Undo(string root, string work)
    {
        var journal = Path.Combine(work, Journal);
        if (File.Exists(journal))
        {
            foreach (var step in JsonSerializer.Deserialize<Step[]>(File.ReadAllText(journal))!)
            {
                var path = SaveFolder.Inside(root, step.Name);
                if (!File.Exists(path)) continue;
                string sha;
                using (var file = SaveFolder.OpenShared(path, step.Name)) sha = BlobStore.Digest(file, null, default).Sha;
                if (sha == step.Sha256) Delete(path);
            }
            var aside = Path.Combine(work, "old");
            foreach (var file in Directory.EnumerateFiles(aside, "*", SearchOption.AllDirectories).ToList())
            {
                var name = Path.GetRelativePath(aside, file);
                var target = SaveFolder.Inside(root, name);
                if (!File.Exists(target)) Move(file, target, name);
            }
            File.Delete(journal);
        }
        DeleteTree(work);
    }

    private static void Move(string from, string to, string name)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            // A folder without files can be in the way if a name was a folder in one state and a file in the other.
            if (Directory.Exists(to) && !Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).Any()) Directory.Delete(to, recursive: true);
            File.Move(from, to);
        }
        catch (IOException e) when (SaveFolder.IsBusy(e))
        {
            throw new BusyProblem(name);
        }
        catch (UnauthorizedAccessException)
        {
            throw new Problem("noAccess", ("file", name));
        }
    }

    private static void Delete(string path)
    {
        File.SetAttributes(path, FileAttributes.Normal); // a read-only file cannot be deleted
        File.Delete(path);
    }

    private static void DeleteTree(string folder)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Without a journal the folder is only rubbish. The next start removes it.
        }
    }

    private static void DeleteEmptyFolders(string root, IEnumerable<string> removed)
    {
        foreach (var name in removed)
        {
            for (var folder = Path.GetDirectoryName(SaveFolder.Inside(root, name))!; !string.Equals(folder, Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase); folder = Path.GetDirectoryName(folder)!)
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    if (Directory.EnumerateFileSystemEntries(folder).Any()) break;
                    Directory.Delete(folder);
                }
                catch (IOException)
                {
                    break;
                }
            }
        }
    }
}
