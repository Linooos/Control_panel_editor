using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class Check
{
    public static int Passed;
    public static int Failed;

    public static void Section(string name) => Console.WriteLine("== " + name);

    public static void True(bool condition, string name)
    {
        if (condition)
            Passed++;
        else
            Fail(name + ": expected true");
    }

    public static void False(bool condition, string name) => True(!condition, name);

    public static void Eq<T>(T actual, T expected, string name)
    {
        if (EqualityComparer<T>.Default.Equals(actual, expected))
            Passed++;
        else
            Fail($"{name}: expected [{Format(expected)}] actual [{Format(actual)}]");
    }

    public static void NotEq<T>(T actual, T notExpected, string name)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, notExpected))
            Passed++;
        else
            Fail($"{name}: expected != [{Format(notExpected)}]");
    }

    public static void JsonEq(LJson? actual, LJson? expected, string name)
    {
        if (actual is not null && expected is not null && actual.ValueEquals(expected))
            Passed++;
        else
            Fail($"{name}: json mismatch expected [{expected?.ToJsonString()}] actual [{actual?.ToJsonString()}]");
    }

    public static void JsonStrEq(LJson? actual, string expectedJson, string name)
    {
        string actualJson = actual?.ToJsonString() ?? "<null>";
        if (string.Equals(actualJson, expectedJson, StringComparison.Ordinal))
            Passed++;
        else
            Fail($"{name}: expected [{expectedJson}] actual [{actualJson}]");
    }

    public static void Keys(LObject obj, string[] expected, string name)
    {
        string actual = string.Join(",", obj.Properties.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));
        string wanted = string.Join(",", expected.OrderBy(k => k, StringComparer.Ordinal));
        if (string.Equals(actual, wanted, StringComparison.Ordinal))
            Passed++;
        else
            Fail($"{name}: keys expected [{wanted}] actual [{actual}]");
    }

    public static void ArrStr(LArray arr, string[] expected, string name)
    {
        string[] actual = arr.Items.Select(J.S).ToArray();
        if (actual.SequenceEqual(expected, StringComparer.Ordinal))
            Passed++;
        else
            Fail($"{name}: expected [{string.Join(",", expected)}] actual [{string.Join(",", actual)}]");
    }

    public static void ArrLong(LArray arr, long[] expected, string name)
    {
        long[] actual = arr.Items.Select(J.L).ToArray();
        if (actual.SequenceEqual(expected))
            Passed++;
        else
            Fail($"{name}: expected [{string.Join(",", expected)}] actual [{string.Join(",", actual)}]");
    }

    public static void Contains(string haystack, string needle, string name)
    {
        if (haystack.Contains(needle, StringComparison.Ordinal))
            Passed++;
        else
            Fail($"{name}: [{needle}] not found in [{Truncate(haystack)}]");
    }

    public static void NotContains(string haystack, string needle, string name)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
            Passed++;
        else
            Fail($"{name}: [{needle}] unexpectedly found in [{Truncate(haystack)}]");
    }

    public static void ThrowsApi(Action action, int status, string code, string name)
    {
        try
        {
            action();
            Fail($"{name}: expected ApiError {status}/{code}, no error");
        }
        catch (LegacyApiException ex)
        {
            if (ex.Status == status && ex.Code == code)
                Passed++;
            else
                Fail($"{name}: expected {status}/{code} actual {ex.Status}/{ex.Code} ({ex.Message})");
        }
    }

    public static LegacyCatalogException ThrowsCatalog(Action action, string code, string? path, string name)
    {
        try
        {
            action();
            Fail($"{name}: expected CatalogError {code}, no error");
        }
        catch (LegacyCatalogException ex)
        {
            bool ok = ex.Code == code && (path is null || ex.Path == path);
            if (ok)
                Passed++;
            else
                Fail($"{name}: expected {code} path={path ?? "*"} actual {ex.Code} path={ex.Path} ({ex.Message})");
            return ex;
        }
        return new LegacyCatalogException("missing", "$", "missing");
    }

    public static void RespOk(Resp resp, int status, string name)
    {
        if (resp.Status == status)
            Passed++;
        else
            Fail($"{name}: expected HTTP {status} actual {resp.Status} body={resp.Full}");
    }

    public static void RespErr(Resp resp, int status, string code, string name)
    {
        if (resp.Status == status && resp.ErrorCode == code)
            Passed++;
        else
            Fail($"{name}: expected {status}/{code} actual {resp.Status}/{resp.ErrorCode} body={resp.Full}");
    }

    public static int Summary()
    {
        Console.WriteLine($"PASS: {Passed} checks, {Failed} failure(s)");
        return Failed == 0 ? 0 : 1;
    }

    private static void Fail(string text)
    {
        Failed++;
        Console.WriteLine("FAIL: " + text);
    }

    private static string Format<T>(T value) => value is null ? "null" : value.ToString() ?? "";

    private static string Truncate(string value) => value.Length <= 400 ? value : value[..400] + "...";
}

internal static class J
{
    public static LJson Parse(string json) => LegacyJson.Parse(json);

    public static LObject Obj(string json) => (LObject)LegacyJson.Parse(json);

    public static LObject O(params (string Key, LJson Value)[] fields)
    {
        var obj = new LObject();
        foreach ((string key, LJson value) in fields)
            obj.Add(key, value);
        return obj;
    }

    public static LArray A(params LJson[] items)
    {
        var arr = new LArray();
        foreach (LJson item in items)
            arr.Add(item);
        return arr;
    }

    public static LObject AsObj(LJson? node, string name)
    {
        if (node is LObject o)
            return o;
        throw new InvalidOperationException($"{name} is not an object: {node?.ToJsonString()}");
    }

    public static LArray AsArr(LJson? node, string name)
    {
        if (node is LArray a)
            return a;
        throw new InvalidOperationException($"{name} is not an array: {node?.ToJsonString()}");
    }

    public static string S(LJson? node)
    {
        if (node is LString s)
            return s.Value;
        throw new InvalidOperationException("not a string: " + node?.ToJsonString());
    }

    public static string? SOrNull(LJson? node) => node is LString s ? s.Value : null;

    public static long L(LJson? node)
    {
        if (node is LNumber n && n.TryGetInt64(out long value))
            return value;
        throw new InvalidOperationException("not an integer: " + node?.ToJsonString());
    }

    public static bool B(LJson? node)
    {
        if (node is LBool b)
            return b.Value;
        throw new InvalidOperationException("not a bool: " + node?.ToJsonString());
    }

    public static double D(LJson? node)
    {
        if (node is LNumber n && n.TryGetDouble(out double value))
            return value;
        throw new InvalidOperationException("not a number: " + node?.ToJsonString());
    }

    public static bool IsNull(LJson? node) => node is LNull;
}

internal sealed class Resp
{
    public required int Status { get; init; }
    public required LObject Body { get; init; }
    public required HubHttpResponse Raw { get; init; }

    public string Full => Body.ToJsonString();

    public string? ErrorCode =>
        Body["error"] is LObject err && err["code"] is LString code ? code.Value : null;

    public LObject Error => (LObject)Body["error"]!;

    public string? Header(string name)
    {
        if (Raw.Headers is null)
            return null;
        foreach (KeyValuePair<string, string> kv in Raw.Headers)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    public static Resp From(HubHttpResponse raw)
    {
        LJson parsed = LegacyJson.Parse(raw.Body);
        return new Resp { Status = raw.StatusCode, Body = (LObject)parsed, Raw = raw };
    }
}

internal sealed class ManualClock : ILegacyClock
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private DateTimeOffset _utc = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private double _monotonicBase = 1000.0;

    public bool UseRealTime { get; set; } = true;

    public DateTimeOffset UtcNow => _utc + _stopwatch.Elapsed;

    public double MonotonicSeconds => _monotonicBase + (UseRealTime ? _stopwatch.Elapsed.TotalSeconds : 0.0);

    public void Advance(TimeSpan delta)
    {
        _utc += delta;
        _monotonicBase += delta.TotalSeconds;
    }
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        "wcb2-cs-" + Guid.NewGuid().ToString("N"));

    public TempDir()
    {
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch
        {
            // best effort temp cleanup
        }
    }
}

internal sealed class Env : IDisposable
{
    public TempDir Dir { get; } = new();
    public ManualClock Clock { get; } = new() { UseRealTime = true };
    public string CatalogPath { get; }
    public byte[] CatalogBytes { get; }
    public string CatalogHash { get; }
    public LegacyRuntime Runtime { get; }
    public string HubId { get; } = new('a', 32);
    public double Ttl { get; }

    public Env(
        bool enabled = true,
        double ttl = 30.0,
        LObject? catalogDoc = null,
        byte[]? catalogRaw = null,
        bool writeCatalog = true,
        string? catalogPathOverride = null)
    {
        CatalogBytes = catalogRaw ?? Fx.CatalogBytes(catalogDoc ?? Fx.BaseCatalog());
        CatalogHash = Convert.ToHexString(SHA256.HashData(CatalogBytes)).ToLowerInvariant();
        CatalogPath = catalogPathOverride ?? System.IO.Path.Combine(Dir.Path, "catalog.json");
        if (writeCatalog && catalogPathOverride is null)
            File.WriteAllBytes(CatalogPath, CatalogBytes);
        Ttl = ttl;
        Runtime = new LegacyRuntime(
            new LegacyRuntimeOptions
            {
                HubInstanceId = HubId,
                LeaseTtlSec = ttl,
                ProviderPublishEnabled = enabled,
                CatalogFile = CatalogPath,
            },
            Clock);
    }

    public Resp Request(
        string method,
        string pid,
        string action,
        LJson? body = null,
        string? instance = "procA",
        long? epoch = null,
        string? query = null,
        string? contentType = "application/json",
        byte[]? rawBody = null,
        string? rawText = null,
        Dictionary<string, string>? extraHeaders = null,
        bool includeInstance = true)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (includeInstance && instance is not null)
            headers["X-WCB-Instance"] = instance;
        if (epoch.HasValue)
            headers["X-WCB-Epoch"] = epoch.Value.ToString(CultureInfo.InvariantCulture);
        byte[]? bytes = rawBody ?? (rawText is not null ? Encoding.UTF8.GetBytes(rawText) : body?.ToUtf8Bytes());
        if (method == "POST" && (action == "publish" || action == "state") && contentType is not null)
            headers["Content-Type"] = contentType;
        if (bytes is not null)
            headers["Content-Length"] = bytes.Length.ToString(CultureInfo.InvariantCulture);
        if (extraHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in extraHeaders)
                headers[kv.Key] = kv.Value;
        }
        HubHttpResponse raw = Runtime.HandleProviderRequest(method, pid, action, query, headers, bytes);
        return Resp.From(raw);
    }

    public Resp Publish(string pid, LJson body, string instance = "procA", long? epoch = null) =>
        Request("POST", pid, "publish", body, instance, epoch);

    public Resp State(string pid, LJson body, string instance = "procA", long? epoch = 1, string method = "POST", string? contentType = "application/json") =>
        Request(method, pid, "state", body, instance, epoch, contentType: contentType);

    public Resp Heartbeat(string pid, string instance = "procA", long? epoch = 1, string method = "POST") =>
        Request(method, pid, "heartbeat", new LObject(), instance, epoch, contentType: null);

    public Resp Retire(string pid, string instance = "procA", long? epoch = 1, string method = "POST") =>
        Request(method, pid, "retire", new LObject(), instance, epoch, contentType: null);

    public Resp Events(string pid, string? query = "wait=0", string? instance = "hookA", long? epoch = 1, string method = "GET") =>
        Request(method, pid, "events", null, instance, epoch, query: query, contentType: null);

    public Resp Health() => Resp.From(Runtime.GetHealth());

    public Resp Catalog() => Resp.From(Runtime.GetCatalog());

    public Resp App() => Resp.From(Runtime.GetAppSnapshot());

    public Resp Debug() => Resp.From(Runtime.GetDebugSnapshot());

    public LObject DebugSnapshot() => (LObject)Debug().Body["snapshot"]!;

    public LObject DebugProvider(string pid)
    {
        Resp debug = Debug();
        foreach (LJson node in J.AsArr(debug.Body["providers"], "providers").Items)
        {
            var p = J.AsObj(node, "provider");
            if (J.S(p["id"]!) == pid)
                return p;
        }
        throw new InvalidOperationException("provider not found: " + pid);
    }

    public LObject StateBody(long stateRev, long layoutRev = 1, LObject? rows = null, LObject? tiles = null)
    {
        var body = new LObject().Add("layoutRev", layoutRev).Add("stateRev", stateRev);
        if (rows is not null)
            body.Add("rows", rows);
        if (tiles is not null)
            body.Add("tiles", tiles);
        return body;
    }

    public void Dispose()
    {
        try
        {
            Runtime.Stop();
        }
        catch
        {
            // ignore
        }
        Dir.Dispose();
    }
}

internal static class Fx
{
    public const string GlyphIcon = "\ue9ca";
    public const string GlyphBolt = "\ue945";
    public const string GlyphPower = "\ue7e8";
    public const string GlyphSync = "\ue72c";
    public const string GlyphSplit = "\ue7f4";
    public const string GlyphButton = "\ue768";
    public const string GlyphReset = "\ue777";

    public static LObject BaseCatalog()
    {
        var primitives = new LObject()
            .Add("icon.lead", new LObject().Add("kernel", "icon"))
            .Add(
                "slider.main",
                new LObject()
                    .Add("kernel", "slider")
                    .Add(
                        "length",
                        new LObject()
                            .Add("default", "fill")
                            .Add("min", 96)
                            .Add("max", 480)
                            .Add("allowFixed", true)))
            .Add("text.detail", new LObject().Add("kernel", "text.detail"))
            .Add("button.icon", new LObject().Add("kernel", "button.icon"));
        var templates = new LObject()
            .Add(
                "inline-slider",
                new LObject()
                    .Add("kind", "fixed")
                    .Add("frame", new LObject().Add("mode", "row").Add("heightDip", 42))
                    .Add(
                        "row",
                        new LArray()
                            .Add(new LObject().Add("slot", "lead").Add("primitive", "icon.lead").Add("required", false))
                            .Add(new LObject().Add("slot", "main").Add("primitive", "slider.main").Add("required", true).Add("length", "fill"))
                            .Add(new LObject().Add("slot", "detail").Add("primitive", "text.detail").Add("required", false))))
            .Add(
                "flex-left",
                new LObject()
                    .Add("kind", "flex")
                    .Add("justify", "start")
                    .Add("frame", new LObject().Add("mode", "row").Add("heightDip", 42))
                    .Add("allowed", new LArray().Add("icon.lead").Add("slider.main").Add("button.icon").Add("text.detail"))
                    .Add(
                        "limits",
                        new LObject()
                            .Add("minItems", 1)
                            .Add("maxItems", 4)
                            .Add("maxSlider", 1)
                            .Add("maxButtons", 2)))
            .Add(
                "flex-fill",
                new LObject()
                    .Add("kind", "flex")
                    .Add("justify", "space-between")
                    .Add("frame", new LObject().Add("mode", "row").Add("heightDip", 42))
                    .Add("allowed", new LArray().Add("icon.lead").Add("slider.main").Add("button.icon").Add("text.detail"))
                    .Add(
                        "limits",
                        new LObject()
                            .Add("minItems", 1)
                            .Add("maxItems", 4)
                            .Add("maxSlider", 1)
                            .Add("maxButtons", 2)));
        return new LObject()
            .Add("schemaVersion", 2)
            .Add("catalogVersion", "2026.12.29.1")
            .Add("primitives", primitives)
            .Add("templates", templates);
    }

    public static byte[] CatalogBytes(LObject? doc = null)
    {
        return LegacyJson.SerializeUtf8(doc ?? BaseCatalog());
    }

    public static LObject Icon(string glyph = GlyphIcon, string slot = "lead", string primitive = "icon.lead") =>
        new LObject()
            .Add("slot", slot)
            .Add("primitive", primitive)
            .Add("props", new LObject().Add("glyph", glyph));

    public static LObject Slider(
        double min = 20,
        double max = 100,
        double step = 5,
        double value = 40,
        string? label = "Fan",
        string? unit = "%",
        string slot = "main",
        string primitive = "slider.main",
        bool includeLength = false,
        LJson? length = null,
        bool includeLabel = true,
        bool includeUnit = true)
    {
        var props = new LObject().Add("min", min).Add("max", max).Add("step", step).Add("value", value);
        if (includeLabel)
            props.Add("label", label);
        if (includeUnit)
            props.Add("unit", unit);
        var item = new LObject().Add("slot", slot).Add("primitive", primitive).Add("props", props);
        if (includeLength)
            item.Add("length", length ?? new LString("fill"));
        return item;
    }

    public static LObject SliderN(
        LJson min,
        LJson max,
        LJson step,
        LJson value,
        string? label = "Fan",
        string? unit = "%",
        string slot = "main",
        string primitive = "slider.main",
        bool includeLabel = true,
        bool includeUnit = true)
    {
        var props = new LObject().Add("min", min).Add("max", max).Add("step", step).Add("value", value);
        if (includeLabel)
            props.Add("label", label);
        if (includeUnit)
            props.Add("unit", unit);
        return new LObject().Add("slot", slot).Add("primitive", primitive).Add("props", props);
    }

    public static LObject Detail(string text = "40%", string slot = "detail", string primitive = "text.detail") =>
        new LObject()
            .Add("slot", slot)
            .Add("primitive", primitive)
            .Add("props", new LObject().Add("text", text));

    public static LObject Button(
        string slot = "boost",
        string glyph = GlyphButton,
        string label = "Boost",
        string primitive = "button.icon",
        bool includeLabel = true)
    {
        var props = new LObject().Add("glyph", glyph);
        if (includeLabel)
            props.Add("label", label);
        return new LObject().Add("slot", slot).Add("primitive", primitive).Add("props", props);
    }

    public static LArray DefaultFixedItems() => new LArray().Add(Icon()).Add(Slider()).Add(Detail());

    public static LArray DefaultFlexItems() => new LArray().Add(Icon()).Add(Slider()).Add(Button());

    public static LObject FixedRow(string id = "fan", LArray? items = null, string template = "inline-slider") =>
        new LObject()
            .Add("id", id)
            .Add("template", template)
            .Add("items", items ?? DefaultFixedItems());

    public static LObject FlexRow(string id = "ctl", LArray? items = null, string template = "flex-left") =>
        new LObject()
            .Add("id", id)
            .Add("template", template)
            .Add("items", items ?? DefaultFlexItems());

    public static LObject Tile(
        string id = "power",
        string kind = "toggle",
        string glyph = GlyphPower,
        string title = "Power",
        LJson? active = null)
    {
        var tile = new LObject().Add("id", id).Add("kind", kind).Add("glyph", glyph).Add("title", title);
        if (kind == "action")
        {
            if (active is not null)
                tile.Add("active", active);
        }
        else
        {
            tile.Add("active", active ?? LBool.False);
        }
        return tile;
    }

    public static LObject Manifest(LArray rows, LArray? tiles = null, string title = "Demo Provider", int order = 10)
    {
        var body = new LObject().Add("title", title).Add("order", order).Add("rows", rows);
        if (tiles is not null)
            body.Add("tiles", tiles);
        return body;
    }

    public static LArray DemoRows()
    {
        var rows = new LArray();
        rows.Add(FixedRow("fan", new LArray().Add(Icon(GlyphIcon, "lead")).Add(Slider(20, 100, 5, 40, "Fan", "%", "main")).Add(Detail("40%", "detail"))));
        rows.Add(FixedRow("pump", new LArray().Add(Icon(GlyphBolt, "lead")).Add(Slider(0, 10, 1, 5, "Pump", "x", "main"))));
        rows.Add(FlexRow("ctl", new LArray().Add(Icon(GlyphIcon, "kind")).Add(Slider(0, 10, 1, 5, "Level", "", "level", includeLength: true, length: 140)).Add(Button("boost", GlyphButton, "Boost")).Add(Button("reset", GlyphReset, "Reset"))));
        rows.Add(FlexRow("readout", new LArray().Add(Icon(GlyphIcon, "lead")).Add(Detail("idle", "status")).Add(Button("ack", GlyphButton, "Ack"))));
        return rows;
    }

    public static LArray DemoTiles()
    {
        return new LArray()
            .Add(Tile("power", "toggle", GlyphPower, "Power", LBool.False))
            .Add(Tile("sync", "action", GlyphSync, "Sync"))
            .Add(Tile("mode", "toggle-split", GlyphSplit, "Mode", LBool.False));
    }

    public static LObject DemoManifest(string title = "Demo", int order = 7) =>
        Manifest(DemoRows(), DemoTiles(), title, order);

    public static LObject SnapRow(LObject snapshot, string rowId) =>
        J.AsObj(J.AsArr(snapshot["rows"], "rows").Items.Cast<LObject>().First(r => J.S(r["id"]!) == rowId), "row");

    public static LObject SnapTile(LObject snapshot, string tileId) =>
        J.AsObj(J.AsArr(snapshot["tiles"], "tiles").Items.Cast<LObject>().First(t => J.S(t["id"]!) == tileId), "tile");

    public static LObject SnapItem(LObject snapshot, string rowId, string slot) =>
        J.AsObj(J.AsArr(SnapRow(snapshot, rowId)["items"], "items").Items.Cast<LObject>().First(i => J.S(i["slot"]!) == slot), "item");

    public static LObject MixedCatalog()
    {
        LObject doc = BaseCatalog();
        J.AsObj(J.AsObj(doc["primitives"]!, "p")["slider.main"]!, "slider").Remove("length");
        return doc;
    }

    public static LObject Event(
        string hubId,
        string provider,
        long layoutRev = 1,
        long leaseEpoch = 1,
        string? row = null,
        string? tile = null,
        string slot = "click",
        string type = "click",
        double? value = null,
        string proto = "number",
        long protoValue = 2)
    {
        var d = new LObject()
            .Add("proto", proto == "number" ? LNumber.FromLong(protoValue) : new LString(proto))
            .Add("op", "event")
            .Add("hubInstanceId", hubId)
            .Add("provider", provider);
        if (row is not null)
            d.Add("row", row);
        if (tile is not null)
            d.Add("tile", tile);
        d.Add("slot", slot).Add("type", type);
        if (value.HasValue)
            d.Add("value", value.Value);
        d.Add("layoutRev", layoutRev).Add("leaseEpoch", leaseEpoch);
        return d;
    }

    public static LObject MoveEvent(LObject eventFrame, string key, LJson? value = null, bool remove = false)
    {
        LObject copy = (LObject)eventFrame.DeepClone();
        if (remove)
            copy.Remove(key);
        else
            copy.Add(key, value ?? LNull.Instance);
        return copy;
    }
}
