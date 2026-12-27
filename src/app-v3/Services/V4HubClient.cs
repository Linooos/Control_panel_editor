using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Services;

public enum V4HubViewState
{
    NoDiscovery,
    InvalidDiscovery,
    Unauthorized,
    Unavailable,
    Incompatible,
    Ok
}

public sealed record V4HubPollResult(V4HubViewState State, V4SnapshotView? Snapshot, string? ErrorCode)
{
    public bool IsOk => State == V4HubViewState.Ok && Snapshot != null;
}

public sealed record V4CatalogFetchResult(V4HubViewState State, ControlCatalogV4? Catalog, string? ErrorCode)
{
    public bool IsOk => State == V4HubViewState.Ok && Catalog != null;
}

public sealed class V4PropsView
{
    public bool? Visible { get; init; }
    public bool? Enabled { get; init; }
    public bool? Busy { get; init; }
    public string? AutomationName { get; init; }
    public string? Status { get; init; }
    public string? StatusText { get; init; }
    public string? ErrorCode { get; init; }
    public string? Variant { get; init; }
    public string? Glyph { get; init; }
    public string? Label { get; init; }
    public bool? Checked { get; init; }
    public string? MoreGlyph { get; init; }
    public bool? MoreEnabled { get; init; }
    public string? Size { get; init; }
    public string? Tone { get; init; }
    public string? Text { get; init; }
    public string? Typography { get; init; }
    public int? MaxLines { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public double? Value { get; init; }
    public string? Unit { get; init; }
    public bool? ShowValue { get; init; }
    public string? Mode { get; init; }
    public double? Width { get; init; }
    public bool? Grow { get; init; }

    public bool EffectiveVisible => Visible ?? true;
    public bool EffectiveEnabled => Enabled ?? true;
    public bool EffectiveBusy => Busy ?? false;
    public bool EffectiveShowValue => ShowValue ?? true;
    public bool EffectiveMoreEnabled => MoreEnabled ?? true;
    public double EffectiveWidth => Width ?? 0.0;
    public bool EffectiveGrow => Grow ?? false;
}

public sealed class V4PendingView
{
    public string OpId { get; init; } = "";
    public string Type { get; init; } = "";
    public bool? DesiredToggle { get; init; }
    public double? DesiredValue { get; init; }
    public double Deadline { get; init; }
}

public sealed class V4ItemView
{
    public string Id { get; init; } = "";
    public string Slot { get; init; } = "";
    public string Kind { get; init; } = "";
    public long StateRev { get; init; }
    public string? AckOpId { get; init; }
    public V4PropsView Props { get; init; } = new();
    public V4PendingView? Pending { get; init; }
}

public sealed class V4GroupView
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public IReadOnlyList<V4ItemView> Items { get; init; } = Array.Empty<V4ItemView>();
}

public sealed class V4ProviderView
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Order { get; init; }
    public bool Online { get; init; }
    public IReadOnlyList<V4GroupView> Groups { get; init; } = Array.Empty<V4GroupView>();
}

public sealed class V4SnapshotView
{
    public int SchemaVersion { get; init; }
    public long Seq { get; init; }
    public bool Truncated { get; init; }
    public IReadOnlyList<V4ProviderView> Providers { get; init; } = Array.Empty<V4ProviderView>();
}

/// <summary>
/// Read-only v4 App client. Only reads the dedicated readToken from hub.json and
/// performs loopback GETs against /v4/catalog and /v4/snapshot. The write token is
/// never read, never sent and never logged; no write route is exposed here.
/// Catalog and snapshot payloads both pass through ControlV4Validator.
/// </summary>
public sealed class V4HubClient : IDisposable
{
    public const int MaxDiscoveryBytes = 64 * 1024;
    public const int MaxSnapshotBytes = ControlV4Validator.MaxFrameBytes;
    public const int MaxCatalogBytes = ControlV4Validator.MaxCatalogBytes;

    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMilliseconds(1800);
    private static readonly TimeSpan MaxConnectTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly Regex Hex64 = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);

    private readonly string _discoveryPath;
    private readonly HttpClient _http;

    public V4HubClient(string? discoveryPath = null, TimeSpan? requestTimeout = null)
    {
        _discoveryPath = string.IsNullOrWhiteSpace(discoveryPath)
            ? DefaultDiscoveryPath()
            : discoveryPath;
        TimeSpan timeout = requestTimeout ?? DefaultRequestTimeout;
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = timeout < MaxConnectTimeout ? timeout : MaxConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout,
            MaxResponseContentBufferSize = MaxSnapshotBytes,
        };
    }

    public static string DefaultDiscoveryPath()
    {
        string? env = Environment.GetEnvironmentVariable("WCB_V4_HUB_FILE");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        env = Environment.GetEnvironmentVariable("WCB_V2_HUB_FILE");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinControlBarDeck", "v2", "hub.json");
    }

    public Task<V4HubPollResult> FetchAsync(CancellationToken ct = default) => FetchSnapshotAsync(ct);

    public async Task<V4HubPollResult> FetchSnapshotAsync(CancellationToken ct = default)
    {
        DiscoveryLoad discovery = await LoadDiscoveryAsync(ct).ConfigureAwait(false);
        if (discovery.State != V4HubViewState.Ok)
            return new V4HubPollResult(discovery.State, null, discovery.ErrorCode);

        HttpBodyResult fetched = await GetJsonBytesAsync(
            "/v4/snapshot", MaxSnapshotBytes, "snapshot", discovery.Port, discovery.Token, ct)
            .ConfigureAwait(false);
        if (fetched.State != V4HubViewState.Ok)
            return new V4HubPollResult(fetched.State, null, fetched.ErrorCode);

        try
        {
            V4SnapshotView snapshot = V4SnapshotParser.Parse(fetched.Body!);
            return new V4HubPollResult(V4HubViewState.Ok, snapshot, null);
        }
        catch (V4SnapshotSchemaException ex)
        {
            return new V4HubPollResult(V4HubViewState.Incompatible, null, ex.Code);
        }
    }

    public async Task<V4CatalogFetchResult> FetchCatalogAsync(CancellationToken ct = default)
    {
        DiscoveryLoad discovery = await LoadDiscoveryAsync(ct).ConfigureAwait(false);
        if (discovery.State != V4HubViewState.Ok)
            return new V4CatalogFetchResult(discovery.State, null, discovery.ErrorCode);

        HttpBodyResult fetched = await GetJsonBytesAsync(
            "/v4/catalog", MaxCatalogBytes, "catalog", discovery.Port, discovery.Token, ct)
            .ConfigureAwait(false);
        if (fetched.State != V4HubViewState.Ok)
            return new V4CatalogFetchResult(fetched.State, null, fetched.ErrorCode);

        try
        {
            ControlCatalogV4 catalog = ControlV4Validator.ParseCatalog(fetched.Body!);
            return new V4CatalogFetchResult(V4HubViewState.Ok, catalog, null);
        }
        catch (ControlV4Exception ex)
        {
            string code = ex.Code switch
            {
                "frame_too_large" => "catalog_too_large",
                "invalid_version" => "catalog_schema_incompatible",
                _ => "catalog_invalid",
            };
            return new V4CatalogFetchResult(V4HubViewState.Incompatible, null, code);
        }
    }

    private sealed record DiscoveryLoad(V4HubViewState State, int Port, string Token, string? ErrorCode)
    {
        public static DiscoveryLoad Fail(V4HubViewState state, string code) =>
            new(state, 0, "", code);
    }

    private sealed record HttpBodyResult(V4HubViewState State, byte[]? Body, string? ErrorCode);

    private async Task<DiscoveryLoad> LoadDiscoveryAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(_discoveryPath))
                return DiscoveryLoad.Fail(V4HubViewState.NoDiscovery, "no_hub_discovery");

            byte[]? bytes = await ReadLimitedFileAsync(_discoveryPath, MaxDiscoveryBytes, ct).ConfigureAwait(false);
            if (bytes == null)
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_too_large");

            using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");
            }

            if (!root.TryGetProperty("api", out JsonElement apiElement) ||
                !TryGetStrictInteger(apiElement, out long api) ||
                api != 2)
            {
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");
            }

            if (!root.TryGetProperty("port", out JsonElement portElement) ||
                !TryGetStrictInteger(portElement, out long port) ||
                port < 1 || port > 65535)
            {
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");
            }

            if (!root.TryGetProperty("readToken", out JsonElement tokenElement) ||
                tokenElement.ValueKind != JsonValueKind.String)
            {
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");
            }
            string token = tokenElement.GetString() ?? "";
            if (!Hex64.IsMatch(token))
                return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_fields_invalid");

            return new DiscoveryLoad(V4HubViewState.Ok, (int)port, token, null);
        }
        catch (OperationCanceledException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.Unavailable, "canceled");
        }
        catch (JsonException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_invalid_json");
        }
        catch (FileNotFoundException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.NoDiscovery, "no_hub_discovery");
        }
        catch (DirectoryNotFoundException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.NoDiscovery, "no_hub_discovery");
        }
        catch (IOException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_read_failed");
        }
        catch (UnauthorizedAccessException)
        {
            return DiscoveryLoad.Fail(V4HubViewState.InvalidDiscovery, "discovery_unreadable");
        }
    }

    private async Task<HttpBodyResult> GetJsonBytesAsync(
        string path, int maxBytes, string resource, int port, string token, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested)
                return new HttpBodyResult(V4HubViewState.Unavailable, null, "canceled");

            var uri = new Uri($"http://127.0.0.1:{port}{path}", UriKind.Absolute);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new HttpBodyResult(V4HubViewState.Unauthorized, null, "read_token_rejected");
            if ((int)response.StatusCode == 503)
                return new HttpBodyResult(V4HubViewState.Unavailable, null, resource + "_unavailable_503");
            if (!response.IsSuccessStatusCode)
                return new HttpBodyResult(
                    V4HubViewState.Unavailable,
                    null,
                    "hub_http_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));

            long? declared = response.Content.Headers.ContentLength;
            if (declared is long length && length > maxBytes)
                return new HttpBodyResult(V4HubViewState.Incompatible, null, resource + "_too_large");

            await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            byte[]? body = await ReadLimitedStreamAsync(stream, maxBytes, ct).ConfigureAwait(false);
            if (body == null)
                return new HttpBodyResult(V4HubViewState.Incompatible, null, resource + "_too_large");

            return new HttpBodyResult(V4HubViewState.Ok, body, null);
        }
        catch (OperationCanceledException)
        {
            return new HttpBodyResult(
                V4HubViewState.Unavailable,
                null,
                ct.IsCancellationRequested ? "canceled" : "timeout");
        }
        catch (HttpRequestException)
        {
            return new HttpBodyResult(V4HubViewState.Unavailable, null, "connect_failed");
        }
        catch (IOException)
        {
            return new HttpBodyResult(V4HubViewState.Unavailable, null, "response_read_failed");
        }
    }

    private static async Task<byte[]?> ReadLimitedFileAsync(string path, int limit, CancellationToken ct)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > limit) return null;
        return await ReadLimitedStreamAsync(stream, limit, ct).ConfigureAwait(false);
    }

    private static async Task<byte[]?> ReadLimitedStreamAsync(Stream stream, int limit, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > limit) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    private static bool TryGetStrictInteger(JsonElement element, out long value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number) return false;
        string raw = element.GetRawText();
        foreach (char ch in raw)
        {
            if (ch is '.' or 'e' or 'E') return false;
        }
        return element.TryGetInt64(out value);
    }

    public void Dispose() => _http.Dispose();
}

internal sealed class V4SnapshotSchemaException : Exception
{
    public V4SnapshotSchemaException(string code) : base(code)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// Validates the closed v4 snapshot envelope plus provider/group/item/pending
/// fields. Group contents are stripped of the optional pending member and passed
/// to ControlV4Validator.ValidateGroup unchanged otherwise, so no schema check is
/// skipped. pending is then checked against the validated item kind and props.
/// </summary>
internal static class V4SnapshotParser
{
    private const int MaxProviders = 32;
    private const string ErrorJson = "snapshot_invalid_json";
    private const string ErrorSchema = "snapshot_schema_incompatible";
    private const string ErrorPending = "snapshot_invalid_pending";

    private static readonly string[] RootRequired = { "schemaVersion", "seq", "providers", "truncated" };
    private static readonly string[] RootAllowed = RootRequired;
    private static readonly string[] ProviderRequired = { "id", "title", "order", "online", "groups" };
    private static readonly string[] ProviderAllowed = ProviderRequired;
    private static readonly string[] PendingRequired = { "opId", "type", "desired", "deadline" };
    private static readonly string[] PendingAllowed = PendingRequired;
    private static readonly Regex ProviderIdRegex = new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);
    private static readonly Regex OpIdRegex = new(@"\A[A-Za-z0-9:_.-]{1,64}\z", RegexOptions.CultureInvariant);

    public static V4SnapshotView Parse(byte[] raw)
    {
        if (raw.Length > ControlV4Validator.MaxFrameBytes)
            throw Fail("snapshot_too_large");
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            throw Fail(ErrorJson);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                MaxDepth = ControlV4Validator.MaxDepth,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
        }
        catch (JsonException)
        {
            throw Fail(ErrorJson);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            RejectDuplicateKeys(root);
            RejectUnpairedSurrogates(root);
            RequireClosedObject(root, RootRequired, RootAllowed, ErrorSchema);

            if (!TryGetStrictInteger(root.GetProperty("schemaVersion"), out long schemaVersion) ||
                schemaVersion != ControlV4Validator.SchemaVersion)
            {
                throw Fail(ErrorSchema);
            }
            if (!TryGetStrictInteger(root.GetProperty("seq"), out long seq) || seq < 0)
                throw Fail(ErrorSchema);
            bool truncated = ExpectBool(root.GetProperty("truncated"), ErrorSchema);

            JsonElement providersElement = root.GetProperty("providers");
            if (providersElement.ValueKind != JsonValueKind.Array ||
                providersElement.GetArrayLength() > MaxProviders)
            {
                throw Fail(ErrorSchema);
            }

            var providers = new List<V4ProviderView>(providersElement.GetArrayLength());
            var seenProviderIds = new HashSet<string>(StringComparer.Ordinal);
            int totalGroups = 0;

            foreach (JsonElement providerElement in providersElement.EnumerateArray())
            {
                RequireClosedObject(providerElement, ProviderRequired, ProviderAllowed, ErrorSchema);

                JsonElement idElement = providerElement.GetProperty("id");
                if (idElement.ValueKind != JsonValueKind.String)
                    throw Fail(ErrorSchema);
                string providerId = idElement.GetString() ?? "";
                if (!ProviderIdRegex.IsMatch(providerId) || !seenProviderIds.Add(providerId))
                    throw Fail(ErrorSchema);

                string title = ExpectPlainText(providerElement.GetProperty("title"), 64, ErrorSchema);
                if (!TryGetStrictInteger(providerElement.GetProperty("order"), out long order) ||
                    order < -1000 || order > 1000)
                {
                    throw Fail(ErrorSchema);
                }
                bool online = ExpectBool(providerElement.GetProperty("online"), ErrorSchema);

                JsonElement groupsElement = providerElement.GetProperty("groups");
                if (groupsElement.ValueKind != JsonValueKind.Array ||
                    groupsElement.GetArrayLength() > ControlV4Validator.MaxGroupsPerProvider)
                {
                    throw Fail(ErrorSchema);
                }
                totalGroups += groupsElement.GetArrayLength();
                if (totalGroups > ControlV4Validator.MaxGroupsTotal)
                    throw Fail(ErrorSchema);

                var groups = new List<V4GroupView>(groupsElement.GetArrayLength());
                var seenGroupIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement groupElement in groupsElement.EnumerateArray())
                    groups.Add(ParseGroup(groupElement, seenGroupIds));

                providers.Add(new V4ProviderView
                {
                    Id = providerId,
                    Title = title,
                    Order = (int)order,
                    Online = online,
                    Groups = groups.AsReadOnly(),
                });
            }

            return new V4SnapshotView
            {
                SchemaVersion = (int)schemaVersion,
                Seq = seq,
                Truncated = truncated,
                Providers = providers.AsReadOnly(),
            };
        }
    }

    private static V4GroupView ParseGroup(JsonElement groupElement, HashSet<string> seenGroupIds)
    {
        if (groupElement.ValueKind != JsonValueKind.Object)
            throw Fail(ErrorSchema);

        var pendingByIndex = new Dictionary<int, JsonElement>();
        byte[] strippedBytes;

        using (var buffer = new MemoryStream())
        {
            try
            {
                using var writer = new Utf8JsonWriter(buffer);
                writer.WriteStartObject();
                foreach (JsonProperty groupProperty in groupElement.EnumerateObject())
                {
                    if (groupProperty.Name == "items" && groupProperty.Value.ValueKind == JsonValueKind.Array)
                    {
                        writer.WritePropertyName("items");
                        writer.WriteStartArray();
                        int index = 0;
                        foreach (JsonElement itemElement in groupProperty.Value.EnumerateArray())
                        {
                            if (itemElement.ValueKind == JsonValueKind.Object)
                            {
                                writer.WriteStartObject();
                                foreach (JsonProperty itemProperty in itemElement.EnumerateObject())
                                {
                                    if (itemProperty.Name == "pending")
                                    {
                                        pendingByIndex[index] = itemProperty.Value;
                                        continue;
                                    }
                                    itemProperty.WriteTo(writer);
                                }
                                writer.WriteEndObject();
                            }
                            else
                            {
                                itemElement.WriteTo(writer);
                            }
                            index++;
                        }
                        writer.WriteEndArray();
                    }
                    else
                    {
                        groupProperty.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            catch (ArgumentException)
            {
                throw Fail("snapshot_invalid_group_invalid_text");
            }
            catch (InvalidOperationException)
            {
                throw Fail("snapshot_invalid_group_invalid_text");
            }
            strippedBytes = buffer.ToArray();
        }

        ControlGroupV4 validated;
        try
        {
            validated = ControlV4Validator.ParseGroup(strippedBytes);
        }
        catch (ControlV4Exception ex)
        {
            throw Fail("snapshot_invalid_group_" + ex.Code);
        }

        if (!seenGroupIds.Add(validated.Id))
            throw Fail("snapshot_invalid_group_duplicate_id");

        var items = new List<V4ItemView>(validated.Items.Count);
        for (int index = 0; index < validated.Items.Count; index++)
        {
            ControlItemV4 item = validated.Items[index];
            V4PendingView? pending = null;
            if (pendingByIndex.TryGetValue(index, out JsonElement pendingElement))
                pending = ValidatePending(pendingElement, item);

            items.Add(new V4ItemView
            {
                Id = item.Id,
                Slot = item.Slot,
                Kind = item.Kind,
                StateRev = item.StateRev,
                AckOpId = item.AckOpId,
                Props = MapProps(item.Props),
                Pending = pending,
            });
        }

        return new V4GroupView
        {
            Id = validated.Id,
            Title = validated.Title,
            Template = validated.Template,
            Items = items.AsReadOnly(),
        };
    }

    private static V4PendingView ValidatePending(JsonElement pendingElement, ControlItemV4 item)
    {
        RequireClosedObject(pendingElement, PendingRequired, PendingAllowed, ErrorPending);

        JsonElement opElement = pendingElement.GetProperty("opId");
        if (opElement.ValueKind != JsonValueKind.String)
            throw Fail(ErrorPending);
        string opId = opElement.GetString() ?? "";
        if (!OpIdRegex.IsMatch(opId))
            throw Fail(ErrorPending);

        JsonElement typeElement = pendingElement.GetProperty("type");
        if (typeElement.ValueKind != JsonValueKind.String)
            throw Fail(ErrorPending);
        string type = typeElement.GetString() ?? "";
        if (type is not ("toggle" or "commit"))
            throw Fail(ErrorPending);

        if (!TryGetFiniteDouble(pendingElement.GetProperty("deadline"), out double deadline))
            throw Fail(ErrorPending);

        JsonElement desiredElement = pendingElement.GetProperty("desired");
        if (type == "toggle")
        {
            if (item.Kind is not ("v4.state_button" or "v4.split_state_button" or "v4.slider_trailing_button"))
                throw Fail(ErrorPending);
            if (item.Kind == "v4.slider_trailing_button" && item.Props.Mode != "toggle")
                throw Fail(ErrorPending);
            if (desiredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw Fail(ErrorPending);
            return new V4PendingView
            {
                OpId = opId,
                Type = type,
                DesiredToggle = desiredElement.GetBoolean(),
                Deadline = deadline,
            };
        }

        if (item.Kind != "v4.slider")
            throw Fail(ErrorPending);
        if (!TryGetFiniteDouble(desiredElement, out double desired))
            throw Fail(ErrorPending);
        if (item.Props.Min is not double min ||
            item.Props.Max is not double max ||
            item.Props.Step is not double step ||
            step <= 0)
        {
            throw Fail(ErrorPending);
        }
        if (!(min <= desired && desired <= max))
            throw Fail(ErrorPending);
        double ratio = (desired - min) / step;
        if (!double.IsFinite(ratio) || Math.Abs(ratio - Math.Round(ratio)) > 1e-9)
            throw Fail(ErrorPending);

        return new V4PendingView
        {
            OpId = opId,
            Type = type,
            DesiredValue = desired,
            Deadline = deadline,
        };
    }

    private static V4PropsView MapProps(ControlPropsV4 props) => new()
    {
        Visible = props.Visible,
        Enabled = props.Enabled,
        Busy = props.Busy,
        AutomationName = props.AutomationName,
        Status = props.Status,
        StatusText = props.StatusText,
        ErrorCode = props.ErrorCode,
        Variant = props.Variant,
        Glyph = props.Glyph,
        Label = props.Label,
        Checked = props.Checked,
        MoreGlyph = props.MoreGlyph,
        MoreEnabled = props.MoreEnabled,
        Size = props.Size,
        Tone = props.Tone,
        Text = props.Text,
        Typography = props.Typography,
        MaxLines = props.MaxLines,
        Min = props.Min,
        Max = props.Max,
        Step = props.Step,
        Value = props.Value,
        Unit = props.Unit,
        ShowValue = props.ShowValue,
        Mode = props.Mode,
        Width = props.Width,
        Grow = props.Grow,
    };

    private static void RejectDuplicateKeys(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                    throw Fail(ErrorJson);
                RejectDuplicateKeys(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
                RejectDuplicateKeys(item);
        }
    }

    private static void RejectUnpairedSurrogates(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
            {
                string text;
                try
                {
                    text = element.GetString() ?? "";
                }
                catch (InvalidOperationException)
                {
                    throw Fail(ErrorJson);
                }
                if (HasUnpairedSurrogate(text))
                    throw Fail(ErrorJson);
                break;
            }
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (HasUnpairedSurrogate(property.Name))
                        throw Fail(ErrorJson);
                    RejectUnpairedSurrogates(property.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    RejectUnpairedSurrogates(item);
                break;
        }
    }

    private static bool HasUnpairedSurrogate(string text)
    {
        for (int index = 0; index < text.Length; index++)
        {
            char ch = text[index];
            if (char.IsHighSurrogate(ch))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                    return true;
                index++;
            }
            else if (char.IsLowSurrogate(ch))
            {
                return true;
            }
        }
        return false;
    }

    private static void RequireClosedObject(
        JsonElement element, string[] required, string[] allowed, string error)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Fail(error);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
                throw Fail(error);
            seen.Add(property.Name);
        }
        foreach (string name in required)
        {
            if (!seen.Contains(name))
                throw Fail(error);
        }
    }

    private static string ExpectPlainText(JsonElement element, int limit, string error)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw Fail(error);
        string text;
        try
        {
            text = element.GetString() ?? "";
        }
        catch (InvalidOperationException)
        {
            throw Fail(error);
        }
        if (text.Length == 0)
            throw Fail(error);

        int scalars = 0;
        for (int index = 0; index < text.Length; index++)
        {
            char ch = text[index];
            if (char.IsHighSurrogate(ch))
            {
                if (index + 1 >= text.Length || !char.IsLowSurrogate(text[index + 1]))
                    throw Fail(error);
                index++;
                scalars++;
                continue;
            }
            if (char.IsLowSurrogate(ch))
                throw Fail(error);
            scalars++;
            int cp = ch;
            if (cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029 || IsBidi(cp))
                throw Fail(error);
        }
        if (scalars > limit)
            throw Fail(error);
        return text;
    }

    private static bool ExpectBool(JsonElement element, string error)
    {
        if (element.ValueKind == JsonValueKind.True) return true;
        if (element.ValueKind == JsonValueKind.False) return false;
        throw Fail(error);
    }

    private static bool TryGetStrictInteger(JsonElement element, out long value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number) return false;
        string raw = element.GetRawText();
        foreach (char ch in raw)
        {
            if (ch is '.' or 'e' or 'E') return false;
        }
        return element.TryGetInt64(out value);
    }

    private static bool TryGetFiniteDouble(JsonElement element, out double value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number) return false;
        try
        {
            if (!element.TryGetDouble(out value)) return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
        return double.IsFinite(value);
    }

    private static bool IsBidi(int cp) =>
        cp == 0x061C ||
        cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);

    private static V4SnapshotSchemaException Fail(string code) => new(code);
}
