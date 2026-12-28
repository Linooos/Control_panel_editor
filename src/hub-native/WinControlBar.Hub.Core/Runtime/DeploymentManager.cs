using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

public enum DeploymentChangeKind
{
    Activated,
    Retired,
}

/// <summary>
/// Emitted synchronously after a deployment mutation has been persisted and
/// committed in memory. <see cref="PreviousRecord"/> is the prior active
/// current revision for upgrades/rollbacks (null for first deploys and
/// retires).
/// </summary>
public sealed record DeploymentChange(
    DeploymentChangeKind Kind,
    DeploymentRecord Record,
    DeploymentRecord? PreviousRecord);

/// <summary>
/// App-management deployment manager: validates requests with
/// <see cref="DeploymentValidator"/> under the effective catalog, enforces CAS,
/// provider-binding uniqueness and active limits, persists before activation
/// and notifies runtime listeners after a successful commit.
/// </summary>
public sealed class DeploymentManager : IDeploymentManager
{
    public const int MaxActiveDeployments = 32;
    public const int MaxActiveGroups = ControlV4ValidatorLimits.MaxGroupsTotal;
    public const int MaxSlots = DeploymentStore.MaxSlots;
    public const int MaxRevisionsPerSlot = DeploymentStore.MaxRevisionsPerSlot;

    private sealed class Slot
    {
        public required string DeploymentId { get; init; }
        public required DeploymentStatus Status { get; init; }
        public required long CurrentRevision { get; init; }
        public required List<DeploymentRecord> Revisions { get; init; }
    }

    private readonly object _gate = new();
    private readonly IDeploymentStore _store;
    private readonly V4Catalog _catalog;
    private readonly Func<double> _clock;
    private Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    public DeploymentManager(IDeploymentStore store, V4Catalog? catalog = null, Func<double>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _catalog = catalog ?? V4Catalog.Default;
        _clock = clock ?? DefaultClockSeconds;
        DeploymentStoreState state = _store.Load();
        foreach (DeploymentSlotState slotState in state.Slots)
        {
            _slots[slotState.DeploymentId] = new Slot
            {
                DeploymentId = slotState.DeploymentId,
                Status = slotState.Status,
                CurrentRevision = slotState.CurrentRevision,
                Revisions = new List<DeploymentRecord>(slotState.Revisions),
            };
        }
    }

    public event Action<DeploymentChange>? Changed;

    public V4Catalog Catalog => _catalog;

    public int ActiveDeploymentCount
    {
        get
        {
            lock (_gate)
                return _slots.Values.Count(slot => slot.Status == DeploymentStatus.Active);
        }
    }

    public int RetiredDeploymentCount
    {
        get
        {
            lock (_gate)
                return _slots.Values.Count(slot => slot.Status == DeploymentStatus.Retired);
        }
    }

    public int RetainedRevisionCount
    {
        get
        {
            lock (_gate)
                return _slots.Values.Sum(slot => slot.Revisions.Count);
        }
    }

    public IReadOnlyList<DeploymentRecord> ListActive()
    {
        lock (_gate)
        {
            var active = new List<DeploymentRecord>();
            foreach (Slot slot in _slots.Values)
            {
                if (slot.Status == DeploymentStatus.Active)
                    active.Add(slot.Revisions[^1]);
            }
            return active
                .OrderBy(record => record.Blueprint.Provider.Order)
                .ThenBy(record => record.Blueprint.Provider.Id, StringComparer.Ordinal)
                .ThenBy(record => record.DeploymentId, StringComparer.Ordinal)
                .ToList()
                .AsReadOnly();
        }
    }

    public DeploymentRecord? Get(string deploymentId, long? revision = null)
    {
        if (string.IsNullOrEmpty(deploymentId))
            return null;
        lock (_gate)
        {
            if (!_slots.TryGetValue(deploymentId, out Slot? slot))
                return null;
            if (revision is null)
                return slot.Revisions[^1];
            if (revision.Value < 1)
                return null;
            foreach (DeploymentRecord record in slot.Revisions)
            {
                if (record.Revision == revision.Value)
                    return record;
            }
            return null;
        }
    }

    public DeploymentRecord Deploy(DeploymentPutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        DeploymentPutRequest req = ValidatePut(request);
        DeploymentChange change;
        lock (_gate)
        {
            _slots.TryGetValue(req.DeploymentId, out Slot? existing);
            if (existing is not null && existing.Status == DeploymentStatus.Retired)
                throw Conflict("deployment_retired", "deployment slot is retired");

            if (existing is null)
            {
                if (req.BaseRevision != 0 || req.Revision != 1)
                    throw RevisionConflict(0);
                if (_slots.Count >= MaxSlots)
                    throw LimitError("deployment_limit", "at most 64 deployment slots", MaxSlots);
            }
            else
            {
                if (req.BaseRevision != existing.CurrentRevision ||
                    req.Revision != existing.CurrentRevision + 1)
                {
                    throw RevisionConflict(existing.CurrentRevision);
                }
            }

            string providerId = req.Blueprint.Provider.Id;
            foreach (KeyValuePair<string, Slot> other in _slots)
            {
                if (other.Key == req.DeploymentId || other.Value.Status != DeploymentStatus.Active)
                    continue;
                if (string.Equals(
                        other.Value.Revisions[^1].Blueprint.Provider.Id, providerId, StringComparison.Ordinal))
                {
                    throw ProviderConflict(providerId, other.Key);
                }
            }

            int activeCountAfter = existing is null ? 1 : 0;
            int activeGroupsAfter = req.Blueprint.Groups.Count;
            foreach (KeyValuePair<string, Slot> other in _slots)
            {
                if (other.Key == req.DeploymentId || other.Value.Status != DeploymentStatus.Active)
                    continue;
                activeCountAfter++;
                activeGroupsAfter += other.Value.Revisions[^1].Blueprint.Groups.Count;
            }
            if (activeCountAfter > MaxActiveDeployments)
                throw LimitError("provider_limit", "at most 32 active provider deployments", MaxActiveDeployments);
            if (activeGroupsAfter > MaxActiveGroups)
                throw LimitError("too_many_groups", "at most 64 active groups", MaxActiveGroups);

            var record = new DeploymentRecord
            {
                DeploymentId = req.DeploymentId,
                Revision = req.Revision,
                ApprovedAt = req.ApprovedAt,
                ApprovedBy = req.ApprovedBy,
                Digest = DeploymentJson.ComputeDigest(
                    req.DeploymentId, req.Revision, req.ApprovedAt, req.ApprovedBy, req.Blueprint),
                ActivatedAt = Now(),
                Status = DeploymentStatus.Active,
                RollbackOf = null,
                Blueprint = req.Blueprint,
            };

            var newRevisions = existing is null
                ? new List<DeploymentRecord>()
                : new List<DeploymentRecord>(existing.Revisions);
            newRevisions.Add(record);
            while (newRevisions.Count > MaxRevisionsPerSlot)
                newRevisions.RemoveAt(0);

            var newSlots = new Dictionary<string, Slot>(_slots, StringComparer.Ordinal)
            {
                [req.DeploymentId] = new Slot
                {
                    DeploymentId = req.DeploymentId,
                    Status = DeploymentStatus.Active,
                    CurrentRevision = record.Revision,
                    Revisions = newRevisions,
                },
            };
            Persist(newSlots);
            DeploymentRecord? previous = existing?.Revisions[^1];
            _slots = newSlots;
            change = new DeploymentChange(DeploymentChangeKind.Activated, record, previous);
        }
        Notify(change);
        return change.Record;
    }

    public DeploymentRecord Rollback(string deploymentId, RollbackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RollbackRequest req = ValidateRollback(deploymentId, request);
        DeploymentChange change;
        lock (_gate)
        {
            if (!_slots.TryGetValue(deploymentId, out Slot? slot))
                throw new HubApiException(404, "unknown_deployment", "unknown deployment");
            if (slot.Status == DeploymentStatus.Retired)
                throw Conflict("deployment_retired", "deployment slot is retired");
            if (req.BaseRevision != slot.CurrentRevision)
                throw RevisionConflict(slot.CurrentRevision);
            DeploymentRecord? target = null;
            foreach (DeploymentRecord candidate in slot.Revisions)
            {
                if (candidate.Revision == req.ToRevision)
                {
                    target = candidate;
                    break;
                }
            }
            if (target is null)
                throw new HubApiException(404, "unknown_revision", "revision is not retained");

            // Revalidate the historical approved blueprint under the current catalog.
            var putTree = new OrderedMap(
                ("deploymentId", deploymentId),
                ("revision", 1L),
                ("baseRevision", 0L),
                ("approvedAt", target.ApprovedAt));
            if (target.ApprovedBy is not null)
                putTree.Add(new("approvedBy", target.ApprovedBy));
            putTree.Add(new("blueprint", DeploymentJson.BlueprintTree(target.Blueprint)));
            DeploymentPutRequest validated = DeploymentValidator.ValidatePut(
                deploymentId, ModelJson.Serialize(putTree), _catalog.Capabilities);

            string providerId = validated.Blueprint.Provider.Id;
            foreach (KeyValuePair<string, Slot> other in _slots)
            {
                if (other.Key == deploymentId || other.Value.Status != DeploymentStatus.Active)
                    continue;
                if (string.Equals(
                        other.Value.Revisions[^1].Blueprint.Provider.Id, providerId, StringComparison.Ordinal))
                {
                    throw ProviderConflict(providerId, other.Key);
                }
            }

            int activeGroupsAfter = validated.Blueprint.Groups.Count;
            foreach (KeyValuePair<string, Slot> other in _slots)
            {
                if (other.Key == deploymentId || other.Value.Status != DeploymentStatus.Active)
                    continue;
                activeGroupsAfter += other.Value.Revisions[^1].Blueprint.Groups.Count;
            }
            if (activeGroupsAfter > MaxActiveGroups)
                throw LimitError("too_many_groups", "at most 64 active groups", MaxActiveGroups);

            long newRevision = slot.CurrentRevision + 1;
            if (newRevision <= 0)
                throw HubApiException.Validation("invalid_revision", "$.revision", "revision overflow");

            var record = new DeploymentRecord
            {
                DeploymentId = deploymentId,
                Revision = newRevision,
                ApprovedAt = validated.ApprovedAt,
                ApprovedBy = validated.ApprovedBy,
                Digest = DeploymentJson.ComputeDigest(
                    deploymentId, newRevision, validated.ApprovedAt, validated.ApprovedBy, validated.Blueprint),
                ActivatedAt = Now(),
                Status = DeploymentStatus.Active,
                RollbackOf = target.Revision,
                Blueprint = validated.Blueprint,
            };

            var newRevisions = new List<DeploymentRecord>(slot.Revisions) { record };
            while (newRevisions.Count > MaxRevisionsPerSlot)
                newRevisions.RemoveAt(0);
            var newSlots = new Dictionary<string, Slot>(_slots, StringComparer.Ordinal)
            {
                [deploymentId] = new Slot
                {
                    DeploymentId = deploymentId,
                    Status = DeploymentStatus.Active,
                    CurrentRevision = record.Revision,
                    Revisions = newRevisions,
                },
            };
            Persist(newSlots);
            DeploymentRecord previous = slot.Revisions[^1];
            _slots = newSlots;
            change = new DeploymentChange(DeploymentChangeKind.Activated, record, previous);
        }
        Notify(change);
        return change.Record;
    }

    public DeploymentRecord Retire(string deploymentId, RetireRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RetireRequest req = ValidateRetire(deploymentId, request);
        DeploymentChange change;
        lock (_gate)
        {
            if (!_slots.TryGetValue(deploymentId, out Slot? slot))
                throw new HubApiException(404, "unknown_deployment", "unknown deployment");
            if (slot.Status == DeploymentStatus.Retired)
                throw Conflict("deployment_retired", "deployment slot is retired");
            if (req.BaseRevision != slot.CurrentRevision)
                throw RevisionConflict(slot.CurrentRevision);

            DeploymentRecord current = slot.Revisions[^1];
            var retiredRevisions = new List<DeploymentRecord>(slot.Revisions.Count);
            foreach (DeploymentRecord revision in slot.Revisions)
                retiredRevisions.Add(WithStatus(revision, DeploymentStatus.Retired));
            DeploymentRecord retiredRecord = retiredRevisions[^1];

            var newSlots = new Dictionary<string, Slot>(_slots, StringComparer.Ordinal)
            {
                [deploymentId] = new Slot
                {
                    DeploymentId = deploymentId,
                    Status = DeploymentStatus.Retired,
                    CurrentRevision = slot.CurrentRevision,
                    Revisions = retiredRevisions,
                },
            };
            Persist(newSlots);
            _slots = newSlots;
            change = new DeploymentChange(DeploymentChangeKind.Retired, retiredRecord, null);
        }
        Notify(change);
        return change.Record;
    }

    private DeploymentPutRequest ValidatePut(DeploymentPutRequest request)
    {
        string id = request.DeploymentId ?? "";
        byte[] body = DeploymentJson.SerializePutRequest(request);
        return DeploymentValidator.ValidatePut(id, body, _catalog.Capabilities);
    }

    private static RollbackRequest ValidateRollback(string deploymentId, RollbackRequest request)
    {
        byte[] body = DeploymentJson.SerializeRollback(request);
        return DeploymentValidator.ValidateRollback(deploymentId ?? "", body);
    }

    private static RetireRequest ValidateRetire(string deploymentId, RetireRequest request)
    {
        byte[] body = DeploymentJson.SerializeRetire(request);
        return DeploymentValidator.ValidateRetire(deploymentId ?? "", body);
    }

    private void Persist(Dictionary<string, Slot> slots)
    {
        var states = new List<DeploymentSlotState>(slots.Count);
        foreach (Slot slot in slots.Values.OrderBy(value => value.DeploymentId, StringComparer.Ordinal))
        {
            states.Add(new DeploymentSlotState
            {
                DeploymentId = slot.DeploymentId,
                Status = slot.Status,
                CurrentRevision = slot.CurrentRevision,
                Revisions = slot.Revisions.AsReadOnly(),
            });
        }
        var state = new DeploymentStoreState { Slots = states.AsReadOnly() };
        try
        {
            _store.Save(state);
        }
        catch (HubApiException ex) when (ex.Status == 500 && ex.Code == "deployment_store_failed")
        {
            throw;
        }
        catch (HubApiException)
        {
            throw StoreFailed();
        }
        catch (Exception)
        {
            throw StoreFailed();
        }
    }

    private void Notify(DeploymentChange change)
    {
        Action<DeploymentChange>? handlers = Changed;
        if (handlers is null)
            return;
        foreach (Action<DeploymentChange> handler in
                 handlers.GetInvocationList().Cast<Action<DeploymentChange>>())
        {
            try
            {
                handler(change);
            }
            catch (Exception)
            {
                // Persistence already committed; the runtime also reconciles
                // lazily against ListActive so a listener fault cannot wedge state.
            }
        }
    }

    private double Now()
    {
        double now = _clock();
        if (!double.IsFinite(now))
            throw new InvalidOperationException("deployment clock returned a non-finite value");
        return now;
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

    private static double DefaultClockSeconds() =>
        (DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / (double)TimeSpan.TicksPerSecond;

    private static HubApiException Conflict(string code, string message) => new(409, code, message);

    private static HubApiException RevisionConflict(long currentRevision) =>
        new(409, "revision_conflict", "baseRevision/revision do not match the current slot revision",
            extra: new Dictionary<string, object?> { ["currentRevision"] = currentRevision });

    private static HubApiException ProviderConflict(string providerId, string existingDeploymentId) =>
        new(409, "provider_deployment_conflict",
            "provider is already bound to another active deployment",
            extra: new Dictionary<string, object?>
            {
                ["providerId"] = providerId,
                ["deploymentId"] = existingDeploymentId,
            });

    private static HubApiException LimitError(string code, string message, int limit) =>
        new(422, code, message, extra: new Dictionary<string, object?> { ["limit"] = limit });

    private static HubApiException StoreFailed() =>
        new(500, "deployment_store_failed", "deployment store operation failed");
}

internal static class ControlV4ValidatorLimits
{
    public const int MaxGroupsTotal = 64;
}
