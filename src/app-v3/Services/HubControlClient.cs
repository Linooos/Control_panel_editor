using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Services;

/// <summary>Stable machine-readable codes produced by <see cref="HubControlClient"/>.</summary>
public static class HubControlCodes
{
    public const string NoDiscovery = "no_hub_discovery";
    public const string InvalidDiscovery = "invalid_discovery";
    public const string ManageUnavailable = "manage_unavailable";
    public const string Timeout = "timeout";
    public const string Canceled = "canceled";
    public const string ConnectFailed = "connect_failed";
    public const string ResponseTooLarge = "response_too_large";
    public const string InvalidResponse = "invalid_response";
    public const string InvalidRequest = "invalid_request";
    public const string Disposed = "disposed";
    public const string RequestFailed = "request_failed";
    public const string UnexpectedStatus = "unexpected_status";
    public const string Unauthorized = "unauthorized";
    public const string TokenRoleForbidden = "token_role_forbidden";
    public const string RevisionConflict = "revision_conflict";
    public const string DeploymentRetired = "deployment_retired";
    public const string ProviderDeploymentConflict = "provider_deployment_conflict";
    public const string RuntimeNotConfigured = "runtime_not_configured";
    public const string ProviderSupervisorUnavailable = "provider_supervisor_unavailable";
}

/// <summary>
/// Safe control-plane error. Only fixed client-owned text is ever exposed:
/// the Hub's human message, raw exceptions, tokens and filesystem paths are
/// never copied into this object.
/// </summary>
public sealed class HubControlError
{
    public string Code { get; init; } = HubControlCodes.RequestFailed;
    public string Message { get; init; } = "Request failed.";
    public string? Path { get; init; }
    public int HttpStatus { get; init; }
    public long? CurrentRevision { get; init; }

    public static HubControlError Create(string code, string? path = null, int httpStatus = 0, long? currentRevision = null) =>
        new()
        {
            Code = code,
            Message = FixedMessage(code),
            Path = path,
            HttpStatus = httpStatus,
            CurrentRevision = currentRevision,
        };

    internal static string FixedMessage(string code) => code switch
    {
        HubControlCodes.NoDiscovery => "The local control service was not found.",
        HubControlCodes.InvalidDiscovery => "The local control service discovery file is invalid.",
        HubControlCodes.ManageUnavailable => "The local control service does not support deployment management.",
        HubControlCodes.Timeout => "The control request timed out.",
        HubControlCodes.Canceled => "The control request was canceled.",
        HubControlCodes.ConnectFailed => "Could not connect to the local control service.",
        HubControlCodes.ResponseTooLarge => "The control service response exceeded the size limit.",
        HubControlCodes.InvalidResponse => "The control service returned an invalid response.",
        HubControlCodes.InvalidRequest => "The deployment request is invalid.",
        HubControlCodes.Disposed => "The control client is no longer available.",
        HubControlCodes.UnexpectedStatus => "The control service returned an unexpected status.",
        HubControlCodes.Unauthorized => "The management credential was rejected.",
        HubControlCodes.TokenRoleForbidden => "The management credential is not allowed for this route.",
        HubControlCodes.RevisionConflict => "The deployment revision changed.",
        HubControlCodes.DeploymentRetired => "The deployment is retired.",
        HubControlCodes.ProviderDeploymentConflict => "The provider is already bound to another deployment.",
        HubControlCodes.RuntimeNotConfigured => "The provider runtime is not configured.",
        HubControlCodes.ProviderSupervisorUnavailable => "The provider supervisor is unavailable.",
        _ => "Request failed.",
    };
}

public sealed class HubControlResult<T>
{
    private HubControlResult(bool ok, T? value, HubControlError? error)
    {
        Ok = ok;
        Value = value;
        Error = error;
    }

    public bool Ok { get; }
    public T? Value { get; }
    public HubControlError? Error { get; }

    public static HubControlResult<T> Success(T value) => new(true, value, null);
    public static HubControlResult<T> Failure(HubControlError error) => new(false, default, error);
}

public sealed class HubBridgeStatus
{
    public bool Enabled { get; init; }
    public int Port { get; init; }
    public bool HookConnected { get; init; }
}

public sealed class HubHookStatus
{
    public bool Enabled { get; init; }
    public bool Injected { get; init; }
    public int? TargetPid { get; init; }
    public string? LastError { get; init; }
}

public sealed class HubDeploymentCounts
{
    public int Active { get; init; }
    public int Retired { get; init; }
    public int RevisionsRetained { get; init; }
}

public sealed class HubProviderStatusView
{
    public string Id { get; init; } = "";
    public bool Online { get; init; }
    public bool Registered { get; init; }
    public long? LeaseEpoch { get; init; }
    public double? LeaseExpiresAt { get; init; }
}

public sealed class HubCatalogStatus
{
    public bool V4Available { get; init; }
    public string V4Version { get; init; } = "";
    public string V4Hash { get; init; } = "";
    public bool LegacyAvailable { get; init; }
}

/// <summary>Non-sensitive status projection returned by <c>GET /control/v1/status</c>.</summary>
public sealed class HubStatusView
{
    public string Name { get; init; } = "";
    public string Runtime { get; init; } = "";
    public string RuntimeVersion { get; init; } = "";
    public int RuntimeApiVersion { get; init; }
    public string HubInstanceId { get; init; } = "";
    public int Pid { get; init; }
    public double StartedAt { get; init; }
    public double UptimeSec { get; init; }
    public double LeaseTtlSec { get; init; }
    public bool LegacyProviderPublish { get; init; }
    public int Port { get; init; }
    public HubBridgeStatus Bridge { get; init; } = new();
    public HubHookStatus Hook { get; init; } = new();
    public HubDeploymentCounts Deployments { get; init; } = new();
    public IReadOnlyList<HubProviderStatusView> Providers { get; init; } = Array.Empty<HubProviderStatusView>();
    public HubCatalogStatus Catalog { get; init; } = new();
}

public sealed class DeploymentProviderBinding
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public int Order { get; init; }
}

public sealed class DeploymentBlueprintPayload
{
    public DeploymentProviderBinding Provider { get; init; } = new();
    public IReadOnlyList<ControlGroupV4> Groups { get; init; } = Array.Empty<ControlGroupV4>();
}

/// <summary>Closed-set request body for <c>PUT /control/v1/deployments/{deploymentId}</c>.</summary>
public sealed class DeploymentPutRequest
{
    public string DeploymentId { get; init; } = "";
    public long Revision { get; init; }
    public long BaseRevision { get; init; }
    public string ApprovedAt { get; init; } = "";
    public string? ApprovedBy { get; init; }
    public DeploymentBlueprintPayload Blueprint { get; init; } = new();
}

/// <summary>Immutable deployment record returned by the Hub control API.</summary>
public sealed class HubDeploymentRecord
{
    public string DeploymentId { get; init; } = "";
    public long Revision { get; init; }
    public string Status { get; init; } = "";
    public string ApprovedAt { get; init; } = "";
    public string? ApprovedBy { get; init; }
    public string Digest { get; init; } = "";
    public double ActivatedAt { get; init; }
    public long? RollbackOf { get; init; }
    public DeploymentBlueprintPayload Blueprint { get; init; } = new();

    public bool IsActive => string.Equals(Status, "active", StringComparison.Ordinal);
}

/// <summary>
/// Closed-set JSON writer for the deployment PUT request. Fields are written
/// explicitly so no draft-store metadata (for example draftSchemaVersion) or
/// caller-supplied extra properties can leak onto the wire.
/// </summary>
public static class DeploymentRequestJson
{
    public static byte[] Serialize(DeploymentPutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("deploymentId", request.DeploymentId ?? "");
            writer.WriteNumber("revision", request.Revision);
            writer.WriteNumber("baseRevision", request.BaseRevision);
            writer.WriteString("approvedAt", request.ApprovedAt ?? "");
            if (request.ApprovedBy != null)
                writer.WriteString("approvedBy", request.ApprovedBy);
            writer.WritePropertyName("blueprint");
            writer.WriteStartObject();
            writer.WritePropertyName("provider");
            writer.WriteStartObject();
            writer.WriteString("id", request.Blueprint?.Provider?.Id ?? "");
            writer.WriteString("title", request.Blueprint?.Provider?.Title ?? "");
            writer.WriteNumber("order", request.Blueprint?.Provider?.Order ?? 0);
            writer.WriteEndObject();
            writer.WriteStartArray("groups");
            IReadOnlyList<ControlGroupV4>? groups = request.Blueprint?.Groups;
            if (groups != null)
            {
                foreach (ControlGroupV4? group in groups)
                {
                    if (group == null)
                    {
                        writer.WriteNullValue();
                        continue;
                    }
                    writer.WriteStartObject();
                    writer.WriteString("id", group.Id);
                    writer.WriteString("title", group.Title);
                    writer.WriteString("template", group.Template);
                    writer.WriteStartArray("items");
                    IReadOnlyList<ControlItemV4>? items = group.Items;
                    if (items != null)
                    {
                        foreach (ControlItemV4? item in items)
                        {
                            if (item == null)
                            {
                                writer.WriteNullValue();
                                continue;
                            }
                            writer.WriteStartObject();
                            writer.WriteString("id", item.Id);
                            writer.WriteString("slot", item.Slot);
                            writer.WriteString("kind", item.Kind);
                            writer.WriteNumber("stateRev", item.StateRev);
                            if (item.AckOpId != null)
                                writer.WriteString("ackOpId", item.AckOpId);
                            writer.WritePropertyName("props");
                            WriteProps(writer, item.Props ?? new ControlPropsV4());
                            writer.WriteEndObject();
                        }
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    internal static void WriteProps(Utf8JsonWriter writer, ControlPropsV4 props)
    {
        writer.WriteStartObject();
        if (props.Visible is bool visible) writer.WriteBoolean("visible", visible);
        if (props.Enabled is bool enabled) writer.WriteBoolean("enabled", enabled);
        if (props.Busy is bool busy) writer.WriteBoolean("busy", busy);
        if (props.AutomationName != null) writer.WriteString("automationName", props.AutomationName);
        if (props.Status != null) writer.WriteString("status", props.Status);
        if (props.StatusText != null) writer.WriteString("statusText", props.StatusText);
        if (props.ErrorCode != null) writer.WriteString("errorCode", props.ErrorCode);
        if (props.Variant != null) writer.WriteString("variant", props.Variant);
        if (props.Glyph != null) writer.WriteString("glyph", props.Glyph);
        if (props.Label != null) writer.WriteString("label", props.Label);
        if (props.Checked is bool isChecked) writer.WriteBoolean("checked", isChecked);
        if (props.MoreGlyph != null) writer.WriteString("moreGlyph", props.MoreGlyph);
        if (props.MoreEnabled is bool moreEnabled) writer.WriteBoolean("moreEnabled", moreEnabled);
        if (props.Size != null) writer.WriteString("size", props.Size);
        if (props.Tone != null) writer.WriteString("tone", props.Tone);
        if (props.Text != null) writer.WriteString("text", props.Text);
        if (props.Typography != null) writer.WriteString("typography", props.Typography);
        if (props.MaxLines is int maxLines) writer.WriteNumber("maxLines", maxLines);
        if (props.Min is double min) WriteFinite(writer, "min", min);
        if (props.Max is double max) WriteFinite(writer, "max", max);
        if (props.Step is double step) WriteFinite(writer, "step", step);
        if (props.Value is double value) WriteFinite(writer, "value", value);
        if (props.Unit != null) writer.WriteString("unit", props.Unit);
        if (props.ShowValue is bool showValue) writer.WriteBoolean("showValue", showValue);
        if (props.Mode != null) writer.WriteString("mode", props.Mode);
        if (props.Width is double width) WriteFinite(writer, "width", width);
        if (props.Grow is bool grow) writer.WriteBoolean("grow", grow);
        writer.WriteEndObject();
    }

    private static void WriteFinite(Utf8JsonWriter writer, string name, double value)
    {
        if (!double.IsFinite(value))
            throw new ArgumentException("non-finite number");
        writer.WriteNumber(name, value);
    }
}

/// <summary>One manageable Provider runtime entry returned by the Hub.</summary>
public sealed class HubProviderRuntimeRecord
{
    public string ProviderId { get; init; } = "";
    public string Program { get; init; } = "";
    public string? Version { get; init; }
    public string State { get; init; } = "";
    public int Attempt { get; init; }
    public int MaxAttempts { get; init; }
    public string? LastError { get; init; }
    public double UpdatedAt { get; init; }
    public bool Managed { get; init; }
}

/// <summary>Closed-set request body for <c>PUT /control/v1/providers/{id}/runtime</c>.</summary>
public sealed class HubProviderRuntimePutRequest
{
    public string Program { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public IReadOnlyList<string>? Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? Version { get; init; }
}

/// <summary>
/// Closed-set JSON writer for the Provider runtime PUT request. Optional
/// fields are omitted when absent; no caller-supplied extra properties can
/// leak onto the wire.
/// </summary>
public static class ProviderRuntimeRequestJson
{
    public static byte[] Serialize(HubProviderRuntimePutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteString("program", request.Program ?? "");
            writer.WriteString("sha256", request.Sha256 ?? "");
            if (request.Arguments is { Count: > 0 })
            {
                writer.WriteStartArray("arguments");
                foreach (string? argument in request.Arguments)
                {
                    if (argument == null)
                        throw new ArgumentException("null argument", nameof(request));
                    writer.WriteStringValue(argument);
                }
                writer.WriteEndArray();
            }
            if (request.WorkingDirectory != null)
                writer.WriteString("workingDirectory", request.WorkingDirectory);
            if (request.Version != null)
                writer.WriteString("version", request.Version);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }
}

/// <summary>
/// App-side control-plane client. Reads only <c>url</c>, <c>port</c> and
/// <c>manageToken</c> from the local discovery file, talks only to
/// <c>http://127.0.0.1:&lt;port&gt;</c> without proxy or redirects, and sends
/// the management token only in the Authorization header. All failures are
/// mapped to closed, token-free error objects.
/// </summary>
public sealed class HubControlClient : IDisposable
{
    public const int MaxDiscoveryBytes = 64 * 1024;
    public const int MaxResponseBytes = ControlV4Validator.MaxFrameBytes;
    public const int MaxRequestBytes = ControlV4Validator.MaxFrameBytes;

    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMilliseconds(3000);
    private static readonly TimeSpan MaxConnectTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly byte[] EmptyJsonObject = { 0x7B, 0x7D };

    private readonly string _discoveryPath;
    private readonly HttpClient _http;
    private int _disposed;

    public HubControlClient(string? discoveryPath = null, TimeSpan? requestTimeout = null)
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
            Proxy = null,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = timeout < MaxConnectTimeout ? timeout : MaxConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = timeout,
            MaxResponseContentBufferSize = MaxResponseBytes,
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

    public async Task<HubControlResult<HubStatusView>> GetStatusAsync(CancellationToken ct = default)
    {
        return await SendAsync(
            HttpMethod.Get,
            "/control/v1/status",
            null,
            new[] { 200 },
            HubControlJson.ParseStatus,
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<IReadOnlyList<HubDeploymentRecord>>> ListDeploymentsAsync(CancellationToken ct = default)
    {
        return await SendAsync(
            HttpMethod.Get,
            "/control/v1/deployments",
            null,
            new[] { 200 },
            HubControlJson.ParseDeploymentList,
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubDeploymentRecord>> GetDeploymentAsync(
        string deploymentId, long? revision = null, CancellationToken ct = default)
    {
        if (!IsValidDeploymentId(deploymentId))
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.deploymentId"));
        if (revision is long value && value < 1)
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.revision"));
        string path = "/control/v1/deployments/" + deploymentId;
        if (revision is long rev)
            path += "?revision=" + rev.ToString(CultureInfo.InvariantCulture);
        return await SendAsync(
            HttpMethod.Get,
            path,
            null,
            new[] { 200 },
            root => HubControlJson.ParseDeploymentEnvelope(root, requireOk: false),
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubDeploymentRecord>> DeployAsync(
        DeploymentPutRequest request, CancellationToken ct = default)
    {
        if (request == null || !IsValidDeploymentId(request.DeploymentId))
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.deploymentId"));
        byte[] body;
        try
        {
            body = DeploymentRequestJson.Serialize(request);
        }
        catch (Exception)
        {
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest));
        }
        if (body.Length > MaxRequestBytes)
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create("payload_too_large", "$"));
        return await SendAsync(
            HttpMethod.Put,
            "/control/v1/deployments/" + request.DeploymentId,
            body,
            new[] { 200, 201 },
            root => HubControlJson.ParseDeploymentEnvelope(root, requireOk: true),
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubDeploymentRecord>> RollbackAsync(
        string deploymentId, long baseRevision, long toRevision, CancellationToken ct = default)
    {
        if (!IsValidDeploymentId(deploymentId))
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.deploymentId"));
        if (baseRevision < 1 || toRevision < 1 || toRevision == baseRevision)
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.revision"));
        byte[] body = SerializeRevisionPair(baseRevision, toRevision);
        return await SendAsync(
            HttpMethod.Post,
            "/control/v1/deployments/" + deploymentId + "/rollback",
            body,
            new[] { 200 },
            root => HubControlJson.ParseDeploymentEnvelope(root, requireOk: true),
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubDeploymentRecord>> RetireAsync(
        string deploymentId, long baseRevision, CancellationToken ct = default)
    {
        if (!IsValidDeploymentId(deploymentId))
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.deploymentId"));
        if (baseRevision < 1)
            return HubControlResult<HubDeploymentRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.baseRevision"));
        byte[] body = SerializeBaseRevision(baseRevision);
        return await SendAsync(
            HttpMethod.Post,
            "/control/v1/deployments/" + deploymentId + "/retire",
            body,
            new[] { 200 },
            root => HubControlJson.ParseDeploymentEnvelope(root, requireOk: true),
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<IReadOnlyList<HubProviderRuntimeRecord>>> ListProviderRuntimeAsync(
        CancellationToken ct = default)
    {
        return await SendAsync(
            HttpMethod.Get,
            "/control/v1/provider-runtime",
            null,
            new[] { 200 },
            HubControlJson.ParseProviderRuntimeList,
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubProviderRuntimeRecord>> PutProviderRuntimeAsync(
        string providerId, HubProviderRuntimePutRequest request, CancellationToken ct = default)
    {
        if (!IsValidProviderId(providerId))
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.providerId"));
        if (request == null || string.IsNullOrEmpty(request.Program) || request.Program.Length > 4096)
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.program"));
        if (string.IsNullOrEmpty(request.Sha256) || !HubControlJson.Hex64Regex.IsMatch(request.Sha256))
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.sha256"));
        byte[] body;
        try
        {
            body = ProviderRuntimeRequestJson.Serialize(request);
        }
        catch (Exception)
        {
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest));
        }
        if (body.Length > MaxRequestBytes)
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create("payload_too_large", "$"));
        return await SendAsync(
            HttpMethod.Put,
            "/control/v1/providers/" + Uri.EscapeDataString(providerId) + "/runtime",
            body,
            new[] { 200 },
            HubControlJson.ParseProviderRuntimeEnvelope,
            ct).ConfigureAwait(false);
    }

    public async Task<HubControlResult<HubProviderRuntimeRecord>> RetryProviderRuntimeAsync(
        string providerId, CancellationToken ct = default)
    {
        if (!IsValidProviderId(providerId))
            return HubControlResult<HubProviderRuntimeRecord>.Failure(
                HubControlError.Create(HubControlCodes.InvalidRequest, "$.providerId"));
        return await SendAsync(
            HttpMethod.Post,
            "/control/v1/providers/" + Uri.EscapeDataString(providerId) + "/runtime/retry",
            EmptyJsonObject,
            new[] { 200 },
            HubControlJson.ParseProviderRuntimeEnvelope,
            ct).ConfigureAwait(false);
    }

    private static byte[] SerializeRevisionPair(long baseRevision, long toRevision)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("baseRevision", baseRevision);
            writer.WriteNumber("toRevision", toRevision);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static byte[] SerializeBaseRevision(long baseRevision)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("baseRevision", baseRevision);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static bool IsValidDeploymentId(string? id) =>
        id != null && HubControlJson.DeploymentIdRegex.IsMatch(id);

    private static bool IsValidProviderId(string? id) =>
        id != null && HubControlJson.ProviderIdRegex.IsMatch(id);

    private sealed class DiscoveryLoad
    {
        public bool Ok { get; init; }
        public int Port { get; init; }
        public string ManageToken { get; init; } = "";
        public HubControlError? Error { get; init; }
    }

    private async Task<DiscoveryLoad> LoadDiscoveryAsync(CancellationToken ct)
    {
        try
        {
            byte[]? bytes = await ReadLimitedFileAsync(_discoveryPath, MaxDiscoveryBytes, ct).ConfigureAwait(false);
            if (bytes == null)
                return Failure(HubControlCodes.InvalidDiscovery);
            if (bytes.Length == 0)
                return Failure(HubControlCodes.InvalidDiscovery);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Failure(HubControlCodes.InvalidDiscovery);

            JsonDocument doc;
            try
            {
                doc = HubControlJson.ParseDocument(bytes);
            }
            catch (ResponseFormatException)
            {
                return Failure(HubControlCodes.InvalidDiscovery);
            }
            try
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return Failure(HubControlCodes.InvalidDiscovery);
                if (!root.TryGetProperty("api", out JsonElement apiElement) ||
                    !HubControlJson.TryGetStrictInteger(apiElement, out long api) || api != 2)
                {
                    return Failure(HubControlCodes.InvalidDiscovery);
                }
                if (!root.TryGetProperty("port", out JsonElement portElement) ||
                    !HubControlJson.TryGetStrictInteger(portElement, out long port) ||
                    port < 1 || port > 65535)
                {
                    return Failure(HubControlCodes.InvalidDiscovery);
                }
                string expectedUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                if (!root.TryGetProperty("url", out JsonElement urlElement) ||
                    urlElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(urlElement.GetString(), expectedUrl, StringComparison.Ordinal))
                {
                    return Failure(HubControlCodes.InvalidDiscovery);
                }
                if (!root.TryGetProperty("manageToken", out JsonElement tokenElement) ||
                    tokenElement.ValueKind == JsonValueKind.Null)
                {
                    return Failure(HubControlCodes.ManageUnavailable);
                }
                if (tokenElement.ValueKind != JsonValueKind.String)
                    return Failure(HubControlCodes.InvalidDiscovery);
                string token = tokenElement.GetString() ?? "";
                if (token.Length == 0)
                    return Failure(HubControlCodes.ManageUnavailable);
                if (!HubControlJson.Hex64Regex.IsMatch(token))
                    return Failure(HubControlCodes.InvalidDiscovery);
                return new DiscoveryLoad { Ok = true, Port = (int)port, ManageToken = token };
            }
            finally
            {
                doc.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            return Failure(ct.IsCancellationRequested ? HubControlCodes.Canceled : HubControlCodes.Timeout);
        }
        catch (FileNotFoundException)
        {
            return Failure(HubControlCodes.NoDiscovery);
        }
        catch (DirectoryNotFoundException)
        {
            return Failure(HubControlCodes.NoDiscovery);
        }
        catch (IOException)
        {
            return Failure(HubControlCodes.InvalidDiscovery);
        }
        catch (UnauthorizedAccessException)
        {
            return Failure(HubControlCodes.InvalidDiscovery);
        }
    }

    private static DiscoveryLoad Failure(string code) =>
        new() { Ok = false, Error = HubControlError.Create(code) };

    private async Task<HubControlResult<T>> SendAsync<T>(
        HttpMethod method,
        string relativePath,
        byte[]? body,
        int[] allowedStatuses,
        Func<JsonElement, T> parseSuccess,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.Disposed));
        if (ct.IsCancellationRequested)
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.Canceled));

        DiscoveryLoad discovery = await LoadDiscoveryAsync(ct).ConfigureAwait(false);
        if (!discovery.Ok || discovery.Error != null)
            return HubControlResult<T>.Failure(
                discovery.Error ?? HubControlError.Create(HubControlCodes.InvalidDiscovery));

        Uri uri;
        try
        {
            if (string.IsNullOrEmpty(relativePath) ||
                !relativePath.StartsWith("/control/v1/", StringComparison.Ordinal) ||
                relativePath.Contains("://", StringComparison.Ordinal) ||
                relativePath.Contains('#') ||
                relativePath.Contains('\r') || relativePath.Contains('\n'))
            {
                return HubControlResult<T>.Failure(
                    HubControlError.Create(HubControlCodes.InvalidRequest));
            }
            string baseAddress = "http://127.0.0.1:" + discovery.Port.ToString(CultureInfo.InvariantCulture);
            uri = new Uri(baseAddress + relativePath, UriKind.Absolute);
            if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) ||
                !string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal) ||
                uri.Port != discovery.Port)
            {
                return HubControlResult<T>.Failure(
                    HubControlError.Create(HubControlCodes.InvalidRequest));
            }
        }
        catch (Exception)
        {
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.InvalidRequest));
        }

        try
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", discovery.ManageToken);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body != null)
            {
                var content = new ByteArrayContent(body);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                request.Content = content;
            }

            using HttpResponseMessage response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status >= 200 && status < 300)
            {
                if (Array.IndexOf(allowedStatuses, status) < 0)
                {
                    return HubControlResult<T>.Failure(
                        HubControlError.Create(HubControlCodes.UnexpectedStatus, httpStatus: status));
                }
                byte[]? successBody = await ReadLimitedBodyAsync(response, ct).ConfigureAwait(false);
                if (successBody == null)
                {
                    return HubControlResult<T>.Failure(
                        HubControlError.Create(HubControlCodes.ResponseTooLarge, httpStatus: status));
                }
                try
                {
                    using JsonDocument doc = HubControlJson.ParseDocument(successBody);
                    T value = parseSuccess(doc.RootElement);
                    return HubControlResult<T>.Success(value);
                }
                catch (ResponseFormatException ex)
                {
                    return HubControlResult<T>.Failure(
                        HubControlError.Create(HubControlCodes.InvalidResponse, ex.Path, status));
                }
                catch (ControlV4Exception)
                {
                    return HubControlResult<T>.Failure(
                        HubControlError.Create(HubControlCodes.InvalidResponse, "$", status));
                }
            }

            byte[]? errorBody = null;
            try
            {
                errorBody = await ReadLimitedBodyAsync(response, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Error status already known; preserve it rather than turning
                // a slow error body read into a timeout.
            }
            catch (IOException)
            {
            }
            HubControlError mapped = HubControlJson.MapHttpError(status, errorBody);
            return HubControlResult<T>.Failure(mapped);
        }
        catch (OperationCanceledException)
        {
            return HubControlResult<T>.Failure(
                HubControlError.Create(ct.IsCancellationRequested ? HubControlCodes.Canceled : HubControlCodes.Timeout));
        }
        catch (HttpRequestException)
        {
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.ConnectFailed));
        }
        catch (IOException)
        {
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.ConnectFailed));
        }
        catch (ObjectDisposedException)
        {
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.Disposed));
        }
        catch (Exception)
        {
            return HubControlResult<T>.Failure(HubControlError.Create(HubControlCodes.RequestFailed));
        }
    }

    private static async Task<byte[]?> ReadLimitedBodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        long? declared = response.Content.Headers.ContentLength;
        if (declared is long length && length > MaxResponseBytes) return null;
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await ReadLimitedStreamAsync(stream, MaxResponseBytes, ct).ConfigureAwait(false);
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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _http.Dispose();
    }
}

internal sealed class ResponseFormatException : Exception
{
    public ResponseFormatException(string? path = null)
    {
        Path = path;
    }

    public string? Path { get; }
}

/// <summary>
/// Strict, closed-set parser for control API responses. Unknown fields,
/// duplicate keys, wrong types, non-finite numbers and malformed ids are all
/// rejected with a safe response-format failure.
/// </summary>
internal static class HubControlJson
{
    internal static readonly Regex ProviderIdRegex = new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);
    internal static readonly Regex DeploymentIdRegex = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);
    internal static readonly Regex Hex64Regex = new(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex Hex32Regex = new(@"\A[0-9a-f]{32}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TimestampRegex = new(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?Z\z", RegexOptions.CultureInvariant);
    private static readonly Regex ErrorCodeRegex = new(@"\A[a-z][a-z0-9_]{0,63}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SafePathRegex = new(@"\A\$(\.[A-Za-z0-9_]+|\[\d+\])*\z", RegexOptions.CultureInvariant);

    private static readonly string[] StatusRequired =
    {
        "ok", "name", "runtime", "runtimeVersion", "runtimeApiVersion", "hubInstanceId", "pid",
        "startedAt", "uptimeSec", "stateDir", "port", "leaseTtlSec", "legacyProviderPublish",
        "bridge", "hook", "deployments", "providers", "catalog",
    };
    private static readonly string[] BridgeRequired = { "enabled", "port", "hookConnected" };
    private static readonly string[] HookRequired = { "enabled", "injected", "targetPid", "lastError" };
    private static readonly string[] DeploymentCountsRequired = { "active", "retired", "revisionsRetained" };
    private static readonly string[] ProviderStatusRequired = { "id", "online", "registered", "leaseEpoch", "leaseExpiresAt" };
    private static readonly string[] CatalogRequired = { "v4Available", "v4Version", "v4Hash", "legacyAvailable" };
    private static readonly string[] RecordRequired = { "deploymentId", "revision", "status", "approvedAt", "digest", "activatedAt", "blueprint" };
    private static readonly string[] RecordAllowed = { "deploymentId", "revision", "status", "approvedAt", "approvedBy", "digest", "activatedAt", "rollbackOf", "blueprint" };
    private static readonly string[] BlueprintRequired = { "provider", "groups" };
    private static readonly string[] ProviderBindingRequired = { "id", "title", "order" };
    private static readonly string[] RuntimeRecordRequired =
    {
        "providerId", "program", "version", "state", "attempt", "maxAttempts", "updatedAt", "managed",
    };
    private static readonly string[] RuntimeRecordAllowed =
    {
        "providerId", "program", "version", "state", "attempt", "maxAttempts", "lastError", "updatedAt", "managed",
    };
    private static readonly string[] RuntimeEnvelopeRequired = { "ok", "runtime" };
    private static readonly string[] RuntimeListRequired = { "providers" };

    public static JsonDocument ParseDocument(byte[] raw)
    {
        if (raw == null)
            throw new ResponseFormatException("$");
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            throw new ResponseFormatException("$");
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                MaxDepth = 16,
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
            });
        }
        catch (JsonException)
        {
            throw new ResponseFormatException("$");
        }
        try
        {
            ValidateTree(doc.RootElement, 0);
        }
        catch
        {
            doc.Dispose();
            throw;
        }
        return doc;
    }

    private static void ValidateTree(JsonElement element, int depth)
    {
        if (depth > 16)
            throw new ResponseFormatException("$");
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (!seen.Add(property.Name) || HasUnpairedSurrogate(property.Name))
                        throw new ResponseFormatException("$");
                    ValidateTree(property.Value, depth + 1);
                }
                break;
            }
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    ValidateTree(item, depth + 1);
                break;
            case JsonValueKind.String:
            {
                string? text;
                try
                {
                    text = element.GetString();
                }
                catch (InvalidOperationException)
                {
                    throw new ResponseFormatException("$");
                }
                if (text == null || HasUnpairedSurrogate(text))
                    throw new ResponseFormatException("$");
                break;
            }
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

    public static HubStatusView ParseStatus(JsonElement root)
    {
        RequireClosed(root, "$", StatusRequired, StatusRequired);
        if (!ExpectBool(root.GetProperty("ok"), "$.ok"))
            throw new ResponseFormatException("$.ok");
        if (root.GetProperty("runtimeApiVersion") is not { ValueKind: JsonValueKind.Number } apiEl ||
            !TryGetStrictInteger(apiEl, out long runtimeApiVersion) || runtimeApiVersion != 1)
        {
            throw new ResponseFormatException("$.runtimeApiVersion");
        }

        JsonElement bridgeEl = root.GetProperty("bridge");
        RequireClosed(bridgeEl, "$.bridge", BridgeRequired, BridgeRequired);
        JsonElement hookEl = root.GetProperty("hook");
        RequireClosed(hookEl, "$.hook", HookRequired, HookRequired);
        JsonElement countsEl = root.GetProperty("deployments");
        RequireClosed(countsEl, "$.deployments", DeploymentCountsRequired, DeploymentCountsRequired);
        JsonElement catalogEl = root.GetProperty("catalog");
        RequireClosed(catalogEl, "$.catalog", CatalogRequired, CatalogRequired);

        if (!TryGetStrictInteger(root.GetProperty("pid"), out long pid) || pid < 0 || pid > int.MaxValue)
            throw new ResponseFormatException("$.pid");
        if (!TryGetFiniteDouble(root.GetProperty("startedAt"), out double startedAt))
            throw new ResponseFormatException("$.startedAt");
        if (!TryGetFiniteDouble(root.GetProperty("uptimeSec"), out double uptimeSec) || uptimeSec < 0)
            throw new ResponseFormatException("$.uptimeSec");
        if (!TryGetStrictInteger(root.GetProperty("port"), out long port) || port < 0 || port > 65535)
            throw new ResponseFormatException("$.port");
        if (!TryGetFiniteDouble(root.GetProperty("leaseTtlSec"), out double leaseTtl) || !(leaseTtl > 0))
            throw new ResponseFormatException("$.leaseTtlSec");
        ExpectBool(root.GetProperty("legacyProviderPublish"), "$.legacyProviderPublish");
        ExpectString(root.GetProperty("name"), "$.name", 128, allowEmpty: false);
        ExpectString(root.GetProperty("runtime"), "$.runtime", 64, allowEmpty: false);
        ExpectString(root.GetProperty("runtimeVersion"), "$.runtimeVersion", 128, allowEmpty: false);
        string hubInstanceId = ExpectString(root.GetProperty("hubInstanceId"), "$.hubInstanceId", 32, allowEmpty: false);
        if (!Hex32Regex.IsMatch(hubInstanceId))
            throw new ResponseFormatException("$.hubInstanceId");
        ExpectString(root.GetProperty("stateDir"), "$.stateDir", 2048, allowEmpty: false);

        if (!TryGetStrictInteger(bridgeEl.GetProperty("port"), out long bridgePort) || bridgePort < 0 || bridgePort > 65535)
            throw new ResponseFormatException("$.bridge.port");
        ExpectBool(bridgeEl.GetProperty("enabled"), "$.bridge.enabled");
        ExpectBool(bridgeEl.GetProperty("hookConnected"), "$.bridge.hookConnected");

        ExpectBool(hookEl.GetProperty("enabled"), "$.hook.enabled");
        ExpectBool(hookEl.GetProperty("injected"), "$.hook.injected");
        int? targetPid = null;
        JsonElement targetPidEl = hookEl.GetProperty("targetPid");
        if (targetPidEl.ValueKind != JsonValueKind.Null)
        {
            if (!TryGetStrictInteger(targetPidEl, out long target) || target < 0 || target > int.MaxValue)
                throw new ResponseFormatException("$.hook.targetPid");
            targetPid = (int)target;
        }
        JsonElement lastErrorEl = hookEl.GetProperty("lastError");
        string? lastError = null;
        if (lastErrorEl.ValueKind != JsonValueKind.Null)
            lastError = ExpectString(lastErrorEl, "$.hook.lastError", 1024, allowEmpty: true);

        int active = ExpectNonNegativeInt(countsEl.GetProperty("active"), "$.deployments.active");
        int retired = ExpectNonNegativeInt(countsEl.GetProperty("retired"), "$.deployments.retired");
        int retained = ExpectNonNegativeInt(countsEl.GetProperty("revisionsRetained"), "$.deployments.revisionsRetained");

        JsonElement providersEl = root.GetProperty("providers");
        if (providersEl.ValueKind != JsonValueKind.Array || providersEl.GetArrayLength() > 128)
            throw new ResponseFormatException("$.providers");
        var providers = new List<HubProviderStatusView>(providersEl.GetArrayLength());
        var seenProviders = new HashSet<string>(StringComparer.Ordinal);
        int providerIndex = 0;
        foreach (JsonElement providerEl in providersEl.EnumerateArray())
        {
            string providerPath = "$.providers[" + providerIndex.ToString(CultureInfo.InvariantCulture) + "]";
            RequireClosed(providerEl, providerPath, ProviderStatusRequired, ProviderStatusRequired);
            string providerId = ExpectString(providerEl.GetProperty("id"), providerPath + ".id", 48, allowEmpty: false);
            if (!ProviderIdRegex.IsMatch(providerId) || !seenProviders.Add(providerId))
                throw new ResponseFormatException(providerPath + ".id");
            bool online = ExpectBool(providerEl.GetProperty("online"), providerPath + ".online");
            bool registered = ExpectBool(providerEl.GetProperty("registered"), providerPath + ".registered");
            long? leaseEpoch = null;
            JsonElement epochEl = providerEl.GetProperty("leaseEpoch");
            if (epochEl.ValueKind != JsonValueKind.Null)
            {
                if (!TryGetStrictInteger(epochEl, out long epoch) || epoch < 0)
                    throw new ResponseFormatException(providerPath + ".leaseEpoch");
                leaseEpoch = epoch;
            }
            double? leaseExpiresAt = null;
            JsonElement expiresEl = providerEl.GetProperty("leaseExpiresAt");
            if (expiresEl.ValueKind != JsonValueKind.Null)
            {
                if (!TryGetFiniteDouble(expiresEl, out double expires))
                    throw new ResponseFormatException(providerPath + ".leaseExpiresAt");
                leaseExpiresAt = expires;
            }
            providers.Add(new HubProviderStatusView
            {
                Id = providerId,
                Online = online,
                Registered = registered,
                LeaseEpoch = leaseEpoch,
                LeaseExpiresAt = leaseExpiresAt,
            });
            providerIndex++;
        }

        return new HubStatusView
        {
            Name = ExpectString(root.GetProperty("name"), "$.name", 128, allowEmpty: false),
            Runtime = ExpectString(root.GetProperty("runtime"), "$.runtime", 64, allowEmpty: false),
            RuntimeVersion = ExpectString(root.GetProperty("runtimeVersion"), "$.runtimeVersion", 128, allowEmpty: false),
            RuntimeApiVersion = (int)runtimeApiVersion,
            HubInstanceId = hubInstanceId,
            Pid = (int)pid,
            StartedAt = startedAt,
            UptimeSec = uptimeSec,
            LeaseTtlSec = leaseTtl,
            LegacyProviderPublish = ExpectBool(root.GetProperty("legacyProviderPublish"), "$.legacyProviderPublish"),
            Port = (int)port,
            Bridge = new HubBridgeStatus
            {
                Enabled = ExpectBool(bridgeEl.GetProperty("enabled"), "$.bridge.enabled"),
                Port = (int)bridgePort,
                HookConnected = ExpectBool(bridgeEl.GetProperty("hookConnected"), "$.bridge.hookConnected"),
            },
            Hook = new HubHookStatus
            {
                Enabled = ExpectBool(hookEl.GetProperty("enabled"), "$.hook.enabled"),
                Injected = ExpectBool(hookEl.GetProperty("injected"), "$.hook.injected"),
                TargetPid = targetPid,
                LastError = lastError,
            },
            Deployments = new HubDeploymentCounts
            {
                Active = active,
                Retired = retired,
                RevisionsRetained = retained,
            },
            Providers = providers.AsReadOnly(),
            Catalog = new HubCatalogStatus
            {
                V4Available = ExpectBool(catalogEl.GetProperty("v4Available"), "$.catalog.v4Available"),
                V4Version = ExpectString(catalogEl.GetProperty("v4Version"), "$.catalog.v4Version", 64, allowEmpty: true),
                V4Hash = ExpectString(catalogEl.GetProperty("v4Hash"), "$.catalog.v4Hash", 64, allowEmpty: true),
                LegacyAvailable = ExpectBool(catalogEl.GetProperty("legacyAvailable"), "$.catalog.legacyAvailable"),
            },
        };
    }

    public static IReadOnlyList<HubDeploymentRecord> ParseDeploymentList(JsonElement root)
    {
        RequireClosed(root, "$", new[] { "deployments" }, new[] { "deployments" });
        JsonElement array = root.GetProperty("deployments");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 32)
            throw new ResponseFormatException("$.deployments");
        var records = new List<HubDeploymentRecord>(array.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement element in array.EnumerateArray())
        {
            string path = "$.deployments[" + index.ToString(CultureInfo.InvariantCulture) + "]";
            HubDeploymentRecord record = ParseDeploymentRecord(element, path);
            if (!seen.Add(record.DeploymentId))
                throw new ResponseFormatException(path + ".deploymentId");
            records.Add(record);
            index++;
        }
        return records.AsReadOnly();
    }

    public static HubDeploymentRecord ParseDeploymentEnvelope(JsonElement root, bool requireOk)
    {
        if (requireOk)
        {
            RequireClosed(root, "$", new[] { "ok", "deployment" }, new[] { "ok", "deployment" });
            if (!ExpectBool(root.GetProperty("ok"), "$.ok"))
                throw new ResponseFormatException("$.ok");
        }
        else
        {
            RequireClosed(root, "$", new[] { "deployment" }, new[] { "deployment" });
        }
        return ParseDeploymentRecord(root.GetProperty("deployment"), "$.deployment");
    }

    public static IReadOnlyList<HubProviderRuntimeRecord> ParseProviderRuntimeList(JsonElement root)
    {
        RequireClosed(root, "$", RuntimeListRequired, RuntimeListRequired);
        JsonElement array = root.GetProperty("providers");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 128)
            throw new ResponseFormatException("$.providers");
        var records = new List<HubProviderRuntimeRecord>(array.GetArrayLength());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int index = 0;
        foreach (JsonElement element in array.EnumerateArray())
        {
            string path = "$.providers[" + index.ToString(CultureInfo.InvariantCulture) + "]";
            HubProviderRuntimeRecord record = ParseProviderRuntimeRecord(element, path);
            if (!seen.Add(record.ProviderId))
                throw new ResponseFormatException(path + ".providerId");
            records.Add(record);
            index++;
        }
        return records.AsReadOnly();
    }

    public static HubProviderRuntimeRecord ParseProviderRuntimeEnvelope(JsonElement root)
    {
        RequireClosed(root, "$", RuntimeEnvelopeRequired, RuntimeEnvelopeRequired);
        if (!ExpectBool(root.GetProperty("ok"), "$.ok"))
            throw new ResponseFormatException("$.ok");
        return ParseProviderRuntimeRecord(root.GetProperty("runtime"), "$.runtime");
    }

    private static HubProviderRuntimeRecord ParseProviderRuntimeRecord(JsonElement element, string path)
    {
        RequireClosed(element, path, RuntimeRecordRequired, RuntimeRecordAllowed);
        string providerId = ExpectString(element.GetProperty("providerId"), path + ".providerId", 48, allowEmpty: false);
        if (!ProviderIdRegex.IsMatch(providerId))
            throw new ResponseFormatException(path + ".providerId");
        string program = ExpectString(element.GetProperty("program"), path + ".program", 4096, allowEmpty: false);

        string? version = null;
        JsonElement versionEl = element.GetProperty("version");
        if (versionEl.ValueKind != JsonValueKind.Null)
            version = ExpectString(versionEl, path + ".version", 64, allowEmpty: false);

        string state = ExpectString(element.GetProperty("state"), path + ".state", 32, allowEmpty: false);
        if (state is not ("stopped" or "starting" or "online" or "restarting" or "failed" or "needs_approval"))
            throw new ResponseFormatException(path + ".state");
        if (!TryGetStrictInteger(element.GetProperty("attempt"), out long attempt) || attempt < 0 || attempt > 16)
            throw new ResponseFormatException(path + ".attempt");
        if (!TryGetStrictInteger(element.GetProperty("maxAttempts"), out long maxAttempts) ||
            maxAttempts < 1 || maxAttempts > 16 || attempt > maxAttempts)
        {
            throw new ResponseFormatException(path + ".maxAttempts");
        }

        string? lastError = null;
        if (element.TryGetProperty("lastError", out JsonElement lastErrorEl) &&
            lastErrorEl.ValueKind != JsonValueKind.Null)
        {
            lastError = ExpectString(lastErrorEl, path + ".lastError", 64, allowEmpty: false);
            if (!ErrorCodeRegex.IsMatch(lastError))
                throw new ResponseFormatException(path + ".lastError");
        }

        if (!TryGetFiniteDouble(element.GetProperty("updatedAt"), out double updatedAt) || updatedAt < 0)
            throw new ResponseFormatException(path + ".updatedAt");
        if (!ExpectBool(element.GetProperty("managed"), path + ".managed") ||
            !element.GetProperty("managed").GetBoolean())
            throw new ResponseFormatException(path + ".managed");

        return new HubProviderRuntimeRecord
        {
            ProviderId = providerId,
            Program = program,
            Version = version,
            State = state,
            Attempt = (int)attempt,
            MaxAttempts = (int)maxAttempts,
            LastError = lastError,
            UpdatedAt = updatedAt,
            Managed = true,
        };
    }

    private static HubDeploymentRecord ParseDeploymentRecord(JsonElement element, string path)
    {
        RequireClosed(element, path, RecordRequired, RecordAllowed);
        string deploymentId = ExpectString(element.GetProperty("deploymentId"), path + ".deploymentId", 64, allowEmpty: false);
        if (!DeploymentIdRegex.IsMatch(deploymentId))
            throw new ResponseFormatException(path + ".deploymentId");
        if (!TryGetStrictInteger(element.GetProperty("revision"), out long revision) || revision < 1)
            throw new ResponseFormatException(path + ".revision");
        string status = ExpectString(element.GetProperty("status"), path + ".status", 16, allowEmpty: false);
        if (status is not ("active" or "retired"))
            throw new ResponseFormatException(path + ".status");
        string approvedAt = ExpectString(element.GetProperty("approvedAt"), path + ".approvedAt", 40, allowEmpty: false);
        if (!TimestampRegex.IsMatch(approvedAt) ||
            !DateTimeOffset.TryParse(
                approvedAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
        {
            throw new ResponseFormatException(path + ".approvedAt");
        }
        string? approvedBy = null;
        if (element.TryGetProperty("approvedBy", out JsonElement approvedByEl))
        {
            approvedBy = ExpectPlainText(approvedByEl, path + ".approvedBy", 128);
        }
        string digest = ExpectString(element.GetProperty("digest"), path + ".digest", 64, allowEmpty: false);
        if (!Hex64Regex.IsMatch(digest))
            throw new ResponseFormatException(path + ".digest");
        if (!TryGetFiniteDouble(element.GetProperty("activatedAt"), out double activatedAt) || activatedAt < 0)
            throw new ResponseFormatException(path + ".activatedAt");
        long? rollbackOf = null;
        if (element.TryGetProperty("rollbackOf", out JsonElement rollbackEl))
        {
            if (!TryGetStrictInteger(rollbackEl, out long rollback) || rollback < 1)
                throw new ResponseFormatException(path + ".rollbackOf");
            rollbackOf = rollback;
        }

        JsonElement blueprintEl = element.GetProperty("blueprint");
        RequireClosed(blueprintEl, path + ".blueprint", BlueprintRequired, BlueprintRequired);
        JsonElement providerEl = blueprintEl.GetProperty("provider");
        RequireClosed(providerEl, path + ".blueprint.provider", ProviderBindingRequired, ProviderBindingRequired);
        string providerId = ExpectString(providerEl.GetProperty("id"), path + ".blueprint.provider.id", 48, allowEmpty: false);
        if (!ProviderIdRegex.IsMatch(providerId))
            throw new ResponseFormatException(path + ".blueprint.provider.id");
        string providerTitle = ExpectPlainText(providerEl.GetProperty("title"), path + ".blueprint.provider.title", 64);
        if (!TryGetStrictInteger(providerEl.GetProperty("order"), out long order) || order < -1000 || order > 1000)
            throw new ResponseFormatException(path + ".blueprint.provider.order");

        JsonElement groupsEl = blueprintEl.GetProperty("groups");
        if (groupsEl.ValueKind != JsonValueKind.Array ||
            groupsEl.GetArrayLength() < 1 ||
            groupsEl.GetArrayLength() > ControlV4Validator.MaxGroupsPerProvider)
        {
            throw new ResponseFormatException(path + ".blueprint.groups");
        }
        var groups = new List<ControlGroupV4>(groupsEl.GetArrayLength());
        var seenGroups = new HashSet<string>(StringComparer.Ordinal);
        int groupIndex = 0;
        foreach (JsonElement groupEl in groupsEl.EnumerateArray())
        {
            string groupPath = path + ".blueprint.groups[" + groupIndex.ToString(CultureInfo.InvariantCulture) + "]";
            ControlGroupV4 group;
            try
            {
                group = ControlV4Validator.ValidateGroup(groupEl);
            }
            catch (ControlV4Exception)
            {
                throw new ResponseFormatException(groupPath);
            }
            if (group == null || !seenGroups.Add(group.Id))
                throw new ResponseFormatException(groupPath);
            foreach (ControlItemV4 item in group.Items)
            {
                if (item.StateRev < 0)
                    throw new ResponseFormatException(groupPath);
            }
            groups.Add(group);
            groupIndex++;
        }

        return new HubDeploymentRecord
        {
            DeploymentId = deploymentId,
            Revision = revision,
            Status = status,
            ApprovedAt = approvedAt,
            ApprovedBy = approvedBy,
            Digest = digest,
            ActivatedAt = activatedAt,
            RollbackOf = rollbackOf,
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding
                {
                    Id = providerId,
                    Title = providerTitle,
                    Order = (int)order,
                },
                Groups = groups.AsReadOnly(),
            },
        };
    }

    public static HubControlError MapHttpError(int status, byte[]? body)
    {
        string code = FallbackCode(status);
        string? path = null;
        long? currentRevision = null;
        if (body != null && body.Length > 0)
        {
            try
            {
                using JsonDocument doc = ParseDocument(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("error", out JsonElement errorEl) &&
                    errorEl.ValueKind == JsonValueKind.Object)
                {
                    if (errorEl.TryGetProperty("code", out JsonElement codeEl) &&
                        codeEl.ValueKind == JsonValueKind.String)
                    {
                        string? serverCode = codeEl.GetString();
                        if (IsSafeCode(serverCode)) code = serverCode!;
                    }
                    if (errorEl.TryGetProperty("path", out JsonElement pathEl) &&
                        pathEl.ValueKind == JsonValueKind.String)
                    {
                        string? serverPath = pathEl.GetString();
                        if (IsSafePath(serverPath)) path = serverPath;
                    }
                    if (errorEl.TryGetProperty("currentRevision", out JsonElement revisionEl) &&
                        TryGetStrictInteger(revisionEl, out long revision) && revision >= 0)
                    {
                        currentRevision = revision;
                    }
                }
            }
            catch (ResponseFormatException)
            {
            }
        }
        return HubControlError.Create(code, path, status, currentRevision);
    }

    private static bool IsSafeCode(string? code) =>
        code != null && ErrorCodeRegex.IsMatch(code);

    private static bool IsSafePath(string? path) =>
        path != null && path.Length <= 256 && SafePathRegex.IsMatch(path);

    private static string FallbackCode(int status) => status switch
    {
        400 => "bad_request",
        401 => HubControlCodes.Unauthorized,
        403 => "forbidden",
        404 => "not_found",
        405 => "method_not_allowed",
        409 => "conflict",
        411 => "length_required",
        413 => "payload_too_large",
        415 => "unsupported_media_type",
        422 => "validation_failed",
        500 => "hub_error",
        503 => "service_unavailable",
        _ => "http_error",
    };

    private static void RequireClosed(JsonElement element, string path, string[] required, string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new ResponseFormatException(path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (Array.IndexOf(allowed, property.Name) < 0)
                throw new ResponseFormatException(path + "." + property.Name);
            seen.Add(property.Name);
        }
        foreach (string name in required)
        {
            if (!seen.Contains(name))
                throw new ResponseFormatException(path + "." + name);
        }
    }

    private static string ExpectString(JsonElement element, string path, int maxLength, bool allowEmpty)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new ResponseFormatException(path);
        string text;
        try
        {
            text = element.GetString() ?? "";
        }
        catch (InvalidOperationException)
        {
            throw new ResponseFormatException(path);
        }
        if ((!allowEmpty && text.Length == 0) || text.Length > maxLength)
            throw new ResponseFormatException(path);
        return text;
    }

    private static string ExpectPlainText(JsonElement element, string path, int maxScalars)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new ResponseFormatException(path);
        string text;
        try
        {
            text = element.GetString() ?? "";
        }
        catch (InvalidOperationException)
        {
            throw new ResponseFormatException(path);
        }
        int scalars = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsHighSurrogate(ch))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                    throw new ResponseFormatException(path);
                i++;
                scalars++;
                continue;
            }
            if (char.IsLowSurrogate(ch))
                throw new ResponseFormatException(path);
            int cp = ch;
            if (cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029 || IsBidi(cp))
                throw new ResponseFormatException(path);
            scalars++;
        }
        if (scalars < 1 || scalars > maxScalars)
            throw new ResponseFormatException(path);
        return text;
    }

    private static bool ExpectBool(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.True) return true;
        if (element.ValueKind == JsonValueKind.False) return false;
        throw new ResponseFormatException(path);
    }

    private static int ExpectNonNegativeInt(JsonElement element, string path)
    {
        if (!TryGetStrictInteger(element, out long value) || value < 0 || value > int.MaxValue)
            throw new ResponseFormatException(path);
        return (int)value;
    }

    internal static bool TryGetStrictInteger(JsonElement element, out long value)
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
}
