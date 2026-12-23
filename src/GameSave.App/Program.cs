using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using GameSave.Core;

namespace GameSave.App;

public static class Program
{
    private const string Help = """
        GameSave [options]
          --port <number>   Port of the page (43210; 0 takes any free one)
          --vault <folder>  Where backups are kept (the folder "vault" next to the program)
          --sample          Create an invented game if the vault is empty
          --no-browser      Do not open the page
          --self-check      Start, test a backup and a restore in the vault given, stop
        """;

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var (port, folder, browser, check, sample) = (43210, Path.Combine(AppContext.BaseDirectory, "vault"), true, false, false);
        for (var i = 0; i < args.Length; i += 1)
        {
            switch (args[i])
            {
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out port) && port is >= 0 and <= 65535: i += 1; break;
                case "--vault" when i + 1 < args.Length: folder = args[++i]; break;
                case "--no-browser": browser = false; break;
                case "--self-check": check = true; break;
                case "--sample": sample = true; break;
                default:
                    Console.WriteLine(Help);
                    return args[i] is "--help" or "-h" ? 0 : 2;
            }
        }

        Vault vault;
        try
        {
            vault = new Vault(folder);
        }
        catch (Problem e) when (e.Key == "vaultInUse")
        {
            var url = $"http://127.0.0.1:{port}";
            if (!await IsGameSaveAsync(url)) return Fail("Another GameSave is using this vault, but not at this port.");
            Console.WriteLine($"GameSave is already running at {url}");
            if (browser) Open(url);
            return 0;
        }
        catch (Problem e)
        {
            return Fail(e.Key switch
            {
                "vaultTooNew" => "This vault was written by a newer version of GameSave. Nothing was changed.",
                "catalogueDamaged" => $"The catalogue of this vault is damaged. Nothing was changed. File: {Path.Combine(folder, "gamesave.db")}",
                _ => e.Message,
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Fail($"The vault cannot be written: {e.Message} Choose another folder with --vault.");
        }

        using (vault)
        {
            if (vault.RecoverAll() is > 0 and var recovered) Console.WriteLine($"An interrupted restore was undone for {recovered} game(s).");
            if (sample && vault.Games().Count == 0) await Samples.CreateAsync(vault);
            using var sentry = new Sentry(vault);
            LocalWebServer server;
            try
            {
                server = new LocalWebServer(vault, sentry, Path.Combine(AppContext.BaseDirectory, "wwwroot"), check ? 0 : port);
            }
            catch (HttpListenerException)
            {
                return Fail($"Port {port} is used by another program. Choose another one with --port.");
            }
            using (server)
            {
                if (check) return await CheckAsync(vault, server);
                sentry.Sync();
                Console.WriteLine($"GameSave is running at {server.BaseUrl} and watches the save folders. Press Ctrl+C to stop.");
                if (browser) Open(server.BaseUrl);
                var end = new TaskCompletionSource();
                Console.CancelKeyPress += (_, e) =>
                {
                    e.Cancel = true;
                    end.TrySetResult();
                };
                await end.Task;
            }
        }
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static void Open(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            Console.WriteLine($"Please open {url} in your browser.");
        }
    }

    private static async Task<bool> IsGameSaveAsync(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            using var state = JsonDocument.Parse(await http.GetStringAsync($"{url}/api/state"));
            return state.RootElement.GetProperty("app").GetString() == "GameSave";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Proves that a package works: backup, damage, restore and the page.</summary>
    private static async Task<int> CheckAsync(Vault vault, LocalWebServer server)
    {
        if (vault.Games().Count > 0) return Fail("The self-check needs an empty vault.");
        var game = await Samples.CreateAsync(vault);
        var good = vault.Snapshots(game.Id).First(s => s.Warning is null);
        var result = await vault.RestoreAsync(good.Id);
        var same = vault.Compare(good.Id, null);
        using var http = new HttpClient();
        var page = await http.GetStringAsync(server.BaseUrl);
        var ok = result.Written == 1 && same is { Added: 0, Removed: 0, Changed: 0, Moved: 0 } && page.Contains("GameSave") && await IsGameSaveAsync(server.BaseUrl);
        Console.WriteLine(ok ? $"GAMESAVE_SELF_CHECK_OK {LocalWebServer.Version}" : "The self-check failed.");
        return ok ? 0 : 1;
    }
}
