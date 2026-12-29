using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Views;

/// <summary>Where one preview entry comes from.</summary>
public enum ControlPreviewSource
{
    Published,
    ReviewDraft
}

/// <summary>The closed set of control templates the read-only preview knows how to draw.</summary>
public enum ControlPreviewTemplateKind
{
    Unsupported = 0,
    SliderRow,
    SliderWithState,
    ActionTile,
    SplitTile,
    InfoRow
}

/// <summary>UI-agnostic template catalog shared by published and draft previews.</summary>
public static class ControlPreviewTemplates
{
    public const string SliderRowId = "v4.slider_row";
    public const string SliderWithStateId = "v4.slider_with_state";
    public const string ActionTileId = "v4.action_tile";
    public const string SplitTileId = "v4.split_tile";
    public const string InfoRowId = "v4.info_row";

    // Fixed template frame heights shared with the Hook/Control Center layout
    // contract. Heights are presentation constants and never travel in draft
    // envelopes or snapshot payloads.
    public const double SliderRowHeight = 42;
    public const double SliderWithStateHeight = 42;
    public const double InfoRowHeight = 60;
    public const double ActionTileHeight = 48;
    public const double SplitTileHeight = 48;

    public static double TemplateFrameHeight(ControlPreviewTemplateKind kind) => kind switch
    {
        ControlPreviewTemplateKind.SliderRow => SliderRowHeight,
        ControlPreviewTemplateKind.SliderWithState => SliderWithStateHeight,
        ControlPreviewTemplateKind.InfoRow => InfoRowHeight,
        ControlPreviewTemplateKind.ActionTile => ActionTileHeight,
        ControlPreviewTemplateKind.SplitTile => SplitTileHeight,
        _ => 0,
    };

    public static ControlPreviewTemplateKind Classify(string? template) => template switch
    {
        SliderRowId => ControlPreviewTemplateKind.SliderRow,
        SliderWithStateId => ControlPreviewTemplateKind.SliderWithState,
        ActionTileId => ControlPreviewTemplateKind.ActionTile,
        SplitTileId => ControlPreviewTemplateKind.SplitTile,
        InfoRowId => ControlPreviewTemplateKind.InfoRow,
        _ => ControlPreviewTemplateKind.Unsupported,
    };

    /// <summary>Localization key for the user-facing template type name.</summary>
    public static string LocalizationKey(ControlPreviewTemplateKind kind) => kind switch
    {
        ControlPreviewTemplateKind.SliderRow => "cg_tpl_slider_row",
        ControlPreviewTemplateKind.SliderWithState => "cg_tpl_slider_with_state",
        ControlPreviewTemplateKind.ActionTile => "cg_tpl_action_tile",
        ControlPreviewTemplateKind.SplitTile => "cg_tpl_split_tile",
        ControlPreviewTemplateKind.InfoRow => "cg_tpl_info_row",
        _ => "cg_tpl_unknown",
    };

    /// <summary>Original template id, only for the closed known set; empty otherwise.</summary>
    public static string TemplateId(ControlPreviewTemplateKind kind) => kind switch
    {
        ControlPreviewTemplateKind.SliderRow => SliderRowId,
        ControlPreviewTemplateKind.SliderWithState => SliderWithStateId,
        ControlPreviewTemplateKind.ActionTile => ActionTileId,
        ControlPreviewTemplateKind.SplitTile => SplitTileId,
        ControlPreviewTemplateKind.InfoRow => InfoRowId,
        _ => "",
    };
}

/// <summary>
/// Shared, already-validated description of one control group to preview.
/// Items only ever come from V4LiveViewBuilder's fail-closed projection; a
/// group that cannot be fully validated is marked not previewable and carries
/// no items at all, so no half-built control is ever shown.
/// </summary>
public sealed class ControlPreviewGroup
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public ControlPreviewTemplateKind TemplateKind { get; init; }
    public IReadOnlyList<V4LiveItemView> Items { get; init; } = Array.Empty<V4LiveItemView>();
    public bool Previewable { get; init; }

    public bool HasVisibleControls => Items.Any(item => item.Visible && !item.IsSpacer);
}

/// <summary>
/// One entry in the vertical preview list. Published groups and review drafts
/// share this shape and the same renderer; only the metadata differs.
/// </summary>
public sealed class ControlPreviewEntry
{
    public ControlPreviewSource Source { get; init; }
    public string ProviderId { get; init; } = "";
    public string ProviderTitle { get; init; } = "";
    public bool ProviderOnline { get; init; }
    public int ProviderOrder { get; init; }
    public string DraftStatus { get; init; } = "";
    public bool? DraftValidationOk { get; init; }
    public ControlPreviewGroup Group { get; init; } = new();

    public string GroupId => Group.Id;
    public string Title => Group.Title;
    public string Template => Group.Template;
    public ControlPreviewTemplateKind TemplateKind => Group.TemplateKind;
    public IReadOnlyList<V4LiveItemView> Items => Group.Items;
    public bool Previewable => Group.Previewable;

    /// <summary>
    /// True only for a stored review draft that is ready for review and was
    /// recorded as validation-ok. Published entries and drafts in any other
    /// state never get the approval action.
    /// </summary>
    public bool CanApproveAndDeploy =>
        ControlPreviewBuilder.IsApprovableDraft(Source, DraftStatus, DraftValidationOk);
}

/// <summary>
/// Pure display decisions used by the read-only renderer. Keeping them here
/// lets tests check authoritative/pending behavior without a XAML host.
/// </summary>
public enum ControlPreviewButtonTone
{
    Standard,
    Subtle,
    Accent,
    Danger,
    Checked
}

public static class ControlPreviewStyle
{
    /// <summary>
    /// Authoritative checked state only. Pending intent is deliberately not an
    /// argument: a waiting toggle never changes the drawn checked appearance.
    /// </summary>
    public static ControlPreviewButtonTone ResolveButtonTone(
        string? variant, bool isStateOrSplit, bool authoritativeChecked)
    {
        if (variant == "accent") return ControlPreviewButtonTone.Accent;
        if (variant == "danger") return ControlPreviewButtonTone.Danger;
        if (isStateOrSplit && authoritativeChecked) return ControlPreviewButtonTone.Checked;
        if (variant == "subtle") return ControlPreviewButtonTone.Subtle;
        return ControlPreviewButtonTone.Standard;
    }

    public static ControlPreviewButtonTone ResolveTrailingTone(string? mode, bool authoritativeChecked) =>
        mode == "toggle" && authoritativeChecked
            ? ControlPreviewButtonTone.Accent
            : ControlPreviewButtonTone.Subtle;

    /// <summary>Localization key for the static waiting marker, or empty when idle.</summary>
    public static string WaitingKey(bool hasPending, bool isBusy)
    {
        if (hasPending) return "cg_v4_pending";
        if (isBusy) return "cg_v4_busy";
        return "";
    }

    /// <summary>0..1 position of the slider thumb from the authoritative value.</summary>
    public static double SliderRatio(double min, double max, double value)
    {
        if (!double.IsFinite(min) || !double.IsFinite(max) || !double.IsFinite(value) || !(max > min))
            return 0.0;
        double ratio = (value - min) / (max - min);
        if (!double.IsFinite(ratio)) return 0.0;
        return Math.Clamp(ratio, 0.0, 1.0);
    }
}

/// <summary>
/// Converts live groups and stored review drafts into the shared preview
/// entry model. Drafts are re-serialized and passed through the authoritative
/// ControlV4Validator before any item is mapped; invalid drafts fail closed
/// into a non-previewable entry instead of exposing partial content.
/// </summary>
internal static class ControlPreviewBuilder
{
    private static readonly Regex IdRegex = new(@"\A[a-z][a-z0-9_.-]{0,47}\z", RegexOptions.CultureInvariant);

    public static bool IsApprovableDraft(
        ControlPreviewSource source, string? status, bool? validationOk) =>
        source == ControlPreviewSource.ReviewDraft &&
        string.Equals(status, ControlDraftStatus.ReadyForReview, StringComparison.Ordinal) &&
        validationOk == true;

    public static ControlPreviewEntry FromPublished(V4LiveProviderView provider, V4LiveGroupView group)
    {
        ControlPreviewTemplateKind kind = ControlPreviewTemplates.Classify(group.Template);
        return new ControlPreviewEntry
        {
            Source = ControlPreviewSource.Published,
            ProviderId = provider.Id,
            ProviderTitle = provider.Title,
            ProviderOnline = provider.Online,
            ProviderOrder = provider.Order,
            DraftStatus = "",
            DraftValidationOk = null,
            Group = new ControlPreviewGroup
            {
                Id = group.Id,
                Title = group.Title,
                Template = group.Template,
                TemplateKind = kind,
                Items = group.Items,
                Previewable = group.Items.Count > 0 &&
                    kind != ControlPreviewTemplateKind.Unsupported,
            },
        };
    }

    public static IReadOnlyList<ControlPreviewEntry> FromLive(V4LiveSnapshotView? live)
    {
        if (live == null) return Array.Empty<ControlPreviewEntry>();
        var entries = new List<ControlPreviewEntry>();
        foreach (V4LiveProviderView provider in live.Providers)
        {
            foreach (V4LiveGroupView group in provider.Groups)
                entries.Add(FromPublished(provider, group));
        }
        return entries.AsReadOnly();
    }

    public static IReadOnlyList<ControlPreviewEntry> FromDrafts(IReadOnlyList<ControlDraftPreviewItem>? drafts)
    {
        if (drafts == null || drafts.Count == 0) return Array.Empty<ControlPreviewEntry>();
        var entries = new List<ControlPreviewEntry>(drafts.Count);
        foreach (ControlDraftPreviewItem draft in drafts)
            entries.Add(FromDraft(draft));
        return entries.AsReadOnly();
    }

    public static ControlPreviewEntry FromDraft(ControlDraftPreviewItem? draft)
    {
        string rawId = draft?.Id ?? "";
        string rawTitle = draft?.Title ?? "";
        string rawTemplate = draft?.Template ?? "";
        string status = draft?.Status ?? "";
        bool? validationOk = draft?.ValidationOk;

        ControlPreviewTemplateKind kind = ControlPreviewTemplates.Classify(rawTemplate);
        bool idValid = IdRegex.IsMatch(rawId);
        bool titleValid = !string.IsNullOrWhiteSpace(rawTitle) && IsValidPlainText(rawTitle, 64);
        string safeId = idValid ? rawId : "";
        string safeTitle = titleValid ? rawTitle : "";
        string safeTemplate = kind == ControlPreviewTemplateKind.Unsupported ? "" : rawTemplate;

        V4LiveGroupView? built = null;
        if (draft != null && idValid && titleValid &&
            kind != ControlPreviewTemplateKind.Unsupported && validationOk != false)
        {
            try
            {
                byte[] groupBytes = SerializeDraftGroupForValidation(draft);
                ControlGroupV4 validated = ControlV4Validator.ValidateGroup(groupBytes);
                if (string.Equals(validated.Id, rawId, StringComparison.Ordinal) &&
                    string.Equals(validated.Title, rawTitle, StringComparison.Ordinal) &&
                    string.Equals(validated.Template, rawTemplate, StringComparison.Ordinal))
                {
                    V4GroupView dto = ToViewGroup(validated);
                    built = V4LiveViewBuilder.BuildGroupForPreview(dto);
                }
            }
            catch
            {
                built = null;
            }
        }

        bool previewable = built != null && validationOk != false && built.Items.Count > 0;
        return new ControlPreviewEntry
        {
            Source = ControlPreviewSource.ReviewDraft,
            ProviderId = "",
            ProviderTitle = "",
            ProviderOnline = true,
            ProviderOrder = 0,
            DraftStatus = status,
            DraftValidationOk = validationOk,
            Group = new ControlPreviewGroup
            {
                Id = safeId,
                Title = safeTitle,
                Template = safeTemplate,
                TemplateKind = kind,
                Items = previewable ? built!.Items : Array.Empty<V4LiveItemView>(),
                Previewable = previewable,
            },
        };
    }

    /// <summary>
    /// Rebuilds the closed group document from a draft envelope using strict
    /// UTF-8 JSON writing. The authoritative validator is the only judge of
    /// ids, titles, templates, slots, kinds and props; anything it rejects is
    /// caught by the caller and rendered as unavailable, never partially.
    /// </summary>
    private static byte[] SerializeDraftGroupForValidation(ControlDraftPreviewItem draft)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", draft.Id ?? "");
            writer.WriteString("title", draft.Title ?? "");
            writer.WriteString("template", draft.Template ?? "");
            writer.WriteStartArray("items");
            foreach (ControlDraftItem? item in draft.Items ?? Array.Empty<ControlDraftItem>())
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
                writer.WriteNumber("stateRev", 0);
                writer.WritePropertyName("props");
                WriteProps(writer, item.Props ?? new ControlPropsV4());
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void WriteProps(Utf8JsonWriter writer, ControlPropsV4 props)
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

    private static V4GroupView ToViewGroup(ControlGroupV4 group)
    {
        var items = new List<V4ItemView>(group.Items.Count);
        foreach (ControlItemV4 item in group.Items)
        {
            items.Add(new V4ItemView
            {
                Id = item.Id,
                Slot = item.Slot,
                Kind = item.Kind,
                StateRev = item.StateRev,
                AckOpId = item.AckOpId,
                Props = ToViewProps(item.Props),
                Pending = null,
            });
        }
        return new V4GroupView
        {
            Id = group.Id,
            Title = group.Title,
            Template = group.Template,
            Items = items.AsReadOnly(),
        };
    }

    private static V4PropsView ToViewProps(ControlPropsV4 props) => new()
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
                if (scalars > limit) return false;
                continue;
            }
            if (char.IsSurrogate(ch)) return false;
            int cp = ch;
            if (cp < 0x20) return false;
            if ((cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029) return false;
            if (IsBidi(cp)) return false;
            scalars++;
            if (scalars > limit) return false;
        }
        return scalars > 0 && scalars <= limit;
    }

    private static bool IsBidi(int cp) =>
        cp == 0x061C ||
        cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);
}

/// <summary>
/// Pure mapping/bounds helpers for the deployed-controls management UI.
/// Keeps provider matching, rollback history limits and timestamp formatting
/// out of the WinUI code-behind and directly unit-testable without XAML.
/// </summary>
public static class DeploymentManagement
{
    /// <summary>Hub keeps at most 32 revisions per slot (current + 31 older).</summary>
    public const int MaxHistoryProbe = 31;

    /// <summary>
    /// Maps one live provider to its active deployment. Hub binds a provider to
    /// at most one active deployment. If a stale list somehow contains several
    /// candidates for the same provider, only an unambiguous unique group-id
    /// match is accepted; otherwise no management action is offered.
    /// </summary>
    public static HubDeploymentRecord? FindForProvider(
        IReadOnlyList<HubDeploymentRecord>? records,
        string? providerId,
        IReadOnlyCollection<string>? groupIds = null)
    {
        if (records == null || records.Count == 0 || string.IsNullOrEmpty(providerId)) return null;
        var candidates = new List<HubDeploymentRecord>(2);
        foreach (HubDeploymentRecord record in records)
        {
            if (record == null || !record.IsActive) continue;
            if (!string.Equals(record.Blueprint.Provider.Id, providerId, StringComparison.Ordinal)) continue;
            candidates.Add(record);
        }
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0];
        if (groupIds == null || groupIds.Count == 0) return null;
        HubDeploymentRecord? unique = null;
        foreach (HubDeploymentRecord candidate in candidates)
        {
            bool match = false;
            foreach (ControlGroupV4 group in candidate.Blueprint.Groups)
            {
                if (group != null && groupIds.Contains(group.Id))
                {
                    match = true;
                    break;
                }
            }
            if (!match) continue;
            if (unique != null) return null;
            unique = candidate;
        }
        return unique;
    }

    public static HubDeploymentRecord? FindActiveById(
        IReadOnlyList<HubDeploymentRecord>? records, string? deploymentId)
    {
        if (records == null || string.IsNullOrEmpty(deploymentId)) return null;
        foreach (HubDeploymentRecord record in records)
        {
            if (record != null && record.IsActive &&
                string.Equals(record.DeploymentId, deploymentId, StringComparison.Ordinal))
                return record;
        }
        return null;
    }

    public static bool CanRollback(HubDeploymentRecord? record) =>
        record != null && record.IsActive && record.Revision > 1;

    /// <summary>
    /// Older revisions to probe, newest first, bounded to the Hub retention
    /// window (current-1 down to current-31, never below 1).
    /// </summary>
    public static IReadOnlyList<long> HistoryCandidateRevisions(long currentRevision)
    {
        if (currentRevision <= 1) return Array.Empty<long>();
        long lowest = currentRevision - MaxHistoryProbe;
        if (lowest < 1) lowest = 1;
        int count = (int)Math.Min((long)MaxHistoryProbe, currentRevision - 1);
        var revisions = new List<long>(count);
        for (long revision = currentRevision - 1; revision >= lowest; revision--)
            revisions.Add(revision);
        return revisions.AsReadOnly();
    }

    /// <summary>Short local-time label for a retained revision; empty when unparseable.</summary>
    public static string FormatHistoryTime(string? approvedAt)
    {
        if (string.IsNullOrWhiteSpace(approvedAt)) return "";
        if (DateTimeOffset.TryParse(
                approvedAt,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset parsed))
        {
            return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        }
        return "";
    }
}
