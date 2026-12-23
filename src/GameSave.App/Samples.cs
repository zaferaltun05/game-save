using GameSave.Core;

namespace GameSave.App;

/// <summary>An invented game in a folder of its own, to try everything without touching real saves.</summary>
public static class Samples
{
    public static async Task<Game> CreateAsync(Vault vault)
    {
        var folder = "";
        for (var n = 1; folder.Length == 0 || Directory.Exists(folder); n += 1) folder = Path.Combine(vault.Samples, n == 1 ? "Chrono Odyssey" : $"Chrono Odyssey {n}");
        Directory.CreateDirectory(Path.Combine(folder, "slots"));

        Progress(folder, 41, "Emerald Citadel", 18450, "hard");
        File.WriteAllText(Path.Combine(folder, "slots", "autosave.sav"), "autosave\nlevel=41\n");
        var game = vault.AddGame(new GameInput(Path.GetFileName(folder), "Standalone", "", folder, Watch: false, QuietSeconds: 2));
        await vault.BackupAsync(game.Id, "Emerald Citadel", ["chapter 7"], pinned: true);

        Progress(folder, 43, "Obsidian Keep", 21900, "hard");
        File.Delete(Path.Combine(folder, "slots", "autosave.sav"));
        File.WriteAllText(Path.Combine(folder, "slots", "slot2.sav"), "CHRONO ODYSSEY 2\nhero=Bora\nlevel=3\nzone=Harbour\n");
        await vault.BackupAsync(game.Id, "Before the last boss", ["boss"]);

        // The game crashes while it writes: the file is there, but empty.
        File.WriteAllText(Path.Combine(folder, "slots", "slot1.sav"), "");
        await vault.BackupIfChangedAsync(game.Id);
        return vault.UpdateGame(game.Id, new GameInput(game.Title, game.Launcher, game.AppId, folder, Watch: true, QuietSeconds: 2));
    }

    private static void Progress(string folder, int level, string zone, int gold, string difficulty)
    {
        var log = string.Join('\n', Enumerable.Range(1, level).Select(n => $"quest {n:00}: done"));
        File.WriteAllText(Path.Combine(folder, "slots", "slot1.sav"), $"CHRONO ODYSSEY 2\nhero=Işıl\nlevel={level}\nzone={zone}\ngold={gold}\n{log}\n");
        File.WriteAllText(Path.Combine(folder, "settings.cfg"), $"difficulty={difficulty}\nlanguage=tr\nautosave=true\n");
    }
}
