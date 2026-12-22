using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using GameSave.App;
using GameSave.Core;
using Xunit;

namespace GameSave.Tests;

public sealed class GameSaveTests : IDisposable
{
    private readonly string _tempRoot;

    public GameSaveTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"gamesave-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DeduplicatedSnapshots_StoreUnchangedBlobOnce_AndExportValidZip()
    {
        var saveDir = Path.Combine(_tempRoot, "saves-dedup");
        Directory.CreateDirectory(saveDir);
        File.WriteAllText(Path.Combine(saveDir, "slot1.sav"), "HERO_LEVEL_10_" + new string('Z', 1024));
        File.WriteAllText(Path.Combine(saveDir, "settings.ini"), "volume=0.8");

        using var db = new VaultDatabase(Path.Combine(_tempRoot, "vault.db"));
        var blobs = new BlobStore(Path.Combine(_tempRoot, "blobs"));
        var engine = new SnapshotEngine(db, blobs);

        var game = db.AddGame("Dedup RPG", "Steam", "999", "rpg.exe", saveDir);
        var s1 = engine.CreateSnapshot(game.Id, "Manual", "First");
        Assert.False(s1.HasAnomaly);
        Assert.Equal(2, s1.FileCount);
        Assert.True(s1.StoredBytes > 0);

        // Second snapshot with identical files must store 0 new bytes
        var s2 = engine.CreateSnapshot(game.Id, "Manual", "Second");
        Assert.Equal(0, s2.StoredBytes);
        Assert.Equal(2, blobs.GetStorageUsage().BlobCount);

        // Export ZIP and verify contents
        var zipBytes = blobs.ExportSnapshotAsZip(db.GetSnapshotFiles(s1.Id));
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        Assert.Equal(2, zip.Entries.Count);
        Assert.Contains(zip.Entries, e => e.FullName == "slot1.sav");
    }

    [Fact]
    public void CorruptedSaveGuard_FlagsZeroByteTruncation_AndProtectsHealthyHistory()
    {
        var saveDir = Path.Combine(_tempRoot, "saves-anom");
        Directory.CreateDirectory(saveDir);
        var savFile = Path.Combine(saveDir, "main.sav");
        File.WriteAllText(savFile, "VALID_SAVE_DATA_" + new string('A', 600));

        using var db = new VaultDatabase(Path.Combine(_tempRoot, "vault-anom.db"));
        var blobs = new BlobStore(Path.Combine(_tempRoot, "blobs-anom"));
        var engine = new SnapshotEngine(db, blobs);

        var game = db.AddGame("Crash Test RPG", "Standalone", "", "crash.exe", saveDir, maxVersions: 1);
        var healthy = engine.CreateSnapshot(game.Id, "Game Exit", "Healthy");
        Assert.False(healthy.HasAnomaly);

        // Simulate crash truncating save to 0 bytes
        File.WriteAllText(savFile, "");
        var corrupt = engine.CreateSnapshot(game.Id, "Game Exit", "After Crash");
        Assert.True(corrupt.HasAnomaly);
        Assert.Contains("Zero-byte truncation", corrupt.AnomalyReason);

        // Healthy snapshot must still exist (not evicted by anomaly snapshot even with maxVersions=1)
        Assert.NotNull(db.GetSnapshot(healthy.Id));
    }

    [Fact]
    public void SafeRestore_VerifiesBlobsBeforeTouchingLiveFolder_AndCreatesPreRestoreBackup()
    {
        var saveDir = Path.Combine(_tempRoot, "saves-restore");
        Directory.CreateDirectory(saveDir);
        var savFile = Path.Combine(saveDir, "hero.sav");
        File.WriteAllText(savFile, "GOOD_PROGRESS_CHAPTER_5");

        using var db = new VaultDatabase(Path.Combine(_tempRoot, "vault-r.db"));
        var blobs = new BlobStore(Path.Combine(_tempRoot, "blobs-r"));
        var engine = new SnapshotEngine(db, blobs);

        var game = db.AddGame("Restore Quest", "GOG", "123", "quest.exe", saveDir);
        var goodSnap = engine.CreateSnapshot(game.Id, "Manual", "Chapter 5");

        // Overwrite live file with newer/bad state
        File.WriteAllText(savFile, "BAD_STATE_AFTER_BUG");

        var preview = engine.PreviewRestore(goodSnap.Id);
        Assert.Equal(1, preview.OverwriteCount);
        Assert.Equal(0, preview.AddCount);

        var result = engine.RestoreSnapshot(goodSnap.Id);
        Assert.True(result.Succeeded);
        Assert.NotNull(result.PreRestoreSnapshotId);
        Assert.Equal("GOOD_PROGRESS_CHAPTER_5", File.ReadAllText(savFile));

        // Now tamper the stored blob and ensure restore aborts BEFORE changing live folder
        File.WriteAllText(savFile, "LIVE_UNTOUCHED");
        var snapFile = db.GetSnapshotFiles(goodSnap.Id).Single();
        var blobPath = blobs.GetBlobPath(snapFile.ContentSha256);
        File.WriteAllBytes(blobPath, Encoding.UTF8.GetBytes("CORRUPTED_GZIP_BYTES"));

        var failed = engine.RestoreSnapshot(goodSnap.Id);
        Assert.False(failed.Succeeded);
        Assert.Contains("integrity check failed", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("LIVE_UNTOUCHED", File.ReadAllText(savFile));

        var audit = blobs.AuditAllBlobs();
        Assert.Equal(1, audit.BlobsCorrupt);
    }

    [Fact]
    public void OfflineLauncherDiscovery_ParsesSteamVdfAcf_AndEpicItemFiles()
    {
        var steamRoot = Path.Combine(_tempRoot, "Steam");
        var steamApps = Path.Combine(steamRoot, "steamapps");
        Directory.CreateDirectory(steamApps);
        File.WriteAllText(Path.Combine(steamApps, "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" { \"path\" \"" + steamRoot.Replace("\\", "\\\\") + "\" } }");
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1245620.acf"), "\"AppState\" { \"appid\" \"1245620\" \"name\" \"Elden Ring\" \"installdir\" \"ELDEN RING\" }");

        var steamGames = LauncherDiscovery.DiscoverSteamLibrary(steamRoot);
        Assert.Single(steamGames);
        Assert.Equal("Elden Ring", steamGames[0].Title);
        Assert.Equal("1245620", steamGames[0].LauncherAppId);

        var epicDir = Path.Combine(_tempRoot, "EpicManifests");
        Directory.CreateDirectory(epicDir);
        File.WriteAllText(Path.Combine(epicDir, "hades.item"), "{\"DisplayName\":\"Hades\",\"AppName\":\"Minos\",\"InstallLocation\":\"C:\\\\Games\\\\Hades\"}");

        var epicGames = LauncherDiscovery.DiscoverEpicManifests(epicDir);
        Assert.Single(epicGames);
        Assert.Equal("Hades", epicGames[0].Title);
    }

    [Fact]
    public async Task LocalWebServer_EnforcesOriginAndContentType_AndLocalesMatchKeys()
    {
        var webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        var enDict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(webRoot, "locales", "en.json")))!;
        var trDict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(webRoot, "locales", "tr.json")))!;
        Assert.Equal(enDict.Keys.OrderBy(k => k), trDict.Keys.OrderBy(k => k));

        using var db = new VaultDatabase(Path.Combine(_tempRoot, "srv.db"));
        var blobs = new BlobStore(Path.Combine(_tempRoot, "srv-blobs"));
        var engine = new SnapshotEngine(db, blobs);
        using var server = new LocalWebServer(db, blobs, engine, _tempRoot, webRoot, port: 0);
        server.Start();

        using var http = new HttpClient();
        var stateRes = await http.GetAsync($"{server.BaseUrl}/api/state");
        Assert.Equal(HttpStatusCode.OK, stateRes.StatusCode);

        // Foreign Origin must be rejected with 403
        using var evilReq = new HttpRequestMessage(HttpMethod.Post, $"{server.BaseUrl}/api/audit")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        evilReq.Headers.Add("Origin", "https://evil.example");
        var evilRes = await http.SendAsync(evilReq);
        Assert.Equal(HttpStatusCode.Forbidden, evilRes.StatusCode);

        // Non-JSON Content-Type must be rejected with 415
        using var badCtReq = new HttpRequestMessage(HttpMethod.Post, $"{server.BaseUrl}/api/audit")
        {
            Content = new StringContent("hello", Encoding.UTF8, "text/plain")
        };
        var badCtRes = await http.SendAsync(badCtReq);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, badCtRes.StatusCode);
    }
}
