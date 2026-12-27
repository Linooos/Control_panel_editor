using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Mcp;
using WinControlBar.App.Services;

var fails = new List<string>();
int checks = 0;
void Check(bool ok, string what) { checks++; if (!ok) fails.Add(what); }
const string Token = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const string Accept = "application/json, text/event-stream";
string Auth = "Bearer " + Token;
string Init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";

static int ErrCode(string? body) => JsonDocument.Parse(body!).RootElement.GetProperty("error").GetProperty("code").GetInt32();

// ---------- Protocol core: only three read-only tools, no legacy custom_control_* ----------
{
    var backend = new FakeBackend();
    var e = new McpProtocolEngine(Token, backend);
    var r = await e.ProcessAsync(Auth, null, null, Init);
    string sid = r.NewSessionId!;
    Check(r.HttpStatus == 200 && sid.Length == 64 && r.Body!.Contains("wincontrolbar-v4"), "initialize: v4 server session");
    var pre = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
    Check(pre.HttpStatus == 200 && ErrCode(pre.Body) == -32002, "initialize: tools/list before initialized rejected");
    var n = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    Check(n.HttpStatus == 202 && n.Body == null, "initialize: notification accepted 202");
    foreach (var level in new[] { McpAccessLevel.ReadOnly, McpAccessLevel.Draft })
    {
        var l = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":"L","method":"tools/list"}""");
        var root = JsonDocument.Parse(l.Body!).RootElement;
        var tools = root.GetProperty("result").GetProperty("tools");
        Check(tools.GetArrayLength() == 3, $"tools/list {level}: exactly three tools");
        var names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToArray();
        Check(names.SequenceEqual(new[] { "wcb_status", "wcb_catalog_describe", "wcb_snapshot_read" }), $"tools/list {level}: only wcb read tools");
        Check(tools.EnumerateArray().All(t =>
        {
            var s = t.GetProperty("inputSchema");
            return s.GetProperty("type").GetString() == "object" && s.GetProperty("additionalProperties").GetBoolean() == false &&
                   s.GetProperty("properties").EnumerateObject().Count() == 0;
        }), $"tools/list {level}: real closed empty-object inputSchema");
    }
    foreach (var legacy in new[] { "custom_control_list", "custom_control_create", "custom_control_update_file", "custom_control_validate", "custom_control_request_review", "custom_control_approve", "custom_control_read" })
    {
        var c = await e.ProcessAsync(Auth, sid, "2025-06-18", "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"" + legacy + "\",\"arguments\":{}}}");
        Check(c.Body!.Contains("-32602") && c.Body.Contains("unknown_tool"), "legacy tool unreachable: " + legacy);
    }
    var extra = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"wcb_status","arguments":{"x":1}}}""");
    Check(extra.Body!.Contains("-32602") && extra.Body.Contains("unexpected_argument"), "wcb_status rejects unknown field");
    var ok = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"wcb_status","arguments":{}}}""");
    Check(ok.Body!.Contains("wcb_status_ok") && !ok.Body.Contains(Token), "wcb_status call succeeds without leaking token");
    e.RotateToken(new string('b', 64));
    var old = await e.ProcessAsync(Auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":12,"method":"ping"}""");
    Check(old.HttpStatus == 401, "rotation invalidates old token");
    var oldSess = await e.ProcessAsync("Bearer " + new string('b', 64), sid, "2025-06-18", """{"jsonrpc":"2.0","id":12,"method":"ping"}""");
    Check(oldSess.HttpStatus == 404, "rotation clears old session");
    Check(e.SnapshotAudit().All(a => !a.Tool.Contains(Token) && a.TokenFingerprint.Length == 8), "audit bounded metadata, no token");
    Check(e.ListTools(McpAccessLevel.Draft).Count == 3, "Draft enum exposes no legacy tools");
    Check(typeof(McpRuntimeService).GetMethod("SetDraftWritesEnabled") == null, "runtime has no draft elevation API");
}

// ---------- DTO whitelist + deterministic 64 KiB truncation ----------
{
    var snap = new V2AppSnapshotView
    {
        SchemaVersion = 1, Seq = 7, CapturedAt = "2026-12-27T00:00:00Z", HookConnected = true,
        Catalog = new V2CatalogView { Available = true, Version = "v", Hash = new string('a', 64) }, LeaseTtlSec = 6,
    };
    snap.Providers.Add(new V2ProviderView { Provider = "p", Title = "Provider", Online = true });
    for (int r = 0; r < 16; r++)
    {
        var row = new V2RowView { Provider = "p", Title = "风扇控制", Online = r != 0, Id = "row" + r, Template = "inline-slider", LayoutRev = 99, LeaseEpoch = 88 };
        for (int i = 0; i < 4; i++)
            row.Items.Add(new V2ItemView { Slot = "s" + i, Primitive = "text.detail", Props = new() { ["text"] = JsonSerializer.SerializeToElement(new string('x', 1800)) } });
        snap.Rows.Add(row);
    }
    for (int t = 0; t < 16; t++) snap.Tiles.Add(new V2TileView { Provider = "p", Title = new string('标', 50), Id = "t" + t, Kind = "action", Glyph = "\uE777", Online = true });
    var dto = V2McpReadBackend.ProjectSnapshot(snap);
    string js = dto.ToJsonString();
    Check(Encoding.UTF8.GetByteCount(js) <= V2McpReadBackend.MaxDtoBytes, "snapshot DTO <= 64 KiB");
    Check(dto["truncated"]!.GetValue<bool>(), "snapshot large output marked truncated");
    Check(!js.Contains("layoutRev") && !js.Contains("leaseEpoch") && !js.Contains("heartbeat") && !js.Contains("instance"), "snapshot DTO excludes internal counters/instance");
    Check(dto["rows"]!.AsArray().Count < 16 || dto["rows"]!.AsArray()[^1]!["items"]!.AsArray().Count < 4, "truncation removed tail deterministically");

    using var catDoc = JsonDocument.Parse("""
    {"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":"abc","secretPath":"C:\\secret","primitives":{"slider.main":{"kernel":"slider","length":{"default":"fill","min":96,"max":480,"allowFixed":true},"evil":"drop"}},"templates":{"inline-slider":{"kind":"fixed","row":[{"slot":"main","primitive":"slider.main","required":true,"length":"fill"}],"xaml":"drop"}},"unknown":"drop"}
    """);
    var cat = V2McpReadBackend.ProjectCatalog(catDoc.RootElement.Clone());
    string cj = cat.ToJsonString();
    Check(cj.Contains("slider.main") && cj.Contains("inline-slider") && !cj.Contains("secretPath") && !cj.Contains("evil") && !cj.Contains("xaml") && !cj.Contains("unknown"), "catalog DTO whitelists fields and drops secret/behavior extras");
    Check(Encoding.UTF8.GetByteCount(cj) <= V2McpReadBackend.MaxDtoBytes, "catalog DTO <= 64 KiB");
}

// ---------- HTTP loopback: strict request surface, auth limiter, config JSON ----------
{
    var backend = new FakeBackend();
    var engine = new McpProtocolEngine(Token, backend);
    var server = new LoopbackMcpServer(engine, 0); server.Start();
    using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}"), Timeout = TimeSpan.FromSeconds(5) };
    async Task<HttpResponseMessage> Post(string json, string? token = Token, string? sid = null, string? proto = null, string accept = Accept, string path = "/mcp")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("Accept", accept);
        if (sid != null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sid);
        if (proto != null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", proto);
        return await http.SendAsync(req);
    }
    var wrongAccept = await Post(Init, accept: "application/json");
    Check((int)wrongAccept.StatusCode == 406, "HTTP missing event-stream Accept -> 406");
    var query = await Post(Init, path: "/mcp?x=1");
    Check((int)query.StatusCode == 400, "HTTP query target rejected 400");
    var originReq = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Init, Encoding.UTF8, "application/json") };
    originReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token); originReq.Headers.TryAddWithoutValidation("Accept", Accept); originReq.Headers.Add("Origin", "http://evil.invalid");
    Check((int)(await http.SendAsync(originReq)).StatusCode == 403, "HTTP any Origin -> 403");
    var init = await Post(Init); string sid = init.Headers.GetValues("Mcp-Session-Id").Single();
    Check(init.StatusCode == System.Net.HttpStatusCode.OK && sid.Length == 64, "HTTP initialize returns session");
    var notif = await Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", sid: sid, proto: "2025-06-18");
    Check((int)notif.StatusCode == 202, "HTTP initialized notification 202");
    var list = await Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sid: sid, proto: "2025-06-18");
    string listBody = await list.Content.ReadAsStringAsync();
    Check(list.StatusCode == System.Net.HttpStatusCode.OK && listBody.Contains("wcb_status") && !listBody.Contains("custom_control_"), "HTTP tools/list only 3 read tools");
    var get = await http.GetAsync("/mcp"); Check((int)get.StatusCode == 405, "HTTP GET 405");
    var huge = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(new string(' ', 300 * 1024), Encoding.UTF8, "application/json") };
    huge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token); huge.Headers.TryAddWithoutValidation("Accept", Accept);
    Check((int)(await http.SendAsync(huge)).StatusCode == 413, "HTTP oversized body 413");
    async Task<string> Raw(string req)
    {
        using var tcp = new TcpClient(); await tcp.ConnectAsync("127.0.0.1", server.Port);
        var s = tcp.GetStream(); await s.WriteAsync(Encoding.ASCII.GetBytes(req)); using var ms = new MemoryStream();
        try { await s.CopyToAsync(ms); } catch (IOException) { }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    string rawBadHost = await Raw($"POST /mcp HTTP/1.1\r\nHost: evil.invalid\r\nAccept: {Accept}\r\nAuthorization: Bearer {Token}\r\nContent-Type: application/json\r\nContent-Length: {Init.Length}\r\n\r\n{Init}");
    Check(rawBadHost.StartsWith("HTTP/1.1 403"), "raw wrong Host -> 403");
    var auditText = string.Join("|", engine.SnapshotAudit().Select(a => $"{a.Tool}:{a.ResultCode}:{a.TokenFingerprint}"));
    Check(!auditText.Contains(Token), "audit contains no raw token");
    int port = server.Port; await server.DisposeAsync();
    Check(!server.IsRunning && server.Port == 0, "dispose releases listener");
    bool rebound; var s2 = new LoopbackMcpServer(new McpProtocolEngine(Token, backend), port); try { s2.Start(); rebound = true; } catch { rebound = false; }
    if (rebound) await s2.DisposeAsync();
    Check(rebound, "disposed port can rebound");

    // Failed-auth limiter: 20 wrong attempts -> 401, the 21st -> 429. Use a fresh server.
    var limiterServer = new LoopbackMcpServer(new McpProtocolEngine(Token, backend), 0); limiterServer.Start();
    using var limiterHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{limiterServer.Port}"), Timeout = TimeSpan.FromSeconds(5) };
    int last = 0;
    for (int i = 0; i < 21; i++)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Init, Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new string('f', 64)); req.Headers.TryAddWithoutValidation("Accept", Accept);
        last = (int)(await limiterHttp.SendAsync(req)).StatusCode;
        if (i == 19) Check(last == 401, "auth failure #20 -> 401");
    }
    Check(last == 429, "auth failure #21 -> 429 rate limited");
    await limiterServer.DisposeAsync();
}

// ---------- DPAPI secret + runtime service lifecycle / config ----------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v4-mcp-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(dir);
    try
    {
        string secret = Path.Combine(dir, "mcp-secret.json");
        var svc = new McpRuntimeService(secret, 0, () => false);
        Check(!svc.IsRunning && svc.Tools().Count == 0 && svc.AccessLevel == McpAccessLevel.ReadOnly, "runtime starts disabled/readonly");
        Check(svc.Start() && svc.IsRunning && svc.Tools().Count == 3 && !svc.Tools().Any(t => t.Name.StartsWith("custom_")), "runtime starts with three read-only tools");
        Check(svc.TryCopyToken(out var tok) && tok.Length == 64 && tok.All(c => char.IsAsciiHexDigitLower(c) || (c >= '0' && c <= '9')), "token is 64 lowercase hex");
        string full = svc.BuildClientConfigJson(true)!; var parsed = JsonDocument.Parse(full).RootElement;
        string url = parsed.GetProperty("mcpServers").GetProperty("wincontrolbar").GetProperty("url").GetString()!;
        string header = parsed.GetProperty("mcpServers").GetProperty("wincontrolbar").GetProperty("headers").GetProperty("Authorization").GetString()!;
        Check(url == $"http://127.0.0.1:{svc.Port}/mcp" && header == "Bearer " + tok, "config JSON parses, loopback URL and real header");
        string masked = svc.BuildClientConfigJson(false)!;
        Check(!masked.Contains(tok) && masked.Contains("<redacted-token>"), "masked preview contains no real key");
        Check(!File.ReadAllText(secret).Contains(tok), "secret file has no plaintext token");
        string tok2 = "";
        Check(svc.TryRotateToken(out _) && svc.TryCopyToken(out tok2) && tok2 != tok, "rotate changes key");
        await svc.StopAsync(); Check(!svc.IsRunning && svc.Endpoint == null, "stop releases service");
        var elevated = new McpRuntimeService(secret, 0, () => true);
        Check(!elevated.Start() && elevated.LastErrorCode == "elevated_app_refused", "elevated runtime refuses start");
        var restarted = new McpRuntimeService(secret, 0, () => false);
        string tok3 = "";
        Check(restarted.Start() && restarted.TryCopyToken(out tok3) && tok3 == tok2 && restarted.AccessLevel == McpAccessLevel.ReadOnly, "restart reuses secret but resets read-only/off");
        await restarted.StopAsync();
    }
    finally { Directory.Delete(dir, true); }
}

Console.WriteLine($"v4 P1 MCP baseline: {checks - fails.Count}/{checks} checks passed");
if (fails.Count > 0) { foreach (var f in fails) Console.WriteLine("FAIL: " + f); return 1; }
return 0;

sealed class FakeBackend : IMcpToolBackend
{
    public string AppVersion => "test-v4";
    public Task<McpToolOutcome> InvokeAsync(string tool, JsonElement args, CancellationToken ct)
        => Task.FromResult(new McpToolOutcome(new JsonObject { ["tool"] = tool, ["ok"] = true }, false, tool + "_ok"));
}
