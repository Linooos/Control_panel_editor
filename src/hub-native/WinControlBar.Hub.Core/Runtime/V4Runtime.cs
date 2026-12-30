using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

public sealed record ExpiredPending(string Provider, string GroupId, string ItemId);

public sealed record V4ProviderStatus(
    string Id,
    bool Online,
    bool Registered,
    long? LeaseEpoch,
    double? LeaseExpiresAt,
    long RegistrationSeq = 0);

/// <summary>
/// Native v4 runtime: provider registry/leases, active-deployment-sourced
/// groups and authoritative trackers, provider event queues, Hook ingress and
/// the read-only catalog/snapshot projections. Active blueprints come only
/// from <see cref="IDeploymentManager.ListActive"/>; Provider register/patch
/// can never add, remove or restyle groups/items.
///
/// All <see cref="IV4Runtime"/> methods return a complete <see cref="HubHttpResponse"/>.
/// Client-visible failures are serialized as the spec error envelope (or the
/// normal stale-patch body) instead of escaping as exceptions.
/// </summary>
public sealed class V4Runtime : IV4Runtime, IProviderRuntimeBoundary, IDisposable
{
    public const int MaxProviders = 32;
    public const int MaxQueuedEvents = 1024;
    public const int MaxSeenOpIds = 4096;
    public const double PendingTimeoutSec = 10.0;
    public const int MaxSnapshotBytes = ControlV4Validator.MaxFrameBytes;
    private const int MaxRetiredEpochs = 256;

    private static readonly Regex ProviderIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);

    private readonly object _gate = new();
    private readonly IDeploymentManager _deployments;
    private readonly V4Catalog _catalog;
    private readonly double _leaseTtl;
    private readonly Func<double> _clock;
    private readonly int _maxSnapshotBytes;
    private readonly Action<string, Exception>? _onInternalError;
    private DeploymentManager? _manager;

    private Dictionary<string, ProviderRuntime> _providers = new(StringComparer.Ordinal);
    private Dictionary<string, int> _retiredEpochs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenProviders = new(StringComparer.Ordinal);
    private Dictionary<string, DeploymentRuntime> _deploymentRuntimes = new(StringComparer.Ordinal);
    private Dictionary<string, DeploymentRuntime> _deploymentByProvider = new(StringComparer.Ordinal);
    private string _activeSignature = "";
    private bool _initialized;
    private long _snapshotSeq;
    private long _eventSeq;

    public V4Runtime(
        IDeploymentManager deployments,
        V4Catalog? catalog = null,
        double leaseTtlSec = 6.0,
        Func<double>? clock = null,
        int maxSnapshotBytes = MaxSnapshotBytes,
        Action<string, Exception>? onInternalError = null)
    {
        ArgumentNullException.ThrowIfNull(deployments);
        if (!double.IsFinite(leaseTtlSec) || leaseTtlSec <= 0)
            throw new ArgumentOutOfRangeException(nameof(leaseTtlSec), "leaseTtlSec must be a positive finite number");
        if (maxSnapshotBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSnapshotBytes), "maxSnapshotBytes must be positive");

        _deployments = deployments;
        _catalog = catalog ?? V4Catalog.Default;
        _leaseTtl = leaseTtlSec;
        _clock = clock ?? DefaultClockSeconds;
        _maxSnapshotBytes = maxSnapshotBytes;
        _onInternalError = onInternalError;

        if (deployments is DeploymentManager manager)
        {
            _manager = manager;
            manager.Changed += OnDeploymentChanged;
        }
        lock (_gate)
        {
            SyncDeploymentsLocked(bumpSeq: false);
        }
    }

    public string CatalogVersion => _catalog.Version;

    public string CatalogHash => _catalog.Hash;

    public double LeaseTtlSec => _leaseTtl;

    public long SnapshotSeq
    {
        get
        {
            lock (_gate)
                return _snapshotSeq;
        }
    }

    public void Dispose()
    {
        if (_manager is not null)
        {
            _manager.Changed -= OnDeploymentChanged;
            _manager = null;
        }
    }

    // ------------------------------------------------------------------ catalog/snapshot

    public HubHttpResponse GetCatalog() =>
        Execute(nameof(GetCatalog), () => new HubHttpResponse(200, _catalog.DocumentBytes.ToArray()));

    public HubHttpResponse GetSnapshot(string? providerId) =>
        Execute(nameof(GetSnapshot), () =>
        {
            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                IReadOnlyList<DeploymentRuntime> selected;
                if (providerId is not null)
                {
                    if (!_deploymentByProvider.TryGetValue(providerId, out DeploymentRuntime? dep))
                        throw new HubApiException(404, "unknown_provider", "unknown provider");
                    selected = new[] { dep };
                }
                else
                {
                    selected = _deploymentRuntimes.Values
                        .OrderBy(dep => dep.ProviderOrder)
                        .ThenBy(dep => dep.ProviderId, StringComparer.Ordinal)
                        .ThenBy(dep => dep.DeploymentId, StringComparer.Ordinal)
                        .ToList();
                }

                var providersList = new List<object?>(selected.Count);
                var providerGroupLists = new List<List<object?>>(selected.Count);
                foreach (DeploymentRuntime dep in selected)
                {
                    bool hidden = _hiddenProviders.Contains(dep.ProviderId);
                    bool online = !hidden &&
                                  _providers.TryGetValue(dep.ProviderId, out ProviderRuntime? registered) &&
                                  registered.Online;
                    var groupsList = new List<object?>(hidden ? 0 : dep.Groups.Count);
                    if (!hidden)
                    {
                        foreach (GroupRuntime group in dep.Groups)
                        {
                            var itemsList = new List<object?>(group.ItemIds.Count);
                            foreach (string itemId in group.ItemIds)
                            {
                                V4Display display = group.Tracker.GetDisplay(itemId);
                                itemsList.Add(ModelJson.ItemMap(display.Authoritative, display.Pending));
                            }
                            groupsList.Add(new OrderedMap(
                                ("id", group.Id),
                                ("title", group.Title),
                                ("template", group.Template),
                                ("items", itemsList)));
                        }
                    }
                    providersList.Add(new OrderedMap(
                        ("id", dep.ProviderId),
                        ("title", dep.ProviderTitle),
                        ("order", dep.ProviderOrder),
                        ("online", online),
                        ("groups", groupsList)));
                    providerGroupLists.Add(groupsList);
                }

                var root = new OrderedMap(
                    ("schemaVersion", ControlV4Validator.SchemaVersion),
                    ("seq", _snapshotSeq),
                    ("providers", providersList),
                    ("truncated", false));
                byte[] bytes = ModelJson.Serialize(root);
                if (bytes.Length > _maxSnapshotBytes)
                {
                    root.Set("truncated", true);
                    bytes = ModelJson.Serialize(root);
                    while (bytes.Length > _maxSnapshotBytes)
                    {
                        bool removed = false;
                        for (int i = providerGroupLists.Count - 1; i >= 0; i--)
                        {
                            List<object?> groups = providerGroupLists[i];
                            if (groups.Count > 0)
                            {
                                groups.RemoveAt(groups.Count - 1);
                                removed = true;
                                break;
                            }
                        }
                        if (!removed)
                        {
                            if (providerGroupLists.Count > 0)
                            {
                                int last = providerGroupLists.Count - 1;
                                providerGroupLists.RemoveAt(last);
                                providersList.RemoveAt(providersList.Count - 1);
                            }
                            else
                            {
                                break;
                            }
                        }
                        bytes = ModelJson.Serialize(root);
                    }
                }
                return new HubHttpResponse(200, bytes);
            }
        });

    /// <summary>
    /// Status projection for <c>/control/v1/status</c>: registered providers
    /// union active deployed providers, sorted by id.
    /// </summary>
    public IReadOnlyList<V4ProviderStatus> GetProviderStatuses()
    {
        lock (_gate)
        {
            SyncDeploymentsLocked(bumpSeq: true);
            double ts = Now();
            bool changed = false;
            foreach (ProviderRuntime provider in _providers.Values)
            {
                if (ExpireIfNeededLocked(provider, ts))
                    changed = true;
            }
            if (changed)
                _snapshotSeq++;

            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string id in _providers.Keys)
                ids.Add(id);
            foreach (DeploymentRuntime dep in _deploymentRuntimes.Values)
                ids.Add(dep.ProviderId);

            var result = new List<V4ProviderStatus>(ids.Count);
            foreach (string id in ids)
            {
                if (_providers.TryGetValue(id, out ProviderRuntime? provider))
                {
                    result.Add(new V4ProviderStatus(
                        id,
                        provider.Online,
                        Registered: true,
                        provider.LeaseEpoch,
                        provider.Online ? provider.LastSeen + _leaseTtl : null,
                        provider.RegistrationSeq));
                }
                else
                {
                    result.Add(new V4ProviderStatus(id, Online: false, Registered: false, null, null, 0));
                }
            }
            return result.AsReadOnly();
        }
    }

    /// <summary>
    /// Hides or restores a provider's groups in snapshots (managed runtime
    /// failure/needs-approval projection). Provider presence, title and order
    /// stay intact; provider online/lease bookkeeping is unaffected.
    /// </summary>
    public void SetProviderHidden(string providerId, bool hidden)
    {
        if (string.IsNullOrEmpty(providerId)) return;
        lock (_gate)
        {
            bool changed = hidden ? _hiddenProviders.Add(providerId) : _hiddenProviders.Remove(providerId);
            if (changed)
                _snapshotSeq++;
        }
    }

    public bool IsProviderHidden(string providerId)
    {
        if (string.IsNullOrEmpty(providerId)) return false;
        lock (_gate)
            return _hiddenProviders.Contains(providerId);
    }

    /// <summary>
    /// Revokes a provider lease when the supervisor has stopped or observed
    /// exit of the Hub-owned process that registered it. External manually
    /// started providers are never revoked by the supervisor.
    /// </summary>
    public void RevokeProviderLease(string providerId)
    {
        if (string.IsNullOrEmpty(providerId)) return;
        lock (_gate)
        {
            if (_providers.TryGetValue(providerId, out ProviderRuntime? provider) && provider.Online)
            {
                DropOnlineLocked(provider);
                _snapshotSeq++;
            }
        }
    }

    // ------------------------------------------------------------------ provider lifecycle

    public HubHttpResponse RegisterProvider(string providerId, byte[]? rawBody, long? expectedEpoch) =>
        Execute(nameof(RegisterProvider), () =>
        {
            ValidateProviderId(providerId);
            ValidateEpochArg(expectedEpoch);
            if (rawBody is not null && rawBody.Length > 0)
            {
                using JsonDocument document = ParseJson(rawBody);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new HubApiException(422, "invalid_type", "register body must be a JSON object", "$");
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    throw new HubApiException(
                        422,
                        "provider_metadata_forbidden",
                        "Provider register accepts no fields; title and order are owned by the App deployment",
                        "$." + property.Name);
                }
            }

            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                double ts = Now();
                bool created;
                _providers.TryGetValue(providerId, out ProviderRuntime? provider);
                if (provider is null)
                {
                    if (expectedEpoch.HasValue && expectedEpoch.Value != 0)
                    {
                        int tombstone = _retiredEpochs.TryGetValue(providerId, out int retired) ? retired : 0;
                        throw new HubApiException(
                            409, "superseded", "no provider exists for this lease epoch",
                            extra: new Dictionary<string, object?> { ["leaseEpoch"] = tombstone });
                    }
                    if (_providers.Count >= MaxProviders)
                    {
                        throw new HubApiException(
                            422, "provider_limit", "at most 32 registered providers",
                            extra: new Dictionary<string, object?> { ["limit"] = MaxProviders });
                    }
                    int prior = _retiredEpochs.TryGetValue(providerId, out int retiredEpoch) ? retiredEpoch : 0;
                    _retiredEpochs.Remove(providerId);
                    provider = new ProviderRuntime
                    {
                        Id = providerId,
                        Online = true,
                        LastSeen = ts,
                        LeaseEpoch = (long)prior + 1,
                        RegistrationSeq = 1,
                    };
                    _providers[providerId] = provider;
                    _snapshotSeq++;
                    created = true;
                }
                else
                {
                    created = false;
                    bool changed = false;
                    if (ExpireIfNeededLocked(provider, ts))
                        changed = true;
                    if (expectedEpoch.HasValue && expectedEpoch.Value != provider.LeaseEpoch)
                    {
                        if (changed)
                            _snapshotSeq++;
                        throw new HubApiException(
                            409, "superseded", "lease epoch is not current",
                            extra: new Dictionary<string, object?> { ["leaseEpoch"] = provider.LeaseEpoch });
                    }
                    if (!provider.Online)
                    {
                        GrantLeaseLocked(provider, ts, bumpEpoch: true);
                        changed = true;
                    }
                    else
                    {
                        provider.LastSeen = ts;
                    }
                    provider.RegistrationSeq++;
                    if (changed)
                        _snapshotSeq++;
                }

                var tree = new OrderedMap(
                    ("ok", true),
                    ("provider", providerId),
                    ("online", true),
                    ("created", created),
                    ("snapshotSeq", _snapshotSeq));
                AddLeaseFields(tree, provider);
                return new HubHttpResponse(created ? 201 : 200, ModelJson.Serialize(tree));
            }
        });

    public HubHttpResponse SetProviderOnline(string providerId, byte[] rawBody, long? expectedEpoch) =>
        Execute(nameof(SetProviderOnline), () =>
        {
            ValidateProviderId(providerId);
            ValidateEpochArg(expectedEpoch);
            bool online;
            using (JsonDocument document = ParseJson(rawBody ?? Array.Empty<byte>()))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new HubApiException(422, "invalid_type", "body must be a JSON object", "$");
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    if (!string.Equals(property.Name, "online", StringComparison.Ordinal))
                        throw new HubApiException(422, "unknown_field", "unknown field", "$." + property.Name);
                }
                if (!root.TryGetProperty("online", out JsonElement onlineElement))
                    throw new HubApiException(422, "missing_field", "online is required", "$.online");
                if (onlineElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new HubApiException(422, "invalid_type", "online must be a boolean", "$.online");
                online = onlineElement.GetBoolean();
            }

            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                double ts = Now();
                ProviderRuntime provider = RequireProviderLocked(providerId);
                bool expiredNow = ExpireIfNeededLocked(provider, ts);
                if (expectedEpoch.HasValue && expectedEpoch.Value != provider.LeaseEpoch)
                {
                    if (expiredNow)
                        _snapshotSeq++;
                    throw new HubApiException(
                        409, "superseded", "lease epoch is not current",
                        extra: new Dictionary<string, object?> { ["leaseEpoch"] = provider.LeaseEpoch });
                }
                bool changed = expiredNow;
                if (online)
                {
                    if (provider.Online)
                    {
                        provider.LastSeen = ts;
                    }
                    else
                    {
                        GrantLeaseLocked(provider, ts, bumpEpoch: true);
                        changed = true;
                    }
                    provider.RegistrationSeq++;
                }
                else if (provider.Online)
                {
                    DropOnlineLocked(provider);
                    changed = true;
                }
                if (changed)
                    _snapshotSeq++;

                var tree = new OrderedMap(
                    ("ok", true),
                    ("provider", provider.Id),
                    ("online", provider.Online),
                    ("changed", changed),
                    ("snapshotSeq", _snapshotSeq));
                AddLeaseFields(tree, provider);
                return new HubHttpResponse(200, ModelJson.Serialize(tree));
            }
        });

    public HubHttpResponse PollProviderEvents(string providerId, string? afterRaw, long? expectedEpoch) =>
        Execute(nameof(PollProviderEvents), () =>
        {
            ValidateProviderId(providerId);
            ValidateEpochArg(expectedEpoch);
            long? after = ParseAfter(afterRaw);
            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                (ProviderRuntime provider, double _) = AuthorizeLocked(providerId, expectedEpoch, refresh: true);

                var pending = new List<V4EventEnvelope>(provider.Events);
                if (_deploymentByProvider.TryGetValue(providerId, out DeploymentRuntime? dep))
                {
                    foreach (GroupRuntime group in dep.Groups)
                    {
                        foreach (V4LaneOutbox lane in group.Lanes.Values)
                            pending.AddRange(lane.Snapshot());
                    }
                }
                pending.Sort((left, right) => left.Seq.CompareTo(right.Seq));
                List<V4EventEnvelope> filtered = after.HasValue
                    ? pending.Where(envelope => envelope.Seq > after.Value).ToList()
                    : pending;

                provider.Events.Clear();
                if (dep is not null)
                {
                    foreach (GroupRuntime group in dep.Groups)
                    {
                        foreach (V4LaneOutbox lane in group.Lanes.Values)
                            lane.Clear();
                    }
                }

                long? cursor = filtered.Count > 0 ? filtered[^1].Seq : after;
                var events = new List<object?>(filtered.Count);
                foreach (V4EventEnvelope envelope in filtered)
                    events.Add(EnvelopeMap(envelope));
                var tree = new OrderedMap(
                    ("events", events),
                    ("cursor", cursor));
                AddLeaseFields(tree, provider);
                return new HubHttpResponse(200, ModelJson.Serialize(tree));
            }
        });

    public HubHttpResponse PatchItem(string providerId, string groupId, byte[] rawBody, long? expectedEpoch) =>
        Execute(nameof(PatchItem), () =>
        {
            ValidateProviderId(providerId);
            ValidateEpochArg(expectedEpoch);
            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                (ProviderRuntime provider, double _) = AuthorizeLocked(providerId, expectedEpoch, refresh: true);
                if (groupId is null ||
                    !_deploymentByProvider.TryGetValue(providerId, out DeploymentRuntime? dep) ||
                    !dep.GroupsById.TryGetValue(groupId, out GroupRuntime? group))
                {
                    throw new HubApiException(
                        404, "group_not_deployed", "group is not in the provider's active deployment");
                }

                ControlItemV4 item;
                using (JsonDocument document = ParseJson(rawBody ?? Array.Empty<byte>()))
                {
                    item = ControlV4Validator.ValidateItem(document.RootElement, group.Template, "$");
                }

                if (!group.BlueprintItems.TryGetValue(item.Id, out ControlItemV4? deployed))
                    throw new HubApiException(404, "unknown_item", "item is not part of the deployed group");

                V4Display currentDisplay = group.Tracker.GetDisplay(item.Id);
                ControlItemV4 current = currentDisplay.Authoritative;
                if (!string.Equals(item.Slot, current.Slot, StringComparison.Ordinal))
                    throw new HubApiException(409, "slot_changed", "patch cannot change an item's slot");
                if (!string.Equals(item.Kind, current.Kind, StringComparison.Ordinal))
                    throw new HubApiException(409, "kind_changed", "patch cannot change an item's kind");

                ProviderPatchPolicy.EnsureStaticFieldsUnchanged(deployed, item);

                string outcome = group.Tracker.ApplyAuthoritative(item, 0.0);
                V4Display display = group.Tracker.GetDisplay(item.Id);
                bool applied = outcome is "accepted" or "acked" or "updated_pending" or "invalidated";
                if (outcome == "invalidated" ||
                    (outcome == "accepted" && !V4AuthorityTracker.IsModelInteractive(item)))
                {
                    if (group.Lanes.Remove(item.Id, out V4LaneOutbox? lane))
                        lane.Clear();
                }
                if (applied)
                    _snapshotSeq++;

                bool ok = outcome != "stale";
                object? pendingTree = display.Pending is null ? null : ModelJson.PendingMap(display.Pending);
                var tree = new OrderedMap(
                    ("ok", ok),
                    ("applied", applied),
                    ("result", outcome),
                    ("provider", provider.Id),
                    ("groupId", group.Id),
                    ("itemId", item.Id),
                    ("stateRev", display.Authoritative.StateRev),
                    ("acked", outcome == "acked"),
                    ("item", ModelJson.ItemMap(display.Authoritative)),
                    ("pending", pendingTree),
                    ("snapshotSeq", _snapshotSeq));
                AddLeaseFields(tree, provider);
                return new HubHttpResponse(ok ? 200 : 409, ModelJson.Serialize(tree));
            }
        });

    // ------------------------------------------------------------------ Hook bridge ingress

    public HubHttpResponse IngressBridgeEvent(string providerId, byte[] rawBody) =>
        Execute(nameof(IngressBridgeEvent), () =>
        {
            ValidateProviderId(providerId);
            ControlEventV4 ev;
            try
            {
                ev = ControlV4Validator.ValidateEvent(rawBody ?? Array.Empty<byte>());
            }
            catch (ControlV4Exception ex)
            {
                throw V4ErrorMapping.FromControl(ex);
            }

            lock (_gate)
            {
                SyncDeploymentsLocked(bumpSeq: true);
                (ProviderRuntime provider, double ts) = AuthorizeLocked(providerId, epoch: null, refresh: false);
                if (!_deploymentByProvider.TryGetValue(providerId, out DeploymentRuntime? dep) ||
                    !dep.GroupsById.TryGetValue(ev.GroupId, out GroupRuntime? group))
                {
                    throw new HubApiException(
                        404, "group_not_deployed", "group is not in the provider's active deployment");
                }
                if (!group.BlueprintItems.ContainsKey(ev.ItemId))
                    throw new HubApiException(404, "unknown_item", "item is not part of the deployed group");

                string? opId = ev.OpId;
                if (opId is not null && provider.SeenOpIds.Contains(opId))
                {
                    throw new HubApiException(
                        409, "replay", "opId was already accepted",
                        extra: new Dictionary<string, object?> { ["opId"] = opId });
                }
                if (CountQueuedLocked(provider, dep) >= MaxQueuedEvents)
                {
                    throw new HubApiException(
                        429, "event_queue_full", "provider event queue is full; poll events first",
                        extra: new Dictionary<string, object?> { ["limit"] = MaxQueuedEvents });
                }

                ControlEventV4 outEvent;
                switch (ev.Type)
                {
                    case "toggle":
                        outEvent = group.Tracker.RequestToggle(ev.ItemId, ev.ToggleValue ?? false, opId!, ts);
                        break;
                    case "click":
                        outEvent = group.Tracker.RequestEphemeral(ev.ItemId, opId!, more: false);
                        break;
                    case "more":
                        outEvent = group.Tracker.RequestEphemeral(ev.ItemId, opId!, more: true);
                        break;
                    case "change":
                        outEvent = group.Tracker.PreviewChange(ev.ItemId, ev.NumericValue ?? 0.0, ev.GestureId!);
                        break;
                    case "commit":
                        outEvent = group.Tracker.RequestCommit(
                            ev.ItemId, ev.NumericValue ?? 0.0, ev.GestureId!, opId!, ts);
                        break;
                    default:
                        throw new V4AuthorityException("unsupported_event");
                }

                if (opId is not null)
                    AddSeenOpId(provider, opId);
                _eventSeq++;
                long seq = _eventSeq;
                string eventType = ev.Type;
                if (eventType is "change" or "commit")
                {
                    if (!group.Lanes.TryGetValue(ev.ItemId, out V4LaneOutbox? lane))
                    {
                        lane = new V4LaneOutbox();
                        group.Lanes[ev.ItemId] = lane;
                    }
                    lane.Push(provider.Id, outEvent, seq, ts);
                }
                else
                {
                    provider.Events.Add(new V4EventEnvelope(seq, provider.Id, outEvent, ts));
                }
                if (eventType is "toggle" or "commit")
                    _snapshotSeq++;

                var tree = new OrderedMap(
                    ("ok", true),
                    ("accepted", true),
                    ("provider", provider.Id),
                    ("groupId", group.Id),
                    ("itemId", ev.ItemId),
                    ("type", eventType),
                    ("seq", seq),
                    ("event", ModelJson.EventMap(outEvent)));
                if (opId is not null)
                    tree.Add(new("opId", opId));
                return new HubHttpResponse(200, ModelJson.Serialize(tree));
            }
        });

    // ------------------------------------------------------------------ ticking

    public void Tick(DateTimeOffset now)
    {
        _ = TickAndCollect(now);
    }

    public IReadOnlyList<ExpiredPending> TickAndCollect(DateTimeOffset now)
    {
        lock (_gate)
        {
            try
            {
                SyncDeploymentsLocked(bumpSeq: true);
                double ts = UnixSeconds(now);
                bool changed = false;
                foreach (ProviderRuntime provider in _providers.Values)
                {
                    if (ExpireIfNeededLocked(provider, ts))
                        changed = true;
                }

                var expired = new List<ExpiredPending>();
                IEnumerable<ProviderRuntime> ordered = _providers.Values
                    .OrderBy(provider =>
                        _deploymentByProvider.TryGetValue(provider.Id, out DeploymentRuntime? dep)
                            ? dep.ProviderOrder
                            : int.MaxValue)
                    .ThenBy(provider => provider.Id, StringComparer.Ordinal);
                foreach (ProviderRuntime provider in ordered)
                {
                    if (!_deploymentByProvider.TryGetValue(provider.Id, out DeploymentRuntime? dep))
                        continue;
                    foreach (GroupRuntime group in dep.Groups)
                    {
                        foreach (string itemId in group.Tracker.Tick(ts))
                            expired.Add(new ExpiredPending(provider.Id, group.Id, itemId));
                    }
                }
                if (expired.Count > 0)
                    changed = true;
                if (changed)
                    _snapshotSeq++;
                return expired.AsReadOnly();
            }
            catch (Exception ex)
            {
                _onInternalError?.Invoke(nameof(Tick), ex);
                return Array.Empty<ExpiredPending>();
            }
        }
    }

    // ------------------------------------------------------------------ internals

    private void OnDeploymentChanged(DeploymentChange change)
    {
        lock (_gate)
        {
            try
            {
                SyncDeploymentsLocked(bumpSeq: true);
            }
            catch (Exception ex)
            {
                _onInternalError?.Invoke("DeploymentChanged", ex);
            }
        }
    }

    private void SyncDeploymentsLocked(bool bumpSeq)
    {
        IReadOnlyList<DeploymentRecord> active = _deployments.ListActive();
        var newMap = new Dictionary<string, DeploymentRecord>(StringComparer.Ordinal);
        foreach (DeploymentRecord record in active)
        {
            if (record is null || record.Status != DeploymentStatus.Active)
                continue;
            newMap[record.DeploymentId] = record;
        }
        string signature = Signature(newMap);
        if (_initialized && string.Equals(signature, _activeSignature, StringComparison.Ordinal))
            return;

        var resetProviders = new HashSet<string>(StringComparer.Ordinal);
        var next = new Dictionary<string, DeploymentRuntime>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, DeploymentRuntime> pair in _deploymentRuntimes)
        {
            if (newMap.TryGetValue(pair.Key, out DeploymentRecord? record) && SameRuntime(pair.Value, record))
                next[pair.Key] = pair.Value;
            else
                resetProviders.Add(pair.Value.ProviderId);
        }
        foreach (KeyValuePair<string, DeploymentRecord> pair in newMap)
        {
            if (next.ContainsKey(pair.Key))
                continue;
            if (_deploymentRuntimes.TryGetValue(pair.Key, out DeploymentRuntime? old))
                resetProviders.Add(old.ProviderId);
            resetProviders.Add(pair.Value.Blueprint.Provider.Id);
            next[pair.Key] = BuildDeploymentRuntime(pair.Value);
        }

        bool changed = _initialized &&
                       !string.Equals(signature, _activeSignature, StringComparison.Ordinal);
        _deploymentRuntimes = next;
        RebuildProviderIndexLocked();
        foreach (string providerId in resetProviders)
        {
            if (_providers.TryGetValue(providerId, out ProviderRuntime? provider))
                provider.Events.Clear();
        }
        _activeSignature = signature;
        _initialized = true;
        if (changed && bumpSeq)
            _snapshotSeq++;
    }

    private static DeploymentRuntime BuildDeploymentRuntime(DeploymentRecord record)
    {
        var runtime = new DeploymentRuntime
        {
            DeploymentId = record.DeploymentId,
            Revision = record.Revision,
            Digest = record.Digest,
            ProviderId = record.Blueprint.Provider.Id,
            ProviderTitle = record.Blueprint.Provider.Title,
            ProviderOrder = record.Blueprint.Provider.Order,
        };
        foreach (ControlGroupV4 blueprintGroup in record.Blueprint.Groups)
        {
            var group = new GroupRuntime
            {
                Id = blueprintGroup.Id,
                Title = blueprintGroup.Title,
                Template = blueprintGroup.Template,
                Tracker = new V4AuthorityTracker(blueprintGroup.Id, PendingTimeoutSec),
            };
            foreach (ControlItemV4 item in blueprintGroup.Items)
            {
                group.ItemIds.Add(item.Id);
                group.BlueprintItems[item.Id] = item;
                group.Tracker.ApplyAuthoritative(item, 0.0);
            }
            runtime.Groups.Add(group);
            runtime.GroupsById[group.Id] = group;
        }
        return runtime;
    }

    private static bool SameRuntime(DeploymentRuntime runtime, DeploymentRecord record) =>
        runtime.Revision == record.Revision &&
        string.Equals(runtime.Digest, record.Digest, StringComparison.Ordinal) &&
        string.Equals(runtime.ProviderId, record.Blueprint.Provider.Id, StringComparison.Ordinal) &&
        string.Equals(runtime.ProviderTitle, record.Blueprint.Provider.Title, StringComparison.Ordinal) &&
        runtime.ProviderOrder == record.Blueprint.Provider.Order;

    private static string Signature(Dictionary<string, DeploymentRecord> map)
    {
        var builder = new StringBuilder();
        foreach (KeyValuePair<string, DeploymentRecord> pair in
                 map.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            DeploymentRecord record = pair.Value;
            builder.Append(record.DeploymentId)
                .Append('\u001f')
                .Append(record.Revision.ToString(CultureInfo.InvariantCulture))
                .Append('\u001f')
                .Append(record.Blueprint.Provider.Id)
                .Append('\u001f')
                .Append(record.Digest)
                .Append('\u001e');
        }
        return builder.ToString();
    }

    private void RebuildProviderIndexLocked()
    {
        _deploymentByProvider = new Dictionary<string, DeploymentRuntime>(StringComparer.Ordinal);
        foreach (DeploymentRuntime dep in _deploymentRuntimes.Values
                     .OrderBy(value => value.DeploymentId, StringComparer.Ordinal))
        {
            _deploymentByProvider[dep.ProviderId] = dep;
        }
    }

    private ProviderRuntime RequireProviderLocked(string providerId)
    {
        if (!_providers.TryGetValue(providerId, out ProviderRuntime? provider))
            throw new HubApiException(404, "unknown_provider", "unknown provider");
        return provider;
    }

    private static void ValidateProviderId(string? providerId)
    {
        if (string.IsNullOrEmpty(providerId) || !ProviderIdRegex.IsMatch(providerId))
        {
            throw new HubApiException(
                422, "invalid_provider_id", "provider id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
        }
    }

    private static void ValidateEpochArg(long? expectedEpoch)
    {
        if (expectedEpoch.HasValue && expectedEpoch.Value < 0)
            throw new HubApiException(422, "invalid_epoch", "lease epoch must be a non-negative integer");
    }

    private (ProviderRuntime Provider, double Ts) AuthorizeLocked(
        string providerId, long? epoch, bool refresh)
    {
        ProviderRuntime provider = RequireProviderLocked(providerId);
        double ts = Now();
        ValidateEpochArg(epoch);
        bool justExpired = ExpireIfNeededLocked(provider, ts);
        if (justExpired)
            _snapshotSeq++;
        if (epoch.HasValue && epoch.Value != provider.LeaseEpoch)
        {
            throw new HubApiException(
                409, "superseded", "lease epoch is not current",
                extra: new Dictionary<string, object?> { ["leaseEpoch"] = provider.LeaseEpoch });
        }
        if (!provider.Online)
        {
            throw new HubApiException(
                409,
                justExpired ? "lease_expired" : "provider_offline",
                justExpired ? "provider lease expired" : "provider is offline",
                extra: new Dictionary<string, object?> { ["leaseEpoch"] = provider.LeaseEpoch });
        }
        if (refresh)
            provider.LastSeen = ts;
        return (provider, ts);
    }

    private bool ExpireIfNeededLocked(ProviderRuntime provider, double ts)
    {
        if (provider.Online && ts > provider.LastSeen + _leaseTtl)
        {
            DropOnlineLocked(provider);
            return true;
        }
        return false;
    }

    private void DropOnlineLocked(ProviderRuntime provider)
    {
        provider.Online = false;
        if (_deploymentByProvider.TryGetValue(provider.Id, out DeploymentRuntime? dep))
        {
            foreach (GroupRuntime group in dep.Groups)
            {
                foreach (string itemId in group.ItemIds)
                    group.Tracker.SetOffline(itemId, true);
                group.Lanes.Clear();
            }
        }
        provider.Events.Clear();
    }

    private void GrantLeaseLocked(ProviderRuntime provider, double ts, bool bumpEpoch)
    {
        if (bumpEpoch)
            provider.LeaseEpoch++;
        provider.Online = true;
        provider.LastSeen = ts;
        if (_deploymentByProvider.TryGetValue(provider.Id, out DeploymentRuntime? dep))
        {
            foreach (GroupRuntime group in dep.Groups)
            {
                foreach (string itemId in group.ItemIds)
                    group.Tracker.SetOffline(itemId, false);
                group.Lanes.Clear();
            }
        }
        provider.Events.Clear();
    }

    private static void AddSeenOpId(ProviderRuntime provider, string opId)
    {
        if (!provider.SeenOpIds.Add(opId))
            return;
        provider.SeenOrder.Enqueue(opId);
        while (provider.SeenOrder.Count > MaxSeenOpIds)
        {
            string oldest = provider.SeenOrder.Dequeue();
            provider.SeenOpIds.Remove(oldest);
        }
    }

    private int CountQueuedLocked(ProviderRuntime provider, DeploymentRuntime dep)
    {
        int total = provider.Events.Count;
        foreach (GroupRuntime group in dep.Groups)
        {
            foreach (V4LaneOutbox lane in group.Lanes.Values)
                total += lane.Count;
        }
        return total;
    }

    private void AddLeaseFields(OrderedMap tree, ProviderRuntime provider)
    {
        tree.Add(new("leaseEpoch", provider.LeaseEpoch));
        tree.Add(new("leaseTtlSec", _leaseTtl));
        tree.Add(new("leaseExpiresAt", provider.Online ? provider.LastSeen + _leaseTtl : null));
    }

    private static OrderedMap EnvelopeMap(V4EventEnvelope envelope) =>
        new(
            ("seq", envelope.Seq),
            ("provider", envelope.Provider),
            ("ts", envelope.Ts),
            ("event", ModelJson.EventMap(envelope.Event)));

    private double Now()
    {
        double now = _clock();
        if (!double.IsFinite(now))
            throw new InvalidOperationException("runtime clock returned a non-finite value");
        return now;
    }

    private static double DefaultClockSeconds() =>
        (DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond;

    private static double UnixSeconds(DateTimeOffset value) =>
        (value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond;

    private static JsonDocument ParseJson(byte[] raw) =>
        StrictJson.Parse(
            raw,
            maxBytes: ControlV4Validator.MaxFrameBytes,
            maxDepth: StrictJson.DefaultMaxDepth,
            sizeCode: "frame_too_large",
            sizeStatus: 413);

    private static long? ParseAfter(string? raw)
    {
        if (raw is null)
            return null;
        if (raw.Length == 0)
            throw new HubApiException(422, "invalid_after", "after must be a non-negative integer");
        foreach (char c in raw)
        {
            if (c < '0' || c > '9')
                throw new HubApiException(422, "invalid_after", "after must be a non-negative integer");
        }
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
            throw new HubApiException(422, "invalid_after", "after must be a non-negative integer");
        return value;
    }

    private HubHttpResponse Execute(string operation, Func<HubHttpResponse> action)
    {
        try
        {
            return action();
        }
        catch (HubApiException ex)
        {
            return ErrorResponse(ex);
        }
        catch (ControlV4Exception ex)
        {
            return ErrorResponse(V4ErrorMapping.FromControl(ex));
        }
        catch (V4AuthorityException ex)
        {
            return ErrorResponse(V4ErrorMapping.FromAuthority(ex));
        }
        catch (Exception ex)
        {
            _onInternalError?.Invoke(operation, ex);
            return ErrorResponse(new HubApiException(500, "internal_error", "internal error"));
        }
    }

    private static HubHttpResponse ErrorResponse(HubApiException ex)
    {
        var error = new OrderedMap(
            ("code", ex.Code),
            ("message", ex.Message));
        if (ex.Path is not null)
            error.Add(new("path", ex.Path));
        foreach (KeyValuePair<string, object?> pair in ex.Extra)
            error.Add(new(pair.Key, pair.Value));
        var root = new OrderedMap(("error", error));
        IReadOnlyDictionary<string, string>? headers = null;
        if (ex.Code == "event_queue_full")
            headers = new Dictionary<string, string> { ["Retry-After"] = "1" };
        return new HubHttpResponse(ex.Status, ModelJson.Serialize(root), headers);
    }

    private sealed class ProviderRuntime
    {
        public string Id = "";
        public bool Online;
        public double LastSeen;
        public long LeaseEpoch = 1;
        public long RegistrationSeq;
        public List<V4EventEnvelope> Events = new();
        public HashSet<string> SeenOpIds = new(StringComparer.Ordinal);
        public Queue<string> SeenOrder = new();
    }

    private sealed class GroupRuntime
    {
        public string Id = "";
        public string Title = "";
        public string Template = "";
        public List<string> ItemIds = new();
        public Dictionary<string, ControlItemV4> BlueprintItems = new(StringComparer.Ordinal);
        public V4AuthorityTracker Tracker = null!;
        public Dictionary<string, V4LaneOutbox> Lanes = new(StringComparer.Ordinal);
    }

    private sealed class DeploymentRuntime
    {
        public string DeploymentId = "";
        public long Revision;
        public string Digest = "";
        public string ProviderId = "";
        public string ProviderTitle = "";
        public int ProviderOrder;
        public List<GroupRuntime> Groups = new();
        public Dictionary<string, GroupRuntime> GroupsById = new(StringComparer.Ordinal);
    }
}
