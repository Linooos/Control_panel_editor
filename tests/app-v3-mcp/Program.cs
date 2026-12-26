using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Mcp;

var fails = new List<string>();
int checks = 0;
void Check(bool ok, string what) { checks++; if (!ok) fails.Add(what); }

const string Token = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

static async Task<(int Status, string? Body, string? Session)> Rpc(McpProtocolEngine e, string auth, string? sid,
    string? proto, string json)
{
    var r = await e.ProcessAsync(auth, sid, proto, json);
    return (r.HttpStatus, r.Body, r.NewSessionId);
}

static int ErrorCode(string? body) => JsonDocument.Parse(body!).RootElement.GetProperty("error").GetProperty("code").GetInt32();

// ------------------------------ protocol core ------------------------------
{
    var backend = new FakeBackend();
    var e = new McpProtocolEngine(Token, backend);
    string auth = "Bearer " + Token;
    string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
    var bad = await Rpc(e, "Bearer " + new string('b', 64), null, null, init);
    Check(bad.Status == 401, "auth: wrong token 401");
    var initRes = await Rpc(e, auth, null, null, init);
    Check(initRes.Status == 200 && initRes.Session != null && initRes.Session!.Length == 64, "initialize: returns session");
    Check(JsonDocument.Parse(initRes.Body!).RootElement.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-06-18", "initialize: negotiated");
    string sid = initRes.Session!;
    var otherInit = await Rpc(e, auth, null, null, init.Replace("2025-06-18", "2099-01-01"));
    Check(otherInit.Status == 200 && otherInit.Session != null && otherInit.Session != sid, "initialize: unsupported request negotiates a new session");
    Check(JsonDocument.Parse(otherInit.Body!).RootElement.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-06-18", "initialize: returns supported revision");

    var before = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
    Check(before.Status == 200 && ErrorCode(before.Body) == -32002, "phase: tools/list before initialized rejected");
    var ping = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":3,"method":"ping"}""");
    Check(ping.Status == 200 && ping.Body!.Contains("\"result\":{}"), "phase: ping before initialized allowed");
    var noProto = await Rpc(e, auth, sid, null, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    Check(noProto.Status == 400 && ErrorCode(noProto.Body) == -32600, "header: missing protocol 400");
    var wrongProto = await Rpc(e, auth, sid, "1999-01-01", """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    Check(wrongProto.Status == 400, "header: wrong protocol 400");
    var notif = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    Check(notif.Status == 202 && notif.Body == null, "phase: notifications/initialized 202 no body");
    var list = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":"L","method":"tools/list"}""");
    Check(list.Status == 200, "tools/list: 200");
    var listRoot = JsonDocument.Parse(list.Body!).RootElement;
    Check(listRoot.GetProperty("id").GetString() == "L", "tools/list: string id echoed");
    var tools = listRoot.GetProperty("result").GetProperty("tools");
    Check(tools.GetArrayLength() == 3, "tools/list: three read-only tools");
    Check(tools.EnumerateArray().Any(t => t.GetProperty("name").GetString() == "wcb_status"), "tools/list: wcb_status present");

    var missing = await Rpc(e, auth, null, "2025-06-18", """{"jsonrpc":"2.0","id":4,"method":"tools/list"}""");
    Check(missing.Status == 400 && ErrorCode(missing.Body) == -32600, "session: missing header 400");
    var unknown = await Rpc(e, auth, new string('f', 64), "2025-06-18", """{"jsonrpc":"2.0","id":4,"method":"tools/list"}""");
    Check(unknown.Status == 404, "session: unknown id 404");
    var dup = await Rpc(e, auth, sid, "2025-06-18", init);
    Check(dup.Status == 400 && ErrorCode(dup.Body) == -32600, "session: duplicate initialize rejected");
    var call = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"wcb_status","arguments":{}}}""");
    Check(call.Status == 200 && call.Body!.Contains("\"structuredContent\":{\"tool\":\"wcb_status\",\"ok\":true}"), "tools/call: structured result");
    Check(backend.Calls == 1, "tools/call: backend invoked once");
    var extra = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"wcb_status","arguments":{"path":"x"}}}""");
    Check(extra.Status == 200 && ErrorCode(extra.Body) == -32602, "tools/call: unexpected argument rejected");
    var unknownTool = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"approve","arguments":{}}}""");
    Check(unknownTool.Status == 200 && ErrorCode(unknownTool.Body) == -32602, "tools/call: unknown/approve tool rejected");
    var unknownMethod = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":8,"method":"resources/list"}""");
    Check(unknownMethod.Status == 200 && ErrorCode(unknownMethod.Body) == -32601, "unknown method -32601");
    var badJson = await Rpc(e, auth, sid, "2025-06-18", "{");
    Check(badJson.Status == 400 && ErrorCode(badJson.Body) == -32700, "parse error -32700");
    var batch = await Rpc(e, auth, null, null, "[]");
    Check(batch.Status == 400 && ErrorCode(batch.Body) == -32600, "batch rejected");
    var missingSessionTools = await Rpc(e, auth, null, null, """{"jsonrpc":"2.0","id":9,"method":"tools/list"}""");
    Check(missingSessionTools.Status == 400, "missing session before method dispatch");

    string newToken = new string('c', 64);
    e.RotateToken(newToken);
    var old = await Rpc(e, auth, sid, "2025-06-18", """{"jsonrpc":"2.0","id":10,"method":"ping"}""");
    Check(old.Status == 401, "rotate: old token rejected");
    var oldSession = await Rpc(e, "Bearer " + newToken, sid, "2025-06-18", """{"jsonrpc":"2.0","id":10,"method":"ping"}""");
    Check(oldSession.Status == 404, "rotate: old session cleared");
    var draftList = await Rpc(e, "Bearer " + newToken, null, null, init);
    e.SetAccessLevel(McpAccessLevel.Draft);
    var afterLevel = await Rpc(e, "Bearer " + newToken, draftList.Session, "2025-06-18", """{"jsonrpc":"2.0","id":11,"method":"ping"}""");
    Check(afterLevel.Status == 404, "level change clears sessions");
    Check(e.ListTools(McpAccessLevel.Draft).Count == 0, "draft level adds no tools before M2 gates");

    var audit = e.SnapshotAudit();
    Check(audit.Count > 0 && audit.Count <= 200, "audit: bounded nonempty");
    string auditText = string.Join("|", audit.Select(a => $"{a.Tool}:{a.ResultCode}:{a.TokenFingerprint}"));
    Check(!auditText.Contains(Token) && !auditText.Contains(newToken), "audit: no raw tokens");
    Check(audit.All(a => a.TokenFingerprint.Length == 8), "audit: fingerprint is 8 hex");
}

// ------------------------------ loopback HTTP ------------------------------
{
    var backend = new FakeBackend();
    var engine = new McpProtocolEngine(Token, backend);
    var server = new LoopbackMcpServer(engine, 0);
    server.Start();
    Check(server.IsRunning && server.Port > 0 && server.Endpoint.StartsWith("http://127.0.0.1:"), "http: bound loopback ephemeral port");
    using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{server.Port}"), Timeout = TimeSpan.FromSeconds(5) };
    string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
    async Task<HttpResponseMessage> Post(string json, string? token = Token, string? sid = null, string? proto = null, string path = "/mcp")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (token != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (sid != null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sid);
        if (proto != null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", proto);
        return await http.SendAsync(req);
    }
    var noAuth = await Post(init, token: null);
    Check((int)noAuth.StatusCode == 401 && noAuth.Headers.WwwAuthenticate.Any(), "http: no auth 401 with challenge");
    var originReq = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(init, Encoding.UTF8, "application/json") };
    originReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    originReq.Headers.Add("Origin", "http://evil.invalid");
    var originResp = await http.SendAsync(originReq);
    Check((int)originResp.StatusCode == 403, "http: any Origin rejected");
    var initResp = await Post(init);
    string initBody = await initResp.Content.ReadAsStringAsync();
    string? sid = initResp.Headers.TryGetValues("Mcp-Session-Id", out var sv) ? sv.Single() : null;
    Check(initResp.StatusCode == System.Net.HttpStatusCode.OK && sid != null && sid.Length == 64, "http: initialize returns session header");
    Check(!initBody.Contains(Token) && !initResp.Headers.ToString().Contains(Token), "http: token not echoed");
    var notifResp = await Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", sid: sid, proto: "2025-06-18");
    Check((int)notifResp.StatusCode == 202 && (await notifResp.Content.ReadAsStringAsync()).Length == 0, "http: notification 202 empty");
    var listResp = await Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sid: sid, proto: "2025-06-18");
    string listBody = await listResp.Content.ReadAsStringAsync();
    Check(listResp.StatusCode == System.Net.HttpStatusCode.OK && listBody.Contains("wcb_snapshot_read"), "http: tools/list works");
    var callResp = await Post("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"wcb_status","arguments":{}}}""", sid: sid, proto: "2025-06-18");
    Check(callResp.StatusCode == System.Net.HttpStatusCode.OK && (await callResp.Content.ReadAsStringAsync()).Contains("wcb_status_ok"), "http: tools/call works");
    var getResp = await http.GetAsync("/mcp");
    Check((int)getResp.StatusCode == 405 && getResp.Content.Headers.Allow.Contains("POST"), "http: GET 405 Allow POST");
    var deleteResp = await http.DeleteAsync("/mcp");
    Check((int)deleteResp.StatusCode == 405, "http: DELETE 405");
    var badPath = await Post(init, path: "/mcp/extra", token: Token);
    Check((int)badPath.StatusCode == 404, "http: unknown path 404");
    var textReq = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(init, Encoding.UTF8, "text/plain") };
    textReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    var textResp = await http.SendAsync(textReq);
    Check((int)textResp.StatusCode == 415, "http: non-JSON content 415");
    var huge = new StringContent(new string(' ', 300 * 1024), Encoding.UTF8, "application/json");
    var hugeReq = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = huge };
    hugeReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    var hugeResp = await http.SendAsync(hugeReq);
    Check((int)hugeResp.StatusCode == 413, "http: oversized body 413");
    // Raw wrong Host / duplicate Authorization.
    async Task<string> Raw(string request)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", server.Port);
        var s = tcp.GetStream();
        var bytes = Encoding.ASCII.GetBytes(request);
        await s.WriteAsync(bytes);
        using var ms = new MemoryStream();
        try { await s.CopyToAsync(ms); }
        catch (IOException) { /* server closed with unread body; response bytes may still be buffered */ }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    string body = init;
    string wrongHost = await Raw($"POST /mcp HTTP/1.1\r\nHost: evil.invalid\r\nAuthorization: Bearer {Token}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}");
    Check(wrongHost.StartsWith("HTTP/1.1 403"), "http: wrong Host 403");
    string dupAuth = await Raw($"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{server.Port}\r\nAuthorization: Bearer {Token}\r\nAuthorization: Bearer {Token}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\n\r\n{body}");
    Check(dupAuth.StartsWith("HTTP/1.1 400"), "http: duplicate Authorization rejected");
    var auditText = string.Join("|", engine.SnapshotAudit().Select(a => $"{a.Tool}:{a.ResultCode}:{a.TokenFingerprint}"));
    Check(!auditText.Contains(Token), "http: audit no raw token");
    Check(backend.Calls == 1, "http: backend only one valid call");
    int capturedPort = server.Port;
    await server.DisposeAsync();
    Check(!server.IsRunning && server.Port == 0, "http: dispose closes listener");
    bool refused = false;
    using (var probe = new TcpClient())
    {
        try { await probe.ConnectAsync("127.0.0.1", capturedPort); refused = false; } catch (SocketException) { refused = true; }
    }
    Check(refused, "http: port refuses after dispose");
    var rebinding = new LoopbackMcpServer(new McpProtocolEngine(Token, backend), capturedPort);
    bool rebound = true;
    try { rebinding.Start(); } catch { rebound = false; }
    if (rebound) await rebinding.DisposeAsync();
    Check(rebound, "http: released port can be rebound");
}

// ------------------------------ DPAPI secret store ------------------------------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-mcp-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        string path = Path.Combine(dir, "mcp-secret.json");
        var store = new McpSecretStore(path);
        Check(!store.TryLoad(out _, out var missing) && missing == "secret_missing", "secret: missing fails closed");
        Check(store.TryRotate(out var token1, out _) && token1.Length == 64, "secret: rotate creates token");
        string disk = File.ReadAllText(path);
        Check(!disk.Contains(token1) && disk.Contains("dpapi-currentuser"), "secret: no plaintext token on disk");
        Check(store.TryLoad(out var token2, out _) && token2 == token1, "secret: DPAPI roundtrip");
        Check(store.TryRotate(out var token3, out _) && token3 != token1, "secret: rotate produces different token");
        Check(store.TryLoad(out var token4, out _) && token4 == token3, "secret: rotated token loads");
        File.WriteAllText(path, "{bad");
        Check(!store.TryLoad(out _, out var badJson) && badJson == "secret_invalid_json", "secret: corrupt JSON fail closed");
        File.WriteAllText(path, """{"v":"1","alg":"dpapi-currentuser","blob":"%%%"}""");
        Check(!store.TryLoad(out _, out var bad64) && bad64 == "secret_invalid_base64", "secret: bad base64 fail closed");
        File.WriteAllText(path, """{"v":"1","alg":"plain","blob":"QQ=="}""");
        Check(!store.TryLoad(out _, out var badAlg) && badAlg == "secret_invalid_envelope", "secret: algorithm downgrade rejected");
        byte[] tampered = Convert.FromBase64String(JsonDocument.Parse("""{"v":"1","alg":"dpapi-currentuser","blob":"AAAAAAAAAAAAAAAA"}""").RootElement.GetProperty("blob").GetString()!);
        File.WriteAllText(path, """{"v":"1","alg":"dpapi-currentuser","blob":"AAAAAAAAAAAAAAAA"}""");
        Check(!store.TryLoad(out _, out var unprot) && unprot == "secret_unprotect_failed", "secret: tampered DPAPI blob rejected");
    }
    finally { Directory.Delete(dir, true); }
}

// ------------------------------ runtime service lifecycle ------------------------------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-mcp-runtime-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        string secret = Path.Combine(dir, "mcp-secret.json");
        var elevated = new McpRuntimeService(secret, 0, () => true);
        Check(!elevated.IsRunning, "runtime: starts disabled");
        Check(!elevated.Start() && !elevated.IsRunning && elevated.LastErrorCode == "elevated_app_refused", "runtime: elevated refused");

        var svc = new McpRuntimeService(secret, 0, () => false);
        Check(!svc.IsRunning && svc.Endpoint == null && svc.Tools().Count == 0, "runtime: initial stopped read-only no endpoint");
        Check(svc.Start() && svc.IsRunning && svc.Port > 0 && svc.Endpoint != null, "runtime: explicit start on ephemeral loopback");
        Check(svc.TryCopyToken(out string t1) && t1.Length == 64, "runtime: token available only through explicit copy");
        Check(svc.Tools().Count == 3 && svc.Tools().All(t => !t.Name.Contains("approve")), "runtime: only read-only tools");
        string redacted = svc.BuildClientConfigJson(false) ?? "";
        string full = svc.BuildClientConfigJson(true) ?? "";
        Check(redacted.Contains(svc.Endpoint!) && !redacted.Contains(t1), "runtime: config redaction hides token");
        Check(full.Contains(svc.Endpoint!) && full.Contains(t1), "runtime: explicit config copy includes token");

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{svc.Port}"), Timeout = TimeSpan.FromSeconds(5) };
        async Task<HttpResponseMessage> PostRuntime(string json, string? tok, string? sid = null, string? proto = null)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (tok != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
            if (sid != null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sid);
            if (proto != null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", proto);
            return await http.SendAsync(req);
        }
        string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
        var rInit = await PostRuntime(init, t1);
        string s1 = rInit.Headers.GetValues("Mcp-Session-Id").Single();
        Check(rInit.StatusCode == System.Net.HttpStatusCode.OK, "runtime: start creates working MCP endpoint");
        var rNote = await PostRuntime("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", t1, s1, "2025-06-18");
        Check((int)rNote.StatusCode == 202, "runtime: notification accepted");
        var rList = await PostRuntime("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", t1, s1, "2025-06-18");
        Check((await rList.Content.ReadAsStringAsync()).Contains("wcb_status"), "runtime: tools/list real server");
        var rCall = await PostRuntime("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"wcb_status","arguments":{}}}""", t1, s1, "2025-06-18");
        string callBody = await rCall.Content.ReadAsStringAsync();
        Check(callBody.Contains("no_discovery") && callBody.Contains("\"isError\":false"), "runtime: wcb_status with no Hub returns safe state");
        Check(!callBody.Contains(t1), "runtime: tool response has no token");

        string t2 = "";
        Check(svc.TryRotateToken(out _) && svc.TryCopyToken(out t2) && t2 != t1, "runtime: rotate changes token");
        var oldAfter = await PostRuntime("""{"jsonrpc":"2.0","id":4,"method":"ping"}""", t1, s1, "2025-06-18");
        Check((int)oldAfter.StatusCode == 401, "runtime: old token rejected after rotate");
        var newAfter = await PostRuntime(init, t2);
        Check(newAfter.StatusCode == System.Net.HttpStatusCode.OK, "runtime: new token works after rotate");
        Check(svc.Audit().Count > 0 && svc.Audit().All(a => !a.TokenFingerprint.Contains(t2)), "runtime: audit populated without raw token");

        var conflict = new McpRuntimeService(Path.Combine(dir, "other-secret.json"), svc.Port, () => false);
        Check(!conflict.Start() && !conflict.IsRunning && conflict.LastErrorCode == "port_unavailable", "runtime: occupied port reports explicit error");
        int port = svc.Port;
        await svc.StopAsync();
        Check(!svc.IsRunning && svc.Endpoint == null, "runtime: stop idempotent first");
        await svc.StopAsync();
        Check(!svc.IsRunning, "runtime: stop idempotent second");
        var restart = new McpRuntimeService(secret, port, () => false);
        Check(restart.Start(), "runtime: port released after stop; persisted DPAPI token reused");
        string t3 = "";
        Check(restart.TryCopyToken(out t3) && t3 == t2, "runtime: persisted token reload matches rotated value");
        await restart.StopAsync();
    }
    finally { Directory.Delete(dir, true); }
}

Console.WriteLine($"v3 MCP core: {checks - fails.Count}/{checks} checks passed");
if (fails.Count > 0)
{
    foreach (var f in fails) Console.WriteLine("FAIL: " + f);
    return 1;
}
return 0;

sealed class FakeBackend : IMcpToolBackend
{
    public string AppVersion => "test-1";
    public int Calls;
    public Task<McpToolOutcome> InvokeAsync(string tool, JsonElement args, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(new McpToolOutcome(new JsonObject { ["tool"] = tool, ["ok"] = true }, false, tool + "_ok"));
    }
}
