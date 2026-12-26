using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinControlBar.App.Mcp;

public enum McpAccessLevel
{
    ReadOnly = 0,
    Draft = 1
}

public sealed record McpToolDefinition(string Name, string Description);

public sealed record McpToolOutcome(JsonNode StructuredContent, bool IsError, string Text);

public interface IMcpToolBackend
{
    string AppVersion { get; }
    Task<McpToolOutcome> InvokeAsync(string tool, JsonElement arguments, CancellationToken ct);
}

public sealed record McpAuditEntry(DateTimeOffset At, string Tool, string ResultCode, long ElapsedMs, string TokenFingerprint);

/// <summary>
/// MCP 2025-06-18 JSON-response subset. Transport-neutral processing with
/// in-memory stateful sessions. Transport must enforce loopback bind, Host and
/// Origin before handing a bounded body to this engine.
/// </summary>
public sealed class McpProtocolEngine
{
    public const string SupportedRevision = "2025-06-18";
    private const int MaxSessions = 16;
    private const int AuditCapacity = 200;
    private readonly object _gate = new();
    private readonly IMcpToolBackend _backend;
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Queue<McpAuditEntry> _audit = new();
    private string _token;
    private int _tokenGeneration;
    private McpAccessLevel _level;

    private sealed class Session
    {
        public string Id = "";
        public string Protocol = SupportedRevision;
        public bool Initialized;
        public int TokenGeneration;
        public long LastUsedTicks;
    }

    public McpProtocolEngine(string token, IMcpToolBackend backend, McpAccessLevel level = McpAccessLevel.ReadOnly)
    {
        if (string.IsNullOrEmpty(token)) throw new ArgumentException("token required", nameof(token));
        _token = token;
        _backend = backend;
        _level = level;
    }

    public McpAccessLevel Level
    {
        get { lock (_gate) return _level; }
    }

    public string TokenFingerprint
    {
        get
        {
            lock (_gate) return Fingerprint(_token);
        }
    }

    public void SetAccessLevel(McpAccessLevel level)
    {
        lock (_gate)
        {
            if (level != _level)
            {
                _level = level;
                _sessions.Clear();
                _tokenGeneration++;
            }
        }
    }

    public void RotateToken(string newToken)
    {
        if (string.IsNullOrEmpty(newToken)) throw new ArgumentException("token required", nameof(newToken));
        lock (_gate)
        {
            _token = newToken;
            _tokenGeneration++;
            _sessions.Clear();
        }
    }

    public void ClearSessions()
    {
        lock (_gate)
        {
            _sessions.Clear();
            _tokenGeneration++;
        }
    }

    public IReadOnlyList<McpAuditEntry> SnapshotAudit()
    {
        lock (_gate) return _audit.ToArray();
    }

    public IReadOnlyList<McpToolDefinition> ListTools(McpAccessLevel level)
    {
        var read = new[]
        {
            new McpToolDefinition("wcb_status", "Read App/Hub/catalog connection status without credentials."),
            new McpToolDefinition("wcb_catalog_describe", "Read the immutable v2 catalog document (read-only credential)."),
            new McpToolDefinition("wcb_snapshot_read", "Read the whitelisted v2 Provider row/tile projection.")
        };
        if (level == McpAccessLevel.ReadOnly) return read;
        return read.Concat(new[]
        {
            new McpToolDefinition("custom_control_list", "List staging custom-control drafts (no installed/approved actions)."),
            new McpToolDefinition("custom_control_read", "Read a staging draft and one fixed slot text."),
            new McpToolDefinition("custom_control_create", "Create a new staging draft revision; never approves or runs."),
            new McpToolDefinition("custom_control_update_file", "CAS-update a fixed staging text slot; never approves or runs."),
            new McpToolDefinition("custom_control_validate", "Validate manifest/path/quotas; never executes draft code."),
            new McpToolDefinition("custom_control_request_review", "Submit a validated staging draft for Operator review.")
        }).ToArray();
    }

    private static string Fingerprint(string token)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..8].ToLowerInvariant();
    }

    private bool Authorized(string? authorization)
    {
        if (authorization == null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(authorization));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + _token));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string Serialize(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    private static string ErrorBody(JsonNode? id, int code, string message, string? dataCode = null)
    {
        var err = new JsonObject { ["code"] = code, ["message"] = message };
        if (dataCode != null) err["data"] = new JsonObject { ["code"] = dataCode };
        return Serialize(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone() ?? null, ["error"] = err });
    }

    private void Audit(string tool, string code, long elapsed, string fp)
    {
        lock (_gate)
        {
            _audit.Enqueue(new McpAuditEntry(DateTimeOffset.UtcNow, tool, code, elapsed, fp));
            while (_audit.Count > AuditCapacity) _audit.Dequeue();
        }
    }

    public async Task<McpRpcResponse> ProcessAsync(string? authorization, string? sessionHeader, string? protocolHeader,
        string body, CancellationToken ct = default)
    {
        var started = Environment.TickCount64;
        string fp;
        lock (_gate)
        {
            if (!Authorized(authorization))
            {
                fp = Fingerprint(_token);
                Audit("http.auth", "unauthorized", Environment.TickCount64 - started, fp);
                return new McpRpcResponse(401, ErrorBody(null, -32001, "Unauthorized"));
            }
            fp = Fingerprint(_token);
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 24 });
        }
        catch (JsonException)
        {
            Audit("http.parse", "parse_error", Environment.TickCount64 - started, fp);
            return new McpRpcResponse(400, ErrorBody(null, -32700, "Parse error"));
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new McpRpcResponse(400, ErrorBody(null, -32600, "Invalid Request", "batch_or_non_object"));
            if (!root.TryGetProperty("jsonrpc", out var ver) || ver.ValueKind != JsonValueKind.String || ver.GetString() != "2.0" ||
                !root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
                return new McpRpcResponse(400, ErrorBody(null, -32600, "Invalid Request", "envelope"));
            string method = methodEl.GetString()!;
            JsonNode? id = null;
            bool hasId = root.TryGetProperty("id", out var idEl);
            if (hasId)
            {
                if (idEl.ValueKind == JsonValueKind.String) id = JsonValue.Create(idEl.GetString());
                else if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var idNum)) id = JsonValue.Create(idNum);
                else return new McpRpcResponse(400, ErrorBody(null, -32600, "Invalid Request", "id"));
            }
            JsonElement parameters = default;
            bool hasParams = root.TryGetProperty("params", out var pEl);
            if (hasParams)
            {
                if (pEl.ValueKind != JsonValueKind.Object)
                    return new McpRpcResponse(200, ErrorBody(id, -32602, "Invalid params"));
                parameters = pEl;
            }

            if (method == "initialize")
            {
                if (!hasId || sessionHeader != null)
                    return new McpRpcResponse(400, ErrorBody(id, -32600, "Invalid Request", "duplicate_or_notification_initialize"));
                if (!hasParams || !parameters.TryGetProperty("protocolVersion", out var pv) || pv.ValueKind != JsonValueKind.String)
                    return new McpRpcResponse(400, ErrorBody(id, -32602, "Invalid params", "protocolVersion"));
                string requested = pv.GetString()!;
                string negotiated = requested == SupportedRevision ? requested : SupportedRevision;
                var session = new Session
                {
                    Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(),
                    Protocol = negotiated,
                    Initialized = false,
                    TokenGeneration = _tokenGeneration,
                    LastUsedTicks = Environment.TickCount64
                };
                lock (_gate)
                {
                    if (_sessions.Count >= MaxSessions)
                    {
                        var oldest = _sessions.Values.OrderBy(s => s.LastUsedTicks).First();
                        _sessions.Remove(oldest.Id);
                    }
                    _sessions[session.Id] = session;
                }
                var result = new JsonObject
                {
                    ["protocolVersion"] = negotiated,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "wincontrolbar-v3", ["version"] = _backend.AppVersion }
                };
                Audit("initialize", "ok", Environment.TickCount64 - started, fp);
                return new McpRpcResponse(200, Serialize(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }), session.Id);
            }

            if (sessionHeader == null)
                return new McpRpcResponse(400, ErrorBody(id, -32600, "Invalid Request", "session_required"));
            Session? sess;
            lock (_gate)
            {
                if (!_sessions.TryGetValue(sessionHeader, out sess) || sess.TokenGeneration != _tokenGeneration)
                    sess = null;
                else sess.LastUsedTicks = Environment.TickCount64;
            }
            if (sess == null)
                return new McpRpcResponse(404, ErrorBody(id, -32600, "Unknown or expired session", "session_unknown"));
            if (protocolHeader == null || protocolHeader != sess.Protocol)
                return new McpRpcResponse(400, ErrorBody(id, -32600, "Invalid protocol header", "protocol_version"));

            if (!sess.Initialized)
            {
                if (method == "notifications/initialized" && !hasId)
                {
                    sess.Initialized = true;
                    Audit(method, "accepted", Environment.TickCount64 - started, fp);
                    return new McpRpcResponse(202, null);
                }
                if (method == "ping")
                {
                    if (!hasId) return new McpRpcResponse(202, null);
                    return new McpRpcResponse(200, Serialize(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() }));
                }
                return new McpRpcResponse(200, ErrorBody(id, -32002, "Server not initialized"));
            }
            if (!hasId)
            {
                Audit(method, "notification", Environment.TickCount64 - started, fp);
                return new McpRpcResponse(202, null);
            }
            if (method == "ping")
                return new McpRpcResponse(200, Serialize(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject() }));
            if (method == "tools/list")
            {
                var arr = new JsonArray();
                foreach (var t in ListTools(_level))
                {
                    arr.Add(new JsonObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["inputSchema"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject(),
                            ["additionalProperties"] = false
                        }
                    });
                }
                Audit(method, "ok", Environment.TickCount64 - started, fp);
                return new McpRpcResponse(200, Serialize(new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = new JsonObject { ["tools"] = arr }
                }));
            }
            if (method == "tools/call")
            {
                if (!hasParams || !parameters.TryGetProperty("name", out var nameEl) || nameEl.ValueKind != JsonValueKind.String)
                    return new McpRpcResponse(200, ErrorBody(id, -32602, "Invalid params", "tool_name"));
                string tool = nameEl.GetString()!;
                var allowed = ListTools(_level).Any(t => t.Name == tool);
                if (!allowed)
                    return new McpRpcResponse(200, ErrorBody(id, -32602, "Unknown tool", "unknown_tool"));
                JsonElement args = default;
                bool hasArgs = parameters.TryGetProperty("arguments", out var argsEl);
                if (hasArgs)
                {
                    if (argsEl.ValueKind != JsonValueKind.Object)
                        return new McpRpcResponse(200, ErrorBody(id, -32602, "Invalid params", "arguments"));
                    if (tool.StartsWith("wcb_", StringComparison.Ordinal) && argsEl.EnumerateObject().Any())
                        return new McpRpcResponse(200, ErrorBody(id, -32602, "Invalid params", "unexpected_argument"));
                    args = argsEl;
                }
                else args = JsonDocument.Parse("{}").RootElement.Clone();
                McpToolOutcome outcome;
                try { outcome = await _backend.InvokeAsync(tool, args, ct); }
                catch (OperationCanceledException)
                {
                    Audit(tool, "canceled", Environment.TickCount64 - started, fp);
                    return new McpRpcResponse(200, ErrorBody(id, -32603, "Internal error", "canceled"));
                }
                catch
                {
                    Audit(tool, "internal_error", Environment.TickCount64 - started, fp);
                    outcome = new McpToolOutcome(new JsonObject { ["error"] = new JsonObject { ["code"] = "internal_error" } }, true, "internal_error");
                }
                Audit(tool, outcome.IsError ? "tool_error" : "ok", Environment.TickCount64 - started, fp);
                var result = new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = outcome.Text }),
                    ["structuredContent"] = outcome.StructuredContent.DeepClone(),
                    ["isError"] = outcome.IsError
                };
                return new McpRpcResponse(200, Serialize(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }));
            }
            Audit(method, "method_not_found", Environment.TickCount64 - started, fp);
            return new McpRpcResponse(200, ErrorBody(id, -32601, "Method not found"));
        }
    }
}

public sealed record McpRpcResponse(int HttpStatus, string? Body, string? NewSessionId = null);
