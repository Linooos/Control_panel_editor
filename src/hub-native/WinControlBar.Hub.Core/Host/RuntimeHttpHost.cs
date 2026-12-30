using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Host;

/// <summary>
/// Loopback-only HTTP/1.1 (and HTTP/1.0) host for the native Hub. It implements
/// raw TCP framing on <c>127.0.0.1</c> so there is no URL ACL, wildcard binding,
/// proxy support, TLS, chunked body, redirect, or CORS surface. Routing,
/// authentication, role separation, strict body limits and management control
/// API semantics follow docs/spec/hub-runtime-csharp-v1.md.
/// </summary>
public sealed class RuntimeHttpHost : IRuntimeHttpHost
{
    public const string LoopbackHost = "127.0.0.1";
    public const int MaxBodyBytes = 262144;
    public const int MaxConnections = 64;

    private const int MaxRequestLineBytes = 8192;
    private const int MaxHeaderLineBytes = 16384;
    private const int MaxHeaderBytes = 65536;
    private const int MaxHeaderCount = 128;
    private const int MaxRequestsPerConnection = 128;

    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BodyTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(10);

    private static readonly Regex ProviderIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ProviderPublishRegex =
        new(@"\A/v4/providers/([^/]+)/publish/?\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ProviderActionRegex =
        new(@"\A/v4/providers/([^/]+)/(register|online|events)\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ProviderPatchRegex =
        new(@"\A/v4/providers/([^/]+)/patch/([a-z][a-z0-9_.-]{0,47})\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ControlItemRegex =
        new(@"\A/control/v1/deployments/([^/]+)\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ControlRollbackRegex =
        new(@"\A/control/v1/deployments/([^/]+)/rollback\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ControlRetireRegex =
        new(@"\A/control/v1/deployments/([^/]+)/retire\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ControlProviderRuntimeRetryRegex =
        new(@"\A/control/v1/providers/([^/]+)/runtime/retry\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ControlProviderRuntimeItemRegex =
        new(@"\A/control/v1/providers/([^/]+)/runtime\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LegacyProviderRegex =
        new(@"\A/v2/providers/([a-z0-9][a-z0-9._-]{1,47})/(publish|state|heartbeat|events|retire)\z",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HubOptions _options;
    private readonly HubRuntimeIdentity _identity;
    private readonly IV4Runtime _v4Runtime;
    private readonly ILegacyRuntime _legacyRuntime;
    private readonly HubLogger _logger;
    private readonly ControlApiService _control;

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _slots = new(MaxConnections, MaxConnections);
    private readonly ConcurrentDictionary<TcpClient, byte> _connections = new();
    private readonly ConcurrentDictionary<Task, byte> _tasks = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _acceptCts;
    private CancellationTokenSource? _connectionCts;
    private Task? _acceptLoop;
    private int _port;
    private int _running;
    private int _started;
    private int _disposed;

    public RuntimeHttpHost(
        HubOptions options,
        HubRuntimeIdentity identity,
        IV4Runtime v4Runtime,
        ILegacyRuntime legacyRuntime,
        IDeploymentManager deploymentManager,
        IDeploymentStore deploymentStore,
        HubLogger logger,
        IBridgeServer? bridgeServer = null,
        IHookSupervisor? hookSupervisor = null,
        Func<IReadOnlyList<HubProviderStatus>>? providerStatuses = null,
        Func<HubDeploymentCounts>? deploymentCounts = null,
        ControlApiService? controlService = null,
        IProviderRuntimeControl? providerRuntime = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _v4Runtime = v4Runtime ?? throw new ArgumentNullException(nameof(v4Runtime));
        _legacyRuntime = legacyRuntime ?? throw new ArgumentNullException(nameof(legacyRuntime));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _control = controlService ?? new ControlApiService(
            options,
            identity,
            v4Runtime,
            legacyRuntime,
            deploymentManager ?? throw new ArgumentNullException(nameof(deploymentManager)),
            deploymentStore ?? throw new ArgumentNullException(nameof(deploymentStore)),
            logger,
            providerStatuses,
            deploymentCounts,
            bridgeServer,
            hookSupervisor,
            providerRuntime);
    }

    public string Host => LoopbackHost;

    public int Port => Volatile.Read(ref _port);

    public bool IsRunning => Volatile.Read(ref _running) != 0;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                throw new ObjectDisposedException(nameof(RuntimeHttpHost));
            if (Volatile.Read(ref _started) != 0)
                return;
            cancellationToken.ThrowIfCancellationRequested();

            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, _options.Port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ExclusiveAddressUse, true);
                listener.Start(128);
            }
            catch (SocketException ex)
            {
                throw new IOException("cannot bind loopback HTTP listener", ex);
            }

            try
            {
                _listener = listener;
                _port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _acceptCts = new CancellationTokenSource();
                _connectionCts = new CancellationTokenSource();
                _control.BoundPort = _port;
                Volatile.Write(ref _running, 1);
                Interlocked.Exchange(ref _started, 1);
                _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _acceptCts.Token));
                _logger.Info("http_listening", new Dictionary<string, object?> { ["port"] = _port });
            }
            catch
            {
                Volatile.Write(ref _running, 0);
                Interlocked.Exchange(ref _started, 0);
                try { listener.Stop(); } catch { /* ignore */ }
                throw;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _started) == 0 && _listener is null)
            {
                Volatile.Write(ref _running, 0);
                return;
            }
            Volatile.Write(ref _running, 0);
            try { _acceptCts?.Cancel(); } catch { /* ignore */ }
            try { _listener?.Stop(); } catch { /* ignore */ }

            Task? accept = _acceptLoop;
            if (accept is not null) await WaitQuietlyAsync(accept, TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            Task[] active = _tasks.Keys.ToArray();
            if (active.Length > 0)
            {
                await Task.WhenAny(Task.WhenAll(active), Task.Delay(200)).ConfigureAwait(false);
                active = _tasks.Keys.ToArray();
            }

            try { _connectionCts?.Cancel(); } catch { /* ignore */ }
            foreach (TcpClient client in _connections.Keys)
            {
                try { client.Close(); } catch { /* ignore */ }
            }

            Task[] remaining = _tasks.Keys.ToArray();
            if (remaining.Length > 0)
                await WaitQuietlyAsync(Task.WhenAll(remaining), TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            _listener = null;
            _acceptLoop = null;
            try { _acceptCts?.Dispose(); } catch { /* ignore */ }
            try { _connectionCts?.Dispose(); } catch { /* ignore */ }
            _acceptCts = null;
            _connectionCts = null;
            Interlocked.Exchange(ref _started, 0);
            _logger.Info("http_stopped");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch
        {
            // Disposal still releases owned resources below.
        }
        _lifecycleLock.Dispose();
        _slots.Dispose();
    }

    private static async Task WaitQuietlyAsync(Task task, TimeSpan timeout)
    {
        try
        {
            await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        }
        catch
        {
            // Stop is best-effort and bounded.
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException ex)
            {
                _logger.Exception("http_accept_failed", ex);
                try { await Task.Delay(50, ct).ConfigureAwait(false); } catch { break; }
                continue;
            }

            try { client.NoDelay = true; } catch { /* best-effort */ }

            if (!_slots.Wait(0))
            {
                _ = Task.Run(() => RejectOverloadAsync(client));
                continue;
            }

            _connections.TryAdd(client, 0);
            Task task = Task.Run(() => HandleConnectionTrackedAsync(client, _connectionCts!.Token));
            _tasks.TryAdd(task, 0);
            _ = task.ContinueWith(
                completed => _tasks.TryRemove(completed, out _),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private async Task HandleConnectionTrackedAsync(TcpClient client, CancellationToken connectionToken)
    {
        try
        {
            await HandleConnectionAsync(client, connectionToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
        catch (SocketException)
        {
        }
        catch (Exception ex)
        {
            _logger.Exception("http_connection_failed", ex);
        }
        finally
        {
            _connections.TryRemove(client, out _);
            try { client.Close(); } catch { /* ignore */ }
            try { client.Dispose(); } catch { /* ignore */ }
            _slots.Release();
        }
    }

    private async Task RejectOverloadAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                byte[] body = HubWireJson.ErrorBytes(
                    503, "service_unavailable", "too many concurrent connections", null, null, out var headers);
                await WriteResponseAsync(
                    stream, 503, body, headers, keepAlive: false, CancellationToken.None,
                    headRequest: false).ConfigureAwait(false);
                await DrainAndShutdownAsync(client, stream, TimeSpan.FromMilliseconds(40)).ConfigureAwait(false);
            }
            _logger.Access("?", "?", 503, 0);
        }
        catch
        {
            // The connection was already rejected; cleanup must not affect the Hub.
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken connectionToken)
    {
        NetworkStream stream = client.GetStream();
        var reader = new ConnectionReader(stream);
        int requestCount = 0;

        while (!connectionToken.IsCancellationRequested && requestCount < MaxRequestsPerConnection)
        {
            requestCount++;
            var stopwatch = Stopwatch.StartNew();
            RequestHead? head;
            try
            {
                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(connectionToken);
                headerCts.CancelAfter(HeaderTimeout);
                head = await ReadRequestHeadAsync(reader, headerCts.Token).ConfigureAwait(false);
            }
            catch (HubProtocolException ex)
            {
                byte[] errorBody = HubWireJson.ErrorBytes(ex.Status, ex.Code, ex.Message, null, null, out var errorHeaders);
                await TryWriteResponseAsync(
                    stream, ex.Status, errorBody, errorHeaders, keepAlive: false, connectionToken, false).ConfigureAwait(false);
                _logger.Access(ex.Method ?? "?", ex.Path ?? "?", ex.Status, stopwatch.Elapsed.TotalMilliseconds);
                break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException)
            {
                break;
            }

            if (head is null) break;

            var request = new HttpRequest(head, stream, reader, connectionToken);
            OutgoingResponse response;
            if (head.ProtocolError is not null)
            {
                response = FromApiException(head.ProtocolError);
                request.ForceClose = true;
            }
            else
            {
                try
                {
                    response = await DispatchAsync(request).ConfigureAwait(false);
                }
                catch (HubApiException ex)
                {
                    response = FromApiException(ex);
                }
                catch (ControlV4Exception ex)
                {
                    response = FromControlV4(ex);
                }
                catch (RequestIncompleteException)
                {
                    response = ErrorResponse(400, "bad_request", "incomplete request body");
                    request.ForceClose = true;
                }
                catch (OperationCanceledException) when (connectionToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    response = ErrorResponse(400, "bad_request", "request body timeout");
                    request.ForceClose = true;
                }
                catch (Exception ex)
                {
                    _logger.Exception("http_dispatch_failed", ex);
                    response = ErrorResponse(500, "internal_error", "internal error");
                    request.ForceClose = true;
                }
            }

            bool unreadBody = head.ContentLength is > 0 && !request.BodyRead;
            bool keepAlive = head.KeepAlive && !request.ForceClose && !unreadBody &&
                             requestCount < MaxRequestsPerConnection && !connectionToken.IsCancellationRequested;

            bool sent = await TryWriteResponseAsync(
                stream, response.StatusCode, response.Body, response.Headers,
                keepAlive, connectionToken, string.Equals(head.Method, "HEAD", StringComparison.Ordinal)).ConfigureAwait(false);
            _logger.Access(head.Method, head.Path, sent ? response.StatusCode : 499, stopwatch.Elapsed.TotalMilliseconds);
            if (!sent) break;

            if (!keepAlive)
            {
                if (unreadBody || head.ProtocolError is not null)
                {
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { /* ignore */ }
                    await reader.DrainAvailableAsync(TimeSpan.FromMilliseconds(60), CancellationToken.None).ConfigureAwait(false);
                }
                break;
            }
        }
    }

    private async Task<bool> TryWriteResponseAsync(
        Stream stream,
        int status,
        byte[] body,
        IReadOnlyDictionary<string, string>? extraHeaders,
        bool keepAlive,
        CancellationToken connectionToken,
        bool headRequest)
    {
        try
        {
            await WriteResponseAsync(stream, status, body, extraHeaders, keepAlive, connectionToken, headRequest).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private static async Task WriteResponseAsync(
        Stream stream,
        int status,
        byte[] body,
        IReadOnlyDictionary<string, string>? extraHeaders,
        bool keepAlive,
        CancellationToken cancellationToken,
        bool headRequest)
    {
        var header = new StringBuilder(512);
        header.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture))
            .Append(' ').Append(ReasonPhrase(status)).Append("\r\n");
        header.Append("Content-Type: application/json; charset=utf-8\r\n");
        header.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        header.Append("Cache-Control: no-store\r\n");
        header.Append("X-Content-Type-Options: nosniff\r\n");
        header.Append("Connection: ").Append(keepAlive ? "keep-alive" : "close").Append("\r\n");

        if (extraHeaders is not null)
        {
            foreach (KeyValuePair<string, string> pair in extraHeaders)
            {
                if (IsReservedResponseHeader(pair.Key)) continue;
                if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null) continue;
                if (pair.Value.Contains('\r') || pair.Value.Contains('\n')) continue;
                if (!IsHeaderToken(pair.Key)) continue;
                header.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
        }
        header.Append("\r\n");

        byte[] headerBytes = Encoding.ASCII.GetBytes(header.ToString());
        using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        writeCts.CancelAfter(WriteTimeout);
        await stream.WriteAsync(headerBytes, writeCts.Token).ConfigureAwait(false);
        if (!headRequest && body.Length > 0)
            await stream.WriteAsync(body, writeCts.Token).ConfigureAwait(false);
        await stream.FlushAsync(writeCts.Token).ConfigureAwait(false);
    }

    private static bool IsReservedResponseHeader(string name) =>
        name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("X-Content-Type-Options", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase);

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        411 => "Length Required",
        413 => "Payload Too Large",
        415 => "Unsupported Media Type",
        422 => "Unprocessable Entity",
        429 => "Too Many Requests",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Response",
    };

    private async Task<OutgoingResponse> DispatchAsync(HttpRequest request)
    {
        string path = request.Path;
        if (path.StartsWith("/v4/", StringComparison.Ordinal))
            return await DispatchV4Async(request).ConfigureAwait(false);
        if (path.Equals("/control/v1", StringComparison.Ordinal) || path.StartsWith("/control/v1/", StringComparison.Ordinal))
            return await DispatchControlAsync(request).ConfigureAwait(false);
        if (path.StartsWith("/v2/", StringComparison.Ordinal))
            return await DispatchLegacyAsync(request).ConfigureAwait(false);
        throw HubApiException.NotFound("not_found", "no such route");
    }

    private async Task<OutgoingResponse> DispatchV4Async(HttpRequest request)
    {
        string method = request.Method;
        string path = request.Path;

        if (ProviderPublishRegex.IsMatch(path))
        {
            TokenRole role = IdentifyBearer(request);
            if (role == TokenRole.None) throw Unauthorized();
            if (role == TokenRole.Provider)
                throw Forbidden("provider_publish_forbidden", "provider publishing is permanently forbidden");
            throw Forbidden("token_role_forbidden", "token role is not allowed for this route");
        }

        if (path.Equals("/v4/catalog", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            RequireRole(request, TokenRole.Read, TokenRole.Provider);
            EnsureNoQuery(request);
            return FromRuntime(_v4Runtime.GetCatalog());
        }

        if (path.Equals("/v4/snapshot", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            RequireRole(request, TokenRole.Read, TokenRole.Provider);
            HubQuery query = HubQuery.Parse(request.RawQuery);
            query.EnsureOnly("provider");
            string? providerId = null;
            if (query.Has("provider"))
            {
                IReadOnlyList<string> values = query.Values("provider")!;
                if (values.Count != 1)
                    throw HubApiException.BadRequest("bad_request", "provider must appear once");
                providerId = values[0];
                ValidateProviderId(providerId);
            }
            return FromRuntime(_v4Runtime.GetSnapshot(providerId));
        }

        if (path.Equals("/v4/bridge/events", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "POST", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "POST");
            AuthenticateBridge(request);

            HubQuery query = HubQuery.Parse(request.RawQuery);
            if (query.Count != 1 || !query.Has("provider"))
                throw HubApiException.BadRequest("bad_request", "exactly one provider query parameter is required");
            IReadOnlyList<string> values = query.Values("provider")!;
            if (values.Count != 1 || values[0].Length == 0)
                throw HubApiException.BadRequest("bad_request", "exactly one provider query parameter is required");
            string providerId = values[0];
            ValidateProviderId(providerId);
            if (_options.NoBridge)
                throw Forbidden("bridge_disabled", "bridge event ingress is disabled");

            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_v4Runtime.IngressBridgeEvent(providerId, raw));
        }

        Match patch = ProviderPatchRegex.Match(path);
        if (patch.Success)
        {
            string providerId = patch.Groups[1].Value;
            string groupId = patch.Groups[2].Value;
            RequireRole(request, TokenRole.Provider);
            if (!string.Equals(method, "POST", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "POST");
            EnsureNoQuery(request);
            long? epoch = ParseEpoch(request);
            ValidateProviderId(providerId);
            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_v4Runtime.PatchItem(providerId, groupId, raw, epoch));
        }

        Match actionMatch = ProviderActionRegex.Match(path);
        if (!actionMatch.Success)
            throw HubApiException.NotFound("not_found", "no such route");

        string provider = actionMatch.Groups[1].Value;
        string action = actionMatch.Groups[2].Value;

        if (action.Equals("events", StringComparison.Ordinal))
        {
            RequireRole(request, TokenRole.Provider);
            if (string.Equals(method, "POST", StringComparison.Ordinal))
                throw Forbidden("provider_event_ingress_forbidden", "provider token cannot inject renderer events");
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET, POST");

            HubQuery query = HubQuery.Parse(request.RawQuery);
            query.EnsureOnly("after");
            string? afterRaw = null;
            if (query.Has("after"))
            {
                IReadOnlyList<string> values = query.Values("after")!;
                if (values.Count != 1 || !IsAsciiDigits(values[0]) ||
                    !long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out _))
                {
                    throw new HubApiException(422, "invalid_after", "after must be a non-negative integer");
                }
                afterRaw = values[0];
            }
            long? epoch = ParseEpoch(request);
            ValidateProviderId(provider);
            return FromRuntime(_v4Runtime.PollProviderEvents(provider, afterRaw, epoch));
        }

        RequireRole(request, TokenRole.Provider);
        if (!string.Equals(method, "POST", StringComparison.Ordinal))
            throw MethodNotAllowed("method_not_allowed", "POST");
        EnsureNoQuery(request);
        long? expectedEpoch = ParseEpoch(request);
        ValidateProviderId(provider);

        if (action.Equals("register", StringComparison.Ordinal))
        {
            byte[] raw = await ReadOptionalJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_v4Runtime.RegisterProvider(provider, raw, expectedEpoch));
        }
        if (action.Equals("online", StringComparison.Ordinal))
        {
            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_v4Runtime.SetProviderOnline(provider, raw, expectedEpoch));
        }
        throw HubApiException.NotFound("not_found", "no such route");
    }

    private async Task<OutgoingResponse> DispatchControlAsync(HttpRequest request)
    {
        string method = request.Method;
        string path = request.Path;

        if (path.Equals("/control/v1/status", StringComparison.Ordinal))
        {
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            EnsureNoQuery(request);
            return FromRuntime(_control.GetStatus());
        }

        if (path.Equals("/control/v1/deployments", StringComparison.Ordinal))
        {
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            EnsureNoQuery(request);
            return FromRuntime(_control.ListDeployments());
        }

        Match rollback = ControlRollbackRegex.Match(path);
        if (rollback.Success)
        {
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "POST", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "POST");
            EnsureNoQuery(request);
            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_control.Rollback(rollback.Groups[1].Value, raw));
        }

        Match retire = ControlRetireRegex.Match(path);
        if (retire.Success)
        {
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "POST", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "POST");
            EnsureNoQuery(request);
            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_control.Retire(retire.Groups[1].Value, raw));
        }

        if (path.Equals("/control/v1/provider-runtime", StringComparison.Ordinal))
        {
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            EnsureNoQuery(request);
            return FromRuntime(_control.ListProviderRuntime());
        }

        Match runtimeRetry = ControlProviderRuntimeRetryRegex.Match(path);
        if (runtimeRetry.Success)
        {
            string providerId = runtimeRetry.Groups[1].Value;
            RequireRole(request, TokenRole.Manage);
            if (!string.Equals(method, "POST", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "POST");
            EnsureNoQuery(request);
            ValidateProviderId(providerId);
            byte[] raw = await ReadOptionalJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_control.RetryProviderRuntime(providerId, raw));
        }

        Match runtimeItem = ControlProviderRuntimeItemRegex.Match(path);
        if (runtimeItem.Success)
        {
            string providerId = runtimeItem.Groups[1].Value;
            RequireRole(request, TokenRole.Manage);
            if (method is not ("GET" or "PUT" or "DELETE"))
                throw MethodNotAllowed("method_not_allowed", "GET, PUT, DELETE");
            EnsureNoQuery(request);
            ValidateProviderId(providerId);
            if (string.Equals(method, "GET", StringComparison.Ordinal))
                return FromRuntime(_control.GetProviderRuntime(providerId));
            if (string.Equals(method, "PUT", StringComparison.Ordinal))
            {
                byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
                return FromRuntime(_control.PutProviderRuntime(providerId, raw));
            }
            return FromRuntime(_control.DeleteProviderRuntime(providerId));
        }

        Match item = ControlItemRegex.Match(path);
        if (!item.Success)
            throw HubApiException.NotFound("not_found", "no such route");

        RequireRole(request, TokenRole.Manage);
        string deploymentId = item.Groups[1].Value;
        if (string.Equals(method, "GET", StringComparison.Ordinal))
        {
            HubQuery query = HubQuery.Parse(request.RawQuery);
            query.EnsureOnly("revision");
            string? revisionRaw = null;
            if (query.Has("revision"))
            {
                IReadOnlyList<string> values = query.Values("revision")!;
                if (values.Count != 1 || !ControlApiService.TryParsePositiveLong(values[0], out _))
                    throw new HubApiException(422, "invalid_revision", "revision must be a positive integer");
                revisionRaw = values[0];
            }
            return FromRuntime(_control.GetDeployment(deploymentId, revisionRaw));
        }
        if (string.Equals(method, "PUT", StringComparison.Ordinal))
        {
            EnsureNoQuery(request);
            byte[] raw = await ReadRequiredJsonBodyAsync(request).ConfigureAwait(false);
            return FromRuntime(_control.PutDeployment(deploymentId, raw));
        }
        throw MethodNotAllowed("method_not_allowed", "GET, PUT");
    }

    private async Task<OutgoingResponse> DispatchLegacyAsync(HttpRequest request)
    {
        string method = request.Method;
        string path = request.Path;

        if (path.Equals("/v2/health", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            return FromRuntime(_legacyRuntime.GetHealth());
        }

        if (path.Equals("/v2/catalog", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("catalog_read_only", "GET");
            RequireRole(request, TokenRole.Read, TokenRole.Provider);
            return FromRuntime(_legacyRuntime.GetCatalog());
        }

        if (path.Equals("/v2/app/snapshot", StringComparison.Ordinal))
        {
            // Existing Python v2 app projection rejects every non-GET before auth.
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            RequireRole(request, TokenRole.Read);
            return FromRuntime(_legacyRuntime.GetAppSnapshot());
        }

        if (path.Equals("/v2/snapshot", StringComparison.Ordinal))
        {
            RequireRole(request, TokenRole.Provider);
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            return FromRuntime(_legacyRuntime.GetDebugSnapshot());
        }

        Match providerRoute = LegacyProviderRegex.Match(path);
        if (!providerRoute.Success)
            throw HubApiException.NotFound("not_found", "no such route");

        string providerId = providerRoute.Groups[1].Value;
        string action = providerRoute.Groups[2].Value;
        RequireRole(request, TokenRole.Provider);
        if (!_legacyRuntime.ProviderPublishEnabled)
            throw Forbidden("legacy_provider_publish_forbidden", "legacy provider publishing is disabled");

        if (action.Equals("events", StringComparison.Ordinal))
        {
            if (!string.Equals(method, "GET", StringComparison.Ordinal))
                throw MethodNotAllowed("method_not_allowed", "GET");
            return FromRuntime(_legacyRuntime.HandleProviderRequest(
                method, providerId, action, request.RawQuery, request.HeadersForRuntime(), null));
        }

        if (!string.Equals(method, "POST", StringComparison.Ordinal))
            throw MethodNotAllowed("method_not_allowed", "POST");

        bool bodyRequired = action is "publish" or "state";
        byte[] raw = await request.ReadBodyAsync(
            required: bodyRequired,
            requireJsonContentType: false).ConfigureAwait(false);
        IReadOnlyDictionary<string, string> headers = request.HeadersForRuntime();
        if (raw.Length == 0) raw = Array.Empty<byte>();
        return FromRuntime(_legacyRuntime.HandleProviderRequest(
            method, providerId, action, request.RawQuery, headers, raw));
    }

    private static void EnsureNoQuery(HttpRequest request)
    {
        HubQuery.Parse(request.RawQuery).EnsureNone();
    }

    private static async Task<byte[]> ReadRequiredJsonBodyAsync(HttpRequest request) =>
        await request.ReadBodyAsync(required: true, requireJsonContentType: true).ConfigureAwait(false);

    private static async Task<byte[]> ReadOptionalJsonBodyAsync(HttpRequest request)
    {
        if (request.ContentLength is null or 0)
        {
            request.BodyRead = true;
            return Array.Empty<byte>();
        }
        return await request.ReadBodyAsync(required: true, requireJsonContentType: true).ConfigureAwait(false);
    }

    private TokenRole IdentifyBearer(HttpRequest request)
    {
        IReadOnlyList<string>? authorization = request.HeaderValues("Authorization");
        if (authorization is null || authorization.Count != 1) return TokenRole.None;
        string raw = authorization[0];
        const string prefix = "Bearer ";
        if (!raw.StartsWith(prefix, StringComparison.Ordinal)) return TokenRole.None;
        string token = raw[prefix.Length..];
        if (token.Length == 0) return TokenRole.None;
        foreach (char ch in token)
        {
            if (ch < 0x21 || ch > 0x7E) return TokenRole.None;
        }

        if (FixedEquals(token, _identity.ProviderToken)) return TokenRole.Provider;
        if (FixedEquals(token, _identity.ReadToken)) return TokenRole.Read;
        if (FixedEquals(token, _identity.ManageToken)) return TokenRole.Manage;
        if (FixedEquals(token, _identity.BridgeToken)) return TokenRole.Bridge;
        return TokenRole.None;
    }

    private TokenRole RequireRole(HttpRequest request, params TokenRole[] allowed)
    {
        TokenRole role = IdentifyBearer(request);
        if (role == TokenRole.None) throw Unauthorized();
        foreach (TokenRole candidate in allowed)
        {
            if (role == candidate) return role;
        }
        throw Forbidden("token_role_forbidden", "token role is not allowed for this route");
    }

    private void AuthenticateBridge(HttpRequest request)
    {
        IReadOnlyList<string>? bridgeHeaders = request.HeaderValues("X-WCB-Bridge-Token");
        if (bridgeHeaders is not null)
        {
            if (bridgeHeaders.Count == 1 && FixedEquals(bridgeHeaders[0], _identity.BridgeToken))
                return;
            throw Unauthorized();
        }

        TokenRole role = IdentifyBearer(request);
        if (role == TokenRole.None) throw Unauthorized();
        if (role == TokenRole.Provider)
            throw Forbidden("provider_event_ingress_forbidden", "provider token cannot inject renderer events");
        throw Forbidden("token_role_forbidden", "token role is not allowed for this route");
    }

    private static bool FixedEquals(string supplied, string expected)
    {
        byte[] left = Encoding.UTF8.GetBytes(supplied);
        byte[] right = Encoding.UTF8.GetBytes(expected);
        return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
    }

    private static long? ParseEpoch(HttpRequest request)
    {
        IReadOnlyList<string>? values = request.HeaderValues("X-WCB-Epoch");
        if (values is null) return null;
        if (values.Count != 1 || !IsAsciiDigits(values[0]) ||
            !long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out long epoch))
        {
            throw new HubApiException(422, "invalid_epoch", "X-WCB-Epoch must be a non-negative integer");
        }
        return epoch;
    }

    private static void ValidateProviderId(string providerId)
    {
        if (!ProviderIdRegex.IsMatch(providerId))
            throw new HubApiException(422, "invalid_provider_id", "provider id is invalid");
    }

    private static bool IsAsciiDigits(string value)
    {
        if (value.Length == 0) return false;
        foreach (char ch in value)
        {
            if (ch < '0' || ch > '9') return false;
        }
        return true;
    }

    private static HubApiException Unauthorized() =>
        new(401, "unauthorized", "missing or invalid credentials");

    private static HubApiException Forbidden(string code, string message) =>
        new(403, code, message);

    private static HubApiException MethodNotAllowed(string code, string allow) =>
        new(405, code, "method not allowed", null, new Dictionary<string, object?> { ["allow"] = allow });

    private static OutgoingResponse ErrorResponse(int status, string code, string message, string? path = null)
    {
        byte[] body = HubWireJson.ErrorBytes(status, code, message, path, null, out Dictionary<string, string> headers);
        return new OutgoingResponse(status, body, headers);
    }

    private static OutgoingResponse FromApiException(HubApiException exception)
    {
        byte[] body = HubWireJson.ErrorBytes(exception, out Dictionary<string, string> headers);
        return new OutgoingResponse(exception.Status, body, headers);
    }

    private static OutgoingResponse FromControlV4(ControlV4Exception exception)
    {
        int status = exception.Code == "frame_too_large" ? 413 : 422;
        string message = exception.Detail.Length > 0 ? exception.Detail : exception.Code;
        string? path = string.IsNullOrEmpty(exception.Path) ? null : exception.Path;
        byte[] body = HubWireJson.ErrorBytes(status, exception.Code, message, path, null, out Dictionary<string, string> headers);
        return new OutgoingResponse(status, body, headers);
    }

    private static OutgoingResponse FromRuntime(HubHttpResponse response)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (response.Headers is not null)
        {
            foreach (KeyValuePair<string, string> pair in response.Headers)
                headers[pair.Key] = pair.Value;
        }
        return new OutgoingResponse(response.StatusCode, response.Body ?? Array.Empty<byte>(), headers);
    }

    private async Task<RequestHead?> ReadRequestHeadAsync(ConnectionReader reader, CancellationToken ct)
    {
        string? requestLine = null;
        for (int i = 0; i < 4; i++)
        {
            requestLine = await reader.ReadLineAsync(MaxRequestLineBytes, ct).ConfigureAwait(false);
            if (requestLine is null) return null;
            if (requestLine.Length != 0) break;
            requestLine = null;
        }
        if (string.IsNullOrEmpty(requestLine))
            throw new HubProtocolException(400, "bad_request", "empty request line");

        string? method = null;
        string? pathForError = null;
        foreach (char ch in requestLine)
        {
            if (ch < 0x20 || ch > 0x7E)
                throw new HubProtocolException(400, "bad_request", "request line must be printable ASCII");
        }
        string[] parts = requestLine.Split(' ');
        if (parts.Length != 3 || parts[0].Length == 0 || parts[1].Length == 0 || parts[2].Length == 0)
            throw new HubProtocolException(400, "bad_request", "malformed request line");

        method = parts[0];
        string target = parts[1];
        string version = parts[2];
        if (method.Length > 16 || !IsHeaderToken(method))
            throw new HubProtocolException(400, "bad_request", "invalid HTTP method");
        if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
            throw new HubProtocolException(400, "bad_request", "proxy CONNECT is not supported");
        if (target.Length == 0 || target.Length > 4096 || target[0] != '/' ||
            (target.Length > 1 && target[1] == '/') || target.Contains('\\') || target.Contains('#'))
            throw new HubProtocolException(400, "bad_request", "request target must be an origin-form local path");
        if (target.Contains("://", StringComparison.Ordinal))
            throw new HubProtocolException(400, "bad_request", "proxy absolute-form targets are not supported");
        if (version is not ("HTTP/1.1" or "HTTP/1.0"))
            throw new HubProtocolException(400, "bad_request", "only HTTP/1.1 and HTTP/1.0 are supported");

        int question = target.IndexOf('?');
        string path = question >= 0 ? target[..question] : target;
        string rawQuery = question >= 0 ? target[(question + 1)..] : "";
        pathForError = path;
        if (path.Length == 0 || path[0] != '/')
            throw new HubProtocolException(400, "bad_request", "malformed request path", method, pathForError);

        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        int totalHeaderBytes = 0;
        int headerCount = 0;
        while (true)
        {
            string line = await reader.ReadLineAsync(MaxHeaderLineBytes, ct).ConfigureAwait(false)
                          ?? throw new HubProtocolException(400, "bad_request", "unexpected end of request headers", method, pathForError);
            totalHeaderBytes += line.Length + 2;
            if (totalHeaderBytes > MaxHeaderBytes)
                throw new HubProtocolException(400, "bad_request", "request headers are too large", method, pathForError);
            if (line.Length == 0) break;
            if (++headerCount > MaxHeaderCount)
                throw new HubProtocolException(400, "bad_request", "too many request headers", method, pathForError);
            if (line[0] == ' ' || line[0] == '\t')
                throw new HubProtocolException(400, "bad_request", "folded request headers are not supported", method, pathForError);
            int colon = line.IndexOf(':');
            if (colon <= 0)
                throw new HubProtocolException(400, "bad_request", "malformed request header", method, pathForError);
            string name = line[..colon];
            if (!IsHeaderToken(name))
                throw new HubProtocolException(400, "bad_request", "invalid request header name", method, pathForError);
            string value = line[(colon + 1)..].Trim(' ', '\t');
            foreach (char ch in value)
            {
                if (ch == '\t') continue;
                if (ch < 0x20 || ch == 0x7F)
                    throw new HubProtocolException(400, "bad_request", "invalid request header value", method, pathForError);
            }
            if (!headers.TryGetValue(name, out List<string>? values))
            {
                values = new List<string>(1);
                headers[name] = values;
            }
            values.Add(value);
        }

        bool keepAlive = version == "HTTP/1.1";
        if (headers.TryGetValue("Connection", out List<string>? connectionValues))
        {
            foreach (string headerValue in connectionValues)
            {
                foreach (string tokenRaw in headerValue.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    string token = tokenRaw.Trim();
                    if (token.Equals("close", StringComparison.OrdinalIgnoreCase)) keepAlive = false;
                    else if (token.Equals("keep-alive", StringComparison.OrdinalIgnoreCase) && version == "HTTP/1.0") keepAlive = true;
                    else if (token.Equals("upgrade", StringComparison.OrdinalIgnoreCase))
                        throw new HubProtocolException(400, "bad_request", "connection upgrades are not supported", method, pathForError);
                }
            }
        }

        HubApiException? protocolError = null;
        string expectedHost = LoopbackHost + ":" + Volatile.Read(ref _port).ToString(CultureInfo.InvariantCulture);
        if (!headers.TryGetValue("Host", out List<string>? hostValues) || hostValues.Count != 1 ||
            !string.Equals(hostValues[0], expectedHost, StringComparison.Ordinal))
        {
            protocolError = new HubApiException(403, "invalid_host", "Host must be " + expectedHost);
        }
        else if (headers.ContainsKey("Origin"))
        {
            protocolError = new HubApiException(403, "origin_forbidden", "Origin header is forbidden");
        }
        else if (headers.ContainsKey("Transfer-Encoding"))
        {
            protocolError = new HubApiException(400, "bad_request", "Transfer-Encoding is not supported");
        }
        else if (headers.ContainsKey("Upgrade"))
        {
            protocolError = new HubApiException(400, "bad_request", "connection upgrades are not supported");
        }
        else if (HasProxyHeader(headers))
        {
            protocolError = new HubApiException(400, "bad_request", "proxy headers are not supported");
        }

        long? contentLength = null;
        if (protocolError is null)
        {
            if (headers.TryGetValue("Content-Length", out List<string>? contentLengths))
            {
                if (contentLengths.Count != 1 || !IsAsciiDigits(contentLengths[0]) ||
                    !long.TryParse(contentLengths[0], NumberStyles.None, CultureInfo.InvariantCulture, out long parsed))
                {
                    protocolError = new HubApiException(400, "bad_request", "invalid Content-Length");
                }
                else
                {
                    contentLength = parsed;
                }
            }
        }

        bool expectContinue = false;
        if (protocolError is null && headers.TryGetValue("Expect", out List<string>? expectValues))
        {
            if (expectValues.Count != 1 || !expectValues[0].Equals("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                protocolError = new HubApiException(400, "bad_request", "unsupported Expect header");
            }
            else
            {
                expectContinue = true;
            }
        }

        if (protocolError is not null) keepAlive = false;
        return new RequestHead(
            method, path, rawQuery, version, headers, keepAlive, protocolError, contentLength, expectContinue);
    }

    private static bool HasProxyHeader(Dictionary<string, List<string>> headers)
    {
        foreach (string name in headers.Keys)
        {
            if (name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Forwarded", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Via", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsHeaderToken(string value)
    {
        if (value.Length == 0) return false;
        foreach (char ch in value)
        {
            bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') ||
                      ch is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or '`' or '|' or '~';
            if (!ok) return false;
        }
        return true;
    }

    private async Task DrainAndShutdownAsync(TcpClient client, NetworkStream stream, TimeSpan timeout)
    {
        try { client.Client.Shutdown(SocketShutdown.Send); } catch { /* ignore */ }
        try
        {
            using var cts = new CancellationTokenSource(timeout);
            byte[] scratch = new byte[1024];
            int total = 0;
            while (total < MaxBodyBytes + 65536)
            {
                int read = await stream.ReadAsync(scratch.AsMemory(), cts.Token).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
            }
        }
        catch
        {
            // Draining is only to avoid a reset after an overload response.
        }
    }

    private enum TokenRole
    {
        None,
        Provider,
        Read,
        Manage,
        Bridge,
    }

    private sealed record OutgoingResponse(int StatusCode, byte[] Body, IReadOnlyDictionary<string, string>? Headers);

    private sealed record RequestHead(
        string Method,
        string Path,
        string RawQuery,
        string Version,
        Dictionary<string, List<string>> Headers,
        bool KeepAlive,
        HubApiException? ProtocolError,
        long? ContentLength,
        bool ExpectContinue);

    private sealed class HttpRequest
    {
        private readonly RequestHead _head;
        private readonly Stream _stream;
        private readonly ConnectionReader _reader;
        private readonly CancellationToken _connectionToken;
        private bool _continueSent;

        public HttpRequest(RequestHead head, Stream stream, ConnectionReader reader, CancellationToken connectionToken)
        {
            _head = head;
            _stream = stream;
            _reader = reader;
            _connectionToken = connectionToken;
        }

        public string Method => _head.Method;
        public string Path => _head.Path;
        public string RawQuery => _head.RawQuery;
        public long? ContentLength => _head.ContentLength;
        public bool BodyRead { get; set; }
        public bool ForceClose { get; set; }

        public IReadOnlyList<string>? HeaderValues(string name) =>
            _head.Headers.TryGetValue(name, out List<string>? values) ? values : null;

        public bool HasHeader(string name) => _head.Headers.ContainsKey(name);

        public IReadOnlyDictionary<string, string> HeadersForRuntime()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, List<string>> pair in _head.Headers)
                result[pair.Key] = string.Join(", ", pair.Value);
            return result;
        }

        public async Task<byte[]> ReadBodyAsync(bool required, bool requireJsonContentType)
        {
            if (requireJsonContentType)
                EnsureJsonContentType();

            if (_head.ContentLength is null)
            {
                BodyRead = true;
                if (required)
                    throw new HubApiException(411, "length_required", "Content-Length is required");
                return Array.Empty<byte>();
            }

            long length = _head.ContentLength.Value;
            if (length > MaxBodyBytes)
            {
                ForceClose = true;
                throw new HubApiException(413, "payload_too_large", "request body exceeds 262144 bytes");
            }
            if (length == 0)
            {
                BodyRead = true;
                return Array.Empty<byte>();
            }

            if (_head.ExpectContinue && !_continueSent)
            {
                _continueSent = true;
                byte[] continueBytes = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                using var continueCts = CancellationTokenSource.CreateLinkedTokenSource(_connectionToken);
                continueCts.CancelAfter(WriteTimeout);
                await _stream.WriteAsync(continueBytes, continueCts.Token).ConfigureAwait(false);
                await _stream.FlushAsync(continueCts.Token).ConfigureAwait(false);
            }

            byte[] body;
            try
            {
                using var bodyCts = CancellationTokenSource.CreateLinkedTokenSource(_connectionToken);
                bodyCts.CancelAfter(BodyTimeout);
                body = await _reader.ReadExactlyAsync((int)length, bodyCts.Token).ConfigureAwait(false);
            }
            catch (EndOfStreamException)
            {
                ForceClose = true;
                throw new RequestIncompleteException();
            }
            catch (OperationCanceledException) when (!_connectionToken.IsCancellationRequested)
            {
                ForceClose = true;
                throw;
            }
            catch (IOException)
            {
                ForceClose = true;
                throw new RequestIncompleteException();
            }

            BodyRead = true;
            return body;
        }

        private void EnsureJsonContentType()
        {
            IReadOnlyList<string>? values = HeaderValues("Content-Type");
            if (values is null || values.Count != 1)
                throw new HubApiException(415, "unsupported_media_type", "Content-Type must be application/json");
            string raw = values[0];
            int semicolon = raw.IndexOf(';');
            string mediaType = (semicolon >= 0 ? raw[..semicolon] : raw).Trim();
            if (!mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase))
                throw new HubApiException(415, "unsupported_media_type", "Content-Type must be application/json");
        }
    }

    private sealed class ConnectionReader
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[8192];
        private int _position;
        private int _length;

        public ConnectionReader(Stream stream)
        {
            _stream = stream;
        }

        private async Task<int> FillAsync(CancellationToken ct)
        {
            _position = 0;
            _length = await _stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
            return _length;
        }

        public async Task<string?> ReadLineAsync(int maxBytes, CancellationToken ct)
        {
            using var collected = new MemoryStream();
            while (true)
            {
                if (_position >= _length)
                {
                    int filled = await FillAsync(ct).ConfigureAwait(false);
                    if (filled == 0)
                    {
                        if (collected.Length == 0) return null;
                        throw new HubProtocolException(400, "bad_request", "unexpected end of HTTP line");
                    }
                }

                byte value = _buffer[_position++];
                if (value == (byte)'\n')
                {
                    byte[] bytes = collected.ToArray();
                    int length = bytes.Length;
                    if (length > 0 && bytes[length - 1] == (byte)'\r') length--;
                    for (int i = 0; i < length; i++)
                    {
                        if (bytes[i] == (byte)'\r')
                            throw new HubProtocolException(400, "bad_request", "bare carriage return in HTTP line");
                    }
                    if (length == 0) return "";
                    try
                    {
                        return StrictUtf8.GetString(bytes, 0, length);
                    }
                    catch (DecoderFallbackException)
                    {
                        throw new HubProtocolException(400, "bad_request", "HTTP headers must be strict UTF-8");
                    }
                }

                if (collected.Length >= maxBytes)
                    throw new HubProtocolException(400, "bad_request", "HTTP line exceeds limit");
                collected.WriteByte(value);
            }
        }

        public async Task<byte[]> ReadExactlyAsync(int count, CancellationToken ct)
        {
            byte[] result = new byte[count];
            int offset = 0;
            while (offset < count)
            {
                if (_position < _length)
                {
                    int take = Math.Min(_length - _position, count - offset);
                    Buffer.BlockCopy(_buffer, _position, result, offset, take);
                    _position += take;
                    offset += take;
                    continue;
                }
                int read = await _stream.ReadAsync(result.AsMemory(offset, count - offset), ct).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
            return result;
        }

        public async Task DrainAvailableAsync(TimeSpan timeout, CancellationToken ct)
        {
            _position = _length = 0;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeout);
                byte[] scratch = new byte[1024];
                int total = 0;
                while (total < MaxBodyBytes + 65536)
                {
                    int read = await _stream.ReadAsync(scratch.AsMemory(), cts.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                }
            }
            catch
            {
                // Draining unread bytes before close is best-effort.
            }
        }
    }

    private sealed class HubProtocolException : Exception
    {
        public HubProtocolException(int status, string code, string message, string? method = null, string? path = null)
            : base(message)
        {
            Status = status;
            Code = code;
            Method = method;
            Path = path;
        }

        public int Status { get; }
        public string Code { get; }
        public string? Method { get; }
        public string? Path { get; }
    }

    private sealed class RequestIncompleteException : Exception
    {
    }
}
