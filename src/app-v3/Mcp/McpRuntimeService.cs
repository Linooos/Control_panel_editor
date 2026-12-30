using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using WinControlBar.App.Drafting;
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
    private readonly string? _draftRoot;
    private readonly string? _proposalStorePath;
    private McpSecretStore? _store;
    private McpProtocolEngine? _engine;
    private V2McpReadBackend? _backend;
    private LoopbackMcpServer? _server;
    private string _token = "";

    public event Action? StateChanged;

    public McpRuntimeService(
        string? secretPath = null,
        int port = DefaultPort,
        Func<bool>? elevatedCheck = null,
        string? draftRoot = null)
        : this(secretPath, port, elevatedCheck, draftRoot, null)
    {
    }

    public McpRuntimeService(
        string? secretPath,
        int port,
        Func<bool>? elevatedCheck,
        string? draftRoot,
        string? proposalStorePath = null)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _secretPath = secretPath ?? Path.Combine(
            local,
            "WinControlBar", "v3", "mcp-secret.json");
        _port = port;
        _elevatedCheck = elevatedCheck ?? IsProcessElevated;
        _draftRoot = draftRoot;
        _proposalStorePath = proposalStorePath;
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
            // Read-only start has no draft-store side effect: the store is
            // constructed lazily only when the operator enables Draft below.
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
            _backend = backend;
            _server = server;
            _token = token;
        }
        StateChanged?.Invoke();
        return true;
    }

    public async Task StopAsync()
    {
        LoopbackMcpServer? server;
        McpProtocolEngine? engine;
        V2McpReadBackend? backend;
        lock (_gate)
        {
            server = _server;
            engine = _engine;
            backend = _backend;
            _server = null;
            _engine = null;
            _backend = null;
            _token = "";
        }
        try { engine?.SetAccessLevel(McpAccessLevel.ReadOnly); } catch { }
        if (backend != null)
        {
            backend.ProposalStore = null;
            backend.DraftStore = null;
        }
        if (server != null) await server.DisposeAsync();
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        try { StopAsync().GetAwaiter().GetResult(); } catch { }
    }

    /// <summary>
    /// Explicit current-session operator permission to expose the six
    /// declarative control_group_draft_* tools. Drafts never carry approval,
    /// install, execution, backend-binding or device authority. Permission is
    /// memory-only: Stop and restart always return to read-only. The draft
    /// store root is created lazily here on first enable, never by Start in
    /// read-only mode. If the store cannot be constructed the service stays
    /// read-only, keeps listening, and returns false with LastErrorCode.
    /// Disabling clears the backend's store reference; Stop also resets it.
    /// </summary>
    public bool SetDraftAuthoringEnabled(bool enabled)
    {
        bool changed = false;
        lock (_gate)
        {
            if (_server?.IsRunning != true || _engine == null || _backend == null) return false;
            if (!enabled)
            {
                changed = _engine.Level != McpAccessLevel.ReadOnly;
                if (changed) _engine.SetAccessLevel(McpAccessLevel.ReadOnly);
                _backend.ProposalStore = null;
                _backend.DraftStore = null;
            }
            else if (_engine.Level != McpAccessLevel.Draft)
            {
                ControlGroupDraftStore store;
                try
                {
                    store = new ControlGroupDraftStore(_draftRoot ?? ControlGroupDraftStore.DefaultRoot);
                }
                catch
                {
                    LastErrorCode = "draft_store_unavailable";
                    return false;
                }
                ProviderBackendProposalStore proposalStore;
                try
                {
                    proposalStore = new ProviderBackendProposalStore(_proposalStorePath);
                }
                catch
                {
                    LastErrorCode = "proposal_store_unavailable";
                    return false;
                }
                _backend.DraftStore = store;
                _backend.ProposalStore = proposalStore;
                _engine.SetAccessLevel(McpAccessLevel.Draft);
                LastErrorCode = null;
                changed = true;
            }
        }
        if (changed) StateChanged?.Invoke();
        return true;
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
