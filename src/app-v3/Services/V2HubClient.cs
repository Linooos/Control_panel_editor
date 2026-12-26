using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace WinControlBar.App.Services;

public enum V2HubViewState
{
    Ok,
    NoDiscovery,
    InvalidDiscovery,
    Unavailable,
    Unauthorized,
    Incompatible
}

public sealed class V2CatalogView
{
    [JsonPropertyName("available")] public bool Available { get; set; }
    [JsonPropertyName("version")] public string? Version { get; set; }
    [JsonPropertyName("hash")] public string? Hash { get; set; }
}

public sealed class V2ProviderView
{
    [JsonPropertyName("provider")] public string Provider { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("online")] public bool Online { get; set; }
}

public sealed class V2ItemView
{
    [JsonPropertyName("slot")] public string Slot { get; set; } = "";
    [JsonPropertyName("primitive")] public string Primitive { get; set; } = "";
    [JsonPropertyName("props")] public Dictionary<string, JsonElement>? Props { get; set; }
}

public sealed class V2RowView
{
    [JsonPropertyName("provider")] public string Provider { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("online")] public bool Online { get; set; }
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("template")] public string Template { get; set; } = "";
    [JsonPropertyName("items")] public List<V2ItemView> Items { get; set; } = new();
    [JsonPropertyName("layoutRev")] public long LayoutRev { get; set; }
    [JsonPropertyName("leaseEpoch")] public long LeaseEpoch { get; set; }
}

public sealed class V2TileView
{
    [JsonPropertyName("provider")] public string Provider { get; set; } = "";
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    [JsonPropertyName("online")] public bool Online { get; set; }
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("glyph")] public string Glyph { get; set; } = "";
    [JsonPropertyName("active")] public bool? Active { get; set; }
}

public sealed class V2AppSnapshotView
{
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; }
    [JsonPropertyName("seq")] public long Seq { get; set; }
    [JsonPropertyName("capturedAt")] public string CapturedAt { get; set; } = "";
    [JsonPropertyName("hookConnected")] public bool HookConnected { get; set; }
    [JsonPropertyName("catalog")] public V2CatalogView Catalog { get; set; } = new();
    [JsonPropertyName("leaseTtlSec")] public double LeaseTtlSec { get; set; }
    [JsonPropertyName("providers")] public List<V2ProviderView> Providers { get; set; } = new();
    [JsonPropertyName("rows")] public List<V2RowView> Rows { get; set; } = new();
    [JsonPropertyName("tiles")] public List<V2TileView> Tiles { get; set; } = new();
    [JsonPropertyName("truncated")] public bool Truncated { get; set; }
}

public sealed record V2HubPollResult(V2HubViewState State, V2AppSnapshotView? Snapshot, string? ErrorCode)
{
    public bool IsOk => State == V2HubViewState.Ok && Snapshot != null;
}

public sealed record V2CatalogFetchResult(V2HubViewState State, JsonElement? Document, string? ErrorCode);

/// <summary>
/// Read-only v3 App client. Only uses the dedicated readToken from hub.json
/// against loopback /v2/app/snapshot; never sends the write token, never logs
/// discovery or snapshot content.
/// </summary>
public sealed class V2HubClient
{
    private const int MaxDiscoveryBytes = 64 * 1024;
    private const int MaxSnapshotBytes = 256 * 1024 + 4096;
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}\\z", RegexOptions.CultureInvariant);
    private readonly string _discoveryPath;
    private readonly HttpClient _http;

    public V2HubClient(string? discoveryPath = null)
    {
        _discoveryPath = discoveryPath ?? DefaultDiscoveryPath();
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(1.5),
            PooledConnectionLifetime = TimeSpan.FromSeconds(30)
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(1800), MaxResponseContentBufferSize = MaxSnapshotBytes };
    }

    public static string DefaultDiscoveryPath()
    {
        var env = Environment.GetEnvironmentVariable("WCB_V2_HUB_FILE");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinControlBarDeck", "v2", "hub.json");
    }

    private sealed class DiscoveryDoc
    {
        [JsonPropertyName("api")] public int Api { get; set; }
        [JsonPropertyName("port")] public int Port { get; set; }
        [JsonPropertyName("readToken")] public string? ReadToken { get; set; }
    }

    public async Task<V2HubPollResult> FetchAsync(CancellationToken ct = default)
    {
        DiscoveryDoc? disc;
        try
        {
            if (!File.Exists(_discoveryPath)) return new(V2HubViewState.NoDiscovery, null, "no_hub_discovery");
            var bytes = await ReadLimitedFileAsync(_discoveryPath, MaxDiscoveryBytes, ct);
            if (bytes == null) return new(V2HubViewState.InvalidDiscovery, null, "discovery_too_large");
            disc = JsonSerializer.Deserialize<DiscoveryDoc>(bytes);
        }
        catch (OperationCanceledException) { return new(V2HubViewState.Unavailable, null, "canceled"); }
        catch (JsonException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_invalid_json"); }
        catch (IOException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_read_failed"); }
        catch (UnauthorizedAccessException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_unreadable"); }
        if (disc == null || disc.Api != 2 || disc.Port < 1 || disc.Port > 65535 ||
            disc.ReadToken == null || !Hex64.IsMatch(disc.ReadToken))
            return new(V2HubViewState.InvalidDiscovery, null, "discovery_fields_invalid");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{disc.Port}/v2/app/snapshot");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", disc.ReadToken);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return new(V2HubViewState.Unauthorized, null, "read_token_rejected");
            if ((int)resp.StatusCode == 503)
                return new(V2HubViewState.Unavailable, null, "projection_unavailable_503");
            if (!resp.IsSuccessStatusCode)
                return new(V2HubViewState.Unavailable, null, "hub_http_" + (int)resp.StatusCode);
            if (resp.Content.Headers.ContentLength is long len && len > MaxSnapshotBytes)
                return new(V2HubViewState.Incompatible, null, "projection_too_large");
            var body = await ReadLimitedStreamAsync(await resp.Content.ReadAsStreamAsync(ct), MaxSnapshotBytes, ct);
            if (body == null) return new(V2HubViewState.Incompatible, null, "projection_too_large");
            var snap = JsonSerializer.Deserialize<V2AppSnapshotView>(body);
            if (snap == null || snap.SchemaVersion != 1 || snap.Rows == null || snap.Tiles == null || snap.Providers == null || snap.Catalog == null)
                return new(V2HubViewState.Incompatible, null, "projection_schema_incompatible");
            return new(V2HubViewState.Ok, snap, null);
        }
        catch (OperationCanceledException) { return new(V2HubViewState.Unavailable, null, "timeout"); }
        catch (HttpRequestException) { return new(V2HubViewState.Unavailable, null, "connect_failed"); }
        catch (JsonException) { return new(V2HubViewState.Incompatible, null, "projection_invalid_json"); }
        catch (IOException) { return new(V2HubViewState.Unavailable, null, "response_read_failed"); }
    }

    public async Task<V2CatalogFetchResult> FetchCatalogAsync(CancellationToken ct = default)
    {
        const int maxCatalogBytes = 1024 * 1024;
        DiscoveryDoc? disc;
        try
        {
            if (!File.Exists(_discoveryPath)) return new(V2HubViewState.NoDiscovery, null, "no_hub_discovery");
            var bytes = await ReadLimitedFileAsync(_discoveryPath, MaxDiscoveryBytes, ct);
            if (bytes == null) return new(V2HubViewState.InvalidDiscovery, null, "discovery_too_large");
            disc = JsonSerializer.Deserialize<DiscoveryDoc>(bytes);
        }
        catch (OperationCanceledException) { return new(V2HubViewState.Unavailable, null, "canceled"); }
        catch (JsonException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_invalid_json"); }
        catch (IOException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_read_failed"); }
        catch (UnauthorizedAccessException) { return new(V2HubViewState.InvalidDiscovery, null, "discovery_unreadable"); }
        if (disc == null || disc.Api != 2 || disc.Port < 1 || disc.Port > 65535 ||
            disc.ReadToken == null || !Hex64.IsMatch(disc.ReadToken))
            return new(V2HubViewState.InvalidDiscovery, null, "discovery_fields_invalid");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{disc.Port}/v2/catalog");
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", disc.ReadToken);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
                return new(V2HubViewState.Unauthorized, null, "read_token_rejected");
            if ((int)resp.StatusCode == 503)
                return new(V2HubViewState.Unavailable, null, "catalog_unavailable_503");
            if (!resp.IsSuccessStatusCode)
                return new(V2HubViewState.Unavailable, null, "hub_http_" + (int)resp.StatusCode);
            if (resp.Content.Headers.ContentLength is long len && len > maxCatalogBytes)
                return new(V2HubViewState.Incompatible, null, "catalog_too_large");
            var body = await ReadLimitedStreamAsync(await resp.Content.ReadAsStreamAsync(ct), maxCatalogBytes, ct);
            if (body == null) return new(V2HubViewState.Incompatible, null, "catalog_too_large");
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new(V2HubViewState.Incompatible, null, "catalog_schema_incompatible");
            if (!doc.RootElement.TryGetProperty("catalogHash", out var ch) || ch.ValueKind != JsonValueKind.String ||
                !doc.RootElement.TryGetProperty("schemaVersion", out var sv) || sv.ValueKind != JsonValueKind.Number ||
                !sv.TryGetInt32(out var schema) || schema != 2)
                return new(V2HubViewState.Incompatible, null, "catalog_schema_incompatible");
            return new(V2HubViewState.Ok, doc.RootElement.Clone(), null);
        }
        catch (OperationCanceledException) { return new(V2HubViewState.Unavailable, null, "timeout"); }
        catch (HttpRequestException) { return new(V2HubViewState.Unavailable, null, "connect_failed"); }
        catch (JsonException) { return new(V2HubViewState.Incompatible, null, "catalog_invalid_json"); }
        catch (IOException) { return new(V2HubViewState.Unavailable, null, "response_read_failed"); }
    }

    private static async Task<byte[]?> ReadLimitedFileAsync(string path, int limit, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, true);
        if (fs.Length > limit) return null;
        return await ReadLimitedStreamAsync(fs, limit, ct);
    }

    private static async Task<byte[]?> ReadLimitedStreamAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), ct)) > 0)
        {
            if (ms.Length + n > limit) return null;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }
}
