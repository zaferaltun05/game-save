namespace GameSave.Tests;

public sealed class RestoreTests : Place
{
    private Dictionary<string, string> Now() => Directory.GetFiles(Saves, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(Saves, f).Replace('\\', '/'), File.ReadAllText);

    [Fact]
    public void The_folder_becomes_exactly_the_snapshot_and_the_state_before_is_kept()
    {
        Write("slot1.sav", "chapter 5");
        Write("slots/slot2.sav", "other");
        var game = AddGame();
        var good = Backup(game);
        var time = File.GetLastWriteTimeUtc(At("slot1.sav"));
        Write("slot1.sav", "broken");
        File.Delete(At("slots/slot2.sav"));
        Write("new/extra.sav", "newer");

        var result = Restore(good);
        Assert.Equal((2, 1), (result.Written, result.Removed));
        Assert.Equal(new Dictionary<string, string> { ["slot1.sav"] = "chapter 5", ["slots/slot2.sav"] = "other" }, Now());
        Assert.Equal(time, File.GetLastWriteTimeUtc(At("slot1.sav")));
        Assert.False(Directory.Exists(At("new")));

        Restore(Vault.Snapshot(result.SafetySnapshotId!));
        Assert.Equal(new Dictionary<string, string> { ["slot1.sav"] = "broken", ["new/extra.sav"] = "newer" }, Now());
    }

    [Fact]
    public void Extra_files_stay_if_wanted()
    {
        Write("slot1.sav", "1");
        var good = Backup(AddGame());
        Write("extra.sav", "x");
        Assert.Equal(0, Restore(good, keepExtra: true).Removed);
        Assert.Equal("x", Read("extra.sav"));
    }

    [Fact]
    public void A_state_that_is_already_saved_gets_no_second_safety_snapshot()
    {
        Write("slot.sav", "1");
        var game = AddGame();
        var one = Backup(game);
        Write("slot.sav", "2");
        Backup(game);
        Assert.Null(Restore(one).SafetySnapshotId);
        Assert.Equal((0, 0), (Restore(one).Written, Restore(one).Removed));
        Assert.Equal(2, Vault.Snapshots().Count);
    }

    [Fact]
    public void The_safety_snapshot_never_pushes_out_the_one_being_restored()
    {
        Write("slot.sav", "1");
        var game = AddGame(keepLast: 1);
        var old = Auto(game)!;
        Write("slot.sav", "2");
        Restore(old);
        Assert.Equal("1", Read("slot.sav"));
        Assert.NotNull(Vault.Snapshot(old.Id));
    }

    [Fact]
    public void A_damaged_snapshot_changes_nothing()
    {
        Write("a.sav", "a");
        Write("b.sav", "b");
        var good = Backup(AddGame());
        Write("a.sav", "live a");
        Write("b.sav", "live b");
        File.WriteAllText(BlobOf(good, "b.sav"), "rubbish");
        Assert.Equal("snapshotDamaged", Assert.ThrowsAny<Problem>(() => Restore(good)).Key);
        Assert.Equal(new Dictionary<string, string> { ["a.sav"] = "live a", ["b.sav"] = "live b" }, Now());
        Assert.Single(Vault.Snapshots());
    }

    [Fact]
    public void A_locked_file_stops_the_restore_before_it_begins()
    {
        Write("a.sav", "a");
        Write("b.sav", "b");
        var good = Backup(AddGame());
        Write("a.sav", "live a");
        Write("b.sav", "live b");
        using (new FileStream(At("b.sav"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) Assert.Equal("busy", Assert.ThrowsAny<Problem>(() => Restore(good)).Key);
        Assert.Equal(new Dictionary<string, string> { ["a.sav"] = "live a", ["b.sav"] = "live b" }, Now());
    }

    /// <summary>The restore below consists of six steps; it is stopped before each of them.</summary>
    private (BlobStore Blobs, IReadOnlyList<SavedFile> Wanted, IReadOnlyList<SavedFile> Live, Dictionary<string, string> Before, Dictionary<string, string> After) Prepare()
    {
        var blobs = new BlobStore(Path.Combine(Root, "blobs"));
        Write("same.sav", "same");
        Write("changed.sav", "wanted");
        Write("folder/changed.sav", "wanted too");
        Write("missing/ş.sav", "wanted three");
        var (wanted, after) = (SaveFolder.Take(Saves, blobs).Files, Now());
        Write("changed.sav", "live");
        Write("folder/changed.sav", "live too");
        Directory.Delete(At("missing"), true);
        Write("extra/x.sav", "live extra");
        return (blobs, wanted, SaveFolder.Look(Saves), Now(), after);
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6)]
    public void An_error_at_any_step_brings_everything_back(int failAt)
    {
        var (blobs, wanted, live, before, _) = Prepare();
        var step = 0;
        Assert.Throws<IOException>(() => Restorer.Apply(Saves, wanted, live, false, blobs, _ => { if (++step == failAt) throw new IOException("test"); }));
        Assert.Equal(failAt, step);
        Assert.Equal(before, Now());
        Assert.Empty(Directory.GetDirectories(Saves, ".gamesave*"));
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6)]
    public void After_a_power_loss_at_any_step_the_next_start_brings_everything_back(int stopAt)
    {
        var (blobs, wanted, live, before, _) = Prepare();
        var frozen = Path.Combine(Root, "frozen");
        var step = 0;
        Assert.Throws<IOException>(() => Restorer.Apply(Saves, wanted, live, false, blobs, _ =>
        {
            if (++step != stopAt) return;
            Copy(Saves, frozen); // exactly what would be on the disk
            throw new IOException("test");
        }));
        Directory.Delete(Saves, true);
        Copy(frozen, Saves);
        Assert.True(Restorer.Recover(Saves));
        Assert.Equal(before, Now());
        Assert.False(Restorer.Recover(Saves));
    }

    [Fact]
    public void Recovery_keeps_what_the_game_saved_after_the_interruption()
    {
        var (blobs, wanted, live, _, _) = Prepare();
        var (step, frozen) = (0, Path.Combine(Root, "frozen"));
        Assert.Throws<IOException>(() => Restorer.Apply(Saves, wanted, live, false, blobs, _ =>
        {
            if (++step != 6) return;
            Copy(Saves, frozen);
            throw new IOException("test");
        }));
        Directory.Delete(Saves, true);
        Copy(frozen, Saves);
        var placed = Directory.GetFiles(Saves, "changed.sav", SearchOption.AllDirectories).First(f => !f.Contains(".gamesave"));
        File.WriteAllText(placed, "new progress");
        Restorer.Recover(Saves);
        Assert.Equal("new progress", File.ReadAllText(placed));
    }

    [Fact]
    public void A_restore_that_works_leaves_no_traces()
    {
        var (blobs, wanted, live, _, after) = Prepare();
        Assert.Equal((3, 1), Restorer.Apply(Saves, wanted, live, false, blobs));
        Assert.Equal(after, Now());
        Assert.False(Directory.Exists(At("extra")));
        Assert.Empty(Directory.GetDirectories(Saves, ".gamesave*"));
    }

    [Fact]
    public void The_vault_repairs_an_interrupted_restore_before_the_next_backup()
    {
        Write("a.sav", "one");
        var game = AddGame();
        Backup(game);
        var work = At($"{SaveFolder.WorkPrefix}test");
        Directory.CreateDirectory(Path.Combine(work, "old"));
        File.Move(At("a.sav"), Path.Combine(work, "old", "a.sav"));
        File.WriteAllText(Path.Combine(work, "journal.json"), "[]");
        Assert.Null(Auto(game));
        Assert.Equal("one", Read("a.sav"));
    }

    [Fact]
    public void Read_only_files_can_be_replaced_and_removed()
    {
        Write("a.sav", "1");
        var good = Backup(AddGame());
        Write("a.sav", "2");
        Write("b.sav", "x");
        File.SetAttributes(At("a.sav"), FileAttributes.ReadOnly);
        File.SetAttributes(At("b.sav"), FileAttributes.ReadOnly);
        Restore(good);
        Assert.Equal(new Dictionary<string, string> { ["a.sav"] = "1" }, Now());
    }

    [Fact]
    public void A_name_can_be_a_file_in_one_state_and_a_folder_in_the_other()
    {
        Write("slot", "file");
        var game = AddGame();
        var file = Backup(game);
        File.Delete(At("slot"));
        Write("slot/data", "folder");
        var folder = Backup(game);
        Restore(file);
        Assert.Equal(new Dictionary<string, string> { ["slot"] = "file" }, Now());
        Restore(folder);
        Assert.Equal(new Dictionary<string, string> { ["slot/data"] = "folder" }, Now());
    }

    [Fact]
    public void A_deleted_save_folder_is_made_again()
    {
        Write("slots/a.sav", "1");
        var good = Backup(AddGame());
        Directory.Delete(Saves, true);
        Restore(good);
        Assert.Equal("1", Read("slots/a.sav"));
    }

    private static void Copy(string from, string to)
    {
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories).Prepend(from)) Directory.CreateDirectory(folder.Replace(from, to));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, file.Replace(from, to));
    }
}
