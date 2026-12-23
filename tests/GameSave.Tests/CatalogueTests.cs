using Microsoft.Data.Sqlite;

namespace GameSave.Tests;

public sealed class CatalogueTests : Place
{
    private string Folder => Path.Combine(Root, "vault");

    private void Sql(string sql)
    {
        Directory.CreateDirectory(Folder);
        using var connection = new SqliteConnection($"Data Source={Path.Combine(Folder, "gamesave.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_vault_of_version_1_0_is_taken_over_with_a_copy_of_the_old_catalogue()
    {
        Write("slot.sav", "from the past");
        var stored = new BlobStore(Path.Combine(Folder, "blobs")).Store(At("slot.sav"), "slot.sav");
        // Exactly the tables of version 1.0.
        Sql($"""
            CREATE TABLE games (id TEXT PRIMARY KEY, title TEXT NOT NULL, launcher_type TEXT NOT NULL, launcher_app_id TEXT NOT NULL, exe_name TEXT NOT NULL, save_path TEXT NOT NULL,
                auto_on_exit INTEGER NOT NULL DEFAULT 1, max_versions INTEGER NOT NULL DEFAULT 20, created_utc TEXT NOT NULL);
            CREATE TABLE snapshots (id TEXT PRIMARY KEY, game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE, created_utc TEXT NOT NULL, trigger_type TEXT NOT NULL, label TEXT NOT NULL DEFAULT '',
                is_pinned INTEGER NOT NULL DEFAULT 0, has_anomaly INTEGER NOT NULL DEFAULT 0, anomaly_reason TEXT NOT NULL DEFAULT '', file_count INTEGER NOT NULL, logical_bytes INTEGER NOT NULL, stored_bytes INTEGER NOT NULL, manifest_sha256 TEXT NOT NULL);
            CREATE TABLE snapshot_files (snapshot_id TEXT NOT NULL REFERENCES snapshots(id) ON DELETE CASCADE, relative_path TEXT NOT NULL, file_size INTEGER NOT NULL, modified_utc TEXT NOT NULL, content_sha256 TEXT NOT NULL, PRIMARY KEY (snapshot_id, relative_path));
            CREATE TABLE integrity_audits (id TEXT PRIMARY KEY, run_utc TEXT NOT NULL, blobs_checked INTEGER NOT NULL, blobs_corrupt INTEGER NOT NULL, corrupt_hashes_json TEXT NOT NULL);
            INSERT INTO games VALUES ('game-1', 'Eski Oyun', 'Steam', '5', 'x.exe', '{Saves}', 1, 7, '2026-01-01T00:00:00.0000000Z');
            INSERT INTO snapshots VALUES ('snap-1', 'game-1', '2026-01-02T00:00:00.0000000Z', 'Manual', 'Not', 1, 0, '', 1, {stored.Size}, 1, 'm1');
            INSERT INTO snapshots VALUES ('snap-2', 'game-1', '2026-01-03T00:00:00.0000000Z', 'Game Exit', '', 0, 1, 'Zero-byte truncation', 0, 0, 0, 'm2');
            INSERT INTO snapshot_files VALUES ('snap-1', 'slot.sav', {stored.Size}, '2026-01-02T00:00:00.0000000Z', '{stored.Sha256}');
            """);

        var game = Assert.Single(Vault.Games());
        Assert.Equal(("Eski Oyun", false, 7, 14), (game.Title, game.Watch, game.KeepLast, game.KeepDays));
        var snapshots = Vault.Snapshots();
        Assert.Equal((Triggers.Auto, "older"), (snapshots[0].Trigger, snapshots[0].Warning!.Key));
        Assert.Equal((Triggers.Manual, "Not", true), (snapshots[1].Trigger, snapshots[1].Note, snapshots[1].Pinned));
        Write("slot.sav", "today");
        Restore(snapshots[1]);
        Assert.Equal("from the past", Read("slot.sav"));
        Assert.True(File.Exists(Path.Combine(Folder, "gamesave.db.v1.bak")));
        Reopen();
        Assert.Equal(3, Vault.Snapshots().Count);
    }

    [Fact]
    public void A_vault_of_a_newer_version_is_not_touched()
    {
        Sql("PRAGMA user_version = 99;");
        Refused("vaultTooNew", () => Vault);
        Refused("vaultTooNew", () => Vault); // and the lock was given back
    }

    [Fact]
    public void A_damaged_catalogue_is_reported_and_not_overwritten()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "gamesave.db"), new string('x', 9000));
        Refused("catalogueDamaged", () => Vault);
        Assert.Equal(9000, new FileInfo(Path.Combine(Folder, "gamesave.db")).Length);
    }

    [Fact]
    public void Two_programs_cannot_use_a_vault_at_the_same_time()
    {
        _ = Vault;
        Refused("vaultInUse", () => new Vault(Folder));
        Reopen();
        _ = Vault;
    }

    [Fact]
    public void Snapshots_keep_their_order_even_if_the_clock_is_set_back()
    {
        var game = AddGame();
        Write("a", "1");
        var first = Backup(game);
        Time.Ahead = TimeSpan.FromSeconds(-20);
        Write("a", "2");
        var second = Backup(game);
        Assert.Equal([second.Id, first.Id], Vault.Snapshots().Select(s => s.Id));
    }

    [Fact]
    public void Launchers_are_read_without_trusting_their_files()
    {
        var steam = Path.Combine(Root, "Steam");
        var apps = Directory.CreateDirectory(Path.Combine(steam, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), $"\"libraryfolders\" {{ \"0\" {{ \"path\" \"{steam.Replace(@"\", @"\\")}\" }} \"1\" {{ \"path\" \"Q:\\\\nothing\" }} }}");
        File.WriteAllText(Path.Combine(apps, "appmanifest_1.acf"), "\"AppState\" { \"appid\" \"1245620\" \"name\" \"Elden Ring\" \"installdir\" \"ELDEN RING\" }");
        File.WriteAllText(Path.Combine(apps, "appmanifest_2.acf"), "broken");
        File.WriteAllText(Path.Combine(apps, "appmanifest_3.acf"), "\"AppState\" { \"appid\" \"3\" \"name\" \"Bilinmeyen Oyun\" \"installdir\" \"x\" }");
        var found = LauncherDiscovery.DiscoverSteamLibrary(steam);
        Assert.Equal([("Elden Ring", true), ("Bilinmeyen Oyun", false)], found.OrderByDescending(f => f.Title).Select(f => (f.Title, f.IsKnownPath)));

        var epic = Directory.CreateDirectory(Path.Combine(Root, "Epic")).FullName;
        File.WriteAllText(Path.Combine(epic, "a.item"), """{"DisplayName":"Hades","AppName":"Min","InstallLocation":"C:\\Games\\Hades"}""");
        File.WriteAllText(Path.Combine(epic, "b.item"), "{ broken");
        File.WriteAllText(Path.Combine(epic, "c.item"), """{"DisplayName":5}""");
        Assert.Equal("Hades", Assert.Single(LauncherDiscovery.DiscoverEpicManifests(epic)).Title);
        Assert.All(LauncherDiscovery.GetBundledTemplates(), t => Assert.DoesNotContain('%', t.ResolvedPath));
    }
}
