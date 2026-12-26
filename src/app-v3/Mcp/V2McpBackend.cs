using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Controls;
using WinControlBar.App.Services;

namespace WinControlBar.App.Mcp;

/// <summary>
/// Read-only MCP tool backend. Uses the same V2HubClient readToken projection
/// as the App; never sends the write token or returns discovery/debug payloads.
/// Draft authoring tools are intentionally absent until M2 gates pass.
/// </summary>
public sealed class V2McpReadBackend : IMcpToolBackend
{
    private readonly V2HubClient _hub;
    private readonly Func<McpAccessLevel> _level;
    private readonly CustomControlStore? _controls;

    public V2McpReadBackend(V2HubClient hub, Func<McpAccessLevel> level, CustomControlStore? controls = null)
    {
        _hub = hub;
        _level = level;
        _controls = controls;
    }

    public string AppVersion => "11.26300.2612.2503-appv3";

    private static string StateName(V2HubViewState s) => s switch
    {
        V2HubViewState.Ok => "ok",
        V2HubViewState.NoDiscovery => "no_discovery",
        V2HubViewState.InvalidDiscovery => "invalid_discovery",
        V2HubViewState.Unavailable => "unavailable",
        V2HubViewState.Unauthorized => "unauthorized",
        V2HubViewState.Incompatible => "incompatible",
        _ => "unknown"
    };

    private static McpToolOutcome ToolError(string code) => new(
        new JsonObject { ["error"] = new JsonObject { ["code"] = code } }, true, code);

    private static string? OptString(JsonElement a, string name, bool required = false)
    {
        if (!a.TryGetProperty(name, out var v)) { if (required) throw new ControlStoreException("invalid_" + name); return null; }
        if (v.ValueKind != JsonValueKind.String) throw new ControlStoreException("invalid_" + name);
        return v.GetString()!;
    }

    private static JsonObject DraftNode(ControlDraftInfo d)
    {
        var files = new JsonArray();
        foreach (var f in d.Files) files.Add(new JsonObject { ["slot"] = f.Slot, ["name"] = f.Name, ["size"] = f.Size, ["sha256"] = f.Sha256 });
        var o = new JsonObject
        {
            ["id"] = d.Id, ["revision"] = d.Revision, ["state"] = d.State, ["baseSha256"] = d.BaseSha256,
            ["files"] = files
        };
        if (d.ValidationOk != null) o["validation"] = new JsonObject { ["ok"] = d.ValidationOk, ["code"] = d.ValidationCode, ["syntaxCheck"] = d.SyntaxCheck };
        return o;
    }

    private McpToolOutcome InvokeDraft(string tool, JsonElement a)
    {
        if (_controls == null) return ToolError("control_store_not_configured");
        try
        {
            switch (tool)
            {
                case "custom_control_list":
                {
                    var arr = new JsonArray();
                    foreach (var d in _controls.ListDrafts()) arr.Add(DraftNode(d));
                    return new McpToolOutcome(new JsonObject { ["controls"] = arr }, false, "custom_control_list_ok");
                }
                case "custom_control_read":
                {
                    string id = OptString(a, "id", true)!;
                    string? slot = OptString(a, "slot");
                    var (info, text) = _controls.Read(id, slot);
                    var root = new JsonObject { ["control"] = DraftNode(info), ["slot"] = slot };
                    if (slot != null) root["content"] = text;
                    return new McpToolOutcome(root, false, "custom_control_read_ok");
                }
                case "custom_control_create":
                {
                    var info = _controls.Create(OptString(a, "id", true)!, OptString(a, "name", true)!,
                        OptString(a, "description"), OptString(a, "iconGlyph"));
                    return new McpToolOutcome(DraftNode(info), false, "custom_control_draft_created");
                }
                case "custom_control_update_file":
                {
                    var info = _controls.UpdateFile(OptString(a, "id", true)!, OptString(a, "slot", true)!,
                        OptString(a, "content", true)!, OptString(a, "baseSha256", true)!);
                    return new McpToolOutcome(DraftNode(info), false, "custom_control_file_updated");
                }
                case "custom_control_validate":
                {
                    var info = _controls.Validate(OptString(a, "id", true)!, OptString(a, "baseSha256", true)!);
                    return new McpToolOutcome(DraftNode(info), false, "custom_control_validation_recorded");
                }
                case "custom_control_request_review":
                {
                    var info = _controls.RequestReview(OptString(a, "id", true)!, OptString(a, "baseSha256", true)!);
                    return new McpToolOutcome(DraftNode(info), false, "custom_control_ready_for_review");
                }
            }
        }
        catch (ControlStoreException ex)
        {
            return ToolError(ex.Code);
        }
        return ToolError("unknown_tool");
    }

    public async Task<McpToolOutcome> InvokeAsync(string tool, JsonElement arguments, CancellationToken ct)
    {
        switch (tool)
        {
            case "wcb_status":
            {
                var res = await _hub.FetchAsync(ct);
                var hub = new JsonObject
                {
                    ["state"] = StateName(res.State),
                    ["apiVersion"] = "2",
                    ["protocol"] = "2"
                };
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
                var root = new JsonObject
                {
                    ["schemaVersion"] = 1,
                    ["appVersion"] = AppVersion,
                    ["mcp"] = new JsonObject { ["enabled"] = true, ["level"] = _level() == McpAccessLevel.ReadOnly ? "read_only" : "draft" },
                    ["hub"] = hub
                };
                return new McpToolOutcome(root, false, "wcb_status_ok");
            }
            case "wcb_catalog_describe":
            {
                var res = await _hub.FetchCatalogAsync(ct);
                if (res.State != V2HubViewState.Ok || res.Document == null)
                    return ToolError("catalog_" + StateName(res.State) + (res.ErrorCode != null ? ":" + res.ErrorCode : ""));
                var node = JsonNode.Parse(res.Document.Value.GetRawText())!;
                return new McpToolOutcome(node, false, "wcb_catalog_describe_ok");
            }
            case "wcb_snapshot_read":
            {
                var res = await _hub.FetchAsync(ct);
                if (!res.IsOk || res.Snapshot == null)
                    return ToolError("snapshot_" + StateName(res.State) + (res.ErrorCode != null ? ":" + res.ErrorCode : ""));
                var json = JsonSerializer.Serialize(res.Snapshot);
                return new McpToolOutcome(JsonNode.Parse(json)!, false, "wcb_snapshot_read_ok");
            }
            case "custom_control_list":
            case "custom_control_read":
            case "custom_control_create":
            case "custom_control_update_file":
            case "custom_control_validate":
            case "custom_control_request_review":
                return InvokeDraft(tool, arguments);
            default:
                return ToolError("unknown_tool");
        }
    }
}
