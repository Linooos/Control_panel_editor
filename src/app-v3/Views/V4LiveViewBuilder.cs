using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Views;

/// <summary>Which source the control-group page should present right now.</summary>
public enum V4ControlGroupDisplay
{
    Live,
    Legacy,
    Empty,
    Error
}

/// <summary>Read-only, UI-agnostic view data for one v4 snapshot.</summary>
public sealed class V4LiveSnapshotView
{
    public bool Truncated { get; init; }
    public IReadOnlyList<V4LiveProviderView> Providers { get; init; } = Array.Empty<V4LiveProviderView>();
    public bool HasContent => Providers.Count > 0;
}

public sealed class V4LiveProviderView
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public bool Online { get; init; }
    public int Order { get; init; }
    public IReadOnlyList<V4LiveGroupView> Groups { get; init; } = Array.Empty<V4LiveGroupView>();
}

public sealed class V4LiveGroupView
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public IReadOnlyList<V4LiveItemView> Items { get; init; } = Array.Empty<V4LiveItemView>();
}

/// <summary>
/// One preview primitive. Authoritative values are kept separate from pending
/// intent: pending is only a waiting marker, never a replacement for checked
/// or slider value/unit.
/// </summary>
public sealed class V4LiveItemView
{
    public string Id { get; init; } = "";
    public string Slot { get; init; } = "";
    public string Kind { get; init; } = "";
    public V4PropsView Props { get; init; } = new();
    public bool Visible { get; init; }
    public bool HasPending { get; init; }
    public V4PendingView? Pending { get; init; }
    public bool AuthoritativeChecked { get; init; }
    public double? AuthoritativeSliderValue { get; init; }
    public string AuthoritativeSliderText { get; init; } = "";
    public double SpacerWidth { get; init; }
    public bool SpacerGrow { get; init; }
    public bool IsSpacer => Kind == "v4.spacer";
    public bool IsBusy => Props.EffectiveBusy;
}

/// <summary>
/// Builds a fail-closed, read-only view model from an already validated
/// snapshot. No network, device, command or event behavior lives here.
/// Malformed provider/group/item DTOs are skipped instead of crashing the page.
/// </summary>
public static class V4LiveViewBuilder
{
    public const string TemplateSliderRow = "v4.slider_row";
    public const string TemplateSliderWithState = "v4.slider_with_state";
    public const string TemplateActionTile = "v4.action_tile";
    public const string TemplateSplitTile = "v4.split_tile";
    public const string TemplateInfoRow = "v4.info_row";

    private static readonly Regex ItemIdRegex = new(@"\A[a-z][a-z0-9_.-]{0,47}\z", RegexOptions.CultureInvariant);
    private static readonly Regex ProviderIdRegex = new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);
    private static readonly Regex OpIdRegex = new(@"\A[A-Za-z0-9:_.-]{1,64}\z", RegexOptions.CultureInvariant);

    private sealed record SlotRule(string Slot, bool Required, string[] Kinds);

    private static SlotRule Rule(string slot, bool required, params string[] kinds) =>
        new(slot, required, kinds);

    private static readonly IReadOnlyDictionary<string, SlotRule[]> TemplateRules =
        new Dictionary<string, SlotRule[]>(StringComparer.Ordinal)
        {
            [TemplateSliderRow] = new[]
            {
                Rule("main", true, "v4.slider"),
                Rule("lead", false, "v4.icon"),
                Rule("trail", false, "v4.slider_trailing_button"),
                Rule("value", false, "v4.text"),
                Rule("spacer", false, "v4.spacer"),
            },
            [TemplateSliderWithState] = new[]
            {
                Rule("main", true, "v4.slider"),
                Rule("state", true, "v4.state_button"),
                Rule("lead", false, "v4.icon"),
                Rule("value", false, "v4.text"),
                Rule("spacer", false, "v4.spacer"),
            },
            [TemplateActionTile] = new[]
            {
                Rule("action", true, "v4.button", "v4.state_button"),
                Rule("badge", false, "v4.icon"),
                Rule("label", false, "v4.text"),
                Rule("spacer", false, "v4.spacer"),
            },
            [TemplateSplitTile] = new[]
            {
                Rule("action", true, "v4.split_state_button"),
                Rule("badge", false, "v4.icon"),
                Rule("label", false, "v4.text"),
                Rule("spacer", false, "v4.spacer"),
            },
            [TemplateInfoRow] = new[]
            {
                Rule("lead", true, "v4.icon"),
                Rule("text", true, "v4.text"),
                Rule("action", false, "v4.button"),
                Rule("spacer", false, "v4.spacer"),
            },
        };

    public static V4LiveSnapshotView Build(V4SnapshotView? snapshot)
    {
        if (snapshot == null) return new V4LiveSnapshotView();

        IReadOnlyList<V4ProviderView> sourceProviders =
            snapshot.Providers ?? Array.Empty<V4ProviderView>();
        var providers = new List<V4LiveProviderView>(sourceProviders.Count);
        var seenProviderIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (V4ProviderView? provider in sourceProviders)
        {
            if (provider == null) continue;
            string providerId = provider.Id ?? "";
            if (!ProviderIdRegex.IsMatch(providerId) || !seenProviderIds.Add(providerId)) continue;
            if (!IsValidPlainText(provider.Title ?? "", 64)) continue;
            if (provider.Order < -1000 || provider.Order > 1000) continue;

            var groups = new List<V4LiveGroupView>();
            var seenGroupIds = new HashSet<string>(StringComparer.Ordinal);
            IReadOnlyList<V4GroupView> sourceGroups =
                provider.Groups ?? Array.Empty<V4GroupView>();
            foreach (V4GroupView? group in sourceGroups)
            {
                if (group == null) continue;
                string groupId = group.Id ?? "";
                if (!seenGroupIds.Add(groupId)) continue;
                try
                {
                    V4LiveGroupView? built = BuildGroup(group);
                    if (built != null) groups.Add(built);
                }
                catch
                {
                    // Fail closed: one bad group never takes down the page.
                }
            }
            providers.Add(new V4LiveProviderView
            {
                Id = providerId,
                Title = provider.Title ?? "",
                Online = provider.Online,
                Order = provider.Order,
                Groups = groups.AsReadOnly(),
            });
        }

        List<V4LiveProviderView> ordered = providers
            .OrderBy(p => p.Order)
            .ThenBy(p => string.IsNullOrWhiteSpace(p.Title) ? "" : p.Title,
                StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new V4LiveSnapshotView
        {
            Truncated = snapshot.Truncated,
            Providers = ordered.AsReadOnly(),
        };
    }

    /// <summary>
    /// Stable visual signature. It intentionally excludes seq/stateRev/tokens
    /// so polling only rebuilds the page when displayed data changes.
    /// </summary>
    public static string ComputeSignature(V4LiveSnapshotView? view) =>
        view == null ? "" : JsonSerializer.Serialize(view);

    /// <summary>
    /// v4 live controls win whenever the latest usable live snapshot has any
    /// provider. Otherwise legacy v2 remains the compatibility fallback.
    /// </summary>
    public static V4ControlGroupDisplay ChooseDisplay(
        bool hasLiveContent,
        bool hasAnyLiveSnapshot,
        bool hasLegacyContent,
        bool hasAnyLegacySnapshot)
    {
        if (hasLiveContent) return V4ControlGroupDisplay.Live;
        if (hasLegacyContent) return V4ControlGroupDisplay.Legacy;
        if (hasAnyLiveSnapshot || hasAnyLegacySnapshot) return V4ControlGroupDisplay.Empty;
        return V4ControlGroupDisplay.Error;
    }

    private static V4LiveGroupView? BuildGroup(V4GroupView? group)
    {
        if (group == null || string.IsNullOrEmpty(group.Template)) return null;
        if (!TemplateRules.TryGetValue(group.Template, out SlotRule[]? rules) || rules == null) return null;
        IReadOnlyList<V4ItemView> sourceItems =
            group.Items ?? Array.Empty<V4ItemView>();
        if (sourceItems.Count == 0 || sourceItems.Count > ControlV4Validator.MaxItemsPerGroup) return null;

        var bySlot = new Dictionary<string, V4ItemView>(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (V4ItemView? item in sourceItems)
        {
            if (item == null) return null;
            string id = item.Id ?? "";
            string slot = item.Slot ?? "";
            string kind = item.Kind ?? "";
            if (!ItemIdRegex.IsMatch(id) || !ids.Add(id)) return null;
            SlotRule? rule = rules.FirstOrDefault(r => r.Slot == slot);
            if (rule == null || Array.IndexOf(rule.Kinds, kind) < 0) return null;
            if (!bySlot.TryAdd(slot, item)) return null;
        }
        foreach (SlotRule rule in rules)
        {
            if (rule.Required && !bySlot.ContainsKey(rule.Slot)) return null;
        }
        if (!IsGroupSchemaValid(group)) return null;

        var builtItems = new List<V4LiveItemView>(sourceItems.Count);
        foreach (V4ItemView item in sourceItems)
        {
            V4LiveItemView? built = BuildItem(item);
            if (built == null) return null;
            builtItems.Add(built);
        }
        return new V4LiveGroupView
        {
            Id = group.Id ?? "",
            Title = group.Title ?? "",
            Template = group.Template,
            Items = builtItems.AsReadOnly(),
        };
    }

    /// <summary>
    /// Projects a DTO group through the same fail-closed slot, schema and item
    /// rules used for live snapshots. Used by the unified draft preview after
    /// the draft envelope has passed the authoritative group validator.
    /// </summary>
    internal static V4LiveGroupView? BuildGroupForPreview(V4GroupView group)
    {
        try
        {
            return BuildGroup(group);
        }
        catch
        {
            return null;
        }
    }

    private static V4LiveItemView? BuildItem(V4ItemView? item)
    {
        if (item == null) return null;
        string kind = item.Kind ?? "";
        V4PropsView props = item.Props ?? new V4PropsView();
        double spacerWidth = 0;
        bool spacerGrow = false;
        bool checkedNow = props.Checked == true;
        double? sliderValue = null;
        string sliderText = "";

        if (kind == "v4.spacer")
        {
            double width = props.EffectiveWidth;
            bool grow = props.EffectiveGrow;
            if (!double.IsFinite(width) || width < 0 || width > 480) return null;
            if (!grow && width <= 0) return null;
            spacerWidth = width;
            spacerGrow = grow;
        }
        else if (kind == "v4.slider")
        {
            if (props.Min is not double min || props.Max is not double max ||
                props.Step is not double step || props.Value is not double value)
            {
                return null;
            }
            if (!IsBoundedFinite(min) || !IsBoundedFinite(max) ||
                !IsBoundedFinite(step) || !IsBoundedFinite(value))
            {
                return null;
            }
            if (!(min < max) || step <= 0 || value < min || value > max) return null;
            double ratio = (value - min) / step;
            if (!double.IsFinite(ratio) || Math.Abs(ratio - Math.Round(ratio)) > 1e-9) return null;
            sliderValue = value;
            sliderText = FormatNumber(value) + (props.Unit ?? "");
        }

        if (item.Pending != null)
        {
            V4PendingView pending = item.Pending;
            if (!double.IsFinite(pending.Deadline) ||
                !OpIdRegex.IsMatch(pending.OpId ?? ""))
            {
                return null;
            }
            if (pending.Type == "commit")
            {
                if (kind != "v4.slider" || pending.DesiredValue is not double desired ||
                    !double.IsFinite(desired) || pending.DesiredToggle is not null)
                {
                    return null;
                }
                if (props.Min is not double min || props.Max is not double max ||
                    props.Step is not double step || desired < min || desired > max || step <= 0)
                {
                    return null;
                }
                double pendingRatio = (desired - min) / step;
                if (!double.IsFinite(pendingRatio) ||
                    Math.Abs(pendingRatio - Math.Round(pendingRatio)) > 1e-9)
                {
                    return null;
                }
            }
            else if (pending.Type == "toggle")
            {
                if (kind is not ("v4.state_button" or "v4.split_state_button" or "v4.slider_trailing_button"))
                    return null;
                if (kind == "v4.slider_trailing_button" && props.Mode != "toggle") return null;
                if (pending.DesiredToggle is not bool || pending.DesiredValue is not null) return null;
            }
            else
            {
                return null;
            }
        }

        return new V4LiveItemView
        {
            Id = item.Id ?? "",
            Slot = item.Slot ?? "",
            Kind = kind,
            Props = props,
            Visible = props.EffectiveVisible,
            HasPending = item.Pending != null,
            Pending = item.Pending,
            AuthoritativeChecked = checkedNow,
            AuthoritativeSliderValue = sliderValue,
            AuthoritativeSliderText = sliderText,
            SpacerWidth = spacerWidth,
            SpacerGrow = spacerGrow,
        };
    }

    /// <summary>
    /// Re-runs the authoritative group/props validator on the DTO projection.
    /// Pending is outside the group schema and is checked separately by
    /// <see cref="BuildItem"/>; every other field is validated by the same
    /// closure rules used by the snapshot parser.
    /// </summary>
    private static bool IsGroupSchemaValid(V4GroupView group)
    {
        try
        {
            byte[] raw = SerializeGroupForValidation(group);
            _ = ControlV4Validator.ValidateGroup(raw);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte[] SerializeGroupForValidation(V4GroupView group)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", group.Id ?? "");
            writer.WriteString("title", group.Title ?? "");
            writer.WriteString("template", group.Template ?? "");
            writer.WriteStartArray("items");
            foreach (V4ItemView? item in group.Items ?? Array.Empty<V4ItemView>())
            {
                if (item == null)
                {
                    writer.WriteNullValue();
                    continue;
                }
                writer.WriteStartObject();
                writer.WriteString("id", item.Id ?? "");
                writer.WriteString("slot", item.Slot ?? "");
                writer.WriteString("kind", item.Kind ?? "");
                writer.WriteNumber("stateRev", item.StateRev);
                if (item.AckOpId != null) writer.WriteString("ackOpId", item.AckOpId);
                writer.WritePropertyName("props");
                WriteProps(writer, item.Props ?? new V4PropsView());
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void WriteProps(Utf8JsonWriter writer, V4PropsView props)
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
        if (props.Min is double min) writer.WriteNumber("min", min);
        if (props.Max is double max) writer.WriteNumber("max", max);
        if (props.Step is double step) writer.WriteNumber("step", step);
        if (props.Value is double value) writer.WriteNumber("value", value);
        if (props.Unit != null) writer.WriteString("unit", props.Unit);
        if (props.ShowValue is bool showValue) writer.WriteBoolean("showValue", showValue);
        if (props.Mode != null) writer.WriteString("mode", props.Mode);
        if (props.Width is double width) writer.WriteNumber("width", width);
        if (props.Grow is bool grow) writer.WriteBoolean("grow", grow);
        writer.WriteEndObject();
    }

    private static bool IsValidPlainText(string value, int limit)
    {
        int scalars = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsHighSurrogate(ch) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
                scalars++;
                continue;
            }
            if (char.IsSurrogate(ch)) return false;
            int cp = ch;
            if (IsBidi(cp)) return false;
            if (cp < 0x20) return false;
            if ((cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029) return false;
            scalars++;
            if (scalars > limit) return false;
        }
        return scalars <= limit;
    }

    private static bool IsBidi(int cp) =>
        cp == 0x061C ||
        cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);

    private static bool IsBoundedFinite(double value) =>
        double.IsFinite(value) && Math.Abs(value) <= ControlV4Validator.MaxAbsNumber;

    private static string FormatNumber(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.000001
            ? ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);
}
