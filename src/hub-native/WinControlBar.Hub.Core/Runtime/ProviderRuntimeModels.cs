using System.Globalization;
using System.Text.RegularExpressions;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>Supervisor state for one App-managed external Provider process.</summary>
public enum ProviderRuntimeState
{
    Stopped,
    Starting,
    Online,
    Restarting,
    Failed,
    NeedsApproval,
}

public static class ProviderRuntimeStates
{
    public static string ToWire(ProviderRuntimeState state) => state switch
    {
        ProviderRuntimeState.Stopped => "stopped",
        ProviderRuntimeState.Starting => "starting",
        ProviderRuntimeState.Online => "online",
        ProviderRuntimeState.Restarting => "restarting",
        ProviderRuntimeState.Failed => "failed",
        ProviderRuntimeState.NeedsApproval => "needs_approval",
        _ => "stopped",
    };
}

/// <summary>
/// Fixed, token-free and path-free runtime error codes surfaced through
/// <c>/control/v1/provider-runtime</c> and bounded supervisor logs. These
/// values are part of the API contract; never put paths, arguments, exception
/// messages or credentials here.
/// </summary>
public static class ProviderRuntimeErrorCodes
{
    public const string ExecutableMissing = "executable_missing";
    public const string ExecutableNotFile = "executable_not_file";
    public const string ExecutableUnreadable = "executable_unreadable";
    public const string ExecutableHashMismatch = "executable_hash_mismatch";
    public const string StartupTimeout = "startup_timeout";
    public const string ProcessExited = "process_exited";
    public const string LeaseLost = "lease_lost";
    public const string SpawnFailed = "spawn_failed";
}

/// <summary>Persisted enabled startup configuration for one managed Provider.</summary>
public sealed record ProviderRuntimeConfig(
    string ProviderId,
    string Program,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    string? Version,
    string Sha256,
    double UpdatedAt);

/// <summary>Validated <c>PUT /control/v1/providers/{id}/runtime</c> request.</summary>
public sealed record ProviderRuntimePut(
    string ProviderId,
    string Program,
    IReadOnlyList<string> Arguments,
    string? WorkingDirectory,
    string? Version,
    string Sha256);

/// <summary>Non-sensitive per-provider status returned to the App control API.</summary>
public sealed record ProviderRuntimeStatus(
    string ProviderId,
    string Program,
    string? Version,
    ProviderRuntimeState State,
    int Attempt,
    int MaxAttempts,
    string? LastError,
    double UpdatedAt);

/// <summary>Supervisor timing constants; overridable in pure unit tests.</summary>
public sealed record ProviderRuntimeTiming
{
    public const int DefaultMaxAttempts = 3;
    public static readonly TimeSpan DefaultStartupTimeout = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan DefaultHealthyReset = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultFirstBackoff = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultSecondBackoff = TimeSpan.FromSeconds(2);

    public int MaxAttempts { get; init; } = DefaultMaxAttempts;
    public TimeSpan StartupTimeout { get; init; } = DefaultStartupTimeout;
    public TimeSpan HealthyReset { get; init; } = DefaultHealthyReset;
    public TimeSpan FirstBackoff { get; init; } = DefaultFirstBackoff;
    public TimeSpan SecondBackoff { get; init; } = DefaultSecondBackoff;

    public static ProviderRuntimeTiming Default { get; } = new();
}

/// <summary>Shared closed-set limits and path/text rules for Provider runtime config.</summary>
public static class ProviderRuntimeRules
{
    public const int MaxConfigs = 64;
    public const int MaxArguments = 32;
    public const int MaxArgumentChars = 256;
    public const int MaxProgramChars = 4096;
    public const int MaxWorkingDirectoryChars = 4096;
    public const int MaxVersionChars = 64;
    public const int Sha256HexLength = 64;
    public const string RuntimeFileName = "provider-runtime.json";
    public const string HubFileArgument = "--hub-file";

    private static readonly Regex ProviderIdPattern =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsValidProviderId(string? providerId) =>
        !string.IsNullOrEmpty(providerId) && ProviderIdPattern.IsMatch(providerId);

    public static bool IsLowerHexSha256(string? value)
    {
        if (value is null || value.Length != Sha256HexLength) return false;
        foreach (char ch in value)
        {
            bool ok = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
            if (!ok) return false;
        }
        return true;
    }

    public static bool HasNulCrLf(string value)
    {
        foreach (char ch in value)
        {
            if (ch == '\0' || ch == '\r' || ch == '\n') return true;
        }
        return false;
    }

    public static bool HasControlChars(string value)
    {
        foreach (char ch in value)
        {
            if (ch < 0x20 || ch == 0x7f) return true;
        }
        return false;
    }

    public static bool TryNormalizeProgramPath(string? raw, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrEmpty(raw) || raw.Length > MaxProgramChars) return false;
        if (HasControlChars(raw)) return false;
        if (!Path.IsPathFullyQualified(raw)) return false;
        try
        {
            string full = Path.GetFullPath(raw);
            if (HasControlChars(full)) return false;
            if (string.IsNullOrEmpty(Path.GetFileName(full))) return false;
            normalized = full;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryNormalizeWorkingDirectory(string? raw, out string? normalized)
    {
        normalized = null;
        if (raw is null) return true;
        if (raw.Length == 0 || raw.Length > MaxWorkingDirectoryChars) return false;
        if (HasControlChars(raw)) return false;
        if (!Path.IsPathFullyQualified(raw)) return false;
        try
        {
            string full = Path.GetFullPath(raw);
            if (HasControlChars(full)) return false;
            normalized = full;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryValidateVersion(string? raw, out string? normalized)
    {
        normalized = null;
        if (raw is null) return true;
        if (raw.Length == 0 || raw.Length > MaxVersionChars) return false;
        if (HasControlChars(raw)) return false;
        normalized = raw;
        return true;
    }

    public static bool TryValidateArguments(IReadOnlyList<string>? raw, out IReadOnlyList<string> normalized)
    {
        normalized = Array.Empty<string>();
        var result = new List<string>(raw?.Count ?? 0);
        if (raw is not null)
        {
            if (raw.Count > MaxArguments) return false;
            foreach (string? argument in raw)
            {
                if (argument is null) return false;
                if (argument.Length > MaxArgumentChars) return false;
                if (HasNulCrLf(argument)) return false;
                if (string.Equals(argument, HubFileArgument, StringComparison.Ordinal) ||
                    argument.StartsWith(HubFileArgument + "=", StringComparison.Ordinal))
                {
                    return false;
                }
                result.Add(argument);
            }
        }
        normalized = result.AsReadOnly();
        return true;
    }

    public static double UnixSeconds(DateTimeOffset now) =>
        now.ToUnixTimeMilliseconds() / 1000.0;

    public static bool IsFiniteNonNegative(double value) =>
        double.IsFinite(value) && value >= 0;
}

/// <summary>
/// Narrow view of the v4 runtime used by the supervisor: lease-based online
/// state, a liveness counter that advances on register/online affirmations,
/// lease revocation for Hub-owned processes, and the failure-hiding projection.
/// </summary>
public interface IProviderRuntimeBoundary
{
    IReadOnlyList<V4ProviderStatus> GetProviderStatuses();
    void SetProviderHidden(string providerId, bool hidden);
    void RevokeProviderLease(string providerId);
}

/// <summary>Management control surface used by <c>ControlApiService</c>.</summary>
public interface IProviderRuntimeControl
{
    IReadOnlyList<ProviderRuntimeStatus> ListRuntime();
    ProviderRuntimeStatus GetRuntime(string providerId);
    ProviderRuntimeStatus PutRuntime(ProviderRuntimePut request);
    ProviderRuntimeStatus RetryRuntime(string providerId);
    void DeleteRuntime(string providerId);
}
