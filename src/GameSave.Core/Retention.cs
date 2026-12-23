namespace GameSave.Core;

/// <summary>Decides which old automatic snapshots may go. It only chooses and never deletes.</summary>
public static class Retention
{
    /// <summary>Suspicious snapshots are counted on their own, so that a broken game cannot push out healthy ones.</summary>
    public const int KeepSuspicious = 5;

    /// <summary>
    /// Never chosen: pinned and manual snapshots, the newest healthy one, and the one that equals the folder now.
    /// Of the rest stay the newest <paramref name="keepLast"/>, and the last one of each of the past <paramref name="keepDays"/> days.
    /// </summary>
    public static IReadOnlyList<Snapshot> Choose(IEnumerable<Snapshot> snapshots, int keepLast, int keepDays, DateTime nowUtc, string currentManifest, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        var all = snapshots.OrderByDescending(s => s.CreatedUtc, StringComparer.Ordinal).ToList();
        var newestHealthy = all.Find(s => s.Warning is null);
        var current = all.Find(s => s.Manifest == currentManifest);
        var automatic = all.Where(s => !s.Pinned && s.Trigger != Triggers.Manual).ToList();

        var keep = new HashSet<Snapshot>(ReferenceEqualityComparer.Instance);
        keep.UnionWith(automatic.Where(s => s.Warning is null).Take(keepLast));
        keep.UnionWith(automatic.Where(s => s.Warning is not null).Take(KeepSuspicious));
        var firstDay = Day(nowUtc).AddDays(1 - keepDays);
        keep.UnionWith(automatic.Where(s => s.Warning is null).GroupBy(s => Day(Parse(s.CreatedUtc))).Where(day => day.Key >= firstDay).Select(day => day.First()));
        return automatic.Where(s => !keep.Contains(s) && !ReferenceEquals(s, newestHealthy) && !ReferenceEquals(s, current)).ToList();

        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
    }

    private static DateTime Parse(string utc) => DateTime.Parse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
}
