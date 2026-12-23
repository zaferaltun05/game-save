using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameSave.Core;

namespace GameSave.App;

/// <summary>The page and its API, only for this computer and only for this page.</summary>
public sealed class LocalWebServer : IDisposable
{
    public static readonly string Version = typeof(LocalWebServer).Assembly.GetName().Version!.ToString(3);
    private const int MostBody = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, RespectNullableAnnotations = true };
    private static readonly Dictionary<string, string> Types = new()
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".json"] = "application/json; charset=utf-8", [".svg"] = "image/svg+xml",
    };

    private readonly Vault _vault;
    private readonly Sentry _sentry;
    private readonly Dictionary<string, string> _files;
    private readonly HttpListener _listener;
    private readonly string _run = Guid.NewGuid().ToString("N")[..8];
    private readonly CancellationTokenSource _stop = new();
    private long _revision;

    /// <summary>Without this key, other accounts and programs on the computer could restore and delete through the server.</summary>
    public string Key { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public int Port { get; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
    /// <summary>The page with its key. The part after "#" is never sent to a server; the page reads it and sends it back in a header.
    /// A cookie would not do: browsers send cookies to every port of 127.0.0.1, also to servers of other people.</summary>
    public string PageUrl => $"{BaseUrl}/#key={Key}";

    public LocalWebServer(Vault vault, Sentry sentry, string webRoot, int port = 0)
    {
        (_vault, _sentry) = (vault, sentry);
        // Only what is in this list can be fetched; an address is never turned into a path.
        _files = Directory.EnumerateFiles(webRoot, "*", SearchOption.AllDirectories).Where(f => Types.ContainsKey(Path.GetExtension(f)))
            .ToDictionary(f => "/" + Path.GetRelativePath(webRoot, f).Replace('\\', '/'));
        _files["/"] = _files["/index.html"];
        (_listener, Port) = Listen(port);
        _vault.Changed += Touch;
        _sentry.Changed += Touch;
        _ = Task.Run(ServeAsync);
    }

    private void Touch() => Interlocked.Increment(ref _revision);

    private static (HttpListener, int) Listen(int port)
    {
        for (var attempt = 0; ; attempt += 1)
        {
            var real = port != 0 ? port : FreePort();
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{real}/");
            try
            {
                listener.Start();
                return (listener, real);
            }
            catch (HttpListenerException) when (port == 0 && attempt < 10)
            {
                // Somebody else took the free port in between.
            }
        }
    }

    private static int FreePort()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    // ---- requests -----------------------------------------------------------------------------------------

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleAsync(context));
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (!_listener.IsListening) return;
            }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        try
        {
            // Only files have an answer to HEAD. The others would fail, because that answer must not have a body.
            var path = request.Url?.AbsolutePath ?? "/";
            if (request.HttpMethod == "HEAD" && (IsForeign(request, path) || !_files.ContainsKey(path)))
            {
                response.StatusCode = IsForeign(request, path) ? 403 : path.StartsWith("/api/", StringComparison.Ordinal) ? 405 : 404;
                response.Close();
                return;
            }
            try
            {
                await AnswerAsync(request, response);
            }
            catch (Exception e) when (e is not (HttpListenerException or OperationCanceledException))
            {
                var problem = Problem.From(e);
                if (problem is null) Console.Error.WriteLine(e);
                var status = problem?.Key switch { null => 500, "notFound" => 404, "busy" or "pinned" or "pathUsed" or "undoPending" => 409, "diskFull" or "diskError" => 507, _ => 400 };
                await SendAsync(response, status, new { error = problem?.Key ?? "unexpected", values = problem?.Values });
            }
        }
        catch (Exception e) when (e is HttpListenerException or OperationCanceledException or InvalidOperationException or IOException)
        {
            response.Abort(); // the browser has gone away, or the answer had already begun
        }
    }

    /// <summary>Against other websites, also under a name of their own that leads to 127.0.0.1.</summary>
    private bool IsForeign(HttpListenerRequest request, string path)
    {
        var site = request.Headers["Sec-Fetch-Site"];
        var opened = path == "/" && request.Headers["Sec-Fetch-Mode"] == "navigate"; // a link to the page is harmless
        return request.UserHostName != $"127.0.0.1:{Port}" || (request.Headers["Origin"] is { } origin && origin != BaseUrl) || (site is not (null or "same-origin" or "none") && !opened);
    }

    private async Task AnswerAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        var path = request.Url?.AbsolutePath ?? "/";
        if (IsForeign(request, path))
        {
            await SendAsync(response, 403, new { error = "foreign" });
            return;
        }
        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            if (!_files.TryGetValue(path, out var file)) throw new Problem("notFound");
            if (request.HttpMethod is not ("GET" or "HEAD")) { await RefuseMethodAsync(response, "GET, HEAD"); return; }
            var data = await File.ReadAllBytesAsync(file, _stop.Token);
            response.ContentType = Types[Path.GetExtension(file)];
            response.ContentLength64 = data.Length;
            if (request.HttpMethod == "GET") await response.OutputStream.WriteAsync(data, _stop.Token);
            response.Close();
            return;
        }
        // A download is a plain link, which cannot carry a header.
        var download = request.HttpMethod == "GET" && path.EndsWith("/zip", StringComparison.Ordinal);
        if (!IsKey(request.Headers["X-GameSave-Key"]) && !(download && IsKey(request.QueryString["key"])))
        {
            await SendAsync(response, 401, new { error = "noKey" });
            return;
        }
        switch (request.HttpMethod)
        {
            case "GET":
                await GetAsync(path["/api/".Length..].Split('/'), request, response);
                break;
            case "POST" or "DELETE":
                if (request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() != "application/json") { await SendAsync(response, 415, new { error = "badRequest" }); return; }
                var body = await ReadBodyAsync(request);
                if (body is null) { await SendAsync(response, 413, new { error = "badRequest" }); return; }
                await ChangeAsync(request.HttpMethod, path["/api/".Length..].Split('/'), body, response);
                break;
            default:
                await RefuseMethodAsync(response, "GET, POST, DELETE");
                break;
        }
    }

    private bool IsKey(string? value) => value is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), Encoding.UTF8.GetBytes(Key));

    private static Task RefuseMethodAsync(HttpListenerResponse response, string allowed)
    {
        response.Headers["Allow"] = allowed;
        return SendAsync(response, 405, new { error = "badRequest" });
    }

    // ---- reading ------------------------------------------------------------------------------------------

    private async Task GetAsync(string[] path, HttpListenerRequest request, HttpListenerResponse response)
    {
        var query = request.QueryString;
        switch (path)
        {
            case ["state"]:
                var revision = $"{_run}-{Interlocked.Read(ref _revision)}"; // read first: a change during the answer must show up next time
                if (query["since"] == revision)
                {
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }
                await SendAsync(response, 200, new
                {
                    app = "GameSave", version = Version, revision, vault = _vault.Root, stats = _vault.Stats(), games = _vault.Games(), snapshots = _vault.Snapshots(),
                    watch = _sentry.Status, audit = _vault.LastAudit(), damaged = _vault.DamagedSnapshots(), templates = LauncherDiscovery.GetBundledTemplates(),
                });
                return;
            case ["games", var id, "retention"]:
                await SendAsync(response, 200, new { deletes = _vault.WouldPrune(id, Number(query["keepLast"]), Number(query["keepDays"])) });
                return;
            case ["compare"]:
                await SendAsync(response, 200, await Task.Run(() => _vault.Compare(query["from"] ?? "", To(query["to"]), _stop.Token)));
                return;
            case ["compare", "file"]:
                await SendAsync(response, 200, await _vault.CompareFileAsync(query["from"] ?? "", To(query["to"]), query["path"] ?? throw new Problem("badRequest"), _stop.Token));
                return;
            case ["snapshots", var id, "zip"]:
                await using (var zip = await _vault.ExportAsync(id, _stop.Token))
                {
                    response.ContentType = "application/zip";
                    response.Headers["Content-Disposition"] = $"attachment; filename=\"{id}.zip\"";
                    response.ContentLength64 = zip.Length;
                    await zip.CopyToAsync(response.OutputStream, _stop.Token);
                }
                response.Close();
                return;
            default:
                throw new Problem("notFound");
        }
    }

    private static string? To(string? value) => value switch { null => throw new Problem("badRequest"), "now" => null, _ => value };
    private static int Number(string? value) => int.TryParse(value, out var n) && n is >= 0 and <= 1000 ? n : throw new Problem("badRequest");

    // ---- changing -----------------------------------------------------------------------------------------

    private sealed record GameBody(string? Title, string? Launcher, string? AppId, string? SavePath, bool Watch = true, int QuietSeconds = 5, int KeepLast = 20, int KeepDays = 14)
    {
        public GameInput Input => new(Title ?? "", Launcher ?? "", AppId ?? "", SavePath ?? "", Watch, QuietSeconds, KeepLast, KeepDays);
    }
    private sealed record SnapshotBody(string? Note, string[]? Tags, bool? Pinned, bool ConfirmHealthy = false);
    private sealed record RestoreBody(bool KeepExtra = false);

    private async Task ChangeAsync(string method, string[] path, byte[] body, HttpListenerResponse response)
    {
        T Read<T>()
        {
            try
            {
                return JsonSerializer.Deserialize<T>(body, Json) ?? throw new Problem("badRequest");
            }
            catch (JsonException)
            {
                throw new Problem("badRequest");
            }
        }
        object? answer;
        switch (method, path)
        {
            case ("POST", ["games"]):
                answer = _vault.AddGame(Read<GameBody>().Input);
                _sentry.Sync();
                break;
            case ("POST", ["games", var id]):
                answer = _vault.UpdateGame(id, Read<GameBody>().Input);
                _sentry.Sync();
                break;
            case ("DELETE", ["games", var id]):
                _vault.DeleteGame(id);
                _sentry.Sync();
                answer = new { };
                break;
            case ("POST", ["games", var id, "backup"]):
                var wish = Read<SnapshotBody>();
                answer = await _vault.BackupAsync(id, wish.Note ?? "", wish.Tags, wish.Pinned ?? false, stop: _stop.Token);
                break;
            case ("POST", ["snapshots", var id]):
                var edit = Read<SnapshotBody>();
                answer = _vault.EditSnapshot(id, edit.Note, edit.Tags, edit.Pinned, edit.ConfirmHealthy);
                break;
            case ("DELETE", ["snapshots", var id]):
                _vault.DeleteSnapshot(id);
                answer = new { };
                break;
            case ("POST", ["snapshots", var id, "restore"]):
                answer = await _vault.RestoreAsync(id, Read<RestoreBody>().KeepExtra, _stop.Token);
                break;
            case ("POST", ["audit"]):
                answer = await _vault.AuditAsync(_stop.Token);
                break;
            case ("POST", ["discover"]):
                answer = new { games = LauncherDiscovery.DiscoverDefaultWindowsLaunchers() };
                break;
            case ("POST", ["sample"]):
                answer = await Samples.CreateAsync(_vault);
                _sentry.Sync();
                break;
            default:
                throw new Problem("notFound");
        }
        await SendAsync(response, 200, answer);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpListenerRequest request)
    {
        if (request.ContentLength64 > MostBody) return null;
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        for (int n; (n = await request.InputStream.ReadAsync(buffer)) > 0;)
        {
            memory.Write(buffer, 0, n);
            if (memory.Length > MostBody) return null; // the length may also be missing
        }
        return memory.ToArray();
    }

    private static async Task SendAsync(HttpListenerResponse response, int status, object payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        response.StatusCode = status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public void Dispose()
    {
        _vault.Changed -= Touch;
        _sentry.Changed -= Touch;
        _stop.Cancel();
        _listener.Close();
    }
}
