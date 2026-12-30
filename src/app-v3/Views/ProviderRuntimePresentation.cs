using System.Globalization;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>Visual tone for a managed Provider runtime state (resolved to theme brushes by the renderer).</summary>
public enum ProviderRuntimeTone
{
    Secondary,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Pure, localized presentation helpers for Hub-managed Provider runtime
/// records. Unknown states and error codes fail closed to a neutral label and
/// never expose raw Hub fields, paths or exception text in the UI.
/// </summary>
public static class ProviderRuntimePresentation
{
    public static string StateText(HubProviderRuntimeRecord? record) => record?.State switch
    {
        "online" => Loc.T("cg_runtime_state_online"),
        "starting" => Loc.T("cg_runtime_state_starting"),
        "restarting" => string.Format(
            CultureInfo.CurrentCulture,
            Loc.T("cg_runtime_state_restarting_fmt"),
            Math.Max(0, record.Attempt),
            Math.Max(1, record.MaxAttempts)),
        "failed" => Loc.T("cg_runtime_state_failed"),
        "needs_approval" => Loc.T("cg_runtime_state_needs_approval"),
        "stopped" => Loc.T("cg_runtime_state_stopped"),
        _ => Loc.T("cg_runtime_state_unknown"),
    };

    public static string? ErrorText(string? lastError) => lastError switch
    {
        "executable_missing" => Loc.T("cg_runtime_err_executable_missing"),
        "executable_not_file" => Loc.T("cg_runtime_err_executable_not_file"),
        "executable_unreadable" => Loc.T("cg_runtime_err_executable_unreadable"),
        "executable_hash_mismatch" => Loc.T("cg_runtime_err_executable_hash_mismatch"),
        "startup_timeout" => Loc.T("cg_runtime_err_startup_timeout"),
        "process_exited" => Loc.T("cg_runtime_err_process_exited"),
        "lease_lost" => Loc.T("cg_runtime_err_lease_lost"),
        "spawn_failed" => Loc.T("cg_runtime_err_spawn_failed"),
        _ => null,
    };

    public static string StatusText(HubProviderRuntimeRecord? record)
    {
        if (record == null)
            return Loc.T("cg_runtime_state_unknown");
        string state = StateText(record);
        string? detail = ErrorText(record.LastError);
        return detail == null ? state : state + " · " + detail;
    }

    public static ProviderRuntimeTone Tone(HubProviderRuntimeRecord? record) => record?.State switch
    {
        "online" => ProviderRuntimeTone.Success,
        "failed" => ProviderRuntimeTone.Error,
        "needs_approval" or "starting" or "restarting" => ProviderRuntimeTone.Warning,
        _ => ProviderRuntimeTone.Secondary,
    };

    public static string Glyph(HubProviderRuntimeRecord? record) => record?.State switch
    {
        "online" => "\uE73E",
        "failed" => "\uE711",
        "needs_approval" => "\uE7BA",
        "starting" or "restarting" => "\uE895",
        _ => "\uE711",
    };

    public static bool CanRetry(HubProviderRuntimeRecord? record) =>
        record != null && record.Managed && string.Equals(record.State, "failed", StringComparison.Ordinal);
}
