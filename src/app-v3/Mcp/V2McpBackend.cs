using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Services;

namespace WinControlBar.App.Mcp;

/// <summary>
/// v4 P1 read-only backend. Only three no-argument wcb_* tools exist. Outputs
/// are explicit whitelisted DTOs capped at 64 KiB by deterministic tail
/// truncation; no Python/custom-control store or draft tools are reachable.
/// </summary>
public sealed class V2McpReadBackend : IMcpToolBackend
{
    public const int MaxDtoBytes = 64 * 1024;
    private readonly V2HubClient _hub;

    public V2McpReadBackend(V2HubClient hub) { _hub = hub; }
    public string AppVersion => "11.26300.2612.2503-appv4";

    private static string StateName(V2HubViewState s) => s switch
    {
        V2HubViewState.Ok => "ok", V2HubViewState.NoDiscovery => "no_discovery",
        V2HubViewState.InvalidDiscovery => "invalid_discovery", V2HubViewState.Unavailable => "unavailable",
        V2HubViewState.Unauthorized => "unauthorized", V2HubViewState.Incompatible => "incompatible", _ => "unknown"
    };
    private static McpToolOutcome Err(string code) => new(new JsonObject { ["error"] = new JsonObject { ["code"] = code } }, true, code);
    private static int Bytes(JsonNode n) => Encoding.UTF8.GetByteCount(n.ToJsonString());

    public async Task<McpToolOutcome> InvokeAsync(string tool, JsonElement arguments, CancellationToken ct)
    {
        switch (tool)
        {
            case "wcb_status":
            {
                var res = await _hub.FetchAsync(ct);
                var hub = new JsonObject { ["state"] = StateName(res.State) };
                if (res.ErrorCode != null) hub["errorCode"] = res.ErrorCode;
                if (res.IsOk && res.Snapshot != null)
                {
                    var s = res.Snapshot;
                    hub["hookConnected"] = s.HookConnected;
                    hub["catalogAvailable"] = s.Catalog.Available;
                    hub["catalogVersion"] = s.Catalog.Version;
                    hub["catalogHash"] = s.Catalog.Hash;
                    hub["leaseTtlSec"] = s.LeaseTtlSec;
                }
                return new(new JsonObject
                {
                    ["schemaVersion"] = 1, ["appVersion"] = AppVersion,
                    ["mcp"] = new JsonObject { ["enabled"] = true, ["level"] = "read_only" },
                    ["hub"] = hub
                }, false, "wcb_status_ok");
            }
            case "wcb_catalog_describe":
            {
                var res = await _hub.FetchCatalogAsync(ct);
                if (res.State != V2HubViewState.Ok || res.Document == null)
                    return Err("catalog_" + StateName(res.State));
                return new(ProjectCatalog(res.Document.Value), false, "wcb_catalog_describe_ok");
            }
            case "wcb_snapshot_read":
            {
                var res = await _hub.FetchAsync(ct);
                if (!res.IsOk || res.Snapshot == null) return Err("snapshot_" + StateName(res.State));
                return new(ProjectSnapshot(res.Snapshot), false, "wcb_snapshot_read_ok");
            }
            default: return Err("unknown_tool");
        }
    }

    private static JsonNode? ProjectLength(JsonElement p)
    {
        if (!p.TryGetProperty("length", out var l) || l.ValueKind != JsonValueKind.Object) return null;
        var o = new JsonObject();
        if (l.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.String) o["default"] = d.GetString();
        if (l.TryGetProperty("min", out var mn) && mn.ValueKind == JsonValueKind.Number && mn.TryGetDouble(out var md)) o["min"] = md;
        if (l.TryGetProperty("max", out var mx) && mx.ValueKind == JsonValueKind.Number && mx.TryGetDouble(out var xd)) o["max"] = xd;
        if (l.TryGetProperty("allowFixed", out var af) && af.ValueKind is JsonValueKind.True or JsonValueKind.False) o["allowFixed"] = af.GetBoolean();
        return o;
    }

    internal static JsonObject ProjectCatalog(JsonElement doc)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = doc.TryGetProperty("schemaVersion", out var sv) && sv.TryGetInt32(out var svi) ? svi : 0,
            ["catalogVersion"] = doc.TryGetProperty("catalogVersion", out var cv) && cv.ValueKind == JsonValueKind.String ? cv.GetString() : null,
            ["catalogHash"] = doc.TryGetProperty("catalogHash", out var ch) && ch.ValueKind == JsonValueKind.String ? ch.GetString() : null,
            ["primitives"] = new JsonArray(), ["templates"] = new JsonArray(), ["truncated"] = false
        };
        if (doc.TryGetProperty("primitives", out var ps) && ps.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in ps.EnumerateObject())
            {
                var item = new JsonObject { ["id"] = p.Name };
                if (p.Value.ValueKind == JsonValueKind.Object)
                {
                    if (p.Value.TryGetProperty("kernel", out var k) && k.ValueKind == JsonValueKind.String) item["kernel"] = k.GetString();
                    var len = ProjectLength(p.Value);
                    if (len != null) item["length"] = len;
                }
                ((JsonArray)root["primitives"]!).Add(item);
            }
        }
        if (doc.TryGetProperty("templates", out var ts) && ts.ValueKind == JsonValueKind.Object)
        {
            foreach (var t in ts.EnumerateObject())
            {
                var item = new JsonObject { ["id"] = t.Name };
                if (t.Value.ValueKind == JsonValueKind.Object)
                {
                    if (t.Value.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String) item["kind"] = k.GetString();
                    if (t.Value.TryGetProperty("row", out var row) && row.ValueKind == JsonValueKind.Array)
                    {
                        var arr = new JsonArray();
                        foreach (var s in row.EnumerateArray())
                        {
                            if (s.ValueKind != JsonValueKind.Object) continue;
                            var slot = new JsonObject();
                            if (s.TryGetProperty("slot", out var a) && a.ValueKind == JsonValueKind.String) slot["slot"] = a.GetString();
                            if (s.TryGetProperty("primitive", out var b) && b.ValueKind == JsonValueKind.String) slot["primitive"] = b.GetString();
                            if (s.TryGetProperty("required", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False) slot["required"] = c.GetBoolean();
                            if (s.TryGetProperty("length", out var d) && d.ValueKind == JsonValueKind.String) slot["length"] = d.GetString();
                            arr.Add(slot);
                        }
                        item["row"] = arr;
                    }
                    if (t.Value.TryGetProperty("allowed", out var al) && al.ValueKind == JsonValueKind.Array)
                    {
                        var arr = new JsonArray();
                        foreach (var a in al.EnumerateArray()) if (a.ValueKind == JsonValueKind.String) arr.Add(a.GetString());
                        item["allowed"] = arr;
                    }
                    if (t.Value.TryGetProperty("limits", out var lim) && lim.ValueKind == JsonValueKind.Object)
                    {
                        var lo = new JsonObject();
                        foreach (var key in new[] { "minItems", "maxItems", "maxSlider", "maxButtons" })
                            if (lim.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var iv)) lo[key] = iv;
                        item["limits"] = lo;
                    }
                }
                ((JsonArray)root["templates"]!).Add(item);
            }
        }
        TrimCatalog(root);
        return root;
    }

    private static void TrimCatalog(JsonObject root)
    {
        var t = (JsonArray)root["templates"]!; var p = (JsonArray)root["primitives"]!;
        while (Bytes(root) > MaxDtoBytes)
        {
            root["truncated"] = true;
            if (t.Count > 0) t.RemoveAt(t.Count - 1);
            else if (p.Count > 0) p.RemoveAt(p.Count - 1);
            else break;
        }
    }

    internal static JsonObject ProjectSnapshot(V2AppSnapshotView s)
    {
        var root = new JsonObject
        {
            ["schemaVersion"] = 1, ["seq"] = s.Seq, ["capturedAt"] = s.CapturedAt, ["hookConnected"] = s.HookConnected,
            ["catalog"] = new JsonObject { ["available"] = s.Catalog.Available, ["version"] = s.Catalog.Version, ["hash"] = s.Catalog.Hash },
            ["leaseTtlSec"] = s.LeaseTtlSec, ["providers"] = new JsonArray(), ["rows"] = new JsonArray(), ["tiles"] = new JsonArray(),
            ["truncated"] = s.Truncated
        };
        var pa = (JsonArray)root["providers"]!; var ra = (JsonArray)root["rows"]!; var ta = (JsonArray)root["tiles"]!;
        foreach (var p in s.Providers) pa.Add(new JsonObject { ["provider"] = p.Provider, ["title"] = p.Title, ["online"] = p.Online });
        foreach (var r in s.Rows)
        {
            var items = new JsonArray();
            foreach (var i in r.Items)
            {
                var props = new JsonObject();
                if (i.Props != null)
                    foreach (var kv in i.Props)
                    {
                        if (props.Count >= 32) break;
                        try { props[kv.Key] = JsonNode.Parse(kv.Value.GetRawText()); } catch { }
                    }
                items.Add(new JsonObject { ["slot"] = i.Slot, ["primitive"] = i.Primitive, ["props"] = props });
            }
            ra.Add(new JsonObject { ["provider"] = r.Provider, ["title"] = r.Title, ["online"] = r.Online, ["id"] = r.Id, ["template"] = r.Template, ["items"] = items });
        }
        foreach (var t in s.Tiles) ta.Add(new JsonObject { ["provider"] = t.Provider, ["title"] = t.Title, ["online"] = t.Online, ["id"] = t.Id, ["kind"] = t.Kind, ["glyph"] = t.Glyph, ["active"] = t.Active });
        while (Bytes(root) > MaxDtoBytes)
        {
            root["truncated"] = true;
            if (ta.Count > 0) { ta.RemoveAt(ta.Count - 1); continue; }
            if (ra.Count > 0)
            {
                if (ra[^1] is JsonObject last && last["items"] is JsonArray its && its.Count > 1) its.RemoveAt(its.Count - 1);
                else ra.RemoveAt(ra.Count - 1);
                continue;
            }
            if (pa.Count > 0) { pa.RemoveAt(pa.Count - 1); continue; }
            break;
        }
        return root;
    }
}
