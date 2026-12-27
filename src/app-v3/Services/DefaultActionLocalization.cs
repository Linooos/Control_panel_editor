using WinControlBar.App.Models;

namespace WinControlBar.App.Services;

/// <summary>
/// Keeps factory-shipped custom action titles in sync with the selected UI
/// language without overwriting titles the user has edited. Deliberately free
/// of WinUI dependencies so it can be linked into the console test project.
/// </summary>
public static class DefaultActionLocalization
{
    // Stable keys shared with the built-in Hook targets and the factory ids of
    // AppConfig.CreateDefaultCustomActions().
    private static readonly string[] Keys = { "screenshot", "lock", "screenoff", "taskmgr" };

    public static IReadOnlyList<string> BuiltinActionKeys => Keys;

    public static bool IsBuiltinKey(string? key) => CanonicalKey(key) != null;

    private static string? CanonicalKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        for (int i = 0; i < Keys.Length; i++)
        {
            if (string.Equals(Keys[i], key, StringComparison.OrdinalIgnoreCase)) return Keys[i];
        }
        return null;
    }

    /// <summary>
    /// Canonical built-in key when the action is a built-in action pointing at
    /// one of the four factory targets; otherwise null.
    /// </summary>
    public static string? TryGetBuiltinKey(CustomActionItem? action)
    {
        if (action == null || !string.Equals(action.ActionType, "builtin", StringComparison.OrdinalIgnoreCase))
            return null;
        return CanonicalKey(action.Target);
    }

    public static bool IsKnownDefaultTitle(string? builtinKey, string? title)
    {
        string? key = CanonicalKey(builtinKey);
        if (key == null || string.IsNullOrEmpty(title)) return false;
        return string.Equals(title, Loc.DefaultActionTitle(key, Loc.ZhCn), StringComparison.Ordinal)
            || string.Equals(title, Loc.DefaultActionTitle(key, Loc.EnUs), StringComparison.Ordinal);
    }

    // Returns the built-in key while the action is still an untouched factory
    // default; null means the title belongs to the user.
    private static string? ResolveDefaultKey(CustomActionItem action)
    {
        string? builtin = TryGetBuiltinKey(action);
        if (builtin == null) return null;

        string? tracked = CanonicalKey(action.DefaultTitleKey);
        if (tracked != null)
        {
            // Explicitly tracked defaults (new configs). If the action no longer
            // targets the same built-in action, or its title was customized
            // outside the editor, the marker is no longer trustworthy.
            if (!string.Equals(tracked, builtin, StringComparison.Ordinal)) return null;
            return IsKnownDefaultTitle(builtin, action.Title) ? builtin : null;
        }

        // Legacy factory defaults (written before defaultTitleKey existed) are
        // recognized by their stable factory id + target + known default title.
        // Re-added or renamed actions have a different id/title and are kept.
        if (string.Equals(action.Id, builtin, StringComparison.OrdinalIgnoreCase)
            && string.Equals(action.Target, builtin, StringComparison.OrdinalIgnoreCase)
            && IsKnownDefaultTitle(builtin, action.Title))
        {
            return builtin;
        }
        return null;
    }

    /// <summary>
    /// Rewrites untouched built-in default titles to <paramref name="language"/>
    /// (default: current UI language). Actions whose title was customized are
    /// left untouched. Returns true when anything in the list changed, including
    /// writing the defaultTitleKey marker onto legacy factory defaults.
    /// </summary>
    public static bool LocalizeDefaultActions(IList<CustomActionItem>? actions, string? language = null)
    {
        if (actions == null) return false;
        string targetLanguage = Loc.NormalizeLanguage(language ?? Loc.CurrentLanguage);
        bool changed = false;
        foreach (var action in actions)
        {
            if (action == null) continue;
            string? key = ResolveDefaultKey(action);
            if (key == null)
            {
                if (action.DefaultTitleKey != null)
                {
                    action.DefaultTitleKey = null;
                    changed = true;
                }
                continue;
            }

            string title = Loc.DefaultActionTitle(key, targetLanguage);
            if (!string.Equals(action.Title, title, StringComparison.Ordinal))
            {
                action.Title = title;
                changed = true;
            }
            if (!string.Equals(action.DefaultTitleKey, key, StringComparison.Ordinal))
            {
                action.DefaultTitleKey = key;
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>
    /// Applies a user's edit from the Custom Actions dialog. The default-title
    /// marker survives only while the action still matches the same built-in
    /// default and the title text was not changed; any custom title, target or
    /// action type makes the title sticky for later language switches.
    /// </summary>
    public static void ApplyUserEdit(CustomActionItem action, string newTitle, string newActionType, string newTarget)
    {
        string? wasDefaultKey = ResolveDefaultKey(action);
        bool titleUnchanged = string.Equals(newTitle, action.Title, StringComparison.Ordinal);
        action.Title = newTitle;
        action.ActionType = newActionType;
        action.Target = newTarget;
        string? builtinAfter = TryGetBuiltinKey(action);
        bool stillDefault = wasDefaultKey != null
            && string.Equals(wasDefaultKey, builtinAfter, StringComparison.Ordinal)
            && titleUnchanged
            && IsKnownDefaultTitle(builtinAfter, newTitle);
        action.DefaultTitleKey = stillDefault ? wasDefaultKey : null;
    }
}
