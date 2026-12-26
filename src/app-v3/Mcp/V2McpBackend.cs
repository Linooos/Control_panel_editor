using System.Text.Json;
using System.Text.Json.Nodes;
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

    public V2McpReadBackend(V2HubClient hub, Func<McpAccessLevel> level)
    {
        _hub = hub;
        _level = level;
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
            default:
                return ToolError("unknown_tool");
        }
    }
}
