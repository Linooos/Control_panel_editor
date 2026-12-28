using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Legacy;

namespace WinControlBar.Hub.Core.Bridge;

public sealed record LegacyBridgeOptions
{
    public required string HubInstanceId { get; init; }
    public required string BridgeToken { get; init; }
    public bool CatalogAvailable { get; init; }
    public int? SchemaVersion { get; init; }
    public string? CatalogVersion { get; init; }
    public string? CatalogHash { get; init; }
    public int Port { get; init; }
    public Func<LegacySnapshotFrame>? SnapshotProvider { get; init; }
    public Func<LJson, bool>? EventSink { get; init; }
    public Action<LegacyBridgeLogEntry>? Log { get; init; }
    public TimeSpan? HelloTimeout { get; init; }
    public int MaxUnauthenticatedConnections { get; init; } = 8;
    public int MaxFrameBytes { get; init; } = 262144;
}

public sealed record LegacyBridgeLogEntry(
    long TimestampMs,
    string Event,
    string? Code = null,
    long? Seq = null,
    int Suppressed = 0);

/// <summary>
/// Loopback TCP proto2 legacy bridge. Hub -> Hook: latest authenticated
/// snapshot (newline-delimited compact JSON). Hook -> Hub: hello handshake then
/// op:"event" frames. A matching hello atomically replaces the active
/// connection; rejected hellos receive one reject frame and are closed without
/// touching the active connection. Bounded frames, bounded unauthenticated
/// connections, bounded log ring, latest-wins snapshot slot.
/// </summary>
public sealed class LegacyBridgeServer : IBridgeServer
{
    private const int LogRingCapacity = 256;
    private const long ThrottleIntervalMs = 5000;

    private readonly LegacyBridgeOptions _options;
    private readonly TimeSpan _helloTimeout;
    private readonly object _gate = new();
    private readonly Queue<LegacyBridgeLogEntry> _logs = new();
    private readonly Dictionary<string, (long LastMs, int Suppressed)> _logState = new(StringComparer.Ordinal);
    private readonly HashSet<TcpClient> _openClients = new();
    private readonly HashSet<Task> _readers = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Task? _writerTask;
    private ActiveConnection? _active;
    private (long Seq, byte[] Line)? _pending;
    private (long Seq, byte[] Line)? _latest;
    private int _connGen;
    private int _unauth;
    private int _port;
    private bool _running;
    private bool _stopping;
    private long _snapshotFramesSent;
    private long _helloRejectedCount;

    public LegacyBridgeServer(LegacyBridgeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(options.HubInstanceId))
            throw new ArgumentException("HubInstanceId is required", nameof(options));
        if (string.IsNullOrEmpty(options.BridgeToken))
            throw new ArgumentException("BridgeToken is required", nameof(options));
        if (options.Port < 0 || options.Port > 65535)
            throw new ArgumentOutOfRangeException(nameof(options), "Port must be in 0..65535");
        if (options.MaxFrameBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxFrameBytes must be positive");
        if (options.MaxUnauthenticatedConnections < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxUnauthenticatedConnections must be >= 0");
        _options = options;
        _helloTimeout = options.HelloTimeout ?? TimeSpan.FromSeconds(2.0);
        if (_helloTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "HelloTimeout must be positive");
    }

    public int Port
    {
        get
        {
            lock (_gate)
                return _port;
        }
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
                return _running;
        }
    }

    public bool HookConnected
    {
        get
        {
            lock (_gate)
                return _active is not null;
        }
    }

    public IReadOnlyList<LegacyBridgeLogEntry> RecentLogs
    {
        get
        {
            lock (_gate)
                return _logs.ToArray();
        }
    }

    public long SnapshotFramesSent => Interlocked.Read(ref _snapshotFramesSent);
    public long HelloRejectedCount => Interlocked.Read(ref _helloRejectedCount);

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_running)
                return Task.CompletedTask;
            var listener = new TcpListener(IPAddress.Loopback, _options.Port);
            listener.Start(8);
            _listener = listener;
            _port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _stopping = false;
            _cts = new CancellationTokenSource();
            CancellationToken stopToken = _cts.Token;
            _running = true;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, stopToken), CancellationToken.None);
            _writerTask = Task.Run(() => WriterLoopAsync(stopToken), CancellationToken.None);
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task? acceptTask;
        Task? writerTask;
        List<Task> readers;
        List<TcpClient> clients;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (!_running && _listener is null && _active is null)
                return;
            _stopping = true;
            cts = _cts;
            _cts = null;
            try
            {
                _listener?.Stop();
            }
            catch
            {
                // listener may already be closed
            }
            _listener = null;
            _active = null;
            _pending = null;
            _latest = null;
            Monitor.PulseAll(_gate);
            acceptTask = _acceptTask;
            writerTask = _writerTask;
            _acceptTask = null;
            _writerTask = null;
            readers = new List<Task>(_readers);
            clients = new List<TcpClient>(_openClients);
        }
        try
        {
            cts?.Cancel();
        }
        catch
        {
            // cancellation token source may already be disposed
        }
        foreach (TcpClient client in clients)
            CloseClient(client);

        var tasks = new List<Task>();
        if (acceptTask is not null)
            tasks.Add(acceptTask);
        if (writerTask is not null)
            tasks.Add(writerTask);
        tasks.AddRange(readers);
        if (tasks.Count > 0)
        {
            Task all = Task.WhenAll(tasks);
            _ = await Task.WhenAny(all, Task.Delay(2000, cancellationToken)).ConfigureAwait(false);
        }
        cts?.Dispose();
        lock (_gate)
        {
            _running = false;
            _readers.Clear();
            _openClients.Clear();
            _stopping = false;
        }
    }

    public ValueTask DisposeAsync()
    {
        return new ValueTask(StopAsync());
    }

    public ValueTask SubmitLegacySnapshotAsync(
        ReadOnlyMemory<byte> snapshotFrameUtf8,
        long sequence,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled(cancellationToken);
        byte[] frame = snapshotFrameUtf8.ToArray();
        int length = frame.Length;
        if (length > 0 && frame[length - 1] == (byte)'\n')
            length--;
        bool bad = length <= 0 || length > _options.MaxFrameBytes;
        if (!bad)
        {
            for (int i = 0; i < length; i++)
            {
                if (frame[i] is (byte)'\n' or (byte)'\r')
                {
                    bad = true;
                    break;
                }
            }
        }
        if (bad)
        {
            Throttled("snapshot_too_large", "bridge_snapshot_too_large", seq: sequence);
            return ValueTask.CompletedTask;
        }
        var line = new byte[length + 1];
        Buffer.BlockCopy(frame, 0, line, 0, length);
        line[length] = (byte)'\n';
        lock (_gate)
        {
            if (_stopping)
                return ValueTask.CompletedTask;
            if (_latest is null || sequence >= _latest.Value.Seq)
                _latest = (sequence, line);
            if (_pending is null || sequence >= _pending.Value.Seq)
                _pending = (sequence, line);
            Monitor.PulseAll(_gate);
        }
        return ValueTask.CompletedTask;
    }

    // ---------------------------------------------------------------- loops

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(stopToken).ConfigureAwait(false);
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
                if (stopToken.IsCancellationRequested)
                    break;
                continue;
            }
            catch (InvalidOperationException)
            {
                break;
            }

            bool accepted = false;
            lock (_gate)
            {
                if (!_stopping && !stopToken.IsCancellationRequested && _unauth < _options.MaxUnauthenticatedConnections)
                {
                    _unauth++;
                    _openClients.Add(client);
                    accepted = true;
                    Task task = Task.Run(() => ReaderLoopAsync(client, stopToken), CancellationToken.None);
                    _readers.Add(task);
                    _ = task.ContinueWith(
                        t =>
                        {
                            lock (_gate)
                                _readers.Remove(t);
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }
            if (!accepted)
                CloseClient(client);
            else
                try
                {
                    client.NoDelay = true;
                }
                catch
                {
                    // best effort
                }
        }
    }

    private async Task WriterLoopAsync(CancellationToken stopToken)
    {
        while (true)
        {
            byte[]? line = null;
            ActiveConnection? active = null;
            lock (_gate)
            {
                while (_pending is null && !_stopping)
                    Monitor.Wait(_gate, 250);
                if (_stopping || stopToken.IsCancellationRequested)
                    break;
                if (_pending is not null)
                {
                    (long seq, byte[] pendingLine) = _pending.Value;
                    _pending = null;
                    active = _active;
                    long? latest = _latest?.Seq;
                    if (active is not null && (!latest.HasValue || seq >= latest.Value))
                        line = pendingLine;
                }
            }
            if (line is null || active is null)
                continue;
            try
            {
                using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                writeCts.CancelAfter(250);
                await active.Stream.WriteAsync(line, writeCts.Token).ConfigureAwait(false);
                Interlocked.Increment(ref _snapshotFramesSent);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                if (stopToken.IsCancellationRequested)
                    break;
                bool cleared = false;
                lock (_gate)
                {
                    if (_active is not null && ReferenceEquals(_active.Client, active.Client))
                    {
                        _active = null;
                        cleared = true;
                        Monitor.PulseAll(_gate);
                    }
                }
                _ = cleared;
                CloseClient(active.Client);
            }
        }
    }

    private async Task ReaderLoopAsync(TcpClient client, CancellationToken stopToken)
    {
        bool authed = false;
        bool countedUnauth = true;
        bool discarding = false;
        NetworkStream stream;
        try
        {
            stream = client.GetStream();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or SocketException)
        {
            lock (_gate)
            {
                _unauth = Math.Max(0, _unauth - 1);
                _openClients.Remove(client);
            }
            CloseClient(client);
            return;
        }

        byte[] buffer = new byte[4096];
        int bufferLength = 0;
        byte[] recv = new byte[4096];
        long helloDeadline = Stopwatch.GetTimestamp() +
                             (long)(_helloTimeout.TotalSeconds * Stopwatch.Frequency);
        try
        {
            while (!stopToken.IsCancellationRequested)
            {
                int n;
                try
                {
                    if (!authed)
                    {
                        long remainingTicks = helloDeadline - Stopwatch.GetTimestamp();
                        if (remainingTicks <= 0)
                            break;
                        int remainingMs = (int)Math.Max(1, Math.Ceiling(remainingTicks * 1000.0 / Stopwatch.Frequency));
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                        timeoutCts.CancelAfter(remainingMs);
                        n = await stream.ReadAsync(recv.AsMemory(0, recv.Length), timeoutCts.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        n = await stream.ReadAsync(recv.AsMemory(0, recv.Length), stopToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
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
                if (n <= 0)
                    break;

                if (bufferLength + n > buffer.Length)
                {
                    int newSize = Math.Max(buffer.Length * 2, bufferLength + n);
                    Array.Resize(ref buffer, newSize);
                }
                Buffer.BlockCopy(recv, 0, buffer, bufferLength, n);
                bufferLength += n;

                while (true)
                {
                    int nl = Array.IndexOf(buffer, (byte)'\n', 0, bufferLength);
                    if (nl < 0)
                    {
                        if (bufferLength > _options.MaxFrameBytes)
                        {
                            discarding = true;
                            bufferLength = 0;
                        }
                        break;
                    }
                    int lineLength = nl;
                    var line = new byte[lineLength];
                    Buffer.BlockCopy(buffer, 0, line, 0, lineLength);
                    int remaining = bufferLength - nl - 1;
                    if (remaining > 0)
                        Buffer.BlockCopy(buffer, nl + 1, buffer, 0, remaining);
                    bufferLength = remaining;
                    if (discarding)
                    {
                        discarding = false;
                        continue;
                    }
                    if (lineLength > _options.MaxFrameBytes)
                    {
                        if (!authed)
                            return;
                        continue;
                    }
                    if (IsBlank(line))
                        continue;

                    if (!authed)
                    {
                        HelloResult hello = HandleHello(line);
                        if (hello.Action == HelloAction.Close)
                        {
                            Throttled("hello_closed", "bridge_hello_closed");
                            return;
                        }
                        if (hello.Action == HelloAction.Reject)
                        {
                            Interlocked.Increment(ref _helloRejectedCount);
                            await SendRejectAsync(stream, hello.Code!, hello.HubCatalogHash, stopToken).ConfigureAwait(false);
                            Throttled("hello:" + hello.Code, "bridge_hello_rejected", code: hello.Code);
                            return;
                        }
                        lock (_gate)
                        {
                            if (countedUnauth)
                            {
                                _unauth = Math.Max(0, _unauth - 1);
                                countedUnauth = false;
                            }
                        }
                        if (!ActivateConnection(client, stream))
                            return;
                        authed = true;
                    }
                    else
                    {
                        LJson parsed;
                        try
                        {
                            parsed = LegacyJson.Parse(line, rejectDuplicateKeys: false, allowNonFiniteConstants: true);
                        }
                        catch (LegacyJsonException)
                        {
                            continue;
                        }
                        bool accepted;
                        try
                        {
                            accepted = _options.EventSink is not null && _options.EventSink(parsed);
                        }
                        catch
                        {
                            accepted = false;
                        }
                        if (!accepted)
                            Throttled("event_rejected", "bridge_event_rejected");
                    }
                }
                if (!authed && Stopwatch.GetTimestamp() > helloDeadline)
                    break;
            }
        }
        finally
        {
            lock (_gate)
            {
                if (countedUnauth)
                    _unauth = Math.Max(0, _unauth - 1);
                if (authed && _active is not null && ReferenceEquals(_active.Client, client))
                {
                    _active = null;
                    Monitor.PulseAll(_gate);
                }
                _openClients.Remove(client);
            }
            CloseClient(client);
        }
    }

    // ---------------------------------------------------------------- hello / activation

    private enum HelloAction
    {
        Accept,
        Reject,
        Close,
    }

    private readonly record struct HelloResult(HelloAction Action, string? Code = null, string? HubCatalogHash = null);

    private HelloResult HandleHello(byte[] line)
    {
        LJson parsed;
        try
        {
            parsed = LegacyJson.Parse(line, rejectDuplicateKeys: false, allowNonFiniteConstants: true);
        }
        catch (LegacyJsonException)
        {
            return new HelloResult(HelloAction.Close);
        }
        if (parsed is not LObject obj)
            return new HelloResult(HelloAction.Close);

        if (obj["token"] is not LString token || !IsAscii(token.Value) ||
            !FixedTimeEqualsAscii(token.Value, _options.BridgeToken))
        {
            return new HelloResult(HelloAction.Close);
        }
        if (obj["hubInstanceId"] is not LString hubId ||
            !string.Equals(hubId.Value, _options.HubInstanceId, StringComparison.Ordinal))
        {
            return new HelloResult(HelloAction.Close);
        }
        bool protoOk = obj["proto"] is LNumber proto && proto.IsInteger && !proto.IsNonFinite && proto.IsIntValue(2);
        bool contractOk = obj["contract"] is LNumber contract && contract.IsInteger && !contract.IsNonFinite &&
                          contract.IsIntValue(2);
        bool opOk = obj["op"] is LString op && string.Equals(op.Value, "hello", StringComparison.Ordinal);
        if (!protoOk || !contractOk || !opOk)
            return new HelloResult(HelloAction.Reject, "unsupported_proto");

        if (!CatalogReady())
            return new HelloResult(HelloAction.Reject, "catalog_unavailable");

        bool catalogOk =
            obj["schemaVersion"] is LNumber sv && sv.IsInteger && !sv.IsNonFinite && sv.IsIntValue(2) &&
            obj["catalogVersion"] is LString cv &&
            string.Equals(cv.Value, _options.CatalogVersion, StringComparison.Ordinal) &&
            obj["catalogHash"] is LString ch &&
            string.Equals(ch.Value, _options.CatalogHash, StringComparison.Ordinal);
        if (!catalogOk)
            return new HelloResult(HelloAction.Reject, "catalog_mismatch", _options.CatalogHash);
        return new HelloResult(HelloAction.Accept);
    }

    private bool CatalogReady() =>
        _options.CatalogAvailable &&
        _options.SchemaVersion == 2 &&
        _options.CatalogVersion is not null &&
        _options.CatalogHash is not null;

    private static bool IsAscii(string value)
    {
        foreach (char c in value)
        {
            if (c > 0x7F)
                return false;
        }
        return true;
    }

    private static bool FixedTimeEqualsAscii(string left, string right)
    {
        byte[] a = Encoding.ASCII.GetBytes(left);
        byte[] b = Encoding.ASCII.GetBytes(right);
        if (a.Length != b.Length)
            return false;
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private async Task SendRejectAsync(
        NetworkStream stream,
        string code,
        string? hubCatalogHash,
        CancellationToken stopToken)
    {
        var obj = new LObject().Add("proto", 2).Add("op", "reject").Add("code", code);
        if (hubCatalogHash is not null)
            obj.Add("hubCatalogHash", hubCatalogHash);
        byte[] data = Encoding.UTF8.GetBytes(LegacyJson.Serialize(obj, escapeAscii: true) + "\n");
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
            timeoutCts.CancelAfter(500);
            await stream.WriteAsync(data, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // best effort reject frame
        }
    }

    private bool ActivateConnection(TcpClient client, NetworkStream stream)
    {
        LegacySnapshotFrame? frame;
        try
        {
            frame = _options.SnapshotProvider?.Invoke();
        }
        catch (Exception ex)
        {
            RecordLog(new LegacyBridgeLogEntry(NowMs(), "bridge_snapshot_provider_error"));
            _ = ex;
            return false;
        }
        if (frame is null)
            return false;
        byte[] bytes = frame.JsonUtf8;
        int length = bytes.Length;
        if (length > 0 && bytes[length - 1] == (byte)'\n')
            length--;
        bool bad = length <= 0 || length > _options.MaxFrameBytes;
        if (!bad)
        {
            for (int i = 0; i < length; i++)
            {
                if (bytes[i] is (byte)'\n' or (byte)'\r')
                {
                    bad = true;
                    break;
                }
            }
        }
        if (bad)
        {
            Throttled("snapshot_too_large", "bridge_snapshot_too_large", seq: frame.Sequence);
            return false;
        }
        var line = new byte[length + 1];
        Buffer.BlockCopy(bytes, 0, line, 0, length);
        line[length] = (byte)'\n';

        TcpClient? oldClient = null;
        lock (_gate)
        {
            if (_stopping)
                return false;
            _latest = (frame.Sequence, line);
            _pending = (frame.Sequence, line);
            oldClient = _active?.Client;
            _connGen++;
            _active = new ActiveConnection(client, stream, _connGen);
            Monitor.PulseAll(_gate);
        }
        if (oldClient is not null && !ReferenceEquals(oldClient, client))
            CloseClient(oldClient);
        return true;
    }

    // ---------------------------------------------------------------- helpers

    private static bool IsBlank(byte[] line)
    {
        foreach (byte b in line)
        {
            if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0x0B or 0x0C))
                return false;
        }
        return true;
    }

    private static void CloseClient(TcpClient client)
    {
        try
        {
            client.Client.Shutdown(SocketShutdown.Both);
        }
        catch
        {
            // already closed / not connected
        }
        try
        {
            client.Close();
        }
        catch
        {
            // already closed
        }
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static long MonoMs() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);

    private void Throttled(string key, string eventName, string? code = null, long? seq = null)
    {
        long nowMono = MonoMs();
        int suppressed;
        lock (_gate)
        {
            if (_logState.TryGetValue(key, out (long LastMs, int Suppressed) entry) &&
                nowMono - entry.LastMs < ThrottleIntervalMs)
            {
                _logState[key] = (entry.LastMs, entry.Suppressed + 1);
                return;
            }
            suppressed = _logState.TryGetValue(key, out (long LastMs, int Suppressed) previous) ? previous.Suppressed : 0;
            _logState[key] = (nowMono, 0);
        }
        RecordLog(new LegacyBridgeLogEntry(NowMs(), eventName, code, seq, suppressed));
    }

    private void RecordLog(LegacyBridgeLogEntry entry)
    {
        Action<LegacyBridgeLogEntry>? callback;
        lock (_gate)
        {
            _logs.Enqueue(entry);
            while (_logs.Count > LogRingCapacity)
                _logs.Dequeue();
            callback = _options.Log;
        }
        if (callback is null)
            return;
        try
        {
            callback(entry);
        }
        catch
        {
            // logging must never break the bridge
        }
    }

    private sealed record ActiveConnection(TcpClient Client, NetworkStream Stream, int Generation);
}
