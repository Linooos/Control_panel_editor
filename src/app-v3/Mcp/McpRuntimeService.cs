using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using WinControlBar.App.Services;

namespace WinControlBar.App.Mcp;

/// <summary>
/// App-owned MCP runtime. Always starts disabled and read-only. Enabling must
/// be an explicit current-session operator gesture; no persisted enabled state
/// exists. Never logs or exposes the raw token except the explicit clipboard
/// copy path requested by the operator.
/// </summary>
public sealed class McpRuntimeService
{
    public const int DefaultPort = 47893;
    private readonly object _gate = new();
    private readonly string _secretPath;
    private readonly int _port;
    private readonly Func<bool> _elevatedCheck;
    private McpSecretStore? _store;
    private McpProtocolEngine? _engine;
    private LoopbackMcpServer? _server;
    private string _token = "";

    public event Action? StateChanged;

    public McpRuntimeService(string? secretPath = null, int port = DefaultPort, Func<bool>? elevatedCheck = null)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _secretPath = secretPath ?? Path.Combine(
            local,
            "WinControlBar", "v3", "mcp-secret.json");
        _port = port;
        _elevatedCheck = elevatedCheck ?? IsProcessElevated;
    }

    public bool IsRunning { get { lock (_gate) return _server?.IsRunning == true; } }
    public int Port { get { lock (_gate) return _server?.IsRunning == true ? _server.Port : 0; } }
    public string? Endpoint { get { lock (_gate) return _server?.IsRunning == true ? _server.Endpoint : null; } }
    public McpAccessLevel AccessLevel { get { lock (_gate) return _engine?.Level ?? McpAccessLevel.ReadOnly; } }
    public string? LastErrorCode { get; private set; }
    public string TokenFingerprint { get { lock (_gate) return _engine?.TokenFingerprint ?? ""; } }

    public string SecretPath => _secretPath;

    public static bool IsProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return true; } // fail closed
    }

    public bool Start()
    {
        lock (_gate)
        {
            LastErrorCode = null;
            if (_server?.IsRunning == true) return true;
            if (_elevatedCheck())
            {
                LastErrorCode = "elevated_app_refused";
                return false;
            }
            _store = new McpSecretStore(_secretPath);
            string token;
            string code;
            if (!_store.TryLoad(out token, out code))
            {
                if (!_store.TryRotate(out token, out code))
                {
                    LastErrorCode = code;
                    return false;
                }
            }
            var backend = new V2McpReadBackend(new V2HubClient());
            var engine = new McpProtocolEngine(token, backend, McpAccessLevel.ReadOnly);
            var server = new LoopbackMcpServer(engine, _port);
            try { server.Start(); }
            catch (SocketException)
            {
                LastErrorCode = "port_unavailable";
                try { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                return false;
            }
            catch
            {
                LastErrorCode = "server_start_failed";
                try { server.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
                return false;
            }
            _engine = engine;
            _server = server;
            _token = token;
        }
        StateChanged?.Invoke();
        return true;
    }

    public async Task StopAsync()
    {
        LoopbackMcpServer? server;
        lock (_gate)
        {
            server = _server;
            _server = null;
            _engine = null;
            _token = "";
        }
        if (server != null) await server.DisposeAsync();
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
    }

    public bool TryRotateToken(out string errorCode)
    {
        errorCode = "";
        bool changed = false;
        lock (_gate)
        {
            var store = _store ?? new McpSecretStore(_secretPath);
            _store = store;
            if (!store.TryRotate(out var next, out errorCode)) return false;
            if (_engine != null && _server?.IsRunning == true)
            {
                _engine.RotateToken(next);
                _token = next;
            }
            changed = true;
        }
        if (changed) StateChanged?.Invoke();
        return true;
    }

    /// <summary>Explicit operator copy path. Callers must never log the result.</summary>
    public bool TryCopyToken(out string token)
    {
        lock (_gate)
        {
            if (_server?.IsRunning == true && _token.Length == 64)
            {
                token = _token;
                return true;
            }
        }
        token = "";
        return false;
    }

    public string? BuildClientConfigJson(bool includeToken)
    {
        lock (_gate)
        {
            if (_server?.IsRunning != true) return null;
            string auth = includeToken && _token.Length == 64 ? _token : "<redacted-token>";
            var root = new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["wincontrolbar"] = new JsonObject
                    {
                        ["type"] = "http",
                        ["url"] = _server.Endpoint,
                        ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + auth }
                    }
                }
            };
            return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
    }

    public IReadOnlyList<McpAuditEntry> Audit()
    {
        lock (_gate) return _engine?.SnapshotAudit() ?? Array.Empty<McpAuditEntry>();
    }

    public IReadOnlyList<McpToolDefinition> Tools()
    {
        lock (_gate) return _engine?.ListTools(_engine.Level) ?? Array.Empty<McpToolDefinition>();
    }

}
