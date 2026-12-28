using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal sealed class CapturedControlRequest
{
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] Body { get; init; } = Array.Empty<byte>();

    public string BodyText => Encoding.UTF8.GetString(Body);
    public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
}

internal sealed record FakeControlResponse(
    int Status,
    byte[] Body,
    string? Location = null,
    long? DeclaredContentLength = null)
{
    public static FakeControlResponse Json(int status, string json) =>
        new(status, Encoding.UTF8.GetBytes(json));

    public static FakeControlResponse Json(int status, System.Text.Json.Nodes.JsonNode json) =>
        new(status, Encoding.UTF8.GetBytes(json.ToJsonString()));
}

internal sealed class FakeControlServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<CapturedControlRequest, CancellationToken, Task<FakeControlResponse>> _handler;
    private readonly Task _acceptLoop;
    private readonly ConcurrentQueue<CapturedControlRequest> _requests = new();

    public FakeControlServer(Func<CapturedControlRequest, CancellationToken, Task<FakeControlResponse>> handler)
    {
        _handler = handler;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public CapturedControlRequest[] Requests => _requests.ToArray();

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                NetworkStream stream = client.GetStream();
                CapturedControlRequest? request = await ReadRequestAsync(stream, _cts.Token).ConfigureAwait(false);
                if (request == null) return;
                _requests.Enqueue(request);

                FakeControlResponse response;
                try
                {
                    response = await _handler(request, _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch
                {
                    response = FakeControlResponse.Json(500,
                        "{\"error\":{\"code\":\"test_handler_error\",\"message\":\"handler failed\"}}");
                }
                if (_cts.IsCancellationRequested) return;
                await WriteResponseAsync(stream, response, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Aborted client connections are expected in timeout/cancel tests.
            }
        }
    }

    private static async Task<CapturedControlRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        using var received = new MemoryStream();
        int headerEnd = -1;
        while (received.Length < 128 * 1024)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read <= 0) break;
            received.Write(buffer, 0, read);
            headerEnd = FindHeaderEnd(received.GetBuffer(), (int)received.Length);
            if (headerEnd >= 0) break;
        }
        if (headerEnd < 0) return null;

        byte[] all = received.ToArray();
        string headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0) return null;
        string[] requestLine = lines[0].Split(' ', 3);
        if (requestLine.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon > 0)
                headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }

        int contentLength = 0;
        if (headers.TryGetValue("Content-Length", out string? lengthText) &&
            int.TryParse(lengthText, out int parsed) && parsed >= 0)
        {
            contentLength = parsed;
        }
        if (contentLength > 1024 * 1024) return null;

        int bodyStart = headerEnd + 4;
        var body = new byte[contentLength];
        int copied = Math.Min(contentLength, all.Length - bodyStart);
        if (copied > 0)
            Buffer.BlockCopy(all, bodyStart, body, 0, copied);
        int offset = copied;
        while (offset < contentLength)
        {
            int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset), ct).ConfigureAwait(false);
            if (read <= 0) break;
            offset += read;
        }

        return new CapturedControlRequest
        {
            Method = requestLine[0],
            Path = requestLine[1],
            Headers = headers,
            Body = body,
        };
    }

    private static int FindHeaderEnd(byte[] data, int length)
    {
        for (int i = 0; i + 3 < length; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream, FakeControlResponse response, CancellationToken ct)
    {
        long contentLength = response.DeclaredContentLength ?? response.Body.Length;
        var builder = new StringBuilder();
        builder.Append("HTTP/1.1 ").Append(response.Status).Append(' ')
            .Append(ReasonPhrase(response.Status)).Append("\r\n");
        builder.Append("Content-Type: application/json; charset=utf-8\r\n");
        builder.Append("Content-Length: ").Append(contentLength).Append("\r\n");
        builder.Append("Cache-Control: no-store\r\n");
        builder.Append("X-Content-Type-Options: nosniff\r\n");
        if (response.Location != null)
            builder.Append("Location: ").Append(response.Location).Append("\r\n");
        builder.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(builder.ToString());
        await stream.WriteAsync(head.AsMemory(0, head.Length), ct).ConfigureAwait(false);
        if (response.Body.Length > 0 && response.DeclaredContentLength is null)
            await stream.WriteAsync(response.Body.AsMemory(0, response.Body.Length), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        302 => "Found",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        422 => "Unprocessable Entity",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Status",
    };

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { await _acceptLoop.ConfigureAwait(false); } catch { }
        _cts.Dispose();
    }
}
