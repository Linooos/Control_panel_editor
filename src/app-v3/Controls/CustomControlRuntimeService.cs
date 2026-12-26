namespace WinControlBar.App.Controls;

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
        lock (_gate) _processes[id] = p;
        p.Exited += () => { StateChanged?.Invoke(); };
        StateChanged?.Invoke();
        return p;
    }

    public async Task StopAsync(string id)
    {
        ManagedControlProcess? p;
        lock (_gate) _processes.TryGetValue(id, out p);
        if (p != null) await p.StopAsync();
        StateChanged?.Invoke();
    }

    public ManagedControlProcess? GetProcess(string id)
    { lock (_gate) return _processes.TryGetValue(id, out var p) ? p : null; }
    public ControlApprovalRecord? GetRecord(string id)
    { _installer.TryGetRecord(id, out var r); return r; }
    public IReadOnlyList<ControlApprovalRecord> Installed() => _installer.ListRecords();
    public IReadOnlyList<ControlDraftInfo> Drafts() => _store.ListDrafts();

    public void Shutdown()
    {
        ManagedControlProcess[] all;
        lock (_gate) all = _processes.Values.Distinct().ToArray();
        foreach (var p in all) { try { p.StopAsync().GetAwaiter().GetResult(); p.Dispose(); } catch { } }
    }
}
