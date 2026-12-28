using System.Buffers;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Insertion-ordered JSON object used by the wire builders. Serialization
/// through <see cref="ModelJson"/> keeps the insertion order; canonical hashing
/// through <see cref="CanonicalJson"/> sorts keys by Unicode code point
/// (ordinal) as required by the deployment digest and catalog hash.
/// </summary>
internal sealed class OrderedMap : List<KeyValuePair<string, object?>>
{
    public OrderedMap(params (string Key, object? Value)[] items)
    {
        foreach ((string key, object? value) in items)
            Add(new KeyValuePair<string, object?>(key, value));
    }

    public void Set(string key, object? value)
    {
        for (int i = 0; i < Count; i++)
        {
            if (string.Equals(this[i].Key, key, StringComparison.Ordinal))
            {
                this[i] = new KeyValuePair<string, object?>(key, value);
                return;
            }
        }
        Add(new KeyValuePair<string, object?>(key, value));
    }
}

/// <summary>Closed-set model/wire JSON builders shared by deployment and v4 runtime responses.</summary>
internal static class ModelJson
{
    public static readonly JsonWriterOptions CompactOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static byte[] Serialize(object? tree)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, CompactOptions))
        {
            WriteValue(writer, tree);
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                return;
            case bool b:
                writer.WriteBooleanValue(b);
                return;
            case string s:
                writer.WriteStringValue(s);
                return;
            case int i:
                writer.WriteNumberValue(i);
                return;
            case long l:
                writer.WriteNumberValue(l);
                return;
            case double d:
                if (!double.IsFinite(d))
                    throw new InvalidOperationException("non-finite number cannot be serialized");
                writer.WriteNumberValue(d);
                return;
            case float f:
                if (!float.IsFinite(f))
                    throw new InvalidOperationException("non-finite number cannot be serialized");
                writer.WriteNumberValue(f);
                return;
            case OrderedMap map:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> pair in map)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                return;
            case IDictionary<string, object?> dictionary:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object?> pair in dictionary)
                {
                    writer.WritePropertyName(pair.Key);
                    WriteValue(writer, pair.Value);
                }
                writer.WriteEndObject();
                return;
            case IEnumerable<object?> sequence:
                writer.WriteStartArray();
                foreach (object? item in sequence)
                    WriteValue(writer, item);
                writer.WriteEndArray();
                return;
            default:
                throw new InvalidOperationException("unsupported JSON tree value: " + value.GetType().Name);
        }
    }

    public static OrderedMap PropsMap(ControlPropsV4 props)
    {
        var map = new OrderedMap();
        if (props.Visible.HasValue) map.Add(new("visible", props.Visible.Value));
        if (props.Enabled.HasValue) map.Add(new("enabled", props.Enabled.Value));
        if (props.Busy.HasValue) map.Add(new("busy", props.Busy.Value));
        if (props.AutomationName is not null) map.Add(new("automationName", props.AutomationName));
        if (props.Status is not null) map.Add(new("status", props.Status));
        if (props.StatusText is not null) map.Add(new("statusText", props.StatusText));
        if (props.ErrorCode is not null) map.Add(new("errorCode", props.ErrorCode));
        if (props.Variant is not null) map.Add(new("variant", props.Variant));
        if (props.Glyph is not null) map.Add(new("glyph", props.Glyph));
        if (props.Label is not null) map.Add(new("label", props.Label));
        if (props.Checked.HasValue) map.Add(new("checked", props.Checked.Value));
        if (props.MoreGlyph is not null) map.Add(new("moreGlyph", props.MoreGlyph));
        if (props.MoreEnabled.HasValue) map.Add(new("moreEnabled", props.MoreEnabled.Value));
        if (props.Size is not null) map.Add(new("size", props.Size));
        if (props.Tone is not null) map.Add(new("tone", props.Tone));
        if (props.Text is not null) map.Add(new("text", props.Text));
        if (props.Typography is not null) map.Add(new("typography", props.Typography));
        if (props.MaxLines.HasValue) map.Add(new("maxLines", props.MaxLines.Value));
        if (props.Min.HasValue) map.Add(new("min", props.Min.Value));
        if (props.Max.HasValue) map.Add(new("max", props.Max.Value));
        if (props.Step.HasValue) map.Add(new("step", props.Step.Value));
        if (props.Value.HasValue) map.Add(new("value", props.Value.Value));
        if (props.Unit is not null) map.Add(new("unit", props.Unit));
        if (props.ShowValue.HasValue) map.Add(new("showValue", props.ShowValue.Value));
        if (props.Mode is not null) map.Add(new("mode", props.Mode));
        if (props.Width.HasValue) map.Add(new("width", props.Width.Value));
        if (props.Grow.HasValue) map.Add(new("grow", props.Grow.Value));
        return map;
    }

    public static OrderedMap PendingMap(V4PendingView pending) =>
        new(
            ("opId", pending.OpId),
            ("type", pending.EventType),
            ("desired", pending.Desired),
            ("deadline", pending.Deadline));

    public static OrderedMap ItemMap(ControlItemV4 item, V4PendingView? pending = null)
    {
        var map = new OrderedMap(
            ("id", item.Id),
            ("slot", item.Slot),
            ("kind", item.Kind),
            ("stateRev", item.StateRev));
        if (item.AckOpId is not null)
            map.Add(new("ackOpId", item.AckOpId));
        map.Add(new("props", PropsMap(item.Props)));
        if (pending is not null)
            map.Add(new("pending", PendingMap(pending)));
        return map;
    }

    public static OrderedMap EventMap(ControlEventV4 ev)
    {
        var map = new OrderedMap(
            ("schemaVersion", ev.SchemaVersion),
            ("type", ev.Type),
            ("groupId", ev.GroupId),
            ("itemId", ev.ItemId));
        if (ev.OpId is not null) map.Add(new("opId", ev.OpId));
        if (ev.GestureId is not null) map.Add(new("gestureId", ev.GestureId));
        if (ev.Type == "toggle")
            map.Add(new("value", ev.ToggleValue ?? false));
        else if (ev.Type is "change" or "commit")
            map.Add(new("value", ev.NumericValue ?? 0.0));
        return map;
    }

    public static OrderedMap BlueprintMap(DeploymentBlueprint blueprint)
    {
        var provider = new OrderedMap(
            ("id", blueprint.Provider.Id),
            ("title", blueprint.Provider.Title),
            ("order", blueprint.Provider.Order));
        var groups = new List<object?>(blueprint.Groups.Count);
        foreach (ControlGroupV4 group in blueprint.Groups)
        {
            var items = new List<object?>(group.Items.Count);
            foreach (ControlItemV4 item in group.Items)
                items.Add(ItemMap(item));
            groups.Add(new OrderedMap(
                ("id", group.Id),
                ("title", group.Title),
                ("template", group.Template),
                ("items", items)));
        }
        return new OrderedMap(
            ("provider", provider),
            ("groups", groups));
    }

    public static OrderedMap RecordMap(DeploymentRecord record)
    {
        var map = new OrderedMap(
            ("deploymentId", record.DeploymentId),
            ("revision", record.Revision),
            ("status", record.Status == DeploymentStatus.Active ? "active" : "retired"),
            ("approvedAt", record.ApprovedAt));
        if (record.ApprovedBy is not null)
            map.Add(new("approvedBy", record.ApprovedBy));
        map.Add(new("digest", record.Digest));
        map.Add(new("activatedAt", record.ActivatedAt));
        if (record.RollbackOf.HasValue)
            map.Add(new("rollbackOf", record.RollbackOf.Value));
        map.Add(new("blueprint", BlueprintMap(record.Blueprint)));
        return map;
    }
}

/// <summary>Canonical compact UTF-8 JSON writer and SHA-256 helpers (keys sorted ordinal).</summary>
internal static class CanonicalJson
{
    public static byte[] Write(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, ModelJson.CompactOptions))
        {
            WriteCanonical(writer, value);
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static string Sha256Hex(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static object? ToTree(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var map = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                    map[property.Name] = ToTree(property.Value);
                return map;
            }
            case JsonValueKind.Array:
            {
                var items = new List<object?>();
                foreach (JsonElement item in element.EnumerateArray())
                    items.Add(ToTree(item));
                return items;
            }
            case JsonValueKind.String:
                return element.GetString() ?? "";
            case JsonValueKind.Number:
                if (element.TryGetInt64(out long integer))
                    return integer;
                return element.GetDouble();
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            default:
                return null;
        }
    }

    private static void WriteCanonical(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case OrderedMap map:
                WriteObject(writer, map.OrderBy(pair => pair.Key, StringComparer.Ordinal));
                return;
            case IDictionary<string, object?> dictionary:
                WriteObject(writer, dictionary.OrderBy(pair => pair.Key, StringComparer.Ordinal));
                return;
            case IEnumerable<object?> sequence when value is not string:
                writer.WriteStartArray();
                foreach (object? item in sequence)
                    WriteCanonical(writer, item);
                writer.WriteEndArray();
                return;
            default:
                ModelJson.WriteValue(writer, value);
                return;
        }
    }

    private static void WriteObject(Utf8JsonWriter writer, IEnumerable<KeyValuePair<string, object?>> pairs)
    {
        writer.WriteStartObject();
        foreach (KeyValuePair<string, object?> pair in pairs)
        {
            writer.WritePropertyName(pair.Key);
            WriteCanonical(writer, pair.Value);
        }
        writer.WriteEndObject();
    }
}

/// <summary>
/// Deployment wire serialization, validator round-trip bodies and digest
/// computation. The digest covers exactly the immutable fields
/// <c>deploymentId, revision, approvedAt, approvedBy?, blueprint</c> and omits
/// <c>status, activatedAt, rollbackOf</c>.
/// </summary>
public static class DeploymentJson
{
    public static byte[] SerializePutRequest(DeploymentPutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var tree = new OrderedMap(
            ("deploymentId", request.DeploymentId),
            ("revision", request.Revision),
            ("baseRevision", request.BaseRevision),
            ("approvedAt", request.ApprovedAt));
        if (request.ApprovedBy is not null)
            tree.Add(new("approvedBy", request.ApprovedBy));
        tree.Add(new("blueprint", BlueprintTree(request.Blueprint)));
        return ModelJson.Serialize(tree);
    }

    public static byte[] SerializeRollback(RollbackRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ModelJson.Serialize(new OrderedMap(
            ("baseRevision", request.BaseRevision),
            ("toRevision", request.ToRevision)));
    }

    public static byte[] SerializeRetire(RetireRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ModelJson.Serialize(new OrderedMap(("baseRevision", request.BaseRevision)));
    }

    public static byte[] SerializeRecord(DeploymentRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return ModelJson.Serialize(ModelJson.RecordMap(record));
    }

    public static void WriteRecord(Utf8JsonWriter writer, DeploymentRecord record)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(record);
        ModelJson.WriteValue(writer, ModelJson.RecordMap(record));
    }

    internal static string ComputeDigest(
        string deploymentId,
        long revision,
        string approvedAt,
        string? approvedBy,
        DeploymentBlueprint blueprint)
    {
        var tree = new OrderedMap(
            ("deploymentId", deploymentId),
            ("revision", revision),
            ("approvedAt", approvedAt));
        if (approvedBy is not null)
            tree.Add(new("approvedBy", approvedBy));
        tree.Add(new("blueprint", BlueprintTree(blueprint)));
        return CanonicalJson.Sha256Hex(CanonicalJson.Write(tree));
    }

    internal static string ComputeDigest(DeploymentRecord record) =>
        ComputeDigest(record.DeploymentId, record.Revision, record.ApprovedAt, record.ApprovedBy, record.Blueprint);

    internal static OrderedMap BlueprintTree(DeploymentBlueprint? blueprint)
    {
        if (blueprint is null)
            throw new HubApiException(422, "invalid_type", "blueprint must be an object", "$.blueprint");
        if (blueprint.Provider is null)
            throw new HubApiException(422, "invalid_type", "provider must be an object", "$.blueprint.provider");
        if (blueprint.Groups is null)
            throw new HubApiException(422, "invalid_type", "groups must be an array", "$.blueprint.groups");
        var provider = new OrderedMap(
            ("id", blueprint.Provider.Id),
            ("title", blueprint.Provider.Title),
            ("order", blueprint.Provider.Order));
        var groups = new List<object?>(blueprint.Groups.Count);
        foreach (ControlGroupV4 group in blueprint.Groups)
        {
            if (group is null)
                throw new HubApiException(422, "invalid_type", "group must be an object", "$.blueprint.groups");
            var items = new List<object?>(group.Items?.Count ?? 0);
            foreach (ControlItemV4 item in group.Items ?? Array.Empty<ControlItemV4>())
            {
                if (item is null)
                    throw new HubApiException(422, "invalid_type", "item must be an object", "$.blueprint.groups");
                var map = new OrderedMap(
                    ("id", item.Id),
                    ("slot", item.Slot),
                    ("kind", item.Kind),
                    ("stateRev", item.StateRev));
                if (item.AckOpId is not null)
                    map.Add(new("ackOpId", item.AckOpId));
                map.Add(new("props", ModelJson.PropsMap(item.Props ?? new ControlPropsV4())));
                items.Add(map);
            }
            groups.Add(new OrderedMap(
                ("id", group.Id),
                ("title", group.Title),
                ("template", group.Template),
                ("items", items)));
        }
        return new OrderedMap(
            ("provider", provider),
            ("groups", groups));
    }
}
