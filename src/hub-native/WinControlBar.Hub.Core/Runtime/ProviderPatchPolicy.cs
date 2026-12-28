using System.Collections.Frozen;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Validation;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Pure policy for Provider authoritative patches. Blueprint identity, template,
/// layout and all static props are App-owned; a Provider may only change the
/// kind-specific runtime state fields listed here (plus the envelope fields
/// <c>stateRev</c> and optional <c>ackOpId</c>).
/// </summary>
public static class ProviderPatchPolicy
{
    private static readonly FrozenSet<string> EmptyState = FrozenSet<string>.Empty;

    private static readonly FrozenSet<string> ButtonState = Set("enabled", "status", "statusText", "errorCode");
    private static readonly FrozenSet<string> StateButtonState = Set(
        "enabled", "busy", "checked", "status", "statusText", "errorCode");
    private static readonly FrozenSet<string> SliderState = Set(
        "enabled", "busy", "value", "status", "statusText", "errorCode");
    private static readonly FrozenSet<string> SliderTrailingState = Set(
        "enabled", "checked", "status", "statusText", "errorCode");
    private static readonly FrozenSet<string> TextState = Set("text");

    private static readonly string[] AllPropNames =
    {
        "visible", "enabled", "busy", "automationName", "status", "statusText", "errorCode",
        "variant", "glyph", "label", "checked", "moreGlyph", "moreEnabled", "size", "tone",
        "text", "typography", "maxLines", "min", "max", "step", "value", "unit", "showValue",
        "mode", "width", "grow",
    };

    private static FrozenSet<string> Set(params string[] values) =>
        values.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> StateFieldsFor(string kind) => kind switch
    {
        "v4.button" => ButtonState,
        "v4.state_button" => StateButtonState,
        "v4.split_state_button" => StateButtonState,
        "v4.slider" => SliderState,
        "v4.slider_trailing_button" => SliderTrailingState,
        "v4.text" => TextState,
        "v4.icon" => EmptyState,
        "v4.spacer" => EmptyState,
        _ => EmptyState,
    };

    public static bool IsStateField(string kind, string field) =>
        StateFieldsFor(kind).Contains(field);

    public static bool IsStaticField(string kind, string field) =>
        !IsStateField(kind, field);

    /// <summary>
    /// Returns the first static prop whose presence or value differs between
    /// the deployed blueprint baseline and the proposed patch, or null when all
    /// static props are identical. Callers should already have validated the
    /// patch item with <see cref="ControlV4Validator"/> and checked slot/kind.
    /// </summary>
    public static string? FindStaticDifference(ControlItemV4 deployed, ControlItemV4 proposed)
    {
        ArgumentNullException.ThrowIfNull(deployed);
        ArgumentNullException.ThrowIfNull(proposed);
        if (!string.Equals(deployed.Kind, proposed.Kind, StringComparison.Ordinal))
            return "kind";

        foreach (string name in AllPropNames)
        {
            if (IsStateField(deployed.Kind, name))
                continue;
            if (!SameProp(deployed.Props, proposed.Props, name))
                return name;
        }
        return null;
    }

    /// <summary>Throws 422 <c>state_field_forbidden</c> for a changed static prop.</summary>
    public static void EnsureStaticFieldsUnchanged(ControlItemV4 deployed, ControlItemV4 proposed)
    {
        string? field = FindStaticDifference(deployed, proposed);
        if (field is not null)
        {
            throw new HubApiException(
                422,
                "state_field_forbidden",
                "Provider patch may not change static field '" + field + "'",
                "$.props." + field,
                new Dictionary<string, object?> { ["field"] = field });
        }
    }

    private static bool SameProp(ControlPropsV4 a, ControlPropsV4 b, string name) => name switch
    {
        "visible" => Same(a.Visible, b.Visible),
        "enabled" => Same(a.Enabled, b.Enabled),
        "busy" => Same(a.Busy, b.Busy),
        "automationName" => Same(a.AutomationName, b.AutomationName),
        "status" => Same(a.Status, b.Status),
        "statusText" => Same(a.StatusText, b.StatusText),
        "errorCode" => Same(a.ErrorCode, b.ErrorCode),
        "variant" => Same(a.Variant, b.Variant),
        "glyph" => Same(a.Glyph, b.Glyph),
        "label" => Same(a.Label, b.Label),
        "checked" => Same(a.Checked, b.Checked),
        "moreGlyph" => Same(a.MoreGlyph, b.MoreGlyph),
        "moreEnabled" => Same(a.MoreEnabled, b.MoreEnabled),
        "size" => Same(a.Size, b.Size),
        "tone" => Same(a.Tone, b.Tone),
        "text" => Same(a.Text, b.Text),
        "typography" => Same(a.Typography, b.Typography),
        "maxLines" => Same(a.MaxLines, b.MaxLines),
        "min" => Same(a.Min, b.Min),
        "max" => Same(a.Max, b.Max),
        "step" => Same(a.Step, b.Step),
        "value" => Same(a.Value, b.Value),
        "unit" => Same(a.Unit, b.Unit),
        "showValue" => Same(a.ShowValue, b.ShowValue),
        "mode" => Same(a.Mode, b.Mode),
        "width" => Same(a.Width, b.Width),
        "grow" => Same(a.Grow, b.Grow),
        _ => false,
    };

    private static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b);
}
