using System.Net;
using System.Text;
using System.Text.Json;
using GameSave.Core;

namespace GameSave.App;

public sealed class LocalWebServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly VaultDatabase _db;
    private readonly BlobStore _blobs;
    private readonly SnapshotEngine _engine;
    private readonly string _vaultRoot;
    private readonly string _webRoot;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _loopTask;

    public int Port { get; private set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public LocalWebServer(VaultDatabase db, BlobStore blobs, SnapshotEngine engine, string vaultRoot, string webRoot, int port = 0)
    {
        _db = db;
        _blobs = blobs;
        _engine = engine;
        _vaultRoot = Path.GetFullPath(vaultRoot);
        _webRoot = Path.GetFullPath(webRoot);
        Port = port == 0 ? PickFreePort() : port;
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
    }

    public void Start()
    {
        _listener.Start();
        _loopTask = Task.Run(() => ServeLoopAsync(_cts.Token));
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().WaitAsync(ct);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleContextAsync(ctx), ct);
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Cache-Control"] = "no-store";

        try
        {
            if (!IsAllowedHost(req.UserHostName))
            {
                await WriteJsonAsync(res, 403, new { error = "Forbidden host header." });
                return;
            }

            var path = req.Url?.AbsolutePath ?? "/";
            var method = req.HttpMethod.ToUpperInvariant();

            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                if (method is "POST" or "PUT" or "DELETE" or "PATCH")
                {
                    var origin = req.Headers["Origin"];
                    if (!string.IsNullOrEmpty(origin) && !IsAllowedOrigin(origin))
                    {
                        await WriteJsonAsync(res, 403, new { error = "Forbidden cross-origin request." });
                        return;
                    }
                    if (req.ContentLength64 > 0)
                    {
                        var ctype = req.ContentType ?? "";
                        if (!ctype.StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                        {
                            await WriteJsonAsync(res, 415, new { error = "Content-Type must be application/json." });
                            return;
                        }
                    }
                }

                await HandleApiAsync(req, res, method, path);
                return;
            }

            await ServeStaticAsync(res, path);
        }
        catch (KeyNotFoundException ex)
        {
            await WriteJsonAsync(res, 404, new { error = ex.Message });
        }
        catch (DirectoryNotFoundException ex)
        {
            await WriteJsonAsync(res, 400, new { error = ex.Message });
        }
        catch (ArgumentException ex)
        {
            await WriteJsonAsync(res, 400, new { error = ex.Message });
        }
        catch (JsonException)
        {
            await WriteJsonAsync(res, 400, new { error = "Invalid JSON request body." });
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(res, 500, new { error = ex.Message });
        }
    }

    private async Task HandleApiAsync(HttpListenerRequest req, HttpListenerResponse res, string method, string path)
    {
        if (method == "GET" && path == "/api/state")
        {
            await WriteJsonAsync(res, 200, new
            {
                version = "1.0.0",
                vaultRoot = _vaultRoot,
                stats = _engine.GetStats(),
                games = _db.ListGames(),
                snapshots = _db.ListSnapshots(),
                templates = LauncherDiscovery.GetBundledTemplates(),
                latestAudit = _db.GetLatestAudit()
            });
            return;
        }

        if (method == "POST" && path == "/api/games")
        {
            var body = await ReadJsonAsync(req);
            var title = GetStr(body, "title");
            var launcher = GetStr(body, "launcherType", "Standalone");
            var appId = GetStr(body, "launcherAppId");
            var exe = GetStr(body, "exeName");
            var savePath = GetStr(body, "savePath");
            var autoExit = GetBool(body, "autoOnExit", true);
            var maxVer = GetInt(body, "maxVersions", 20);

            var game = _db.AddGame(title, launcher, appId, exe, savePath, autoExit, maxVer);
            await WriteJsonAsync(res, 201, game);
            return;
        }

        if (method == "POST" && path == "/api/seed-sample")
        {
            var sampleDir = Path.Combine(_vaultRoot, "sample-saves", "ChronoOdyssey");
            Directory.CreateDirectory(sampleDir);
            File.WriteAllText(Path.Combine(sampleDir, "slot1.sav"),
                "CHRONO_ODYSSEY_SAVE_V1\nHero=Aria\nLevel=42\nZone=EmeraldCitadel\nGold=18450\n" + new string('A', 512));
            File.WriteAllText(Path.Combine(sampleDir, "profile.cfg"),
                "difficulty=hard\nautosave=true\nchapter=7\n");

            var game = _db.AddGame("Chrono Odyssey (Sample)", "Standalone", "sample-01", "chrono.exe", sampleDir, true, 15);
            var snap = _engine.CreateSnapshot(game.Id, "Manual", "Chapter 7 — Before Boss");
            await WriteJsonAsync(res, 201, new { game, snapshot = snap });
            return;
        }

        if (method == "POST" && path == "/api/audit")
        {
            var audit = _blobs.AuditAllBlobs();
            _db.RecordAudit(audit);
            await WriteJsonAsync(res, 200, audit);
            return;
        }

        if (method == "POST" && path == "/api/discover")
        {
            var body = await ReadJsonAsync(req);
            var customSteam = GetStr(body, "steamRoot");
            var discovered = string.IsNullOrWhiteSpace(customSteam)
                ? LauncherDiscovery.DiscoverDefaultWindowsLaunchers()
                : LauncherDiscovery.DiscoverSteamLibrary(customSteam);
            await WriteJsonAsync(res, 200, new { discovered });
            return;
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // /api/games/{id}
        if (parts.Length == 3 && parts[1] == "games" && method == "DELETE")
        {
            var ok = _db.DeleteGame(parts[2]);
            await WriteJsonAsync(res, ok ? 200 : 404, new { deleted = ok });
            return;
        }

        // /api/games/{id}/backup
        if (parts.Length == 4 && parts[1] == "games" && parts[3] == "backup" && method == "POST")
        {
            var body = await ReadJsonAsync(req);
            var label = GetStr(body, "label");
            var trigger = GetStr(body, "triggerType", "Manual");
            var snap = _engine.CreateSnapshot(parts[2], trigger, label);
            await WriteJsonAsync(res, 201, snap);
            return;
        }

        // /api/snapshots/{id}/pin
        if (parts.Length == 4 && parts[1] == "snapshots" && parts[3] == "pin" && method == "POST")
        {
            var updated = _db.TogglePin(parts[2]) ?? throw new KeyNotFoundException("Snapshot not found.");
            await WriteJsonAsync(res, 200, updated);
            return;
        }

        // /api/snapshots/{id}/preview
        if (parts.Length == 4 && parts[1] == "snapshots" && parts[3] == "preview" && method == "GET")
        {
            var preview = _engine.PreviewRestore(parts[2]);
            await WriteJsonAsync(res, 200, preview);
            return;
        }

        // /api/snapshots/{id}/restore
        if (parts.Length == 4 && parts[1] == "snapshots" && parts[3] == "restore" && method == "POST")
        {
            var result = _engine.RestoreSnapshot(parts[2]);
            await WriteJsonAsync(res, result.Succeeded ? 200 : 409, result);
            return;
        }

        // /api/snapshots/{id}/export-zip
        if (parts.Length == 4 && parts[1] == "snapshots" && parts[3] == "export-zip" && method == "GET")
        {
            var snap = _db.GetSnapshot(parts[2]) ?? throw new KeyNotFoundException("Snapshot not found.");
            var files = _db.GetSnapshotFiles(snap.Id);
            var zipBytes = _blobs.ExportSnapshotAsZip(files);
            res.StatusCode = 200;
            res.ContentType = "application/zip";
            res.Headers["Content-Disposition"] = $"attachment; filename=\"{snap.Id}.zip\"";
            res.ContentLength64 = zipBytes.Length;
            await res.OutputStream.WriteAsync(zipBytes);
            res.Close();
            return;
        }

        await WriteJsonAsync(res, 404, new { error = "Not found." });
    }

    private async Task ServeStaticAsync(HttpListenerResponse res, string urlPath)
    {
        var rel = urlPath == "/" ? "index.html" : urlPath.TrimStart('/');
        var fullPath = SnapshotEngine.ResolveSafeChildPath(_webRoot, rel);
        if (!File.Exists(fullPath))
        {
            await WriteJsonAsync(res, 404, new { error = "File not found." });
            return;
        }

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        res.ContentType = ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".svg" => "image/svg+xml",
            ".png" => "image/png",
            _ => "application/octet-stream"
        };

        var data = await File.ReadAllBytesAsync(fullPath);
        res.StatusCode = 200;
        res.ContentLength64 = data.Length;
        await res.OutputStream.WriteAsync(data);
        res.Close();
    }

    private static bool IsAllowedHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Split(':')[0].ToLowerInvariant();
        return h is "127.0.0.1" or "localhost";
    }

    private bool IsAllowedOrigin(string origin)
    {
        return string.Equals(origin, $"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(origin, $"http://localhost:{Port}", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpListenerRequest req)
    {
        if (req.ContentLength64 <= 0)
            return JsonDocument.Parse("{}").RootElement;
        if (req.ContentLength64 > 1_048_576)
            throw new ArgumentException("Request body too large.");
        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(text)) return JsonDocument.Parse("{}").RootElement;
        return JsonDocument.Parse(text).RootElement;
    }

    private static string GetStr(JsonElement el, string prop, string fallback = "") =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? fallback
            : fallback;

    private static bool GetBool(JsonElement el, string prop, bool fallback) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? v.GetBoolean()
            : fallback;

    private static int GetInt(JsonElement el, string prop, int fallback) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.TryGetInt32(out var n)
            ? n
            : fallback;

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts));
        res.StatusCode = status;
        res.ContentType = "application/json; charset=utf-8";
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    private static int PickFreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_listener.IsListening) _listener.Stop();
        _listener.Close();
        _cts.Dispose();
    }
}
