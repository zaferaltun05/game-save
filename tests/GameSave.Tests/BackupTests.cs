using System.IO.Compression;

namespace GameSave.Tests;

public sealed class BackupTests : Place
{
    [Fact]
    public void Same_content_is_stored_once_across_files_and_snapshots()
    {
        Write("a.sav", new string('A', 5000));
        Write("kopya/a.sav", new string('A', 5000));
        var game = AddGame();
        var first = Backup(game);
        var second = Backup(game);
        Assert.Equal((2, 10_000L), (first.FileCount, first.LogicalBytes));
        Assert.Equal(1, BlobCount);
        Assert.InRange(first.StoredBytes, 1, 200);
        Assert.Equal(0, second.StoredBytes);
        Assert.Equal(first.Manifest, second.Manifest);
    }

    [Fact]
    public void Every_byte_comes_back_from_a_large_file()
    {
        var data = new byte[3_000_001];
        new Random(5).NextBytes(data);
        File.WriteAllBytes(At("world.bin"), data);
        var snapshot = Backup(AddGame());
        File.WriteAllText(At("world.bin"), "gone");
        Restore(snapshot);
        Assert.Equal(data, File.ReadAllBytes(At("world.bin")));
    }

    [Fact]
    public void Turkish_names_and_empty_files_and_deep_folders_are_kept()
    {
        Write("bölüm 1/İğdır/ışık.sav", "şçöğü");
        Write("boş.flag", "");
        var snapshot = Backup(AddGame(), "  Şafak öncesi 🎮  ");
        Assert.Equal(["boş.flag", "bölüm 1/İğdır/ışık.sav"], Vault.Files(snapshot.Id).Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal("Şafak öncesi 🎮", snapshot.Note);
        Reopen();
        Assert.Equal("Şafak öncesi 🎮", Vault.Snapshot(snapshot.Id).Note);
    }

    [Fact]
    public void A_file_open_for_writing_is_never_saved()
    {
        Write("slot.sav", "complete");
        var game = AddGame();
        using (var writer = new FileStream(At("slot.sav"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write("half"u8);
            writer.Flush();
            Refused("busy", () => Backup(game));
        }
        Assert.Empty(Vault.Snapshots());
        Assert.Equal(0, BlobCount);
        Assert.Equal(1, Backup(game).FileCount);
    }

    [Fact]
    public async Task A_manual_backup_waits_until_the_game_has_finished()
    {
        Write("slot.sav", "old");
        var game = AddGame();
        var writer = new FileStream(At("slot.sav"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        writer.Write("first half,"u8);
        writer.Flush();
        var backup = Vault.BackupAsync(game.Id, patience: TimeSpan.FromSeconds(20));
        await Task.Delay(400);
        Assert.False(backup.IsCompleted);
        writer.Write("second half"u8);
        writer.Dispose();
        var snapshot = await backup;
        File.WriteAllText(At("slot.sav"), "x");
        Restore(snapshot);
        Assert.Equal("first half,second half", Read("slot.sav"));
    }

    [Theory]
    [InlineData("rewrite"), InlineData("add"), InlineData("delete"), InlineData("rename"), InlineData("open")]
    public void A_change_while_reading_throws_the_attempt_away(string what)
    {
        Write("a.sav", "a1");
        Write("b.sav", "b1");
        var blobs = new BlobStore(Path.Combine(Root, "blobs"));
        FileStream? open = null;
        Assert.Throws<BusyProblem>(() => SaveFolder.Take(Saves, blobs, default, () =>
        {
            if (what == "rewrite") Write("b.sav", "b2"); // same length, so only the time tells
            if (what == "add") Write("c.sav", "c");
            if (what == "delete") File.Delete(At("a.sav"));
            if (what == "rename") File.Move(At("a.sav"), At("z.sav"));
            if (what == "open") open = new FileStream(At("a.sav"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        }));
        open?.Dispose();
        Assert.Equal(0, blobs.Usage().Count);
        Assert.NotEmpty(SaveFolder.Take(Saves, blobs).Files);
    }

    [Fact]
    public void Reading_does_not_stop_the_game_from_writing_renaming_or_deleting()
    {
        Write("slot.sav", "one");
        using var reading = SaveFolderOpen(At("slot.sav"));
        File.WriteAllText(At("slot.sav"), "two");
        File.Move(At("slot.sav"), At("slot.bak"));
        File.Delete(At("slot.bak"));

        static FileStream SaveFolderOpen(string path) => (FileStream)typeof(SaveFolder).GetMethod("OpenShared", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [path, "slot.sav"])!;
    }

    [Fact]
    public void An_empty_or_missing_folder_is_no_backup()
    {
        var game = AddGame();
        Refused("folderEmpty", () => Backup(game));
        Directory.Delete(Saves);
        Refused("folderMissing", () => Backup(game));
        Assert.Empty(Vault.Snapshots());
    }

    [Fact]
    public void Links_out_of_the_folder_are_not_followed()
    {
        var outside = Directory.CreateDirectory(Path.Combine(Root, "private")).FullName;
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
        Write("slot.sav", "1");
        // A junction needs no special rights, unlike a symbolic link.
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/d", "/c", "mklink", "/J", At("link"), outside]) { RedirectStandardOutput = true, CreateNoWindow = true })!) p.WaitForExit();
        Assert.True(Directory.Exists(At("link")));
        Assert.Equal(["slot.sav"], Vault.Files(Backup(AddGame()).Id).Select(f => f.Path));
        Directory.Delete(At("link"));
    }

    [Fact]
    public void A_damaged_blob_is_replaced_by_the_next_backup_of_the_same_content()
    {
        Write("slot.sav", "important");
        var game = AddGame();
        var first = Backup(game);
        File.WriteAllText(BlobOf(first, "slot.sav"), "rubbish");
        Assert.Single(Vault.AuditAsync().Result.Damaged);
        Assert.Equal([first.Id], Vault.DamagedSnapshots());
        Backup(game);
        Assert.Empty(Vault.DamagedSnapshots());
        Write("slot.sav", "other");
        Restore(first);
        Assert.Equal("important", Read("slot.sav"));
    }

    [Fact]
    public void The_audit_finds_damaged_and_missing_blobs_and_names_the_snapshots()
    {
        Write("a.sav", "aaa");
        Write("b.sav", "bbb");
        var game = AddGame();
        var both = Backup(game);
        File.Delete(At("a.sav"));
        var onlyB = Backup(game);
        File.Delete(BlobOf(both, "a.sav"));
        var audit = Vault.AuditAsync().Result;
        Assert.Equal((2, 0, 1), (audit.Checked, audit.Damaged.Count, audit.Missing.Count));
        Assert.Equal([both.Id], Vault.DamagedSnapshots());
        using (var blob = File.OpenWrite(BlobOf(onlyB, "b.sav"))) { blob.Position = 12; blob.WriteByte(0xEE); }
        Assert.Single(Vault.AuditAsync().Result.Damaged);
        Assert.Equal(2, Vault.DamagedSnapshots().Count);
    }

    [Fact]
    public void The_exported_zip_contains_the_files_and_leaves_nothing_behind()
    {
        Write("bölüm/ışık.sav", "içerik");
        var snapshot = Backup(AddGame());
        using (var stream = Vault.ExportAsync(snapshot.Id).Result)
        using (var zip = new ZipArchive(stream))
        {
            var entry = Assert.Single(zip.Entries);
            Assert.Equal("bölüm/ışık.sav", entry.FullName);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("içerik", reader.ReadToEnd());
        }
        File.WriteAllText(BlobOf(snapshot, "bölüm/ışık.sav"), "rubbish");
        Assert.Equal("blobDamaged", Assert.IsType<Problem>(Assert.Throws<AggregateException>(() => Vault.ExportAsync(snapshot.Id).Result).InnerException).Key);
        Assert.Empty(Directory.GetFiles(Path.Combine(Root, "vault"), "*.tmp"));
    }

    [Fact]
    public async Task Backups_of_many_games_at_the_same_time_do_not_disturb_each_other()
    {
        var games = Enumerable.Range(0, 6).Select(n =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(Root, $"game{n}")).FullName;
            return (Folder: folder, Game: Vault.AddGame(new GameInput($"Game {n}", "GOG", "", folder, false, 1, 2, 0)));
        }).ToList();
        await Parallel.ForEachAsync(games, async (g, _) =>
        {
            for (var n = 0; n < 12; n += 1)
            {
                File.WriteAllText(Path.Combine(g.Folder, "slot.sav"), $"shared {n % 3}"); // the same blobs come and go in all games
                await Vault.BackupIfChangedAsync(g.Game.Id);
            }
        });
        var audit = await Vault.AuditAsync();
        Assert.Empty(audit.Damaged);
        Assert.Empty(audit.Missing);
        Assert.All(games, g => Assert.Equal(2, Vault.Snapshots(g.Game.Id).Count));
    }

    [Fact]
    public void Deleting_a_game_frees_its_blobs_but_not_the_shared_ones()
    {
        Write("slot.sav", "shared");
        var first = AddGame();
        Backup(first);
        var folder = Directory.CreateDirectory(Path.Combine(Root, "second")).FullName;
        File.WriteAllText(Path.Combine(folder, "a"), "shared");
        File.WriteAllText(Path.Combine(folder, "b"), "own");
        var second = Vault.AddGame(new GameInput("Second", "", "", folder));
        Backup(second);
        Assert.Equal(2, BlobCount);
        Vault.DeleteGame(second.Id);
        Assert.Equal(1, BlobCount);
        Assert.True(File.Exists(Path.Combine(folder, "b")));
        Assert.Empty(Vault.AuditAsync().Result.Missing);
    }
}
