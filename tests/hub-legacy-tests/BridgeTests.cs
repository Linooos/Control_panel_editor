using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using WinControlBar.Hub.Core.Bridge;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal sealed class LineClient : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly List<byte> _buffer = new();
    private readonly byte[] _recv = new byte[65536];

    public LineClient(int port)
    {
        _client = new TcpClient { NoDelay = true };
        _client.Connect(IPAddress.Loopback, port);
        _stream = _client.GetStream();
    }

    public void Send(LJson obj) => SendRaw(Encoding.UTF8.GetBytes(obj.ToJsonString() + "\n"));

    public void SendRaw(byte[] data)
    {
        _stream.Write(data, 0, data.Length);
        _stream.Flush();
    }

    public byte[]? ReadLine(int timeoutMs, out bool closed)
    {
        closed = false;
        Stopwatch sw = Stopwatch.StartNew();
        while (true)
        {
            int nl = _buffer.IndexOf((byte)'\n');
            if (nl >= 0)
            {
                byte[] line = _buffer.GetRange(0, nl).ToArray();
                _buffer.RemoveRange(0, nl + 1);
                return line;
            }
            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
                return null;
            try
            {
                _stream.ReadTimeout = remaining;
                int n = _stream.Read(_recv, 0, _recv.Length);
                if (n <= 0)
                {
                    closed = true;
                    return null;
                }
                for (int i = 0; i < n; i++)
                    _buffer.Add(_recv[i]);
            }
            catch (IOException ex) when (ex.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
            {
                return null;
            }
            catch
            {
                closed = true;
                return null;
            }
        }
    }

    public LObject? ReadJson(int timeoutMs, out bool closed)
    {
        byte[]? line = ReadLine(timeoutMs, out closed);
        if (line is null)
            return null;
        return (LObject)LegacyJson.Parse(line);
    }

    public LObject ReadJsonOrThrow(int timeoutMs, string context)
    {
        LObject? obj = ReadJson(timeoutMs, out bool closed);
        if (obj is null)
            throw new InvalidOperationException($"expected JSON line ({context}); timedOut={!closed}, closed={closed}");
        return obj;
    }

    public bool WaitClosed(int timeoutMs)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
            if (remaining <= 0)
                break;
            _ = ReadLine(remaining, out bool closed);
            if (closed)
                return true;
        }
        return false;
    }

    public void Dispose()
    {
        try
        {
            _client.Close();
        }
        catch
        {
            // ignore
        }
    }
}

internal sealed class BridgeEnv : IDisposable
{
    private readonly List<LegacyBridgeLogEntry> _logs = new();

    public BridgeEnv(
        bool catalogAvailable = true,
        int port = 0,
        TimeSpan? helloTimeout = null,
        int maxUnauth = 8,
        double ttl = 30.0,
        bool enabled = true,
        int maxFrameBytes = 262144)
    {
        Env = catalogAvailable
            ? new Env(enabled: enabled, ttl: ttl)
            : new Env(enabled: enabled, ttl: ttl, catalogRaw: Encoding.ASCII.GetBytes("{\"schemaVersion\":2,"));
        Bridge = new LegacyBridgeServer(
            new LegacyBridgeOptions
            {
                HubInstanceId = Env.HubId,
                BridgeToken = Token,
                CatalogAvailable = Env.Runtime.CatalogAvailable,
                SchemaVersion = Env.Runtime.SchemaVersion,
                CatalogVersion = Env.Runtime.CatalogVersion,
                CatalogHash = Env.Runtime.CatalogHash,
                Port = port,
                SnapshotProvider = Env.Runtime.GetSnapshotFrame,
                EventSink = Env.Runtime.OnHookEvent,
                HelloTimeout = helloTimeout,
                MaxUnauthenticatedConnections = maxUnauth,
                MaxFrameBytes = maxFrameBytes,
                Log = entry =>
                {
                    lock (_logs)
                        _logs.Add(entry);
                },
            });
        Env.Runtime.SnapshotSink = (frame, seq) => Bridge.SubmitLegacySnapshotAsync(frame, seq).GetAwaiter().GetResult();
        Env.Runtime.HookConnectedProvider = () => Bridge.HookConnected;
        Bridge.StartAsync().GetAwaiter().GetResult();
    }

    public Env Env { get; }
    public LegacyBridgeServer Bridge { get; }
    public string Token { get; } = new('b', 64);

    public IReadOnlyList<LegacyBridgeLogEntry> Logs
    {
        get
        {
            lock (_logs)
                return _logs.ToArray();
        }
    }

    public LObject Hello() =>
        new LObject()
            .Add("proto", 2)
            .Add("op", "hello")
            .Add("hubInstanceId", Env.HubId)
            .Add("token", Token)
            .Add("schemaVersion", 2)
            .Add("catalogVersion", Env.Runtime.CatalogVersion ?? "2026.12.26.2")
            .Add("catalogHash", Env.Runtime.CatalogHash ?? new string('a', 64))
            .Add("contract", 2);

    public void Dispose()
    {
        try
        {
            Bridge.StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // ignore
        }
        Env.Dispose();
    }
}

internal static class BridgeTests
{
    private static bool WaitFor(Func<bool> predicate, int timeoutMs = 2000)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (predicate())
                return true;
            Thread.Sleep(15);
        }
        return predicate();
    }

    private static LObject HelloWith(BridgeEnv b, Action<LObject> mutate)
    {
        LObject hello = b.Hello();
        mutate(hello);
        return hello;
    }

    public static void Run()
    {
        HappyPathEventsAndUpdates();
        ColdStartSnapshotDelivery();
        ReconnectReplaysCurrentSnapshot();
        HelloValidationAndReplacement();
        TimeoutLimitsLatestWinsAndStop();
    }

    private static void ColdStartSnapshotDelivery()
    {
        Check.Section("bridge: cold hello -> publish -> retire frames are all delivered in order");
        using var b = new BridgeEnv(ttl: 30.0);
        using var c = new LineClient(b.Bridge.Port);
        c.Send(b.Hello());
        LObject empty = c.ReadJsonOrThrow(2000, "cold hello empty snapshot");
        Check.Eq(J.L(empty["seq"]!), 0L, "cold hello snapshot seq 0");
        Check.Eq(J.AsArr(empty["rows"], "rows").Count, 0, "cold hello rows empty");
        Check.Eq(J.AsArr(empty["tiles"], "tiles").Count, 0, "cold hello tiles empty");

        // Provider publishes only after the hook has already authenticated. This
        // mirrors the legacy-provider cold start; the bridge must push the new
        // snapshot immediately rather than waiting for another hello/reconnect.
        Resp pub = b.Env.Publish("local.cold", Fx.DemoManifest("Cold Fan", 20), "procA", null);
        Check.RespOk(pub, 201, "cold publish accepted");
        LObject active = c.ReadJsonOrThrow(2000, "cold publish pushed snapshot");
        Check.Eq(J.L(active["seq"]!), 1L, "cold publish pushed seq 1");
        Check.Eq(J.AsArr(active["rows"], "rows").Count, 4, "cold publish pushed rows 4");
        Check.Eq(J.AsArr(active["tiles"], "tiles").Count, 3, "cold publish pushed tiles 3");
        Check.Eq(J.S(J.AsObj(J.AsArr(active["rows"], "rows")[0], "row")["provider"]!), "local.cold",
            "cold publish pushed provider");

        Resp retired = b.Env.Retire("local.cold", "procA", 1);
        Check.RespOk(retired, 200, "cold retire accepted");
        LObject afterRetire = c.ReadJsonOrThrow(2000, "cold retire pushed snapshot");
        Check.Eq(J.L(afterRetire["seq"]!), 2L, "cold retire pushed seq 2");
        Check.Eq(J.AsArr(afterRetire["rows"], "rows").Count, 0, "cold retire pushed rows empty");
        Check.Eq(J.AsArr(afterRetire["tiles"], "tiles").Count, 0, "cold retire pushed tiles empty");
    }

    private static void ReconnectReplaysCurrentSnapshot()
    {
        Check.Section("bridge: reconnect after hookConnected false replays the latest legacy snapshot");
        using var b = new BridgeEnv(ttl: 30.0);
        Check.RespOk(b.Env.Publish("local.live", Fx.DemoManifest("Live Fan", 10), "procA", null), 201,
            "reconnect publish while hook disconnected");
        Check.False(b.Bridge.HookConnected, "reconnect starts hookConnected false");

        using (var first = new LineClient(b.Bridge.Port))
        {
            first.Send(b.Hello());
            LObject initial = first.ReadJsonOrThrow(2000, "reconnect first connection snapshot");
            Check.Eq(J.L(initial["seq"]!), 1L, "reconnect first connection seq 1");
            Check.Eq(J.AsArr(initial["rows"], "rows").Count, 4, "reconnect first connection rows 4");
        }
        Check.True(WaitFor(() => !b.Bridge.HookConnected), "reconnect first connection clears hookConnected");

        // false -> true transition must re-submit the current non-empty snapshot
        // even though no legacy mutation happened while disconnected.
        using var second = new LineClient(b.Bridge.Port);
        second.Send(b.Hello());
        LObject replay = second.ReadJsonOrThrow(2000, "reconnect replay snapshot");
        Check.Eq(J.L(replay["seq"]!), 1L, "reconnect replay keeps current seq 1");
        Check.Eq(J.AsArr(replay["rows"], "rows").Count, 4, "reconnect replay rows 4");
        Check.Eq(J.AsArr(replay["tiles"], "tiles").Count, 3, "reconnect replay tiles 3");

        Check.RespOk(b.Env.Retire("local.live", "procA", 1), 200, "reconnect retire accepted");
        LObject cleared = second.ReadJsonOrThrow(2000, "reconnect retire snapshot");
        Check.Eq(J.L(cleared["seq"]!), 2L, "reconnect retire seq 2");
        Check.Eq(J.AsArr(cleared["rows"], "rows").Count, 0, "reconnect retire rows empty");
    }

    private static void HappyPathEventsAndUpdates()
    {
        Check.Section("bridge: happy path snapshot/events/updates");
        using var b = new BridgeEnv();
        Check.True(b.Bridge.Port > 0, "bridge port assigned");
        Check.True(b.Bridge.IsRunning, "bridge running");
        Check.False(b.Bridge.HookConnected, "bridge hookConnected false before hello");
        Resp pub = b.Env.Publish("local.br", Fx.DemoManifest("Bridge Demo", 4), "hookA", null);
        Check.RespOk(pub, 201, "bridge demo publish");
        Check.Eq(b.Env.Runtime.SnapshotSeq, 1L, "bridge publish seq 1");

        using var c1 = new LineClient(b.Bridge.Port);
        c1.Send(b.Hello());
        LObject first = c1.ReadJsonOrThrow(2000, "first snapshot");
        Check.Keys(first, ["proto", "schemaVersion", "catalogVersion", "catalogHash", "hubInstanceId", "seq", "connected", "rows", "tiles"], "bridge first snapshot keys");
        Check.Eq(J.L(first["proto"]!), 2L, "bridge snapshot proto");
        Check.Eq(J.L(first["schemaVersion"]!), 2L, "bridge snapshot schema");
        Check.Eq(J.S(first["catalogVersion"]!), "2026.12.26.2", "bridge snapshot catalogVersion");
        Check.Eq(J.S(first["catalogHash"]!), b.Env.CatalogHash, "bridge snapshot catalogHash");
        Check.Eq(J.S(first["hubInstanceId"]!), b.Env.HubId, "bridge snapshot hubInstanceId");
        Check.Eq(J.L(first["seq"]!), 1L, "bridge first snapshot seq 1");
        Check.Eq(J.B(first["connected"]!), true, "bridge snapshot connected");
        Check.Eq(J.AsArr(first["rows"], "rows").Count, 4, "bridge snapshot rows 4");
        Check.Eq(J.AsArr(first["tiles"], "tiles").Count, 3, "bridge snapshot tiles 3");
        LObject row0 = J.AsObj(J.AsArr(first["rows"], "rows")[0], "row");
        Check.Eq(J.S(row0["provider"]!), "local.br", "bridge row provider");
        Check.Eq(J.S(row0["title"]!), "Bridge Demo", "bridge row title");
        Check.Eq(J.L(row0["order"]!), 4L, "bridge row order");
        Check.Eq(J.S(row0["id"]!), "fan", "bridge first row id");
        Check.Eq(J.S(row0["template"]!), "inline-slider", "bridge first row template");
        Check.JsonEq(J.AsObj(J.AsObj(J.AsArr(row0["items"], "items")[1], "item")["state"], "state"), new LObject().Add("value", 40).Add("enabled", true), "bridge initial fan state");
        string[] tileIds = J.AsArr(first["tiles"], "tiles").Items.Select(x => J.S(J.AsObj(x, "t")["id"]!)).ToArray();
        Check.Eq(string.Join(",", tileIds), "mode,power,sync", "bridge tiles sorted");
        LObject power = Fx.SnapTile(first, "power");
        Check.Eq(J.B(power["active"]!), false, "bridge power active false");
        Check.Eq(J.S(power["providerTitle"]!), "Bridge Demo", "bridge power providerTitle");
        Check.False(Fx.SnapTile(first, "sync").ContainsKey("active"), "bridge action tile no active");

        Check.True(WaitFor(() => b.Bridge.HookConnected), "hookConnected true after hello");
        Check.Eq(J.B(b.Env.Debug().Body["hookConnected"]!), true, "debug hookConnected true");
        Check.Eq(J.B(b.Env.App().Body["hookConnected"]!), true, "app hookConnected true");

        // Malformed line ignored; a click carrying value is rejected; valid frames queue in arrival order.
        c1.SendRaw(Encoding.ASCII.GetBytes("this is not json\n"));
        LObject valid1 = Fx.Event(b.Env.HubId, "local.br", row: "fan", slot: "main", type: "commit", value: 70);
        LObject valid2 = Fx.Event(b.Env.HubId, "local.br", row: "ctl", slot: "boost", type: "click");
        LObject valid3 = Fx.Event(b.Env.HubId, "local.br", row: "ctl", slot: "boost", type: "click");
        LObject valid4 = Fx.Event(b.Env.HubId, "local.br", tile: "mode", slot: "more", type: "more");
        LObject valid5 = Fx.Event(b.Env.HubId, "local.br", tile: "sync", slot: "click", type: "click");
        LObject bad = Fx.MoveEvent(Fx.Event(b.Env.HubId, "local.br", tile: "power", slot: "click", type: "click"), "value", LBool.True);
        c1.SendRaw(Encoding.UTF8.GetBytes(valid1.ToJsonString() + "\n" + valid2.ToJsonString() + "\n" + bad.ToJsonString() + "\n" + valid3.ToJsonString() + "\n" + valid4.ToJsonString() + "\n" + valid5.ToJsonString() + "\n"));
        Check.True(WaitFor(() => J.L(b.Env.DebugProvider("local.br")["pendingEvents"]!) >= 5), "bridge events queued 5");
        Resp ev = b.Env.Events("local.br", "wait=0", "hookA", 1);
        Check.RespOk(ev, 200, "bridge events poll");
        LArray events = J.AsArr(ev.Body["events"], "events");
        Check.Eq(events.Count, 5, "bridge events polled 5");
        (string id, string slot, string type, long? value)[] expected =
        {
            ("fan", "main", "commit", 70), ("ctl", "boost", "click", null), ("ctl", "boost", "click", null),
            ("mode", "more", "more", null), ("sync", "click", "click", null),
        };
        for (int i = 0; i < expected.Length; i++)
        {
            LObject e = J.AsObj(events[i], "e");
            string target = e.TryGetValue("row", out LJson? rn) ? J.S(rn) : J.S(e["tile"]!);
            Check.Eq(target, expected[i].id, "bridge event target " + i);
            Check.Eq(J.S(e["slot"]!), expected[i].slot, "bridge event slot " + i);
            Check.Eq(J.S(e["type"]!), expected[i].type, "bridge event type " + i);
            if (expected[i].value.HasValue)
                Check.Eq(J.L(e["value"]!), expected[i].value!.Value, "bridge event value " + i);
            else
                Check.False(e.ContainsKey("value"), "bridge event no value " + i);
        }
        Check.Eq(J.L(b.Env.DebugProvider("local.br")["rejectedEvents"]!), 1L, "bridge bad event rejected count");
        Check.Eq(J.AsArr(b.Env.Events("local.br", "wait=0", "hookA", 1).Body["events"], "events").Count, 0, "bridge second poll empty");

        // Hub -> Hook push after authoritative state patch.
        Resp state = b.Env.State("local.br", b.Env.StateBody(1, 1, J.O(("fan", J.O(("main", J.O(("value", 65)))))), J.O(("power", J.O(("active", true))))), "hookA", 1);
        Check.RespOk(state, 200, "bridge state patch");
        Check.Eq(J.L(state.Body["snapshotSeq"]!), 2L, "bridge state patch seq 2");
        LObject upd = ReadSnapshotSeq(c1, 2, 2000);
        Check.Eq(J.S(upd["catalogHash"]!), b.Env.CatalogHash, "bridge push catalogHash");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(upd, "fan", "main")["state"], "s")["value"]!), 65L, "bridge push fan state 65");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(upd, "fan", "main")["props"], "p")["value"]!), 40L, "bridge push fan prop stays 40");
        Check.Eq(J.B(Fx.SnapTile(upd, "power")["active"]!), true, "bridge push power active true");
        Check.Eq(J.S(Fx.SnapTile(upd, "power")["providerTitle"]!), "Bridge Demo", "bridge push providerTitle");

        // Same connection still reports events after receiving snapshots.
        c1.Send(Fx.Event(b.Env.HubId, "local.br", row: "pump", slot: "main", type: "commit", value: 8));
        Check.True(WaitFor(() => J.L(b.Env.DebugProvider("local.br")["pendingEvents"]!) >= 1), "bridge post-push event pending");
        Resp ev2 = b.Env.Events("local.br", "wait=1.0", "hookA", 1);
        Check.RespOk(ev2, 200, "bridge post-push poll");
        LArray ev2Events = J.AsArr(ev2.Body["events"], "events");
        Check.Eq(ev2Events.Count, 1, "bridge post-push one event");
        Check.Eq(J.L(J.AsObj(ev2Events[0], "e")["seq"]!), 6L, "bridge post-push seq 6");
        Check.Eq(J.S(J.AsObj(ev2Events[0], "e")["row"]!), "pump", "bridge post-push row pump");
        Check.Eq(J.L(J.AsObj(ev2Events[0], "e")["value"]!), 8L, "bridge post-push value 8");
        c1.Dispose();
        Check.True(WaitFor(() => !b.Bridge.HookConnected), "hookConnected false after disconnect");
        Check.Eq(J.B(b.Env.Debug().Body["hookConnected"]!), false, "debug hookConnected false after disconnect");
        Check.Eq(J.B(b.Env.App().Body["hookConnected"]!), false, "app hookConnected false after disconnect");
    }

    private static LObject ReadSnapshotSeq(LineClient client, long seq, int timeoutMs)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            int remaining = Math.Max(1, timeoutMs - (int)sw.ElapsedMilliseconds);
            LObject obj = client.ReadJsonOrThrow(remaining, "snapshot seq " + seq);
            if (obj["seq"] is LNumber n && n.IsIntValue(seq))
                return obj;
        }
        throw new InvalidOperationException("snapshot seq not received: " + seq);
    }

    private static void HelloValidationAndReplacement()
    {
        Check.Section("bridge: hello validation/replacement/catalog unavailable");
        using var b = new BridgeEnv();
        Check.RespOk(b.Env.Publish("local.br", Fx.DemoManifest("Bridge Demo", 4), "hookA", null), 201, "hello validation publish");
        using var c1 = new LineClient(b.Bridge.Port);
        c1.Send(b.Hello());
        LObject first = c1.ReadJsonOrThrow(2000, "hello c1 first snapshot");
        Check.Eq(J.L(first["seq"]!), 1L, "hello c1 seq 1");
        string hash = b.Env.CatalogHash;
        string flipped = (hash[0] == '0' ? "1" : "0") + hash[1..];

        (string Key, LJson? Value, bool Remove, string Name)[] mismatchCases =
        {
            ("catalogHash", new string('0', 64), false, "hash zeros"),
            ("catalogHash", flipped, false, "hash flipped"),
            ("catalogHash", hash.ToUpperInvariant(), false, "hash uppercase"),
            ("catalogVersion", "2026.12.26.3", false, "version other patch"),
            ("catalogVersion", "other", false, "version other"),
            ("schemaVersion", 1L, false, "schema 1"),
            ("schemaVersion", 3L, false, "schema 3"),
            ("schemaVersion", "2", false, "schema string"),
            ("schemaVersion", true, false, "schema bool"),
            ("schemaVersion", null, true, "schema missing"),
            ("catalogVersion", null, true, "version missing"),
            ("catalogHash", null, true, "hash missing"),
            ("catalogHash", LNull.Instance, false, "hash null"),
            ("catalogHash", 123L, false, "hash number"),
            ("catalogVersion", LNull.Instance, false, "version null"),
            ("catalogVersion", 5L, false, "version number"),
        };
        foreach ((string key, LJson? value, bool remove, string name) in mismatchCases)
        {
            using var c = new LineClient(b.Bridge.Port);
            c.Send(HelloWith(b, h => { if (remove) h.Remove(key); else h.Add(key, value ?? LNull.Instance); }));
            LObject reject = c.ReadJsonOrThrow(2000, "catalog mismatch " + name);
            Check.JsonStrEq(reject, "{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_mismatch\",\"hubCatalogHash\":\"" + hash + "\"}", "catalog mismatch reject " + name);
            Check.True(c.WaitClosed(2000), "catalog mismatch closed " + name);
            Check.True(b.Bridge.HookConnected, "active retained after mismatch " + name);
        }

        (string Key, LJson? Value, bool Remove, string Name)[] protoCases =
        {
            ("proto", 1L, false, "proto 1"), ("proto", 3L, false, "proto 3"), ("proto", "2", false, "proto string"),
            ("proto", true, false, "proto bool"), ("proto", null, true, "proto missing"),
            ("contract", 1L, false, "contract 1"), ("contract", 3L, false, "contract 3"),
            ("contract", "2", false, "contract string"), ("contract", null, true, "contract missing"),
            ("op", "hello2", false, "op hello2"), ("op", null, true, "op missing"),
        };
        foreach ((string key, LJson? value, bool remove, string name) in protoCases)
        {
            using var c = new LineClient(b.Bridge.Port);
            c.Send(HelloWith(b, h => { if (remove) h.Remove(key); else h.Add(key, value ?? LNull.Instance); }));
            LObject reject = c.ReadJsonOrThrow(2000, "unsupported proto " + name);
            Check.JsonStrEq(reject, "{\"proto\":2,\"op\":\"reject\",\"code\":\"unsupported_proto\"}", "unsupported proto reject " + name);
            Check.True(c.WaitClosed(2000), "unsupported proto closed " + name);
            Check.True(b.Bridge.HookConnected, "active retained after proto reject " + name);
        }

        (string Key, LJson? Value, bool Remove, string Name)[] silentCases =
        {
            ("token", new string('0', b.Token.Length), false, "wrong token"),
            ("token", "\u00e9\u00e9\u00e9\u00e9", false, "non-ascii token"),
            ("token", 123L, false, "token number"),
            ("token", null, true, "token missing"),
            ("hubInstanceId", new string('0', 32), false, "wrong instance"),
            ("hubInstanceId", 5L, false, "instance number"),
            ("hubInstanceId", null, true, "instance missing"),
        };
        foreach ((string key, LJson? value, bool remove, string name) in silentCases)
        {
            using var c = new LineClient(b.Bridge.Port);
            c.Send(HelloWith(b, h => { if (remove) h.Remove(key); else h.Add(key, value ?? LNull.Instance); }));
            Check.True(c.WaitClosed(2000), "silent close " + name);
            Check.False(c.ReadLine(50, out bool closed) is not null, "silent close no reject frame " + name);
            _ = closed;
            Check.True(b.Bridge.HookConnected, "active retained after silent close " + name);
        }
        byte[][] rawBad =
        {
            Encoding.ASCII.GetBytes("not json\n"),
            Encoding.ASCII.GetBytes("[1,2,3]\n"),
            Encoding.ASCII.GetBytes("\"str\"\n"),
            [0xFF, 0xFE, (byte)'\n'],
            Encoding.ASCII.GetBytes("{}\n"),
        };
        int rbi = 0;
        foreach (byte[] raw in rawBad)
        {
            using var c = new LineClient(b.Bridge.Port);
            c.SendRaw(raw);
            Check.True(c.WaitClosed(2000), "raw bad hello closed " + rbi);
            Check.True(b.Bridge.HookConnected, "active retained after raw bad " + rbi);
            rbi++;
        }

        // Old connection is never replaced/kicked by rejected hellos.
        Resp state = b.Env.State("local.br", b.Env.StateBody(1, 1, J.O(("fan", J.O(("main", J.O(("value", 72))))))), "hookA", 1);
        Check.RespOk(state, 200, "old connection still receives after rejects");
        Check.Eq(J.L(state.Body["snapshotSeq"]!), 2L, "old connection patch seq 2");
        LObject upd = ReadSnapshotSeq(c1, 2, 2000);
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(upd, "fan", "main")["state"], "s")["value"]!), 70L, "72 quantizes to 70");
        c1.Send(Fx.Event(b.Env.HubId, "local.br", row: "pump", slot: "main", type: "commit", value: 9));
        Check.True(WaitFor(() => J.L(b.Env.DebugProvider("local.br")["pendingEvents"]!) >= 1), "old connection event queued");
        Resp ev = b.Env.Events("local.br", "wait=0", "hookA", 1);
        Check.Eq(J.L(J.AsObj(J.AsArr(ev.Body["events"], "events")[0], "e")["value"]!), 9L, "old connection event value 9");
        Check.True(b.Bridge.HookConnected, "old connection still connected");

        // Matching new hello replaces the active connection and immediately queues the fresh snapshot.
        using var c2 = new LineClient(b.Bridge.Port);
        c2.Send(b.Hello());
        LObject snap2 = c2.ReadJsonOrThrow(2000, "replacement first snapshot");
        Check.Eq(J.L(snap2["seq"]!), 2L, "replacement snapshot seq 2");
        Check.Eq(J.S(snap2["catalogHash"]!), hash, "replacement snapshot hash");
        Check.Eq(J.L(J.AsObj(Fx.SnapItem(snap2, "fan", "main")["state"], "s")["value"]!), 70L, "replacement snapshot current state");
        Check.True(WaitFor(() => b.Bridge.HookConnected), "replacement connected");
        Check.True(c1.WaitClosed(2000), "old connection closed after replacement");
        c2.Send(Fx.Event(b.Env.HubId, "local.br", tile: "mode", slot: "more", type: "more"));
        Check.True(WaitFor(() => J.L(b.Env.DebugProvider("local.br")["pendingEvents"]!) >= 1), "replacement event queued");
        Resp ev2 = b.Env.Events("local.br", "wait=0", "hookA", 1);
        LObject ev2e = J.AsObj(J.AsArr(ev2.Body["events"], "events")[0], "e");
        Check.Eq(J.L(ev2e["seq"]!), 2L, "replacement event seq 2");
        Check.Eq(J.S(ev2e["tile"]!), "mode", "replacement event tile mode");
        Resp state2 = b.Env.State("local.br", b.Env.StateBody(2, 1, null, J.O(("power", J.O(("active", false))))), "hookA", 1);
        Check.RespOk(state2, 200, "replacement push patch");
        LObject upd2 = ReadSnapshotSeq(c2, 3, 2000);
        Check.Eq(J.B(Fx.SnapTile(upd2, "power")["active"]!), false, "replacement receives push power false");
        c2.Dispose();
        Check.True(WaitFor(() => !b.Bridge.HookConnected), "replacement disconnect clears hookConnected");

        // Catalog unavailable rejects new hellos with catalog_unavailable (proto check still first).
        using var bu = new BridgeEnv(catalogAvailable: false);
        Check.False(bu.Env.Runtime.CatalogAvailable, "unavailable bridge catalog unavailable");
        using var cu = new LineClient(bu.Bridge.Port);
        cu.Send(bu.Hello());
        LObject rejectUnavailable = cu.ReadJsonOrThrow(2000, "catalog unavailable reject");
        Check.JsonStrEq(rejectUnavailable, "{\"proto\":2,\"op\":\"reject\",\"code\":\"catalog_unavailable\"}", "catalog unavailable reject frame");
        Check.True(cu.WaitClosed(2000), "catalog unavailable closes");
        Check.False(bu.Bridge.HookConnected, "catalog unavailable hookConnected false");
        Check.True(bu.Logs.Any(x => x.Event == "bridge_hello_rejected" && x.Code == "catalog_unavailable"), "catalog unavailable logged");
        using var cu2 = new LineClient(bu.Bridge.Port);
        cu2.Send(HelloWith(bu, h => h.Add("proto", 1L)));
        LObject rejectProtoFirst = cu2.ReadJsonOrThrow(2000, "proto reject before catalog check");
        Check.JsonStrEq(rejectProtoFirst, "{\"proto\":2,\"op\":\"reject\",\"code\":\"unsupported_proto\"}", "proto reject before catalog unavailable");
        Check.True(cu2.WaitClosed(2000), "proto-first reject closes");
    }

    private static void TimeoutLimitsLatestWinsAndStop()
    {
        Check.Section("bridge: hello timeout/frame cap/connection cap/latest-wins/stop");
        using var b = new BridgeEnv(helloTimeout: TimeSpan.FromMilliseconds(150), maxUnauth: 1, ttl: 30.0);
        Check.RespOk(b.Env.Publish("local.x", Fx.DemoManifest(), "procA", null), 201, "limits publish");

        using (var silent = new LineClient(b.Bridge.Port))
        {
            Check.True(silent.WaitClosed(1500), "hello timeout closes silent client");
        }
        using (var partial = new LineClient(b.Bridge.Port))
        {
            partial.SendRaw(Encoding.ASCII.GetBytes("{\"proto\":2"));
            Check.True(partial.WaitClosed(1500), "hello timeout closes partial hello");
        }

        // Unauthenticated connection cap (max 1): second connection is closed immediately.
        using var firstConn = new LineClient(b.Bridge.Port);
        Thread.Sleep(60);
        using (var secondConn = new LineClient(b.Bridge.Port))
        {
            Check.True(secondConn.WaitClosed(1500), "unauthenticated cap closes extra connection");
            firstConn.Send(b.Hello());
            LObject firstSnap = firstConn.ReadJsonOrThrow(2000, "first conn hello after cap");
            Check.Eq(J.L(firstSnap["seq"]!), 1L, "first conn snapshot seq 1");
            Check.True(WaitFor(() => b.Bridge.HookConnected), "first conn connected after cap test");

            // Oversize authenticated frame is discarded; the following valid event still works.
            byte[] oversize = new byte[262144 + 10];
            Array.Fill(oversize, (byte)'x');
            oversize[^1] = (byte)'\n';
            firstConn.SendRaw(oversize);
            firstConn.Send(Fx.Event(b.Env.HubId, "local.x", row: "fan", slot: "main", type: "commit", value: 55));
            Check.True(WaitFor(() => J.L(b.Env.DebugProvider("local.x")["pendingEvents"]!) >= 1), "event after oversize frame accepted");
            Resp polled = b.Env.Events("local.x", "wait=0", "procA", 1);
            Check.Eq(J.L(J.AsObj(J.AsArr(polled.Body["events"], "events")[0], "e")["value"]!), 55L, "event after oversize has value 55");

            // Outbound frame cap and stale/replacement latest-wins behaviour.
            b.Bridge.SubmitLegacySnapshotAsync(new byte[262145], 99).GetAwaiter().GetResult();
            Check.True(b.Logs.Any(x => x.Event == "bridge_snapshot_too_large" && x.Seq == 99), "oversize outbound logged");
            b.Bridge.SubmitLegacySnapshotAsync(Encoding.UTF8.GetBytes("{\"proto\":2,\"seq\":0}"), 0).GetAwaiter().GetResult();
            firstConn.ReadJson(300, out bool closedAfterStale);
            Check.False(closedAfterStale, "stale submit does not close connection");
            // The stale seq 0 frame is dropped (latest seq 1). Now submit a newer frame seq 5.
            b.Bridge.SubmitLegacySnapshotAsync(Encoding.UTF8.GetBytes("{\"proto\":2,\"seq\":5}"), 5).GetAwaiter().GetResult();
            LObject f5 = firstConn.ReadJsonOrThrow(2000, "submitted seq 5 frame");
            Check.Eq(J.L(f5["seq"]!), 5L, "submitted seq 5 delivered");
            b.Bridge.SubmitLegacySnapshotAsync(Encoding.UTF8.GetBytes("{\"proto\":2,\"seq\":6}"), 6).GetAwaiter().GetResult();
            b.Bridge.SubmitLegacySnapshotAsync(Encoding.UTF8.GetBytes("{\"proto\":2,\"seq\":7}"), 7).GetAwaiter().GetResult();
            long lastSeq = 5;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 1500)
            {
                LObject? f = firstConn.ReadJson(300, out bool closed);
                if (f is null)
                {
                    if (closed)
                        break;
                    continue;
                }
                long s = J.L(f["seq"]!);
                Check.True(s >= lastSeq, "submitted snapshots never go backwards");
                lastSeq = s;
            }
            Check.Eq(lastSeq, 7L, "latest submitted snapshot seq 7 wins");
        }
        firstConn.Dispose();
        Check.True(WaitFor(() => !b.Bridge.HookConnected), "first conn disconnect clears hook");

        // Pre-auth oversize line closes the connection.
        using (var hugePreAuth = new LineClient(b.Bridge.Port))
        {
            byte[] huge = new byte[262144 + 5];
            Array.Fill(huge, (byte)'x');
            huge[^1] = (byte)'\n';
            hugePreAuth.SendRaw(huge);
            Check.True(hugePreAuth.WaitClosed(2000), "pre-auth oversize line closes");
        }

        // Safe stop wakes long-poll via runtime.Stop, idempotent stop, no listen afterwards.
        Task<Resp> waitingPoll = Task.Run(() => b.Env.Events("local.x", "wait=5.0", "procA", 1));
        Thread.Sleep(150);
        Stopwatch stopSw = Stopwatch.StartNew();
        b.Env.Runtime.Stop();
        Check.True(waitingPoll.Wait(2000), "runtime.Stop wakes long-poll");
        stopSw.Stop();
        Check.True(stopSw.ElapsedMilliseconds < 1500, "runtime.Stop wakes promptly");
        Resp woke = waitingPoll.GetAwaiter().GetResult();
        Check.RespOk(woke, 200, "stopped long-poll returns empty 200");
        Check.Eq(J.AsArr(woke.Body["events"], "events").Count, 0, "stopped long-poll events empty");

        b.Bridge.StopAsync().GetAwaiter().GetResult();
        Check.False(b.Bridge.IsRunning, "bridge stopped");
        Check.False(b.Bridge.HookConnected, "bridge stopped hook false");
        Check.True(b.Bridge.Port > 0, "bridge port retains last bound value after stop");
        b.Bridge.StopAsync().GetAwaiter().GetResult();
        Check.False(b.Bridge.IsRunning, "bridge second stop idempotent");
    }
}
