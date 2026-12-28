using System.Diagnostics;
using System.Runtime.InteropServices;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Fixed, token-free error codes surfaced through <see cref="HookSupervisorStatus.LastError"/>.
/// Values are part of the status contract; never put paths, exception messages or secrets here.
/// </summary>
public static class HookSupervisorErrorCodes
{
    public const string HookDllMissing = "hook_dll_missing";
    public const string TargetNotFound = "target_not_found";
    public const string InjectionFailed = "injection_failed";
    public const string InjectionException = "injection_exception";
    public const string ExplorerRestartGuard = "explorer_restart_guard";
    public const string SupervisorError = "supervisor_error";

    /// <summary>Log-only code; never stored in status.</summary>
    public const string RestoreFailed = "restore_failed";
}

/// <summary>Identity of one ShellHost process (PID plus start time to defeat PID reuse).</summary>
public sealed record HookTargetProcess(int Pid, long StartTimeUtcTicks = 0);

/// <summary>Outcome of one injection attempt; <see cref="HResult"/> is the raw API return value.</summary>
public sealed record HookInjectionResult(bool Success, int HResult, string? ErrorCode)
{
    public static HookInjectionResult Ok() => new(true, 0, null);

    public static HookInjectionResult Failed(string errorCode, int hresult = 0)
        => new(false, hresult,
            string.IsNullOrWhiteSpace(errorCode) ? HookSupervisorErrorCodes.InjectionFailed : errorCode);
}

/// <summary>
/// Loads the TAP DLL into a same-user target process. The production implementation mirrors
/// App <c>HookInjectorService</c>: <c>Windows.UI.Xaml.dll!InitializeXamlDiagnosticsEx</c>.
/// </summary>
public interface IHookInjector
{
    HookInjectionResult Inject(int targetPid, string hookDllPath, string dataDir);
}

/// <summary>OS-facing lookup/identity/kill operations; faked entirely in unit tests.</summary>
public interface IHookProcessProbe
{
    HookTargetProcess? FindTarget();
    bool IsAlive(HookTargetProcess target);
    int GetExplorerPid();

    /// <summary>
    /// Best-effort restoration: terminate the exact target identity previously injected.
    /// Implementations must re-verify identity and must never kill an unrelated process.
    /// </summary>
    bool Terminate(HookTargetProcess target);
}

/// <summary>Signals the Hook's config-reload watcher (same event App used after injection).</summary>
public interface IHookReloadSignal
{
    void Signal();
}

/// <summary>
/// Finds the packaged Hook DLL without reading any request/HTTP/App state.
/// Default precedence: explicit --hook-dll (pinned, no fallback) → &lt;hub-dir&gt;\WinControlBar.Hook.dll
/// → %ProgramFiles%\WinControlBar\WinControlBar.Hook.dll.
/// </summary>
public static class HookDllLocator
{
    public const string FileName = "WinControlBar.Hook.dll";
    public const string AppInstallFolderName = "WinControlBar";

    public static IReadOnlyList<string> DefaultCandidates(string hubBaseDir, string? programFilesDir = null)
    {
        var candidates = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(hubBaseDir))
            candidates.Add(Path.Combine(hubBaseDir, FileName));
        if (!string.IsNullOrWhiteSpace(programFilesDir))
        {
            string appInstall = Path.Combine(programFilesDir, AppInstallFolderName, FileName);
            bool duplicate = false;
            foreach (string existing in candidates)
            {
                if (string.Equals(NormalizeDirectory(existing), NormalizeDirectory(appInstall), StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate) candidates.Add(appInstall);
        }
        return candidates;
    }

    public static string Resolve(string? explicitPath, string hubBaseDir, string? programFilesDir = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            try { return Path.GetFullPath(explicitPath); }
            catch (Exception) { return explicitPath; }
        }

        IReadOnlyList<string> candidates = DefaultCandidates(hubBaseDir, programFilesDir);
        foreach (string candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch (Exception)
            {
                // Unreadable candidate: try the next fixed location.
            }
        }
        return candidates.Count > 0 ? candidates[0] : FileName;
    }

    private static string NormalizeDirectory(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception) { return path; }
    }
}

/// <summary>Process-start configuration for <see cref="HookSupervisor"/> (fixed for one Hub lifetime).</summary>
public sealed record HookSupervisorOptions
{
    /// <summary>Whether Hub supervision is enabled at all (--no-hook sets this false).</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Absolute local DLL path; empty is treated like a missing DLL (hook_dll_missing).</summary>
    public string HookDllPath { get; init; } = "";

    /// <summary>Initialization data / data directory handed to the Hook (default %LOCALAPPDATA%\WinControlBar).</summary>
    public string DataDir { get; init; } = "";

    public string TargetProcessName { get; init; } = "ShellHost";
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(1500);
    public TimeSpan ExplorerRestartWindow { get; init; } = TimeSpan.FromSeconds(30);
    public int ExplorerRestartLimit { get; init; } = 2;

    /// <summary>Same 300 ms settle delay App used after terminating ShellHost on detach.</summary>
    public TimeSpan RestoreWait { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// When true (default), StopAsync restores native behavior by terminating the exact ShellHost
    /// identity this supervisor injected. Set false only when another owner will restore it.
    /// </summary>
    public bool RestoreOnStop { get; init; } = true;

    public static string DefaultDataDir(string? localAppDataDir = null)
    {
        string local = string.IsNullOrWhiteSpace(localAppDataDir)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : localAppDataDir;
        // Empty lets the Hook fall back to its own %LOCALAPPDATA%\WinControlBar default.
        return string.IsNullOrWhiteSpace(local) ? "" : Path.Combine(local, "WinControlBar");
    }

    public static HookSupervisorOptions FromHubOptions(
        HubOptions options,
        string? hubBaseDir = null,
        string? programFilesDir = null,
        string? localAppDataDir = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        string baseDir = string.IsNullOrWhiteSpace(hubBaseDir) ? AppContext.BaseDirectory : hubBaseDir;
        string programFiles = programFilesDir ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return new HookSupervisorOptions
        {
            Enabled = !options.NoHook,
            HookDllPath = HookDllLocator.Resolve(options.HookDll, baseDir, programFiles),
            DataDir = DefaultDataDir(localAppDataDir),
        };
    }
}

/// <summary>
/// Explorer restart protection ported from App <c>HookInjectorService.CheckExplorerCrashGuard</c>:
/// if Explorer changes PID <c>limit</c> times inside <c>window</c>, the supervisor latches off.
/// </summary>
public sealed class ExplorerRestartGuard
{
    private readonly TimeSpan _window;
    private readonly int _limit;
    private readonly List<DateTimeOffset> _restarts = new();
    private int _lastPid;
    private bool _hasBaseline;

    public ExplorerRestartGuard(TimeSpan window, int limit)
    {
        if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
        if (limit < 1) throw new ArgumentOutOfRangeException(nameof(limit));
        _window = window;
        _limit = limit;
    }

    /// <summary>Feeds one observation; returns true exactly when the breaker trips.</summary>
    public bool Observe(int explorerPid, DateTimeOffset now)
    {
        if (explorerPid <= 0) return false;
        if (!_hasBaseline || _lastPid <= 0)
        {
            _hasBaseline = true;
            _lastPid = explorerPid;
            return false;
        }
        if (explorerPid == _lastPid) return false;
        _lastPid = explorerPid;
        _restarts.RemoveAll(t => (now - t) > _window);
        _restarts.Add(now);
        if (_restarts.Count >= _limit)
        {
            _restarts.Clear();
            return true;
        }
        return false;
    }
}

/// <summary>
/// Production TAP injector. Constants and the call shape are identical to App
/// <c>HookInjectorService.TryAttach</c>; only the caller process (Hub console) differs.
/// </summary>
public sealed class XamlDiagnosticsHookInjector : IHookInjector
{
    public const string EndpointName = "VisualDiagConnection1";
    public static readonly Guid HookClsid = new("C4B1A920-6E54-4B3D-9A1F-802411260001");

    // Signature copied verbatim from App HookInjectorService (CharSet.Unicode).
    [DllImport("Windows.UI.Xaml.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int InitializeXamlDiagnosticsEx(
        string endPointName,
        uint pid,
        string wszDllXamlDiagnostics,
        string wszTAPDllName,
        Guid tapClsid,
        string wszInitializationData);

    public HookInjectionResult Inject(int targetPid, string hookDllPath, string dataDir)
    {
        if (targetPid <= 0 || string.IsNullOrWhiteSpace(hookDllPath))
            return HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionFailed, unchecked((int)0x80070057));
        try
        {
            int hr = InitializeXamlDiagnosticsEx(
                EndpointName,
                (uint)targetPid,
                "",
                hookDllPath,
                HookClsid,
                dataDir ?? "");
            return hr == 0
                ? HookInjectionResult.Ok()
                : HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionFailed, hr);
        }
        catch (Exception)
        {
            // DllNotFound / EntryPointNotFound / BadImageFormat / marshaling failures.
            return HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionException);
        }
    }
}

/// <summary>BCL-only process probe (System.Diagnostics.Process; no Win32 toolhelp P/Invoke).</summary>
public sealed class WindowsHookProcessProbe : IHookProcessProbe
{
    private readonly string _targetProcessName;
    private readonly string _explorerProcessName;

    public WindowsHookProcessProbe(string targetProcessName = "ShellHost", string explorerProcessName = "explorer")
    {
        if (string.IsNullOrWhiteSpace(targetProcessName)) throw new ArgumentException("target process name required", nameof(targetProcessName));
        if (string.IsNullOrWhiteSpace(explorerProcessName)) throw new ArgumentException("explorer process name required", nameof(explorerProcessName));
        _targetProcessName = targetProcessName;
        _explorerProcessName = explorerProcessName;
    }

    public HookTargetProcess? FindTarget()
    {
        Process[] processes;
        try { processes = Process.GetProcessesByName(_targetProcessName); }
        catch (Exception) { return null; }
        try
        {
            foreach (Process process in processes)
            {
                try
                {
                    if (process.HasExited) continue;
                    return new HookTargetProcess(process.Id, TryGetStartTimeUtcTicks(process));
                }
                catch (Exception)
                {
                    // Exited or inaccessible: keep looking, same as App's FirstOrDefault(!HasExited).
                }
            }
            return null;
        }
        finally
        {
            DisposeAll(processes);
        }
    }

    public bool IsAlive(HookTargetProcess target)
    {
        if (target is null || target.Pid <= 0) return false;
        Process process;
        try { process = Process.GetProcessById(target.Pid); }
        catch (Exception) { return false; }
        using (process)
        {
            try
            {
                if (process.HasExited) return false;
                return MatchesIdentity(process, target);
            }
            catch (Exception) { return false; }
        }
    }

    public int GetExplorerPid()
    {
        Process[] processes;
        try { processes = Process.GetProcessesByName(_explorerProcessName); }
        catch (Exception) { return 0; }
        try
        {
            foreach (Process process in processes)
            {
                try
                {
                    if (!process.HasExited) return process.Id;
                }
                catch (Exception)
                {
                    // ignore and try the next explorer instance
                }
            }
            return 0;
        }
        finally
        {
            DisposeAll(processes);
        }
    }

    public bool Terminate(HookTargetProcess target)
    {
        if (target is null || target.Pid <= 0) return false;
        Process process;
        try { process = Process.GetProcessById(target.Pid); }
        catch (Exception) { return false; }
        using (process)
        {
            try
            {
                if (process.HasExited) return false;
                // Re-check PID + start time + name on the same handle before killing.
                if (!MatchesIdentity(process, target)) return false;
                process.Kill(entireProcessTree: false);
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    private bool MatchesIdentity(Process process, HookTargetProcess target)
    {
        if (process.Id != target.Pid) return false;
        if (target.StartTimeUtcTicks > 0)
        {
            long start = TryGetStartTimeUtcTicks(process);
            if (start != 0 && start != target.StartTimeUtcTicks) return false;
        }
        try
        {
            return string.Equals(process.ProcessName, _targetProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    private static long TryGetStartTimeUtcTicks(Process process)
    {
        try { return process.StartTime.ToUniversalTime().Ticks; }
        catch (Exception) { return 0; }
    }

    private static void DisposeAll(Process[] processes)
    {
        foreach (Process process in processes)
        {
            try { process.Dispose(); }
            catch (Exception) { }
        }
    }
}

/// <summary>Same named event App's ConfigService.SignalHookReload set after a successful attach.</summary>
public sealed class NamedEventHookReloadSignal : IHookReloadSignal
{
    public const string EventName = @"Local\WinControlBar_ReloadEvent";
    private const uint EventModifyState = 0x0002;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr OpenEventW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetEvent(IntPtr hEvent);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public void Signal()
    {
        IntPtr handle = OpenEventW(EventModifyState, false, EventName);
        if (handle == IntPtr.Zero) return;
        try { SetEvent(handle); }
        finally { CloseHandle(handle); }
    }
}

/// <summary>
/// Hub-owned Hook injector/watchdog. This is a direct responsibility port of App
/// <c>HookInjectorService</c> (attach to the first live same-user ShellHost, retry every ~1.5 s,
/// re-inject after restart, Explorer restart guard, status reporting) with no App dependency and
/// no HTTP control surface.
/// </summary>
public sealed class HookSupervisor : IHookSupervisor
{
    private readonly object _gate = new();
    private readonly HookSupervisorOptions _options;
    private readonly IHookProcessProbe _probe;
    private readonly IHookInjector _injector;
    private readonly IHookReloadSignal _reload;
    private readonly Func<bool>? _bridgeConnected;
    private readonly Action<string>? _log;
    private readonly Func<DateTimeOffset> _utcNow;

    private ExplorerRestartGuard _guard;
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private Task? _firstAttemptTask;
    private bool _started;
    private bool _disposed;
    private bool _guardTripped;
    private HookTargetProcess? _injectedTarget;
    private string? _lastError;
    private int _lastInjectHResult;

    /// <summary>Production wiring: real process probe, XAML diagnostics injector and reload event.</summary>
    public HookSupervisor(HookSupervisorOptions options, Func<bool>? bridgeConnected = null, Action<string>? log = null)
        : this(
            options,
            new WindowsHookProcessProbe(options?.TargetProcessName ?? "ShellHost"),
            new XamlDiagnosticsHookInjector(),
            new NamedEventHookReloadSignal(),
            bridgeConnected,
            log,
            utcNow: null)
    {
    }

    /// <summary>Test/DI wiring. A null <paramref name="reloadSignal"/> is a no-op (no kernel calls).</summary>
    public HookSupervisor(
        HookSupervisorOptions options,
        IHookProcessProbe probe,
        IHookInjector injector,
        IHookReloadSignal? reloadSignal = null,
        Func<bool>? bridgeConnected = null,
        Action<string>? log = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(injector);
        if (options.PollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "PollInterval must be positive.");
        if (options.ExplorerRestartWindow <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "ExplorerRestartWindow must be positive.");
        if (options.ExplorerRestartLimit < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "ExplorerRestartLimit must be at least 1.");
        if (options.RestoreWait < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "RestoreWait must not be negative.");

        _options = options;
        _probe = probe;
        _injector = injector;
        _reload = reloadSignal ?? NoopHookReloadSignal.Instance;
        _bridgeConnected = bridgeConnected;
        _log = log;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _guard = new ExplorerRestartGuard(options.ExplorerRestartWindow, options.ExplorerRestartLimit);
    }

    public HookSupervisorOptions Options => _options;

    public bool IsRunning
    {
        get { lock (_gate) return _started; }
    }

    public HookSupervisorStatus Status
    {
        get
        {
            bool enabled;
            HookTargetProcess? current;
            string? lastError;
            lock (_gate)
            {
                enabled = _options.Enabled && !_guardTripped;
                current = enabled ? _injectedTarget : null;
                lastError = enabled
                    ? _lastError
                    : (_guardTripped ? HookSupervisorErrorCodes.ExplorerRestartGuard : null);
            }

            bool injected = current is not null;
            bool bridge = false;
            if (enabled && injected && _bridgeConnected is not null)
            {
                try { bridge = _bridgeConnected(); }
                catch (Exception) { bridge = false; }
            }

            return new HookSupervisorStatus(
                enabled,
                injected,
                injected ? current!.Pid : null,
                bridge,
                lastError);
        }
    }

    /// <summary>
    /// Starts supervision and completes the first attach attempt before returning.
    /// Idempotent. A cancelled token throws before any state change; an enabled supervisor with a
    /// missing DLL or missing target returns normally with a fixed <see cref="Status.LastError"/>.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        Task? firstAttempt;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_options.Enabled || _guardTripped) return;
            if (_started)
            {
                firstAttempt = _firstAttemptTask;
            }
            else
            {
                _started = true;
                _lastError = null;
                _lastInjectHResult = 0;
                _guard = new ExplorerRestartGuard(_options.ExplorerRestartWindow, _options.ExplorerRestartLimit);
                var cts = new CancellationTokenSource();
                _loopCts = cts;
                var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                firstAttempt = first.Task;
                _firstAttemptTask = firstAttempt;
                CancellationToken token = cts.Token;
                _loopTask = Task.Run(() => LoopAsync(token, first));
            }
        }

        if (firstAttempt is null) return;
        try
        {
            await firstAttempt.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Stops the watchdog and restores native behavior: the exact ShellHost identity this
    /// supervisor injected is terminated when still alive (same restore half of App's
    /// DetachTakeoverAsync). Idempotent; safe when never started / disabled / disposed.
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            cts = _loopCts;
            _loopCts = null;
            loop = _loopTask;
            _loopTask = null;
        }

        try { cts?.Cancel(); }
        catch (Exception) { }
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (Exception) { }
        }
        cts?.Dispose();

        HookTargetProcess? injected;
        bool tripped;
        lock (_gate)
        {
            injected = _injectedTarget;
            _injectedTarget = null;
            _lastError = null;
            _lastInjectHResult = 0;
            tripped = _guardTripped;
        }

        if (injected is not null && !tripped && _options.RestoreOnStop)
        {
            RestoreTarget(injected, "hook.restore");
            if (_options.RestoreWait > TimeSpan.Zero)
            {
                try { await Task.Delay(_options.RestoreWait, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(HookSupervisor));
    }

    private async Task LoopAsync(CancellationToken token, TaskCompletionSource first)
    {
        try
        {
            try { Step(token); }
            catch (Exception) { RecordSupervisorError(); }
            finally { first.TrySetResult(); }

            using var timer = new PeriodicTimer(_options.PollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try { Step(token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception) { RecordSupervisorError(); }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal StopAsync path.
        }
        catch (Exception)
        {
            RecordSupervisorError();
        }
        finally
        {
            first.TrySetResult();
        }
    }

    /// <summary>One bounded supervision step. Only the single loop task calls this.</summary>
    private void Step(CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        lock (_gate)
        {
            if (!_options.Enabled || _guardTripped) return;
        }

        // 1. Explorer restart protection (runs even before any ShellHost exists, like App).
        int explorerPid = 0;
        bool explorerKnown = true;
        try { explorerPid = _probe.GetExplorerPid(); }
        catch (Exception) { explorerKnown = false; }
        if (explorerKnown)
        {
            bool tripped;
            lock (_gate) { tripped = _guard.Observe(explorerPid, _utcNow()); }
            if (tripped)
            {
                HookTargetProcess? toRestore;
                lock (_gate)
                {
                    _guardTripped = true;
                    toRestore = _injectedTarget;
                    _injectedTarget = null;
                    _lastError = HookSupervisorErrorCodes.ExplorerRestartGuard;
                    _lastInjectHResult = 0;
                }
                Log("hook.guard.tripped code=" + HookSupervisorErrorCodes.ExplorerRestartGuard);
                if (toRestore is not null) RestoreTarget(toRestore, "hook.guard.restore");
                return;
            }
        }

        // 2. Still attached? Verify the exact identity (PID + start time) is alive.
        HookTargetProcess? injected;
        lock (_gate) injected = _injectedTarget;
        if (injected is not null)
        {
            bool alive;
            try { alive = _probe.IsAlive(injected); }
            catch (Exception) { alive = false; }
            if (alive)
            {
                lock (_gate)
                {
                    if (_lastError is not null) _lastError = null;
                    _lastInjectHResult = 0;
                }
                return;
            }
            lock (_gate)
            {
                _injectedTarget = null;
                _lastError = null;
                _lastInjectHResult = 0;
            }
            Log("hook.target.exited pid=" + injected.Pid);
        }
        if (token.IsCancellationRequested) return;

        // 3. Hook DLL must be a local existing file (explicit --hook-dll never falls back).
        bool dllExists;
        try { dllExists = !string.IsNullOrWhiteSpace(_options.HookDllPath) && File.Exists(_options.HookDllPath); }
        catch (Exception) { dllExists = false; }
        if (!dllExists)
        {
            SetFailure(HookSupervisorErrorCodes.HookDllMissing, 0);
            return;
        }

        // 4. Attach to the first live ShellHost; never launch one (Win+A does that).
        HookTargetProcess? target;
        try { target = _probe.FindTarget(); }
        catch (Exception) { SetFailure(HookSupervisorErrorCodes.SupervisorError, 0); return; }
        if (target is null || target.Pid <= 0)
        {
            SetFailure(HookSupervisorErrorCodes.TargetNotFound, 0);
            return;
        }
        if (token.IsCancellationRequested) return;

        // 5. Same-user injection: hr == 0 mirrors App HookInjectorService.TryAttach.
        HookInjectionResult result;
        try { result = _injector.Inject(target.Pid, _options.HookDllPath, _options.DataDir ?? ""); }
        catch (Exception) { result = HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionException); }
        if (result is null) result = HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionFailed);

        if (result.Success)
        {
            if (token.IsCancellationRequested)
            {
                // StopAsync raced with a successful injection: undo it before the loop exits.
                RestoreTarget(target, "hook.restore");
                return;
            }
            lock (_gate)
            {
                _injectedTarget = target;
                _lastError = null;
                _lastInjectHResult = 0;
            }
            try { _reload.Signal(); }
            catch (Exception) { Log("hook.reload_signal.failed"); }
            Log("hook.injected pid=" + target.Pid);
        }
        else
        {
            SetFailure(NormalizeInjectionError(result.ErrorCode), result.HResult);
        }
    }

    private void SetFailure(string code, int hresult)
    {
        bool changed;
        lock (_gate)
        {
            changed = _lastError != code || _injectedTarget is not null || _lastInjectHResult != hresult;
            _injectedTarget = null;
            _lastError = code;
            _lastInjectHResult = hresult;
        }
        if (!changed) return;
        Log(hresult != 0 ? $"hook.error code={code} hr=0x{hresult:X8}" : "hook.error code=" + code);
    }

    private void RecordSupervisorError()
    {
        lock (_gate)
        {
            _injectedTarget = null;
            _lastError = HookSupervisorErrorCodes.SupervisorError;
            _lastInjectHResult = 0;
        }
        Log("hook.supervisor.error code=" + HookSupervisorErrorCodes.SupervisorError);
    }

    private void RestoreTarget(HookTargetProcess target, string prefix)
    {
        bool alive;
        try { alive = _probe.IsAlive(target); }
        catch (Exception) { alive = false; }
        if (!alive)
        {
            Log(prefix + ".skipped pid=" + target.Pid);
            return;
        }

        bool ok;
        try { ok = _probe.Terminate(target); }
        catch (Exception) { ok = false; }
        if (ok) Log(prefix + ".terminated pid=" + target.Pid);
        else Log(prefix + ".failed code=" + HookSupervisorErrorCodes.RestoreFailed + " pid=" + target.Pid);
    }

    private static string NormalizeInjectionError(string? code)
    {
        return code switch
        {
            HookSupervisorErrorCodes.HookDllMissing => code,
            HookSupervisorErrorCodes.TargetNotFound => code,
            HookSupervisorErrorCodes.InjectionException => code,
            HookSupervisorErrorCodes.SupervisorError => code,
            _ => HookSupervisorErrorCodes.InjectionFailed,
        };
    }

    private void Log(string line)
    {
        Action<string>? log = _log;
        if (log is null) return;
        try { log(line); }
        catch (Exception) { }
    }

    private sealed class NoopHookReloadSignal : IHookReloadSignal
    {
        public static readonly NoopHookReloadSignal Instance = new();
        public void Signal() { }
    }
}
