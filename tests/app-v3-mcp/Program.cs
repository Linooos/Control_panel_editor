using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Drafting;
using WinControlBar.App.Mcp;
using WinControlBar.App.Services;

internal static class Program
{
    private const string Token = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Accept = "application/json, text/event-stream";
    private const string Proto = "2025-06-18";
    private const string Init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
    private static string Auth => "Bearer " + Token;

    private static readonly string[] ReadToolNames =
        { "wcb_status", "wcb_catalog_describe", "wcb_snapshot_read" };

    private static readonly string[] DraftToolNames =
    {
        "control_group_draft_list", "control_group_draft_read", "control_group_draft_create",
        "control_group_draft_update", "control_group_draft_validate", "control_group_draft_request_review"
    };

    private static readonly string[] AllToolNames = ReadToolNames.Concat(DraftToolNames).ToArray();

    private static readonly string[] LegacyToolNames =
    {
        "custom_control_list", "custom_control_read", "custom_control_create", "custom_control_update_file",
        "custom_control_validate", "custom_control_request_review", "custom_control_approve"
    };

    private static readonly string[] ForbiddenToolNames =
    {
        "control_group_draft_approve", "control_group_draft_install", "control_group_draft_run",
        "control_group_draft_enable", "control_group_draft_start", "control_group_draft_stop",
        "control_group_draft_backend_bind", "control_group_draft_device_control",
        "control_group_draft_execute", "control_group_draft_launch", "control_group_draft_delete",
        "approve", "install", "run"
    };

    private static readonly string[] DraftViewKeys = { "envelope", "baseSha256", "status", "validation", "updatedAt" };
    private static readonly string[] DraftSummaryRequiredKeys = { "id", "title", "template", "baseSha256", "status", "updatedAt" };
    private static readonly string[] DraftSummaryAllowedKeys = { "id", "title", "template", "baseSha256", "status", "validation", "updatedAt" };
    private static readonly string[] ErrorKeys = { "code", "path", "validationCode", "validationPath" };
    private static readonly string[] DraftKinds =
    {
        "v4.button", "v4.state_button", "v4.split_state_button", "v4.icon",
        "v4.text", "v4.slider", "v4.slider_trailing_button", "v4.spacer"
    };

    // Expected props contract per kind, mirrored from ControlV4Validator's
    // PropsByKind and per-kind required-field checks.
    private static readonly Dictionary<string, (string[] Props, string[] Required, string[] AnyOfRequired)> KindPropsSpec = new(StringComparer.Ordinal)
    {
        ["v4.button"] = (new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "variant", "glyph", "label" },
            Array.Empty<string>(), new[] { "glyph", "label" }),
        ["v4.state_button"] = (new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "variant", "glyph", "label", "checked", "busy" },
            Array.Empty<string>(), new[] { "glyph", "label" }),
        ["v4.split_state_button"] = (new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "variant", "glyph", "label", "checked", "busy", "moreGlyph", "moreEnabled" },
            Array.Empty<string>(), new[] { "glyph", "label" }),
        ["v4.icon"] = (new[] { "visible", "glyph", "size", "tone", "automationName" },
            new[] { "glyph" }, Array.Empty<string>()),
        ["v4.text"] = (new[] { "visible", "text", "typography", "tone", "maxLines", "automationName" },
            new[] { "text" }, Array.Empty<string>()),
        ["v4.slider"] = (new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "busy", "min", "max", "step", "value", "unit", "showValue" },
            new[] { "min", "max", "step", "value" }, Array.Empty<string>()),
        ["v4.spacer"] = (new[] { "visible", "width", "grow" },
            Array.Empty<string>(), Array.Empty<string>()),
    };
    private static readonly string[] ForbiddenNameWords =
    {
        "approve", "install", "run", "enable", "start", "stop", "backend", "device", "execute", "launch", "delete"
    };

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0 && args[0] == "--serve")
            return await RunServeAsync(args);
        var p1 = new Tally("v4 P1 MCP baseline (adapted)");
        var p4 = new Tally("v4 P4 MCP draft integration");
        try
        {
            await RunP1BaselineAsync(p1);
            await RunP4DraftIntegrationAsync(p4);
        }
        catch (Exception ex)
        {
            Console.WriteLine("UNCAUGHT: " + ex);
            return 1;
        }
        Console.WriteLine($"{p1.Name}: {p1.Passed}/{p1.Checks} checks passed");
        Console.WriteLine($"{p4.Name}: {p4.Passed}/{p4.Checks} checks passed");
        var failures = p1.Fails.Concat(p4.Fails).ToList();
        if (failures.Count > 0)
        {
            foreach (string failure in failures) Console.WriteLine("FAIL: " + failure);
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// Interop host mode: exposes the real runtime endpoint on an ephemeral
    /// loopback port for an external MCP client probe. The bearer token is
    /// handed over only through a short-lived file in a private temp work dir
    /// (never printed), and the file is deleted when the host stops.
    /// </summary>
    private static async Task<int> RunServeAsync(string[] args)
    {
        string handoff = "", stopFile = "", work = "";
        bool draft = false;
        int maxMs = 120000;
        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--handoff" when i + 1 < args.Length: handoff = args[++i]; break;
                case "--stop" when i + 1 < args.Length: stopFile = args[++i]; break;
                case "--work" when i + 1 < args.Length: work = args[++i]; break;
                case "--max-ms" when i + 1 < args.Length: maxMs = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--draft": draft = true; break;
                default:
                    Console.Error.WriteLine("unknown argument: " + args[i]);
                    return 2;
            }
        }
        if (handoff.Length == 0 || stopFile.Length == 0 || work.Length == 0)
        {
            Console.Error.WriteLine("--serve requires --handoff --stop --work");
            return 2;
        }
        Directory.CreateDirectory(work);
        var svc = new McpRuntimeService(
            secretPath: Path.Combine(work, "secret", "mcp-secret.json"),
            port: 0,
            elevatedCheck: () => false,
            draftRoot: Path.Combine(work, "control-group-drafts-v4"));
        try
        {
            if (!svc.Start())
            {
                Console.Error.WriteLine("start failed: " + svc.LastErrorCode);
                return 3;
            }
            if (draft && !svc.SetDraftAuthoringEnabled(true))
            {
                Console.Error.WriteLine("draft enable failed: " + svc.LastErrorCode);
                return 4;
            }
            if (!svc.TryCopyToken(out string token) || token.Length != 64)
            {
                Console.Error.WriteLine("token unavailable");
                return 5;
            }
            var handoffJson = new JsonObject
            {
                ["endpoint"] = svc.Endpoint,
                ["port"] = svc.Port,
                ["token"] = token,
                ["mode"] = draft ? "draft" : "readonly"
            };
            File.WriteAllText(handoff, handoffJson.ToJsonString(), new UTF8Encoding(false));
            Console.WriteLine("READY " + svc.Port);
            Console.Out.Flush();
            long deadline = Environment.TickCount64 + maxMs;
            while (!File.Exists(stopFile) && Environment.TickCount64 < deadline)
                await Task.Delay(50);
            return 0;
        }
        finally
        {
            try { await svc.StopAsync(); } catch { }
            try { if (File.Exists(handoff)) File.Delete(handoff); } catch { }
        }
    }

    // =====================================================================
    // P1 baseline (retained and adapted: default read-only tool surface is 3)
    // =====================================================================
    private static async Task RunP1BaselineAsync(Tally t)
    {
        // ---------- Protocol core: only three read-only tools by default, no legacy custom_control_* ----------
        {
            var backend = new FakeBackend();
            var e = new McpProtocolEngine(Token, backend);
            var r = await e.ProcessAsync(Auth, null, null, Init);
            string sid = r.NewSessionId!;
            t.Check(r.HttpStatus == 200 && sid.Length == 64 && r.Body!.Contains("wincontrolbar-v4"), "initialize: v4 server session");
            var pre = await e.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            t.Check(pre.HttpStatus == 200 && ErrCode(pre.Body) == -32002, "initialize: tools/list before initialized rejected");
            var n = await e.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            t.Check(n.HttpStatus == 202 && n.Body == null, "initialize: notification accepted 202");
            var l = await e.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","id":"L","method":"tools/list"}""");
            var root = JsonDocument.Parse(l.Body!).RootElement;
            var tools = root.GetProperty("result").GetProperty("tools");
            t.Check(tools.GetArrayLength() == 3, "tools/list default: exactly three tools");
            var names = tools.EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToArray();
            t.Check(names.SequenceEqual(ReadToolNames), "tools/list default: only wcb read tools");
            t.Check(tools.EnumerateArray().All(x => EmptyClosedSchema(x.GetProperty("inputSchema"))),
                "tools/list default: real closed empty-object inputSchema");
            foreach (var legacy in LegacyToolNames)
            {
                var c = await e.ProcessAsync(Auth, sid, Proto,
                    "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"" + legacy + "\",\"arguments\":{}}}");
                t.Check(c.Body!.Contains("-32602") && c.Body.Contains("unknown_tool"), "legacy tool unreachable: " + legacy);
            }
            var extra = await e.ProcessAsync(Auth, sid, Proto,
                """{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"wcb_status","arguments":{"x":1}}}""");
            t.Check(extra.Body!.Contains("-32602") && extra.Body.Contains("unexpected_argument"), "wcb_status rejects unknown field");
            var ok = await e.ProcessAsync(Auth, sid, Proto,
                """{"jsonrpc":"2.0","id":11,"method":"tools/call","params":{"name":"wcb_status","arguments":{}}}""");
            t.Check(ok.Body!.Contains("wcb_status_ok") && !ok.Body.Contains(Token), "wcb_status call succeeds without leaking token");
            e.RotateToken(new string('b', 64));
            var old = await e.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","id":12,"method":"ping"}""");
            t.Check(old.HttpStatus == 401, "rotation invalidates old token");
            var oldSess = await e.ProcessAsync("Bearer " + new string('b', 64), sid, Proto, """{"jsonrpc":"2.0","id":12,"method":"ping"}""");
            t.Check(oldSess.HttpStatus == 404, "rotation clears old session");
            t.Check(e.SnapshotAudit().All(a => !a.Tool.Contains(Token) && a.TokenFingerprint.Length == 8), "audit bounded metadata, no token");
            t.Check(e.ListTools(McpAccessLevel.ReadOnly).Count == 3, "ReadOnly enum exposes exactly three tools");
            t.Check(e.ListTools(McpAccessLevel.Draft).Count == 9 && e.ListTools(McpAccessLevel.Draft).All(x => !x.Name.StartsWith("custom_control_")),
                "Draft enum exposes 3 read tools + 6 draft tools and no legacy tools");
            t.Check(typeof(McpRuntimeService).GetMethod("SetDraftWritesEnabled") == null, "runtime has no SetDraftWritesEnabled elevation API");
            var elevation = typeof(McpRuntimeService).GetMethod("SetDraftAuthoringEnabled", new[] { typeof(bool) });
            t.Check(elevation != null && elevation.ReturnType == typeof(bool), "runtime exposes positive SetDraftAuthoringEnabled(bool)");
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
            for (int ti = 0; ti < 16; ti++) snap.Tiles.Add(new V2TileView { Provider = "p", Title = new string('标', 50), Id = "t" + ti, Kind = "action", Glyph = "\uE777", Online = true });
            var dto = V2McpReadBackend.ProjectSnapshot(snap);
            string js = dto.ToJsonString();
            t.Check(Encoding.UTF8.GetByteCount(js) <= V2McpReadBackend.MaxDtoBytes, "snapshot DTO <= 64 KiB");
            t.Check(dto["truncated"]!.GetValue<bool>(), "snapshot large output marked truncated");
            t.Check(!js.Contains("layoutRev") && !js.Contains("leaseEpoch") && !js.Contains("heartbeat") && !js.Contains("instance"), "snapshot DTO excludes internal counters/instance");
            t.Check(dto["rows"]!.AsArray().Count < 16 || dto["rows"]!.AsArray()[^1]!["items"]!.AsArray().Count < 4, "truncation removed tail deterministically");

            using var catDoc = JsonDocument.Parse("""
            {"schemaVersion":2,"catalogVersion":"2026.12.26.2","catalogHash":"abc","secretPath":"C:\\secret","primitives":{"slider.main":{"kernel":"slider","length":{"default":"fill","min":96,"max":480,"allowFixed":true},"evil":"drop"}},"templates":{"inline-slider":{"kind":"fixed","row":[{"slot":"main","primitive":"slider.main","required":true,"length":"fill"}],"xaml":"drop"}},"unknown":"drop"}
            """);
            var cat = V2McpReadBackend.ProjectCatalog(catDoc.RootElement.Clone());
            string cj = cat.ToJsonString();
            t.Check(cj.Contains("slider.main") && cj.Contains("inline-slider") && !cj.Contains("secretPath") && !cj.Contains("evil") && !cj.Contains("xaml") && !cj.Contains("unknown"),
                "catalog DTO whitelists fields and drops secret/behavior extras");
            t.Check(Encoding.UTF8.GetByteCount(cj) <= V2McpReadBackend.MaxDtoBytes, "catalog DTO <= 64 KiB");
        }

        // ---------- HTTP loopback: strict request surface, auth limiter, config JSON ----------
        {
            var backend = new FakeBackend();
            var engine = new McpProtocolEngine(Token, backend);
            var server = new LoopbackMcpServer(engine, 0);
            server.Start();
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
            t.Check((int)wrongAccept.StatusCode == 406, "HTTP missing event-stream Accept -> 406");
            var query = await Post(Init, path: "/mcp?x=1");
            t.Check((int)query.StatusCode == 400, "HTTP query target rejected 400");
            var originReq = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Init, Encoding.UTF8, "application/json") };
            originReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            originReq.Headers.TryAddWithoutValidation("Accept", Accept);
            originReq.Headers.Add("Origin", "http://evil.invalid");
            t.Check((int)(await http.SendAsync(originReq)).StatusCode == 403, "HTTP any Origin -> 403");
            var init = await Post(Init);
            string sid = init.Headers.GetValues("Mcp-Session-Id").Single();
            t.Check(init.StatusCode == HttpStatusCode.OK && sid.Length == 64, "HTTP initialize returns session");
            var notif = await Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", sid: sid, proto: Proto);
            t.Check((int)notif.StatusCode == 202, "HTTP initialized notification 202");
            var list = await Post("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", sid: sid, proto: Proto);
            string listBody = await list.Content.ReadAsStringAsync();
            t.Check(list.StatusCode == HttpStatusCode.OK && listBody.Contains("wcb_status") && !listBody.Contains("custom_control_") && !listBody.Contains("control_group_draft_"),
                "HTTP tools/list only 3 read tools");
            var get = await http.GetAsync("/mcp");
            t.Check((int)get.StatusCode == 405, "HTTP GET 405");
            var huge = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(new string(' ', 300 * 1024), Encoding.UTF8, "application/json") };
            huge.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            huge.Headers.TryAddWithoutValidation("Accept", Accept);
            t.Check((int)(await http.SendAsync(huge)).StatusCode == 413, "HTTP oversized body 413");
            async Task<string> Raw(string req)
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync("127.0.0.1", server.Port);
                var s = tcp.GetStream();
                await s.WriteAsync(Encoding.ASCII.GetBytes(req));
                using var ms = new MemoryStream();
                try { await s.CopyToAsync(ms); } catch (IOException) { }
                return Encoding.UTF8.GetString(ms.ToArray());
            }
            string rawBadHost = await Raw($"POST /mcp HTTP/1.1\r\nHost: evil.invalid\r\nAccept: {Accept}\r\nAuthorization: Bearer {Token}\r\nContent-Type: application/json\r\nContent-Length: {Init.Length}\r\n\r\n{Init}");
            t.Check(rawBadHost.StartsWith("HTTP/1.1 403"), "raw wrong Host -> 403");
            var auditText = string.Join("|", engine.SnapshotAudit().Select(a => $"{a.Tool}:{a.ResultCode}:{a.TokenFingerprint}"));
            t.Check(!auditText.Contains(Token), "audit contains no raw token");
            int port = server.Port;
            await server.DisposeAsync();
            t.Check(!server.IsRunning && server.Port == 0, "dispose releases listener");
            bool rebound;
            var s2 = new LoopbackMcpServer(new McpProtocolEngine(Token, backend), port);
            try { s2.Start(); rebound = true; } catch { rebound = false; }
            if (rebound) await s2.DisposeAsync();
            t.Check(rebound, "disposed port can rebound");

            // Failed-auth limiter: 20 wrong attempts -> 401, the 21st -> 429. Use a fresh server.
            var limiterServer = new LoopbackMcpServer(new McpProtocolEngine(Token, backend), 0);
            limiterServer.Start();
            using var limiterHttp = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{limiterServer.Port}"), Timeout = TimeSpan.FromSeconds(5) };
            int last = 0;
            for (int i = 0; i < 21; i++)
            {
                var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(Init, Encoding.UTF8, "application/json") };
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", new string('f', 64));
                req.Headers.TryAddWithoutValidation("Accept", Accept);
                last = (int)(await limiterHttp.SendAsync(req)).StatusCode;
                if (i == 19) t.Check(last == 401, "auth failure #20 -> 401");
            }
            t.Check(last == 429, "auth failure #21 -> 429 rate limited");
            await limiterServer.DisposeAsync();
        }

        // ---------- DPAPI secret + runtime service lifecycle / config ----------
        {
            string work = Path.Combine(Path.GetTempPath(), "wcb-v4-p1-mcp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                string secret = Path.Combine(work, "secret", "mcp-secret.json");
                string draftRoot = Path.Combine(work, "control-group-drafts-v4");
                var svc = new McpRuntimeService(secret, 0, () => false, draftRoot);
                t.Check(!svc.IsRunning && svc.Tools().Count == 0 && svc.AccessLevel == McpAccessLevel.ReadOnly, "runtime starts disabled/readonly");
                t.Check(!Directory.Exists(draftRoot), "runtime constructs no draft store before Start");
                t.Check(svc.Start() && svc.IsRunning && svc.Tools().Count == 3 && !svc.Tools().Any(x => x.Name.StartsWith("custom_")),
                    "runtime starts with three read-only tools");
                t.Check(!Directory.Exists(draftRoot),
                    "runtime Start in read-only mode creates no draft root (lazy store)");
                t.Check(svc.TryCopyToken(out var tok) && tok.Length == 64 && tok.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')),
                    "token is 64 lowercase hex");
                string full = svc.BuildClientConfigJson(true)!;
                var parsed = JsonDocument.Parse(full).RootElement;
                string url = parsed.GetProperty("mcpServers").GetProperty("wincontrolbar").GetProperty("url").GetString()!;
                string header = parsed.GetProperty("mcpServers").GetProperty("wincontrolbar").GetProperty("headers").GetProperty("Authorization").GetString()!;
                t.Check(url == $"http://127.0.0.1:{svc.Port}/mcp" && header == "Bearer " + tok, "config JSON parses, loopback URL and real header");
                string masked = svc.BuildClientConfigJson(false)!;
                t.Check(!masked.Contains(tok) && masked.Contains("<redacted-token>"), "masked preview contains no real key");
                t.Check(!File.ReadAllText(secret).Contains(tok), "secret file has no plaintext token");
                string tok2 = "";
                t.Check(svc.TryRotateToken(out _) && svc.TryCopyToken(out tok2) && tok2 != tok, "rotate changes key");
                await svc.StopAsync();
                t.Check(!svc.IsRunning && svc.Endpoint == null, "stop releases service");
                string elevatedRoot = Path.Combine(work, "elevated-drafts");
                var elevated = new McpRuntimeService(secret, 0, () => true, elevatedRoot);
                t.Check(!elevated.Start() && elevated.LastErrorCode == "elevated_app_refused", "elevated runtime refuses start");
                t.Check(!Directory.Exists(elevatedRoot), "elevated Start creates no draft root");
                var restarted = new McpRuntimeService(secret, 0, () => false, draftRoot);
                string tok3 = "";
                t.Check(restarted.Start() && restarted.TryCopyToken(out tok3) && tok3 == tok2 && restarted.AccessLevel == McpAccessLevel.ReadOnly,
                    "restart reuses secret but resets read-only/off");
                await restarted.StopAsync();
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
        }
    }

    // =====================================================================
    // P4: declarative control-group draft tool family
    // =====================================================================
    private static async Task RunP4DraftIntegrationAsync(Tally t)
    {
        await RunP4EngineSurfaceChecksAsync(t);
        await RunP4HttpRuntimeFlowAsync(t);
        await RunP4LazyStoreLifecycleChecksAsync(t);
        await RunP4DirectBackendChecksAsync(t);
        RunP4StaticSourceChecks(t);
    }

    private static async Task RunP4EngineSurfaceChecksAsync(Tally t)
    {
        var draftEngine = new McpProtocolEngine(Token, new FakeBackend(), McpAccessLevel.Draft);
        var init = await draftEngine.ProcessAsync(Auth, null, null, Init);
        string sid = init.NewSessionId!;
        await draftEngine.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var list = await draftEngine.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        var arr = JsonNode.Parse(list.Body!)!["result"]!["tools"]!.AsArray();
        t.Check(arr.Count == 9 && ToolNames(arr).SequenceEqual(AllToolNames),
            "engine Draft: lists exactly 3 wcb + 6 control_group_draft_* tools in order");
        string? schemaProblem = SafeAuditSchemas(arr);
        t.Check(schemaProblem == null, "engine Draft: all 9 tool schemas are full closed schemas" + (schemaProblem == null ? "" : ": " + schemaProblem));
        t.Check(ToolNames(arr).All(n => !n.StartsWith("custom_control_")), "engine Draft: no legacy custom_control_* tool names listed");
        t.Check(ToolNames(arr).All(n => !ForbiddenNameWords.Any(w => n.Contains(w, StringComparison.Ordinal))),
            "engine Draft: no approve/install/run/enable/start/stop/backend/device tool names listed");

        async Task<string> Call(string tool, string args)
            => (await draftEngine.ProcessAsync(Auth, sid, Proto,
                "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}"))!.Body!;

        string okList = await Call("control_group_draft_list", "{}");
        t.Check(okList.Contains("control_group_draft_list_ok") && okList.Contains("\"isError\":false"), "engine Draft: draft list call reaches backend");
        string missing = await Call("control_group_draft_read", "{}");
        t.Check(RpcBodyErrorCode(missing) == -32602 && missing.Contains("missing_argument") && missing.Contains("$.id"),
            "engine Draft: draft read missing id -> -32602 missing_argument");
        string unexpected = await Call("control_group_draft_read", "{\"id\":\"fan\",\"extra\":1}");
        t.Check(RpcBodyErrorCode(unexpected) == -32602 && unexpected.Contains("unexpected_argument"),
            "engine Draft: draft tool unknown field -> -32602 unexpected_argument");
        string wrongId = await Call("control_group_draft_read", "{\"id\":5}");
        t.Check(RpcBodyErrorCode(wrongId) == -32602 && wrongId.Contains("invalid_argument") && wrongId.Contains("$.id"),
            "engine Draft: draft tool wrong id type -> -32602 invalid_argument");
        string badSha = await Call("control_group_draft_update", "{\"id\":\"fan\",\"envelope\":{},\"baseSha256\":\"ABC\"}");
        t.Check(RpcBodyErrorCode(badSha) == -32602 && badSha.Contains("invalid_argument") && badSha.Contains("$.baseSha256"),
            "engine Draft: draft update bad baseSha256 -> -32602 invalid_argument");
        string badEnv = await Call("control_group_draft_create", "{\"envelope\":[]}");
        t.Check(RpcBodyErrorCode(badEnv) == -32602 && badEnv.Contains("invalid_argument") && badEnv.Contains("$.envelope"),
            "engine Draft: draft create non-object envelope -> -32602 invalid_argument");
        string dupArg = await Call("control_group_draft_validate", "{\"id\":\"fan\",\"id\":\"fan\"}");
        t.Check(RpcBodyErrorCode(dupArg) == -32602 && dupArg.Contains("duplicate_argument"),
            "engine Draft: duplicate argument rejected -32602 duplicate_argument");
        string validateOk = await Call("control_group_draft_validate", "{\"id\":\"fan\"}");
        t.Check(validateOk.Contains("control_group_draft_validate_ok"), "engine Draft: validate accepts optional baseSha256");
        string requestMissing = await Call("control_group_draft_request_review", "{\"id\":\"fan\"}");
        t.Check(RpcBodyErrorCode(requestMissing) == -32602 && requestMissing.Contains("missing_argument") && requestMissing.Contains("$.baseSha256"),
            "engine Draft: request_review without baseSha256 -> -32602 missing_argument");
        string createExtra = await Call("control_group_draft_create", "{\"envelope\":{},\"id\":\"fan\"}");
        t.Check(RpcBodyErrorCode(createExtra) == -32602 && createExtra.Contains("unexpected_argument"),
            "engine Draft: create rejects extra top-level id argument");
        string nonObjectArgs = (await draftEngine.ProcessAsync(Auth, sid, Proto,
            """{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"control_group_draft_list","arguments":[]}}"""))!.Body!;
        t.Check(RpcBodyErrorCode(nonObjectArgs) == -32602 && nonObjectArgs.Contains("\"arguments\""),
            "engine Draft: non-object arguments rejected with -32602");
        foreach (string legacy in LegacyToolNames)
        {
            string body = await Call(legacy, "{}");
            t.Check(RpcBodyErrorCode(body) == -32602 && body.Contains("unknown_tool"), "engine Draft: legacy tool unknown: " + legacy);
        }
        foreach (string forbidden in ForbiddenToolNames)
        {
            string body = await Call(forbidden, "{}");
            t.Check(RpcBodyErrorCode(body) == -32602 && body.Contains("unknown_tool"), "engine Draft: forbidden tool unknown: " + forbidden);
        }

        var roEngine = new McpProtocolEngine(Token, new FakeBackend());
        var rinit = await roEngine.ProcessAsync(Auth, null, null, Init);
        string rsid = rinit.NewSessionId!;
        await roEngine.ProcessAsync(Auth, rsid, Proto, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var roCall = await roEngine.ProcessAsync(Auth, rsid, Proto,
            """{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"control_group_draft_list","arguments":{}}}""");
        t.Check(RpcBodyErrorCode(roCall.Body!) == -32602 && roCall.Body!.Contains("unknown_tool"),
            "engine ReadOnly: draft tool call rejected as unknown_tool");
        var roList = await roEngine.ProcessAsync(Auth, rsid, Proto, """{"jsonrpc":"2.0","id":7,"method":"tools/list"}""");
        var roToolsArr = JsonNode.Parse(roList.Body!)!["result"]!["tools"]!.AsArray();
        t.Check(roToolsArr.Count == 3 && ToolNames(roToolsArr).SequenceEqual(ReadToolNames),
            "engine ReadOnly: tools/list stays at three wcb tools");

        // Toggling the level invalidates sessions; downgrade back to ReadOnly hides drafts again.
        draftEngine.SetAccessLevel(McpAccessLevel.ReadOnly);
        var afterDowngrade = await draftEngine.ProcessAsync(Auth, sid, Proto, """{"jsonrpc":"2.0","id":8,"method":"tools/list"}""");
        t.Check(afterDowngrade.HttpStatus == 404, "engine: SetAccessLevel(ReadOnly) revokes the prior Draft session");
        var reinit = await draftEngine.ProcessAsync(Auth, null, null, Init);
        string sid2 = reinit.NewSessionId!;
        await draftEngine.ProcessAsync(Auth, sid2, Proto, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var relist = await draftEngine.ProcessAsync(Auth, sid2, Proto, """{"jsonrpc":"2.0","id":9,"method":"tools/list"}""");
        t.Check(ToolNames(JsonNode.Parse(relist.Body!)!["result"]!["tools"]!.AsArray()).SequenceEqual(ReadToolNames),
            "engine: after downgrade the re-initialized session lists only three read tools");
    }

    private static async Task RunP4HttpRuntimeFlowAsync(Tally t)
    {
        string work = Path.Combine(Path.GetTempPath(), "wcb-v4-p4-mcp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string draftRoot = Path.Combine(work, "control-group-drafts-v4");
        string secret = Path.Combine(work, "secret", "mcp-secret.json");
        Directory.CreateDirectory(Path.GetDirectoryName(secret)!);
        Directory.CreateDirectory(Path.Combine(work, "unrelated"));
        File.WriteAllText(Path.Combine(work, "unrelated", "sentinel.txt"), "unchanged");

        var svc = new McpRuntimeService(secret, 0, () => false, draftRoot);
        try
        {
            t.Check(!svc.IsRunning && !svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 0,
                "P4: service defaults off/read-only; draft permission cannot be enabled while stopped");
            t.Check(!Directory.Exists(draftRoot), "P4: draft root does not exist before Start");
            t.Check(svc.Start() && svc.IsRunning, "P4: service Start succeeds");
            t.Check(!Directory.Exists(draftRoot),
                "P4 lazy: Start in read-only mode creates no draft root or directories");
            t.Check(!Directory.Exists(Path.Combine(work, "WinControlBarDeck")),
                "P4: no legacy authoring namespace is created");
            t.Check(svc.Tools().Count == 3 && svc.Tools().Select(x => x.Name).SequenceEqual(ReadToolNames),
                "P4: service starts with exactly 3 read-only tools");
            t.Check(svc.TryCopyToken(out var token) && token.Length == 64, "P4: service token available");
            t.Check(svc.AccessLevel == McpAccessLevel.ReadOnly, "P4: service access level is read-only after Start");

            using var client1 = new McpHttpClient(svc.Port, token);
            string roSid = await client1.InitializeAsync();
            var roTools = ToolsArray(await client1.ListToolsAsync(roSid));
            t.Check(roTools.Count == 3 && ToolNames(roTools).SequenceEqual(ReadToolNames), "P4 HTTP read-only: tools/list is exactly 3 wcb tools");
            t.Check(roTools.All(x => EmptyClosedSchema(x!["inputSchema"]!.AsObject())), "P4 HTTP read-only: 3 tools keep empty closed schemas");
            t.Check(ToolNames(roTools).All(n => !n.StartsWith("control_group_draft_") && !n.StartsWith("custom_control_")),
                "P4 HTTP read-only: no draft or legacy tool listed");

            var deniedList = await client1.CallAsync(roSid, "control_group_draft_list", "{}");
            t.Check(IsRpcError(deniedList, -32602, "unknown_tool"), "P4 HTTP read-only: draft list rejected -32602 unknown_tool");
            var deniedCreate = await client1.CallAsync(roSid, "control_group_draft_create", CreateArgs(ValidDraft(id: "denied")));
            t.Check(IsRpcError(deniedCreate, -32602, "unknown_tool"), "P4 HTTP read-only: draft create rejected -32602 unknown_tool");
            t.Check(!Directory.Exists(draftRoot),
                "P4 HTTP read-only: rejected draft calls leave no draft root, draft or temp state");

            // ---------- explicit Draft permission: store is constructed lazily here ----------
            t.Check(svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft && svc.Tools().Count == 9,
                "P4: explicit SetDraftAuthoringEnabled(true) yields Draft level with 9 tools");
            t.Check(Directory.Exists(Path.Combine(draftRoot, "drafts")) && Directory.Exists(Path.Combine(draftRoot, "tmp")) &&
                    Directory.GetFileSystemEntries(draftRoot).Length == 2 && !Directory.Exists(Path.Combine(draftRoot, "authoring")),
                "P4 lazy: enabling Draft constructs the store at the injected root (only drafts/ and tmp/)");
            var oldSession = await client1.ListToolsAsync(roSid);
            t.Check(oldSession.Status == 404, "P4: enabling Draft invalidates the prior read-only session");

            string sid = await client1.InitializeAsync();
            var draftTools = ToolsArray(await client1.ListToolsAsync(sid));
            t.Check(draftTools.Count == 9 && ToolNames(draftTools).SequenceEqual(AllToolNames),
                "P4 HTTP Draft: tools/list = 3 read + 6 control_group_draft_* tools in order");
            string? schemaProblem = SafeAuditSchemas(draftTools);
            t.Check(schemaProblem == null, "P4 HTTP Draft: full closed schemas for all 9 tools" + (schemaProblem == null ? "" : ": " + schemaProblem));
            t.Check(draftTools.Take(3).All(x => EmptyClosedSchema(x!["inputSchema"]!.AsObject())),
                "P4 HTTP Draft: the 3 read tools keep unchanged empty closed schemas");
            t.Check(ToolNames(draftTools).All(n => !n.StartsWith("custom_control_")), "P4 HTTP Draft: no legacy custom_control_* tools listed");
            t.Check(ToolNames(draftTools).All(n => !ForbiddenNameWords.Any(w => n.Contains(w, StringComparison.Ordinal))),
                "P4 HTTP Draft: no approve/install/run/backend/device names listed");

            // ---------- create ----------
            var createReply = await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(ValidDraft()));
            var created = Outcome(createReply);
            t.Check(created is { IsError: false }, "P4 HTTP: create succeeds");
            t.Check(NoLeak(createReply.Body, token, work, secret), "P4 HTTP: create response leaks no token, temp path or absolute path");
            var createdDraft = created!.Structured["draft"]!.AsObject();
            t.Check(created.Structured.Count == 1 && SameKeys(createdDraft, DraftViewKeys),
                "P4 HTTP: create structuredContent is exactly {draft:{envelope,baseSha256,status,validation,updatedAt}}");
            t.Check(created.Text == "control_group_draft_create_ok", "P4 HTTP: create content text is a stable safe token");
            t.Check(createdDraft["status"]!.GetValue<string>() == "draft" && createdDraft["validation"] == null,
                "P4 HTTP: created draft starts as unvalidated draft status");
            t.Check(createdDraft["envelope"]!["id"]!.GetValue<string>() == "fan" &&
                    createdDraft["envelope"]!["title"]!.GetValue<string>() == "风扇控制" &&
                    createdDraft["envelope"]!["template"]!.GetValue<string>() == "v4.slider_row" &&
                    createdDraft["envelope"]!["items"]!.AsArray().Count == 1,
                "P4 HTTP: created envelope round-trips id/title/template/items");
            t.Check(createdDraft["envelope"]!["items"]![0]!["props"]!["value"]!.GetValue<double>() == 40 &&
                    createdDraft["envelope"]!["items"]![0]!["props"]!["unit"]!.GetValue<string>() == "%",
                "P4 HTTP: created envelope props round-trip");
            var propsObj = createdDraft["envelope"]!["items"]![0]!["props"]!.AsObject();
            t.Check(!propsObj.ContainsKey("defaultValue") && propsObj.All(kv => DraftPropWhitelist.Contains(kv.Key)),
                "P4 HTTP: output envelope props contain only whitelisted v4 prop fields");
            string baseSha1 = createdDraft["baseSha256"]!.GetValue<string>();
            t.Check(IsLowerSha(baseSha1), "P4 HTTP: baseSha256 is 64 lowercase hex");
            t.Check(DateTimeOffset.TryParse(createdDraft["updatedAt"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _),
                "P4 HTTP: updatedAt is ISO8601");

            string envPath = Path.Combine(draftRoot, "drafts", "fan", "envelope.json");
            string metaPath = Path.Combine(draftRoot, "drafts", "fan", "meta.json");
            t.Check(File.Exists(envPath) && File.Exists(metaPath), "P4 HTTP: draft stored as envelope.json + meta.json under injected root");
            t.Check(Sha256Hex(File.ReadAllBytes(envPath)) == baseSha1, "P4 HTTP: baseSha256 equals SHA-256 of stored canonical envelope bytes");
            string[] storedRel = Directory.GetFiles(draftRoot, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(draftRoot, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            t.Check(storedRel.SequenceEqual(new[] { "drafts/fan/envelope.json", "drafts/fan/meta.json" }),
                "P4 HTTP: draft root holds only the two JSON state files for the draft");
            t.Check(!Directory.EnumerateFileSystemEntries(Path.Combine(draftRoot, "tmp")).Any(), "P4 HTTP: tmp directory empty after create");

            // ---------- duplicate create leaves state unchanged ----------
            byte[] envBefore = File.ReadAllBytes(envPath);
            byte[] metaBefore = File.ReadAllBytes(metaPath);
            var dupReply = await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(ValidDraft(title: "Other")));
            var dup = Outcome(dupReply);
            t.Check(dup is { IsError: true } && ErrorCode(dup.Structured) == "draft_exists", "P4 HTTP: duplicate create -> isError draft_exists");
            t.Check(ErrorWhitelisted(dup!.Structured) && NoLeak(dupReply.Body, token, work, secret),
                "P4 HTTP: duplicate error uses only code/path/validation fields and leaks nothing");
            t.Check(File.ReadAllBytes(envPath).SequenceEqual(envBefore) && File.ReadAllBytes(metaPath).SequenceEqual(metaBefore),
                "P4 HTTP: duplicate create leaves stored state unchanged");

            // ---------- list / read ----------
            var listReply = await client1.CallAsync(sid, "control_group_draft_list", "{}");
            var listed = Outcome(listReply);
            t.Check(listed is { IsError: false } && listed.Structured.Count == 1 && listed.Structured["drafts"] is JsonArray,
                "P4 HTTP: list returns structuredContent {drafts:[...]}");
            var listedDrafts = listed!.Structured["drafts"]!.AsArray();
            t.Check(listedDrafts.Count == 1, "P4 HTTP: list returns one draft summary");
            var summary = listedDrafts[0]!.AsObject();
            t.Check(IsSummaryShape(summary, expectValidation: false),
                "P4 HTTP: list summary is closed {id,title,template,baseSha256,status,updatedAt} with validation absent before validate");
            t.Check(!summary.ContainsKey("envelope") && !summary.ContainsKey("items") &&
                    summary["id"]!.GetValue<string>() == "fan" &&
                    summary["title"]!.GetValue<string>() == "风扇控制" &&
                    summary["template"]!.GetValue<string>() == "v4.slider_row" &&
                    summary["baseSha256"]!.GetValue<string>() == baseSha1 &&
                    summary["status"]!.GetValue<string>() == "draft" &&
                    summary["updatedAt"]!.GetValue<string>() == createdDraft["updatedAt"]!.GetValue<string>(),
                "P4 HTTP: list summary matches created draft metadata and omits envelope/items");
            t.Check(!listReply.Body.Contains("\"envelope\"") && !listReply.Body.Contains("\"items\"") && listReply.Body.Length < 2048,
                "P4 HTTP: list response never carries envelopes/items and stays small");
            t.Check(NoLeak(listReply.Body, token, work, secret), "P4 HTTP: list response leaks no token/path");

            var readReply = await client1.CallAsync(sid, "control_group_draft_read", IdArgs("fan"));
            var read = Outcome(readReply);
            t.Check(read is { IsError: false } && read.Structured["draft"]!.ToJsonString() == createdDraft.ToJsonString(),
                "P4 HTTP: read returns the same draft view");
            t.Check(NoLeak(readReply.Body, token, work, secret), "P4 HTTP: read response leaks no token/path");

            // ---------- update compare-and-swap ----------
            var stale = Outcome(await client1.CallAsync(sid, "control_group_draft_update",
                UpdateArgs("fan", ValidDraft(title: "Stale"), new string('0', 64))));
            t.Check(stale is { IsError: true } && ErrorCode(stale.Structured) == "base_sha_mismatch",
                "P4 HTTP: update with wrong baseSha256 -> isError base_sha_mismatch");
            t.Check(File.ReadAllBytes(envPath).SequenceEqual(envBefore) && File.ReadAllBytes(metaPath).SequenceEqual(metaBefore),
                "P4 HTTP: CAS mismatch leaves envelope and meta bytes unchanged");

            var updateReply = await client1.CallAsync(sid, "control_group_draft_update", UpdateArgs("fan", ValidDraft(title: "Updated"), baseSha1));
            var updated = Outcome(updateReply);
            t.Check(updated is { IsError: false }, "P4 HTTP: update with current baseSha256 succeeds");
            t.Check(NoLeak(updateReply.Body, token, work, secret), "P4 HTTP: update response leaks no token/path");
            var updatedDraft = updated!.Structured["draft"]!.AsObject();
            string baseSha2 = updatedDraft["baseSha256"]!.GetValue<string>();
            t.Check(SameKeys(updatedDraft, DraftViewKeys) && baseSha2 != baseSha1 &&
                    updatedDraft["envelope"]!["title"]!.GetValue<string>() == "Updated" &&
                    updatedDraft["status"]!.GetValue<string>() == "draft" && updatedDraft["validation"] == null,
                "P4 HTTP: update returns new hash, new title, draft status, cleared validation");
            t.Check(Sha256Hex(File.ReadAllBytes(envPath)) == baseSha2, "P4 HTTP: update atomically rewrites envelope with matching SHA-256");

            var staleAgain = Outcome(await client1.CallAsync(sid, "control_group_draft_update",
                UpdateArgs("fan", ValidDraft(title: "Stale again"), baseSha1)));
            t.Check(staleAgain is { IsError: true } && ErrorCode(staleAgain.Structured) == "base_sha_mismatch",
                "P4 HTTP: stale baseSha256 rejected after a successful update");
            t.Check(Sha256Hex(File.ReadAllBytes(envPath)) == baseSha2, "P4 HTTP: stale update leaves new envelope intact");

            // ---------- validate / request_review lifecycle ----------
            var earlyReview = Outcome(await client1.CallAsync(sid, "control_group_draft_request_review", ReviewArgs("fan", baseSha2)));
            t.Check(earlyReview is { IsError: true } && ErrorCode(earlyReview.Structured) == "validation_required",
                "P4 HTTP: request_review before validate -> isError validation_required");
            t.Check(ErrorWhitelisted(earlyReview!.Structured), "P4 HTTP: validation_required error whitelisted");

            var badValidate = Outcome(await client1.CallAsync(sid, "control_group_draft_validate",
                new JsonObject { ["id"] = "fan", ["baseSha256"] = new string('f', 64) }.ToJsonString()));
            t.Check(badValidate is { IsError: true } && ErrorCode(badValidate.Structured) == "base_sha_mismatch",
                "P4 HTTP: validate with wrong baseSha256 -> isError base_sha_mismatch");

            var validateReply = await client1.CallAsync(sid, "control_group_draft_validate",
                new JsonObject { ["id"] = "fan", ["baseSha256"] = baseSha2 }.ToJsonString());
            var validated = Outcome(validateReply);
            t.Check(validated is { IsError: false }, "P4 HTTP: validate succeeds");
            t.Check(NoLeak(validateReply.Body, token, work, secret), "P4 HTTP: validate response leaks no token/path");
            var validatedDraft = validated!.Structured["draft"]!.AsObject();
            t.Check(SameKeys(validatedDraft, DraftViewKeys) &&
                    validatedDraft["validation"]!["ok"]!.GetValue<bool>() &&
                    validatedDraft["status"]!.GetValue<string>() == "draft" &&
                    validatedDraft["baseSha256"]!.GetValue<string>() == baseSha2,
                "P4 HTTP: validate returns the same draft shape with validation.ok and unchanged hash/status");
            t.Check(updatedDraft["validation"] == null, "P4 HTTP: earlier update response tree was not mutated by validate");

            var validateAgain = Outcome(await client1.CallAsync(sid, "control_group_draft_validate", IdArgs("fan")));
            t.Check(validateAgain is { IsError: false } && validateAgain.Structured["draft"]!["validation"]!["ok"]!.GetValue<bool>(),
                "P4 HTTP: validate accepts omitted baseSha256");

            var reviewReply = await client1.CallAsync(sid, "control_group_draft_request_review", ReviewArgs("fan", baseSha2));
            var reviewed = Outcome(reviewReply);
            t.Check(reviewed is { IsError: false }, "P4 HTTP: request_review succeeds after validation");
            t.Check(NoLeak(reviewReply.Body, token, work, secret), "P4 HTTP: request_review response leaks no token/path");
            var reviewedDraft = reviewed!.Structured["draft"]!.AsObject();
            t.Check(SameKeys(reviewedDraft, DraftViewKeys) &&
                    reviewedDraft["status"]!.GetValue<string>() == "ready_for_review" &&
                    reviewedDraft["validation"]!["ok"]!.GetValue<bool>() &&
                    reviewedDraft["baseSha256"]!.GetValue<string>() == baseSha2,
                "P4 HTTP: request_review returns ready_for_review with validation.ok");

            var reread = Outcome(await client1.CallAsync(sid, "control_group_draft_read", IdArgs("fan")));
            t.Check(reread is { IsError: false } && reread.Structured["draft"]!["status"]!.GetValue<string>() == "ready_for_review" &&
                    reread.Structured["draft"]!["validation"]!["ok"]!.GetValue<bool>(),
                "P4 HTTP: ready_for_review and validation are persisted and readable");

            // Editing after review goes back to draft and clears validation.
            var afterReviewUpdate = Outcome(await client1.CallAsync(sid, "control_group_draft_update",
                UpdateArgs("fan", ValidDraft(title: "Edited after review"), baseSha2)));
            t.Check(afterReviewUpdate is { IsError: false } &&
                    afterReviewUpdate.Structured["draft"]!["status"]!.GetValue<string>() == "draft" &&
                    afterReviewUpdate.Structured["draft"]!["validation"] == null,
                "P4 HTTP: update after review returns to draft and clears validation");
            string baseSha3 = afterReviewUpdate!.Structured["draft"]!["baseSha256"]!.GetValue<string>();
            var reviewNeedsValidation = Outcome(await client1.CallAsync(sid, "control_group_draft_request_review", ReviewArgs("fan", baseSha3)));
            t.Check(reviewNeedsValidation is { IsError: true } && ErrorCode(reviewNeedsValidation.Structured) == "validation_required",
                "P4 HTTP: edited draft needs a fresh validate before request_review");
            t.Check(Outcome(await client1.CallAsync(sid, "control_group_draft_validate", IdArgs("fan"))) is { IsError: false },
                "P4 HTTP: re-validate after edit succeeds");
            var finalReview = Outcome(await client1.CallAsync(sid, "control_group_draft_request_review", ReviewArgs("fan", baseSha3)));
            t.Check(finalReview is { IsError: false } && finalReview.Structured["draft"]!["status"]!.GetValue<string>() == "ready_for_review",
                "P4 HTTP: second request_review succeeds with fresh validation");

            // ---------- argument validation (engine -32602) ----------
            var extraArg = await client1.CallAsync(sid, "control_group_draft_create",
                "{\"envelope\":" + ValidDraft(id: "evil-extra").ToJsonString() + ",\"extra\":true}");
            t.Check(IsRpcError(extraArg, -32602, "unexpected_argument") && DataPath(extraArg) == "$",
                "P4 HTTP: unknown create argument -> -32602 unexpected_argument");
            var missingEnv = await client1.CallAsync(sid, "control_group_draft_create", "{}");
            t.Check(IsRpcError(missingEnv, -32602, "missing_argument") && DataPath(missingEnv) == "$.envelope",
                "P4 HTTP: create without envelope -> -32602 missing_argument");
            var wrongType = await client1.CallAsync(sid, "control_group_draft_read", "{\"id\":5}");
            t.Check(IsRpcError(wrongType, -32602, "invalid_argument") && DataPath(wrongType) == "$.id",
                "P4 HTTP: read with numeric id -> -32602 invalid_argument");
            var badShaArg = await client1.CallAsync(sid, "control_group_draft_request_review", "{\"id\":\"fan\",\"baseSha256\":\"XYZ\"}");
            t.Check(IsRpcError(badShaArg, -32602, "invalid_argument") && DataPath(badShaArg) == "$.baseSha256",
                "P4 HTTP: malformed baseSha256 argument -> -32602 invalid_argument");
            var traversalId = await client1.CallAsync(sid, "control_group_draft_read", "{\"id\":\"../escape\"}");
            t.Check(IsRpcError(traversalId, -32602, "invalid_argument") && DataPath(traversalId) == "$.id",
                "P4 HTTP: traversal id -> -32602 invalid_argument");
            var upperId = await client1.CallAsync(sid, "control_group_draft_read", "{\"id\":\"Fan\"}");
            t.Check(IsRpcError(upperId, -32602, "invalid_argument"), "P4 HTTP: uppercase id -> -32602 invalid_argument");
            var longId = await client1.CallAsync(sid, "control_group_draft_read", "{\"id\":\"" + new string('a', 49) + "\"}");
            t.Check(IsRpcError(longId, -32602, "invalid_argument"), "P4 HTTP: 49-char id -> -32602 invalid_argument");
            var extraReadArg = await client1.CallAsync(sid, "control_group_draft_read", "{\"id\":\"fan\",\"path\":\"x\"}");
            t.Check(IsRpcError(extraReadArg, -32602, "unexpected_argument"), "P4 HTTP: read rejects extra path argument");
            var validateExtra = await client1.CallAsync(sid, "control_group_draft_validate", "{\"id\":\"fan\",\"x\":1}");
            t.Check(IsRpcError(validateExtra, -32602, "unexpected_argument"), "P4 HTTP: validate rejects unknown argument");
            t.Check(Sha256Hex(File.ReadAllBytes(envPath)) == baseSha3, "P4 HTTP: rejected argument calls leave stored envelope unchanged");

            // ---------- invalid envelopes (store validation -> tool isError, closed error, no state) ----------
            string draftsDir = Path.Combine(draftRoot, "drafts");
            string[] beforeEntries = Directory.GetFileSystemEntries(draftsDir).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            byte[] envBeforeInvalid = File.ReadAllBytes(envPath);
            byte[] metaBeforeInvalid = File.ReadAllBytes(metaPath);

            var evilTop = ValidDraft(id: "evil-top");
            evilTop["script"] = "x";
            var evilTopReply = await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(evilTop));
            var evilTopOutcome = Outcome(evilTopReply);
            t.Check(evilTopOutcome is { IsError: true } &&
                    ErrorCode(evilTopOutcome.Structured) == "invalid_draft" &&
                    evilTopOutcome.Structured["error"]!["validationCode"]!.GetValue<string>() == "unknown_field" &&
                    evilTopOutcome.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.script",
                "P4 HTTP: envelope unknown top-level field -> isError invalid_draft/unknown_field/$.script");
            t.Check(ErrorWhitelisted(evilTopOutcome!.Structured) && NoLeak(evilTopReply.Body, token, work, secret) &&
                    evilTopOutcome.Text == "invalid_draft:unknown_field",
                "P4 HTTP: envelope error contains only code/path/validation fields and leaks nothing");

            var evilProps = ValidDraft(id: "evil-props");
            ((JsonObject)((JsonArray)evilProps["items"]!)[0]!["props"]!)["xaml"] = "x";
            var evilPropsReply = await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(evilProps));
            var evilPropsOutcome = Outcome(evilPropsReply);
            t.Check(evilPropsOutcome is { IsError: true } &&
                    evilPropsOutcome.Structured["error"]!["validationCode"]!.GetValue<string>() == "unknown_field" &&
                    evilPropsOutcome.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.items[0].props.xaml" &&
                    NoLeak(evilPropsReply.Body, token, work, secret),
                "P4 HTTP: props unknown device field xaml rejected at $.items[0].props.xaml");

            var evilItem = ValidDraft(id: "evil-item");
            ((JsonObject)((JsonArray)evilItem["items"]!)[0]!)["stateRev"] = 0;
            var evilItemOutcome = Outcome(await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(evilItem)));
            t.Check(evilItemOutcome is { IsError: true } &&
                    evilItemOutcome.Structured["error"]!["validationCode"]!.GetValue<string>() == "unknown_field" &&
                    evilItemOutcome.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.items[0].stateRev",
                "P4 HTTP: item stateRev is rejected as unknown_field");

            var evilTemplate = Outcome(await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(ValidDraft(id: "evil-template", template: "v4.evil"))));
            t.Check(evilTemplate is { IsError: true } &&
                    evilTemplate.Structured["error"]!["validationCode"]!.GetValue<string>() == "unknown_template" &&
                    evilTemplate.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.template",
                "P4 HTTP: unknown template rejected unknown_template at $.template");

            var emptyTitle = Outcome(await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(ValidDraft(id: "evil-title", title: ""))));
            t.Check(emptyTitle is { IsError: true } &&
                    emptyTitle.Structured["error"]!["validationCode"]!.GetValue<string>() == "invalid_text",
                "P4 HTTP: invalid text rejected with validationCode invalid_text");

            var wrongTypeEnvelope = ValidDraft(id: "evil-type");
            ((JsonObject)((JsonArray)wrongTypeEnvelope["items"]!)[0]!["props"]!)["enabled"] = 1;
            var wrongTypeOutcome = Outcome(await client1.CallAsync(sid, "control_group_draft_create", CreateArgs(wrongTypeEnvelope)));
            t.Check(wrongTypeOutcome is { IsError: true } &&
                    wrongTypeOutcome.Structured["error"]!["validationCode"]!.GetValue<string>() == "invalid_type" &&
                    wrongTypeOutcome.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.items[0].props.enabled",
                "P4 HTTP: wrong prop type inside envelope rejected invalid_type at $.items[0].props.enabled");

            // Invalid envelope supplied to update: rejected without touching existing draft.
            var badUpdateEnv = ValidDraft(title: "Bad update");
            badUpdateEnv["url"] = "http://evil.invalid";
            var badUpdateReply = await client1.CallAsync(sid, "control_group_draft_update", UpdateArgs("fan", badUpdateEnv, baseSha3));
            var badUpdate = Outcome(badUpdateReply);
            t.Check(badUpdate is { IsError: true } && ErrorCode(badUpdate.Structured) == "invalid_draft" &&
                    badUpdate.Structured["error"]!["validationPath"]!.GetValue<string>() == "$.url" &&
                    NoLeak(badUpdateReply.Body, token, work, secret),
                "P4 HTTP: update with unknown envelope field url -> isError invalid_draft at $.url");

            // Oversize raw envelope (> 64 KiB, request body still < 256 KiB).
            string rawEnvelope = ValidDraft(id: "evil-huge").ToJsonString();
            int pad = ControlGroupDraftStore.MaxEnvelopeBytes - Encoding.UTF8.GetByteCount(rawEnvelope) + 16;
            string padded = rawEnvelope[..^1] + new string(' ', pad) + "}";
            string hugeBody = "{\"jsonrpc\":\"2.0\",\"id\":77,\"method\":\"tools/call\",\"params\":{\"name\":\"control_group_draft_create\",\"arguments\":{\"envelope\":" + padded + "}}}";
            var hugeReply = await client1.PostAsync(hugeBody, sid, Proto);
            var hugeOutcome = Outcome(hugeReply);
            t.Check(hugeOutcome is { IsError: true } && ErrorCode(hugeOutcome.Structured) == "invalid_draft" &&
                    hugeOutcome.Structured["error"]!["validationCode"]!.GetValue<string>() == "draft_too_large",
                "P4 HTTP: envelope over 64 KiB -> isError draft_too_large");
            t.Check(NoLeak(hugeReply.Body, token, work, secret) || hugeReply.Status != 200, "P4 HTTP: oversize envelope error leaks no token/path");

            string[] afterEntries = Directory.GetFileSystemEntries(draftsDir).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            t.Check(beforeEntries.SequenceEqual(afterEntries), "P4 HTTP: invalid envelopes created no draft directories or files");
            t.Check(File.ReadAllBytes(envPath).SequenceEqual(envBeforeInvalid) && File.ReadAllBytes(metaPath).SequenceEqual(metaBeforeInvalid),
                "P4 HTTP: invalid update left the existing draft bytes unchanged");
            t.Check(!Directory.EnumerateFileSystemEntries(Path.Combine(draftRoot, "tmp")).Any(), "P4 HTTP: invalid operations leave tmp empty");

            var missingDraft = await client1.CallAsync(sid, "control_group_draft_read", IdArgs("missing"));
            var missingOutcome = Outcome(missingDraft);
            t.Check(missingOutcome is { IsError: true } && ErrorCode(missingOutcome.Structured) == "draft_not_found" &&
                    ErrorWhitelisted(missingOutcome.Structured),
                "P4 HTTP: read missing draft -> isError draft_not_found");
            var reservedId = Outcome(await client1.CallAsync(sid, "control_group_draft_read", IdArgs("con")));
            t.Check(reservedId is { IsError: true } && ErrorCode(reservedId.Structured) == "invalid_id",
                "P4 HTTP: reserved device id passed to store -> isError invalid_id");
            t.Check(!Directory.Exists(Path.Combine(work, "escape")) && !File.Exists(Path.Combine(draftRoot, "escape")),
                "P4 HTTP: no traversal artifact exists");

            // ---------- draft mode: legacy + forbidden names still unknown ----------
            foreach (string legacy in LegacyToolNames)
            {
                var body = await client1.CallAsync(sid, legacy, "{}");
                t.Check(IsRpcError(body, -32602, "unknown_tool"), "P4 HTTP Draft: legacy tool still unknown: " + legacy);
            }
            foreach (string forbidden in ForbiddenToolNames)
            {
                var body = await client1.CallAsync(sid, forbidden, "{}");
                t.Check(IsRpcError(body, -32602, "unknown_tool"), "P4 HTTP Draft: forbidden tool unknown: " + forbidden);
            }

            string serviceAudit = string.Join("|", svc.Audit().Select(a => $"{a.Tool}:{a.ResultCode}:{a.TokenFingerprint}"));
            t.Check(!serviceAudit.Contains(token) &&
                    svc.Audit().Any(a => a.Tool == "control_group_draft_create" && a.ResultCode == "ok") &&
                    svc.Audit().Any(a => a.Tool == "control_group_draft_create" && a.ResultCode == "tool_error") &&
                    svc.Audit().All(a => a.TokenFingerprint.Length == 8),
                "P4 HTTP: service audit logs draft tool outcomes with 8-char fingerprints, never the token");

            // ---------- disable while running -> read-only, sessions revoked ----------
            t.Check(svc.SetDraftAuthoringEnabled(false) && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 3,
                "P4: SetDraftAuthoringEnabled(false) returns the running service to read-only with 3 tools");
            var disabledSession = await client1.ListToolsAsync(sid);
            t.Check(disabledSession.Status == 404, "P4: disabling Draft revokes the prior Draft session");
            string rosid2 = await client1.InitializeAsync();
            t.Check(ToolNames(ToolsArray(await client1.ListToolsAsync(rosid2))).SequenceEqual(ReadToolNames),
                "P4 HTTP: after disable tools/list returns only 3 wcb tools");
            t.Check(IsRpcError(await client1.CallAsync(rosid2, "control_group_draft_list", "{}"), -32602, "unknown_tool"),
                "P4 HTTP: after disable draft tools are rejected as unknown_tool");
            t.Check(DraftFilesExist(Path.Combine(draftRoot, "drafts", "fan")), "P4: disabling Draft keeps existing draft data on disk");

            t.Check(svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft, "P4: Draft can be re-enabled explicitly");
            string sidRe = await client1.InitializeAsync();
            var relisted = Outcome(await client1.CallAsync(sidRe, "control_group_draft_list", "{}"));
            var relistedArr = relisted is { IsError: false } ? relisted.Structured["drafts"] as JsonArray : null;
            t.Check(relistedArr is { Count: 1 } &&
                    relistedArr[0]!["status"]!.GetValue<string>() == "ready_for_review" &&
                    IsSummaryShape(relistedArr[0]!.AsObject(), expectValidation: true) &&
                    relistedArr[0]!["validation"]!["ok"]!.GetValue<bool>() &&
                    !relistedArr[0]!.AsObject().ContainsKey("envelope"),
                "P4 HTTP: drafts persist across disable/enable as summaries with ready_for_review + validation, no envelope");

            // ---------- Stop / restart resets to read-only; data persists ----------
            t.Check(svc.AccessLevel == McpAccessLevel.Draft, "P4: Draft active before Stop");
            await svc.StopAsync();
            t.Check(!svc.IsRunning && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 0,
                "P4: Stop resets to off/read-only with no tools");
            t.Check(!svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.ReadOnly,
                "P4: draft permission cannot be enabled while stopped (no persisted elevation)");
            t.Check(svc.Start() && svc.IsRunning && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 3 &&
                    svc.Tools().Select(x => x.Name).SequenceEqual(ReadToolNames),
                "P4: restart of the same runtime is read-only with 3 tools");
            t.Check(svc.TryCopyToken(out var token2) && token2 == token, "P4: restart reuses the DPAPI secret token");
            using (var client2 = new McpHttpClient(svc.Port, token2))
            {
                string ro3 = await client2.InitializeAsync();
                t.Check(ToolNames(ToolsArray(await client2.ListToolsAsync(ro3))).SequenceEqual(ReadToolNames),
                    "P4 HTTP after restart: tools/list is 3 wcb tools");
                t.Check(IsRpcError(await client2.CallAsync(ro3, "control_group_draft_list", "{}"), -32602, "unknown_tool"),
                    "P4 HTTP after restart: draft list rejected in default read-only");
                t.Check(IsRpcError(await client2.CallAsync(ro3, "control_group_draft_read", IdArgs("fan")), -32602, "unknown_tool"),
                    "P4 HTTP after restart: draft read rejected in default read-only");
                t.Check(svc.SetDraftAuthoringEnabled(true), "P4: explicit draft permission works again after restart");
                string sid3 = await client2.InitializeAsync();
                var relisted2 = Outcome(await client2.CallAsync(sid3, "control_group_draft_list", "{}"));
                var relisted2Arr = relisted2 is { IsError: false } ? relisted2.Structured["drafts"] as JsonArray : null;
                t.Check(relisted2Arr is { Count: 1 } &&
                        relisted2Arr[0]!["id"]!.GetValue<string>() == "fan" &&
                        IsSummaryShape(relisted2Arr[0]!.AsObject(), expectValidation: true) &&
                        !relisted2Arr[0]!.AsObject().ContainsKey("envelope"),
                    "P4 HTTP after restart: drafts persist on disk and list as summaries after explicit permission");
            }
            await svc.StopAsync();

            // A brand-new runtime instance (fresh process semantics) cannot inherit the old permission.
            var fresh = new McpRuntimeService(secret, 0, () => false, draftRoot);
            t.Check(!fresh.IsRunning && fresh.AccessLevel == McpAccessLevel.ReadOnly, "P4: fresh runtime instance starts off/read-only");
            t.Check(fresh.Start() && fresh.AccessLevel == McpAccessLevel.ReadOnly && fresh.Tools().Count == 3,
                "P4: fresh runtime starts read-only with 3 tools (permission never persisted)");
            fresh.TryCopyToken(out var token3);
            using (var client3 = new McpHttpClient(fresh.Port, token3))
            {
                string ro4 = await client3.InitializeAsync();
                t.Check(ToolNames(ToolsArray(await client3.ListToolsAsync(ro4))).SequenceEqual(ReadToolNames),
                    "P4 HTTP fresh runtime: tools/list is 3 wcb tools");
                t.Check(IsRpcError(await client3.CallAsync(ro4, "control_group_draft_read", IdArgs("fan")), -32602, "unknown_tool"),
                    "P4 HTTP fresh runtime: draft read rejected -32602 unknown_tool");
            }
            await fresh.StopAsync();

            // Invalid or legacy draft root: Start stays read-only with no side effects;
            // enabling Draft fails closed while the listening read-only server is unchanged.
            string legacyLikeRoot = Path.Combine(work, "WinControlBarDeck", "authoring");
            var badRoot = new McpRuntimeService(secret, 0, () => false, legacyLikeRoot);
            t.Check(badRoot.Start() && badRoot.IsRunning && badRoot.AccessLevel == McpAccessLevel.ReadOnly && badRoot.Tools().Count == 3,
                "P4 lazy: Start is read-only with 3 tools even when the configured draft root would be invalid");
            t.Check(!Directory.Exists(legacyLikeRoot) && !Directory.Exists(Path.Combine(work, "WinControlBarDeck")),
                "P4 lazy: read-only Start does not touch the legacy-style draft root");
            badRoot.TryCopyToken(out var badToken);
            using (var badClient = new McpHttpClient(badRoot.Port, badToken))
            {
                string badSid = await badClient.InitializeAsync();
                t.Check(!badRoot.SetDraftAuthoringEnabled(true) && badRoot.LastErrorCode == "draft_store_unavailable" &&
                        badRoot.IsRunning && badRoot.AccessLevel == McpAccessLevel.ReadOnly && badRoot.Tools().Count == 3,
                    "P4 lazy: invalid draft root makes enable return false with draft_store_unavailable while staying read-only");
                t.Check(!Directory.Exists(legacyLikeRoot) && !Directory.Exists(Path.Combine(work, "WinControlBarDeck")),
                    "P4 lazy: failed store construction creates no directory");
                var badTools = await badClient.ListToolsAsync(badSid);
                t.Check(badTools.Status == 200 && ToolNames(ToolsArray(badTools)).SequenceEqual(ReadToolNames),
                    "P4 lazy: failed enable keeps the listening read-only server and existing session at 3 tools");
                t.Check(IsRpcError(await badClient.CallAsync(badSid, "control_group_draft_list", "{}"), -32602, "unknown_tool"),
                    "P4 lazy: failed enable leaves draft tools unreachable");
            }
            await badRoot.StopAsync();

            // ---------- filesystem containment / no executable artifacts ----------
            string fullWork = Path.GetFullPath(work);
            string[] allFiles = Directory.GetFiles(work, "*", SearchOption.AllDirectories);
            string[] relFiles = allFiles.Select(p => Path.GetRelativePath(work, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            t.Check(allFiles.All(p => Path.GetFullPath(p).StartsWith(fullWork + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
                "P4: every created file resolves inside the temp work root");
            t.Check(relFiles.SequenceEqual(new[]
                {
                    "control-group-drafts-v4/drafts/fan/envelope.json",
                    "control-group-drafts-v4/drafts/fan/meta.json",
                    "secret/mcp-secret.json",
                    "unrelated/sentinel.txt"
                }),
                "P4: only expected state files exist under the temp root; got: " + string.Join(",", relFiles));
            t.Check(File.ReadAllText(Path.Combine(work, "unrelated", "sentinel.txt")) == "unchanged", "P4: unrelated sentinel file untouched");
            t.Check(allFiles.All(p =>
            {
                string ext = Path.GetExtension(p).ToLowerInvariant();
                return ext is ".json" or ".txt";
            }), "P4: no executable/script artifacts were written by draft tools");
            t.Check(!Directory.EnumerateFileSystemEntries(Path.Combine(draftRoot, "tmp")).Any(), "P4: draft store tmp dir is empty at end");
        }
        finally
        {
            try { await svc.StopAsync(); } catch { }
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static bool DraftFilesExist(string directory)
        => Directory.Exists(directory) && Directory.GetFiles(directory).Length == 2;

    private static async Task RunP4LazyStoreLifecycleChecksAsync(Tally t)
    {
        string work = Path.Combine(Path.GetTempPath(), "wcb-v4-p4-lazy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string root = Path.Combine(work, "control-group-drafts-v4");
        string secret = Path.Combine(work, "secret", "mcp-secret.json");
        var svc = new McpRuntimeService(secret, 0, () => false, root);
        try
        {
            t.Check(!Directory.Exists(root), "P4 lazy lifecycle: temp root has no draft directory before Start");
            t.Check(svc.Start() && svc.IsRunning && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 3,
                "P4 lazy lifecycle: Start is read-only with 3 tools");
            t.Check(!Directory.Exists(root), "P4 lazy lifecycle: Start leaves the draft root absent");
            t.Check(svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft && svc.Tools().Count == 9,
                "P4 lazy lifecycle: first enable grants Draft with 9 tools");
            t.Check(Directory.Exists(Path.Combine(root, "drafts")) && Directory.Exists(Path.Combine(root, "tmp")) &&
                    Directory.GetFileSystemEntries(root).Length == 2,
                "P4 lazy lifecycle: first enable creates the draft store layout at the injected root");
            svc.TryCopyToken(out var token);
            using (var client = new McpHttpClient(svc.Port, token))
            {
                string sid = await client.InitializeAsync();
                var created = Outcome(await client.CallAsync(sid, "control_group_draft_create", CreateArgs(ValidDraft(id: "life"))));
                t.Check(created is { IsError: false }, "P4 lazy lifecycle: enabled store accepts create");
                var createdDraft = created is { IsError: false } ? created.Structured["draft"] as JsonObject : null;
                var listed = Outcome(await client.CallAsync(sid, "control_group_draft_list", "{}"));
                var arr = listed is { IsError: false } ? listed.Structured["drafts"] as JsonArray : null;
                t.Check(arr is { Count: 1 } &&
                        arr[0]!["id"]!.GetValue<string>() == "life" &&
                        createdDraft != null &&
                        arr[0]!["baseSha256"]!.GetValue<string>() == createdDraft["baseSha256"]!.GetValue<string>() &&
                        !arr[0]!.AsObject().ContainsKey("envelope"),
                    "P4 lazy lifecycle: list returns the summary for the new store's draft");
                var read = Outcome(await client.CallAsync(sid, "control_group_draft_read", IdArgs("life")));
                t.Check(read is { IsError: false } && read.Structured["draft"]!["envelope"]!["id"]!.GetValue<string>() == "life",
                    "P4 lazy lifecycle: read still returns the full envelope");
            }
            t.Check(svc.SetDraftAuthoringEnabled(false) && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 3,
                "P4 lazy lifecycle: disable returns read-only with 3 tools");
            t.Check(File.Exists(Path.Combine(root, "drafts", "life", "envelope.json")),
                "P4 lazy lifecycle: disabling keeps stored draft data");
            t.Check(svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft && svc.Tools().Count == 9,
                "P4 lazy lifecycle: re-enable after disable succeeds");
            svc.TryCopyToken(out var token2);
            using (var client = new McpHttpClient(svc.Port, token2))
            {
                string sid = await client.InitializeAsync();
                var relisted = Outcome(await client.CallAsync(sid, "control_group_draft_list", "{}"));
                var arr = relisted is { IsError: false } ? relisted.Structured["drafts"] as JsonArray : null;
                t.Check(arr is { Count: 1 } && arr[0]!["id"]!.GetValue<string>() == "life" &&
                        IsSummaryShape(arr[0]!.AsObject(), expectValidation: false),
                    "P4 lazy lifecycle: re-enabled store reconstructs from disk and reloads the persisted draft");
            }
            await svc.StopAsync();
            t.Check(!svc.IsRunning && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 0,
                "P4 lazy lifecycle: Stop resets to off/read-only");
            Directory.Delete(root, true);
            t.Check(svc.Start() && svc.IsRunning && svc.AccessLevel == McpAccessLevel.ReadOnly && svc.Tools().Count == 3,
                "P4 lazy lifecycle: restart is read-only with 3 tools");
            t.Check(!Directory.Exists(root), "P4 lazy lifecycle: read-only restart does not recreate the deleted draft root");
            t.Check(svc.SetDraftAuthoringEnabled(true) && svc.AccessLevel == McpAccessLevel.Draft && svc.Tools().Count == 9,
                "P4 lazy lifecycle: enabling after Stop/restart grants Draft again");
            t.Check(Directory.Exists(Path.Combine(root, "drafts")) && Directory.Exists(Path.Combine(root, "tmp")) &&
                    Directory.GetFileSystemEntries(Path.Combine(root, "drafts")).Length == 0 &&
                    Directory.GetFileSystemEntries(root).Length == 2,
                "P4 lazy lifecycle: Stop reset the store; re-enable reconstructs a fresh empty store at the root");
            svc.TryCopyToken(out var token3);
            using (var client = new McpHttpClient(svc.Port, token3))
            {
                string sid = await client.InitializeAsync();
                var listed = Outcome(await client.CallAsync(sid, "control_group_draft_list", "{}"));
                var arr = listed is { IsError: false } ? listed.Structured["drafts"] as JsonArray : null;
                t.Check(arr is { Count: 0 }, "P4 lazy lifecycle: reconstructed store lists no stale in-memory drafts");
            }
            await svc.StopAsync();
        }
        finally
        {
            try { await svc.StopAsync(); } catch { }
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static async Task RunP4DirectBackendChecksAsync(Tally t)
    {
        string work = Path.Combine(Path.GetTempPath(), "wcb-v4-p4-backend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string root = Path.Combine(work, "control-group-drafts-v4");
            var store = new ControlGroupDraftStore(root);
            var backend = new V2McpReadBackend(new V2HubClient(), store);

            using (var doc = JsonDocument.Parse("{\"envelope\":{},\"extra\":1}"))
            {
                var r = await backend.InvokeAsync("control_group_draft_create", doc.RootElement.Clone(), CancellationToken.None);
                t.Check(r.IsError && r.StructuredContent["error"]?["code"]?.GetValue<string>() == "unexpected_argument",
                    "P4 backend direct: re-validates unknown argument without the engine");
            }
            using (var doc = JsonDocument.Parse(CreateArgs(ValidDraft(id: "direct"))))
            {
                var r = await backend.InvokeAsync("control_group_draft_create", doc.RootElement.Clone(), CancellationToken.None);
                t.Check(!r.IsError && r.StructuredContent["draft"]?["envelope"]?["id"]?.GetValue<string>() == "direct",
                    "P4 backend direct: create works through injected store");
            }
            using (var doc = JsonDocument.Parse("{}"))
            {
                var r = await backend.InvokeAsync("control_group_draft_list", doc.RootElement.Clone(), CancellationToken.None);
                var arr = r.StructuredContent["drafts"] as JsonArray;
                t.Check(!r.IsError && arr is { Count: 1 } &&
                        arr[0]!["id"]!.GetValue<string>() == "direct" &&
                        IsSummaryShape(arr[0]!.AsObject(), expectValidation: false) &&
                        !arr[0]!.AsObject().ContainsKey("envelope") && !arr[0]!.AsObject().ContainsKey("items"),
                    "P4 backend direct: list returns a summary object without envelope/items");
            }
            using (var doc = JsonDocument.Parse(CreateArgs(ValidDraft(id: "direct-evil", mutate: d => d["command"] = "x"))))
            {
                var r = await backend.InvokeAsync("control_group_draft_create", doc.RootElement.Clone(), CancellationToken.None);
                var err = r.StructuredContent["error"] as JsonObject;
                t.Check(r.IsError && err != null && ErrorWhitelisted(r.StructuredContent) &&
                        err["code"]?.GetValue<string>() == "invalid_draft" &&
                        err["validationCode"]?.GetValue<string>() == "unknown_field" &&
                        err["validationPath"]?.GetValue<string>() == "$.command" &&
                        !r.StructuredContent.ToJsonString().Contains(work) && !r.Text.Contains(work),
                    "P4 backend direct: envelope unknown field rejected, closed error leaks no root path");
            }
            using (var doc = JsonDocument.Parse(IdArgs("direct-evil")))
            {
                var r = await backend.InvokeAsync("control_group_draft_read", doc.RootElement.Clone(), CancellationToken.None);
                t.Check(r.IsError && r.StructuredContent["error"]?["code"]?.GetValue<string>() == "draft_not_found",
                    "P4 backend direct: invalid envelope left no draft behind");
            }
            var lazyBackend = new V2McpReadBackend(new V2HubClient());
            using (var doc = JsonDocument.Parse("{}"))
            {
                var before = await lazyBackend.InvokeAsync("control_group_draft_list", doc.RootElement.Clone(), CancellationToken.None);
                t.Check(before.IsError && before.StructuredContent["error"]?["code"]?.GetValue<string>() == "unknown_tool",
                    "P4 backend direct: no attached store -> draft tool unknown_tool");
                lazyBackend.DraftStore = store;
                var attached = await lazyBackend.InvokeAsync("control_group_draft_list", doc.RootElement.Clone(), CancellationToken.None);
                var attachedArr = attached.StructuredContent["drafts"] as JsonArray;
                t.Check(!attached.IsError && attachedArr is { Count: 1 } &&
                        attachedArr[0]!["id"]!.GetValue<string>() == "direct" &&
                        IsSummaryShape(attachedArr[0]!.AsObject(), expectValidation: false),
                    "P4 backend direct: attaching DraftStore lazily enables summary-only list");
                lazyBackend.DraftStore = null;
                var detached = await lazyBackend.InvokeAsync("control_group_draft_list", doc.RootElement.Clone(), CancellationToken.None);
                t.Check(detached.IsError && detached.StructuredContent["error"]?["code"]?.GetValue<string>() == "unknown_tool",
                    "P4 backend direct: clearing DraftStore disables draft tools again");
            }
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }

    private static void RunP4StaticSourceChecks(Tally t)
    {
        string root = FindRepoRoot();
        string runtimeSrc = File.ReadAllText(Path.Combine(root, "src", "app-v3", "Mcp", "McpRuntimeService.cs"));
        string backendSrc = File.ReadAllText(Path.Combine(root, "src", "app-v3", "Mcp", "V2McpBackend.cs"));
        string toolsSrc = File.ReadAllText(Path.Combine(root, "src", "app-v3", "Mcp", "ControlGroupDraftTools.cs"));
        string protocolSrc = File.ReadAllText(Path.Combine(root, "src", "app-v3", "Mcp", "McpProtocol.cs"));
        string storeSrc = File.ReadAllText(Path.Combine(root, "src", "app-v3", "Drafting", "ControlGroupDraftStore.cs"));
        string csproj = File.ReadAllText(Path.Combine(root, "tests", "app-v3-mcp", "McpTests.csproj"));

        t.Check(!runtimeSrc.Contains("CustomControl", StringComparison.Ordinal) &&
                !runtimeSrc.Contains("SetDraftWritesEnabled", StringComparison.Ordinal) &&
                !runtimeSrc.Contains("\"authoring\"", StringComparison.OrdinalIgnoreCase) &&
                !runtimeSrc.Contains("runs.json", StringComparison.OrdinalIgnoreCase),
            "P4 static: runtime never references M2 CustomControlStore/authoring/runs.json or old SetDraftWritesEnabled");
        t.Check(runtimeSrc.Contains("SetDraftAuthoringEnabled(bool enabled)", StringComparison.Ordinal) &&
                runtimeSrc.Contains("new V2McpReadBackend(new V2HubClient())", StringComparison.Ordinal) &&
                runtimeSrc.Contains("_backend.DraftStore = store", StringComparison.Ordinal) &&
                runtimeSrc.Contains("backend.DraftStore = null", StringComparison.Ordinal) &&
                runtimeSrc.Contains("ControlGroupDraftStore.DefaultRoot", StringComparison.Ordinal),
            "P4 static: runtime exposes positive SetDraftAuthoringEnabled, lazily attaches the v4 store on enable, and clears it on disable/Stop");
        t.Check(!backendSrc.Contains("CustomControl", StringComparison.OrdinalIgnoreCase) &&
                !protocolSrc.Contains("custom_control_", StringComparison.Ordinal),
            "P4 static: backend/protocol contain no legacy custom_control_* dispatch or CustomControl types");
        t.Check(!csproj.Contains("CustomControl", StringComparison.OrdinalIgnoreCase) &&
                !csproj.Contains("Controls\\", StringComparison.Ordinal) &&
                csproj.Contains("ControlGroupDraftStore.cs", StringComparison.Ordinal),
            "P4 static: MCP tests compile the new draft store/validator and no M2 controls runtime");

        string[] forbiddenTokens =
        {
            "Process.Start", "ProcessStartInfo", "System.Diagnostics", "Assembly.Load", "CSharpScript",
            "cmd.exe", "powershell", "python", "CreateProcess", "HttpClient"
        };
        foreach (var (name, src) in new[]
                 {
                     ("McpRuntimeService.cs", runtimeSrc),
                     ("V2McpBackend.cs", backendSrc),
                     ("ControlGroupDraftTools.cs", toolsSrc),
                     ("ControlGroupDraftStore.cs", storeSrc)
                 })
        {
            string hit = forbiddenTokens.FirstOrDefault(tok => src.Contains(tok, StringComparison.OrdinalIgnoreCase)) ?? "";
            t.Check(hit.Length == 0, $"P4 static: {name} contains no process/script/network execution primitive" + (hit.Length == 0 ? "" : " (found " + hit + ")"));
        }

        // Reflection: backend surface is InvokeAsync + DTO projectors only; constructors match the contract.
        var backendInternalMethods = typeof(V2McpReadBackend).GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => (m.IsPublic || m.IsAssembly) && !m.IsSpecialName)
            .Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        t.Check(backendInternalMethods.SequenceEqual(new[] { "InvokeAsync", "ProjectCatalog", "ProjectSnapshot" }),
            "P4 reflection: backend public/internal methods are only InvokeAsync + DTO projectors; got " + string.Join(",", backendInternalMethods));
        var backendCtor = typeof(V2McpReadBackend).GetConstructor(new[] { typeof(V2HubClient), typeof(ControlGroupDraftStore) });
        t.Check(backendCtor != null && backendCtor.GetParameters()[1].IsOptional,
            "P4 reflection: backend supports optional ControlGroupDraftStore injection");
        var draftStoreProp = typeof(V2McpReadBackend).GetProperty("DraftStore");
        t.Check(draftStoreProp != null && draftStoreProp.PropertyType == typeof(ControlGroupDraftStore) && draftStoreProp.CanWrite,
            "P4 reflection: backend exposes a settable lazy DraftStore attachment point");
        t.Check(typeof(McpRuntimeService).GetConstructor(new[] { typeof(string), typeof(int), typeof(Func<bool>), typeof(string) }) != null,
            "P4 reflection: runtime constructor accepts optional draftRoot");
        t.Check(typeof(McpRuntimeService).GetMethod("SetDraftWritesEnabled") == null,
            "P4 reflection: runtime has no SetDraftWritesEnabled");
        var backendSchemaProp = typeof(McpToolDefinition).GetProperty("InputSchema");
        t.Check(backendSchemaProp != null && backendSchemaProp.PropertyType == typeof(JsonObject),
            "P4 reflection: McpToolDefinition carries a JsonObject InputSchema");
    }

    // =====================================================================
    // Test helpers
    // =====================================================================

    private static readonly HashSet<string> DraftPropWhitelist = new(StringComparer.Ordinal)
    {
        "visible", "enabled", "busy", "automationName", "status", "statusText", "errorCode", "variant",
        "glyph", "label", "checked", "moreGlyph", "moreEnabled", "size", "tone", "text", "typography",
        "maxLines", "min", "max", "step", "value", "unit", "showValue", "mode"
    };

    private static int ErrCode(string? body) => JsonDocument.Parse(body!).RootElement.GetProperty("error").GetProperty("code").GetInt32();

    private static int RpcBodyErrorCode(string body) => JsonNode.Parse(body)?["error"]?["code"]?.GetValue<int>() ?? 0;

    private static JsonArray ToolsArray(RpcReply r)
    {
        var root = JsonNode.Parse(r.Body) as JsonObject ?? throw new Exception("response body is not a JSON object");
        return root["result"]!["tools"]!.AsArray();
    }

    private static string[] ToolNames(JsonArray tools) => tools.Select(x => x!["name"]!.GetValue<string>()).ToArray();

    private static bool EmptyClosedSchema(JsonObject schema)
        => schema["type"]?.GetValue<string>() == "object" &&
           schema["additionalProperties"]?.GetValue<bool>() == false &&
           schema["properties"] is JsonObject p && p.Count == 0;

    private static bool EmptyClosedSchema(JsonElement schema)
        => schema.GetProperty("type").GetString() == "object" &&
           schema.GetProperty("additionalProperties").GetBoolean() == false &&
           schema.GetProperty("properties").EnumerateObject().Count() == 0;

    private static ToolOutcome? Outcome(RpcReply r)
    {
        if (r.Status != 200) return null;
        var root = JsonNode.Parse(r.Body) as JsonObject;
        if (root?["result"] is not JsonObject result) return null;
        return new ToolOutcome(
            result["isError"]!.GetValue<bool>(),
            result["structuredContent"]!.AsObject(),
            result["content"]!.AsArray()[0]!["text"]!.GetValue<string>(),
            r.Body);
    }

    private static JsonObject? ErrorObject(RpcReply r)
    {
        if (r.Status != 200) return null;
        var root = JsonNode.Parse(r.Body) as JsonObject;
        return root?["error"] as JsonObject;
    }

    private static bool IsRpcError(RpcReply r, int code, string dataCode)
    {
        var err = ErrorObject(r);
        if (err == null || err["code"]?.GetValue<int>() != code) return false;
        return (err["data"] as JsonObject)?["code"]?.GetValue<string>() == dataCode;
    }

    private static string? DataPath(RpcReply r)
        => (ErrorObject(r)?["data"] as JsonObject)?["path"]?.GetValue<string>();

    private static string ErrorCode(JsonObject structured)
        => structured["error"]?["code"]?.GetValue<string>() ?? "";

    private static bool ErrorWhitelisted(JsonNode? structured)
        => structured is JsonObject obj && obj["error"] is JsonObject err && err.Count > 0 &&
           err.All(kv => ErrorKeys.Contains(kv.Key));

    private static bool SameKeys(JsonObject obj, string[] keys)
        => obj.Count == keys.Length && keys.All(obj.ContainsKey);

    private static bool IsSummaryShape(JsonObject summary, bool expectValidation)
    {
        if (summary.Count != (expectValidation ? 7 : 6)) return false;
        foreach (string key in DraftSummaryRequiredKeys)
            if (!summary.ContainsKey(key)) return false;
        if (summary.ContainsKey("validation") != expectValidation) return false;
        return summary.All(kv => DraftSummaryAllowedKeys.Contains(kv.Key));
    }

    private static bool NoLeak(string body, string token, string work, string secret)
        => !body.Contains(token, StringComparison.Ordinal) &&
           !body.Contains(work, StringComparison.OrdinalIgnoreCase) &&
           !body.Contains(secret, StringComparison.OrdinalIgnoreCase) &&
           !body.Contains(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) &&
           !body.Contains("C:\\", StringComparison.OrdinalIgnoreCase) &&
           !body.Contains("C:/", StringComparison.OrdinalIgnoreCase);

    private static bool IsLowerSha(string value)
        => value.Length == 64 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string CreateArgs(JsonObject envelope)
        => new JsonObject { ["envelope"] = envelope.DeepClone() }.ToJsonString();

    private static string UpdateArgs(string id, JsonObject envelope, string baseSha256)
        => new JsonObject { ["id"] = id, ["envelope"] = envelope.DeepClone(), ["baseSha256"] = baseSha256 }.ToJsonString();

    private static string ReviewArgs(string id, string baseSha256)
        => new JsonObject { ["id"] = id, ["baseSha256"] = baseSha256 }.ToJsonString();

    private static string IdArgs(string id)
        => new JsonObject { ["id"] = id }.ToJsonString();

    private static JsonObject ValidDraft(
        string id = "fan",
        string title = "风扇控制",
        string template = "v4.slider_row",
        Action<JsonObject>? mutate = null)
    {
        var draft = new JsonObject
        {
            ["draftSchemaVersion"] = 1,
            ["id"] = id,
            ["title"] = title,
            ["template"] = template,
            ["items"] = new JsonArray(new JsonObject
            {
                ["id"] = "duty",
                ["slot"] = "main",
                ["kind"] = "v4.slider",
                ["props"] = new JsonObject
                {
                    ["visible"] = true,
                    ["enabled"] = true,
                    ["busy"] = false,
                    ["min"] = 0,
                    ["max"] = 100,
                    ["step"] = 5,
                    ["value"] = 40,
                    ["unit"] = "%",
                    ["showValue"] = true,
                    ["automationName"] = "Fan duty"
                }
            })
        };
        mutate?.Invoke(draft);
        return draft;
    }

    // ---------- schema audit ----------

    private static string? SafeAuditSchemas(JsonArray tools)
    {
        try { return AuditSchemas(tools); }
        catch (Exception ex) { return "schema audit threw: " + ex.Message; }
    }

    private static string? AuditSchemas(JsonArray tools)
    {
        var expected = new Dictionary<string, (string[] Required, string[] Properties)>
        {
            [DraftToolNames[0]] = (Array.Empty<string>(), Array.Empty<string>()),
            [DraftToolNames[1]] = (new[] { "id" }, new[] { "id" }),
            [DraftToolNames[2]] = (new[] { "envelope" }, new[] { "envelope" }),
            [DraftToolNames[3]] = (new[] { "id", "baseSha256", "envelope" }, new[] { "id", "baseSha256", "envelope" }),
            [DraftToolNames[4]] = (new[] { "id" }, new[] { "id", "baseSha256" }),
            [DraftToolNames[5]] = (new[] { "id", "baseSha256" }, new[] { "id", "baseSha256" })
        };

        if (tools.Count != 9) return "expected 9 tools, got " + tools.Count;
        var byName = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            string name = tool!["name"]!.GetValue<string>();
            if (!byName.TryAdd(name, tool["inputSchema"]!.AsObject())) return "duplicate tool " + name;
        }
        foreach (string read in ReadToolNames)
        {
            if (!byName.TryGetValue(read, out var schema)) return "missing read tool " + read;
            if (!EmptyClosedSchema(schema)) return read + " is not an empty closed object schema";
        }
        foreach (string draft in DraftToolNames)
        {
            if (!byName.TryGetValue(draft, out var root)) return "missing draft tool " + draft;
            if (root["type"]?.GetValue<string>() != "object") return draft + ": root type must be object";
            if (root["additionalProperties"]?.GetValue<bool>() != false) return draft + ": root additionalProperties must be false";
            if (root["required"] is not JsonArray req) return draft + ": root missing required";
            if (root["properties"] is not JsonObject props) return draft + ": root missing properties";
            var spec = expected[draft];
            if (!SameSet(req, spec.Required)) return draft + ": root required mismatch";
            if (!props.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal).SetEquals(spec.Properties)) return draft + ": root properties mismatch";

            int objects = 0, strings = 0;
            string? problem = AuditSchemaNode(root, draft, null, ref objects, ref strings);
            if (problem != null) return problem;
        }

        foreach (string name in new[] { DraftToolNames[3], DraftToolNames[4], DraftToolNames[5] })
        {
            var sha = byName[name]["properties"]!["baseSha256"]!.AsObject();
            if (sha["type"]?.GetValue<string>() != "string" ||
                sha["pattern"]?.GetValue<string>() != "^[0-9a-f]{64}$" ||
                sha["maxLength"]?.GetValue<int>() != 64 || sha["minLength"]?.GetValue<int>() != 64)
                return name + ": baseSha256 schema must be a 64-char lowercase hex pattern with maxLength 64";
        }

        foreach (string name in new[] { DraftToolNames[2], DraftToolNames[3] })
        {
            var env = byName[name]["properties"]!["envelope"]!.AsObject();
            int objects = 0, strings = 0;
            string? problem = AuditSchemaNode(env, name + ".envelope", null, ref objects, ref strings);
            if (problem != null) return problem;
            if (!SameSet((JsonArray)env["required"]!, new[] { "draftSchemaVersion", "id", "title", "template", "items" }))
                return name + ": envelope required mismatch";
            var ep = (JsonObject)env["properties"]!;
            if (!ep.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal)
                    .SetEquals(new[] { "draftSchemaVersion", "id", "title", "template", "items" }))
                return name + ": envelope properties mismatch";
            if (ep["id"]!["pattern"]?.GetValue<string>() != "^[a-z][a-z0-9_.-]{0,47}$" || ep["id"]!["maxLength"]?.GetValue<int>() != 48)
                return name + ": envelope id must have pattern + maxLength 48";
            if (ep["draftSchemaVersion"]!["enum"] is not JsonArray versionEnum || versionEnum.Count != 1 ||
                versionEnum[0]!.GetValue<int>() != 1)
                return name + ": draftSchemaVersion must be enum [1]";
            var items = ep["items"]!.AsObject();
            if (items["type"]?.GetValue<string>() != "array" || items["minItems"]?.GetValue<int>() != 1 || items["maxItems"]?.GetValue<int>() != 5)
                return name + ": items must be an array of 1..5";
            var item = items["items"]!.AsObject();
            if (!SameSet((JsonArray)item["required"]!, new[] { "id", "slot", "kind", "props" }))
                return name + ": item required mismatch";
            var ip = (JsonObject)item["properties"]!;
            if (!ip.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal).SetEquals(new[] { "id", "slot", "kind", "props" }))
                return name + ": item properties mismatch";
            if (ip["id"]!["pattern"]?.GetValue<string>() != "^[a-z][a-z0-9_.-]{0,47}$" || ip["id"]!["maxLength"]?.GetValue<int>() != 48)
                return name + ": item id must have pattern + maxLength 48";
            if (ip["slot"]!["pattern"]?.GetValue<string>() != "^[a-z][a-z0-9_]{0,15}$" || ip["slot"]!["maxLength"]?.GetValue<int>() != 16)
                return name + ": slot must have pattern + maxLength 16";
            if (ip["kind"]!["enum"] is not JsonArray kindEnum || kindEnum.Count != 8)
                return name + ": kind enum must list the 8 v4 primitives";
            if (ip["props"]!["anyOf"] is not JsonArray branches || branches.Count != 8)
                return name + ": props union must have 8 closed branches";
            string? conditionalProblem = AuditKindPropsConditionals(item, name);
            if (conditionalProblem != null) return conditionalProblem;
        }
        return null;
    }

    private static string? AuditKindPropsConditionals(JsonObject item, string toolName)
    {
        if (item["allOf"] is not JsonArray conditionals || conditionals.Count != DraftKinds.Length)
            return toolName + ": item schema must carry " + DraftKinds.Length + " kind->props if/then conditionals under allOf";
        var seenKinds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in conditionals)
        {
            if (node is not JsonObject conditional) return toolName + ": allOf conditional must be an object";
            if (conditional["if"] is not JsonObject ifSchema || conditional["then"] is not JsonObject thenSchema)
                return toolName + ": allOf conditional must contain if and then objects";
            var kindCondition = (ifSchema["properties"] as JsonObject)?["kind"] as JsonObject;
            if (kindCondition?["enum"] is not JsonArray kindEnum || kindEnum.Count != 1 ||
                kindEnum[0] is not JsonValue kindValue || kindValue.GetValueKind() != JsonValueKind.String)
                return toolName + ": conditional if must pin exactly one kind enum value";
            string kind = kindValue.GetValue<string>();
            if (Array.IndexOf(DraftKinds, kind) < 0) return toolName + ": conditional names unknown kind " + kind;
            if (!seenKinds.Add(kind)) return toolName + ": duplicate conditional for kind " + kind;
            if (ifSchema["required"] is not JsonArray ifRequired || !SameSet(ifRequired, new[] { "kind" }))
                return toolName + ": conditional if must require kind";
            if (thenSchema["properties"] is not JsonObject thenProperties || thenProperties.Count != 1 ||
                thenProperties["props"] is not JsonObject propsSchema)
                return toolName + ": conditional then must refine only props";

            int objects = 0, strings = 0;
            string? schemaProblem = AuditSchemaNode(propsSchema, toolName + ".props[" + kind + "]", null, ref objects, ref strings);
            if (schemaProblem != null) return schemaProblem;
            string? shapeProblem = AuditKindPropsShape(kind, propsSchema);
            if (shapeProblem != null) return toolName + ": " + shapeProblem;
        }
        if (seenKinds.Count != DraftKinds.Length || !seenKinds.SetEquals(DraftKinds))
            return toolName + ": conditionals must cover every one of the " + DraftKinds.Length + " kinds exactly once";
        return null;
    }

    private static string? AuditKindPropsShape(string kind, JsonObject propsSchema)
    {
        if (kind == "v4.slider_trailing_button")
        {
            // mode=click and mode=toggle each have their own closed props shape;
            // checked is forbidden for click and required for toggle.
            if (propsSchema["anyOf"] is not JsonArray branches || branches.Count != 2)
                return "v4.slider_trailing_button props must be an anyOf of mode click/toggle branches";
            if (propsSchema.ContainsKey("type") || propsSchema.ContainsKey("properties") || propsSchema.ContainsKey("required"))
                return "v4.slider_trailing_button props wrapper must only hold the mode alternatives";
            if (propsSchema["additionalProperties"] is JsonValue wrapperAp && wrapperAp.GetValueKind() == JsonValueKind.False)
                return "v4.slider_trailing_button props wrapper cannot be a closed object without properties";
            var modes = new List<string>();
            foreach (var node in branches)
            {
                if (node is not JsonObject branch) return "trailing mode branch must be an object";
                var modeEnum = (branch["properties"] as JsonObject)?["mode"] as JsonObject;
                if (modeEnum?["enum"] is not JsonArray modeValues || modeValues.Count != 1 ||
                    modeValues[0] is not JsonValue modeValue || modeValue.GetValueKind() != JsonValueKind.String)
                    return "trailing mode branch must pin exactly one mode enum value";
                string mode = modeValue.GetValue<string>();
                if (mode is not ("click" or "toggle")) return "trailing mode branch has unexpected mode " + mode;
                modes.Add(mode);
                string[] expectedProps = mode == "click"
                    ? new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "mode", "glyph" }
                    : new[] { "visible", "enabled", "automationName", "status", "statusText", "errorCode", "mode", "glyph", "checked" };
                string[] expectedRequired = mode == "click"
                    ? new[] { "mode", "glyph" }
                    : new[] { "mode", "glyph", "checked" };
                string? branchProblem = AuditClosedPropsObject(branch, expectedProps, expectedRequired, Array.Empty<string>());
                if (branchProblem != null) return "trailing(" + mode + "): " + branchProblem;
            }
            modes.Sort(StringComparer.Ordinal);
            if (!modes.SequenceEqual(new[] { "click", "toggle" }))
                return "trailing mode branches must be exactly click and toggle";
            return null;
        }
        if (!KindPropsSpec.TryGetValue(kind, out var spec)) return "missing expected props spec for " + kind;
        string? problem = AuditClosedPropsObject(propsSchema, spec.Props, spec.Required, spec.AnyOfRequired);
        return problem == null ? null : kind + ": " + problem;
    }

    private static string? AuditClosedPropsObject(
        JsonObject schema, string[] expectedProps, string[] expectedRequired, string[] anyOfRequired)
    {
        if (schema["type"]?.GetValue<string>() != "object") return "props schema type must be object";
        if (schema["additionalProperties"] is not JsonValue ap || ap.GetValueKind() != JsonValueKind.False)
            return "props additionalProperties must be false";
        if (schema["required"] is not JsonArray required) return "props missing required";
        if (!SameSet(required, expectedRequired))
            return "props required mismatch: got [" + string.Join(",", required.Select(r => r?.ToJsonString() ?? "null")) +
                   "] expected [" + string.Join(",", expectedRequired) + "]";
        if (schema["properties"] is not JsonObject props) return "props missing properties";
        var actualKeys = props.Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        if (!actualKeys.SetEquals(expectedProps))
            return "props property set mismatch: got [" + string.Join(",", actualKeys.OrderBy(k => k, StringComparer.Ordinal)) +
                   "] expected [" + string.Join(",", expectedProps.OrderBy(k => k, StringComparer.Ordinal)) + "]";
        if (anyOfRequired.Length > 0)
        {
            if (schema["anyOf"] is not JsonArray anyOf || anyOf.Count != anyOfRequired.Length)
                return "props anyOf must be [" + string.Join("|", anyOfRequired) + "]";
            var alternatives = new List<string>();
            foreach (var node in anyOf)
            {
                if (node is not JsonObject alt || alt["required"] is not JsonArray altRequired ||
                    altRequired.Count != 1 || altRequired[0] is not JsonValue reqValue ||
                    reqValue.GetValueKind() != JsonValueKind.String)
                    return "props anyOf alternative must require exactly one property";
                alternatives.Add(reqValue.GetValue<string>());
            }
            if (alternatives.Count != anyOfRequired.Length || !alternatives.ToHashSet(StringComparer.Ordinal).SetEquals(anyOfRequired))
                return "props anyOf alternatives mismatch";
        }
        else if (schema["anyOf"] != null)
        {
            return "props must not declare anyOf for " + "this kind";
        }
        return null;
    }

    private static bool SameSet(JsonArray array, IEnumerable<string> expected)
    {
        var values = new List<string>();
        foreach (var item in array)
        {
            if (item is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
            values.Add(v.GetValue<string>());
        }
        var expectedList = expected.ToList();
        return values.Count == expectedList.Count &&
               values.ToHashSet(StringComparer.Ordinal).SetEquals(expectedList) &&
               values.Distinct(StringComparer.Ordinal).Count() == values.Count;
    }

    private static string? AuditSchemaNode(JsonNode? node, string path, string? propName, ref int objects, ref int strings)
    {
        if (node is not JsonObject o) return path + ": schema must be a JSON object";
        string? type = o["type"] is JsonValue tv && tv.GetValueKind() == JsonValueKind.String ? tv.GetValue<string>() : null;

        if (type == "object" || o.ContainsKey("properties"))
        {
            if (type != "object") return path + ": object schema must declare type:object";
            objects++;
            if (o["additionalProperties"] is not JsonValue ap || ap.GetValueKind() != JsonValueKind.False)
                return path + ": additionalProperties must be false";
            if (o["required"] is not JsonArray required) return path + ": object schema missing required";
            if (o["properties"] is not JsonObject properties) return path + ": object schema missing properties";
            foreach (var item in required)
            {
                if (item is not JsonValue rv || rv.GetValueKind() != JsonValueKind.String) return path + ": required must contain strings";
                string requiredName = rv.GetValue<string>();
                if (!properties.ContainsKey(requiredName)) return path + ": required names unknown property " + requiredName;
            }
            foreach (var kv in properties)
            {
                string? childProblem = AuditSchemaNode(kv.Value, path + ".properties." + kv.Key, kv.Key, ref objects, ref strings);
                if (childProblem != null) return childProblem;
            }
        }
        else if (type == "string")
        {
            strings++;
            if (o["maxLength"] is not JsonValue ml || ml.GetValueKind() != JsonValueKind.Number)
                return path + ": string schema missing maxLength";
            if (ml.GetValue<int>() <= 0) return path + ": maxLength must be positive";
            if (o["enum"] is JsonArray enumValues)
            {
                if (enumValues.Count == 0) return path + ": empty enum";
                foreach (var item in enumValues)
                    if (item is not JsonValue ev || ev.GetValueKind() != JsonValueKind.String)
                        return path + ": enum must contain only strings";
            }
            if (propName == "id" &&
                (o["pattern"]?.GetValue<string>() != "^[a-z][a-z0-9_.-]{0,47}$" || o["maxLength"]!.GetValue<int>() != 48))
                return path + ": id must have pattern ^[a-z][a-z0-9_.-]{0,47}$ and maxLength 48";
            if (propName == "slot" &&
                (o["pattern"]?.GetValue<string>() != "^[a-z][a-z0-9_]{0,15}$" || o["maxLength"]!.GetValue<int>() != 16))
                return path + ": slot must have pattern ^[a-z][a-z0-9_]{0,15}$ and maxLength 16";
        }
        else if (type is "integer" or "number" or "boolean" or "array")
        {
            // leaf type; array items are audited below
        }
        else if (type != null)
        {
            return path + ": unexpected schema type " + type;
        }

        foreach (string combinator in new[] { "anyOf", "oneOf", "allOf" })
        {
            if (o[combinator] is not JsonArray branches) continue;
            if (branches.Count == 0) return path + ": empty " + combinator;
            for (int i = 0; i < branches.Count; i++)
            {
                string? branchProblem = AuditSchemaNode(branches[i], path + "." + combinator + "[" + i + "]", propName, ref objects, ref strings);
                if (branchProblem != null) return branchProblem;
            }
        }
        if (o["items"] is JsonObject itemSchema)
        {
            string? itemProblem = AuditSchemaNode(itemSchema, path + ".items", null, ref objects, ref strings);
            if (itemProblem != null) return itemProblem;
        }
        return null;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "app-v3", "Mcp", "McpRuntimeService.cs"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new Exception("repository root not found from " + AppContext.BaseDirectory);
    }
}

internal sealed class Tally
{
    public Tally(string name) => Name = name;
    public string Name { get; }
    public int Checks { get; private set; }
    public List<string> Fails { get; } = new();
    public int Passed => Checks - Fails.Count;
    public void Check(bool ok, string what)
    {
        Checks++;
        if (!ok) Fails.Add(what);
    }
}

internal sealed record RpcReply(int Status, string Body, string? NewSessionId = null);

internal sealed record ToolOutcome(bool IsError, JsonObject Structured, string Text, string Raw);

internal sealed class FakeBackend : IMcpToolBackend
{
    public string AppVersion => "test-v4";
    public Task<McpToolOutcome> InvokeAsync(string tool, JsonElement args, CancellationToken ct)
        => Task.FromResult(new McpToolOutcome(new JsonObject { ["tool"] = tool, ["ok"] = true }, false, tool + "_ok"));
}

internal sealed class McpHttpClient : IDisposable
{
    private const string Accept = "application/json, text/event-stream";
    private readonly HttpClient _http;
    private readonly string _token;

    public McpHttpClient(int port, string token)
    {
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(10) };
        _token = token;
    }

    public async Task<RpcReply> PostAsync(string json, string? sid = null, string? proto = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Headers.TryAddWithoutValidation("Accept", Accept);
        if (sid != null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sid);
        if (proto != null) req.Headers.TryAddWithoutValidation("MCP-Protocol-Version", proto);
        using var resp = await _http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        string? newSid = resp.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.FirstOrDefault() : null;
        return new RpcReply((int)resp.StatusCode, body, newSid);
    }

    public async Task<string> InitializeAsync()
    {
        var reply = await PostAsync("""{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
        if (reply.Status != 200 || string.IsNullOrEmpty(reply.NewSessionId))
            throw new Exception("initialize failed: HTTP " + reply.Status + " " + reply.Body);
        var notification = await PostAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""", reply.NewSessionId, "2025-06-18");
        if (notification.Status != 202)
            throw new Exception("initialized notification failed: HTTP " + notification.Status + " " + notification.Body);
        return reply.NewSessionId;
    }

    public Task<RpcReply> ListToolsAsync(string sid)
        => PostAsync("""{"jsonrpc":"2.0","id":7,"method":"tools/list"}""", sid, "2025-06-18");

    public Task<RpcReply> CallAsync(string sid, string tool, string argsJson)
        => PostAsync("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argsJson + "}}", sid, "2025-06-18");

    public void Dispose() => _http.Dispose();
}
