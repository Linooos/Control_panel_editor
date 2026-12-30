using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using WinControlBar.Hub.Core.Models;

namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Hub-owned supervisor for App-managed external Provider processes. Startup
/// information is configured only through the manage-token control API; the
/// supervisor never discovers providers on disk. It starts only configured
/// providers referenced by an active deployment, checks the configured
/// executable SHA-256 before every attempt, passes only the standard
/// <c>--hub-file</c> argument, and tracks online state through the v4 lease
/// boundary. Failed/needs-approval states hide that provider's groups from the
/// v4 snapshot until it recovers or the App reconfigures/retries it.
/// </summary>
public sealed class ProviderSupervisor : IProviderRuntimeControl, IDisposable
{
    private readonly object _gate = new();
    private readonly ProviderRuntimeStore _store;
    private readonly IProviderRuntimeBoundary _boundary;
    private readonly Func<IReadOnlyCollection<string>> _activeProviderIds;
    private readonly string _hubFile;
    private readonly Action<string>? _log;
    private readonly ProviderRuntimeTiming _timing;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Dictionary<string, ManagedProvider> _providers = new(StringComparer.Ordinal);
    private readonly ProviderJob? _job;
    private bool _started;
    private bool _disposed;

    public ProviderSupervisor(
        ProviderRuntimeStore store,
        IProviderRuntimeBoundary boundary,
        Func<IReadOnlyCollection<string>> activeProviderIds,
        string hubFile,
        Action<string>? log = null,
        ProviderRuntimeTiming? timing = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(boundary);
        ArgumentNullException.ThrowIfNull(activeProviderIds);
        if (string.IsNullOrWhiteSpace(hubFile))
            throw new ArgumentException("hubFile must be a non-empty path", nameof(hubFile));

        _store = store;
        _boundary = boundary;
        _activeProviderIds = activeProviderIds;
        _hubFile = Path.GetFullPath(hubFile);
        _log = log;
        _timing = timing ?? ProviderRuntimeTiming.Default;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        if (_timing.MaxAttempts < 1 ||
            _timing.StartupTimeout <= TimeSpan.Zero ||
            _timing.HealthyReset <= TimeSpan.Zero ||
            _timing.FirstBackoff < TimeSpan.Zero ||
            _timing.SecondBackoff < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timing), "invalid provider supervisor timing");
        }

        ProviderRuntimeLoadResult loaded = _store.LoadOrEmpty();
        if (loaded.Corrupt)
            Log("store.invalid");
        foreach (ProviderRuntimeConfig config in loaded.Configs)
        {
            _providers[config.ProviderId] = new ManagedProvider
            {
                Config = config,
                Machine = new ProviderAttemptMachine(_timing),
            };
        }

        if (OperatingSystem.IsWindows())
            _job = ProviderJob.TryCreate(log);
    }

    /// <summary>Begins periodic reconciliation. Idempotent; safe after dispose.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _started) return;
            _started = true;
            Log("supervisor.started");
            ReconcileLocked(_utcNow());
        }
    }

    /// <summary>Called from the Hub ticker (250 ms); never throws to the caller.</summary>
    public void Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_started || _disposed) return;
            ReconcileLocked(now);
        }
    }

    // ------------------------------------------------------------------ control API surface

    public IReadOnlyList<ProviderRuntimeStatus> ListRuntime()
    {
        lock (_gate)
        {
            return _providers.Values
                .OrderBy(provider => provider.Config.ProviderId, StringComparer.Ordinal)
                .Select(StatusLocked)
                .ToArray();
        }
    }

    public ProviderRuntimeStatus GetRuntime(string providerId)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        lock (_gate)
        {
            if (!_providers.TryGetValue(providerId, out ManagedProvider? provider))
                throw RuntimeNotConfigured();
            return StatusLocked(provider);
        }
    }

    public ProviderRuntimeStatus PutRuntime(ProviderRuntimePut request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProviderRuntimeValidator.ValidateProviderId(request.ProviderId);
        lock (_gate)
        {
            ThrowIfDisposed();
            DateTimeOffset now = _utcNow();
            var config = new ProviderRuntimeConfig(
                request.ProviderId,
                request.Program,
                request.Arguments.ToArray(),
                request.WorkingDirectory,
                request.Version,
                request.Sha256,
                ProviderRuntimeRules.UnixSeconds(now));

            var configs = _providers.Values
                .Where(provider => !string.Equals(provider.Config.ProviderId, config.ProviderId, StringComparison.Ordinal))
                .Select(provider => provider.Config)
                .Append(config)
                .OrderBy(candidate => candidate.ProviderId, StringComparer.Ordinal)
                .ToList();

            // Persist before mutating live state so a store failure leaves the
            // previously running configuration untouched.
            _store.Save(configs);

            ManagedProvider provider;
            if (_providers.TryGetValue(config.ProviderId, out ManagedProvider? existing))
            {
                provider = existing;
                StopOwnedProcessLocked(provider, revokeLease: true);
                provider.Config = config;
                provider.Machine.Reset(now);
                provider.AttemptLivenessBaseline = 0;
                provider.HubMissingLogged = false;
            }
            else
            {
                provider = new ManagedProvider
                {
                    Config = config,
                    Machine = new ProviderAttemptMachine(_timing),
                };
                _providers[config.ProviderId] = provider;
            }

            Log("runtime.saved id=" + config.ProviderId);
            SyncHiddenLocked(provider);
            ReconcileForApiLocked(provider, now);
            return StatusLocked(provider);
        }
    }

    public ProviderRuntimeStatus RetryRuntime(string providerId)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_providers.TryGetValue(providerId, out ManagedProvider? provider))
                throw RuntimeNotConfigured();

            DateTimeOffset now = _utcNow();
            bool reset = provider.Machine.Retry(now);
            if (reset)
            {
                provider.AttemptLivenessBaseline = 0;
                provider.HubMissingLogged = false;
                SyncHiddenLocked(provider);
                Log("runtime.retry id=" + providerId);
                ReconcileForApiLocked(provider, now);
            }
            return StatusLocked(provider);
        }
    }

    public void DeleteRuntime(string providerId)
    {
        ProviderRuntimeValidator.ValidateProviderId(providerId);
        lock (_gate)
        {
            if (!_providers.TryGetValue(providerId, out ManagedProvider? provider))
                return;

            var configs = _providers.Values
                .Where(candidate => !string.Equals(candidate.Config.ProviderId, providerId, StringComparison.Ordinal))
                .Select(candidate => candidate.Config)
                .OrderBy(candidate => candidate.ProviderId, StringComparer.Ordinal)
                .ToList();

            // Transactional delete: only stop/remove after the new config file
            // has been written successfully.
            _store.Save(configs);
            _providers.Remove(providerId);
            StopOwnedProcessLocked(provider, revokeLease: true);
            provider.Machine.Stop();
            try { _boundary.SetProviderHidden(providerId, false); } catch { /* best-effort projection cleanup */ }
            provider.AppliedHidden = false;
            Log("runtime.deleted id=" + providerId);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            foreach (ManagedProvider provider in _providers.Values)
            {
                try
                {
                    StopOwnedProcessLocked(provider, revokeLease: true);
                    provider.Machine.Stop();
                }
                catch (Exception)
                {
                    // Shutdown must still close the job object below.
                }
            }
            try { _job?.Dispose(); } catch { /* best-effort job close */ }
            Log("supervisor.stopped");
        }
    }

    // ------------------------------------------------------------------ reconciliation

    private void ReconcileForApiLocked(ManagedProvider provider, DateTimeOffset now)
    {
        HashSet<string>? active = SafeActiveProviderIds();
        if (active is null) return;
        Dictionary<string, V4ProviderStatus>? statuses = SafeProviderStatuses();
        if (statuses is null) return;
        statuses.TryGetValue(provider.Config.ProviderId, out V4ProviderStatus? status);
        try
        {
            ReconcileProviderLocked(provider, active.Contains(provider.Config.ProviderId), status, now);
        }
        catch (Exception)
        {
            Log("supervisor.error id=" + provider.Config.ProviderId);
        }
    }

    private void ReconcileLocked(DateTimeOffset now)
    {
        HashSet<string>? active = SafeActiveProviderIds();
        if (active is null) return;
        Dictionary<string, V4ProviderStatus>? statuses = SafeProviderStatuses();
        if (statuses is null) return;

        foreach (ManagedProvider provider in _providers.Values)
        {
            string id = provider.Config.ProviderId;
            try
            {
                statuses.TryGetValue(id, out V4ProviderStatus? status);
                ReconcileProviderLocked(provider, active.Contains(id), status, now);
            }
            catch (Exception)
            {
                Log("supervisor.error id=" + id);
            }
        }
    }

    private void ReconcileProviderLocked(
        ManagedProvider provider, bool active, V4ProviderStatus? status, DateTimeOffset now)
    {
        string id = provider.Config.ProviderId;

        if (!active)
        {
            if (provider.Owned is not null || provider.Machine.State != ProviderRuntimeState.Stopped)
            {
                StopOwnedProcessLocked(provider, revokeLease: true);
                provider.Machine.Stop();
                provider.AttemptLivenessBaseline = 0;
                provider.HubMissingLogged = false;
                Log("provider.stopped id=" + id + " reason=inactive");
            }
            SyncHiddenLocked(provider);
            return;
        }

        bool statusInvalidated = false;
        if (provider.Owned is not null && !provider.Owned.IsAlive())
        {
            ProviderRuntimeState previous = provider.Machine.State;
            DisposeExitedOwnedLocked(provider, revokeLease: true);
            statusInvalidated = true;
            if (previous is ProviderRuntimeState.Starting or ProviderRuntimeState.Online)
            {
                provider.Machine.FailAttempt(now, ProviderRuntimeErrorCodes.ProcessExited);
                LogFailure(provider, ProviderRuntimeErrorCodes.ProcessExited);
            }
            else
            {
                provider.Machine.Stop();
            }
        }
        if (statusInvalidated)
            status = null;

        switch (provider.Machine.State)
        {
            case ProviderRuntimeState.Stopped:
            case ProviderRuntimeState.Restarting:
            {
                if (provider.Owned is null && status?.Online == true)
                {
                    if (provider.Machine.TryAdoptExternalOnline(now))
                        Log("provider.external_online id=" + id);
                    break;
                }
                if (provider.Machine.State == ProviderRuntimeState.Restarting &&
                    !(provider.Machine.RetryAt.HasValue && now >= provider.Machine.RetryAt.Value))
                {
                    break;
                }
                TryStartAttemptLocked(provider, now, status?.RegistrationSeq ?? 0);
                break;
            }
            case ProviderRuntimeState.Starting:
            {
                if (status?.Online == true && status.RegistrationSeq > provider.AttemptLivenessBaseline)
                {
                    provider.Machine.MarkOnline(now);
                    Log("provider.online id=" + id +
                        " attempt=" + provider.Machine.AttemptsUsed.ToString(CultureInfo.InvariantCulture));
                }
                else if (provider.Machine.IsStartupTimedOut(now))
                {
                    StopOwnedProcessLocked(provider, revokeLease: true);
                    provider.Machine.FailAttempt(now, ProviderRuntimeErrorCodes.StartupTimeout);
                    LogFailure(provider, ProviderRuntimeErrorCodes.StartupTimeout);
                }
                break;
            }
            case ProviderRuntimeState.Online:
            {
                if (provider.Owned is null)
                {
                    if (status?.Online != true)
                    {
                        provider.Machine.Stop();
                        Log("provider.external_offline id=" + id);
                    }
                    else
                    {
                        provider.Machine.UpdateHealthy(now);
                    }
                }
                else if (status?.Online != true)
                {
                    StopOwnedProcessLocked(provider, revokeLease: true);
                    provider.Machine.FailAttempt(now, ProviderRuntimeErrorCodes.LeaseLost);
                    LogFailure(provider, ProviderRuntimeErrorCodes.LeaseLost);
                }
                else
                {
                    provider.Machine.UpdateHealthy(now);
                }
                break;
            }
            case ProviderRuntimeState.Failed:
            case ProviderRuntimeState.NeedsApproval:
            default:
                break;
        }

        SyncHiddenLocked(provider);
    }

    private void TryStartAttemptLocked(ManagedProvider provider, DateTimeOffset now, long currentRegistrationSeq)
    {
        string id = provider.Config.ProviderId;
        if (!File.Exists(_hubFile))
        {
            if (!provider.HubMissingLogged)
            {
                provider.HubMissingLogged = true;
                Log("provider.deferred id=" + id + " reason=hub_file_unavailable");
            }
            return;
        }
        provider.HubMissingLogged = false;

        string? validationError = ValidateExecutable(provider.Config);
        if (validationError is not null)
        {
            bool changed = provider.Machine.State != ProviderRuntimeState.NeedsApproval ||
                           !string.Equals(provider.Machine.LastError, validationError, StringComparison.Ordinal);
            provider.Machine.MarkNeedsApproval(validationError);
            if (changed)
            {
                Log("provider.needs_approval id=" + id + " error=" + validationError +
                    " attempt=" + provider.Machine.AttemptsUsed.ToString(CultureInfo.InvariantCulture));
            }
            SyncHiddenLocked(provider);
            return;
        }

        if (!provider.Machine.TryBeginAttempt(now))
            return;

        provider.AttemptLivenessBaseline = currentRegistrationSeq;
        OwnedProcess? owned = StartProviderProcess(provider.Config);
        if (owned is null)
        {
            provider.Machine.FailAttempt(now, ProviderRuntimeErrorCodes.SpawnFailed);
            LogFailure(provider, ProviderRuntimeErrorCodes.SpawnFailed);
            return;
        }

        provider.Owned = owned;
        Log("provider.started id=" + id +
            " pid=" + owned.Pid.ToString(CultureInfo.InvariantCulture) +
            " attempt=" + provider.Machine.AttemptsUsed.ToString(CultureInfo.InvariantCulture));
    }

    private static string? ValidateExecutable(ProviderRuntimeConfig config)
    {
        string program = config.Program;
        try
        {
            if (Directory.Exists(program))
                return ProviderRuntimeErrorCodes.ExecutableNotFile;
            if (!File.Exists(program))
                return ProviderRuntimeErrorCodes.ExecutableMissing;
            FileAttributes attributes = File.GetAttributes(program);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return ProviderRuntimeErrorCodes.ExecutableNotFile;

            byte[] hash;
            using (var stream = new FileStream(
                       program, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan))
            {
                hash = SHA256.HashData(stream);
            }
            string actual = Convert.ToHexString(hash).ToLowerInvariant();
            return string.Equals(actual, config.Sha256, StringComparison.Ordinal)
                ? null
                : ProviderRuntimeErrorCodes.ExecutableHashMismatch;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProviderRuntimeErrorCodes.ExecutableMissing;
        }
        catch (UnauthorizedAccessException)
        {
            return ProviderRuntimeErrorCodes.ExecutableUnreadable;
        }
        catch (IOException)
        {
            return ProviderRuntimeErrorCodes.ExecutableUnreadable;
        }
        catch (Exception)
        {
            return ProviderRuntimeErrorCodes.ExecutableUnreadable;
        }
    }

    private OwnedProcess? StartProviderProcess(ProviderRuntimeConfig config)
    {
        Process? process = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = config.Program,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = ResolveWorkingDirectory(config),
            };
            foreach (string argument in config.Arguments)
                startInfo.ArgumentList.Add(argument);
            startInfo.ArgumentList.Add(ProviderRuntimeRules.HubFileArgument);
            startInfo.ArgumentList.Add(_hubFile);

            process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                process.Dispose();
                return null;
            }
            int pid = 0;
            try { pid = process.Id; } catch { /* handle remains owned even if PID lookup fails */ }
            _job?.TryAssign(process);
            return new OwnedProcess(process, pid);
        }
        catch (Exception)
        {
            try { process?.Dispose(); } catch { /* ignore */ }
            return null;
        }
    }

    private static string ResolveWorkingDirectory(ProviderRuntimeConfig config)
    {
        if (!string.IsNullOrEmpty(config.WorkingDirectory))
        {
            try
            {
                if (Directory.Exists(config.WorkingDirectory))
                    return config.WorkingDirectory;
            }
            catch (Exception)
            {
                // Fall back to the executable directory below.
            }
        }
        try
        {
            string? directory = Path.GetDirectoryName(config.Program);
            if (!string.IsNullOrEmpty(directory)) return directory;
        }
        catch (Exception)
        {
            // Fall back to the Hub base directory below.
        }
        return AppContext.BaseDirectory;
    }

    private void StopOwnedProcessLocked(ManagedProvider provider, bool revokeLease)
    {
        OwnedProcess? owned = provider.Owned;
        provider.Owned = null;
        if (owned is null)
            return;
        KillOwned(owned, provider.Config.ProviderId);
        if (revokeLease)
        {
            try { _boundary.RevokeProviderLease(provider.Config.ProviderId); } catch { /* best-effort lease cleanup */ }
        }
    }

    private void DisposeExitedOwnedLocked(ManagedProvider provider, bool revokeLease)
    {
        OwnedProcess? owned = provider.Owned;
        provider.Owned = null;
        owned?.Dispose();
        if (revokeLease)
        {
            try { _boundary.RevokeProviderLease(provider.Config.ProviderId); } catch { /* best-effort lease cleanup */ }
        }
    }

    private void KillOwned(OwnedProcess owned, string providerId)
    {
        try
        {
            bool exited;
            try { exited = owned.Process.HasExited; } catch { exited = true; }
            if (!exited)
            {
                try { owned.Process.Kill(entireProcessTree: true); } catch { /* may have exited concurrently */ }
                try { owned.Process.WaitForExit(3000); } catch { /* bounded wait */ }
            }
            Log("provider.process_stopped id=" + providerId +
                " pid=" + owned.Pid.ToString(CultureInfo.InvariantCulture));
        }
        finally
        {
            owned.Dispose();
        }
    }

    private void SyncHiddenLocked(ManagedProvider provider)
    {
        bool hidden = provider.Machine.IsHidden;
        if (provider.AppliedHidden == hidden) return;
        bool previous = provider.AppliedHidden;
        provider.AppliedHidden = hidden;
        try
        {
            _boundary.SetProviderHidden(provider.Config.ProviderId, hidden);
        }
        catch (Exception)
        {
            provider.AppliedHidden = previous;
            Log("supervisor.hidden_failed id=" + provider.Config.ProviderId);
        }
    }

    private HashSet<string>? SafeActiveProviderIds()
    {
        try
        {
            IReadOnlyCollection<string>? ids = _activeProviderIds();
            if (ids is null) return new HashSet<string>(StringComparer.Ordinal);
            return new HashSet<string>(ids.Where(id => !string.IsNullOrEmpty(id)), StringComparer.Ordinal);
        }
        catch (Exception)
        {
            Log("supervisor.active_query_failed");
            return null;
        }
    }

    private Dictionary<string, V4ProviderStatus>? SafeProviderStatuses()
    {
        try
        {
            var result = new Dictionary<string, V4ProviderStatus>(StringComparer.Ordinal);
            IReadOnlyList<V4ProviderStatus>? statuses = _boundary.GetProviderStatuses();
            if (statuses is null) return result;
            foreach (V4ProviderStatus status in statuses)
            {
                if (status is null || string.IsNullOrEmpty(status.Id)) continue;
                result[status.Id] = status;
            }
            return result;
        }
        catch (Exception)
        {
            Log("supervisor.status_query_failed");
            return null;
        }
    }

    private ProviderRuntimeStatus StatusLocked(ManagedProvider provider) =>
        new(
            provider.Config.ProviderId,
            provider.Config.Program,
            provider.Config.Version,
            provider.Machine.State,
            provider.Machine.AttemptsUsed,
            provider.Machine.MaxAttempts,
            provider.Machine.LastError,
            provider.Config.UpdatedAt);

    private void LogFailure(ManagedProvider provider, string errorCode)
    {
        string state = ProviderRuntimeStates.ToWire(provider.Machine.State);
        Log("provider.failure id=" + provider.Config.ProviderId +
            " attempt=" + provider.Machine.AttemptsUsed.ToString(CultureInfo.InvariantCulture) +
            " error=" + errorCode +
            " state=" + state);
    }

    private void Log(string line)
    {
        Action<string>? log = _log;
        if (log is null) return;
        try { log(line); } catch { /* logging never affects supervision */ }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ProviderSupervisor));
    }

    private static HubApiException RuntimeNotConfigured() =>
        HubApiException.NotFound("runtime_not_configured", "provider runtime is not configured");

    private sealed class ManagedProvider
    {
        public required ProviderRuntimeConfig Config { get; set; }
        public required ProviderAttemptMachine Machine { get; set; }
        public OwnedProcess? Owned;
        public long AttemptLivenessBaseline;
        public bool AppliedHidden;
        public bool HubMissingLogged;
    }

    private sealed class OwnedProcess : IDisposable
    {
        public OwnedProcess(Process process, int pid)
        {
            Process = process;
            Pid = pid;
        }

        public Process Process { get; }
        public int Pid { get; }

        public bool IsAlive()
        {
            try { return !Process.HasExited; }
            catch (Exception) { return false; }
        }

        public void Dispose()
        {
            try { Process.Dispose(); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Best-effort Windows Job Object with KILL_ON_JOB_CLOSE. Assigning every
    /// Hub-owned Provider process to this job guarantees they are terminated by
    /// the OS if the Hub process is forcibly killed; external manually started
    /// Providers are never assigned.
    /// </summary>
    private sealed class ProviderJob : IDisposable
    {
        private const int JobObjectExtendedLimitInfoClass = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        private readonly Action<string>? _log;
        private IntPtr _handle;
        private int _assignFailedLogged;

        private ProviderJob(IntPtr handle, Action<string>? log)
        {
            _handle = handle;
            _log = log;
        }

        public static ProviderJob? TryCreate(Action<string>? log)
        {
            IntPtr handle = IntPtr.Zero;
            IntPtr infoPointer = IntPtr.Zero;
            try
            {
                handle = CreateJobObjectW(IntPtr.Zero, null);
                if (handle == IntPtr.Zero) return null;
                var info = new JobObjectExtendedLimitInformation();
                info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
                int size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
                infoPointer = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(info, infoPointer, false);
                if (!SetInformationJobObject(handle, JobObjectExtendedLimitInfoClass, infoPointer, (uint)size))
                {
                    CloseHandle(handle);
                    return null;
                }
                return new ProviderJob(handle, log);
            }
            catch (Exception)
            {
                if (handle != IntPtr.Zero)
                {
                    try { CloseHandle(handle); } catch { /* ignore */ }
                }
                return null;
            }
            finally
            {
                if (infoPointer != IntPtr.Zero) Marshal.FreeHGlobal(infoPointer);
            }
        }

        public void TryAssign(Process process)
        {
            try
            {
                IntPtr handle = _handle;
                if (handle == IntPtr.Zero) return;
                if (!AssignProcessToJobObject(handle, process.Handle))
                {
                    if (Interlocked.Exchange(ref _assignFailedLogged, 1) == 0)
                        _log?.Invoke("supervisor.job_assign_failed");
                }
            }
            catch (Exception)
            {
                if (Interlocked.Exchange(ref _assignFailedLogged, 1) == 0)
                    _log?.Invoke("supervisor.job_assign_failed");
            }
        }

        public void Dispose()
        {
            IntPtr handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (handle == IntPtr.Zero) return;
            try { CloseHandle(handle); } catch { /* ignore */ }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            IntPtr hJob, int infoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
