using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinControlBar.App.Controls;

public enum ManagedControlState { Starting, Running, Stopped, Failed, Tampered }

public sealed record ManagedControlLogLine(string Stream, string Text);

public sealed class ManagedControlLog
{
    private readonly object _gate = new();
    private readonly Queue<ManagedControlLogLine> _ring = new();
    private readonly string _file;
    public ManagedControlLog(string file) { _file = file; }
    public void Append(string stream, string line)
    {
        line = Sanitize(line);
        lock (_gate)
        {
            _ring.Enqueue(new ManagedControlLogLine(stream, line));
            while (_ring.Count > 200) _ring.Dequeue();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string encoded = $"[{stream}] {line}{Environment.NewLine}";
                int bytes = Encoding.UTF8.GetByteCount(encoded);
                if (File.Exists(_file) && new FileInfo(_file).Length + bytes > 256 * 1024)
                    File.Move(_file, _file + ".old", overwrite: true);
                using var fs = new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
                using var w = new StreamWriter(fs, new UTF8Encoding(false));
                w.Write(encoded); w.Flush(); fs.Flush(true);
            }
            catch { /* third-party output must never break lifecycle */ }
        }
    }
    public IReadOnlyList<ManagedControlLogLine> Snapshot()
    { lock (_gate) return _ring.ToArray(); }
    public string? Tail(int maxChars = 8192)
    {
        lock (_gate)
        {
            try { if (!File.Exists(_file)) return null; using var fs = new FileStream(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); fs.Seek(Math.Max(0, fs.Length - 8192), SeekOrigin.Begin); using var r = new StreamReader(fs, Encoding.UTF8); return r.ReadToEnd(); }
            catch { return null; }
        }
    }
    private static string Sanitize(string s)
    {
        var ansi = System.Text.RegularExpressions.Regex.Replace(s, @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07]*(?:\x07|\x1B\\)|[@-_])", "");
        var sb = new StringBuilder(Math.Min(ansi.Length, 3900));
        foreach (char c in ansi)
        {
            if (c == '\t' || (c >= 0x20 && c != 0x7f && !(c >= 0x80 && c <= 0x9f))) sb.Append(c);
            if (sb.Length >= 2048) break;
        }
        return sb.ToString();
    }
}

public sealed record ManagedStartResult(bool Ok, string Code, ManagedControlProcess? Process);

public sealed class ManagedControlProcess
{
    private IntPtr _job, _process, _readOut, _readErr;
    private readonly string _runDir;
    private int _state;
    private int _exitCode;
    internal ManagedControlProcess(IntPtr job, IntPtr process, IntPtr readOut, IntPtr readErr, int pid,
        ManagedControlLog log, Func<bool> elevated, string runDir)
    {
        _job = job; _process = process; _readOut = readOut; _readErr = readErr; Pid = pid; Log = log; _runDir = runDir;
    }
    public int Pid { get; }
    public ManagedControlLog Log { get; }
    public ManagedControlState State => (ManagedControlState)Volatile.Read(ref _state);
    public int? ExitCode => State is ManagedControlState.Stopped or ManagedControlState.Failed ? Volatile.Read(ref _exitCode) : null;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public event Action? Exited;

    internal void MarkRunning() { if (State == ManagedControlState.Starting) Volatile.Write(ref _state, (int)ManagedControlState.Running); }
    internal void BeginPumps()
    {
        _ = Task.Run(() => PumpAsync(_readOut, "stdout"));
        _ = Task.Run(() => PumpAsync(_readErr, "stderr"));
    }
    private async Task PumpAsync(IntPtr handle, string stream)
    {
        try
        {
            using var fs = new FileStream(new SafeFileHandle(handle, ownsHandle: true), FileAccess.Read, 4096, isAsync: false);
            using var r = new StreamReader(fs, new UTF8Encoding(false, false), false, 4096);
            char[] buf = new char[1024];
            var line = new StringBuilder();
            while (true)
            {
                int n = await r.ReadAsync(buf.AsMemory(0, buf.Length)).ConfigureAwait(false);
                if (n <= 0) break;
                for (int i = 0; i < n; i++)
                {
                    char c = buf[i];
                    if (c == '\n') { Log.Append(stream, line.ToString().TrimEnd('\r')); line.Clear(); }
                    else
                    {
                        line.Append(c);
                        if (line.Length >= 2048) { Log.Append(stream, line.ToString()); line.Clear(); }
                    }
                }
            }
            if (line.Length > 0) Log.Append(stream, line.ToString());
        }
        catch { }
    }
    public async Task<ManagedControlState> WaitForExitAsync(CancellationToken ct = default)
    {
        while (State is ManagedControlState.Starting or ManagedControlState.Running)
        {
            if (Native.GetExitCodeProcess(_process, out uint code) && code != 259)
            {
                Volatile.Write(ref _exitCode, unchecked((int)code));
                if (State == ManagedControlState.Running)
                    Volatile.Write(ref _state, (int)(code == 0 ? ManagedControlState.Stopped : ManagedControlState.Failed));
                Exited?.Invoke();
                break;
            }
            await Task.Delay(40, ct).ConfigureAwait(false);
        }
        return State;
    }
    public async Task StopAsync()
    {
        if (State is ManagedControlState.Stopped or ManagedControlState.Failed or ManagedControlState.Tampered) return;
        // Cooperative marker under the per-run private directory. It is only
        // an advisory hint; untrusted code may ignore it.
        try { await File.WriteAllTextAsync(Path.Combine(_runDir, "stop.requested"), "1").ConfigureAwait(false); } catch { }
        var wait = WaitForExitAsync();
        var first = await Task.WhenAny(wait, Task.Delay(2000)).ConfigureAwait(false);
        if (first != wait)
        {
            Native.TerminateJobObject(_job, 1);
            await Task.WhenAny(wait, Task.Delay(3000)).ConfigureAwait(false);
            // Operator-initiated termination is a successful stop even though
            // the OS termination exit code is nonzero.
            Volatile.Write(ref _state, (int)ManagedControlState.Stopped);
        }
        if ((State is ManagedControlState.Starting or ManagedControlState.Running) && Native.GetExitCodeProcess(_process, out uint code) && code != 259)
        {
            Volatile.Write(ref _exitCode, unchecked((int)code));
            Volatile.Write(ref _state, (int)ManagedControlState.Stopped);
            Exited?.Invoke();
        }
        // Closing the job kills any descendants still alive and releases limits.
        CloseHandle(ref _job);
    }
    public void Dispose()
    {
        if (State is ManagedControlState.Starting or ManagedControlState.Running)
        {
            Native.TerminateJobObject(_job, 1);
            Volatile.Write(ref _state, (int)ManagedControlState.Stopped);
            Exited?.Invoke();
        }
        CloseHandle(ref _process);
        CloseHandle(ref _job);
        CloseHandle(ref _readOut);
        CloseHandle(ref _readErr);
    }
    private static void CloseHandle(ref IntPtr h)
    {
        IntPtr x = Interlocked.Exchange(ref h, IntPtr.Zero);
        if (x != IntPtr.Zero) Native.Close(x);
    }
}

public sealed class ControlProcessLauncher
{
    private readonly ControlInstaller _installer;
    private readonly Func<bool> _elevated;
    public ControlProcessLauncher(ControlInstaller installer, Func<bool>? elevated = null)
    { _installer = installer; _elevated = elevated ?? Mcp.McpRuntimeService.IsProcessElevated; }

    public ManagedStartResult Start(ControlApprovalRecord record, string? runRoot = null)
    {
        if (_elevated()) return new(false, "elevated_refused", null);
        if (!_installer.VerifyInstalled(record, out var vcode)) return new(false, vcode, null);
        if (record.Argv.Count < 10 || !Path.IsPathFullyQualified(record.Argv[0]) ||
            !string.Equals(record.Argv[0], record.Runtime.AbsolutePath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(record.Cwd, record.InstalledDir, StringComparison.OrdinalIgnoreCase))
            return new(false, "record_mismatch", null);
        string root = runRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinControlBar", "v3", "runs");
        string runDir = Path.Combine(root, record.Id + "-" + Guid.NewGuid().ToString("N")[..8]);
        string tempDir = Path.Combine(runDir, "temp");
        try { Directory.CreateDirectory(tempDir); } catch { return new(false, "run_dir_failed", null); }
        var log = new ManagedControlLog(Path.Combine(runDir, "control.log"));
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["WINDIR"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ["PATH"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            ["TEMP"] = tempDir, ["TMP"] = tempDir,
            ["WCB_V2_HUB_FILE"] = record.HubFile,
            ["PYTHONIOENCODING"] = "utf-8"
        };
        var started = Native.SpawnSuspended(record.Argv, record.Cwd, env, out int pid, out string error);
        if (started == null) return new(false, error, null);
        var p = new ManagedControlProcess(started.Value.Job, started.Value.Process, started.Value.Out, started.Value.Err, pid, log, _elevated, runDir);
        p.MarkRunning(); p.BeginPumps();
        _ = p.WaitForExitAsync();
        return new(true, "running", p);
    }
}

internal static class Native
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    private const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x100;
    private const uint JOB_OBJECT_LIMIT_JOB_MEMORY = 0x200;
    private const uint CREATE_SUSPENDED = 0x4, CREATE_UNICODE_ENVIRONMENT = 0x400, CREATE_NO_WINDOW = 0x08000000;
    private const int STARTF_USESTDHANDLES = 0x100;
    private const uint GENERIC_READ = 0x80000000, FILE_SHARE_READ = 1, OPEN_EXISTING = 3, FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint HANDLE_FLAG_INHERIT = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BASIC_LIMIT
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; public uint ActiveProcessLimit;
        public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)]
    private struct EXTENDED_LIMIT
    {
        public BASIC_LIMIT Basic; public IO_COUNTERS Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)] public static extern bool Close(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out IntPtr r, out IntPtr w, ref SECURITY_ATTRIBUTES sa, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr sa, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int cls, ref EXTENDED_LIMIT info, int len);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint disp, uint flags, IntPtr template);
    private static readonly IntPtr Invalid = new(-1);

    private static string Quote(string a)
    {
        if (a.Length > 0 && a.All(c => !char.IsWhiteSpace(c) && c != '"')) return a;
        var sb = new StringBuilder("\""); int bs = 0;
        foreach (char c in a)
        {
            if (c == '\\') { bs++; continue; }
            if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; continue; }
            if (bs > 0) { sb.Append('\\', bs); bs = 0; }
            sb.Append(c);
        }
        sb.Append('\\', bs * 2); sb.Append('"'); return sb.ToString();
    }

    public static (IntPtr Job, IntPtr Process, IntPtr Out, IntPtr Err)? SpawnSuspended(List<string> argv,
        string cwd, IDictionary<string, string> env, out int pid, out string error)
    {
        pid = 0; error = "spawn_failed"; IntPtr job = IntPtr.Zero, proc = IntPtr.Zero, thread = IntPtr.Zero;
        IntPtr outR = IntPtr.Zero, outW = IntPtr.Zero, errR = IntPtr.Zero, errW = IntPtr.Zero, nul = IntPtr.Zero;
        bool success = false;
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = 1 };
            if (!CreatePipe(out outR, out outW, ref sa, 4096) || !CreatePipe(out errR, out errW, ref sa, 4096))
                return null;
            SetHandleInformation(outR, HANDLE_FLAG_INHERIT, 0); SetHandleInformation(errR, HANDLE_FLAG_INHERIT, 0);
            nul = CreateFileW("NUL", GENERIC_READ, FILE_SHARE_READ, ref sa, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) { error = "job_create_failed"; return null; }
            var lim = new EXTENDED_LIMIT();
            lim.Basic.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_PROCESS_MEMORY | JOB_OBJECT_LIMIT_JOB_MEMORY;
            lim.ProcessMemoryLimit = (UIntPtr)(256UL * 1024 * 1024);
            lim.JobMemoryLimit = (UIntPtr)(512UL * 1024 * 1024);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref lim, Marshal.SizeOf<EXTENDED_LIMIT>()))
            { error = "job_limit_failed"; return null; }
            byte[] block;
            using (var ms = new MemoryStream())
            {
                foreach (var kv in env)
                {
                    byte[] b = Encoding.Unicode.GetBytes(kv.Key + "=" + kv.Value + "\0"); ms.Write(b);
                }
                ms.Write(new byte[] { 0, 0 }); block = ms.ToArray();
            }
            IntPtr envPtr = Marshal.AllocHGlobal(block.Length);
            Marshal.Copy(block, 0, envPtr, block.Length);
            try
            {
                string cmd = string.Join(" ", argv.Select(Quote));
                var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_USESTDHANDLES, hStdInput = nul, hStdOutput = outW, hStdError = errW };
                var sb = new StringBuilder(cmd);
                if (!CreateProcessW(argv[0], sb, IntPtr.Zero, IntPtr.Zero, true,
                        CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW, envPtr, cwd, ref si, out var pi))
                { error = "create_process_failed_" + Marshal.GetLastWin32Error(); return null; }
                proc = pi.hProcess; thread = pi.hThread; pid = pi.dwProcessId;
            }
            finally { Marshal.FreeHGlobal(envPtr); }
            if (!AssignProcessToJobObject(job, proc))
            { error = "job_assign_failed_" + Marshal.GetLastWin32Error(); TerminateProcess(proc, 1); return null; }
            if (ResumeThread(thread) == unchecked((uint)-1))
            { error = "resume_failed_" + Marshal.GetLastWin32Error(); TerminateJobObject(job, 1); return null; }
            Close(thread); thread = IntPtr.Zero;
            Close(outW); Close(errW); Close(nul);
            outW = errW = nul = IntPtr.Zero;
            success = true;
            return (job, proc, outR, errR);
        }
        finally
        {
            if (!success)
            {
                if (job != IntPtr.Zero) { TerminateJobObject(job, 1); Close(job); }
                if (thread != IntPtr.Zero) Close(thread);
                if (proc != IntPtr.Zero) { TerminateProcess(proc, 1); Close(proc); }
                if (outW != IntPtr.Zero) Close(outW); if (errW != IntPtr.Zero) Close(errW);
                if (nul != IntPtr.Zero) Close(nul);
                if (outR != IntPtr.Zero) Close(outR); if (errR != IntPtr.Zero) Close(errR);
            }
        }
    }
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr p, uint code);
}
