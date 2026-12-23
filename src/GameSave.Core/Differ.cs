using System.Text;

namespace GameSave.Core;

/// <summary>Shows what is different between two states of a save folder, and inside a single file.</summary>
public static class Differ
{
    private const int MostTextBytes = 512 * 1024;
    private const int MostTableLines = 2_000;
    private const int MostShownLines = 400;
    private const int Context = 3;

    public static Comparison Compare(IReadOnlyList<SavedFile> old, IReadOnlyList<SavedFile> now)
    {
        // Windows does not distinguish upper and lower case in names.
        var before = old.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var after = now.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var gone = old.Where(f => !after.ContainsKey(f.Path)).ToList();
        var files = new List<FileChange>();
        foreach (var file in now)
        {
            if (before.TryGetValue(file.Path, out var same))
            {
                files.Add(new FileChange(file.Path, same.Sha256 == file.Sha256 ? Change.Same : Change.Changed, same.Size, file.Size));
            }
            else if (file.Size > 0 && gone.FindIndex(f => f.Sha256 == file.Sha256) is >= 0 and var at)
            {
                files.Add(new FileChange(file.Path, Change.Moved, gone[at].Size, file.Size, gone[at].Path));
                gone.RemoveAt(at);
            }
            else
            {
                files.Add(new FileChange(file.Path, Change.Added, null, file.Size));
            }
        }
        files.AddRange(gone.Select(f => new FileChange(f.Path, Change.Removed, f.Size, null)));
        int Count(Change c) => files.Count(f => f.Change == c);
        return new Comparison(files.OrderBy(f => f.Change == Change.Same).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList(),
            Count(Change.Added), Count(Change.Removed), Count(Change.Changed), Count(Change.Moved), Count(Change.Same), now.Sum(f => f.Size) - old.Sum(f => f.Size));
    }

    public static FileComparison CompareContent(string path, byte[] old, byte[] now)
    {
        var (different, first) = (0L, -1L);
        var shared = Math.Min(old.Length, now.Length);
        for (var i = 0; i < shared; i += 1)
        {
            if (old[i] == now[i]) continue;
            different += 1;
            if (first < 0) first = i;
        }
        if (old.Length != now.Length)
        {
            different += Math.Abs(old.Length - now.Length);
            if (first < 0) first = shared;
        }
        var (a, b) = (TextOf(old), TextOf(now));
        if (a is null || b is null) return new FileComparison(path, false, [], false, different, first, old.Length, now.Length);
        var (lines, shortened) = Lines(Split(a), Split(b));
        return new FileComparison(path, true, lines, shortened, different, first, old.Length, now.Length);
    }

    /// <summary>The text of a file, or null if it is binary or too large to be read by a person.</summary>
    private static string? TextOf(byte[] data)
    {
        if (data.Length > MostTextBytes) return null;
        try
        {
            var text = data is [0xff, 0xfe, ..] ? Encoding.Unicode.GetString(data, 2, data.Length - 2) : new UTF8Encoding(false, true).GetString(data).TrimStart('\ufeff');
            return text.Any(c => c < ' ' && c is not ('\t' or '\n' or '\r')) ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string[] Split(string text) => text.Length == 0 ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    /// <summary>Changed lines with a little around them. The equal start and end are cut off first, so the table stays small.</summary>
    internal static (IReadOnlyList<DiffLine> Lines, bool Shortened) Lines(string[] a, string[] b)
    {
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start += 1;
        var end = 0;
        while (end < a.Length - start && end < b.Length - start && a[^(end + 1)] == b[^(end + 1)]) end += 1;
        var (n, m) = (a.Length - start - end, b.Length - start - end);

        var all = new List<DiffLine>();
        for (var k = 0; k < start; k += 1) all.Add(new DiffLine(' ', k + 1, k + 1, a[k]));
        if (n <= MostTableLines && m <= MostTableLines)
        {
            var table = new ushort[n + 1, m + 1]; // longest common part of the rest
            for (var i = n - 1; i >= 0; i -= 1)
                for (var j = m - 1; j >= 0; j -= 1)
                    table[i, j] = a[start + i] == b[start + j] ? (ushort)(table[i + 1, j + 1] + 1) : Math.Max(table[i + 1, j], table[i, j + 1]);
            for (int i = 0, j = 0; i < n || j < m;)
            {
                if (i < n && j < m && a[start + i] == b[start + j]) all.Add(new DiffLine(' ', start + ++i, start + ++j, a[start + i - 1]));
                else if (i < n && (j == m || table[i + 1, j] >= table[i, j + 1])) all.Add(new DiffLine('-', start + ++i, null, a[start + i - 1]));
                else all.Add(new DiffLine('+', null, start + ++j, b[start + j - 1]));
            }
        }
        else
        {
            for (var i = 0; i < n; i += 1) all.Add(new DiffLine('-', start + i + 1, null, a[start + i]));
            for (var j = 0; j < m; j += 1) all.Add(new DiffLine('+', null, start + j + 1, b[start + j]));
        }
        for (var k = end; k > 0; k -= 1) all.Add(new DiffLine(' ', a.Length - k + 1, b.Length - k + 1, a[^k]));

        var near = new bool[all.Count];
        for (var i = 0; i < all.Count; i += 1)
            if (all[i].Kind != ' ')
                Array.Fill(near, true, Math.Max(0, i - Context), Math.Min(all.Count, i + Context + 1) - Math.Max(0, i - Context));
        var shown = all.Where((_, i) => near[i]).ToList();
        return (shown.Take(MostShownLines).Select(l => l.Text.Length > 400 ? l with { Text = string.Concat(l.Text.AsSpan(0, 400), "…") } : l).ToList(), shown.Count > MostShownLines);
    }
}
