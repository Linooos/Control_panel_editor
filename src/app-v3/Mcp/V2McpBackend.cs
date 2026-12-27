using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Text.Json.Nodes;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Mcp;

/// <summary>
/// v4 MCP backend. Read-only tools return explicit whitelisted DTOs capped at
/// 64 KiB by deterministic tail truncation. When a ControlGroupDraftStore is
/// injected, the six declarative control_group_draft_* tools map onto that
/// store only; no approval, install, execution, launch, stop, backend binding
/// or device tool exists. Draft errors are closed to code/path/validation
/// codes so absolute paths and secrets never cross the MCP boundary.
/// </summary>
public sealed class V2McpReadBackend : IMcpToolBackend
{
    public const int MaxDtoBytes = 64 * 1024;
    private readonly V2HubClient _hub;
    private ControlGroupDraftStore? _draftStore;

    public V2McpReadBackend(V2HubClient hub, ControlGroupDraftStore? draftStore = null)
    {
        _hub = hub;
        _draftStore = draftStore;
    }

    /// <summary>
    /// Lazily attached draft store. The runtime sets this only after an explicit
    /// current-session Draft permission gesture and clears it on disable/Stop.
    /// While null, every control_group_draft_* tool is unknown.
    /// </summary>
    public ControlGroupDraftStore? DraftStore
    {
        get => Volatile.Read(ref _draftStore);
        set => Volatile.Write(ref _draftStore, value);
    }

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
        if (ControlGroupDraftTools.IsDraftTool(tool))
        {
            // Snapshot the lazily attached store once per call: null means the
            // operator has not granted (or has revoked) Draft permission.
            var store = DraftStore;
            if (store == null) return Err("unknown_tool");
            if (!ControlGroupDraftTools.TryValidateArguments(tool, arguments, out var argCode, out var argPath))
                return DraftError(argCode, argPath);
            return InvokeDraft(tool, arguments, ct, store);
        }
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

    // ---------- v4 P4 declarative control-group draft tools ----------

    private static string? SafeCodeOrNull(string? code)
    {
        if (string.IsNullOrEmpty(code) || code.Length > 64 || code[0] < 'a' || code[0] > 'z')
            return null;
        foreach (char c in code)
        {
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-'))
                return null;
        }
        return code;
    }

    private static string? SafePath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 512 || path[0] != '$')
            return null;
        foreach (char c in path)
        {
            if (char.IsControl(c))
                return null;
        }
        return path;
    }

    private static McpToolOutcome DraftError(
        string code,
        string? path = null,
        string? validationCode = null,
        string? validationPath = null)
    {
        string safeCode = SafeCodeOrNull(code) ?? "internal_error";
        var error = new JsonObject { ["code"] = safeCode };
        string? safePath = SafePath(path);
        if (safePath != null) error["path"] = safePath;
        string? safeValidationCode = SafeCodeOrNull(validationCode);
        if (safeValidationCode != null) error["validationCode"] = safeValidationCode;
        string? safeValidationPath = SafePath(validationPath);
        if (safeValidationPath != null) error["validationPath"] = safeValidationPath;
        string text = safeValidationCode == null ? safeCode : safeCode + ":" + safeValidationCode;
        return new McpToolOutcome(new JsonObject { ["error"] = error }, true, text);
    }

    private static McpToolOutcome DraftOk(ControlDraftRecord record, string text)
        => new(new JsonObject { ["draft"] = DraftNode(record) }, false, text);

    /// <summary>
    /// Closed list summary: never includes the envelope or its items. The
    /// optional validation member is present only once validation has run.
    /// </summary>
    private static JsonObject DraftSummaryNode(ControlDraftRecord record)
    {
        var node = new JsonObject
        {
            ["id"] = record.Envelope.Id,
            ["title"] = record.Envelope.Title,
            ["template"] = record.Envelope.Template,
            ["baseSha256"] = record.BaseSha256,
            ["status"] = record.Status
        };
        if (record.Validation is not null)
            node["validation"] = ValidationNode(record.Validation);
        node["updatedAt"] = record.UpdatedAt.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        return node;
    }

    private static JsonObject DraftNode(ControlDraftRecord record) => new()
    {
        ["envelope"] = EnvelopeNode(record.Envelope),
        ["baseSha256"] = record.BaseSha256,
        ["status"] = record.Status,
        ["validation"] = record.Validation is null ? null : ValidationNode(record.Validation),
        ["updatedAt"] = record.UpdatedAt.ToUniversalTime().UtcDateTime.ToString("O", CultureInfo.InvariantCulture)
    };

    private static JsonObject ValidationNode(ControlDraftValidation validation)
    {
        if (validation.Ok) return new JsonObject { ["ok"] = true };
        var node = new JsonObject { ["ok"] = false };
        if (validation.Code != null) node["code"] = validation.Code;
        if (validation.Path != null) node["path"] = validation.Path;
        return node;
    }

    private static JsonObject EnvelopeNode(ControlDraftEnvelope envelope)
    {
        var items = new JsonArray();
        foreach (var item in envelope.Items)
        {
            items.Add(new JsonObject
            {
                ["id"] = item.Id,
                ["slot"] = item.Slot,
                ["kind"] = item.Kind,
                ["props"] = PropsNode(item.Props)
            });
        }
        return new JsonObject
        {
            ["draftSchemaVersion"] = envelope.DraftSchemaVersion,
            ["id"] = envelope.Id,
            ["title"] = envelope.Title,
            ["template"] = envelope.Template,
            ["items"] = items
        };
    }

    private static JsonObject PropsNode(ControlPropsV4 p)
    {
        var node = new JsonObject();
        AddBool(node, "visible", p.Visible);
        AddBool(node, "enabled", p.Enabled);
        AddBool(node, "busy", p.Busy);
        AddString(node, "automationName", p.AutomationName);
        AddString(node, "status", p.Status);
        AddString(node, "statusText", p.StatusText);
        AddString(node, "errorCode", p.ErrorCode);
        AddString(node, "variant", p.Variant);
        AddString(node, "glyph", p.Glyph);
        AddString(node, "label", p.Label);
        AddBool(node, "checked", p.Checked);
        AddString(node, "moreGlyph", p.MoreGlyph);
        AddBool(node, "moreEnabled", p.MoreEnabled);
        AddString(node, "size", p.Size);
        AddString(node, "tone", p.Tone);
        AddString(node, "text", p.Text);
        AddString(node, "typography", p.Typography);
        if (p.MaxLines.HasValue) node["maxLines"] = p.MaxLines.Value;
        if (p.Min.HasValue) node["min"] = p.Min.Value;
        if (p.Max.HasValue) node["max"] = p.Max.Value;
        if (p.Step.HasValue) node["step"] = p.Step.Value;
        if (p.Value.HasValue) node["value"] = p.Value.Value;
        AddString(node, "unit", p.Unit);
        AddBool(node, "showValue", p.ShowValue);
        AddString(node, "mode", p.Mode);
        if (p.Width.HasValue) node["width"] = p.Width.Value;
        AddBool(node, "grow", p.Grow);
        return node;
    }

    private static void AddBool(JsonObject node, string name, bool? value)
    {
        if (value.HasValue) node[name] = value.Value;
    }

    private static void AddString(JsonObject node, string name, string? value)
    {
        if (value != null) node[name] = value;
    }

    private static string GetString(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object &&
           arguments.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : "";

    private static string? TryGetString(JsonElement arguments, string name)
        => arguments.ValueKind == JsonValueKind.Object &&
           arguments.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static byte[]? ReadEnvelopeBytes(JsonElement arguments, out McpToolOutcome? error)
    {
        error = null;
        if (arguments.ValueKind != JsonValueKind.Object ||
            !arguments.TryGetProperty("envelope", out var envelope) ||
            envelope.ValueKind != JsonValueKind.Object)
        {
            error = DraftError("invalid_argument", "$.envelope");
            return null;
        }
        string raw = envelope.GetRawText();
        if (Encoding.UTF8.GetByteCount(raw) > ControlGroupDraftStore.MaxEnvelopeBytes)
        {
            error = DraftError("invalid_draft", "$", "draft_too_large", "$");
            return null;
        }
        return Encoding.UTF8.GetBytes(raw);
    }

    private McpToolOutcome InvokeDraft(string tool, JsonElement arguments, CancellationToken ct, ControlGroupDraftStore store)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            switch (tool)
            {
                case ControlGroupDraftTools.ListTool:
                {
                    var drafts = new JsonArray();
                    foreach (var record in store.ListDrafts())
                        drafts.Add(DraftSummaryNode(record));
                    return new McpToolOutcome(new JsonObject { ["drafts"] = drafts }, false, "control_group_draft_list_ok");
                }
                case ControlGroupDraftTools.ReadTool:
                {
                    return DraftOk(store.ReadDraft(GetString(arguments, "id")), "control_group_draft_read_ok");
                }
                case ControlGroupDraftTools.CreateTool:
                {
                    byte[]? envelope = ReadEnvelopeBytes(arguments, out var sizeError);
                    if (sizeError != null) return sizeError;
                    return DraftOk(store.CreateDraft(envelope!), "control_group_draft_create_ok");
                }
                case ControlGroupDraftTools.UpdateTool:
                {
                    byte[]? envelope = ReadEnvelopeBytes(arguments, out var sizeError);
                    if (sizeError != null) return sizeError;
                    return DraftOk(
                        store.UpdateDraft(GetString(arguments, "id"), envelope!, GetString(arguments, "baseSha256")),
                        "control_group_draft_update_ok");
                }
                case ControlGroupDraftTools.ValidateTool:
                {
                    string id = GetString(arguments, "id");
                    var validation = store.ValidateDraft(id, TryGetString(arguments, "baseSha256"));
                    JsonObject draft;
                    if (validation.Ok)
                    {
                        draft = DraftNode(store.ReadDraft(id));
                    }
                    else
                    {
                        // A stored envelope that fails validation is not readable as a record.
                        draft = new JsonObject { ["validation"] = ValidationNode(validation) };
                    }
                    return new McpToolOutcome(new JsonObject { ["draft"] = draft }, false, "control_group_draft_validate_ok");
                }
                case ControlGroupDraftTools.RequestReviewTool:
                {
                    return DraftOk(
                        store.RequestReview(GetString(arguments, "id"), GetString(arguments, "baseSha256")),
                        "control_group_draft_request_review_ok");
                }
                default:
                    return Err("unknown_tool");
            }
        }
        catch (ControlDraftStoreException ex)
        {
            return DraftError(ex.Code, ex.Path, ex.ValidationCode, ex.ValidationPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return DraftError("internal_error");
        }
    }
}
