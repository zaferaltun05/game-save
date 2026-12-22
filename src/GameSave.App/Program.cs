using System.Diagnostics;
using GameSave.Core;

namespace GameSave.App;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        int port = 43210;
        string vaultDir = Path.Combine(AppContext.BaseDirectory, "vault");
        bool openBrowser = true;
        bool selfCheck = false;
        bool seedSample = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p):
                    port = p; i++; break;
                case "--vault" when i + 1 < args.Length:
                    vaultDir = args[++i]; break;
                case "--no-browser":
                    openBrowser = false; break;
                case "--self-check":
                    selfCheck = true; openBrowser = false; port = 0; break;
                case "--seed-sample":
                    seedSample = true; break;
            }
        }

        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        Directory.CreateDirectory(vaultDir);

        using var db = new VaultDatabase(Path.Combine(vaultDir, "gamesave.db"));
        var blobs = new BlobStore(Path.Combine(vaultDir, "blobs"));
        var engine = new SnapshotEngine(db, blobs);

        if (seedSample && db.ListGames().Count == 0)
        {
            var sampleDir = Path.Combine(vaultDir, "sample-saves", "ChronoOdyssey");
            Directory.CreateDirectory(sampleDir);
            File.WriteAllText(Path.Combine(sampleDir, "slot1.sav"),
                "CHRONO_ODYSSEY_SAVE_V1\nHero=Aria\nLevel=42\nZone=EmeraldCitadel\nGold=18450\n" + new string('A', 512));
            File.WriteAllText(Path.Combine(sampleDir, "profile.cfg"), "difficulty=hard\nautosave=true\nchapter=7\n");
            var g1 = db.AddGame("Chrono Odyssey (Sample)", "Steam", "1245620", "chrono.exe", sampleDir, true, 15);
            var s1 = engine.CreateSnapshot(g1.Id, "Game Exit", "Chapter 7 — Emerald Citadel");
            db.TogglePin(s1.Id);

            // Second snapshot after normal progression
            File.WriteAllText(Path.Combine(sampleDir, "slot1.sav"),
                "CHRONO_ODYSSEY_SAVE_V1\nHero=Aria\nLevel=43\nZone=ObsidianKeep\nGold=21900\n" + new string('B', 640));
            engine.CreateSnapshot(g1.Id, "Manual", "Before Final Boss");

            // Simulate a crash-corrupted zero-byte save so the Anomaly Guard badge is visible
            File.WriteAllText(Path.Combine(sampleDir, "slot1.sav"), "");
            engine.CreateSnapshot(g1.Id, "Game Exit", "Crash Auto-Capture");

            // Restore live file cleanly so sample folder stays valid
            File.WriteAllText(Path.Combine(sampleDir, "slot1.sav"),
                "CHRONO_ODYSSEY_SAVE_V1\nHero=Aria\nLevel=43\nZone=ObsidianKeep\nGold=21900\n" + new string('B', 640));

            var sample2 = Path.Combine(vaultDir, "sample-saves", "StarfarerChronicles");
            Directory.CreateDirectory(sample2);
            File.WriteAllText(Path.Combine(sample2, "campaign.dat"), "SECTOR=9\nFLEET=6\n" + new string('X', 380));
            var g2 = db.AddGame("Starfarer Chronicles (Sample)", "GOG", "1423049311", "starfarer.exe", sample2, true, 10);
            engine.CreateSnapshot(g2.Id, "Scheduled", "Daily Auto-Backup");

            var audit = blobs.AuditAllBlobs();
            db.RecordAudit(audit);
        }

        using var server = new LocalWebServer(db, blobs, engine, vaultDir, webRoot, port);
        server.Start();
        Console.WriteLine($"GameSave running at {server.BaseUrl}");

        if (selfCheck)
        {
            using var http = new HttpClient();
            var resp = await http.GetAsync($"{server.BaseUrl}/api/state");
            resp.EnsureSuccessStatusCode();
            var body = await resp.Content.ReadAsStringAsync();
            if (!body.Contains("\"version\":\"1.0.0\""))
                throw new InvalidOperationException("Self-check payload mismatch.");
            Console.WriteLine("GAMESAVE_SELF_CHECK_OK");
            return 0;
        }

        if (openBrowser)
        {
            try
            {
                Process.Start(new ProcessStartInfo(server.BaseUrl) { UseShellExecute = true });
            }
            catch { /* headless or restricted environment */ }
        }

        var tcs = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; tcs.TrySetResult(); };
        await tcs.Task;
        return 0;
    }
}
