namespace WinControlBar.App.Controls;

public sealed class ControlRunRecord
{
    public string Id { get; set; } = "";
    public int Pid { get; set; }
    public string State { get; set; } = "";
    public string StartedAt { get; set; } = "";
    public string? ExitedAt { get; set; }
    public int? ExitCode { get; set; }
    public string? ErrorCode { get; set; }
}

/// <summary>
/// App-session coordinator for approved custom controls. Runtime selection,
/// approval and running are explicit Operator actions; nothing auto-starts.
/// </summary>
public sealed class CustomControlRuntimeService
{
    private readonly object _gate = new();
    private readonly CustomControlStore _store;
    private readonly ControlInstaller _installer;
    private readonly ControlProcessLauncher _launcher;
    private readonly Func<bool> _elevated;
    private readonly string _payloadDir, _launcherPath, _hubFile;
    private readonly Dictionary<string, ManagedControlProcess> _processes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ControlRunRecord> _runs = new(StringComparer.Ordinal);
    private readonly string _runsFile;
    private ControlRuntimeInfo? _runtime;
    private string? _lastError;

    public event Action? StateChanged;

    public CustomControlRuntimeService(string? authoringRoot = null, string? stateDir = null,
        string? installedRoot = null, string? hubFile = null, string? payloadDir = null,
        string? launcherPath = null, string? runRoot = null, Func<bool>? elevated = null)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _hubFile = hubFile ?? Path.Combine(local, "WinControlBarDeck", "v2", "hub.json");
        string state = stateDir ?? Path.Combine(local, "WinControlBar", "v3");
        _runsFile = Path.Combine(state, "runs.json");
        try
        {
            if (File.Exists(_runsFile))
            {
                var loaded = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, ControlRunRecord>>(File.ReadAllBytes(_runsFile));
                if (loaded != null)
                {
                    _runs = new(loaded, StringComparer.Ordinal);
                    bool changed = false;
                    foreach (var r in _runs.Values.Where(r => r.State == "running" || r.State == "starting"))
                    {
                        r.State = "failed"; r.ErrorCode = "app_exit_unknown"; r.ExitedAt = DateTimeOffset.UtcNow.UtcDateTime.ToString("O"); changed = true;
                    }
                    if (changed) SaveRunsLocked();
                }
            }
        }
        catch { _lastError = "runs_corrupt"; _runs.Clear(); }
        _store = new CustomControlStore(authoringRoot ?? Path.Combine(local, "WinControlBarDeck", "authoring"), state);
        _installer = new ControlInstaller(_store, installedRoot ?? Path.Combine(local, "WinControlBarDeck", "custom-controls"), state, _hubFile, elevated);
        _launcher = new ControlProcessLauncher(_installer, elevated);
        _elevated = elevated ?? Mcp.McpRuntimeService.IsProcessElevated;
        _payloadDir = payloadDir ?? Path.Combine(AppContext.BaseDirectory, "controls", "sdk");
        _launcherPath = launcherPath ?? Path.Combine(AppContext.BaseDirectory, "controls", "launcher.py");
        RunRoot = runRoot ?? Path.Combine(local, "WinControlBar", "v3", "runs");
    }

    public string RunRoot { get; }
    public CustomControlStore Store => _store;
    public ControlRuntimeInfo? SelectedRuntime { get { lock (_gate) return _runtime; } }
    public string? LastErrorCode { get { lock (_gate) return _lastError; } }
    public bool IsElevated => _elevated();

    public async Task<bool> SelectRuntimeAsync(string path)
    {
        var result = await ControlRuntimeProbe.ProbeAsync(path);
        lock (_gate)
        {
            if (!result.Ok || result.Runtime == null)
            {
                _lastError = "_" + result.Code;
                return false;
            }
            _runtime = result.Runtime;
            _lastError = null;
        }
        StateChanged?.Invoke();
        return true;
    }

    public ControlApprovalRecord? Approve(string id, string baseSha, out string errorCode)
    {
        errorCode = "";
        if (_elevated()) { errorCode = "elevated_refused"; return null; }
        ControlRuntimeInfo? runtime;
        lock (_gate)
        {
            runtime = _runtime;
            if (_processes.TryGetValue(id, out var active) &&
                active.State is ManagedControlState.Starting or ManagedControlState.Running)
            { errorCode = "control_running"; return null; }
        }
        if (runtime == null) { errorCode = "runtime_not_selected"; return null; }
        try
        {
            string payloadSha = ControlInstaller.ComputeDirectorySha(_payloadDir);
            string launcherSha = Sha256File(_launcherPath);
            var sdk = new ControlSdkInfo(2, "3.0.0", _payloadDir, payloadSha, _launcherPath, launcherSha);
            var rec = _installer.ApproveAndInstall(id, baseSha, runtime, sdk);
            StateChanged?.Invoke();
            return rec;
        }
        catch (ControlStoreException ex) { errorCode = ex.Code; return null; }
        catch { errorCode = "approve_failed"; return null; }
    }

    private static string Sha256File(string path) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    public ManagedControlProcess? Start(string id, out string errorCode)
    {
        errorCode = "";
        if (_elevated()) { errorCode = "elevated_refused"; return null; }
        ControlApprovalRecord? rec;
        ControlRuntimeInfo? selected;
        lock (_gate)
        {
            if (_processes.TryGetValue(id, out var existing) &&
                existing.State is ManagedControlState.Starting or ManagedControlState.Running)
            { errorCode = "already_running"; return null; }
            selected = _runtime;
            if (selected == null) { errorCode = "runtime_not_selected"; return null; }
            if (!_installer.TryGetRecord(id, out rec) || rec == null) { errorCode = "approval_missing"; return null; }
            if (!string.Equals(rec.Runtime.AbsolutePath, selected.AbsolutePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(rec.Runtime.Sha256, selected.Sha256, StringComparison.OrdinalIgnoreCase))
            { errorCode = "runtime_changed_reapproval_required"; return null; }
        }
        var started = _launcher.Start(rec, RunRoot);
        if (!started.Ok || started.Process == null) { errorCode = started.Code; return null; }
        var p = started.Process;
        lock (_gate)
        {
            _processes[id] = p;
            _runs[id] = new ControlRunRecord { Id = id, Pid = p.Pid, State = "running", StartedAt = p.StartedAt.UtcDateTime.ToString("O") };
            SaveRunsLocked();
        }
        p.Exited += () => { UpdateRunExit(id, p); StateChanged?.Invoke(); };
        if (p.State is ManagedControlState.Stopped or ManagedControlState.Failed) UpdateRunExit(id, p);
        StateChanged?.Invoke();
        return p;
    }

    public async Task StopAsync(string id)
    {
        ManagedControlProcess? p;
        lock (_gate) _processes.TryGetValue(id, out p);
        if (p != null) await p.StopAsync();
        if (p != null) UpdateRunExit(id, p);
        StateChanged?.Invoke();
    }

    public ManagedControlProcess? GetProcess(string id)
    { lock (_gate) return _processes.TryGetValue(id, out var p) ? p : null; }
    public ControlApprovalRecord? GetRecord(string id)
    { _installer.TryGetRecord(id, out var r); return r; }
    public IReadOnlyList<ControlApprovalRecord> Installed() => _installer.ListRecords();
    public IReadOnlyList<ControlDraftInfo> Drafts() => _store.ListDrafts();

    public ControlRunRecord? GetRun(string id)
    { lock (_gate) return _runs.TryGetValue(id, out var r) ? CloneRun(r) : null; }
    public IReadOnlyList<ControlRunRecord> Runs()
    { lock (_gate) return _runs.Values.Select(CloneRun).ToArray(); }
    private static ControlRunRecord CloneRun(ControlRunRecord r) => new()
    {
        Id = r.Id, Pid = r.Pid, State = r.State, StartedAt = r.StartedAt, ExitedAt = r.ExitedAt,
        ExitCode = r.ExitCode, ErrorCode = r.ErrorCode
    };

    private void UpdateRunExit(string id, ManagedControlProcess p)
    {
        lock (_gate)
        {
            if (!_runs.TryGetValue(id, out var r) || r.Pid != p.Pid) return;
            if (r.State != "running" && r.State != "starting") return;
            r.State = p.State switch
            {
                ManagedControlState.Stopped => "stopped",
                ManagedControlState.Failed => "failed",
                ManagedControlState.Tampered => "tampered",
                _ => "failed"
            };
            r.ExitCode = p.ExitCode;
            r.ExitedAt = DateTimeOffset.UtcNow.UtcDateTime.ToString("O");
            if (r.State == "failed" && r.ExitCode == null) r.ErrorCode = "app_exit_unknown";
            SaveRunsLocked();
        }
    }

    public bool Uninstall(string id, out string errorCode)
    {
        errorCode = "";
        if (_elevated()) { errorCode = "elevated_refused"; return false; }
        ManagedControlProcess? old = null;
        lock (_gate)
        {
            if (_processes.TryGetValue(id, out var p) &&
                p.State is ManagedControlState.Starting or ManagedControlState.Running)
            { errorCode = "control_running"; return false; }
        }
        try { _installer.Uninstall(id); old = GetProcess(id); }
        catch (ControlStoreException ex) { errorCode = ex.Code; return false; }
        catch { errorCode = "uninstall_failed"; return false; }
        old?.Dispose();
        lock (_gate)
        {
            _processes.Remove(id);
            if (_runs.Remove(id)) SaveRunsLocked();
        }
        StateChanged?.Invoke();
        return true;
    }

    private void SaveRunsLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_runsFile)!);
            byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(_runs, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            string tmp = _runsFile + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                { fs.Write(bytes); fs.Flush(true); }
                File.Move(tmp, _runsFile, overwrite: true);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }
        catch { /* lifecycle state remains in memory; file persistence is best effort */ }
    }

    public void Shutdown()
    {
        ManagedControlProcess[] all;
        lock (_gate) all = _processes.Values.Distinct().ToArray();
        foreach (var p in all) { try { p.StopAsync().GetAwaiter().GetResult(); p.Dispose(); } catch { } }
    }
}
