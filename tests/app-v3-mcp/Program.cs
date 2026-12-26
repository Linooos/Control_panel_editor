using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Controls;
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
    Check(e.ListTools(McpAccessLevel.Draft).Count == 9, "draft level exposes 3 read + 6 staging tools only");
    Check(e.ListTools(McpAccessLevel.Draft).All(t => !t.Name.Contains("approve") && !t.Name.Contains("install") && !t.Name.Contains("launch") && !t.Name.Contains("execute")), "draft tools contain no approve/install/launch");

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
        string authoring = Path.Combine(dir, "authoring");
        string stateDir = Path.Combine(dir, "state");
        var elevated = new McpRuntimeService(secret, 0, () => true, authoring, stateDir);
        Check(!elevated.IsRunning, "runtime: starts disabled");
        Check(!elevated.Start() && !elevated.IsRunning && elevated.LastErrorCode == "elevated_app_refused", "runtime: elevated refused");

        var svc = new McpRuntimeService(secret, 0, () => false, authoring, stateDir);
        Check(!svc.IsRunning && svc.Endpoint == null && svc.Tools().Count == 0, "runtime: initial stopped read-only no endpoint");
        Check(svc.Start() && svc.IsRunning && svc.Port > 0 && svc.Endpoint != null, "runtime: explicit start on ephemeral loopback");
        Check(svc.TryCopyToken(out string t1) && t1.Length == 64, "runtime: token available only through explicit copy");
        Check(svc.Tools().Count == 3 && svc.Tools().All(t => !t.Name.Contains("approve")), "runtime: only read-only tools");
        Check(svc.AccessLevel == McpAccessLevel.ReadOnly && !elevated.SetDraftWritesEnabled(true), "runtime: starts readonly and stopped service rejects draft elevation");
        Check(svc.SetDraftWritesEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft, "runtime: explicit session gesture enables staging writes");
        Check(svc.Tools().Count == 9 && svc.Tools().Any(t => t.Name == "custom_control_create") && svc.Tools().All(t => !t.Name.Contains("approve") && !t.Name.Contains("launch")), "runtime: draft adds staging tools only");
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
        // The session was opened after the explicit Draft elevation and can
        // create only staging files.
        var rInitDraft = await PostRuntime(init, t1);
        string sDraft = rInitDraft.Headers.GetValues("Mcp-Session-Id").Single();
        _ = await PostRuntime("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", t1, sDraft, "2025-06-18");
        var rCreate = await PostRuntime("""{"jsonrpc":"2.0","id":32,"method":"tools/call","params":{"name":"custom_control_create","arguments":{"id":"local.runtime","name":"Runtime Draft"}}}""", t1, sDraft, "2025-06-18");
        string createBody = await rCreate.Content.ReadAsStringAsync();
        Check(createBody.Contains("custom_control_draft_created") && !createBody.Contains("\"isError\":true"), "runtime: draft session can create staging control");
        Check(File.Exists(Path.Combine(authoring, "local.runtime", "1", "custom-control.json")), "runtime: draft file is under injected staging root only");
        var rApprove = await PostRuntime("""{"jsonrpc":"2.0","id":33,"method":"tools/call","params":{"name":"custom_control_approve","arguments":{"id":"local.runtime"}}}""", t1, sDraft, "2025-06-18");
        Check((await rApprove.Content.ReadAsStringAsync()).Contains("Unknown tool"), "runtime: draft cannot approve/install/launch");
        Check(svc.SetDraftWritesEnabled(false) && svc.Tools().Count == 3, "runtime: draft write permission can be revoked explicitly");
        Check(svc.SetDraftWritesEnabled(true), "runtime: re-enable draft for stop-reset assertion");

        string t2 = "";
        Check(svc.TryRotateToken(out _) && svc.TryCopyToken(out t2) && t2 != t1, "runtime: rotate changes token");
        var oldAfter = await PostRuntime("""{"jsonrpc":"2.0","id":4,"method":"ping"}""", t1, s1, "2025-06-18");
        Check((int)oldAfter.StatusCode == 401, "runtime: old token rejected after rotate");
        var newAfter = await PostRuntime(init, t2);
        Check(newAfter.StatusCode == System.Net.HttpStatusCode.OK, "runtime: new token works after rotate");
        Check(svc.Audit().Count > 0 && svc.Audit().All(a => !a.TokenFingerprint.Contains(t2)), "runtime: audit populated without raw token");

        var conflict = new McpRuntimeService(Path.Combine(dir, "other-secret.json"), svc.Port, () => false,
            Path.Combine(dir, "authoring2"), Path.Combine(dir, "state2"));
        Check(!conflict.Start() && !conflict.IsRunning && conflict.LastErrorCode == "port_unavailable", "runtime: occupied port reports explicit error");
        int port = svc.Port;
        await svc.StopAsync();
        Check(!svc.IsRunning && svc.Endpoint == null, "runtime: stop idempotent first");
        await svc.StopAsync();
        Check(!svc.IsRunning, "runtime: stop idempotent second");
        var restart = new McpRuntimeService(secret, port, () => false, authoring, stateDir);
        Check(restart.Start(), "runtime: port released after stop; persisted DPAPI token reused");
        Check(restart.AccessLevel == McpAccessLevel.ReadOnly && restart.Tools().Count == 3, "runtime: restart defaults read-only despite prior draft session");
        string t3 = "";
        Check(restart.TryCopyToken(out t3) && t3 == t2, "runtime: persisted token reload matches rotated value");
        await restart.StopAsync();
    }
    finally { Directory.Delete(dir, true); }
}

// ------------------------------ staging custom controls ------------------------------
{
    Check(CustomControlStore.TestVectorBaseSha() == "2dee61325537d99bc5b4c15de03af659a72c4fe0e9fbe727e9f398fc270e60ef", "controls: frozen canonical baseSha test vector");
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-controls-" + Guid.NewGuid().ToString("N")[..8]);
    string authoring = Path.Combine(dir, "authoring");
    string stateDir = Path.Combine(dir, "state");
    Directory.CreateDirectory(stateDir);
    try
    {
        var store = new CustomControlStore(authoring, stateDir);
        foreach (var badId in new[] { "A.upper", "..", "a/b", "con", "nul.txt", "trail.", "colon:name", ".lead", "x" })
        {
            bool rejected = false;
            try { store.Create(badId, "Name", null, null); } catch (ControlStoreException ex) { rejected = ex.Code == "invalid_id"; }
            Check(rejected, "controls: invalid/reserved id rejected " + badId);
        }
        var d = store.Create("local.demo", "Demo Control", "desc", "\uE777");
        Check(d.Id == "local.demo" && d.Revision == 1 && d.State == "draft" && d.Files.Count == 2, "controls: create draft revision1 with fixed slots");
        Check(d.Files.Any(f => f.Name == "custom-control.json") && d.Files.Any(f => f.Name == "provider.py"), "controls: fixed filenames");
        Check(store.ListDrafts().Count == 1 && store.ListDrafts()[0].Id == "local.demo", "controls: list persisted");
        bool dup = false; try { store.Create("local.demo", "Again", null, null); } catch (ControlStoreException ex) { dup = ex.Code == "draft_already_exists"; }
        Check(dup, "controls: active draft prevents second create");
        var read = store.Read("local.demo", "provider");
        Check(read.Text != null && read.Text.Contains("NotImplementedError") && read.Info.BaseSha256 == d.BaseSha256, "controls: read provider text / base hash");
        bool stale = false; try { store.UpdateFile("local.demo", "provider", "print('x')\n", new string('0', 64)); } catch (ControlStoreException ex) { stale = ex.Code == "base_sha_mismatch"; }
        Check(stale, "controls: update requires matching baseSha CAS");
        string fixedProvider = "from wcb.v2 import Hub, Row, Icon, Slider, Button, Tile\n\ndef main():\n    return 0\n";
        var u1 = store.UpdateFile("local.demo", "provider", fixedProvider, d.BaseSha256);
        Check(u1.State == "draft" && u1.BaseSha256 != d.BaseSha256 && u1.ValidationOk == null, "controls: CAS update changes base and clears validation");
        string readme = "test readme";
        var u2 = store.UpdateFile("local.demo", "readme", readme, u1.BaseSha256);
        Check(u2.Files.Count == 3 && u2.Files.Any(f => f.Slot == "readme"), "controls: optional readme written");
        var v = store.Validate("local.demo", u2.BaseSha256);
        Check(v.ValidationOk == true && v.ValidationCode == "ok" && v.SyntaxCheck == "not_run_no_runtime" && v.State == "draft", "controls: manifest validation ok; AST explicitly not run");
        bool noVal = false; try { _ = store.RequestReview("local.demo", u2.BaseSha256); } catch (ControlStoreException ex) { noVal = ex.Code == "validation_required"; }
        // Already validated above, so first request_review is allowed; test invalid path separately below.
        Check(!noVal, "controls: validated draft can request review");
        var rr = store.RequestReview("local.demo", u2.BaseSha256);
        Check(rr.State == "ready_for_review", "controls: state ready_for_review");
        var afterEdit = store.UpdateFile("local.demo", "readme", "changed after review", u2.BaseSha256);
        Check(afterEdit.State == "draft" && afterEdit.ValidationOk == null, "controls: editing after review returns to draft and clears validation");
        bool reqAgain = false; try { _ = store.RequestReview("local.demo", afterEdit.BaseSha256); } catch (ControlStoreException ex) { reqAgain = ex.Code == "validation_required"; }
        Check(reqAgain, "controls: request_review rejects unvalidated edit");
        bool badSlot = false; try { _ = store.UpdateFile("local.demo", "../x", "x", afterEdit.BaseSha256); } catch (ControlStoreException ex) { badSlot = ex.Code == "invalid_slot"; }
        Check(badSlot, "controls: non-fixed slot rejected before filesystem");

        var badControl = store.Create("local.bad", "Bad", null, null);
        var badBase = badControl.BaseSha256;
        badBase = store.UpdateFile("local.bad", "manifest", """{"schemaVersion":1,"id":"local.bad","name":"Bad","entrypoint":"provider.py","sdkApi":2,"icon":{"glyph":"\ue777"},"unknown":true}""", badBase).BaseSha256;
        var vb = store.Validate("local.bad", badBase);
        Check(vb.ValidationOk == false && vb.ValidationCode == "manifest_unknown_field" && vb.State == "changes_requested", "controls: invalid manifest records failure");
        bool rejectBadReview = false; try { _ = store.RequestReview("local.bad", vb.BaseSha256); } catch (ControlStoreException ex) { rejectBadReview = ex.Code == "validation_required"; }
        Check(rejectBadReview, "controls: invalid draft cannot request review");
        Check(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).All(p => !p.Contains("WinControlBar.App.") || p.StartsWith(authoring)), "controls: staging writes stay under injected authoring root");
    }
    finally { Directory.Delete(dir, true); }
}

// ------------------------------ Draft tool dispatch through protocol ------------------------------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-draft-rpc-" + Guid.NewGuid().ToString("N")[..8]);
    string authoring = Path.Combine(dir, "authoring");
    string stateDir = Path.Combine(dir, "state");
    Directory.CreateDirectory(stateDir);
    try
    {
        var store = new CustomControlStore(authoring, stateDir);
        var level = McpAccessLevel.ReadOnly;
        var backend = new V2McpReadBackend(new WinControlBar.App.Services.V2HubClient(Path.Combine(dir, "missing-hub.json")), () => level, store);
        var eng = new McpProtocolEngine(Token, backend);
        eng.SetAccessLevel(McpAccessLevel.Draft); level = McpAccessLevel.Draft;
        var r0 = await eng.ProcessAsync("Bearer " + Token, null, null, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        string sid = r0.NewSessionId!;
        _ = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var tl = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Check(tl.Body!.Contains("custom_control_create") && !tl.Body.Contains("custom_control_approve"), "rpc: draft tools listed, no approve tool");
        var cr = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"custom_control_create","arguments":{"id":"local.rpc","name":"RPC Demo","iconGlyph":"\ue777"}}}""");
        Check(cr.Body!.Contains("custom_control_draft_created") && cr.Body.Contains("local.rpc"), "rpc: create returns draft summary");
        var ar = JsonDocument.Parse(cr.Body).RootElement.GetProperty("result");
        Check(!ar.GetProperty("isError").GetBoolean(), "rpc: create isError false");
        string base1 = ar.GetProperty("structuredContent").GetProperty("baseSha256").GetString()!;
        var updObj = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 4, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "custom_control_update_file", ["arguments"] = new JsonObject { ["id"] = "local.rpc", ["slot"] = "provider", ["content"] = "print('draft')\n", ["baseSha256"] = base1 } } };
        var ur = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", updObj.ToJsonString());
        var urStructured = JsonDocument.Parse(ur.Body!).RootElement.GetProperty("result").GetProperty("structuredContent");
        Check(!ur.Body!.Contains("\"isError\":true") && urStructured.GetProperty("state").GetString() == "draft", "rpc: update draft success");
        string base2 = urStructured.GetProperty("baseSha256").GetString()!;
        var vr = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"custom_control_validate\",\"arguments\":{\"id\":\"local.rpc\",\"baseSha256\":\"" + base2 + "\"}}}");
        Check(!vr.Body!.Contains("\"isError\":true") && vr.Body.Contains("\"ok\":true"), "rpc: validate success");
        var qr = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", "{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":\"custom_control_request_review\",\"arguments\":{\"id\":\"local.rpc\",\"baseSha256\":\"" + base2 + "\"}}}");
        Check(!qr.Body!.Contains("\"isError\":true") && qr.Body.Contains("ready_for_review"), "rpc: request review success");
        bool approveRejected = true;
        var apr = await eng.ProcessAsync("Bearer " + Token, sid, "2025-06-18", """{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"custom_control_approve","arguments":{}}}""");
        Check(approveRejected && apr.Body!.Contains("-32602"), "rpc: approve/install/launch absent and rejected");
    }
    finally { Directory.Delete(dir, true); }
}

// ------------------------------ approval snapshot + installed copy ------------------------------
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-install-" + Guid.NewGuid().ToString("N")[..8]);
    string authoring = Path.Combine(dir, "authoring");
    string stateDir = Path.Combine(dir, "state");
    string installed = Path.Combine(dir, "installed");
    string runtimeDir = Path.Combine(dir, "runtime");
    string sdkDir = Path.Combine(dir, "sdk");
    Directory.CreateDirectory(stateDir); Directory.CreateDirectory(runtimeDir);
    Directory.CreateDirectory(Path.Combine(sdkDir, "wcb"));
    try
    {
        var store = new CustomControlStore(authoring, stateDir);
        var d = store.Create("local.install", "Install Demo", null, "\ue777");
        d = store.Validate("local.install", d.BaseSha256);
        d = store.RequestReview("local.install", d.BaseSha256);
        Check(d.State == "ready_for_review", "install: candidate validated and ready");
        string runtimePath = Path.Combine(runtimeDir, "python.exe");
        File.WriteAllText(runtimePath, "fake-runtime-binary");
        string launcherPath = Path.Combine(sdkDir, "launcher.py");
        File.WriteAllText(launcherPath, "# launcher fixture\n");
        File.WriteAllText(Path.Combine(sdkDir, "wcb", "__init__.py"), "# sdk fixture\n");
        string payloadSha = ControlInstaller.ComputeDirectorySha(sdkDir);
        string runtimeSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(runtimePath))).ToLowerInvariant();
        string launcherSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(launcherPath))).ToLowerInvariant();
        var runtime = new ControlRuntimeInfo(runtimePath, "3.13.test", runtimeSha);
        var sdk = new ControlSdkInfo(2, "3.0-test", sdkDir, payloadSha, launcherPath, launcherSha);
        string hubFile = Path.Combine(dir, "hub.json");
        var elevated = new ControlInstaller(store, installed, stateDir, hubFile, () => true);
        bool elev = false; try { _ = elevated.ApproveAndInstall("local.install", d.BaseSha256, runtime, sdk); }
        catch (ControlStoreException ex) { elev = ex.Code == "elevated_refused"; }
        Check(elev, "install: elevated App refused before approval/install");

        var ins = new ControlInstaller(store, installed, stateDir, hubFile, () => false);
        var rec = ins.ApproveAndInstall("local.install", d.BaseSha256, runtime, sdk, DateTimeOffset.Parse("2026-12-27T00:00:00Z"));
        Check(rec.Id == "local.install" && rec.Revision == 1 && rec.ApprovedAt.StartsWith("2026-12-27") && rec.Files.Count == 2, "install: approval record captured validated snapshot");
        Check(rec.Argv.Count > 10 && rec.Argv[0] == runtimePath && rec.Argv.Contains("--sdk") && rec.Argv.Contains("--hub-file") &&
              rec.Cwd == rec.InstalledDir && rec.InstalledDir.Contains(d.BaseSha256!), "install: deterministic launch plan and content-addressed dir");
        Check(rec.LauncherSha256 == launcherSha && rec.SdkPayloadSha256 == payloadSha && rec.ManifestSha256 == rec.Files.First(f => f.Slot == "manifest").Sha256, "install: record binds file/sdk/launcher hashes");
        Check(File.Exists(Path.Combine(rec.InstalledDir, "custom-control.json")) && File.Exists(Path.Combine(rec.InstalledDir, "provider.py")), "install: fixed files copied into installed dir");
        Check(store.ListDrafts().Count == 0, "install: draft no longer active after installed state");
        var rec2 = store.Create("local.install", "Install Demo v2", null, "\ue777");
        Check(rec2.Revision == 2 && rec2.State == "draft", "install: same id can create next revision while old installed retained");
        Check(Directory.Exists(rec.InstalledDir), "install: old version retained after new draft");
        Check(ins.TryGetRecord("local.install", out var loaded) && loaded != null && loaded.InstalledDir == rec.InstalledDir, "install: record persisted");
        Check(ins.VerifyInstalled(rec, out var vcode) && vcode == "ok", "install: intact installed snapshot verifies");
        string installedProvider = Path.Combine(rec.InstalledDir, "provider.py");
        string originalProvider = File.ReadAllText(installedProvider);
        File.WriteAllText(installedProvider, "tampered");
        Check(!ins.VerifyInstalled(rec, out vcode) && vcode == "installed_tampered", "install: installed file tamper rejected");
        File.WriteAllText(installedProvider, originalProvider);
        // Writing the old staging source after approval must not affect installed bytes.
        File.WriteAllText(Path.Combine(authoring, "local.install", "1", "provider.py"), "staging mutated after approval");
        Check(ins.VerifyInstalled(rec, out vcode) && vcode == "ok", "install: later staging mutation does not alter installed copy");
        File.WriteAllText(runtimePath, "runtime tampered");
        Check(!ins.VerifyInstalled(rec, out vcode) && vcode == "runtime_sha_mismatch", "install: runtime hash recheck before launch verify");
        File.WriteAllText(runtimePath, "fake-runtime-binary");
        var badSdk = sdk with { PayloadSha256 = new string('0', 64) };
        bool sdkRejected = false; try { _ = ins.ApproveAndInstall("local.install", d.BaseSha256, runtime, badSdk); }
        catch (ControlStoreException ex) { sdkRejected = ex.Code == "sdk_payload_sha_mismatch"; }
        Check(sdkRejected, "install: SDK payload hash mismatch rejected");
        var badArgv = new List<string>(rec.Argv); badArgv.Add("--extra"); rec.Argv = badArgv;
        Check(!ins.VerifyInstalled(rec, out vcode) && vcode == "record_argv_mismatch", "install: tampered approval argv rejected");
    }
    finally { Directory.Delete(dir, true); }
}

// ------------------------------ runtime probe + trusted launcher payload ------------------------------
{
    var uvPythonRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uv", "python");
    string? python = Directory.Exists(uvPythonRoot)
        ? Directory.EnumerateDirectories(uvPythonRoot)
            .Select(d => Path.Combine(d, "python.exe")).Where(File.Exists)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
        : null;
    Check(python != null, "runtime probe: host python.exe available for fixture");
    if (python != null)
    {
        var bad0 = await ControlRuntimeProbe.ProbeAsync(null);
        Check(!bad0.Ok && bad0.Code == "runtime_not_absolute", "runtime probe: relative/null rejected");
        string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-probe-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string fake = Path.Combine(dir, "python.exe");
            File.WriteAllText(fake, "not an executable");
            var badFake = await ControlRuntimeProbe.ProbeAsync(fake);
            Check(!badFake.Ok, "runtime probe: fake python.exe rejected");
            var probe = await ControlRuntimeProbe.ProbeAsync(python);
            Check(probe.Ok && probe.Code == "ok" && probe.Runtime != null && probe.Runtime.Sha256.Length == 64 &&
                  probe.Runtime.AbsolutePath == Path.GetFullPath(python), "runtime probe: real CPython reports version/path/SHA");
            Check(probe.Runtime != null && Version.TryParse(probe.Runtime.Version, out var ver) && ver >= new Version(3, 10), "runtime probe: version >=3.10");

            string payload = Path.Combine(AppContext.BaseDirectory, "payload");
            string launcher = Path.Combine(AppContext.BaseDirectory, "launcher.py");
            Check(Directory.Exists(payload) && File.Exists(launcher) && File.Exists(Path.Combine(payload, "wcb", "v2", "__init__.py")),
                "sdk payload: bundled wcb.v2 and trusted launcher copied to App/test output");
            string rev = Path.Combine(dir, "installed-rev");
            Directory.CreateDirectory(rev);
            File.WriteAllText(Path.Combine(rev, "provider.py"),
                "import os,json\nfrom wcb.v2 import Hub\nprint(json.dumps({'sdk':Hub.__module__,'id':os.environ.get('WCB_CONTROL_ID'),'hub':os.environ.get('WCB_V2_HUB_FILE'),'cwd':os.getcwd()}))\n");
            var lpsi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = python, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = dir
            };
            foreach (var a in ControlInstaller.BuildLaunchPlan(python, launcher, payload, "local.launcher", rev, "provider.py", Path.Combine(dir, "hub.json")).Skip(1))
                lpsi.ArgumentList.Add(a);
            using var lp = System.Diagnostics.Process.Start(lpsi)!;
            string lout = await lp.StandardOutput.ReadToEndAsync();
            string lerr = await lp.StandardError.ReadToEndAsync();
            await lp.WaitForExitAsync();
            Check(lp.ExitCode == 0, "launcher: real isolated (-I -B -X utf8 -u) launch exits 0 " + lerr);
            Check(lp.ExitCode == 0 && lout.Trim().Length > 0, "launcher: provider produced JSON output; stderr=" + lerr);
            if (lp.ExitCode == 0 && lout.Trim().Length > 0)
            {
                var lj = JsonDocument.Parse(lout.Trim()).RootElement;
                Check(lj.GetProperty("sdk").GetString() == "wcb.v2.client", "launcher: injects read-only SDK payload into sys.path");
                Check(lj.GetProperty("id").GetString() == "local.launcher" &&
                      lj.GetProperty("cwd").GetString() == rev &&
                      lj.GetProperty("hub").GetString() == Path.Combine(dir, "hub.json"), "launcher: fixed args/env/cwd reach installed provider");
            }
            Check(ControlInstaller.ComputeDirectorySha(payload).Length == 64, "sdk payload: deterministic directory SHA available");
        }
        finally { Directory.Delete(dir, true); }
    }
}

// ------------------------------ managed suspended job + pipes + env whitelist ------------------------------
{
    var uvRoot2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uv", "python");
    string? python = Directory.Exists(uvRoot2)
        ? Directory.EnumerateDirectories(uvRoot2).Select(d => Path.Combine(d, "python.exe")).Where(File.Exists)
            .OrderByDescending(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
        : null;
if (python != null)
{
    string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-managed-" + Guid.NewGuid().ToString("N")[..8]);
    Directory.CreateDirectory(dir);
    try
    {
        var store = new CustomControlStore(Path.Combine(dir, "authoring"), Path.Combine(dir, "state"));
        var probe = await ControlRuntimeProbe.ProbeAsync(python);
        Check(probe.Ok && probe.Runtime != null, "managed: real CPython probe fixture");
        string payload = Path.Combine(AppContext.BaseDirectory, "payload");
        string launcher = Path.Combine(AppContext.BaseDirectory, "launcher.py");
        string payloadSha = ControlInstaller.ComputeDirectorySha(payload);
        string launcherSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(launcher))).ToLowerInvariant();
        var sdk = new ControlSdkInfo(2, "3.0.0", payload, payloadSha, launcher, launcherSha);
        var ins = new ControlInstaller(store, Path.Combine(dir, "installed"), Path.Combine(dir, "state"), Path.Combine(dir, "hub.json"), () => false);
        var launcherSvc = new ControlProcessLauncher(ins, () => false);

        async Task<ControlApprovalRecord> Install(string id, string code)
        {
            var d = store.Create(id, "Managed " + id, null, "\ue777");
            var u = store.UpdateFile(id, "provider", code, d.BaseSha256);
            _ = store.Validate(id, u.BaseSha256);
            _ = store.RequestReview(id, u.BaseSha256);
            return ins.ApproveAndInstall(id, u.BaseSha256, probe.Runtime!, sdk);
        }
        string oldSentinel = Environment.GetEnvironmentVariable("WCB_TEST_SECRET_TOKEN") ?? "";
        Environment.SetEnvironmentVariable("WCB_TEST_SECRET_TOKEN", "SENTINEL123");
        try
        {
            string code1 = "import os,json,time\nprint(json.dumps(sorted(os.environ.keys())),flush=True)\nprint('CWD='+os.getcwd(),flush=True)\nraise SystemExit(7)\n";
            var rec1 = await Install("local.managed1", code1);
            var st1 = launcherSvc.Start(rec1, Path.Combine(dir, "runs"));
            Check(st1.Ok && st1.Process != null && st1.Process.Pid > 0, "managed: CreateProcess suspended/assign job/resume started real CPython");
            var proc1 = st1.Process!;
            var endState = await proc1.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(150);
            Check(endState == ManagedControlState.Failed && proc1.ExitCode == 7, "managed: abnormal exit recorded not auto-restarted");
            string logText = string.Join("\n", proc1.Log.Snapshot().Select(l => l.Text));
            Check(logText.Contains("WCB_V2_HUB_FILE") && logText.Contains("TEMP") && !logText.Contains("WCB_TEST_SECRET_TOKEN") && !logText.Contains("SENTINEL123"),
                "managed: child env rebuilt whitelist; parent secret sentinel absent");
            Check(logText.Contains("CWD=" + rec1.InstalledDir), "managed: working directory fixed installed content-addressed dir");
            proc1.Dispose();

            string code2 = "import subprocess,sys,time\nc=subprocess.Popen([sys.executable,'-I','-B','-c','import time;time.sleep(60)'])\nprint('CHILD='+str(c.pid),flush=True)\ntime.sleep(60)\n";
            var rec2 = await Install("local.managed2", code2);
            var st2 = launcherSvc.Start(rec2, Path.Combine(dir, "runs"));
            Check(st2.Ok && st2.Process != null, "managed: tree fixture started");
            var proc2 = st2.Process!;
            int childPid = 0;
            for (int i = 0; i < 80 && childPid == 0; i++)
            {
                await Task.Delay(50);
                var line = proc2.Log.Snapshot().FirstOrDefault(l => l.Text.StartsWith("CHILD="));
                if (line != null) int.TryParse(line.Text[6..], out childPid);
            }
            Check(childPid > 0, "managed: grandchild spawned and stdout/err dual pump captured pid");
            Check(proc2.State == ManagedControlState.Running, "managed: long-running child remains running");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await proc2.StopAsync();
            sw.Stop();
            Check(sw.Elapsed < TimeSpan.FromSeconds(5.5), "managed: stop bounded <=5s");
            await proc2.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Check(proc2.State == ManagedControlState.Stopped, "managed: stop transitions to stopped");
            Check(proc2.Log.Snapshot().All(l => l.Text.Length <= 2048), "managed: log line bounded after ANSI/control strip");
            bool childGone = false;
            try { using var cp = System.Diagnostics.Process.GetProcessById(childPid); childGone = cp.HasExited; }
            catch (ArgumentException) { childGone = true; }
            Check(childGone, "managed: Stop terminates grandchild via job/tree");
            proc2.Dispose();

            var elevatedLauncher = new ControlProcessLauncher(ins, () => true);
            Check(!elevatedLauncher.Start(rec1, Path.Combine(dir, "runs")).Ok, "managed: elevated start refused");
        }
        finally { Environment.SetEnvironmentVariable("WCB_TEST_SECRET_TOKEN", oldSentinel); }
    }
    finally { Directory.Delete(dir, true); }
}
}

// ------------------------------ session coordinator: select -> approve -> start/stop -> runtime invalidation ------------------------------
{
    var uvRoot3 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uv", "python");
    var pythons = Directory.Exists(uvRoot3)
        ? Directory.EnumerateDirectories(uvRoot3).Select(d => Path.Combine(d, "python.exe")).Where(File.Exists)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray()
        : Array.Empty<string>();
    string? python = pythons.LastOrDefault();
    string? otherPython = pythons.Length > 1 ? pythons.FirstOrDefault(p => !string.Equals(p, python, StringComparison.OrdinalIgnoreCase)) : null;
    Check(python != null, "service: host CPython fixture available");
    if (python != null)
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcb-v3-service-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var svc = new CustomControlRuntimeService(
                Path.Combine(dir, "authoring"), Path.Combine(dir, "state"), Path.Combine(dir, "installed"),
                Path.Combine(dir, "hub.json"), Path.Combine(AppContext.BaseDirectory, "payload"),
                Path.Combine(AppContext.BaseDirectory, "launcher.py"), Path.Combine(dir, "runs"), () => false);
            var d = svc.Store.Create("local.service", "Service Demo", null, "\ue777");
            d = svc.Store.UpdateFile("local.service", "provider", "print('SERVICE_PROVIDER_OK',flush=True)\n", d.BaseSha256);
            d = svc.Store.Validate("local.service", d.BaseSha256);
            d = svc.Store.RequestReview("local.service", d.BaseSha256);
            Check(svc.SelectedRuntime == null && svc.Approve("local.service", d.BaseSha256, out var e0) == null && e0 == "runtime_not_selected",
                "service: approval disabled until Operator selects runtime");
            Check(!await svc.SelectRuntimeAsync(Path.Combine(dir, "missing", "python.exe")) && svc.SelectedRuntime == null &&
                  (svc.LastErrorCode ?? "").Contains("runtime_missing"), "service: bad runtime selection fails closed");
            Check(await svc.SelectRuntimeAsync(python) && svc.SelectedRuntime != null && svc.SelectedRuntime.Version.StartsWith("3."),
                "service: real CPython selection bound in App session");
            var elevated = new CustomControlRuntimeService(
                Path.Combine(dir, "authoring"), Path.Combine(dir, "state"), Path.Combine(dir, "installed"),
                Path.Combine(dir, "hub.json"), Path.Combine(AppContext.BaseDirectory, "payload"),
                Path.Combine(AppContext.BaseDirectory, "launcher.py"), Path.Combine(dir, "runs"), () => true);
            Check(elevated.Approve("local.service", d.BaseSha256, out var ee) == null && ee == "elevated_refused" &&
                  elevated.Start("local.service", out var es) == null && es == "elevated_refused", "service: elevated approval/start refused");
            var rec = svc.Approve("local.service", d.BaseSha256, out var ea);
            Check(rec != null && ea == "" && svc.GetRecord("local.service")?.InstalledDir == rec.InstalledDir, "service: explicit approval installs selected runtime record");
            var p = svc.Start("local.service", out var stErr);
            Check(p != null && stErr == "" && p.Pid > 0, "service: explicit start launches approved instance");
            Check(svc.Start("local.service", out var dupErr) == null && dupErr == "already_running", "service: same id cannot start second instance");
            Check(!svc.Uninstall("local.service", out var unRunErr) && unRunErr == "control_running", "service: uninstall rejected while running");
            var end = await p!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));
            await Task.Delay(100);
            Check(end == ManagedControlState.Stopped && p.ExitCode == 0 && p.Log.Snapshot().Any(l => l.Text.Contains("SERVICE_PROVIDER_OK")),
                "service: normal exit zero and log captured");
            var run = svc.GetRun("local.service");
            Check(run != null && run.State == "stopped" && run.ExitCode == 0 && !string.IsNullOrEmpty(run.ExitedAt), "service: terminal run record persisted with exit code");
            var reopened = new CustomControlRuntimeService(
                Path.Combine(dir, "authoring"), Path.Combine(dir, "state"), Path.Combine(dir, "installed"),
                Path.Combine(dir, "hub.json"), Path.Combine(AppContext.BaseDirectory, "payload"),
                Path.Combine(AppContext.BaseDirectory, "launcher.py"), Path.Combine(dir, "runs"), () => false);
            var reopenedRun = reopened.GetRun("local.service");
            Check(reopenedRun != null && reopenedRun.State == "stopped" && reopenedRun.ExitCode == 0 && reopened.SelectedRuntime == null &&
                  reopened.GetProcess("local.service") == null, "service: App reopen shows run history without auto-start/runtime carryover");
            if (otherPython != null)
            {
                Check(await svc.SelectRuntimeAsync(otherPython), "service: changed runtime selected");
                Check(svc.Start("local.service", out var rcErr) == null && rcErr == "runtime_changed_reapproval_required",
                    "service: changing runtime invalidates old approval for start");
            }
            Check(svc.Uninstall("local.service", out var unErr) && unErr == "" && svc.GetRecord("local.service") == null &&
                  svc.GetRun("local.service") == null && !Directory.Exists(rec!.InstalledDir), "service: uninstall after stop removes installed dir/record/run");
            await svc.StopAsync("unknown-id");
            svc.Shutdown();
            p.Dispose();
        }
        finally { Directory.Delete(dir, true); }
    }
}

Console.WriteLine($"v3 MCP + staging + approval + runtime probe + managed + service: {checks - fails.Count}/{checks} checks passed");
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
