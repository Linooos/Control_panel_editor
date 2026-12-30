using System.Buffers;
using System.Globalization;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Host;

/// <summary>Non-sensitive deployment counts included in the management status response.</summary>
public sealed record HubDeploymentCounts(int Active, int Retired, int RevisionsRetained);

/// <summary>
/// Implements the App-only <c>/control/v1/*</c> management semantics: status,
/// deployment list/get, PUT deploy/upgrade, rollback and retire. Authentication
/// and HTTP method/body gates live in <see cref="RuntimeHttpHost"/>; this class
/// validates request bodies, serializes closed-set records and calls the
/// deployment manager under a process-local mutation lock.
/// </summary>
public sealed class ControlApiService
{
    private readonly HubOptions _options;
    private readonly HubRuntimeIdentity _identity;
    private readonly IV4Runtime _v4Runtime;
    private readonly ILegacyRuntime _legacyRuntime;
    private readonly IDeploymentManager _deploymentManager;
    private readonly IDeploymentStore _deploymentStore;
    private readonly HubLogger? _logger;
    private readonly Func<IReadOnlyList<HubProviderStatus>>? _providerStatuses;
    private readonly Func<HubDeploymentCounts>? _deploymentCounts;
    private readonly IBridgeServer? _bridgeServer;
    private readonly IHookSupervisor? _hookSupervisor;
    private readonly IProviderRuntimeControl? _providerRuntime;

    private readonly object _mutationLock = new();
    private readonly object _catalogLock = new();
    private CatalogCache? _catalogCache;

    public ControlApiService(
        HubOptions options,
        HubRuntimeIdentity identity,
        IV4Runtime v4Runtime,
        ILegacyRuntime legacyRuntime,
        IDeploymentManager deploymentManager,
        IDeploymentStore deploymentStore,
        HubLogger? logger = null,
        Func<IReadOnlyList<HubProviderStatus>>? providerStatuses = null,
        Func<HubDeploymentCounts>? deploymentCounts = null,
        IBridgeServer? bridgeServer = null,
        IHookSupervisor? hookSupervisor = null,
        IProviderRuntimeControl? providerRuntime = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _v4Runtime = v4Runtime ?? throw new ArgumentNullException(nameof(v4Runtime));
        _legacyRuntime = legacyRuntime ?? throw new ArgumentNullException(nameof(legacyRuntime));
        _deploymentManager = deploymentManager ?? throw new ArgumentNullException(nameof(deploymentManager));
        _deploymentStore = deploymentStore ?? throw new ArgumentNullException(nameof(deploymentStore));
        _logger = logger;
        _providerStatuses = providerStatuses;
        _deploymentCounts = deploymentCounts;
        _bridgeServer = bridgeServer;
        _hookSupervisor = hookSupervisor;
        _providerRuntime = providerRuntime;
    }

    /// <summary>Actual loopback HTTP port, set by the host once the listener is bound.</summary>
    public int BoundPort { get; set; }

    public HubHttpResponse GetStatus()
    {
        List<DeploymentRecord> active = ReadActiveDeployments();
        HubDeploymentCounts counts = ReadDeploymentCounts(active.Count);
        IReadOnlyList<HubProviderStatus> providers = ReadProviders(active);
        LegacyCatalogInfo legacy = HubHostMetadata.ReadLegacyCatalog(_legacyRuntime);
        CatalogCache catalog = GetCatalogInfo();

        bool bridgeEnabled = !_options.NoBridge && _bridgeServer is not null;
        int bridgePort = bridgeEnabled ? _bridgeServer!.Port : 0;
        bool hookConnected = bridgeEnabled && _bridgeServer!.HookConnected;

        bool hookEnabled = false;
        bool hookInjected = false;
        int? hookTargetPid = null;
        string? hookLastError = null;
        if (!_options.NoHook && _hookSupervisor is not null)
        {
            HookSupervisorStatus status = _hookSupervisor.Status;
            hookEnabled = status.Enabled;
            hookInjected = status.Enabled && status.Injected;
            hookTargetPid = status.Enabled ? status.TargetPid : null;
            hookLastError = status.LastError is null ? null : (_logger?.Sanitize(status.LastError) ?? status.LastError);
        }

        double now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        double uptime = Math.Max(0.0, now - _identity.StartedAtSeconds);
        if (!double.IsFinite(uptime)) uptime = 0.0;

        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteString("name", HubCommandLine.RuntimeName);
            writer.WriteString("runtime", "csharp");
            writer.WriteString("runtimeVersion", HubCommandLine.Version);
            writer.WriteNumber("runtimeApiVersion", 1);
            writer.WriteString("hubInstanceId", _identity.HubInstanceId);
            writer.WriteNumber("pid", _identity.Pid);
            writer.WriteNumber("startedAt", _identity.StartedAtSeconds);
            writer.WriteNumber("uptimeSec", Math.Round(uptime, 3));
            writer.WriteString("stateDir", _options.StateDir);
            writer.WriteNumber("port", BoundPort);
            writer.WriteNumber("leaseTtlSec", _options.LeaseTtlSec);
            writer.WriteBoolean("legacyProviderPublish", _legacyRuntime.ProviderPublishEnabled);

            writer.WriteStartObject("bridge");
            writer.WriteBoolean("enabled", bridgeEnabled);
            writer.WriteNumber("port", bridgePort);
            writer.WriteBoolean("hookConnected", hookConnected);
            writer.WriteEndObject();

            writer.WriteStartObject("hook");
            writer.WriteBoolean("enabled", hookEnabled);
            writer.WriteBoolean("injected", hookInjected);
            if (hookTargetPid.HasValue) writer.WriteNumber("targetPid", hookTargetPid.Value);
            else writer.WriteNull("targetPid");
            if (hookLastError is null) writer.WriteNull("lastError");
            else writer.WriteString("lastError", hookLastError);
            writer.WriteEndObject();

            writer.WriteStartObject("deployments");
            writer.WriteNumber("active", counts.Active);
            writer.WriteNumber("retired", counts.Retired);
            writer.WriteNumber("revisionsRetained", counts.RevisionsRetained);
            writer.WriteEndObject();

            writer.WriteStartArray("providers");
            foreach (HubProviderStatus provider in providers)
            {
                bool online = provider.Registered && provider.Online;
                writer.WriteStartObject();
                writer.WriteString("id", provider.Id);
                writer.WriteBoolean("online", online);
                writer.WriteBoolean("registered", provider.Registered);
                if (provider.Registered && provider.LeaseEpoch.HasValue)
                    writer.WriteNumber("leaseEpoch", provider.LeaseEpoch.Value);
                else
                    writer.WriteNull("leaseEpoch");
                if (online && provider.LeaseExpiresAt.HasValue)
                    writer.WriteNumber("leaseExpiresAt", provider.LeaseExpiresAt.Value);
                else
                    writer.WriteNull("leaseExpiresAt");
                writer.WriteEndObject();
            }
            writer.WriteEndArray();

            writer.WriteStartObject("catalog");
            writer.WriteBoolean("v4Available", catalog.Available);
            writer.WriteString("v4Version", catalog.Version ?? "");
            writer.WriteString("v4Hash", catalog.Hash ?? "");
            writer.WriteBoolean("legacyAvailable", legacy.Available);
            writer.WriteEndObject();

            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    public HubHttpResponse ListDeployments()
    {
        List<DeploymentRecord> active = ReadActiveDeployments();
        active.Sort(CompareActiveDeployments);
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("deployments");
            foreach (DeploymentRecord record in active)
            {
                DeploymentRecord output = record.Status == DeploymentStatus.Active
                    ? record
                    : WithStatus(record, DeploymentStatus.Active);
                DeploymentJson.WriteRecord(writer, output);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    public HubHttpResponse GetDeployment(string deploymentId, string? revisionRaw)
    {
        DeploymentValidator.ValidateDeploymentId(deploymentId);

        long? revision = null;
        if (revisionRaw is not null)
        {
            if (!TryParsePositiveLong(revisionRaw, out long parsed))
                throw HubApiException.Validation("invalid_revision", "$.revision", "revision must be a positive integer");
            revision = parsed;
        }

        DeploymentSlotState? slot = TryFindSlot(deploymentId);
        DeploymentRecord? record = _deploymentManager.Get(deploymentId, revision);
        if (record is null)
        {
            if (revision.HasValue)
            {
                bool slotExists = slot is not null || _deploymentManager.Get(deploymentId) is not null;
                throw slotExists
                    ? HubApiException.NotFound("unknown_revision", "deployment revision not retained")
                    : HubApiException.NotFound("unknown_deployment", "deployment does not exist");
            }
            throw HubApiException.NotFound("unknown_deployment", "deployment does not exist");
        }

        DeploymentStatus effectiveStatus = slot?.Status ?? record.Status;
        DeploymentRecord output = record.Status == effectiveStatus ? record : WithStatus(record, effectiveStatus);
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WritePropertyName("deployment");
            DeploymentJson.WriteRecord(writer, output);
            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    public HubHttpResponse PutDeployment(string deploymentId, byte[] rawBody)
    {
        CatalogCapabilities capabilities = GetEffectiveCatalogCapabilities();
        DeploymentPutRequest request = DeploymentValidator.ValidatePut(deploymentId, rawBody, capabilities);
        DeploymentRecord record;
        lock (_mutationLock)
        {
            record = _deploymentManager.Deploy(request);
        }
        int status = request.BaseRevision == 0 ? 201 : 200;
        return DeploymentEnvelope(status, record);
    }

    public HubHttpResponse Rollback(string deploymentId, byte[] rawBody)
    {
        RollbackRequest request = DeploymentValidator.ValidateRollback(deploymentId, rawBody);
        DeploymentRecord record;
        lock (_mutationLock)
        {
            record = _deploymentManager.Rollback(deploymentId, request);
        }
        return DeploymentEnvelope(200, record);
    }

    public HubHttpResponse Retire(string deploymentId, byte[] rawBody)
    {
        RetireRequest request = DeploymentValidator.ValidateRetire(deploymentId, rawBody);
        DeploymentRecord record;
        lock (_mutationLock)
        {
            record = _deploymentManager.Retire(deploymentId, request);
        }
        return DeploymentEnvelope(200, record);
    }

    // ------------------------------------------------------------------ managed provider runtime

    public HubHttpResponse ListProviderRuntime()
    {
        IProviderRuntimeControl runtime = RequireProviderRuntime();
        IReadOnlyList<ProviderRuntimeStatus> statuses = runtime.ListRuntime();
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("providers");
            foreach (ProviderRuntimeStatus status in statuses)
                WriteRuntimeStatus(writer, status);
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    public HubHttpResponse GetProviderRuntime(string providerId)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        ProviderRuntimeStatus status = RequireProviderRuntime().GetRuntime(providerId);
        return RuntimeEnvelope(status);
    }

    public HubHttpResponse PutProviderRuntime(string providerId, byte[] rawBody)
    {
        ProviderRuntimePut request = ProviderRuntimeValidator.ParsePut(providerId, rawBody);
        ProviderRuntimeStatus status = RequireProviderRuntime().PutRuntime(request);
        return RuntimeEnvelope(status);
    }

    public HubHttpResponse RetryProviderRuntime(string providerId, byte[] rawBody)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        ProviderRuntimeValidator.ValidateRetryBody(rawBody);
        ProviderRuntimeStatus status = RequireProviderRuntime().RetryRuntime(providerId);
        return RuntimeEnvelope(status);
    }

    public HubHttpResponse DeleteProviderRuntime(string providerId)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        RequireProviderRuntime().DeleteRuntime(providerId);
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    private IProviderRuntimeControl RequireProviderRuntime() =>
        _providerRuntime ?? throw new HubApiException(
            503, "provider_supervisor_unavailable", "provider supervisor is unavailable");

    private static HubHttpResponse RuntimeEnvelope(ProviderRuntimeStatus status)
    {
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WritePropertyName("runtime");
            WriteRuntimeStatus(writer, status);
            writer.WriteEndObject();
        });
        return new HubHttpResponse(200, body);
    }

    private static void WriteRuntimeStatus(Utf8JsonWriter writer, ProviderRuntimeStatus status)
    {
        writer.WriteStartObject();
        writer.WriteString("providerId", status.ProviderId);
        writer.WriteString("program", status.Program);
        if (status.Version is null) writer.WriteNull("version");
        else writer.WriteString("version", status.Version);
        writer.WriteString("state", ProviderRuntimeStates.ToWire(status.State));
        writer.WriteNumber("attempt", status.Attempt);
        writer.WriteNumber("maxAttempts", status.MaxAttempts);
        if (status.LastError is not null)
            writer.WriteString("lastError", status.LastError);
        writer.WriteNumber("updatedAt", status.UpdatedAt);
        writer.WriteBoolean("managed", true);
        writer.WriteEndObject();
    }

    private static HubHttpResponse DeploymentEnvelope(int status, DeploymentRecord record)
    {
        byte[] body = HubWireJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("ok", true);
            writer.WritePropertyName("deployment");
            DeploymentJson.WriteRecord(writer, record);
            writer.WriteEndObject();
        });
        return new HubHttpResponse(status, body);
    }

    private List<DeploymentRecord> ReadActiveDeployments()
    {
        try
        {
            return _deploymentManager.ListActive().ToList();
        }
        catch (Exception ex)
        {
            _logger?.Exception("control_list_active_failed", ex);
            return new List<DeploymentRecord>();
        }
    }

    private HubDeploymentCounts ReadDeploymentCounts(int activeFallback)
    {
        if (_deploymentCounts is not null)
        {
            try
            {
                HubDeploymentCounts counts = _deploymentCounts();
                return new HubDeploymentCounts(
                    Math.Max(0, counts.Active),
                    Math.Max(0, counts.Retired),
                    Math.Max(0, counts.RevisionsRetained));
            }
            catch (Exception ex)
            {
                _logger?.Exception("control_deployment_counts_failed", ex);
            }
        }

        int retired = 0;
        int retained = 0;
        try
        {
            DeploymentStoreState state = _deploymentStore.Load();
            if (state?.Slots is not null)
            {
                foreach (DeploymentSlotState slot in state.Slots)
                {
                    if (slot.Status == DeploymentStatus.Retired) retired++;
                    retained += slot.Revisions?.Count ?? 0;
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Exception("control_deployment_counts_failed", ex);
        }
        return new HubDeploymentCounts(activeFallback, retired, Math.Max(retained, activeFallback));
    }

    private IReadOnlyList<HubProviderStatus> ReadProviders(IReadOnlyList<DeploymentRecord> active)
    {
        var merged = new Dictionary<string, HubProviderStatus>(StringComparer.Ordinal);
        IReadOnlyList<HubProviderStatus>? supplied = null;
        if (_providerStatuses is not null)
        {
            try
            {
                supplied = _providerStatuses();
            }
            catch (Exception ex)
            {
                _logger?.Exception("control_provider_status_failed", ex);
            }
        }
        if (supplied is not null)
        {
            foreach (HubProviderStatus provider in supplied)
            {
                if (provider is null || string.IsNullOrEmpty(provider.Id)) continue;
                merged[provider.Id] = provider;
            }
        }
        else
        {
            Dictionary<string, bool> online = ReadSnapshotOnline();
            foreach (KeyValuePair<string, bool> pair in online)
                merged[pair.Key] = new HubProviderStatus(pair.Key, pair.Value, pair.Value, null, null);
        }

        foreach (DeploymentRecord record in active)
        {
            string providerId = record.Blueprint?.Provider?.Id ?? "";
            if (providerId.Length == 0 || merged.ContainsKey(providerId)) continue;
            merged[providerId] = new HubProviderStatus(providerId, false, false, null, null);
        }

        return merged.Values
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private Dictionary<string, bool> ReadSnapshotOnline()
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            HubHttpResponse response = _v4Runtime.GetSnapshot(null);
            if (response.StatusCode != 200 || response.Body is null) return result;
            using JsonDocument doc = JsonDocument.Parse(response.Body);
            if (!doc.RootElement.TryGetProperty("providers", out JsonElement providers) ||
                providers.ValueKind != JsonValueKind.Array) return result;
            foreach (JsonElement provider in providers.EnumerateArray())
            {
                if (provider.ValueKind != JsonValueKind.Object) continue;
                if (!provider.TryGetProperty("id", out JsonElement idEl) || idEl.ValueKind != JsonValueKind.String) continue;
                bool online = provider.TryGetProperty("online", out JsonElement onlineEl) &&
                              onlineEl.ValueKind == JsonValueKind.True;
                result[idEl.GetString() ?? ""] = online;
            }
        }
        catch (Exception ex)
        {
            _logger?.Exception("control_snapshot_online_failed", ex);
        }
        return result;
    }

    private DeploymentSlotState? TryFindSlot(string deploymentId)
    {
        try
        {
            DeploymentStoreState state = _deploymentStore.Load();
            return state?.Slots?.FirstOrDefault(s => string.Equals(s.DeploymentId, deploymentId, StringComparison.Ordinal));
        }
        catch (Exception ex)
        {
            _logger?.Exception("control_slot_lookup_failed", ex);
            return null;
        }
    }

    private CatalogCache GetCatalogInfo()
    {
        lock (_catalogLock)
        {
            if (_catalogCache is not null) return _catalogCache;
            try
            {
                HubHttpResponse response = _v4Runtime.GetCatalog();
                if (response.StatusCode == 200 && response.Body is { Length: > 0 })
                {
                    ControlCatalogV4 model = ControlV4Validator.ParseCatalog(response.Body);
                    string version = string.IsNullOrEmpty(_v4Runtime.CatalogVersion)
                        ? model.CatalogVersion
                        : _v4Runtime.CatalogVersion;
                    string hash = string.IsNullOrEmpty(_v4Runtime.CatalogHash)
                        ? HubWireJson.CanonicalSha256(response.Body)
                        : _v4Runtime.CatalogHash;
                    _catalogCache = new CatalogCache(
                        true, version, hash, CatalogCapabilities.FromCatalog(model));
                    return _catalogCache;
                }
            }
            catch (Exception ex)
            {
                _logger?.Exception("control_v4_catalog_failed", ex);
            }
            _catalogCache = new CatalogCache(
                false,
                _v4Runtime.CatalogVersion,
                _v4Runtime.CatalogHash,
                CatalogCapabilities.CompiledDefault);
            return _catalogCache;
        }
    }

    private CatalogCapabilities GetEffectiveCatalogCapabilities()
    {
        CatalogCache cache = GetCatalogInfo();
        if (!cache.Available)
            throw new HubApiException(503, "catalog_unavailable", "v4 catalog is unavailable");
        return cache.Capabilities ?? CatalogCapabilities.CompiledDefault;
    }

    private static int CompareActiveDeployments(DeploymentRecord a, DeploymentRecord b)
    {
        int order = a.Blueprint.Provider.Order.CompareTo(b.Blueprint.Provider.Order);
        if (order != 0) return order;
        int id = string.CompareOrdinal(a.Blueprint.Provider.Id, b.Blueprint.Provider.Id);
        if (id != 0) return id;
        return string.CompareOrdinal(a.DeploymentId, b.DeploymentId);
    }

    private static DeploymentRecord WithStatus(DeploymentRecord record, DeploymentStatus status) =>
        new()
        {
            DeploymentId = record.DeploymentId,
            Revision = record.Revision,
            ApprovedAt = record.ApprovedAt,
            ApprovedBy = record.ApprovedBy,
            Digest = record.Digest,
            ActivatedAt = record.ActivatedAt,
            Status = status,
            RollbackOf = record.RollbackOf,
            Blueprint = record.Blueprint,
        };

    internal static bool TryParsePositiveLong(string raw, out long value)
    {
        value = 0;
        if (string.IsNullOrEmpty(raw)) return false;
        foreach (char ch in raw)
        {
            if (ch < '0' || ch > '9') return false;
        }
        return long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    private sealed record CatalogCache(
        bool Available,
        string? Version,
        string? Hash,
        CatalogCapabilities? Capabilities);
}
