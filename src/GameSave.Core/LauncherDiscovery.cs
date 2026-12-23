using System.Text.Json;
using System.Text.RegularExpressions;

namespace GameSave.Core;

public sealed record SaveTemplate(string Id, string Title, string Launcher, string AppId, string PathTemplate, string ResolvedPath);
public sealed record DiscoveredGame(string Title, string LauncherType, string LauncherAppId, string InstallPath, string SuggestedSavePath, bool SavePathExists, bool IsKnownPath);

public static partial class LauncherDiscovery
{
    public static IReadOnlyList<SaveTemplate> GetBundledTemplates()
    {
        var raw = new (string Id, string Title, string Launcher, string AppId, string PathTemplate)[]
        {
            ("tpl-elden", "Elden Ring", "Steam", "1245620", "%APPDATA%\\EldenRing"),
            ("tpl-cyberpunk", "Cyberpunk 2077", "GOG", "1423049311", "%SAVEDGAMES%\\CD Projekt Red\\Cyberpunk 2077"),
            ("tpl-stardew", "Stardew Valley", "Steam", "413150", "%APPDATA%\\StardewValley\\Saves"),
            ("tpl-hades", "Hades", "Steam", "1145360", "%SAVEDGAMES%\\Hades"),
            ("tpl-witcher3", "The Witcher 3", "GOG", "1207664643", "%DOCUMENTS%\\The Witcher 3\\gamesaves"),
            ("tpl-valheim", "Valheim", "Steam", "892970", "%USERPROFILE%\\AppData\\LocalLow\\IronGate\\Valheim\\worlds_local"),
            ("tpl-bg3", "Baldur's Gate 3", "Steam", "1086940", "%LOCALAPPDATA%\\Larian Studios\\Baldur's Gate 3\\PlayerProfiles"),
            ("tpl-minecraft", "Minecraft (Java)", "Standalone", "", "%APPDATA%\\.minecraft\\saves")
        };

        return raw.Select(r => new SaveTemplate(
            r.Id, r.Title, r.Launcher, r.AppId, r.PathTemplate, ExpandPathTokens(r.PathTemplate))).ToList();
    }

    public static string ExpandPathTokens(string template)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var savedGames = Path.Combine(userProfile, "Saved Games");

        return template
            .Replace("%USERPROFILE%", userProfile, StringComparison.OrdinalIgnoreCase)
            .Replace("%APPDATA%", appData, StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%", localAppData, StringComparison.OrdinalIgnoreCase)
            .Replace("%DOCUMENTS%", documents, StringComparison.OrdinalIgnoreCase)
            .Replace("%SAVEDGAMES%", savedGames, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses local Steam libraryfolders.vdf and appmanifest_*.acf files (100% offline, read-only).
    /// </summary>
    public static IReadOnlyList<DiscoveredGame> DiscoverSteamLibrary(string steamRoot)
    {
        var found = new List<DiscoveredGame>();
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return found;

        var libraryRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(steamRoot) };
        var vdfPath = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            var text = ReadText(vdfPath);
            foreach (Match m in VdfPathRegex().Matches(text))
            {
                var p = m.Groups[1].Value.Replace("\\\\", "\\");
                if (Directory.Exists(p)) libraryRoots.Add(Path.GetFullPath(p));
            }
        }

        var templates = GetBundledTemplates();
        foreach (var lib in libraryRoots)
        {
            var steamapps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(steamapps)) continue;

            foreach (var acf in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                var content = ReadText(acf);
                var appId = ExtractAcfField(content, "appid");
                var name = ExtractAcfField(content, "name");
                var installDir = ExtractAcfField(content, "installdir");
                if (string.IsNullOrWhiteSpace(name)) continue;

                var fullInstall = Path.Combine(steamapps, "common", installDir);
                var tpl = templates.FirstOrDefault(t =>
                    string.Equals(t.AppId, appId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(t.Title, name, StringComparison.OrdinalIgnoreCase));
                var suggested = tpl?.ResolvedPath ?? Path.Combine(fullInstall, "Saves");

                found.Add(new DiscoveredGame(
                    Title: name,
                    LauncherType: "Steam",
                    LauncherAppId: appId,
                    InstallPath: fullInstall,
                    SuggestedSavePath: suggested,
                    SavePathExists: Directory.Exists(suggested),
                    IsKnownPath: tpl is not null));
            }
        }

        return found;
    }

    /// <summary>
    /// Parses local Epic Games Launcher Manifests/*.item JSON files (100% offline, read-only).
    /// </summary>
    public static IReadOnlyList<DiscoveredGame> DiscoverEpicManifests(string manifestsDir)
    {
        var found = new List<DiscoveredGame>();
        if (string.IsNullOrWhiteSpace(manifestsDir) || !Directory.Exists(manifestsDir))
            return found;

        var templates = GetBundledTemplates();
        foreach (var itemFile in Directory.EnumerateFiles(manifestsDir, "*.item"))
        {
            try
            {
                using var doc = JsonDocument.Parse(ReadText(itemFile));
                var root = doc.RootElement;
                var name = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() ?? "" : "";
                var appName = root.TryGetProperty("AppName", out var an) ? an.GetString() ?? "" : "";
                var installLoc = root.TryGetProperty("InstallLocation", out var il) ? il.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(name)) continue;

                var tpl = templates.FirstOrDefault(t => string.Equals(t.Title, name, StringComparison.OrdinalIgnoreCase));
                var suggested = tpl?.ResolvedPath ?? Path.Combine(installLoc, "Saves");
                found.Add(new DiscoveredGame(
                    Title: name,
                    LauncherType: "Epic",
                    LauncherAppId: appName,
                    InstallPath: installLoc,
                    SuggestedSavePath: suggested,
                    SavePathExists: Directory.Exists(suggested),
                    IsKnownPath: tpl is not null));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
            {
                // Ignore malformed third-party manifest files cleanly.
            }
        }
        return found;
    }

    public static IReadOnlyList<DiscoveredGame> DiscoverDefaultWindowsLaunchers()
    {
        var all = new List<DiscoveredGame>();
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

        // Steam writes down where it is installed; the usual folder is only a guess.
        var steam = OperatingSystem.IsWindows() ? Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string : null;
        if (steam is not null || !string.IsNullOrWhiteSpace(pf86))
            all.AddRange(DiscoverSteamLibrary(steam ?? Path.Combine(pf86, "Steam")));
        if (!string.IsNullOrWhiteSpace(programData))
            all.AddRange(DiscoverEpicManifests(Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data", "Manifests")));

        return all;
    }

    /// <summary>A launcher may be writing its files at this moment; then they are left out.</summary>
    private static string ReadText(string path)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string ExtractAcfField(string acfContent, string key)
    {
        var m = Regex.Match(acfContent, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : "";
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPathRegex();
}
