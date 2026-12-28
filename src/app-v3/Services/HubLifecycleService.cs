using System.Diagnostics;
using System.Text.Json;

namespace WinControlBar.App.Services;

/// <summary>User-facing lifecycle state of the native background Hub service.</summary>
public enum HubServiceState
{
    NotRunning,
    Starting,
    Running,
    LegacyUnsupported,
    VersionUnsupported,
    Unreachable,
}

/// <summary>Normalized Hook supervision state derived from the Hub status endpoint.</summary>
public enum HubHookUiState
{
    NotRunning,
    Disabled,
    WaitingForWindow,
    InjectedWaiting,
    Connected,
    MissingComponent,
    Failed,
    PausedByGuard,
}

public enum HubStartOutcome
{
    Started,
    AlreadyRunning,
    ExeMissing,
    LegacyRunning,
    VersionUnsupported,
    Failed,
    TimedOut,
}

/// <summary>
/// Token-free projection of the discovery file. Never carries credential values;
/// only whether a valid management token is present.
/// </summary>
public sealed record HubDiscoveryInfo(bool Exists, bool IsApi2, bool IsNative, bool HasManageToken, string Runtime)
{
    public static HubDiscoveryInfo Missing { get; } = new(false, false, false, false, "");
}

public static class HubDiscoveryProbe
{
    public const int MaxDiscoveryBytes = 64 * 1024;

    public static HubDiscoveryInfo Probe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return HubDiscoveryInfo.Missing;
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 0 || stream.Length > MaxDiscoveryBytes)
                return new HubDiscoveryInfo(true, false, false, false, "");
            byte[] bytes = new byte[stream.Length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read <= 0) break;
                offset += read;
            }
            using JsonDocument doc = JsonDocument.Parse(bytes.AsMemory(0, offset));
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new HubDiscoveryInfo(true, false, false, false, "");

            bool api2 = root.TryGetProperty("api", out JsonElement apiEl) &&
                        apiEl.ValueKind == JsonValueKind.Number &&
                        apiEl.TryGetInt32(out int api) && api == 2;
            string runtime = "";
            if (root.TryGetProperty("runtime", out JsonElement runtimeEl) &&
                runtimeEl.ValueKind == JsonValueKind.String)
            {
                runtime = runtimeEl.GetString() ?? "";
            }
            bool hasManageToken = root.TryGetProperty("manageToken", out JsonElement tokenEl) &&
                                  tokenEl.ValueKind == JsonValueKind.String &&
                                  IsLowerHex64(tokenEl.GetString());
            bool nativeRuntime = runtime is HubLifecycleRules.NativeRuntimeName or HubLifecycleRules.NativeStatusRuntime;
            bool isNative = api2 && hasManageToken && nativeRuntime;
            return new HubDiscoveryInfo(true, api2, isNative, hasManageToken, runtime);
        }
        catch
        {
            return new HubDiscoveryInfo(true, false, false, false, "");
        }
    }

    private static bool IsLowerHex64(string? value)
    {
        if (value == null || value.Length != 64) return false;
        foreach (char ch in value)
        {
            if (!((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f')))
                return false;
        }
        return true;
    }
}

public static class HubLifecycleRules
{
    public const string NativeRuntimeName = "wincontrolbar-hub-native";
    public const string NativeStatusRuntime = "csharp";
    public const string NativeStatusName = "wincontrolbar-hub-native";
    public const string BackgroundArgument = "--background";

    public const string HookErrorDllMissing = "hook_dll_missing";
    public const string HookErrorTargetNotFound = "target_not_found";
    public const string HookErrorInjectionFailed = "injection_failed";
    public const string HookErrorInjectionException = "injection_exception";
    public const string HookErrorExplorerGuard = "explorer_restart_guard";
    public const string HookErrorSupervisor = "supervisor_error";

    /// <summary>
    /// App-side injection is only kept as a compatibility fallback for a legacy
    /// (non-native) Hub discovery. A native Hub owns Hook supervision.
    /// </summary>
    public static bool ShouldUseLegacyInjector(HubDiscoveryInfo discovery) =>
        discovery.Exists && discovery.IsApi2 && !discovery.IsNative;

    public static HubServiceState MapServiceState(
        bool ok, HubStatusView? status, string? errorCode, HubDiscoveryInfo discovery)
    {
        _ = discovery;
        if (ok && status != null)
        {
            bool nativeStatus =
                string.Equals(status.Runtime, NativeStatusRuntime, StringComparison.Ordinal) &&
                status.RuntimeApiVersion == 1 &&
                string.Equals(status.Name, NativeStatusName, StringComparison.Ordinal);
            return nativeStatus ? HubServiceState.Running : HubServiceState.VersionUnsupported;
        }

        return errorCode switch
        {
            HubControlCodes.NoDiscovery => HubServiceState.NotRunning,
            HubControlCodes.ManageUnavailable => HubServiceState.LegacyUnsupported,
            HubControlCodes.InvalidDiscovery => HubServiceState.Unreachable,
            HubControlCodes.ConnectFailed => HubServiceState.Unreachable,
            HubControlCodes.Timeout => HubServiceState.Unreachable,
            HubControlCodes.RequestFailed => HubServiceState.Unreachable,
            HubControlCodes.UnexpectedStatus => HubServiceState.Unreachable,
            HubControlCodes.Disposed => HubServiceState.Unreachable,
            HubControlCodes.ResponseTooLarge => HubServiceState.Unreachable,
            HubControlCodes.InvalidResponse => HubServiceState.VersionUnsupported,
            HubControlCodes.Unauthorized => HubServiceState.VersionUnsupported,
            HubControlCodes.TokenRoleForbidden => HubServiceState.VersionUnsupported,
            _ => HubServiceState.Unreachable,
        };
    }

    public static bool CanStart(HubServiceState state, bool exeAvailable) =>
        exeAvailable && (state == HubServiceState.NotRunning || state == HubServiceState.Unreachable);

    public static bool CanUseHookActions(HubServiceState state, bool legacyInjectorActive) =>
        legacyInjectorActive || state == HubServiceState.Running;

    public static string ServiceStateCopyKey(HubServiceState state) => state switch
    {
        HubServiceState.Running => "hub_state_running",
        HubServiceState.Starting => "hub_state_starting",
        HubServiceState.LegacyUnsupported => "hub_state_legacy",
        HubServiceState.VersionUnsupported => "hub_state_unsupported",
        HubServiceState.Unreachable => "hub_state_unreachable",
        _ => "hub_state_not_running",
    };

    public static HubHookUiState MapHookState(HubHookStatus? hook, bool bridgeHookConnected)
    {
        if (hook == null) return HubHookUiState.NotRunning;
        if (!hook.Enabled) return HubHookUiState.Disabled;
        if (hook.Injected)
            return bridgeHookConnected ? HubHookUiState.Connected : HubHookUiState.InjectedWaiting;
        return hook.LastError switch
        {
            HookErrorDllMissing => HubHookUiState.MissingComponent,
            HookErrorExplorerGuard => HubHookUiState.PausedByGuard,
            HookErrorInjectionFailed => HubHookUiState.Failed,
            HookErrorInjectionException => HubHookUiState.Failed,
            HookErrorSupervisor => HubHookUiState.Failed,
            _ => HubHookUiState.WaitingForWindow,
        };
    }

    public static string HookStateCopyKey(HubHookUiState state) => state switch
    {
        HubHookUiState.Disabled => "eng_hub_disabled",
        HubHookUiState.WaitingForWindow => "eng_hub_waiting",
        HubHookUiState.InjectedWaiting => "eng_hub_injected_waiting",
        HubHookUiState.Connected => "eng_hub_connected",
        HubHookUiState.MissingComponent => "eng_hub_missing_component",
        HubHookUiState.Failed => "eng_hub_failed",
        HubHookUiState.PausedByGuard => "eng_hub_guard",
        _ => "eng_hub_not_running",
    };

    /// <summary>
    /// Ordered Hub executable candidates: shipped next to the app first, then a
    /// development-tree build output when running from a repository checkout.
    /// </summary>
    public static IReadOnlyList<string> BuildExecutableCandidates(string appBaseDir)
    {
        var candidates = new List<string>();
        void Add(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                string full = Path.GetFullPath(path);
                if (!candidates.Contains(full, StringComparer.OrdinalIgnoreCase))
                    candidates.Add(full);
            }
            catch
            {
                // Ignore malformed candidate paths; the remaining list still applies.
            }
        }

        Add(Path.Combine(appBaseDir, "native-hub", "WinControlBar.Hub.exe"));
        Add(Path.Combine(appBaseDir, "WinControlBar.Hub.exe"));

        try
        {
            DirectoryInfo? dir = new DirectoryInfo(Path.GetFullPath(appBaseDir));
            for (int depth = 0; dir != null && depth < 12; depth++, dir = dir.Parent)
            {
                string hubProject = Path.Combine(
                    dir.FullName, "src", "hub-native", "WinControlBar.Hub", "WinControlBar.Hub.csproj");
                if (!File.Exists(hubProject)) continue;
                string bin = Path.Combine(dir.FullName, "src", "hub-native", "WinControlBar.Hub", "bin");
                Add(Path.Combine(bin, "Release", "net10.0-windows", "WinControlBar.Hub.exe"));
                Add(Path.Combine(bin, "Debug", "net10.0-windows", "WinControlBar.Hub.exe"));
                Add(Path.Combine(bin, "x64", "Release", "net10.0-windows", "WinControlBar.Hub.exe"));
                Add(Path.Combine(dir.FullName, "dist", "native-hub", "WinControlBar.Hub.exe"));
                break;
            }
        }
        catch
        {
            // Repository probing is best effort only.
        }

        return candidates.AsReadOnly();
    }

    public static string? LocateExecutable(string appBaseDir)
    {
        foreach (string candidate in BuildExecutableCandidates(appBaseDir))
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Keep checking the remaining candidates.
            }
        }
        return null;
    }

    /// <summary>
    /// Builds the detached background Hub start info. Only the fixed
    /// <c>--background</c> switch is passed; no token, password, port or path is
    /// placed on the command line.
    /// </summary>
    public static ProcessStartInfo BuildStartInfo(string executablePath)
    {
        string full = Path.GetFullPath(executablePath);
        return new ProcessStartInfo
        {
            FileName = full,
            Arguments = BackgroundArgument,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(full) ?? "",
        };
    }

    public static AutostartCliResult ParseAutostartOutput(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
            return AutostartCliResult.Failure("autostart_invalid_output");
        bool? installed = null;
        bool? upToDate = null;
        bool? changed = null;
        string? lastError = null;
        foreach (string raw in stdout.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq];
            string value = line[(eq + 1)..];
            switch (key)
            {
                case "installed":
                    if (!TryParseBoolean(value, out bool installedValue))
                        return AutostartCliResult.Failure("autostart_invalid_output");
                    installed = installedValue;
                    break;
                case "upToDate":
                    if (!TryParseBoolean(value, out bool upToDateValue))
                        return AutostartCliResult.Failure("autostart_invalid_output");
                    upToDate = upToDateValue;
                    break;
                case "changed":
                    if (!TryParseBoolean(value, out bool changedValue))
                        return AutostartCliResult.Failure("autostart_invalid_output");
                    changed = changedValue;
                    break;
                case "lastError":
                    lastError = value is "none" or "" ? null : value;
                    break;
            }
        }
        if (installed == null)
            return AutostartCliResult.Failure("autostart_invalid_output");
        return new AutostartCliResult
        {
            Ok = lastError == null,
            Installed = installed.Value,
            UpToDate = upToDate ?? false,
            Changed = changed ?? false,
            ErrorCode = lastError,
        };
    }

    private static bool TryParseBoolean(string value, out bool result)
    {
        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            result = true;
            return true;
        }
        if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
        {
            result = false;
            return true;
        }
        result = false;
        return false;
    }
}

public sealed class AutostartCliResult
{
    public bool Ok { get; init; }
    public bool Installed { get; init; }
    public bool UpToDate { get; init; }
    public bool Changed { get; init; }
    public string? ErrorCode { get; init; }

    public static AutostartCliResult Failure(string errorCode) =>
        new() { Ok = false, ErrorCode = errorCode };
}

public sealed class HubServiceSnapshot
{
    public HubServiceState State { get; init; } = HubServiceState.NotRunning;
    public HubStatusView? Status { get; init; }
    public string? HubExecutablePath { get; init; }

    public bool HubExeAvailable => !string.IsNullOrEmpty(HubExecutablePath);
    public bool HasNativeStatus => State == HubServiceState.Running && Status != null;
    public bool CanStart => HubLifecycleRules.CanStart(State, HubExeAvailable);
    public bool CanRefresh => State != HubServiceState.Starting;
}

/// <summary>
/// Thin App-side lifecycle coordinator for the native background Hub. It only
/// observes discovery/status, starts the installed Hub with <c>--background</c>,
/// and queries/toggles the Hub's per-user autostart through its explicit CLI.
/// It never stops or kills a Hub process and never logs or exposes credentials.
/// </summary>
public sealed class HubLifecycleService : IDisposable
{
    private readonly HubControlClient _client;
    private readonly bool _ownsClient;
    private readonly string _discoveryPath;
    private readonly Func<string?> _locateExecutable;
    private readonly Func<ProcessStartInfo, Process?> _processStarter;
    private readonly Func<string, string, CancellationToken, Task<AutostartCliResult>> _autostartRunner;
    private readonly TimeSpan _startTimeout;
    private readonly TimeSpan _pollInterval;
    private int _disposed;

    public HubLifecycleService(
        string? discoveryPath = null,
        HubControlClient? client = null,
        Func<string?>? executableLocator = null,
        Func<ProcessStartInfo, Process?>? processStarter = null,
        Func<string, string, CancellationToken, Task<AutostartCliResult>>? autostartRunner = null,
        TimeSpan? startTimeout = null,
        TimeSpan? pollInterval = null)
    {
        _discoveryPath = string.IsNullOrWhiteSpace(discoveryPath)
            ? HubControlClient.DefaultDiscoveryPath()
            : discoveryPath;
        _ownsClient = client == null;
        _client = client ?? new HubControlClient(_discoveryPath);
        _locateExecutable = executableLocator ?? (() => HubLifecycleRules.LocateExecutable(AppContext.BaseDirectory));
        _processStarter = processStarter ?? (psi => Process.Start(psi));
        _autostartRunner = autostartRunner ?? RunAutostartCliAsync;
        _startTimeout = startTimeout ?? TimeSpan.FromSeconds(8);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(250);
    }

    public string DiscoveryPath => _discoveryPath;

    public bool HasExecutable => _locateExecutable() != null;

    public HubDiscoveryInfo ProbeDiscovery() => HubDiscoveryProbe.Probe(_discoveryPath);

    public async Task<HubServiceSnapshot> RefreshAsync(CancellationToken ct = default)
    {
        string? exe = null;
        try { exe = _locateExecutable(); } catch { exe = null; }
        HubDiscoveryInfo discovery = HubDiscoveryProbe.Probe(_discoveryPath);
        HubControlResult<HubStatusView> result = await _client.GetStatusAsync(ct).ConfigureAwait(false);
        HubServiceState state = HubLifecycleRules.MapServiceState(
            result.Ok, result.Value, result.Error?.Code, discovery);
        return new HubServiceSnapshot
        {
            State = state,
            Status = state == HubServiceState.Running ? result.Value : null,
            HubExecutablePath = exe,
        };
    }

    public async Task<HubStartOutcome> StartAsync(CancellationToken ct = default)
    {
        HubServiceSnapshot before = await RefreshAsync(ct).ConfigureAwait(false);
        if (before.State == HubServiceState.Running) return HubStartOutcome.AlreadyRunning;
        if (before.State == HubServiceState.LegacyUnsupported) return HubStartOutcome.LegacyRunning;
        if (before.State == HubServiceState.VersionUnsupported) return HubStartOutcome.VersionUnsupported;

        string? exe;
        try { exe = _locateExecutable(); } catch { exe = null; }
        if (exe == null) return HubStartOutcome.ExeMissing;

        Process? started;
        try
        {
            started = _processStarter(HubLifecycleRules.BuildStartInfo(exe));
        }
        catch
        {
            return HubStartOutcome.Failed;
        }
        if (started == null) return HubStartOutcome.Failed;

        using (started)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < _startTimeout)
            {
                try
                {
                    await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return HubStartOutcome.Failed;
                }
                HubServiceSnapshot snapshot = await RefreshAsync(ct).ConfigureAwait(false);
                if (snapshot.State == HubServiceState.Running) return HubStartOutcome.Started;
                if (snapshot.State == HubServiceState.LegacyUnsupported) return HubStartOutcome.LegacyRunning;
                if (snapshot.State == HubServiceState.VersionUnsupported) return HubStartOutcome.VersionUnsupported;
                bool exited = false;
                try { exited = started.HasExited; } catch { exited = false; }
                if (exited) return HubStartOutcome.Failed;
            }
            return HubStartOutcome.TimedOut;
        }
    }

    public Task<AutostartCliResult> QueryAutostartAsync(CancellationToken ct = default) =>
        RunAutostartAsync("status", ct);

    public Task<AutostartCliResult> SetAutostartAsync(bool enabled, CancellationToken ct = default) =>
        RunAutostartAsync(enabled ? "install" : "remove", ct);

    private async Task<AutostartCliResult> RunAutostartAsync(string action, CancellationToken ct)
    {
        string? exe;
        try { exe = _locateExecutable(); } catch { exe = null; }
        if (exe == null) return AutostartCliResult.Failure("hub_exe_missing");
        try
        {
            return await _autostartRunner(exe, action, ct).ConfigureAwait(false);
        }
        catch
        {
            return AutostartCliResult.Failure("autostart_failed");
        }
    }

    private static async Task<AutostartCliResult> RunAutostartCliAsync(
        string hubExePath, string action, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(hubExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(hubExePath) ?? "",
            };
            psi.ArgumentList.Add("autostart");
            psi.ArgumentList.Add(action);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using Process? process = Process.Start(psi);
            if (process == null) return AutostartCliResult.Failure("autostart_start_failed");
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            string stdout = await stdoutTask.ConfigureAwait(false);
            _ = await stderrTask.ConfigureAwait(false);
            AutostartCliResult parsed = HubLifecycleRules.ParseAutostartOutput(stdout);
            if (process.ExitCode != 0 && parsed.Ok)
                return AutostartCliResult.Failure("autostart_failed");
            return parsed;
        }
        catch (OperationCanceledException)
        {
            return AutostartCliResult.Failure("autostart_timeout");
        }
        catch
        {
            return AutostartCliResult.Failure("autostart_failed");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_ownsClient) _client.Dispose();
    }
}
