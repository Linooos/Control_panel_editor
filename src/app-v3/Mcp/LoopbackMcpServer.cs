using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace WinControlBar.App.Mcp;

/// <summary>
/// Minimal bounded HTTP/1.1 JSON-response MCP endpoint on 127.0.0.1 only.
/// Uses TcpListener directly (no HttpListener URL ACL, no remote bind).
/// </summary>
public sealed class LoopbackMcpServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxBodyBytes = 256 * 1024;
    private const int MaxConnections = 64;
    private readonly McpProtocolEngine _engine;
    private readonly int _requestedPort;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private readonly SemaphoreSlim _concurrency = new(4, 4);
    private readonly ConcurrentDictionary<Task, byte> _active = new();
    private int _connectionCount;
    private readonly Queue<long> _authFailures = new();

    public LoopbackMcpServer(McpProtocolEngine engine, int port = 47893)
    {
        if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _engine = engine;
        _requestedPort = port;
    }

    public bool IsRunning { get; private set; }
    public int Port { get; private set; }
    public string Endpoint => $"http://127.0.0.1:{Port}/mcp";

    public void Start()
    {
        if (IsRunning) return;
        var listener = new TcpListener(IPAddress.Loopback, _requestedPort);
        listener.Server.ExclusiveAddressUse = true;
        listener.Start(16);
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _engine.ClearSessions();
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        if (_acceptLoop != null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { }
        }
        var pending = _active.Keys.ToArray();
        if (pending.Length > 0)
        {
            try { await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
        }
        _listener = null;
        _acceptLoop = null;
        _cts?.Dispose();
        _cts = null;
        Port = 0;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            if (Interlocked.Increment(ref _connectionCount) > MaxConnections)
            {
                Interlocked.Decrement(ref _connectionCount);
                client.Dispose();
                continue;
            }
            var task = Task.Run(() => HandleClientAsync(client, ct));
            _active[task] = 0;
            _ = task.ContinueWith(t => _active.TryRemove(t, out _), TaskScheduler.Default);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken serverCt)
    {
        using (client)
        {
            try
            {
            client.NoDelay = true;
            bool acquired = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var stream = client.GetStream();
                byte[]? headers = await ReadHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
                if (headers == null) { await SendAsync(stream, 431, null, null, null, timeout.Token); return; }
                string text = Encoding.ASCII.GetString(headers);
                int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (end < 0) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                var lines = text[..end].Split("\r\n", StringSplitOptions.None);
                if (lines.Length == 0) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (requestLine.Length != 3 || !requestLine[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
                { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                string method = requestLine[0];
                string target = requestLine[1];
                if (target.Contains('?') || target.Contains('#')) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                var headersMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool duplicateSecurityHeader = false;
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                    string name = lines[i][..colon].Trim();
                    string value = lines[i][(colon + 1)..].Trim();
                    if (headersMap.ContainsKey(name))
                    {
                        if (name is "Host" or "Origin" or "Authorization" or "Mcp-Session-Id" or "MCP-Protocol-Version" or "Content-Length" or "Transfer-Encoding")
                            duplicateSecurityHeader = true;
                        headersMap[name] = value;
                    }
                    else headersMap[name] = value;
                }
                if (duplicateSecurityHeader) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                string expectedHost = $"127.0.0.1:{Port}";
                string expectedLocal = $"localhost:{Port}";
                if (!headersMap.TryGetValue("Host", out var host) ||
                    (!string.Equals(host, expectedHost, StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(host, expectedLocal, StringComparison.OrdinalIgnoreCase)) ||
                    headersMap.ContainsKey("Origin"))
                { await SendAsync(stream, 403, null, null, null, timeout.Token); return; }
                string path = target.Split('?', 2)[0];
                if (path != "/mcp") { await SendAsync(stream, 404, null, null, null, timeout.Token); return; }
                if (method != "POST") { await SendAsync(stream, 405, null, null, null, timeout.Token); return; }
                if (headersMap.ContainsKey("Transfer-Encoding")) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                if (!headersMap.TryGetValue("Accept", out var accept) ||
                    !accept.Contains("application/json", StringComparison.OrdinalIgnoreCase) ||
                    !accept.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
                { await SendAsync(stream, 406, null, null, null, timeout.Token); return; }
                if (!headersMap.TryGetValue("Content-Type", out var ctype) ||
                    !string.Equals(ctype.Split(';', 2)[0].Trim(), "application/json", StringComparison.OrdinalIgnoreCase))
                { await SendAsync(stream, 415, null, null, null, timeout.Token); return; }
                if (!headersMap.TryGetValue("Content-Length", out var clRaw) || !int.TryParse(clRaw, out int cl) || cl < 0)
                { await SendAsync(stream, 411, null, null, null, timeout.Token); return; }
                if (cl > MaxBodyBytes) { await SendAsync(stream, 413, null, null, null, timeout.Token); return; }
                if (!await _concurrency.WaitAsync(0, timeout.Token)) { await SendAsync(stream, 429, null, null, null, timeout.Token); return; }
                acquired = true;
                byte[] bodyBytes = new byte[cl];
                int got = 0;
                while (got < cl)
                {
                    int n = await stream.ReadAsync(bodyBytes.AsMemory(got, cl - got), timeout.Token).ConfigureAwait(false);
                    if (n <= 0) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                    got += n;
                }
                string body;
                try { body = new UTF8Encoding(false, true).GetString(bodyBytes); }
                catch (DecoderFallbackException) { await SendAsync(stream, 400, null, null, null, timeout.Token); return; }
                headersMap.TryGetValue("Authorization", out var auth);
                headersMap.TryGetValue("Mcp-Session-Id", out var sid);
                headersMap.TryGetValue("MCP-Protocol-Version", out var proto);
                bool limited;
                lock (_authFailures)
                {
                    long cutoff = Environment.TickCount64 - 10000;
                    while (_authFailures.Count > 0 && _authFailures.Peek() < cutoff) _authFailures.Dequeue();
                    limited = _authFailures.Count >= 20;
                }
                if (limited) { await SendAsync(stream, 429, null, null, null, timeout.Token); return; }
                var rpc = await _engine.ProcessAsync(auth, sid, proto, body, timeout.Token).ConfigureAwait(false);
                if (rpc.HttpStatus == 401)
                {
                    lock (_authFailures) _authFailures.Enqueue(Environment.TickCount64);
                }
                await SendAsync(stream, rpc.HttpStatus, rpc.Body, rpc.NewSessionId, rpc.HttpStatus == 401 ? "Bearer" : null, timeout.Token);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
            finally { if (acquired) _concurrency.Release(); }
            }
            finally { Interlocked.Decrement(ref _connectionCount); }
        }
    }

    private static async Task<byte[]?> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        // Read exactly through the header terminator so body bytes still in the
        // socket are not discarded into this local buffer.
        byte[] buf = new byte[1];
        int tailState = 0;
        while (ms.Length < MaxHeaderBytes)
        {
            int n = await stream.ReadAsync(buf.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n <= 0) return null;
            byte b = buf[0];
            ms.WriteByte(b);
            tailState = (tailState, b) switch
            {
                (0, 13) => 1,
                (1, 10) => 2,
                (2, 13) => 3,
                (3, 10) => 4,
                (_, 13) => 1,
                _ => 0
            };
            if (tailState == 4) return ms.ToArray();
            if (ms.Length > MaxHeaderBytes) return null;
        }
        return null;
    }

    private static async Task SendAsync(NetworkStream stream, int status, string? body, string? newSession, string? wwwAuth, CancellationToken ct)
    {
        string reason = status switch
        {
            200 => "OK", 202 => "Accepted", 400 => "Bad Request", 401 => "Unauthorized",
            403 => "Forbidden", 404 => "Not Found", 405 => "Method Not Allowed", 406 => "Not Acceptable",
            411 => "Length Required", 413 => "Payload Too Large", 415 => "Unsupported Media Type",
            429 => "Too Many Requests", 431 => "Request Header Fields Too Large", 500 => "Internal Server Error",
            _ => "Error"
        };
        byte[] payload = body == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(body);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        if (body != null) sb.Append("Content-Type: application/json; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(payload.Length).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\nConnection: close\r\nX-Content-Type-Options: nosniff\r\n");
        if (newSession != null) sb.Append("Mcp-Session-Id: ").Append(newSession).Append("\r\n");
        if (wwwAuth != null) sb.Append("WWW-Authenticate: ").Append(wwwAuth).Append("\r\n");
        if (status == 405) sb.Append("Allow: POST\r\n");
        sb.Append("\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        await stream.WriteAsync(head, ct).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
