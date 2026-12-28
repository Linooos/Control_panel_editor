using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>Authority/runtime rejection carrying a stable client-visible code.</summary>
internal sealed class V4AuthorityException : Exception
{
    public V4AuthorityException(string code)
        : base(code)
    {
        Code = code;
    }

    public string Code { get; }
}

internal sealed record V4Pending(string ItemId, string OpId, string EventType, object Desired, double Deadline);

internal sealed record V4PendingView(string OpId, string EventType, object Desired, double Deadline);

internal sealed record V4Display(ControlItemV4 Authoritative, V4PendingView? Pending, bool Offline);

internal sealed record V4EventEnvelope(long Seq, string Provider, ControlEventV4 Event, double Ts);

/// <summary>
/// Port of the Python reference <c>AuthorityTracker</c>: authoritative item
/// model, one pending toggle/commit slot per item, ack clearing and
/// invalidation rules. Button click and Split more are ephemeral and never
/// create a blocking pending slot.
/// </summary>
internal sealed class V4AuthorityTracker
{
    private readonly string _groupId;
    private readonly double _timeoutSec;
    private readonly Dictionary<string, ControlItemV4> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, V4Pending> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _offline = new(StringComparer.Ordinal);

    public V4AuthorityTracker(string groupId, double timeoutSec)
    {
        _groupId = groupId;
        _timeoutSec = timeoutSec;
    }

    public string GroupId => _groupId;

    public bool Contains(string itemId) => _items.ContainsKey(itemId);

    public ControlItemV4 Authoritative(string itemId)
    {
        if (!_items.TryGetValue(itemId, out ControlItemV4? item))
            throw new V4AuthorityException("unknown_item");
        return item;
    }

    /// <summary>
    /// Applies a Provider authoritative item. Returns one of:
    /// <c>accepted, duplicate, stale, acked, updated_pending, invalidated</c>.
    /// </summary>
    public string ApplyAuthoritative(ControlItemV4 item, double now = 0.0)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrEmpty(item.Id))
            throw new V4AuthorityException("invalid_id");
        if (item.StateRev < 0)
            throw new V4AuthorityException("invalid_number");

        if (_items.TryGetValue(item.Id, out ControlItemV4? current))
        {
            if (item.StateRev < current.StateRev)
                return "stale";
            if (item.StateRev == current.StateRev)
                return "duplicate";
            if (!string.Equals(item.Kind, current.Kind, StringComparison.Ordinal))
                throw new V4AuthorityException("kind_changed");
        }

        _items[item.Id] = item;
        _offline.Remove(item.Id);
        if (!_pending.TryGetValue(item.Id, out V4Pending? pending))
            return "accepted";
        if (item.AckOpId is not null && string.Equals(item.AckOpId, pending.OpId, StringComparison.Ordinal))
        {
            _pending.Remove(item.Id);
            return "acked";
        }
        if (!IsModelInteractive(item))
        {
            _pending.Remove(item.Id);
            return "invalidated";
        }
        return "updated_pending";
    }

    public static bool IsModelInteractive(ControlItemV4 item)
    {
        ControlPropsV4 props = item.Props;
        if (!props.EffectiveVisible)
            return false;
        if (!props.EffectiveEnabled)
            return false;
        if (props.EffectiveBusy)
            return false;
        if (string.Equals(props.Status, "offline", StringComparison.Ordinal))
            return false;
        return true;
    }

    public void SetOffline(string itemId, bool offline)
    {
        if (!_items.ContainsKey(itemId))
            throw new V4AuthorityException("unknown_item");
        if (offline)
        {
            _offline.Add(itemId);
            _pending.Remove(itemId);
        }
        else
        {
            _offline.Remove(itemId);
        }
    }

    private (ControlItemV4 Item, ControlPropsV4 Props) InteractiveProps(string itemId)
    {
        if (!_items.TryGetValue(itemId, out ControlItemV4? item))
            throw new V4AuthorityException("unknown_item");
        ControlPropsV4 props = item.Props;
        if (!props.EffectiveVisible)
            throw new V4AuthorityException("not_visible");
        if (!props.EffectiveEnabled)
            throw new V4AuthorityException("disabled");
        if (props.EffectiveBusy)
            throw new V4AuthorityException("busy");
        if (string.Equals(props.Status, "offline", StringComparison.Ordinal) || _offline.Contains(itemId))
            throw new V4AuthorityException("offline");
        return (item, props);
    }

    private static double ValidSliderValue(ControlPropsV4 props, double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > ControlV4Validator.MaxAbsNumber)
            throw new V4AuthorityException("invalid_number");
        double min = props.Min ?? 0.0;
        double max = props.Max ?? 0.0;
        double step = props.Step ?? 1.0;
        if (!(min <= value && value <= max))
            throw new V4AuthorityException("value_out_of_range");
        double ratio = (value - min) / step;
        if (!double.IsFinite(ratio) || Math.Abs(ratio - Math.Round(ratio)) > 1e-9)
            throw new V4AuthorityException("not_quantized");
        return value;
    }

    private ControlEventV4 MakeEvent(
        string type,
        string itemId,
        string? opId,
        string? gestureId = null,
        bool? toggleValue = null,
        double? numericValue = null) =>
        new()
        {
            SchemaVersion = ControlV4Validator.SchemaVersion,
            Type = type,
            GroupId = _groupId,
            ItemId = itemId,
            OpId = opId,
            GestureId = gestureId,
            ToggleValue = toggleValue,
            NumericValue = numericValue,
        };

    public ControlEventV4 RequestToggle(string itemId, bool desired, string opId, double now)
    {
        (ControlItemV4 item, ControlPropsV4 props) = InteractiveProps(itemId);
        if (_pending.ContainsKey(itemId))
            throw new V4AuthorityException("pending");
        string kind = item.Kind;
        if (kind is not ("v4.state_button" or "v4.split_state_button" or "v4.slider_trailing_button"))
            throw new V4AuthorityException("unsupported_event");
        if (kind == "v4.slider_trailing_button" && !string.Equals(props.Mode, "toggle", StringComparison.Ordinal))
            throw new V4AuthorityException("unsupported_event");
        if ((props.Checked ?? false) == desired)
            throw new V4AuthorityException("no_change");
        ControlEventV4 ev = MakeEvent("toggle", itemId, opId, toggleValue: desired);
        _pending[itemId] = new V4Pending(itemId, opId, "toggle", desired, now + _timeoutSec);
        return ev;
    }

    public ControlEventV4 RequestEphemeral(string itemId, string opId, bool more)
    {
        (ControlItemV4 item, ControlPropsV4 props) = InteractiveProps(itemId);
        string kind = item.Kind;
        if (more)
        {
            if (kind != "v4.split_state_button")
                throw new V4AuthorityException("unsupported_event");
            if (!props.EffectiveMoreEnabled)
                throw new V4AuthorityException("disabled");
            return MakeEvent("more", itemId, opId);
        }
        if (kind is not ("v4.button" or "v4.slider_trailing_button"))
            throw new V4AuthorityException("unsupported_event");
        if (kind == "v4.slider_trailing_button" && !string.Equals(props.Mode, "click", StringComparison.Ordinal))
            throw new V4AuthorityException("unsupported_event");
        return MakeEvent("click", itemId, opId);
    }

    public ControlEventV4 PreviewChange(string itemId, double value, string gestureId)
    {
        (ControlItemV4 item, ControlPropsV4 props) = InteractiveProps(itemId);
        if (item.Kind != "v4.slider")
            throw new V4AuthorityException("unsupported_event");
        double valid = ValidSliderValue(props, value);
        return MakeEvent("change", itemId, opId: null, gestureId: gestureId, numericValue: valid);
    }

    public ControlEventV4 RequestCommit(string itemId, double value, string gestureId, string opId, double now)
    {
        (ControlItemV4 item, ControlPropsV4 props) = InteractiveProps(itemId);
        if (item.Kind != "v4.slider")
            throw new V4AuthorityException("unsupported_event");
        if (_pending.ContainsKey(itemId))
            throw new V4AuthorityException("pending");
        double valid = ValidSliderValue(props, value);
        ControlEventV4 ev = MakeEvent("commit", itemId, opId, gestureId: gestureId, numericValue: valid);
        _pending[itemId] = new V4Pending(itemId, opId, "commit", valid, now + _timeoutSec);
        return ev;
    }

    public IReadOnlyList<string> Tick(double now)
    {
        List<string> expired = _pending
            .Where(pair => now >= pair.Value.Deadline)
            .Select(pair => pair.Key)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        foreach (string itemId in expired)
            _pending.Remove(itemId);
        return expired;
    }

    public V4Display GetDisplay(string itemId)
    {
        if (!_items.TryGetValue(itemId, out ControlItemV4? item))
            throw new V4AuthorityException("unknown_item");
        V4PendingView? view = null;
        if (_pending.TryGetValue(itemId, out V4Pending? pending))
            view = new V4PendingView(pending.OpId, pending.EventType, pending.Desired, pending.Deadline);
        return new V4Display(item, view, _offline.Contains(itemId));
    }
}

/// <summary>
/// Per-slider ordered outbox lane. Same-gesture consecutive <c>change</c>
/// previews coalesce; <c>commit</c> drops only queued previews of its own
/// gesture and is never overwritten or reordered by a later change.
/// </summary>
internal sealed class V4LaneOutbox
{
    private readonly List<V4EventEnvelope> _items = new();

    public int Count => _items.Count;

    public void Push(string providerId, ControlEventV4 ev, long seq, double ts)
    {
        if (ev.Type == "change")
        {
            if (_items.Count > 0)
            {
                V4EventEnvelope last = _items[^1];
                if (last.Event.Type == "change" &&
                    string.Equals(last.Event.GestureId, ev.GestureId, StringComparison.Ordinal))
                {
                    _items[^1] = new V4EventEnvelope(seq, providerId, ev, ts);
                    return;
                }
            }
            _items.Add(new V4EventEnvelope(seq, providerId, ev, ts));
            return;
        }
        if (ev.Type != "commit")
            throw new V4AuthorityException("unsupported_event");
        string gesture = ev.GestureId ?? "";
        _items.RemoveAll(existing =>
            existing.Event.Type == "change" &&
            string.Equals(existing.Event.GestureId, gesture, StringComparison.Ordinal));
        _items.Add(new V4EventEnvelope(seq, providerId, ev, ts));
    }

    public void Clear() => _items.Clear();

    public IReadOnlyList<V4EventEnvelope> Snapshot() => _items.ToArray();
}
