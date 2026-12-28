using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Contracts;

namespace WinControlBar.Hub.Core.Legacy;

public interface ILegacyClock
{
    DateTimeOffset UtcNow { get; }
    double MonotonicSeconds { get; }
}

public sealed class SystemLegacyClock : ILegacyClock
{
    public static readonly SystemLegacyClock Instance = new();

    private SystemLegacyClock()
    {
    }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public double MonotonicSeconds => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
}

public sealed record LegacyRuntimeOptions
{
    public required string HubInstanceId { get; init; }
    public double LeaseTtlSec { get; init; } = 6.0;
    public bool ProviderPublishEnabled { get; init; }
    public string? CatalogFile { get; init; }
    public Action<byte[], long>? SnapshotSink { get; init; }
    public Func<bool>? HookConnected { get; init; }
    public Action<string>? Log { get; init; }
}

/// <summary>Compact legacy snapshot JSON (UTF-8, without trailing newline) and its seq.</summary>
public sealed record LegacySnapshotFrame(byte[] JsonUtf8, long Sequence);

/// <summary>
/// Frozen legacy v2 runtime: catalog, rows/tiles, provider leases, state
/// authority, events and read-only App/debug projections. Completely isolated
/// from v4 state; never reads or mutates v4 objects.
/// </summary>
public sealed class LegacyRuntime : ILegacyRuntime
{
    private static readonly Regex ProviderIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{1,47}\z", RegexOptions.CultureInvariant);
    private static readonly Regex InstanceRegex =
        new(@"\A[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> ProviderActions =
        new(["publish", "state", "heartbeat", "events", "retire"], StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, string> EmptyHeaders =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();
    private readonly ILegacyClock _clock;
    private readonly string _hubInstanceId;
    private readonly double _ttl;
    private readonly bool _providerPublishEnabled;
    private readonly LegacyCatalogSnapshot? _catalog;
    private readonly LegacyCatalogException? _catalogError;
    private readonly Action<string>? _log;
    private readonly List<LegacyProvider> _providers = new();
    private readonly List<KeyValuePair<string, RetiredTombstone>> _retired = new();
    private Action<byte[], long>? _snapshotSink;
    private Func<bool>? _hookConnectedProvider;
    private long _snapshotSeq;
    private long _eventSeq;
    private long _totalRejectedEvents;
    private bool _stopping;

    public LegacyRuntime(LegacyRuntimeOptions options, ILegacyClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrEmpty(options.HubInstanceId))
            throw new ArgumentException("HubInstanceId is required", nameof(options));
        if (!double.IsFinite(options.LeaseTtlSec) || options.LeaseTtlSec <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "LeaseTtlSec must be finite and positive");

        _hubInstanceId = options.HubInstanceId;
        _ttl = options.LeaseTtlSec;
        _providerPublishEnabled = options.ProviderPublishEnabled;
        _clock = clock ?? SystemLegacyClock.Instance;
        _snapshotSink = options.SnapshotSink;
        _hookConnectedProvider = options.HookConnected;
        _log = options.Log;

        string catalogPath = options.CatalogFile ?? LegacyCatalogLoader.DefaultCatalogPath();
        try
        {
            _catalog = LegacyCatalogLoader.LoadFile(catalogPath);
        }
        catch (LegacyCatalogException ex)
        {
            _catalogError = ex;
            _catalog = null;
        }
    }

    public LegacyRuntime(
        string hubInstanceId,
        double leaseTtlSec = 6.0,
        bool providerPublishEnabled = false,
        string? catalogFile = null,
        Action<byte[], long>? snapshotSink = null,
        Func<bool>? hookConnected = null,
        ILegacyClock? clock = null)
        : this(
            new LegacyRuntimeOptions
            {
                HubInstanceId = hubInstanceId,
                LeaseTtlSec = leaseTtlSec,
                ProviderPublishEnabled = providerPublishEnabled,
                CatalogFile = catalogFile,
                SnapshotSink = snapshotSink,
                HookConnected = hookConnected,
            },
            clock)
    {
    }

    public bool ProviderPublishEnabled => _providerPublishEnabled;
    public bool CatalogAvailable => _catalog is not null;
    public int? SchemaVersion => _catalog?.SchemaVersion;
    public string? CatalogVersion => _catalog?.CatalogVersion;
    public string? CatalogHash => _catalog?.CatalogHash;
    public LegacyCatalogException? CatalogError => _catalogError;
    public string HubInstanceId => _hubInstanceId;
    public double LeaseTtlSec => _ttl;

    public long SnapshotSeq
    {
        get
        {
            lock (_gate)
                return _snapshotSeq;
        }
    }

    public long EventSeq
    {
        get
        {
            lock (_gate)
                return _eventSeq;
        }
    }

    public bool HookConnected
    {
        get
        {
            Func<bool>? provider;
            lock (_gate)
                provider = _hookConnectedProvider;
            try
            {
                return provider is not null && provider();
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Optional snapshot push sink; wire to LegacyBridgeServer.SubmitLegacySnapshotAsync.</summary>
    public Action<byte[], long>? SnapshotSink
    {
        get
        {
            lock (_gate)
                return _snapshotSink;
        }
        set
        {
            lock (_gate)
                _snapshotSink = value;
        }
    }

    /// <summary>Optional source of HookConnected; wire to () => bridge.HookConnected.</summary>
    public Func<bool>? HookConnectedProvider
    {
        get
        {
            lock (_gate)
                return _hookConnectedProvider;
        }
        set
        {
            lock (_gate)
                _hookConnectedProvider = value;
        }
    }

    /// <summary>Wakes legacy long polls during shutdown.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }
    }

    // ---------------------------------------------------------------- read-only projections

    public HubHttpResponse GetHealth()
    {
        LJson schema = _catalog is null ? LNull.Instance : LNumber.FromLong(_catalog.SchemaVersion);
        LJson version = _catalog is null ? LNull.Instance : new LString(_catalog.CatalogVersion);
        LJson hash = _catalog is null ? LNull.Instance : new LString(_catalog.CatalogHash);
        var health = new LObject()
            .Add("ok", true)
            .Add("name", Constants.HubName)
            .Add("api", Constants.Api)
            .Add("catalogAvailable", _catalog is not null)
            .Add("schemaVersion", schema)
            .Add("catalogVersion", version)
            .Add("catalogHash", hash);
        if (_catalog is null && _catalogError is not null)
            health.Add("catalogError", _catalogError.ToErrorObject());
        return LegacyHttp.Json(200, health);
    }

    public HubHttpResponse GetCatalog()
    {
        if (_catalog is null)
            return LegacyHttp.Error(new LegacyApiException(503, "catalog_unavailable", "no valid catalog snapshot is loaded"));
        return LegacyHttp.Json(200, _catalog.ToDocument());
    }

    public LegacySnapshotFrame GetSnapshotFrame()
    {
        lock (_gate)
        {
            LObject snapshot = SnapshotLocked();
            return new LegacySnapshotFrame(LegacyJson.SerializeUtf8(snapshot), _snapshotSeq);
        }
    }

    public HubHttpResponse GetAppSnapshot()
    {
        LObject snapshot;
        var summaries = new List<(string Id, string Title, bool Online)>();
        long seq;
        lock (_gate)
        {
            snapshot = SnapshotLocked();
            seq = _snapshotSeq;
            var ordered = new List<LegacyProvider>(_providers);
            ordered.Sort(static (a, b) =>
            {
                int c = a.Order.CompareTo(b.Order);
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
            });
            foreach (LegacyProvider p in ordered)
                summaries.Add((p.Id, p.Title, p.Online));
        }

        (bool ok, LObject obj) = BuildAppSnapshotProjection(
            snapshot,
            seq,
            _clock.UtcNow,
            HookConnected,
            _catalog is not null,
            _catalog?.CatalogVersion,
            _catalog?.CatalogHash,
            _ttl,
            summaries,
            Constants.AppSnapshotMaxBytes);
        if (!ok)
            return LegacyHttp.Error(new LegacyApiException(503, "app_snapshot_unavailable", "projection exceeds size bound"));
        return LegacyHttp.Json(200, obj);
    }

    internal static (bool Ok, LObject Obj) BuildAppSnapshotProjection(
        LObject snapshot,
        long seq,
        DateTimeOffset capturedAt,
        bool hookConnected,
        bool catalogAvailable,
        string? catalogVersion,
        string? catalogHash,
        double ttl,
        IReadOnlyList<(string Id, string Title, bool Online)> summaries,
        int maxBytes)
    {
        var providers = new LArray();
        foreach ((string id, string title, bool online) in summaries)
            providers.Add(new LObject().Add("provider", id).Add("title", title).Add("online", online));
        var rows = new LArray();
        foreach (LJson item in ((LArray)snapshot["rows"]!).Items)
            rows.Add(item);
        var tiles = new LArray();
        foreach (LJson item in ((LArray)snapshot["tiles"]!).Items)
            tiles.Add(item);

        var obj = new LObject()
            .Add("schemaVersion", Constants.AppSnapshotSchema)
            .Add("seq", seq)
            .Add("capturedAt", FormatCapturedAt(capturedAt))
            .Add("hookConnected", hookConnected)
            .Add(
                "catalog",
                new LObject()
                    .Add("available", catalogAvailable)
                    .Add("version", catalogVersion is null ? LNull.Instance : new LString(catalogVersion))
                    .Add("hash", catalogHash is null ? LNull.Instance : new LString(catalogHash)))
            .Add("leaseTtlSec", ttl)
            .Add("providers", providers)
            .Add("rows", rows)
            .Add("tiles", tiles)
            .Add("truncated", false);

        if (LegacyJson.SerializeUtf8(obj).Length > maxBytes)
        {
            obj["truncated"] = LBool.True;
            while (LegacyJson.SerializeUtf8(obj).Length > maxBytes && tiles.Count > 0)
                tiles.RemoveLast();
            while (LegacyJson.SerializeUtf8(obj).Length > maxBytes && rows.Count > 0)
                rows.RemoveLast();
        }
        if (LegacyJson.SerializeUtf8(obj).Length > maxBytes)
            return (false, obj);
        return (true, obj);
    }

    public HubHttpResponse GetDebugSnapshot()
    {
        LObject result;
        lock (_gate)
        {
            var providers = new LArray();
            foreach (LegacyProvider p in _providers)
            {
                int pendingSlider = p.SliderPending.Count;
                int pendingDiscrete = PendingDiscreteCount(p);
                (int sliderSlots, int discreteSlots) = ProviderRowCounts(p);
                var rowIds = new LArray();
                foreach (LegacyRow row in p.Rows)
                    rowIds.Add(row.Id);
                var tileIds = new LArray();
                foreach (LegacyTile tile in p.Tiles)
                    tileIds.Add(tile.Id);
                providers.Add(
                    new LObject()
                        .Add("id", p.Id)
                        .Add("title", p.Title)
                        .Add("order", p.Order)
                        .Add("online", p.Online)
                        .Add("instance", p.Instance)
                        .Add("leaseEpoch", p.LeaseEpoch)
                        .Add("layoutRevision", p.LayoutRevision)
                        .Add("stateRev", p.StateRev)
                        .Add("eventEpoch", p.EventEpoch)
                        .Add("pendingEvents", pendingSlider + pendingDiscrete)
                        .Add("pendingSlider", pendingSlider)
                        .Add("pendingDiscrete", pendingDiscrete)
                        .Add("dropped", p.TotalDropped)
                        .Add("rejectedEvents", p.RejectedEvents)
                        .Add("sliderSlots", sliderSlots)
                        .Add("discreteSlots", discreteSlots)
                        .Add("rows", rowIds)
                        .Add("tiles", tileIds));
            }
            result = new LObject()
                .Add("snapshot", SnapshotLocked())
                .Add("providers", providers)
                .Add("snapshotSeq", _snapshotSeq)
                .Add("eventSeq", _eventSeq)
                .Add("totalRejectedEvents", _totalRejectedEvents)
                .Add("ttl", _ttl);
        }
        result.Add("hookConnected", HookConnected);
        result.Add("catalogAvailable", _catalog is not null);
        return LegacyHttp.Json(200, result);
    }

    // ---------------------------------------------------------------- provider HTTP surface

    public HubHttpResponse HandleProviderRequest(
        string method,
        string providerId,
        string action,
        string? query,
        IReadOnlyDictionary<string, string> headers,
        byte[]? rawBody)
    {
        if (!ProviderPublishEnabled)
            return LegacyHttp.GateForbidden();
        try
        {
            if (providerId is null || !ProviderIdRegex.IsMatch(providerId) || action is null || !ProviderActions.Contains(action))
                throw Err(404, "not_found", "no such route");
            IReadOnlyDictionary<string, string> hdrs = headers ?? EmptyHeaders;
            string verb = method ?? "";
            if (string.Equals(action, "events", StringComparison.Ordinal))
                return HandleEvents(verb, providerId, query, hdrs);
            return HandlePostAction(verb, providerId, action, hdrs, rawBody);
        }
        catch (LegacyApiException ex)
        {
            return LegacyHttp.Error(ex);
        }
        catch (Exception ex)
        {
            Log("legacy_runtime_error " + ex.GetType().Name);
            return LegacyHttp.Error(new LegacyApiException(500, "internal_error", "internal error"));
        }
    }

    private HubHttpResponse HandleEvents(
        string method,
        string providerId,
        string? query,
        IReadOnlyDictionary<string, string> headers)
    {
        if (!string.Equals(method, "GET", StringComparison.Ordinal))
            throw Err(405, "method_not_allowed", "GET only", ("allow", "GET"));
        List<KeyValuePair<string, string>> pairs = LegacyQuery.Parse(query);
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (KeyValuePair<string, string> kv in pairs)
        {
            if (!string.Equals(kv.Key, "wait", StringComparison.Ordinal))
                throw Err(400, "bad_request", "unknown query parameter");
            if (!grouped.TryGetValue(kv.Key, out List<string>? values))
            {
                values = new List<string>();
                grouped[kv.Key] = values;
                order.Add(kv.Key);
            }
            values.Add(kv.Value);
        }
        double wait = 0.0;
        if (grouped.TryGetValue("wait", out List<string>? waitValues))
        {
            if (waitValues.Count != 1)
                throw Err(400, "bad_request", "one wait value");
            string rawWait = waitValues[0].Trim();
            if (!double.TryParse(rawWait, NumberStyles.Float, CultureInfo.InvariantCulture, out wait))
                throw Err(422, "invalid_wait", "wait must be a number");
        }
        _ = order;
        string instance = CheckInstanceHeader(headers);
        long? epoch = ParseEpochHeader(headers);
        LObject response = PollEvents(providerId, instance, epoch, wait);
        return LegacyHttp.Json(200, response);
    }

    private HubHttpResponse HandlePostAction(
        string method,
        string providerId,
        string action,
        IReadOnlyDictionary<string, string> headers,
        byte[]? rawBody)
    {
        if (!string.Equals(method, "POST", StringComparison.Ordinal))
            throw Err(405, "method_not_allowed", "POST only", ("allow", "POST"));
        string instance = CheckInstanceHeader(headers);
        long? epoch = ParseEpochHeader(headers);
        if (string.Equals(action, "heartbeat", StringComparison.Ordinal))
        {
            CheckOptionalLength(headers, rawBody);
            return LegacyHttp.Json(200, Heartbeat(providerId, instance, epoch));
        }
        if (string.Equals(action, "retire", StringComparison.Ordinal))
        {
            CheckOptionalLength(headers, rawBody);
            return LegacyHttp.Json(200, Retire(providerId, instance, epoch));
        }

        string? contentType = LegacyHeaderUtil.Get(headers, "Content-Type");
        if (!LegacyHeaderUtil.IsJsonContentType(contentType))
            throw Err(415, "unsupported_media_type", "Content-Type must be application/json");
        CheckOptionalLength(headers, rawBody);
        byte[] bytes = rawBody ?? Array.Empty<byte>();
        if (bytes.Length > Constants.MaxHttpBodyBytes)
            throw Err(413, "payload_too_large", "body too large");
        LJson parsed;
        try
        {
            parsed = LegacyJson.Parse(bytes, rejectDuplicateKeys: false, allowNonFiniteConstants: false);
        }
        catch (LegacyJsonException)
        {
            throw Err(400, "invalid_json", "invalid JSON body");
        }
        if (string.Equals(action, "publish", StringComparison.Ordinal))
        {
            (int status, LObject response) = Publish(providerId, instance, epoch, parsed);
            return LegacyHttp.Json(status, response);
        }
        if (string.Equals(action, "state", StringComparison.Ordinal))
            return LegacyHttp.Json(200, ApplyState(providerId, instance, epoch, parsed));
        throw Err(404, "not_found", "no such route");
    }

    private static void CheckOptionalLength(IReadOnlyDictionary<string, string> headers, byte[]? rawBody)
    {
        string? cl = LegacyHeaderUtil.Get(headers, "Content-Length");
        if (cl is not null)
        {
            if (!long.TryParse(cl.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n < 0)
                throw Err(400, "bad_request", "bad Content-Length");
            if (n > Constants.MaxHttpBodyBytes)
                throw Err(413, "payload_too_large", "body too large");
        }
        if (rawBody is not null && rawBody.Length > Constants.MaxHttpBodyBytes)
            throw Err(413, "payload_too_large", "body too large");
    }

    private static string CheckInstanceHeader(IReadOnlyDictionary<string, string> headers)
    {
        string? raw = LegacyHeaderUtil.Get(headers, "X-WCB-Instance");
        if (raw is null || !InstanceRegex.IsMatch(raw))
            throw Err(422, "invalid_instance", "X-WCB-Instance must be 1..64 [A-Za-z0-9._-]");
        return raw;
    }

    private static long? ParseEpochHeader(IReadOnlyDictionary<string, string> headers)
    {
        string? raw = LegacyHeaderUtil.Get(headers, "X-WCB-Epoch");
        if (raw is null)
            return null;
        string text = raw.Trim();
        if (!BigInteger.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger value) || value < 0)
            throw Err(422, "invalid_epoch", "X-WCB-Epoch must be >= 0");
        if (value > long.MaxValue)
            return long.MaxValue;
        return (long)value;
    }

    // ---------------------------------------------------------------- provider state machine

    private (int Status, LObject Response) Publish(string pid, string instance, long? epoch, LJson bodyNode)
    {
        CheckInstanceValue(instance);
        LegacyCatalogSnapshot? catalogNullable = _catalog;
        if (catalogNullable is null)
            throw Err(503, "catalog_unavailable", "no valid catalog snapshot is loaded");
        LegacyCatalogSnapshot catalog = catalogNullable;
        if (bodyNode is not LObject body)
            throw Err(422, "invalid_manifest", "body must be an object");
        foreach (KeyValuePair<string, LJson> kv in body.Properties)
        {
            if (kv.Key is not ("title" or "order" or "rows" or "tiles" or "instance"))
                throw Err(422, "unknown_field", $"unknown publish field: '{kv.Key}'");
        }

        string title = pid;
        if (body.TryGetValue("title", out LJson? titleNode))
        {
            if (titleNode is not LString ts)
                throw Err(422, "invalid_title", "title must be 1..32 characters / 128 bytes");
            title = ts.Value;
        }
        if (!LegacyModel.TextOk(title, 1, 32, 128))
            throw Err(422, "invalid_title", "title must be 1..32 characters / 128 bytes");

        int order = 100;
        if (body.TryGetValue("order", out LJson? orderNode))
        {
            if (orderNode is not LNumber on || !on.IsInteger || on.IsNonFinite ||
                !on.TryGetInt64(out long ov) || ov < -1000 || ov > 1000)
            {
                throw Err(422, "invalid_order", "order must be an integer in -1000..1000");
            }
            order = (int)ov;
        }

        if (body.TryGetValue("instance", out LJson? bodyInstance) &&
            !(bodyInstance is LString bis && string.Equals(bis.Value, instance, StringComparison.Ordinal)))
        {
            throw Err(409, "superseded", "body instance mismatch");
        }

        if (!body.ContainsKey("rows"))
            throw Err(422, "missing_field", "rows is required");
        LJson rowsRaw = body["rows"]!;
        LJson tilesRaw = body.TryGetValue("tiles", out LJson? tilesNode) && tilesNode is not null ? tilesNode : new LArray();

        lock (_gate)
        {
            double nowMono = _clock.MonotonicSeconds;
            DateTimeOffset now = _clock.UtcNow;
            LegacyProvider? p = FindProviderLocked(pid);
            if (p is null)
            {
                if (!IsUnsetEpoch(epoch))
                    throw Err(409, "superseded", "no provider exists for epoch");
                if (_providers.Count >= Constants.MaxProviders)
                    throw Err(422, "provider_limit", $"at most {Constants.MaxProviders} providers");
                List<LegacyRow> rows = LegacyModel.NormalizeRows(catalog, rowsRaw);
                List<LegacyTile> tiles = LegacyModel.NormalizeTiles(tilesRaw);
                tiles.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
                CheckQuotasExcludingLocked(null, rows, tiles);
                p = new LegacyProvider
                {
                    Id = pid,
                    Title = title,
                    Order = order,
                    Instance = instance,
                    LastHeartbeat = now,
                    RateTime = nowMono,
                    RateTokens = Constants.RateCap,
                };
                p.Rows = rows;
                p.Tiles = tiles;
                _providers.Add(p);
                RemoveRetiredLocked(pid);
                ChangedLocked();
                return (201, PublishResponse(p, noop: false));
            }

            if (!string.Equals(instance, p.Instance, StringComparison.Ordinal))
            {
                if (!IsUnsetEpoch(epoch))
                    throw Err(409, "superseded", "wrong instance or epoch", ("leaseEpoch", p.LeaseEpoch));
                double elapsed = (now - p.LastHeartbeat).TotalSeconds;
                if (elapsed <= _ttl)
                {
                    int retryMs = Math.Max(1, (int)Math.Ceiling((_ttl - elapsed) * 1000.0));
                    throw new LegacyApiException(409, "already_claimed", "provider is still online", ("retryAfterMs", retryMs));
                }
                ConsumeRateLocked(p, nowMono);
                List<LegacyRow> rows = LegacyModel.NormalizeRows(catalog, rowsRaw);
                List<LegacyTile> tiles = LegacyModel.NormalizeTiles(tilesRaw);
                tiles.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
                CheckQuotasExcludingLocked(p, rows, tiles);
                p.Instance = instance;
                p.Title = title;
                p.Order = order;
                p.LeaseEpoch += 1;
                p.LayoutRevision += 1;
                p.StateRev = 0;
                p.EventEpoch += 1;
                ClearPendingLocked(p);
                p.PollOwner = null;
                p.LastStateSig = null;
                p.LastStateResponse = null;
                p.Rows = rows;
                p.Tiles = tiles;
                p.Online = true;
                p.LastHeartbeat = now;
                Monitor.PulseAll(_gate);
                ChangedLocked();
                return (201, PublishResponse(p, noop: false));
            }

            if (epoch != p.LeaseEpoch)
                throw Err(409, "superseded", "lease epoch is not current", ("leaseEpoch", p.LeaseEpoch));
            ConsumeRateLocked(p, nowMono);
            List<LegacyRow> newRows = LegacyModel.NormalizeRows(catalog, rowsRaw);
            List<LegacyTile> newTiles = LegacyModel.NormalizeTiles(tilesRaw);
            newTiles.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
            CheckQuotasExcludingLocked(p, newRows, newTiles);
            bool sameMeta = string.Equals(p.Title, title, StringComparison.Ordinal) &&
                            p.Order == order &&
                            RowsEqual(p.Rows, newRows) &&
                            TilesEqual(p.Tiles, newTiles);
            p.LastHeartbeat = now;
            if (sameMeta)
            {
                bool wasOnline = p.Online;
                p.Online = true;
                if (!wasOnline)
                    ChangedLocked();
                return (200, PublishResponse(p, noop: true));
            }
            p.Title = title;
            p.Order = order;
            p.LayoutRevision += 1;
            p.StateRev = 0;
            p.EventEpoch += 1;
            ClearPendingLocked(p);
            p.LastStateSig = null;
            p.LastStateResponse = null;
            p.Rows = newRows;
            p.Tiles = newTiles;
            p.Online = true;
            Monitor.PulseAll(_gate);
            ChangedLocked();
            return (200, PublishResponse(p, noop: false));
        }
    }

    private LObject Heartbeat(string pid, string instance, long? epoch)
    {
        CheckInstanceValue(instance);
        lock (_gate)
        {
            LegacyProvider p = FindProviderLocked(pid) ?? throw Err(404, "provider_not_found", "unknown provider");
            Fence(p, instance, epoch);
            bool was = p.Online;
            p.Online = true;
            p.LastHeartbeat = _clock.UtcNow;
            if (!was)
                ChangedLocked();
            return new LObject()
                .Add("ok", true)
                .Add("online", true)
                .Add("serverTime", UnixSeconds(_clock.UtcNow))
                .Add("leaseTtlSec", _ttl)
                .Add("leaseEpoch", p.LeaseEpoch);
        }
    }

    private LObject Retire(string pid, string instance, long? epoch)
    {
        CheckInstanceValue(instance);
        lock (_gate)
        {
            LegacyProvider? p = FindProviderLocked(pid);
            if (p is null)
            {
                int tombIndex = FindRetiredIndexLocked(pid);
                if (tombIndex >= 0 && string.Equals(_retired[tombIndex].Value.Instance, instance, StringComparison.Ordinal) &&
                    epoch.HasValue && _retired[tombIndex].Value.Epoch == epoch.Value)
                {
                    return new LObject()
                        .Add("ok", true)
                        .Add("provider", pid)
                        .Add("retired", true)
                        .Add("alreadyRetired", true);
                }
                throw Err(404, "provider_not_found", "unknown provider");
            }
            Fence(p, instance, epoch);
            SetRetiredLocked(pid, new RetiredTombstone(p.Instance, p.LeaseEpoch));
            _providers.Remove(p);
            Monitor.PulseAll(_gate);
            ChangedLocked();
            return new LObject().Add("ok", true).Add("provider", pid).Add("retired", true);
        }
    }

    private LObject ApplyState(string pid, string instance, long? epoch, LJson bodyNode)
    {
        CheckInstanceValue(instance);
        if (_catalog is null)
            throw Err(503, "catalog_unavailable", "no valid catalog snapshot is loaded");
        if (bodyNode is not LObject body)
            throw Err(422, "invalid_state", "body must be an object");
        foreach (KeyValuePair<string, LJson> kv in body.Properties)
        {
            if (kv.Key is not ("layoutRev" or "stateRev" or "rows" or "tiles"))
                throw Err(422, "unknown_field", $"unknown state field: '{kv.Key}'");
        }
        foreach (string key in new[] { "layoutRev", "stateRev" })
        {
            if (!body.ContainsKey(key))
                throw Err(422, "missing_field", $"{key} is required");
        }
        long layoutRev = ParsePositiveRevision(body["layoutRev"]!, "invalid_layout_rev", "layoutRev must be a positive integer");
        long stateRev = ParsePositiveRevision(body["stateRev"]!, "invalid_state_rev", "stateRev must be a positive integer");

        LObject rowsPatch;
        if (body.TryGetValue("rows", out LJson? rowsNode))
        {
            if (rowsNode is not LObject ro)
                throw Err(422, "invalid_patch", "rows must be an object");
            rowsPatch = ro;
        }
        else
        {
            rowsPatch = new LObject();
        }
        LObject tilesPatch;
        if (body.TryGetValue("tiles", out LJson? tilesNode))
        {
            if (tilesNode is not LObject to)
                throw Err(422, "invalid_patch", "tiles must be an object");
            tilesPatch = to;
        }
        else
        {
            tilesPatch = new LObject();
        }
        if (rowsPatch.Count == 0 && tilesPatch.Count == 0)
            throw Err(422, "invalid_patch", "state needs at least one non-empty rows or tiles patch");
        string sig = StateSignature(rowsPatch, tilesPatch);

        lock (_gate)
        {
            double nowMono = _clock.MonotonicSeconds;
            LegacyProvider p = FindProviderLocked(pid) ?? throw Err(404, "provider_not_found", "unknown provider");
            Fence(p, instance, epoch);
            ConsumeRateLocked(p, nowMono);
            (string, object?)[] extras =
            [
                ("currentStateRev", p.StateRev),
                ("currentLayoutRevision", p.LayoutRevision),
            ];
            if (layoutRev != p.LayoutRevision)
                throw new LegacyApiException(409, "stale_layout", "layoutRev does not match", extras);
            if (stateRev < p.StateRev)
                throw new LegacyApiException(409, "stale_revision", "stateRev is older than current state", extras);
            if (stateRev == p.StateRev)
            {
                if (string.Equals(p.LastStateSig, sig, StringComparison.Ordinal) && p.LastStateResponse is not null)
                    return (LObject)p.LastStateResponse.DeepClone();
                throw new LegacyApiException(409, "revision_conflict", "stateRev already used with different content", extras);
            }

            List<PlannedPatch> planned = LegacyModel.ValidateStatePatches(p.Rows, p.Tiles, rowsPatch, tilesPatch);
            var changed = new LArray();
            foreach (PlannedPatch plan in planned)
            {
                if (string.Equals(plan.Domain, "rows", StringComparison.Ordinal))
                {
                    LegacyRow row = LegacyModel.FindRow(p.Rows, plan.TargetId)!;
                    LegacyItem item = LegacyModel.FindItem(row, plan.Slot!)!;
                    LJson? before = item.State![plan.Field];
                    if (before is null || !before.ValueEquals(plan.Value))
                    {
                        item.State[plan.Field] = plan.Value.DeepClone();
                        changed.Add($"rows.{plan.TargetId}.{plan.Slot}.{plan.Field}");
                    }
                }
                else
                {
                    LegacyTile tile = LegacyModel.FindTile(p.Tiles, plan.TargetId)!;
                    LJson? before = tile.State["active"];
                    if (before is null || !before.ValueEquals(plan.Value))
                    {
                        tile.State["active"] = plan.Value.DeepClone();
                        changed.Add($"tiles.{plan.TargetId}.active");
                    }
                }
            }
            p.StateRev = stateRev;
            p.LastStateSig = sig;
            long seq = ChangedLocked();
            var response = new LObject()
                .Add("ok", true)
                .Add("stateRev", stateRev)
                .Add("layoutRev", p.LayoutRevision)
                .Add("changed", changed)
                .Add("snapshotSeq", seq);
            p.LastStateResponse = (LObject)response.DeepClone();
            return response;
        }
    }

    private static long ParsePositiveRevision(LJson node, string code, string message)
    {
        if (node is not LNumber n || !n.IsInteger || n.IsNonFinite)
            throw Err(422, code, message);
        if (n.TryGetInt64(out long value))
            return value > 0 ? value : throw Err(422, code, message);
        if (n.TryGetBigInteger(out BigInteger big))
        {
            if (big <= 0)
                throw Err(422, code, message);
            return long.MaxValue;
        }
        throw Err(422, code, message);
    }

    // ---------------------------------------------------------------- events

    public bool OnHookEvent(LJson obj)
    {
        ParsedEvent? parsed = ParseEventFrame(obj);
        if (parsed is null)
        {
            string? hint = null;
            if (obj is LObject o && o.TryGetValue("provider", out LJson? pNode) && pNode is LString ps)
                hint = ps.Value;
            lock (_gate)
            {
                _totalRejectedEvents++;
                if (!string.IsNullOrEmpty(hint))
                {
                    LegacyProvider? p = FindProviderLocked(hint);
                    if (p is not null)
                        p.RejectedEvents++;
                }
            }
            return false;
        }

        double now = UnixSeconds(_clock.UtcNow);
        lock (_gate)
        {
            LegacyProvider? p = FindProviderLocked(parsed.Value.Provider);
            if (p is null || !p.Online || p.LayoutRevision != parsed.Value.LayoutRev || p.LeaseEpoch != parsed.Value.LeaseEpoch)
            {
                RejectParsedLocked(p);
                return false;
            }

            if (string.Equals(parsed.Value.Domain, "row", StringComparison.Ordinal))
            {
                LegacyRow? row = LegacyModel.FindRow(p.Rows, parsed.Value.Target);
                LegacyItem? item = LegacyModel.FindItem(row, parsed.Value.Slot);
                if (item is null)
                {
                    RejectParsedLocked(p);
                    return false;
                }
                string kernel = item.Kernel;
                if (string.Equals(kernel, "slider", StringComparison.Ordinal))
                {
                    if (parsed.Value.Type is not ("change" or "commit"))
                    {
                        RejectParsedLocked(p);
                        return false;
                    }
                    (long mn, long mx, long st) = LegacyModel.SliderBounds(item);
                    long q = LegacyModel.QuantizeValue(parsed.Value.ValueMilli!.Value, mn, mx, st);
                    _eventSeq++;
                    var ev = new LObject()
                        .Add("seq", _eventSeq)
                        .Add("provider", parsed.Value.Provider)
                        .Add("row", parsed.Value.Target)
                        .Add("slot", parsed.Value.Slot)
                        .Add("type", parsed.Value.Type)
                        .Add("value", LegacyModel.MilliOut(q))
                        .Add("ts", now);
                    p.SliderPending[(parsed.Value.Target, parsed.Value.Slot)] = ev;
                    Monitor.PulseAll(_gate);
                    return true;
                }
                if (string.Equals(kernel, "button.icon", StringComparison.Ordinal))
                {
                    if (!string.Equals(parsed.Value.Type, "click", StringComparison.Ordinal))
                    {
                        RejectParsedLocked(p);
                        return false;
                    }
                    var fields = new LObject()
                        .Add("provider", parsed.Value.Provider)
                        .Add("row", parsed.Value.Target)
                        .Add("slot", parsed.Value.Slot)
                        .Add("type", "click")
                        .Add("ts", now);
                    return EnqueueDiscreteLocked(p, ("row", parsed.Value.Target, parsed.Value.Slot), fields);
                }
                RejectParsedLocked(p);
                return false;
            }

            LegacyTile? tile = LegacyModel.FindTile(p.Tiles, parsed.Value.Target);
            if (tile is null)
            {
                RejectParsedLocked(p);
                return false;
            }
            bool ok;
            if (tile.Kind is "action" or "toggle")
                ok = parsed.Value.Type == "click" && parsed.Value.Slot == "click";
            else
                ok = parsed.Value.Type is "click" or "more" && parsed.Value.Slot == parsed.Value.Type;
            if (!ok)
            {
                RejectParsedLocked(p);
                return false;
            }
            var tileFields = new LObject()
                .Add("provider", parsed.Value.Provider)
                .Add("tile", parsed.Value.Target)
                .Add("slot", parsed.Value.Slot)
                .Add("type", parsed.Value.Type)
                .Add("ts", now);
            return EnqueueDiscreteLocked(p, ("tile", parsed.Value.Target, parsed.Value.Slot), tileFields);
        }
    }

    private ParsedEvent? ParseEventFrame(LJson obj)
    {
        if (obj is not LObject o)
            return null;
        foreach (KeyValuePair<string, LJson> kv in o.Properties)
        {
            if (kv.Key is not ("proto" or "op" or "hubInstanceId" or "provider" or "row" or "tile" or
                "slot" or "type" or "value" or "layoutRev" or "leaseEpoch"))
            {
                return null;
            }
        }
        if (o["proto"] is not LNumber proto || !proto.IsInteger || proto.IsNonFinite || !proto.IsIntValue(Constants.Proto))
            return null;
        if (o["op"] is not LString op || !string.Equals(op.Value, "event", StringComparison.Ordinal))
            return null;
        if (o["hubInstanceId"] is not LString hid || !string.Equals(hid.Value, _hubInstanceId, StringComparison.Ordinal))
            return null;
        if (o["provider"] is not LString pid || pid.Value.Length == 0)
            return null;
        bool hasRow = o.ContainsKey("row");
        bool hasTile = o.ContainsKey("tile");
        if (hasRow == hasTile)
            return null;
        LJson? targetNode = hasRow ? o["row"] : o["tile"];
        if (targetNode is not LString target || target.Value.Length == 0)
            return null;
        if (o["slot"] is not LString slot || o["type"] is not LString typ)
            return null;
        if (o["layoutRev"] is not LNumber lrNum || !lrNum.IsInteger || lrNum.IsNonFinite ||
            !lrNum.TryGetInt64(out long layoutRev))
        {
            return null;
        }
        if (o["leaseEpoch"] is not LNumber epNum || !epNum.IsInteger || epNum.IsNonFinite ||
            !epNum.TryGetInt64(out long leaseEpoch))
        {
            return null;
        }
        long? valueMilli = null;
        if (typ.Value is "change" or "commit")
        {
            if (!o.TryGetValue("value", out LJson? valNode) || valNode is not LNumber)
                return null;
            try
            {
                valueMilli = LegacyModel.ToMilli(valNode, "value");
            }
            catch (LegacyApiException)
            {
                return null;
            }
        }
        else if (typ.Value is "click" or "more")
        {
            if (o.ContainsKey("value"))
                return null;
        }
        else
        {
            return null;
        }
        return new ParsedEvent(pid.Value, hasRow ? "row" : "tile", target.Value, slot.Value, typ.Value, valueMilli, layoutRev, leaseEpoch);
    }

    private LObject PollEvents(string pid, string instance, long? epoch, double wait)
    {
        CheckInstanceValue(instance);
        if (double.IsNaN(wait) || double.IsInfinity(wait) || wait < 0 || wait > Constants.EventWaitMax)
            throw Err(422, "invalid_wait", "wait must be 0..25 seconds");
        double deadline = _clock.MonotonicSeconds + wait;
        string token = Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            LegacyProvider p = FindProviderLocked(pid) ?? throw Err(404, "provider_not_found", "unknown provider");
            Fence(p, instance, epoch);
            if (p.PollOwner.HasValue && p.PollOwner.Value.Epoch == p.LeaseEpoch)
            {
                throw new LegacyApiException(
                    409,
                    "poll_in_progress",
                    "another events poll is active for this provider",
                    ("retryAfterMs", 100));
            }
            int activePolls = 0;
            foreach (LegacyProvider q in _providers)
            {
                if (q.PollOwner.HasValue && q.PollOwner.Value.Epoch == q.LeaseEpoch)
                    activePolls++;
            }
            if (activePolls >= Constants.MaxActivePollsTotal)
            {
                throw new LegacyApiException(
                    429,
                    "too_many_polls",
                    "too many active event polls",
                    ("retryAfterMs", 250),
                    ("retry_after", 1));
            }
            p.PollOwner = (p.LeaseEpoch, token);
        }

        try
        {
            while (true)
            {
                lock (_gate)
                {
                    LegacyProvider? p = FindProviderLocked(pid);
                    if (p is null || !string.Equals(p.Instance, instance, StringComparison.Ordinal) ||
                        !epoch.HasValue || p.LeaseEpoch != epoch.Value)
                    {
                        throw new LegacyApiException(
                            409,
                            "superseded",
                            "provider lease changed while polling",
                            ("leaseEpoch", (object?)(p is null ? null : p.LeaseEpoch)));
                    }
                    List<LObject> events = TakePendingLocked(p);
                    if (events.Count > 0)
                        return PollResponse(events, events[^1]["seq"] is LNumber lastSeq && lastSeq.TryGetInt64(out long seqVal) ? seqVal : _eventSeq, p);
                    double now = _clock.MonotonicSeconds;
                    if (now >= deadline || _stopping)
                        return PollResponse(events, _eventSeq, p);
                    double remaining = Math.Min(deadline - now, 0.25);
                    int ms = Math.Max(1, (int)Math.Ceiling(remaining * 1000.0));
                    Monitor.Wait(_gate, ms);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                LegacyProvider? p = FindProviderLocked(pid);
                if (p is not null && p.PollOwner.HasValue && p.PollOwner.Value.Epoch == p.LeaseEpoch &&
                    string.Equals(p.PollOwner.Value.Token, token, StringComparison.Ordinal))
                {
                    p.PollOwner = null;
                }
            }
        }
    }

    private static LObject PollResponse(List<LObject> events, long cursor, LegacyProvider p)
    {
        var arr = new LArray();
        foreach (LObject ev in events)
            arr.Add(ev);
        return new LObject()
            .Add("events", arr)
            .Add("cursor", cursor)
            .Add("eventEpoch", p.EventEpoch)
            .Add("dropped", p.TotalDropped);
    }

    private List<LObject> TakePendingLocked(LegacyProvider p)
    {
        if (p.SliderPending.Count == 0 && p.Discrete.Count == 0)
            return new List<LObject>();
        var all = new List<LObject>();
        foreach (LObject ev in p.SliderPending.Values)
            all.Add((LObject)ev.DeepClone());
        foreach (Queue<LObject> q in p.Discrete.Values)
        {
            foreach (LObject ev in q)
                all.Add((LObject)ev.DeepClone());
        }
        p.SliderPending.Clear();
        p.Discrete.Clear();
        if (all.Count == 0)
            return all;
        all.Sort(static (a, b) =>
        {
            long sa = ((LNumber)a["seq"]!).TryGetInt64(out long x) ? x : 0;
            long sb = ((LNumber)b["seq"]!).TryGetInt64(out long y) ? y : 0;
            return sa.CompareTo(sb);
        });
        return all;
    }

    private bool EnqueueDiscreteLocked(LegacyProvider p, (string Domain, string Target, string Slot) key, LObject fields)
    {
        if (!p.Discrete.TryGetValue(key, out Queue<LObject>? q))
        {
            q = new Queue<LObject>();
            p.Discrete[key] = q;
        }
        int total = DiscreteTotalLocked();
        if (q.Count >= Constants.MaxDiscreteSlotFifo)
        {
            q.Dequeue();
            p.TotalDropped++;
        }
        else if (total >= Constants.MaxDiscretePending)
        {
            if (q.Count > 0)
            {
                q.Dequeue();
                p.TotalDropped++;
            }
            else
            {
                p.Discrete.Remove(key);
                p.TotalDropped++;
                return false;
            }
        }
        _eventSeq++;
        var ev = new LObject().Add("seq", _eventSeq);
        foreach (KeyValuePair<string, LJson> kv in fields.Properties)
            ev.Add(kv.Key, kv.Value.DeepClone());
        q.Enqueue(ev);
        Monitor.PulseAll(_gate);
        return true;
    }

    private int DiscreteTotalLocked()
    {
        int total = 0;
        foreach (LegacyProvider p in _providers)
            total += PendingDiscreteCount(p);
        return total;
    }

    private static int PendingDiscreteCount(LegacyProvider p)
    {
        int n = 0;
        foreach (Queue<LObject> q in p.Discrete.Values)
            n += q.Count;
        return n;
    }

    private void RejectParsedLocked(LegacyProvider? p)
    {
        _totalRejectedEvents++;
        if (p is not null)
            p.RejectedEvents++;
    }

    // ---------------------------------------------------------------- expiry

    public void Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            bool changed = false;
            foreach (LegacyProvider p in _providers)
            {
                if (p.Online && (now - p.LastHeartbeat).TotalSeconds > _ttl)
                {
                    p.Online = false;
                    p.EventEpoch += 1;
                    ClearPendingLocked(p);
                    changed = true;
                }
            }
            if (changed)
                ChangedLocked();
        }
    }

    // ---------------------------------------------------------------- snapshot helpers

    private LObject SnapshotLocked()
    {
        var rows = new LArray();
        var tiles = new LArray();
        var ordered = new List<LegacyProvider>(_providers);
        ordered.Sort(static (a, b) =>
        {
            int c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
        });
        foreach (LegacyProvider p in ordered)
        {
            foreach (LegacyRow row in p.Rows)
                rows.Add(row.ToSnapshotObject(p.Id, p.Title, p.Order, p.Online, p.LayoutRevision, p.LeaseEpoch));
            var sortedTiles = new List<LegacyTile>(p.Tiles);
            sortedTiles.Sort(static (a, b) => string.CompareOrdinal(a.Id, b.Id));
            foreach (LegacyTile tile in sortedTiles)
                tiles.Add(tile.ToPublicObject(p.Id, p.Title, p.Order, p.Online, p.LayoutRevision, p.LeaseEpoch));
        }
        return new LObject()
            .Add("proto", Constants.Proto)
            .Add("schemaVersion", Constants.SchemaVersion)
            .Add("catalogVersion", _catalog?.CatalogVersion)
            .Add("catalogHash", _catalog?.CatalogHash)
            .Add("hubInstanceId", _hubInstanceId)
            .Add("seq", _snapshotSeq)
            .Add("connected", true)
            .Add("rows", rows)
            .Add("tiles", tiles);
    }

    private long ChangedLocked()
    {
        _snapshotSeq++;
        Action<byte[], long>? sink = _snapshotSink;
        if (sink is not null)
        {
            try
            {
                LObject snapshot = SnapshotLocked();
                byte[] bytes = LegacyJson.SerializeUtf8(snapshot);
                if (bytes.Length <= Constants.MaxFrameBytes)
                    sink(bytes, _snapshotSeq);
            }
            catch (Exception ex)
            {
                Log("legacy_snapshot_sink_error " + ex.GetType().Name);
            }
        }
        return _snapshotSeq;
    }

    private LObject PublishResponse(LegacyProvider p, bool noop)
    {
        var rows = new LArray();
        foreach (LegacyRow row in p.Rows)
            rows.Add(row.Id);
        var tiles = new LArray();
        foreach (LegacyTile tile in p.Tiles)
            tiles.Add(tile.Id);
        var response = new LObject()
            .Add("ok", true)
            .Add("provider", p.Id)
            .Add("revision", p.LayoutRevision)
            .Add("layoutRevision", p.LayoutRevision)
            .Add("leaseEpoch", p.LeaseEpoch)
            .Add("leaseTtlSec", _ttl)
            .Add("stateRev", p.StateRev)
            .Add("acceptedRows", rows)
            .Add("acceptedTiles", tiles);
        if (noop)
            response.Add("noop", true);
        return response;
    }

    private (int SliderSlots, int DiscreteSlots) ProviderRowCounts(LegacyProvider p)
    {
        int slider = LegacyModel.CountSliderSlots(p.Rows);
        int discrete = LegacyModel.CountRowDiscreteSlots(p.Rows) + LegacyModel.CountTileDiscreteSlots(p.Tiles);
        return (slider, discrete);
    }

    private void CheckQuotasExcludingLocked(LegacyProvider? old, List<LegacyRow> rows, List<LegacyTile> tiles)
    {
        int otherRows = 0;
        int otherItems = 0;
        int otherTiles = 0;
        int otherSlider = 0;
        int otherDiscrete = 0;
        foreach (LegacyProvider p in _providers)
        {
            if (ReferenceEquals(p, old))
                continue;
            otherRows += p.Rows.Count;
            otherTiles += p.Tiles.Count;
            foreach (LegacyRow row in p.Rows)
                otherItems += row.Items.Count;
            (int slider, int discrete) = ProviderRowCounts(p);
            otherSlider += slider;
            otherDiscrete += discrete;
        }
        int newRows = rows.Count;
        int newItems = 0;
        foreach (LegacyRow row in rows)
            newItems += row.Items.Count;
        int newTiles = tiles.Count;
        int newSlider = LegacyModel.CountSliderSlots(rows);
        int newDiscrete = LegacyModel.CountRowDiscreteSlots(rows) + LegacyModel.CountTileDiscreteSlots(tiles);
        if (otherRows + newRows > Constants.MaxRowsTotal)
            throw Err(422, "row_limit", $"at most {Constants.MaxRowsTotal} rows in total");
        if (otherTiles + newTiles > Constants.MaxTilesTotal)
            throw Err(422, "tile_limit", $"at most {Constants.MaxTilesTotal} tiles in total");
        if (otherSlider + newSlider > Constants.MaxSliderSlotsTotal)
            throw Err(422, "slider_slot_limit", $"at most {Constants.MaxSliderSlotsTotal} slider slots in total");
        if (otherDiscrete + newDiscrete > Constants.MaxDiscreteSlotsTotal)
            throw Err(422, "discrete_slot_limit", $"at most {Constants.MaxDiscreteSlotsTotal} discrete slots in total");
        if (otherItems + newItems > Constants.MaxPrimitivesTotal)
            throw Err(422, "primitive_limit", $"at most {Constants.MaxPrimitivesTotal} primitives in total");
    }

    private void ConsumeRateLocked(LegacyProvider p, double nowMono)
    {
        double elapsed = Math.Max(0.0, nowMono - p.RateTime);
        p.RateTokens = Math.Min(Constants.RateCap, p.RateTokens + elapsed * Constants.RateRefill);
        p.RateTime = nowMono;
        if (p.RateTokens < 1.0)
        {
            int waitMs = Math.Max(1, (int)Math.Ceiling((1.0 - p.RateTokens) / Constants.RateRefill * 1000.0));
            throw new LegacyApiException(
                429,
                "rate_limited",
                "provider write rate exceeded",
                ("retryAfterMs", waitMs),
                ("retry_after", 1));
        }
        p.RateTokens -= 1.0;
    }

    private static void ClearPendingLocked(LegacyProvider p)
    {
        p.SliderPending.Clear();
        p.Discrete.Clear();
    }

    private static bool RowsEqual(List<LegacyRow> a, List<LegacyRow> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal))
                return false;
            if (!RowContentEquals(a[i], b[i]))
                return false;
        }
        return true;
    }

    private static bool RowContentEquals(LegacyRow a, LegacyRow b)
    {
        if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
            !string.Equals(a.Template, b.Template, StringComparison.Ordinal) ||
            a.Items.Count != b.Items.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Items.Count; i++)
        {
            byte[] left = LegacyJson.SerializeUtf8(a.Items[i].ToSnapshotObject());
            byte[] right = LegacyJson.SerializeUtf8(b.Items[i].ToSnapshotObject());
            if (!left.AsSpan().SequenceEqual(right))
                return false;
        }
        return true;
    }

    private static bool TilesEqual(List<LegacyTile> a, List<LegacyTile> b)
    {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal) ||
                !string.Equals(a[i].Kind, b[i].Kind, StringComparison.Ordinal) ||
                !string.Equals(a[i].Glyph, b[i].Glyph, StringComparison.Ordinal) ||
                !string.Equals(a[i].Title, b[i].Title, StringComparison.Ordinal) ||
                !a[i].State.ValueEquals(b[i].State))
            {
                return false;
            }
        }
        return true;
    }

    private static string StateSignature(LObject rowsPatch, LObject tilesPatch)
    {
        var sb = new StringBuilder();
        AppendSignature(sb, new LObject().Add("rows", rowsPatch).Add("tiles", tilesPatch));
        return sb.ToString();
    }

    private static void AppendSignature(StringBuilder sb, LJson value)
    {
        switch (value)
        {
            case LBool b:
                sb.Append(b.Value ? "b1" : "b0");
                break;
            case LNumber n:
                sb.Append("n:");
                if (n.IsNonFinite)
                {
                    sb.Append("nonfinite");
                }
                else if (n.TryGetDecimal(out decimal d))
                {
                    string text = d.ToString(CultureInfo.InvariantCulture);
                    if (text.Contains('.', StringComparison.Ordinal))
                        text = text.TrimEnd('0').TrimEnd('.');
                    if (text is "-0" or "")
                        text = "0";
                    sb.Append(text);
                }
                else
                {
                    sb.Append(n.Raw);
                }
                break;
            case LNull:
                sb.Append("null");
                break;
            case LString s:
                sb.Append("s:").Append(s.Value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(s.Value);
                break;
            case LArray arr:
                sb.Append("l[");
                foreach (LJson item in arr.Items)
                {
                    AppendSignature(sb, item);
                    sb.Append(',');
                }
                sb.Append(']');
                break;
            case LObject obj:
                sb.Append("o{");
                var sorted = new List<KeyValuePair<string, LJson>>(obj.Properties);
                sorted.Sort(static (a, b) => string.CompareOrdinal(a.Key, b.Key));
                foreach (KeyValuePair<string, LJson> kv in sorted)
                {
                    sb.Append("k").Append(kv.Key.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(kv.Key).Append('=');
                    AppendSignature(sb, kv.Value);
                    sb.Append(';');
                }
                sb.Append('}');
                break;
        }
    }

    private static bool IsUnsetEpoch(long? epoch) => !epoch.HasValue || epoch.Value == 0;

    private static void CheckInstanceValue(string instance)
    {
        if (!InstanceRegex.IsMatch(instance))
            throw Err(422, "invalid_instance", "X-WCB-Instance must be 1..64 [A-Za-z0-9._-]");
    }

    private static void Fence(LegacyProvider p, string instance, long? epoch)
    {
        if (!string.Equals(instance, p.Instance, StringComparison.Ordinal))
            throw Err(409, "superseded", "provider instance is not current", ("leaseEpoch", p.LeaseEpoch));
        if (!epoch.HasValue || epoch.Value != p.LeaseEpoch)
            throw Err(409, "superseded", "lease epoch is not current", ("leaseEpoch", p.LeaseEpoch));
    }

    private LegacyProvider? FindProviderLocked(string pid)
    {
        foreach (LegacyProvider p in _providers)
        {
            if (string.Equals(p.Id, pid, StringComparison.Ordinal))
                return p;
        }
        return null;
    }

    private int FindRetiredIndexLocked(string pid)
    {
        for (int i = 0; i < _retired.Count; i++)
        {
            if (string.Equals(_retired[i].Key, pid, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    private void SetRetiredLocked(string pid, RetiredTombstone tombstone)
    {
        int index = FindRetiredIndexLocked(pid);
        if (index >= 0)
            _retired[index] = new KeyValuePair<string, RetiredTombstone>(pid, tombstone);
        else
            _retired.Add(new KeyValuePair<string, RetiredTombstone>(pid, tombstone));
        while (_retired.Count > Constants.MaxRetiredTombstones)
            _retired.RemoveAt(0);
    }

    private void RemoveRetiredLocked(string pid)
    {
        int index = FindRetiredIndexLocked(pid);
        if (index >= 0)
            _retired.RemoveAt(index);
    }

    private static string FormatCapturedAt(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static double UnixSeconds(DateTimeOffset value) =>
        value.ToUnixTimeMilliseconds() / 1000.0;

    private void Log(string message)
    {
        Action<string>? log = _log;
        if (log is null)
            return;
        try
        {
            log(message);
        }
        catch
        {
            // logging must never affect the runtime
        }
    }

    private static LegacyApiException Err(int status, string code, string message, params (string Key, object? Value)[] extra) =>
        new(status, code, message, extra);

    private readonly record struct RetiredTombstone(string Instance, long Epoch);

    private readonly record struct ParsedEvent(
        string Provider,
        string Domain,
        string Target,
        string Slot,
        string Type,
        long? ValueMilli,
        long LayoutRev,
        long LeaseEpoch);

    private sealed class LegacyProvider
    {
        public string Id = "";
        public string Title = "";
        public string Instance = "";
        public int Order;
        public long LeaseEpoch = 1;
        public long LayoutRevision = 1;
        public long StateRev;
        public long EventEpoch = 1;
        public bool Online = true;
        public DateTimeOffset LastHeartbeat;
        public List<LegacyRow> Rows = new();
        public List<LegacyTile> Tiles = new();
        public Dictionary<(string Row, string Slot), LObject> SliderPending = new();
        public Dictionary<(string Domain, string Target, string Slot), Queue<LObject>> Discrete = new();
        public (long Epoch, string Token)? PollOwner;
        public string? LastStateSig;
        public LObject? LastStateResponse;
        public double RateTokens = Constants.RateCap;
        public double RateTime;
        public long TotalDropped;
        public long RejectedEvents;
    }
}

internal static class LegacyQuery
{
    public static List<KeyValuePair<string, string>> Parse(string? query)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (string.IsNullOrEmpty(query))
            return result;
        string text = query[0] == '?' ? query[1..] : query;
        if (text.Length == 0)
            return result;
        string[] parts = text.Split('&');
        foreach (string part in parts)
        {
            if (part.Length == 0)
                continue;
            int eq = part.IndexOf('=', StringComparison.Ordinal);
            string rawKey = eq >= 0 ? part[..eq] : part;
            string rawValue = eq >= 0 ? part[(eq + 1)..] : "";
            result.Add(new KeyValuePair<string, string>(Decode(rawKey), Decode(rawValue)));
        }
        return result;
    }

    private static string Decode(string value)
    {
        var bytes = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '+')
            {
                bytes.Add((byte)' ');
            }
            else if (c == '%' && i + 2 < value.Length &&
                     Hex(value[i + 1]) is int hi && hi >= 0 &&
                     Hex(value[i + 2]) is int lo && lo >= 0)
            {
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else
            {
                byte[] encoded = Encoding.UTF8.GetBytes(c.ToString());
                bytes.AddRange(encoded);
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static int Hex(char c)
    {
        if (c >= '0' && c <= '9')
            return c - '0';
        if (c >= 'a' && c <= 'f')
            return c - 'a' + 10;
        if (c >= 'A' && c <= 'F')
            return c - 'A' + 10;
        return -1;
    }
}
