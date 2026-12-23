namespace GameSave.Tests;

public sealed class RulesTests : Place
{
    private static readonly DateTime Noon = new(2026, 3, 20, 12, 0, 0, DateTimeKind.Utc);
    private static Snapshot Snap(string id, double daysAgo, string trigger = Triggers.Auto, bool pinned = false, bool bad = false) => new(id, "g", Noon.AddDays(-daysAgo).ToString("O"), trigger, "", [], pinned,
        bad ? new Warning("emptied", new Dictionary<string, object>()) : null, 1, 1, 1, $"m-{id}");
    private static string[] Gone(int last, int days, params Snapshot[] all) => Retention.Choose(all, last, days, Noon, "", TimeZoneInfo.Utc).Select(s => s.Id).Order().ToArray();

    // ---- retention ----------------------------------------------------------------------------------------

    [Fact]
    public void Only_the_oldest_automatic_snapshots_go() =>
        Assert.Equal(["c", "d"], Gone(2, 0, Snap("a", 0), Snap("b", 1), Snap("c", 2), Snap("d", 3, Triggers.PreRestore)));

    [Fact]
    public void Pinned_and_manual_snapshots_never_go_and_do_not_count() =>
        Assert.Equal(["old"], Gone(1, 0, Snap("p", 0, pinned: true), Snap("m", 1, Triggers.Manual), Snap("new", 2), Snap("old", 3), Snap("p2", 300, pinned: true), Snap("m2", 400, Triggers.Manual)));

    [Fact]
    public void The_last_one_of_each_day_stays() =>
        Assert.Equal(["1b", "2b", "3"], Gone(1, 3, Snap("0", 0), Snap("1a", 1), Snap("1b", 1.2), Snap("2a", 2), Snap("2b", 2.3), Snap("3", 3)));

    [Fact]
    public void Suspicious_snapshots_do_not_push_out_healthy_ones()
    {
        var bad = Enumerable.Range(0, 8).Select(n => Snap($"bad{n}", n * 0.01, bad: true));
        Assert.Equal(["bad5", "bad6", "bad7"], Gone(1, 0, [.. bad, Snap("good", 5)]));
    }

    [Fact]
    public void The_snapshot_that_equals_the_folder_now_stays()
    {
        Snapshot[] all = [Snap("a", 0), Snap("b", 1), Snap("c", 2)];
        Assert.Equal(["b"], Retention.Choose(all, 1, 0, Noon, "m-c", TimeZoneInfo.Utc).Select(s => s.Id));
    }

    [Fact]
    public void Days_are_those_of_the_place_where_the_player_lives()
    {
        var istanbul = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");
        // 20:30 and 21:30 UTC are the same day in London and two days in Istanbul.
        Snapshot[] all = [Snap("now", 0), Snap("late", 1 - 9.5 / 24), Snap("early", 1 - 8.5 / 24)];
        Assert.Equal(["early"], Retention.Choose(all, 1, 3, Noon, "", TimeZoneInfo.Utc).Select(s => s.Id).Except(["late"]).Order());
        Assert.DoesNotContain("early", Retention.Choose(all, 1, 3, Noon, "", istanbul).Select(s => s.Id));
    }

    [Fact]
    public void Old_automatic_snapshots_and_their_blobs_really_disappear()
    {
        var game = AddGame(keepLast: 3);
        Write("slot.sav", "milestone");
        var pinned = Vault.BackupAsync(game.Id, "boss", ["boss"], pinned: true).Result;
        for (var n = 0; n < 6; n += 1)
        {
            Write("slot.sav", $"state {n}");
            Auto(game);
        }
        Assert.Equal(4, Vault.Snapshots(game.Id).Count);
        Assert.Equal(4, BlobCount);
        Assert.Equal(2, Vault.WouldPrune(game.Id, 1, 0));
        Vault.UpdateGame(game.Id, new GameInput(game.Title, game.Launcher, "", Saves, false, 1, 1, 0));
        Assert.Equal([pinned.Id], Vault.Snapshots(game.Id).Skip(1).Select(s => s.Id));
        Assert.Equal(2, BlobCount);
    }

    // ---- damaged saves ------------------------------------------------------------------------------------

    [Fact]
    public void An_emptied_file_is_recognised_and_a_person_can_say_that_it_is_right()
    {
        var game = AddGame();
        Write("slot.sav", new string('x', 600));
        Write("config.ini", "a=1");
        Assert.Null(Auto(game)!.Warning);
        Write("slot.sav", "");
        var bad = Auto(game)!;
        Assert.Equal("emptied", bad.Warning!.Key);
        Assert.Null(Auto(game)); // the same damage is not saved again and again
        Reopen();
        Assert.Equal("slot.sav", Vault.Snapshot(bad.Id).Warning!.Values["file"].ToString());
        Assert.Null(Vault.EditSnapshot(bad.Id, confirmHealthy: true).Warning);
        Write("config.ini", "a=2");
        Assert.Null(Auto(game)!.Warning);
    }

    [Fact]
    public void A_file_full_of_zero_bytes_is_recognised()
    {
        var game = AddGame();
        Write("slot.sav", new string('x', 300));
        Backup(game);
        File.WriteAllBytes(At("slot.sav"), new byte[300]);
        Assert.Equal("zeroed", Backup(game).Warning!.Key);
    }

    [Fact]
    public void Shrunk_and_missing_saves_are_recognised_but_normal_changes_are_not()
    {
        static IReadOnlyList<SavedFile> Files(params long[] sizes) => sizes.Select((s, n) => new SavedFile($"{n}.sav", s, Noon, $"{n}-{s}")).ToList();
        var none = new HashSet<string>();
        Assert.Equal("shrunk", Health.Check(Files(100, 10), none, Files(900, 100))!.Key);
        Assert.Equal("filesGone", Health.Check(Files(1000), none, Files(1000, 10, 10))!.Key);
        Assert.Null(Health.Check(Files(500, 100), none, Files(900, 100)));
        Assert.Null(Health.Check(Files(1, 1), none, Files(20, 20))); // tiny files say nothing
        Assert.Null(Health.Check(Files(1), none, null));
    }

    [Fact]
    public void After_a_restore_the_restored_state_is_the_measure()
    {
        var game = AddGame();
        Write("slot.sav", new string('a', 300));
        var small = Backup(game);
        Write("slot.sav", new string('b', 9000));
        Backup(game);
        Restore(small);
        Write("slot.sav", new string('c', 310));
        Assert.Null(Auto(game)!.Warning);
    }

    // ---- notes, tags, pins --------------------------------------------------------------------------------

    [Fact]
    public void Notes_and_tags_are_cleaned_limited_and_kept()
    {
        Write("a", "1");
        var snapshot = Backup(AddGame());
        var edited = Vault.EditSnapshot(snapshot.Id, "Son boss\r\nöncesi", [" Boss ", "boss", "", "İkinci  oyun"], true);
        Assert.Equal(("Son boss\nöncesi", true), (edited.Note, edited.Pinned));
        Assert.Equal(["Boss", "İkinci oyun"], edited.Tags);
        Assert.Equal(edited.Tags, Vault.Snapshot(snapshot.Id).Tags);
        Assert.Equal("Son boss\nöncesi", Vault.EditSnapshot(snapshot.Id, pinned: false).Note);
        Refused("textTooLong", () => Vault.EditSnapshot(snapshot.Id, new string('x', 501)));
        Refused("textTooLong", () => Vault.EditSnapshot(snapshot.Id, tags: [new string('x', 25)]));
        Refused("tooManyTags", () => Vault.EditSnapshot(snapshot.Id, tags: Enumerable.Range(0, 9).Select(n => $"t{n}")));
    }

    [Fact]
    public void A_pinned_snapshot_cannot_be_deleted()
    {
        Write("a", "1");
        var snapshot = Backup(AddGame());
        Vault.EditSnapshot(snapshot.Id, pinned: true);
        Refused("pinned", () => { Vault.DeleteSnapshot(snapshot.Id); return 0; });
        Vault.EditSnapshot(snapshot.Id, pinned: false);
        Vault.DeleteSnapshot(snapshot.Id);
        Assert.Equal(0, BlobCount);
    }

    // ---- folders ------------------------------------------------------------------------------------------

    [Fact]
    public void Dangerous_and_unsuitable_folders_are_refused()
    {
        void No(string key, string path) => Refused(key, () => Vault.AddGame(new GameInput("X", "", "", path)));
        No("pathNeeded", "  ");
        No("pathNotFull", "saves");
        No("pathNotFull", "C:saves");
        No("networkPath", @"\\server\share");
        No("networkPath", @"\\?\C:\Users");
        No("pathTooWide", Path.GetPathRoot(Saves)!);
        No("pathTooWide", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        No("pathTooWide", "%APPDATA%");
        No("pathTooWide", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"));
        No("pathIsVault", Vault.Root);
        No("pathIsVault", Path.Combine(Vault.Root, "blobs"));
        No("pathIsVault", Root); // contains the vault
        No("folderMissing", Path.Combine(Root, "nothing"));
        AddGame();
        No("pathUsed", Saves.ToUpperInvariant() + @"\");
        No("pathUsed", Path.GetDirectoryName(Saves)!);
        Assert.Single(Vault.Games());
    }

    [Theory]
    [InlineData("../x"), InlineData("a/../../x"), InlineData("C:/x"), InlineData("/x"), InlineData(@"a\..\x"), InlineData("a:stream"), InlineData("a/./b"), InlineData(""), InlineData("a//b"), InlineData("name. "), InlineData("a\0b")]
    public void Names_that_lead_somewhere_else_are_refused(string name) => Refused("unsafePath", () => SaveFolder.Inside(Saves, name));

    [Fact]
    public void Numbers_outside_the_limits_are_refused()
    {
        void No(GameInput input) => Refused("badNumber", () => Vault.AddGame(input));
        var good = new GameInput("X", "", "", Saves);
        No(good with { QuietSeconds = 0 });
        No(good with { KeepLast = 0 });
        No(good with { KeepDays = 366 });
        Refused("titleNeeded", () => Vault.AddGame(good with { Title = " \n " }));
    }
}
