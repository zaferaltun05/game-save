using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameSave.App;

namespace GameSave.Tests;

public sealed class ServerTests : Place
{
    private readonly Sentry _sentry;
    private readonly LocalWebServer _server;
    private readonly HttpClient _http;
    private static readonly string Web = Path.Combine(AppContext.BaseDirectory, "wwwroot");

    public ServerTests()
    {
        _sentry = new Sentry(Vault);
        _server = new LocalWebServer(Vault, _sentry, Web);
        _http = new HttpClient { BaseAddress = new Uri(_server.BaseUrl) };
        _http.DefaultRequestHeaders.Add("X-GameSave-Key", _server.Key);
    }

    private async Task<(int Status, JsonElement Body)> Call(string method, string path, object? body = null, params (string, string)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = method is "GET" ? null : JsonContent.Create(body ?? new { }) };
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement : default);
    }
    private object GameBody(string? path = null) => new { title = "Şövalye", launcher = "Steam", savePath = path ?? Saves, watch = false };

    /// <summary>Sends exactly these bytes, because HttpClient would correct them.</summary>
    private async Task<string> Raw(string text)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, _server.Port);
        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text.ReplaceLineEndings("\r\n")));
        return await new StreamReader(client.GetStream()).ReadToEndAsync();
    }

    [Fact]
    public async Task The_whole_way_from_a_game_to_a_restore()
    {
        Write("slot.sav", "level=1");
        var (status, game) = await Call("POST", "/api/games", GameBody());
        Assert.Equal(200, status);
        var id = game.GetProperty("id").GetString();
        var (_, first) = await Call("POST", $"/api/games/{id}/backup", new { note = "Başlangıç", tags = new[] { "ilk" }, pinned = true });
        Assert.Equal("Başlangıç", first.GetProperty("note").GetString());
        var from = first.GetProperty("id").GetString();
        Write("slot.sav", "level=2");
        var (_, compare) = await Call("GET", $"/api/compare?from={from}&to=now");
        Assert.Equal("changed", compare.GetProperty("files")[0].GetProperty("change").GetString());
        var (_, inside) = await Call("GET", $"/api/compare/file?from={from}&to=now&path=slot.sav");
        Assert.Equal(2, inside.GetProperty("lines").GetArrayLength());
        var (_, restored) = await Call("POST", $"/api/snapshots/{from}/restore", new { keepExtra = false });
        Assert.Equal(1, restored.GetProperty("written").GetInt32());
        Assert.Equal("level=1", Read("slot.sav"));
        using var zip = new ZipArchive(await _http.GetStreamAsync($"/api/snapshots/{from}/zip"));
        Assert.Equal("slot.sav", Assert.Single(zip.Entries).FullName);
        Assert.Equal((409, "pinned"), ((await Call("DELETE", $"/api/snapshots/{from}")) is var d ? (d.Status, d.Body.GetProperty("error").GetString()) : default));
        Assert.Equal(200, (await Call("DELETE", $"/api/games/{id}")).Status);
        var (_, state) = await Call("GET", "/api/state");
        Assert.Equal(0, state.GetProperty("snapshots").GetArrayLength());
    }

    [Fact]
    public async Task Nothing_works_without_the_key_of_this_start()
    {
        using var stranger = new HttpClient { BaseAddress = new Uri(_server.BaseUrl) };
        var wrong = new string('0', _server.Key.Length);
        foreach (var path in new[] { "/api/state", "/api/nothing", $"/api/state?key={_server.Key}", "/api/snapshots/x/zip", $"/api/snapshots/x/zip?key={wrong}" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync("/api/sample", JsonContent.Create(new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.DeleteAsync("/api/games/x")).StatusCode);
        Assert.Empty(Vault.Games());
        Assert.NotEqual(HttpStatusCode.Unauthorized, (await stranger.GetAsync($"/api/snapshots/x/zip?key={_server.Key}")).StatusCode);
        Assert.DoesNotContain(_server.Key, await stranger.GetStringAsync("/") + await stranger.GetStringAsync("/app.js"));
        using var second = new LocalWebServer(Vault, _sentry, Web);
        Assert.NotEqual(_server.Key, second.Key);
    }

    [Fact]
    public async Task A_second_start_learns_the_link()
    {
        using var page = new RunningPage(Vault.Root, _server.PageUrl);
        for (var i = 0; i < 3; i += 1) Assert.Equal(_server.PageUrl, await RunningPage.AskAsync(Vault.Root.ToLowerInvariant() + Path.DirectorySeparatorChar));
        Assert.Null(await RunningPage.AskAsync(Vault.Root + "-other", TimeSpan.FromMilliseconds(300)));
    }

    [Fact]
    public async Task The_state_is_only_sent_again_after_a_change()
    {
        var revision = (await Call("GET", "/api/state")).Body.GetProperty("revision").GetString();
        Assert.Equal(204, (await Call("GET", $"/api/state?since={revision}")).Status);
        foreach (var (path, status) in new[] { ("/", 200), ("/nothing.js", 404), ("/api/state", 405) })
            Assert.StartsWith($"HTTP/1.1 {status} ", await Raw($"HEAD {path} HTTP/1.1\nHost: 127.0.0.1:{_server.Port}\nConnection: close\n\n"));
        Vault.AddGame(new GameInput("X", "", "", Saves));
        Assert.Equal(200, (await Call("GET", $"/api/state?since={revision}")).Status);
    }

    [Theory]
    [InlineData("Origin", "https://evil.example"), InlineData("Origin", "null"), InlineData("Origin", "http://127.0.0.1:1"), InlineData("Sec-Fetch-Site", "cross-site"), InlineData("Sec-Fetch-Site", "same-site"), InlineData("Host", "evil.example"), InlineData("Host", "127.0.0.1:1")]
    public async Task Other_websites_are_refused_when_reading_and_changing(string header, string value)
    {
        foreach (var (method, path) in new[] { ("GET", "/api/state"), ("POST", "/api/sample"), ("GET", "/app.js") })
        {
            // Windows itself answers 400 or 404 to some foreign host names before they reach the program.
            Assert.Contains((await Call(method, path, null, (header, value))).Status, header == "Host" ? [400, 403, 404] : new[] { 403 });
        }
        Assert.Empty(Vault.Games());
    }

    [Fact]
    public async Task A_link_to_the_page_works_but_nothing_else_from_outside()
    {
        Assert.Equal(200, (await Call("GET", "/", null, ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"))).Status);
        Assert.Equal(403, (await Call("GET", "/api/state", null, ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"))).Status);
        Assert.Equal(200, (await Call("GET", "/api/state", null, ("Origin", _server.BaseUrl), ("Sec-Fetch-Site", "same-origin"))).Status);
    }

    [Fact]
    public async Task Bad_requests_are_answered_with_a_reason()
    {
        using var plain = await _http.PostAsync("/api/sample", new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, plain.StatusCode);
        using var none = await _http.PostAsync("/api/sample", null);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, none.StatusCode);
        foreach (var text in new[] { "{", "[]", "null", "{\"savePath\":5}", "{\"quietSeconds\":\"x\"}" })
        {
            using var broken = await _http.PostAsync("/api/games", new StringContent(text, Encoding.UTF8, "application/json"));
            Assert.Equal((HttpStatusCode.BadRequest, true), (broken.StatusCode, (await broken.Content.ReadAsStringAsync()).Contains("badRequest")));
        }
        using var large = await _http.PostAsync("/api/games", new StringContent($"{{\"title\":\"{new string('x', 70_000)}\"}}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.Equal((404, 404, 405, 400), ((await Call("GET", "/api/nothing")).Status, (await Call("POST", "/api/games/x/backup")).Status, (await Call("PUT", "/api/games")).Status, (await Call("GET", "/api/compare?from=x")).Status));
        Assert.Equal((400, "pathTooWide"), ((await Call("POST", "/api/games", GameBody("C:\\"))) is var r ? (r.Status, r.Body.GetProperty("error").GetString()) : default));
    }

    [Fact]
    public async Task A_body_without_a_length_is_limited_too()
    {
        var chunk = new string(' ', 0x8000);
        var answer = await Raw($"POST /api/games HTTP/1.1\nHost: 127.0.0.1:{_server.Port}\nX-GameSave-Key: {_server.Key}\nContent-Type: application/json\nTransfer-Encoding: chunked\nConnection: close\n\n" + string.Concat(Enumerable.Repeat($"8000\n{chunk}\n", 3)) + "0\n\n");
        Assert.StartsWith("HTTP/1.1 413", answer);
    }

    [Theory]
    [InlineData("/../GameSave.dll"), InlineData("/%2e%2e/GameSave.dll"), InlineData("/..%5cGameSave.dll"), InlineData("/locales/..%2f..%2fGameSave.dll"), InlineData("//etc"), InlineData("/C:/Windows/win.ini"), InlineData("/app.js::$DATA")]
    public async Task Only_files_of_the_page_are_given_out(string path)
    {
        var answer = await Raw($"GET {path} HTTP/1.1\nHost: 127.0.0.1:{_server.Port}\nConnection: close\n\n");
        Assert.Matches("^HTTP/1.1 (400|403|404)", answer);
    }

    [Fact]
    public async Task The_page_allows_no_foreign_code()
    {
        using var response = await _http.GetAsync("/");
        var policy = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        var page = await response.Content.ReadAsStringAsync();
        Assert.DoesNotMatch("(?i)<script(?![^>]*src=)|\\sstyle=|\\son[a-z]+=|https?://", page);
        foreach (var script in Directory.GetFiles(Web, "*.js")) Assert.DoesNotMatch("innerHTML|outerHTML|insertAdjacentHTML|\\beval\\(", File.ReadAllText(script));
    }

    [Fact]
    public async Task The_sample_is_a_real_game_with_a_recognised_crash()
    {
        var (status, game) = await Call("POST", "/api/sample");
        Assert.Equal((200, true), (status, game.GetProperty("watch").GetBoolean()));
        Assert.Equal(["emptied", null, null], Vault.Snapshots().Select(s => s.Warning?.Key));
        Assert.Equal(200, (await Call("POST", "/api/sample")).Status); // a second one gets a folder of its own
        Assert.Equal(2, Vault.Games().Count);
    }

    // ---- languages ----------------------------------------------------------------------------------------

    private static Dictionary<string, string> Texts(string language) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Web, "locales", $"{language}.json")))!;

    [Fact]
    public void Both_languages_have_the_same_texts_with_the_same_values()
    {
        var (en, tr) = (Texts("en"), Texts("tr"));
        Assert.Equal(en.Keys, tr.Keys);
        static string Holes(string s) => string.Join(',', Regex.Matches(s, @"\{\w+\}").Select(m => m.Value).Distinct().Order());
        Assert.All(en, t => Assert.Equal(Holes(t.Value), Holes(tr[t.Key])));
        Assert.All(tr.Values.Concat(en.Values), v => Assert.False(string.IsNullOrWhiteSpace(v)));
    }

    [Fact]
    public void Every_problem_and_warning_has_a_text()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src"));
        var code = string.Concat(Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("obj")).Select(File.ReadAllText));
        var texts = Texts("en");
        var problems = Regex.Matches(code, "(?:Problem\\(|error = )\"(\\w+)\"").Select(m => m.Groups[1].Value).Append("busy").Distinct().ToList();
        Assert.True(problems.Count > 20);
        Assert.Empty(problems.Where(k => !texts.ContainsKey($"error.{k}") && k is not ("vaultInUse" or "vaultTooNew" or "catalogueDamaged"))); // these are only seen in the console
        Assert.Empty(new[] { "emptied", "zeroed", "shrunk", "filesGone", "older" }.Where(k => !texts.ContainsKey($"warning.{k}")));
        Assert.Empty(Enum.GetNames<WatchState>().Where(k => !texts.ContainsKey($"watch.{char.ToLowerInvariant(k[0])}{k[1..]}")));
    }

    public override void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        _sentry.Dispose();
        base.Dispose();
    }
}
