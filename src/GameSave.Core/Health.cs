namespace GameSave.Core;

/// <summary>Compares a new state with the last healthy one and recognises the typical traces of a crash.</summary>
public static class Health
{
    public static Warning? Check(IReadOnlyList<SavedFile> now, IReadOnlySet<string> blankFiles, IReadOnlyList<SavedFile>? healthy)
    {
        if (healthy is not { Count: > 0 }) return null;
        var before = healthy.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var file in now)
        {
            if (!before.TryGetValue(file.Path, out var old) || old.Size == 0 || old.Sha256 == file.Sha256) continue;
            if (file.Size == 0) return Of("emptied", ("file", file.Path), ("before", old.Size));
            // After a power loss Windows can leave a file with the right length that contains only zero bytes.
            if (blankFiles.Contains(file.Path)) return Of("zeroed", ("file", file.Path), ("size", file.Size));
        }
        var (total, totalBefore) = (now.Sum(f => f.Size), healthy.Sum(f => f.Size));
        if (totalBefore >= 256 && total < totalBefore * 0.2) return Of("shrunk", ("before", totalBefore), ("now", total));
        if (healthy.Count >= 2 && now.Count < healthy.Count * 0.5) return Of("filesGone", ("before", healthy.Count), ("now", now.Count));
        return null;
    }

    private static Warning Of(string key, params (string Name, object Value)[] values) => new(key, values.ToDictionary(v => v.Name, v => v.Value));
}
