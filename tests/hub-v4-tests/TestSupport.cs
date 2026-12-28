using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubV4Tests;

internal static class T
{
    public static int Checks;
    public static int Failures;

    public static void Check(bool condition, string name)
    {
        Checks++;
        if (!condition)
        {
            Failures++;
            Console.Error.WriteLine("FAIL: " + name);
        }
    }

    public static void Equal<T>(T actual, T expected, string name)
    {
        Checks++;
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
        {
            Failures++;
            Console.Error.WriteLine($"FAIL: {name} (expected={Fmt(expected)}, actual={Fmt(actual)})");
        }
    }

    public static void NotEqual<T>(T actual, T unexpected, string name)
    {
        Checks++;
        if (EqualityComparer<T>.Default.Equals(actual, unexpected))
        {
            Failures++;
            Console.Error.WriteLine($"FAIL: {name} (unexpected={Fmt(unexpected)})");
        }
    }

    private static string Fmt(object? value) => value switch
    {
        null => "null",
        string text => "\"" + text + "\"",
        _ => value.ToString() ?? "",
    };

    public static JsonElement Json(HubHttpResponse response)
    {
        using JsonDocument document = JsonDocument.Parse(response.Body);
        return document.RootElement.Clone();
    }

    public static string Body(HubHttpResponse response) => Encoding.UTF8.GetString(response.Body);

    public static JsonElement Error(HubHttpResponse response) => Json(response).GetProperty("error");

    public static void ExpectError(HubHttpResponse response, int status, string code, string name)
    {
        Equal(response.StatusCode, status, name + " status");
        JsonElement root = Json(response);
        Check(root.TryGetProperty("error", out JsonElement error), name + " error envelope");
        if (root.TryGetProperty("error", out error))
            Equal(error.GetProperty("code").GetString(), code, name + " code");
    }

    public static HubApiException ExpectHub(Action action, int status, string code, string name)
    {
        Checks++;
        try
        {
            action();
        }
        catch (HubApiException ex)
        {
            Equal(ex.Status, status, name + " status");
            Equal(ex.Code, code, name + " code");
            return ex;
        }
        catch (Exception ex)
        {
            Failures++;
            Console.Error.WriteLine($"FAIL: {name} unexpected {ex.GetType().Name}: {ex.Message}");
            return new HubApiException(0, "none", "none");
        }
        Failures++;
        Console.Error.WriteLine($"FAIL: {name} (no HubApiException)");
        return new HubApiException(0, "none", "none");
    }

    public static void Throws<TException>(Action action, string name) where TException : Exception
    {
        Checks++;
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }
        catch (Exception ex)
        {
            Failures++;
            Console.Error.WriteLine($"FAIL: {name} expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Failures++;
        Console.Error.WriteLine($"FAIL: {name} expected {typeof(TException).Name}");
    }
}

internal static class J
{
    public static string S(JsonElement element, string name) => element.GetProperty(name).GetString() ?? "";
    public static long I(JsonElement element, string name) => element.GetProperty(name).GetInt64();
    public static double D(JsonElement element, string name) => element.GetProperty(name).GetDouble();
    public static bool B(JsonElement element, string name) => element.GetProperty(name).GetBoolean();
    public static JsonElement O(JsonElement element, string name) => element.GetProperty(name);
    public static JsonElement[] A(JsonElement element, string name) => element.GetProperty(name).EnumerateArray().ToArray();
    public static string[] Keys(JsonElement element) =>
        element.EnumerateObject().Select(property => property.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    public static string KeyList(JsonElement element) => string.Join(",", Keys(element));
}

internal static class Vectors
{
    public static byte[] Bytes(object? value) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));

    public static Dictionary<string, object?> Obj(params (string Key, object? Value)[] pairs)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach ((string key, object? value) in pairs)
            map[key] = value;
        return map;
    }

    public static Dictionary<string, object?> With(
        Dictionary<string, object?> source, params (string Key, object? Value)[] overrides)
    {
        var map = new Dictionary<string, object?>(source, StringComparer.Ordinal);
        foreach ((string key, object? value) in overrides)
            map[key] = value;
        return map;
    }

    public static Dictionary<string, object?> Without(
        Dictionary<string, object?> source, params string[] keys)
    {
        var map = new Dictionary<string, object?>(source, StringComparer.Ordinal);
        foreach (string key in keys)
            map.Remove(key);
        return map;
    }

    public static Dictionary<string, object?> Item(
        string id, string slot, string kind, long rev, Dictionary<string, object?> props, string? ack = null)
    {
        var item = Obj(
            ("id", id), ("slot", slot), ("kind", kind), ("stateRev", rev), ("props", props));
        if (ack is not null)
            item["ackOpId"] = ack;
        return item;
    }

    public static Dictionary<string, object?> ButtonProps(string label = "Reset") => Obj(
        ("label", label), ("glyph", "\ue713"), ("enabled", true), ("visible", true),
        ("variant", "standard"), ("automationName", "Reset auto"), ("status", "ok"),
        ("statusText", "Idle"), ("errorCode", "none"));

    public static Dictionary<string, object?> StateButtonProps(bool isChecked = false) => Obj(
        ("label", "WiFi"), ("glyph", "\ue713"), ("enabled", true), ("checked", isChecked),
        ("busy", false), ("visible", true), ("variant", "standard"),
        ("automationName", "WiFi auto"), ("status", "ok"), ("statusText", "Idle"),
        ("errorCode", "none"));

    public static Dictionary<string, object?> SplitProps(bool isChecked = false) => Obj(
        ("label", "Boost"), ("glyph", "\ue713"), ("checked", isChecked), ("busy", false),
        ("enabled", true), ("visible", true), ("variant", "standard"),
        ("automationName", "Boost auto"), ("status", "ok"), ("statusText", "Idle"),
        ("errorCode", "none"), ("moreGlyph", "\ue777"), ("moreEnabled", true));

    public static Dictionary<string, object?> SliderProps(double value = 40, bool busy = false) => Obj(
        ("min", 0), ("max", 100), ("step", 5), ("value", value), ("unit", "%"),
        ("showValue", true), ("enabled", true), ("busy", busy), ("visible", true),
        ("status", "ok"), ("statusText", "Idle"), ("errorCode", "none"),
        ("automationName", "Duty auto"));

    public static Dictionary<string, object?> TrailingProps(bool toggleMode = true, bool isChecked = false)
    {
        var props = Obj(
            ("mode", toggleMode ? "toggle" : "click"), ("glyph", "\ue777"), ("enabled", true),
            ("visible", true), ("automationName", "Trail auto"), ("status", "ok"),
            ("statusText", "Idle"), ("errorCode", "none"));
        if (toggleMode)
            props["checked"] = isChecked;
        return props;
    }

    public static Dictionary<string, object?> TextProps(string text = "40%") => Obj(
        ("text", text), ("typography", "body"), ("tone", "default"), ("maxLines", 2),
        ("visible", true), ("automationName", "Value label"));

    public static Dictionary<string, object?> IconProps() => Obj(
        ("glyph", "\ue9ca"), ("size", "small"), ("tone", "accent"), ("visible", true),
        ("automationName", "Icon auto"));

    public static Dictionary<string, object?> SpacerProps() => Obj(
        ("width", 16), ("grow", false), ("visible", true));

    public static Dictionary<string, object?> ButtonItem(
        long rev = 1, string? ack = null, Dictionary<string, object?>? props = null)
        => Item("action", "action", "v4.button", rev, props ?? ButtonProps(), ack);

    public static Dictionary<string, object?> StateButtonItem(
        long rev = 1, bool isChecked = false, string? ack = null, Dictionary<string, object?>? props = null)
        => Item("wifi", "state", "v4.state_button", rev, props ?? StateButtonProps(isChecked), ack);

    public static Dictionary<string, object?> SplitItem(
        long rev = 1, bool isChecked = false, string? ack = null, Dictionary<string, object?>? props = null)
        => Item("boost", "action", "v4.split_state_button", rev, props ?? SplitProps(isChecked), ack);

    public static Dictionary<string, object?> SliderItem(
        long rev = 1, double value = 40, string? ack = null, Dictionary<string, object?>? props = null)
        => Item("duty", "main", "v4.slider", rev, props ?? SliderProps(value), ack);

    public static Dictionary<string, object?> TrailingItem(
        long rev = 1, bool toggleMode = true, string? ack = null, Dictionary<string, object?>? props = null)
        => Item("trail", "trail", "v4.slider_trailing_button", rev, props ?? TrailingProps(toggleMode), ack);

    public static Dictionary<string, object?> TextItem(
        long rev = 1, string? ack = null, Dictionary<string, object?>? props = null,
        string id = "value", string slot = "value")
        => Item(id, slot, "v4.text", rev, props ?? TextProps(), ack);

    public static Dictionary<string, object?> IconItem(
        long rev = 1, string? ack = null, Dictionary<string, object?>? props = null,
        string id = "lead", string slot = "lead")
        => Item(id, slot, "v4.icon", rev, props ?? IconProps(), ack);

    public static Dictionary<string, object?> SpacerItem(
        long rev = 1, string? ack = null, Dictionary<string, object?>? props = null,
        string id = "gap", string slot = "spacer")
        => Item(id, slot, "v4.spacer", rev, props ?? SpacerProps(), ack);

    public static Dictionary<string, object?> Group(
        string id, string template, params object[] items) =>
        Obj(("id", id), ("title", id + " title"), ("template", template), ("items", items));

    public static Dictionary<string, object?> SliderRow(string gid = "fan", params object[]? items) =>
        Group(gid, "v4.slider_row",
            items is null || items.Length == 0 ? new object[] { SliderItem() } : items);

    public static Dictionary<string, object?> SliderWithState(
        string gid = "fan", long rev = 1, double value = 40, bool isChecked = false) =>
        Group(gid, "v4.slider_with_state", SliderItem(rev, value), StateButtonItem(rev, isChecked));

    public static Dictionary<string, object?> ActionTile(string gid = "tile", long rev = 1) =>
        Group(gid, "v4.action_tile", ButtonItem(rev));

    public static Dictionary<string, object?> SplitTile(string gid = "split", long rev = 1) =>
        Group(gid, "v4.split_tile", SplitItem(rev));

    public static Dictionary<string, object?> InfoRow(string gid = "info", long rev = 1) =>
        Group(gid, "v4.info_row",
            IconItem(rev, id: "lead", slot: "lead"),
            TextItem(rev, id: "text", slot: "text"));

    public static byte[] PutRaw(
        string deploymentId,
        long revision,
        long baseRevision,
        string providerId,
        object[] groups,
        string providerTitle = "Fan Controls",
        int order = 100,
        string approvedAt = "2026-12-28T12:00:00Z",
        string? approvedBy = "local-operator",
        string? deploymentIdOverride = null)
    {
        var provider = Obj(("id", providerId), ("title", providerTitle), ("order", order));
        var blueprint = Obj(("provider", provider), ("groups", groups));
        var root = Obj(
            ("deploymentId", deploymentIdOverride ?? deploymentId),
            ("revision", revision),
            ("baseRevision", baseRevision),
            ("approvedAt", approvedAt),
            ("blueprint", blueprint));
        if (approvedBy is not null)
            root["approvedBy"] = approvedBy;
        return Bytes(root);
    }

    public static DeploymentPutRequest Put(
        string deploymentId,
        long revision,
        long baseRevision,
        string providerId,
        object[] groups,
        string providerTitle = "Fan Controls",
        int order = 100,
        string approvedAt = "2026-12-28T12:00:00Z",
        string? approvedBy = "local-operator",
        V4Catalog? catalog = null)
    {
        byte[] raw = PutRaw(
            deploymentId, revision, baseRevision, providerId, groups, providerTitle, order, approvedAt, approvedBy);
        return DeploymentValidator.ValidatePut(
            deploymentId, raw, (catalog ?? V4Catalog.Default).Capabilities);
    }

    public static byte[] RollbackRaw(long baseRevision, long toRevision) =>
        Bytes(Obj(("baseRevision", baseRevision), ("toRevision", toRevision)));

    public static byte[] RetireRaw(long baseRevision) =>
        Bytes(Obj(("baseRevision", baseRevision)));

    public static Dictionary<string, object?> Click(string gid, string iid, string opId) =>
        Obj(("schemaVersion", 4), ("type", "click"), ("groupId", gid), ("itemId", iid), ("opId", opId));

    public static Dictionary<string, object?> Toggle(string gid, string iid, string opId, bool value) =>
        Obj(("schemaVersion", 4), ("type", "toggle"), ("groupId", gid), ("itemId", iid),
            ("opId", opId), ("value", value));

    public static Dictionary<string, object?> More(string gid, string iid, string opId) =>
        Obj(("schemaVersion", 4), ("type", "more"), ("groupId", gid), ("itemId", iid), ("opId", opId));

    public static Dictionary<string, object?> Change(string gid, string iid, string gestureId, double value) =>
        Obj(("schemaVersion", 4), ("type", "change"), ("groupId", gid), ("itemId", iid),
            ("gestureId", gestureId), ("value", value));

    public static Dictionary<string, object?> Commit(
        string gid, string iid, string gestureId, double value, string opId) =>
        Obj(("schemaVersion", 4), ("type", "commit"), ("groupId", gid), ("itemId", iid),
            ("gestureId", gestureId), ("opId", opId), ("value", value));
}

internal sealed class FakeClock
{
    public double Now { get; set; }
    public double Read() => Now;
}

internal sealed class Fixture : IDisposable
{
    public Fixture(
        double leaseTtl = 10.0,
        V4Catalog? catalog = null,
        int maxSnapshotBytes = V4Runtime.MaxSnapshotBytes,
        string? stateDir = null,
        double start = 1000.0,
        bool deleteOnDispose = true)
    {
        DeleteOnDispose = deleteOnDispose;
        StateDir = stateDir ?? Path.Combine(Path.GetTempPath(), "wcb-hub-v4-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(StateDir);
        Catalog = catalog ?? V4Catalog.Default;
        Clock = new FakeClock { Now = start };
        Store = new DeploymentStore(StateDir);
        Manager = new DeploymentManager(Store, Catalog, () => ManagerNow);
        Runtime = new V4Runtime(Manager, Catalog, leaseTtl, Clock.Read, maxSnapshotBytes);
    }

    public string StateDir { get; }
    public V4Catalog Catalog { get; }
    public FakeClock Clock { get; }
    public DeploymentStore Store { get; }
    public DeploymentManager Manager { get; }
    public V4Runtime Runtime { get; }
    public double ManagerNow { get; set; } = 5000.0;
    public bool DeleteOnDispose { get; }

    public DeploymentRecord Deploy(
        string deploymentId,
        string providerId,
        long revision,
        long baseRevision,
        object[] groups,
        string providerTitle = "Fan Controls",
        int order = 100)
    {
        DeploymentPutRequest request = Vectors.Put(
            deploymentId, revision, baseRevision, providerId, groups, providerTitle, order, catalog: Catalog);
        return Manager.Deploy(request);
    }

    public HubHttpResponse Register(string providerId, string? json = null, long? epoch = null) =>
        Runtime.RegisterProvider(
            providerId, json is null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json), epoch);

    public HubHttpResponse Online(string providerId, string json, long? epoch = null) =>
        Runtime.SetProviderOnline(providerId, Encoding.UTF8.GetBytes(json), epoch);

    public HubHttpResponse Patch(
        string providerId, string groupId, Dictionary<string, object?> item, long? epoch = null) =>
        Runtime.PatchItem(providerId, groupId, Vectors.Bytes(item), epoch);

    public HubHttpResponse PatchRaw(string providerId, string groupId, byte[] raw, long? epoch = null) =>
        Runtime.PatchItem(providerId, groupId, raw, epoch);

    public HubHttpResponse Poll(string providerId, string? after = null, long? epoch = null) =>
        Runtime.PollProviderEvents(providerId, after, epoch);

    public HubHttpResponse Ingress(string providerId, Dictionary<string, object?> ev) =>
        Runtime.IngressBridgeEvent(providerId, Vectors.Bytes(ev));

    public HubHttpResponse IngressRaw(string providerId, byte[] raw) =>
        Runtime.IngressBridgeEvent(providerId, raw);

    public JsonElement Snap(string? provider = null) => T.Json(Runtime.GetSnapshot(provider));

    public void SetNow(double now) => Clock.Now = now;

    public void Tick(double now)
    {
        Clock.Now = now;
        Runtime.Tick(DateTimeOffset.UnixEpoch.AddSeconds(now));
    }

    public IReadOnlyList<ExpiredPending> TickCollect(double now)
    {
        Clock.Now = now;
        return Runtime.TickAndCollect(DateTimeOffset.UnixEpoch.AddSeconds(now));
    }

    public static JsonElement ProviderIn(JsonElement snapshot, string providerId)
    {
        foreach (JsonElement provider in snapshot.GetProperty("providers").EnumerateArray())
        {
            if (provider.GetProperty("id").GetString() == providerId)
                return provider;
        }
        throw new InvalidOperationException("provider not found in snapshot: " + providerId);
    }

    public static JsonElement ItemIn(JsonElement snapshot, string groupId, string itemId)
    {
        foreach (JsonElement provider in snapshot.GetProperty("providers").EnumerateArray())
        {
            foreach (JsonElement group in provider.GetProperty("groups").EnumerateArray())
            {
                if (group.GetProperty("id").GetString() != groupId)
                    continue;
                foreach (JsonElement item in group.GetProperty("items").EnumerateArray())
                {
                    if (item.GetProperty("id").GetString() == itemId)
                        return item;
                }
            }
        }
        throw new InvalidOperationException("item not found in snapshot: " + groupId + "/" + itemId);
    }

    public void Dispose()
    {
        Runtime.Dispose();
        if (!DeleteOnDispose)
            return;
        try
        {
            Directory.Delete(StateDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
