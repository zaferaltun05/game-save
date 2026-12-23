namespace GameSave.Tests;

public sealed class SentryTests : Place
{
    private Sentry? _sentry;
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(300);

    private Game Watch(TimeSpan? quiet = null, TimeSpan? longest = null)
    {
        var game = AddGame(watch: true);
        _sentry = new Sentry(Vault, new SentryTiming(longest ?? TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500)), _ => quiet ?? Quiet);
        _sentry.Sync();
        return game;
    }
    private WatchStatus? Status(Game game) => _sentry!.Status.GetValueOrDefault(game.Id);
    private Task Rests(Game game) => Until(() => Status(game)?.State == WatchState.Watching, "watching");
    private string Content(Snapshot s, string name)
    {
        using var zip = new System.IO.Compression.ZipArchive(Vault.ExportAsync(s.Id).Result);
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    [Fact]
    public void The_quiet_period_starts_again_with_every_change_but_not_for_ever()
    {
        static TimeSpan S(double s) => TimeSpan.FromSeconds(s);
        var period = new QuietPeriod(S(5), S(20));
        Assert.Null(period.Due);
        period.Signal(S(1));
        Assert.Equal(S(6), period.Due);
        period.Signal(S(4));
        Assert.Equal(S(9), period.Due);
        for (var t = 5; t < 30; t += 1) period.Signal(S(t));
        Assert.Equal(S(21), period.Due);
        period.Clear();
        Assert.False(period.IsPending);
        period.Signal(S(100));
        Assert.Equal(S(105), period.Due);
    }

    [Fact]
    public async Task What_happened_while_nobody_watched_is_saved_at_the_start()
    {
        Write("slot.sav", "1");
        var game = Watch();
        await Until(() => Vault.Snapshots().Count == 1, "first snapshot");
        Assert.Equal(Triggers.Auto, Vault.Snapshots()[0].Trigger);
        await Rests(game);
        _sentry!.Dispose();
        _sentry = new Sentry(Vault, null, _ => Quiet);
        _sentry.Sync();
        await Rests(game);
        Assert.Single(Vault.Snapshots()); // nothing new, so nothing saved
    }

    [Fact]
    public async Task Many_writes_become_one_snapshot_of_the_last_state()
    {
        Write("slot.sav", "0");
        var game = Watch();
        await Until(() => Vault.Snapshots().Count == 1, "first snapshot");
        for (var n = 1; n <= 25; n += 1)
        {
            Write("slot.sav", $"state {n}");
            await Task.Delay(20);
        }
        await Until(() => Vault.Snapshots().Count == 2, "second snapshot");
        await Rests(game);
        await Task.Delay(600);
        Assert.Equal(2, Vault.Snapshots().Count);
        Assert.Equal("state 25", Content(Vault.Snapshots()[0], "slot.sav"));
    }

    [Fact]
    public async Task A_half_written_file_is_reported_and_saved_only_when_it_is_complete()
    {
        Write("slot.sav", "old");
        var game = Watch();
        await Until(() => Vault.Snapshots().Count == 1, "first snapshot");
        await using (var writer = new FileStream(At("slot.sav"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            await writer.WriteAsync("first half "u8.ToArray());
            await writer.FlushAsync();
            await Until(() => Status(game) is { State: WatchState.Blocked, File: "slot.sav" }, "blocked");
            await Task.Delay(900); // several attempts
            Assert.Single(Vault.Snapshots());
            await writer.WriteAsync("second half"u8.ToArray());
        }
        await Until(() => Vault.Snapshots().Count == 2, "complete snapshot");
        Assert.Equal("first half second half", Content(Vault.Snapshots()[0], "slot.sav"));
        await Rests(game);
    }

    [Fact]
    public async Task A_game_that_writes_all_the_time_never_gives_a_mixed_snapshot()
    {
        // Each save consists of two files that belong together and are written with a pause in between.
        var number = 0;
        void Save(string text)
        {
            foreach (var name in new[] { "head.sav", "body.sav" })
            {
                for (var tries = 0; ; tries += 1)
                {
                    try { File.WriteAllText(At(name), text); break; }
                    catch (IOException) when (tries < 200) { Thread.Sleep(2); }
                }
                Thread.Sleep(30);
            }
        }
        Save("0");
        Watch();
        await Until(() => Vault.Snapshots().Count == 1, "first snapshot");
        for (var burst = 0; burst < 5; burst += 1)
        {
            for (var n = 0; n < 8; n += 1) await Task.Run(() => Save($"{++number}"));
            var before = burst + 1;
            await Until(() => Vault.Snapshots().Count > before, "snapshot after a burst");
        }
        Assert.Equal(6, Vault.Snapshots().Count);
        Assert.All(Vault.Snapshots(), s => Assert.Equal(Content(s, "head.sav"), Content(s, "body.sav")));
    }

    [Fact]
    public async Task Constant_changes_are_saved_after_the_longest_wait()
    {
        Write("slot.sav", "0");
        Watch(quiet: TimeSpan.FromSeconds(1), longest: TimeSpan.FromSeconds(2));
        await Until(() => Vault.Snapshots().Count == 1, "first snapshot");
        using var stop = new CancellationTokenSource();
        var writer = Task.Run(async () =>
        {
            for (var n = 0; !stop.IsCancellationRequested; n += 1)
            {
                try { Write("slot.sav", $"{n}"); } catch (IOException) { }
                await Task.Delay(300);
            }
        });
        await Until(() => Vault.Snapshots().Count >= 2, "snapshot in spite of constant changes");
        stop.Cancel();
        await writer;
    }

    [Fact]
    public async Task Created_renamed_and_deleted_files_in_new_folders_are_noticed()
    {
        Write("a.sav", "1");
        var game = Watch();
        async Task Next(int count, Action change)
        {
            await Until(() => Vault.Snapshots().Count == count && Status(game)?.State == WatchState.Watching, $"{count} snapshots");
            change();
        }
        await Next(1, () => Write("profil/slot 2/b.sav", "2"));
        await Next(2, () => File.Move(At("a.sav"), At("c.sav")));
        await Next(3, () => File.Delete(At("profil/slot 2/b.sav")));
        await Next(4, () => { });
        Assert.Equal(["c.sav"], Vault.Files(Vault.Snapshots()[0].Id).Select(f => f.Path));
    }

    [Fact]
    public async Task The_watcher_does_not_take_a_restore_for_progress()
    {
        Write("slot.sav", "1");
        var game = Watch();
        await Until(() => Vault.Snapshots().Count == 1, "first");
        Write("slot.sav", "2");
        await Until(() => Vault.Snapshots().Count == 2, "second");
        await Rests(game);
        await Vault.RestoreAsync(Vault.Snapshots()[1].Id);
        await Task.Delay(1000);
        await Rests(game);
        Assert.Equal(2, Vault.Snapshots().Count);
        Write("slot.sav", "3");
        await Until(() => Vault.Snapshots().Count == 3, "progress after the restore");
    }

    [Fact]
    public async Task A_folder_that_disappears_and_returns_is_watched_again()
    {
        Write("slot.sav", "1");
        var game = Watch();
        await Rests(game);
        Directory.Delete(Saves, true);
        await Until(() => Status(game)?.State == WatchState.Missing, "missing");
        Write("slot.sav", "2");
        await Until(() => Vault.Snapshots().Count == 2, "snapshot after the return");
        Write("slot.sav", "3");
        await Until(() => Vault.Snapshots().Count == 3, "changes after the return");
    }

    [Fact]
    public async Task An_empty_folder_is_a_reason_to_tell_not_to_save()
    {
        Write("slot.sav", "1");
        var game = Watch();
        await Rests(game);
        File.Delete(At("slot.sav"));
        await Until(() => Status(game) is { State: WatchState.Failed, ProblemKey: "folderEmpty" }, "told");
        Assert.Single(Vault.Snapshots());
    }

    [Fact]
    public async Task Switching_off_stops_the_watcher_and_other_games_go_on()
    {
        Write("slot.sav", "1");
        var game = Watch();
        var folder = Directory.CreateDirectory(Path.Combine(Root, "second")).FullName;
        File.WriteAllText(Path.Combine(folder, "a"), "1");
        var second = Vault.AddGame(new GameInput("Second", "", "", folder, true, 1));
        _sentry!.Sync();
        await Rests(game);
        await Rests(second);
        Vault.UpdateGame(game.Id, new GameInput(game.Title, "", "", Saves, false, 1));
        _sentry.Sync();
        Assert.Null(Status(game));
        Write("slot.sav", "2");
        File.WriteAllText(Path.Combine(folder, "a"), "2");
        await Until(() => Vault.Snapshots(second.Id).Count == 2, "second game");
        Assert.Single(Vault.Snapshots(game.Id));
    }

    public override void Dispose()
    {
        _sentry?.Dispose();
        base.Dispose();
    }
}
