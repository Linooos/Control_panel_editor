using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Host;
using WinControlBar.Hub.Core.Legacy;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace HubHostTests;

internal sealed record HttpResult(
    int Status,
    byte[] Body,
    string Text,
    JsonElement? Json,
    IReadOnlyDictionary<string, string> Headers)
{
    public string? ErrorCode =>
        Json is { ValueKind: JsonValueKind.Object } root &&
        root.TryGetProperty("error", out JsonElement error) &&
        error.ValueKind == JsonValueKind.Object &&
        error.TryGetProperty("code", out JsonElement code) &&
        code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;

    public JsonElement? Error =>
        Json is { ValueKind: JsonValueKind.Object } root &&
        root.TryGetProperty("error", out JsonElement error) &&
        error.ValueKind == JsonValueKind.Object
            ? error
            : null;
}

internal sealed record RawHttpResponse(int Status, Dictionary<string, string> Headers, byte[] Body, string HeaderText);

internal sealed class FakeBridge : IBridgeServer
{
    public int Port { get; set; } = 43210;
    public bool IsRunning { get; set; } = true;
    public bool HookConnected { get; set; }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        IsRunning = false;
        return Task.CompletedTask;
    }

    public ValueTask SubmitLegacySnapshotAsync(ReadOnlyMemory<byte> snapshotFrameUtf8, long sequence, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        IsRunning = false;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeHook : IHookSupervisor
{
    public HookSupervisorStatus Status { get; set; } = new(true, true, 4321, false, null);

    public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class TestHub : IAsyncDisposable
{
    private int _disposed;
    public required string TempDir { get; init; }
    public required HubOptions Options { get; init; }
    public required HubRuntimeIdentity Identity { get; init; }
    public required DeploymentStore Store { get; init; }
    public required DeploymentManager Manager { get; init; }
    public required V4Runtime V4 { get; init; }
    public required LegacyRuntime Legacy { get; init; }
    public required HubLogger Logger { get; init; }
    public required RuntimeHttpHost Host { get; init; }
    public required DiscoveryPublisher Publisher { get; init; }
    public required HttpClient Client { get; init; }
    public FakeBridge? Bridge { get; init; }
    public FakeHook? Hook { get; init; }

    public string LogPath => Options.EffectiveLogFile!;
    public string HubJsonPath => Options.HubFile;
    public string BridgeJsonPath => Options.BridgeFile;
    public int Port => Host.Port;

    public static async Task<TestHub> StartAsync(
        bool noBridge = true,
        bool legacyProviderPublish = false,
        bool enableFakeHook = false,
        bool bridgeHookConnected = false,
        string? legacyCatalogFile = null)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wcb-hub-host-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var identity = HubRuntimeIdentity.CreateRandom();
        var options = new HubOptions
        {
            StateDir = tempDir,
            CatalogFile = legacyCatalogFile ?? Path.Combine(tempDir, "missing-legacy-catalog.json"),
            Port = 0,
            LeaseTtlSec = 6.0,
            NoBridge = noBridge,
            LegacyProviderPublish = legacyProviderPublish,
            NoLogFile = false,
            LogFile = Path.Combine(tempDir, "hub.log"),
            NoHook = !enableFakeHook,
            Background = true,
        };

        V4Catalog catalog = V4Catalog.Default;
        var store = new DeploymentStore(tempDir);
        var manager = new DeploymentManager(store, catalog);
        var v4 = new V4Runtime(manager, catalog, options.LeaseTtlSec);
        FakeBridge? bridge = noBridge
            ? null
            : new FakeBridge { Port = 43210, HookConnected = bridgeHookConnected, IsRunning = true };
        FakeHook? hook = enableFakeHook ? new FakeHook() : null;
        var legacy = new LegacyRuntime(new LegacyRuntimeOptions
        {
            HubInstanceId = identity.HubInstanceId,
            LeaseTtlSec = options.LeaseTtlSec,
            ProviderPublishEnabled = options.LegacyProviderPublish,
            CatalogFile = options.CatalogFile,
            HookConnected = () => bridge?.HookConnected ?? false,
            Log = _ => { },
        });

        var logger = new HubLogger(
            options.EffectiveLogFile,
            consoleEnabled: false,
            secrets: new[]
            {
                identity.ProviderToken,
                identity.ReadToken,
                identity.ManageToken,
                identity.BridgeToken,
            },
            stateDir: tempDir);

        var host = new RuntimeHttpHost(
            options,
            identity,
            v4,
            legacy,
            manager,
            store,
            logger,
            bridgeServer: bridge,
            hookSupervisor: hook,
            providerStatuses: () => v4.GetProviderStatuses()
                .Select(p => new HubProviderStatus(p.Id, p.Online, p.Registered, p.LeaseEpoch, p.LeaseExpiresAt))
                .ToArray(),
            deploymentCounts: () => new HubDeploymentCounts(
                manager.ActiveDeploymentCount,
                manager.RetiredDeploymentCount,
                manager.RetainedRevisionCount));

        DiscoveryPublisher? publisher = null;
        try
        {
            publisher = DiscoveryPublisher.Acquire(options, identity);
            await host.StartAsync();
            publisher.Publish(host.Port, bridge?.Port, HubHostMetadata.ReadLegacyCatalog(legacy));
        }
        catch
        {
            publisher?.Dispose();
            await host.DisposeAsync();
            logger.Dispose();
            throw;
        }

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromSeconds(20),
        };
        var client = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri("http://127.0.0.1:" + host.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Timeout = TimeSpan.FromSeconds(5),
        };

        return new TestHub
        {
            TempDir = tempDir,
            Options = options,
            Identity = identity,
            Store = store,
            Manager = manager,
            V4 = v4,
            Legacy = legacy,
            Logger = logger,
            Host = host,
            Publisher = publisher,
            Client = client,
            Bridge = bridge,
            Hook = hook,
        };
    }

    public async Task<HttpResult> SendAsync(
        HttpMethod method,
        string pathAndQuery,
        string? bearer = null,
        string? body = null,
        string? contentType = "application/json",
        string? bridgeToken = null,
        string? rawAuthorization = null,
        string? origin = null,
        string? hostOverride = null,
        IReadOnlyDictionary<string, string>? extraHeaders = null)
    {
        using var request = new HttpRequestMessage(method, pathAndQuery);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (rawAuthorization is not null)
            request.Headers.TryAddWithoutValidation("Authorization", rawAuthorization);
        else if (bearer is not null)
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
        if (bridgeToken is not null)
            request.Headers.TryAddWithoutValidation("X-WCB-Bridge-Token", bridgeToken);
        if (origin is not null)
            request.Headers.TryAddWithoutValidation("Origin", origin);
        if (hostOverride is not null)
            request.Headers.Host = hostOverride;
        if (extraHeaders is not null)
        {
            foreach (var header in extraHeaders)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        if (body is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body);
            var content = new ByteArrayContent(bytes);
            if (contentType is not null && contentType != "__omit__")
                content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            request.Content = content;
        }

        using HttpResponseMessage response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
        byte[] raw = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        string text = Encoding.UTF8.GetString(raw);
        JsonElement? json = null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            json = doc.RootElement.Clone();
        }
        catch
        {
            // Non-JSON responses are preserved in Text/raw for diagnostics.
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in response.Headers) headers[header.Key] = string.Join(",", header.Value);
        foreach (var header in response.Content.Headers) headers[header.Key] = string.Join(",", header.Value);
        return new HttpResult((int)response.StatusCode, raw, text, json, headers);
    }

    public Task<HttpResult> GetAsync(
        string path,
        string? bearer = null,
        string? rawAuthorization = null,
        IReadOnlyDictionary<string, string>? extraHeaders = null) =>
        SendAsync(HttpMethod.Get, path, bearer: bearer, rawAuthorization: rawAuthorization, extraHeaders: extraHeaders);

    public Task<HttpResult> JsonPostAsync(string path, string? bearer, string body, string? contentType = "application/json") =>
        SendAsync(HttpMethod.Post, path, bearer: bearer, body: body, contentType: contentType);

    public Task<HttpResult> JsonPutAsync(string path, string? bearer, string body, string? contentType = "application/json") =>
        SendAsync(HttpMethod.Put, path, bearer: bearer, body: body, contentType: contentType);

    public RawConnection ConnectRaw()
    {
        return RawConnection.ConnectAsync(Host.Port).GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Client.Dispose();
        await Host.DisposeAsync().ConfigureAwait(false);
        try { Legacy.Stop(); } catch { /* ignore */ }
        Publisher.Dispose();
        Logger.Dispose();
        try { V4.Dispose(); } catch { /* ignore */ }
    }

    public void CleanupDirectory()
    {
        try
        {
            if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true);
        }
        catch
        {
            // Best-effort test cleanup.
        }
    }
}

internal sealed class RawConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    private RawConnection(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
    }

    public static async Task<RawConnection> ConnectAsync(int port)
    {
        var client = new TcpClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
        client.NoDelay = true;
        return new RawConnection(client);
    }

    public async Task SendAsync(string requestText)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(requestText);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _stream.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
        await _stream.FlushAsync(cts.Token).ConfigureAwait(false);
    }

    public async Task SendBytesAsync(byte[] bytes)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _stream.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
        await _stream.FlushAsync(cts.Token).ConfigureAwait(false);
    }

    public async Task<RawHttpResponse> ReadResponseAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var headerBytes = new List<byte>(512);
        var one = new byte[1];
        while (true)
        {
            int read = await _stream.ReadAsync(one.AsMemory(0, 1), cts.Token).ConfigureAwait(false);
            if (read == 0) throw new IOException("EOF before HTTP response headers");
            headerBytes.Add(one[0]);
            if (headerBytes.Count > 65536) throw new IOException("HTTP response headers too large");
            int n = headerBytes.Count;
            if (n >= 4 && headerBytes[n - 4] == '\r' && headerBytes[n - 3] == '\n' &&
                headerBytes[n - 2] == '\r' && headerBytes[n - 1] == '\n')
            {
                break;
            }
        }

        string headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        string[] statusParts = lines[0].Split(' ', 3);
        if (statusParts.Length < 2 || !int.TryParse(statusParts[1], out int status))
            throw new IOException("malformed HTTP status line: " + lines[0]);
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;
            headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
        }
        int contentLength = headers.TryGetValue("Content-Length", out string? cl) && int.TryParse(cl, out int parsed)
            ? parsed
            : 0;
        byte[] body = new byte[contentLength];
        int offset = 0;
        while (offset < contentLength)
        {
            int read = await _stream.ReadAsync(body.AsMemory(offset, contentLength - offset), cts.Token).ConfigureAwait(false);
            if (read == 0) throw new IOException("EOF before HTTP response body");
            offset += read;
        }
        return new RawHttpResponse(status, headers, body, headerText);
    }

    public async Task<bool> WaitForEofAsync(int timeoutMs = 1000)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            byte[] scratch = new byte[64];
            while (true)
            {
                int read = await _stream.ReadAsync(scratch.AsMemory(), cts.Token).ConfigureAwait(false);
                if (read == 0) return true;
            }
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try { _stream.Dispose(); } catch { /* ignore */ }
        try { _client.Dispose(); } catch { /* ignore */ }
    }
}
