using System.Collections.Concurrent;
using System.Threading.Channels;

namespace GameSave.Core;

/// <summary>Knows when a folder has been quiet for long enough. Pure arithmetic, so it can be tested without waiting.</summary>
public sealed class QuietPeriod(TimeSpan quiet, TimeSpan longest)
{
    private TimeSpan? _first;
    private TimeSpan? _last;

    public bool IsPending => _first is not null;

    /// <summary>When to look, or null if nothing happened. Without <c>longest</c>, a game that writes all the time would never be saved.</summary>
    public TimeSpan? Due => _first is { } first && _last is { } last ? (last + quiet < first + longest ? last + quiet : first + longest) : null;

    public void Signal(TimeSpan now)
    {
        _first ??= now;
        _last = now;
    }

    public void Clear() => _first = _last = null;
}

public enum WatchState
{
    /// <summary>Nothing to do; the folder is watched.</summary>
    Watching,
    /// <summary>Something changed; waiting until the game has finished.</summary>
    Settling,
    Saving,
    /// <summary>A program still has a file open for writing.</summary>
    Blocked,
    /// <summary>The save folder does not exist at the moment.</summary>
    Missing,
    /// <summary>Something needs the attention of a person.</summary>
    Failed,
}

public sealed record WatchStatus(WatchState State, string SinceUtc, string? File = null, string? ProblemKey = null, IReadOnlyDictionary<string, object>? ProblemValues = null);

public sealed record SentryTiming(TimeSpan Longest, TimeSpan FolderCheck, TimeSpan LongestRetry)
{
    public static readonly SentryTiming Normal = new(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(30));
}

/// <summary>Watches the save folders and makes a backup after each change, once the game has finished writing.</summary>
public sealed class Sentry : IDisposable
{
    private sealed record Watcher(Game Game, CancellationTokenSource Stop, Task Work);

    private readonly Vault _vault;
    private readonly SentryTiming _timing;
    private readonly Func<Game, TimeSpan> _quiet;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Watcher> _watchers = [];
    private readonly ConcurrentDictionary<string, WatchStatus> _status = new();
    private bool _closed;

    public event Action? Changed;

    public Sentry(Vault vault, SentryTiming? timing = null, Func<Game, TimeSpan>? quiet = null)
    {
        (_vault, _timing) = (vault, timing ?? SentryTiming.Normal);
        _quiet = quiet ?? (game => TimeSpan.FromSeconds(game.QuietSeconds));
    }

    public IReadOnlyDictionary<string, WatchStatus> Status => _status;

    /// <summary>Starts and stops watchers so that they match the games.</summary>
    public void Sync()
    {
        lock (_gate)
        {
            if (_closed) return;
            var wanted = _vault.Games().Where(g => g.Watch).ToDictionary(g => g.Id);
            foreach (var (id, watcher) in _watchers.ToList())
            {
                if (wanted.TryGetValue(id, out var game) && game.SavePath == watcher.Game.SavePath && game.QuietSeconds == watcher.Game.QuietSeconds) continue;
                watcher.Stop.Cancel();
                _watchers.Remove(id);
                _status.TryRemove(id, out _);
            }
            foreach (var game in wanted.Values.Where(g => !_watchers.ContainsKey(g.Id)))
            {
                var stop = new CancellationTokenSource();
                _watchers[game.Id] = new Watcher(game, stop, Task.Run(() => WatchAsync(game, stop.Token)));
            }
        }
        Changed?.Invoke();
    }

    private void Set(Game game, CancellationToken stop, WatchState state, string? file = null, Problem? problem = null)
    {
        lock (_gate)
        {
            if (stop.IsCancellationRequested) return; // a newer watcher of the same game may already report
            if (_status.TryGetValue(game.Id, out var old) && old.State == state && old.File == file && old.ProblemKey == problem?.Key) return;
            _status[game.Id] = new WatchStatus(state, DateTime.UtcNow.ToString("O"), file, problem?.Key, problem?.Values);
        }
        Changed?.Invoke();
    }

    private async Task WatchAsync(Game game, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (Directory.Exists(game.SavePath)) await WatchFolderAsync(game, stop);
                else Set(game, stop, WatchState.Missing);
                await Task.Delay(_timing.FolderCheck, stop);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                // Whatever it was, the other games and the next try must go on.
                Set(game, stop, WatchState.Failed, problem: Problem.From(e) ?? new Problem("unexpected"));
                try
                {
                    await Task.Delay(_timing.LongestRetry, stop);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Returns when the folder has disappeared or events may have been lost; the caller then starts again.</summary>
    private async Task WatchFolderAsync(Game game, CancellationToken stop)
    {
        // Only one signal needs to wait: what matters is that something happened, not what.
        var events = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        var lost = false;
        using var watcher = new FileSystemWatcher(game.SavePath)
        {
            IncludeSubdirectories = true, InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        void Signal(string? name)
        {
            if (name is null || !SaveFolder.IsWork(name)) events.Writer.TryWrite(true);
        }
        watcher.Changed += (_, e) => Signal(e.Name);
        watcher.Created += (_, e) => Signal(e.Name);
        watcher.Deleted += (_, e) => Signal(e.Name);
        watcher.Renamed += (_, e) => Signal(e.Name);
        watcher.Error += (_, _) =>
        {
            Volatile.Write(ref lost, true);
            events.Writer.TryWrite(true);
        };
        watcher.EnableRaisingEvents = true;

        var quiet = _quiet(game);
        var period = new QuietPeriod(quiet, _timing.Longest > quiet ? _timing.Longest : quiet);
        var started = Environment.TickCount64;
        TimeSpan Now() => TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
        period.Signal(Now()); // the game may have saved while nobody was watching
        TimeSpan? retryAt = null;
        var retries = 0;

        while (true)
        {
            var due = retryAt ?? period.Due;
            var wait = due is { } at ? at - Now() : _timing.FolderCheck;
            if (wait > _timing.FolderCheck) wait = _timing.FolderCheck;
            if (wait > TimeSpan.Zero && await SignalledAsync(events.Reader, wait, stop))
            {
                period.Signal(Now());
                (retryAt, retries) = (null, 0);
                Set(game, stop, WatchState.Settling);
            }
            if (Volatile.Read(ref lost) || !Directory.Exists(game.SavePath)) return;
            due = retryAt ?? period.Due;
            if (due is null || Now() < due) continue;

            try
            {
                Set(game, stop, WatchState.Saving);
                await _vault.BackupIfChangedAsync(game.Id, stop);
                period.Clear();
                (retryAt, retries) = (null, 0);
                Set(game, stop, WatchState.Watching);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                var problem = Problem.From(e) ?? new Problem("unexpected");
                Set(game, stop, problem is BusyProblem ? WatchState.Blocked : WatchState.Failed, (problem as BusyProblem)?.File, problem);
                // First soon, then more rarely. A new change starts from the beginning.
                var pause = TimeSpan.FromMilliseconds(Math.Min(_timing.LongestRetry.TotalMilliseconds, Math.Max(quiet.TotalMilliseconds, 100) * Math.Pow(2, Math.Min(retries, 10))));
                retryAt = Now() + pause;
                retries += 1;
            }
        }
    }

    private static async Task<bool> SignalledAsync(ChannelReader<bool> events, TimeSpan wait, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(wait);
        try
        {
            await events.ReadAsync(limit.Token);
            return true;
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            return false;
        }
    }

    public void Dispose()
    {
        Task[] running;
        lock (_gate)
        {
            _closed = true;
            foreach (var watcher in _watchers.Values) watcher.Stop.Cancel();
            running = _watchers.Values.Select(w => w.Work).ToArray();
            _watchers.Clear();
        }
        Task.WaitAll(running, TimeSpan.FromSeconds(30));
    }
}
