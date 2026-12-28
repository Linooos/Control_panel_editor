using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using WinControlBar.App.Models;
using WinControlBar.App.Services;
using WinControlBar.Hub.Core.Runtime;

internal static class Program
{
    private static int _checks;
    private static readonly List<string> Failures = new();
    private static string _root = "";

    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        _root = FindRepoRoot();
        try
        {
            TestConfigDefaultsAndMigration();
            TestDiscoveryProbeAndLegacyFallback();
            TestServiceStateMapping();
            TestButtonAvailability();
            TestExecutableCandidatesAndStartInfo();
            TestHookStateMappingAndCopy();
            TestFakeHubHttpRefresh();
            TestStartAsyncBranches();
            TestAutostartParsingAndRunner();
            TestHubProgramAutostartCliHelpers();
            TestSourceContracts();
            TestLocalizationKeys();
        }
        catch (Exception ex)
        {
            Failures.Add("UNCAUGHT: " + ex);
        }
        Console.WriteLine($"v4 app lifecycle: {_checks - Failures.Count}/{_checks} checks passed");
        foreach (string failure in Failures) Console.WriteLine("FAIL: " + failure);
        return Failures.Count == 0 ? 0 : 1;
    }

    private static void Check(bool ok, string what)
    {
        _checks++;
        if (!ok) Failures.Add(what);
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcb-v4-lifecycle-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Hex(char c) => new(c, 64);

    // ------------------------------------------------------------------ config
    private static void TestConfigDefaultsAndMigration()
    {
        var fresh = new AppConfig();
        Check(!fresh.MinimizeToTray, "config: MinimizeToTray defaults false");
        Check(!fresh.ShowTrayIcon, "config: ShowTrayIcon defaults false");
        Check(fresh.HubAutoStart, "config: HubAutoStart defaults true");

        string dir = TempDir();
        try
        {
            var svc = new ConfigService(dir);
            Check(!svc.Current.MinimizeToTray && !svc.Current.ShowTrayIcon, "config: fresh persisted non-resident defaults");
            Check(svc.Current.HubAutoStart, "config: fresh hubAutoStart persisted true");
            string raw = File.ReadAllText(Path.Combine(dir, "config.json"));
            Check(raw.Contains("\"minimizeToTray\": false", StringComparison.Ordinal) &&
                  raw.Contains("\"showTrayIcon\": false", StringComparison.Ordinal) &&
                  raw.Contains("\"hubAutoStart\": true", StringComparison.Ordinal),
                "config: fresh JSON writes new defaults");
        }
        finally { Directory.Delete(dir, true); }

        string legacyDir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(legacyDir, "config.json"), "{\"enabled\":true,\"maxVisibleRows\":3}");
            var legacy = new ConfigService(legacyDir);
            Check(!legacy.Current.MinimizeToTray, "config: legacy config missing minimizeToTray defaults false");
            Check(!legacy.Current.ShowTrayIcon, "config: legacy config missing showTrayIcon defaults false");
            Check(legacy.Current.HubAutoStart, "config: legacy config missing hubAutoStart defaults true");
        }
        finally { Directory.Delete(legacyDir, true); }

        string explicitDir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(explicitDir, "config.json"),
                "{\"minimizeToTray\":true,\"showTrayIcon\":true,\"hubAutoStart\":false}");
            var explicitSvc = new ConfigService(explicitDir);
            Check(explicitSvc.Current.MinimizeToTray, "config: explicit minimizeToTray true preserved");
            Check(explicitSvc.Current.ShowTrayIcon, "config: explicit showTrayIcon true preserved");
            Check(!explicitSvc.Current.HubAutoStart, "config: explicit hubAutoStart false preserved");
            explicitSvc.Save(notifyHook: false);
            var reread = new ConfigService(explicitDir);
            Check(reread.Current.MinimizeToTray && reread.Current.ShowTrayIcon && !reread.Current.HubAutoStart,
                "config: explicit choices survive save/reload");
        }
        finally { Directory.Delete(explicitDir, true); }
    }

    // ------------------------------------------------------------------ discovery
    private static void TestDiscoveryProbeAndLegacyFallback()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "hub.json");
            HubDiscoveryInfo missing = HubDiscoveryProbe.Probe(path);
            Check(!missing.Exists && !missing.IsNative, "probe: missing discovery");
            Check(!HubLifecycleRules.ShouldUseLegacyInjector(missing), "legacy fallback off when no discovery");

            WriteDiscovery(path, 8765, manageToken: null, runtime: null);
            HubDiscoveryInfo legacy = HubDiscoveryProbe.Probe(path);
            Check(legacy.Exists && legacy.IsApi2 && !legacy.IsNative && !legacy.HasManageToken, "probe: legacy hub detected");
            Check(HubLifecycleRules.ShouldUseLegacyInjector(legacy), "legacy fallback only for legacy discovery");

            WriteDiscovery(path, 8765, manageToken: Hex('d'), runtime: "wincontrolbar-hub-native");
            HubDiscoveryInfo nativeNative = HubDiscoveryProbe.Probe(path);
            Check(nativeNative.Exists && nativeNative.IsNative && nativeNative.HasManageToken, "probe: native runtime name detected");
            Check(!HubLifecycleRules.ShouldUseLegacyInjector(nativeNative), "legacy fallback off for native discovery");

            WriteDiscovery(path, 8765, manageToken: Hex('d'), runtime: "csharp");
            Check(HubDiscoveryProbe.Probe(path).IsNative, "probe: csharp runtime alias detected");

            WriteDiscovery(path, 8765, manageToken: "abc", runtime: "wincontrolbar-hub-native");
            Check(!HubDiscoveryProbe.Probe(path).IsNative, "probe: malformed manageToken is not native");

            WriteDiscovery(path, 8765, manageToken: new string('A', 64), runtime: "wincontrolbar-hub-native");
            Check(!HubDiscoveryProbe.Probe(path).IsNative, "probe: uppercase manageToken rejected");

            File.WriteAllText(path, "{ not json");
            HubDiscoveryInfo invalid = HubDiscoveryProbe.Probe(path);
            Check(invalid.Exists && !invalid.IsNative, "probe: invalid discovery is not native");
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ state mapping
    private static void TestServiceStateMapping()
    {
        HubDiscoveryInfo native = new(true, true, true, true, "wincontrolbar-hub-native");
        HubDiscoveryInfo missing = HubDiscoveryInfo.Missing;
        HubStatusView csharp = new() { Name = "wincontrolbar-hub-native", Runtime = "csharp", RuntimeApiVersion = 1 };
        Check(HubLifecycleRules.MapServiceState(true, csharp, null, native) == HubServiceState.Running, "map: csharp native status is Running");
        Check(HubLifecycleRules.MapServiceState(true, new HubStatusView { Name = "wincontrolbar-hub-native", Runtime = "python", RuntimeApiVersion = 1 }, null, native) == HubServiceState.VersionUnsupported, "map: wrong runtime is unsupported");
        Check(HubLifecycleRules.MapServiceState(true, new HubStatusView { Name = "wincontrolbar-hub-native", Runtime = "csharp", RuntimeApiVersion = 2 }, null, native) == HubServiceState.VersionUnsupported, "map: wrong api version unsupported");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.NoDiscovery, missing) == HubServiceState.NotRunning, "map: no discovery is NotRunning");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.ManageUnavailable, new HubDiscoveryInfo(true, true, false, false, "")) == HubServiceState.LegacyUnsupported, "map: manage_unavailable is LegacyUnsupported");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.InvalidDiscovery, native) == HubServiceState.Unreachable, "map: invalid discovery unreachable");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.ConnectFailed, native) == HubServiceState.Unreachable, "map: connect failed unreachable");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.Timeout, missing) == HubServiceState.Unreachable, "map: timeout unreachable");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.InvalidResponse, native) == HubServiceState.VersionUnsupported, "map: invalid response version unsupported");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.Unauthorized, native) == HubServiceState.VersionUnsupported, "map: unauthorized version unsupported");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.TokenRoleForbidden, native) == HubServiceState.VersionUnsupported, "map: role forbidden version unsupported");
        Check(HubLifecycleRules.MapServiceState(false, null, HubControlCodes.RequestFailed, native) == HubServiceState.Unreachable, "map: request failed unreachable");
    }

    private static void TestButtonAvailability()
    {
        Check(HubLifecycleRules.CanStart(HubServiceState.NotRunning, true), "buttons: can start when not running with exe");
        Check(HubLifecycleRules.CanStart(HubServiceState.Unreachable, true), "buttons: can start when stale discovery unreachable");
        Check(!HubLifecycleRules.CanStart(HubServiceState.NotRunning, false), "buttons: cannot start without exe");
        Check(!HubLifecycleRules.CanStart(HubServiceState.Running, true), "buttons: cannot start when already running");
        Check(!HubLifecycleRules.CanStart(HubServiceState.Starting, true), "buttons: cannot start while starting");
        Check(!HubLifecycleRules.CanStart(HubServiceState.LegacyUnsupported, true), "buttons: cannot start second instance beside legacy");
        Check(!HubLifecycleRules.CanStart(HubServiceState.VersionUnsupported, true), "buttons: cannot start beside unsupported version");
        Check(HubLifecycleRules.CanUseHookActions(HubServiceState.Running, false), "buttons: hook actions enabled with native hub");
        Check(HubLifecycleRules.CanUseHookActions(HubServiceState.NotRunning, true), "buttons: hook actions enabled in legacy mode");
        Check(!HubLifecycleRules.CanUseHookActions(HubServiceState.NotRunning, false), "buttons: hook actions disabled without hub");
        Check(!HubLifecycleRules.CanUseHookActions(HubServiceState.LegacyUnsupported, false), "buttons: hook actions disabled for managed legacy state");
        var notRunning = new HubServiceSnapshot { State = HubServiceState.NotRunning };
        Check(!notRunning.CanStart && !notRunning.HasNativeStatus && notRunning.CanRefresh, "snapshot: not running flags");
        var starting = new HubServiceSnapshot { State = HubServiceState.Starting };
        Check(!starting.CanStart && !starting.CanRefresh, "snapshot: starting disables refresh/start");
    }

    // ------------------------------------------------------------------ executable
    private static void TestExecutableCandidatesAndStartInfo()
    {
        string dir = TempDir();
        try
        {
            IReadOnlyList<string> simple = HubLifecycleRules.BuildExecutableCandidates(dir);
            Check(simple.Count >= 2 &&
                  simple[0] == Path.Combine(dir, "native-hub", "WinControlBar.Hub.exe") &&
                  simple[1] == Path.Combine(dir, "WinControlBar.Hub.exe"),
                "exe: native-hub then app base candidates first");

            string repoRoot = Path.Combine(dir, "repo");
            string appBase = Path.Combine(repoRoot, "src", "app-v3", "bin", "Release", "net10.0-windows");
            Directory.CreateDirectory(Path.Combine(repoRoot, "src", "hub-native", "WinControlBar.Hub"));
            Directory.CreateDirectory(appBase);
            File.WriteAllText(Path.Combine(repoRoot, "src", "hub-native", "WinControlBar.Hub", "WinControlBar.Hub.csproj"), "<Project/>");
            IReadOnlyList<string> repo = HubLifecycleRules.BuildExecutableCandidates(appBase);
            string expectedDev = Path.Combine(repoRoot, "src", "hub-native", "WinControlBar.Hub", "bin", "Release", "net10.0-windows", "WinControlBar.Hub.exe");
            Check(repo.Contains(expectedDev, StringComparer.OrdinalIgnoreCase), "exe: repo dev build candidate included");
            Check(!repo.Any(p => p.Contains("token", StringComparison.OrdinalIgnoreCase)), "exe: candidates carry no token");

            string shippedDir = Path.Combine(repoRoot, "dist", "wincontrolbar");
            Directory.CreateDirectory(Path.Combine(shippedDir, "native-hub"));
            string shippedExe = Path.Combine(shippedDir, "native-hub", "WinControlBar.Hub.exe");
            File.WriteAllText(shippedExe, "stub");
            Check(HubLifecycleRules.LocateExecutable(shippedDir) == shippedExe, "exe: shipped native-hub path located first");

            ProcessStartInfo psi = HubLifecycleRules.BuildStartInfo(shippedExe);
            Check(psi.FileName == shippedExe, "startinfo: full exe path");
            Check(psi.Arguments == "--background", "startinfo: only --background argument");
            Check(!psi.UseShellExecute && psi.CreateNoWindow, "startinfo: detached no-window process");
            Check(psi.WorkingDirectory == Path.Combine(shippedDir, "native-hub"), "startinfo: working dir is exe dir");
            Check(psi.ArgumentList.Count == 0, "startinfo: no extra argument list entries");
            Check(!psi.Arguments.Contains("token", StringComparison.OrdinalIgnoreCase) &&
                  !psi.Arguments.Contains("password", StringComparison.OrdinalIgnoreCase) &&
                  !psi.Arguments.Contains("--port", StringComparison.OrdinalIgnoreCase) &&
                  !psi.Arguments.Contains("--state-dir", StringComparison.OrdinalIgnoreCase),
                "startinfo: no secrets/options on command line");
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ hook state
    private static void TestHookStateMappingAndCopy()
    {
        Check(HubLifecycleRules.MapHookState(null, false) == HubHookUiState.NotRunning, "hook: null is not running");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = false }, false) == HubHookUiState.Disabled, "hook: disabled");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = true }, true) == HubHookUiState.Connected, "hook: injected + bridge connected");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = true }, false) == HubHookUiState.InjectedWaiting, "hook: injected awaiting bridge");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = null }, false) == HubHookUiState.WaitingForWindow, "hook: no target yet");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "target_not_found" }, false) == HubHookUiState.WaitingForWindow, "hook: target_not_found maps to waiting");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "hook_dll_missing" }, false) == HubHookUiState.MissingComponent, "hook: missing dll");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "explorer_restart_guard" }, false) == HubHookUiState.PausedByGuard, "hook: explorer guard");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "injection_failed" }, false) == HubHookUiState.Failed, "hook: injection failed");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "injection_exception" }, false) == HubHookUiState.Failed, "hook: injection exception");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "supervisor_error" }, false) == HubHookUiState.Failed, "hook: supervisor error");
        Check(HubLifecycleRules.MapHookState(new HubHookStatus { Enabled = true, Injected = false, LastError = "some_internal_code" }, false) == HubHookUiState.WaitingForWindow, "hook: unknown code does not leak, maps to waiting");

        foreach (HubHookUiState state in Enum.GetValues<HubHookUiState>())
        {
            string key = HubLifecycleRules.HookStateCopyKey(state);
            Check(key.StartsWith("eng_hub_", StringComparison.Ordinal), "hook copy key family: " + state);
            Check(Loc.T(key) != key, "hook copy resolves for " + state);
        }
    }

    // ------------------------------------------------------------------ fake HTTP
    private static void TestFakeHubHttpRefresh()
    {
        string dir = TempDir();
        try
        {
            string discovery = Path.Combine(dir, "hub.json");
            using var server = new FakeHubServer();
            server.Body = BuildStatusJson();
            WriteDiscovery(discovery, server.Port, Hex('d'), "wincontrolbar-hub-native");

            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => null,
                       startTimeout: TimeSpan.FromMilliseconds(200),
                       pollInterval: TimeSpan.FromMilliseconds(40)))
            {
                HubServiceSnapshot snap = service.RefreshAsync().GetAwaiter().GetResult();
                Check(snap.State == HubServiceState.Running, "fake http: native hub status is Running");
                Check(snap.HasNativeStatus && snap.Status != null, "fake http: status attached");
                Check(snap.Status!.Hook.Enabled && snap.Status.Hook.Injected && snap.Status.Hook.TargetPid == 4321, "fake http: hook enabled/injected/targetPid parsed");
                Check(snap.Status.Hook.LastError == null, "fake http: hook lastError parsed (null)");
                Check(snap.Status.Bridge.HookConnected, "fake http: bridge connected parsed");
                Check(!snap.CanStart, "fake http: cannot start when running");
                Check(!snap.HubExeAvailable, "fake http: exe availability false when locator null");
            }

            // Hook lastError round-trips without being shown as a raw code.
            server.Body = BuildStatusJson(injected: false, targetPid: null, hookLastError: "hook_dll_missing");
            using (var service = new HubLifecycleService(discovery, executableLocator: () => null))
            {
                HubServiceSnapshot snap = service.RefreshAsync().GetAwaiter().GetResult();
                Check(snap.State == HubServiceState.Running, "fake http: running with hook error");
                Check(snap.Status!.Hook.LastError == "hook_dll_missing", "fake http: hook lastError parsed");
                Check(HubLifecycleRules.MapHookState(snap.Status.Hook, false) == HubHookUiState.MissingComponent, "fake http: hook lastError maps to missing component");
            }

            // Unsupported status shape/runtime.
            server.Body = BuildStatusJson(runtime: "python");
            using (var service = new HubLifecycleService(discovery, executableLocator: () => null))
            {
                HubServiceSnapshot snap = service.RefreshAsync().GetAwaiter().GetResult();
                Check(snap.State == HubServiceState.VersionUnsupported, "fake http: unsupported runtime maps VersionUnsupported");
                Check(snap.Status == null, "fake http: no status exposed when unsupported");
            }

            // Server error maps to unreachable.
            server.StatusCode = 500;
            server.Body = "{\"error\":{\"code\":\"internal_error\",\"message\":\"x\"}}";
            using (var service = new HubLifecycleService(discovery, executableLocator: () => null))
            {
                HubServiceSnapshot snap = service.RefreshAsync().GetAwaiter().GetResult();
                Check(snap.State == HubServiceState.Unreachable, "fake http: 500 maps Unreachable");
            }

            // Legacy discovery without management token maps LegacyUnsupported.
            server.StatusCode = 200;
            server.Body = BuildStatusJson();
            WriteDiscovery(discovery, server.Port, manageToken: null, runtime: null);
            using (var service = new HubLifecycleService(discovery, executableLocator: () => null))
            {
                HubServiceSnapshot snap = service.RefreshAsync().GetAwaiter().GetResult();
                Check(snap.State == HubServiceState.LegacyUnsupported, "fake http: legacy discovery maps LegacyUnsupported");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestStartAsyncBranches()
    {
        string dir = TempDir();
        try
        {
            string discovery = Path.Combine(dir, "hub.json");
            string exeDir = Path.Combine(dir, "exe");
            Directory.CreateDirectory(exeDir);
            string exePath = Path.Combine(exeDir, "WinControlBar.Hub.exe");
            File.WriteAllText(exePath, "stub");

            // Exe missing.
            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => null,
                       processStarter: _ => throw new Exception("must not start"),
                       startTimeout: TimeSpan.FromMilliseconds(150),
                       pollInterval: TimeSpan.FromMilliseconds(30)))
            {
                Check(service.StartAsync().GetAwaiter().GetResult() == HubStartOutcome.ExeMissing, "start: missing exe");
            }

            // Legacy discovery must not start a second Hub.
            WriteDiscovery(discovery, 8765, manageToken: null, runtime: null);
            int legacyStarts = 0;
            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => exePath,
                       processStarter: _ => { legacyStarts++; return Process.GetCurrentProcess(); },
                       startTimeout: TimeSpan.FromMilliseconds(150),
                       pollInterval: TimeSpan.FromMilliseconds(30)))
            {
                Check(service.StartAsync().GetAwaiter().GetResult() == HubStartOutcome.LegacyRunning, "start: legacy hub blocks second start");
                Check(legacyStarts == 0, "start: no process spawned beside legacy hub");
            }
            File.Delete(discovery);

            // Already running: no process spawned.
            using var server = new FakeHubServer();
            server.Body = BuildStatusJson();
            WriteDiscovery(discovery, server.Port, Hex('d'), "wincontrolbar-hub-native");
            int runningStarts = 0;
            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => exePath,
                       processStarter: _ => { runningStarts++; return Process.GetCurrentProcess(); },
                       startTimeout: TimeSpan.FromMilliseconds(150),
                       pollInterval: TimeSpan.FromMilliseconds(30)))
            {
                Check(service.StartAsync().GetAwaiter().GetResult() == HubStartOutcome.AlreadyRunning, "start: already running is idempotent");
                Check(runningStarts == 0, "start: no second process when already running");
            }
            File.Delete(discovery);

            // Successful start with fake process starter writing discovery.
            ProcessStartInfo? captured = null;
            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => exePath,
                       processStarter: psi =>
                       {
                           captured = psi;
                           WriteDiscovery(discovery, server.Port, Hex('d'), "wincontrolbar-hub-native");
                           return Process.GetCurrentProcess();
                       },
                       startTimeout: TimeSpan.FromSeconds(3),
                       pollInterval: TimeSpan.FromMilliseconds(40)))
            {
                HubStartOutcome outcome = service.StartAsync().GetAwaiter().GetResult();
                Check(outcome == HubStartOutcome.Started, "start: discovers native hub within timeout");
                Check(captured != null && captured.FileName == exePath && captured.Arguments == "--background" &&
                      !captured.UseShellExecute && captured.CreateNoWindow &&
                      captured.WorkingDirectory == exeDir,
                    "start: ProcessStartInfo is detached --background in exe dir");
                Check(captured != null && !captured.Arguments.Contains("token", StringComparison.OrdinalIgnoreCase), "start: no token argument");
            }
            File.Delete(discovery);

            // Timeout: a live unrelated process is never killed by the lifecycle helper.
            server.StatusCode = 500;
            server.Body = "{\"error\":{\"code\":\"internal_error\",\"message\":\"x\"}}";
            int timeoutStarts = 0;
            bool processAliveAfter = false;
            using (var service = new HubLifecycleService(
                       discovery,
                       executableLocator: () => exePath,
                       processStarter: _ =>
                       {
                           timeoutStarts++;
                           return Process.GetCurrentProcess();
                       },
                       startTimeout: TimeSpan.FromMilliseconds(220),
                       pollInterval: TimeSpan.FromMilliseconds(40)))
            {
                HubStartOutcome outcome = service.StartAsync().GetAwaiter().GetResult();
                Check(outcome == HubStartOutcome.TimedOut, "start: timeout reported when discovery never appears");
                Check(timeoutStarts == 1, "start: started exactly once before timeout");
                using Process self = Process.GetCurrentProcess();
                processAliveAfter = !self.HasExited;
            }
            Check(processAliveAfter, "start: helper never kills the spawned process on timeout");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ autostart
    private static void TestAutostartParsingAndRunner()
    {
        AutostartCliResult ok = HubLifecycleRules.ParseAutostartOutput(
            "installed=true\nupToDate=true\nchanged=false\nlastError=none\n");
        Check(ok.Ok && ok.Installed && ok.UpToDate && !ok.Changed && ok.ErrorCode == null, "autostart parse: installed ok");

        AutostartCliResult error = HubLifecycleRules.ParseAutostartOutput(
            "installed=false\nupToDate=false\nchanged=false\nlastError=autostart_registry_error\n");
        Check(!error.Ok && !error.Installed && error.ErrorCode == "autostart_registry_error", "autostart parse: error code preserved");

        AutostartCliResult invalid = HubLifecycleRules.ParseAutostartOutput("garbage");
        Check(!invalid.Ok && invalid.ErrorCode == "autostart_invalid_output", "autostart parse: invalid output fails closed");

        string dir = TempDir();
        try
        {
            string exe = Path.Combine(dir, "WinControlBar.Hub.exe");
            File.WriteAllText(exe, "stub");
            var calls = new List<(string Exe, string Action)>();
            Func<string, string, CancellationToken, Task<AutostartCliResult>> runner = (path, action, _) =>
            {
                calls.Add((path, action));
                return Task.FromResult(HubLifecycleRules.ParseAutostartOutput(
                    "installed=true\nupToDate=true\nchanged=false\nlastError=none\n"));
            };
            using var service = new HubLifecycleService(
                Path.Combine(dir, "hub.json"), executableLocator: () => exe, autostartRunner: runner);
            Check(service.QueryAutostartAsync().GetAwaiter().GetResult().Ok, "autostart runner: query ok");
            Check(service.SetAutostartAsync(true).GetAwaiter().GetResult().Ok, "autostart runner: install ok");
            Check(service.SetAutostartAsync(false).GetAwaiter().GetResult().Ok, "autostart runner: remove ok");
            Check(calls.Count == 3 && calls[0] == (exe, "status") && calls[1] == (exe, "install") && calls[2] == (exe, "remove"),
                "autostart runner: action mapping status/install/remove");

            using var missing = new HubLifecycleService(
                Path.Combine(dir, "hub.json"), executableLocator: () => null, autostartRunner: runner);
            AutostartCliResult missingResult = missing.SetAutostartAsync(true).GetAwaiter().GetResult();
            Check(!missingResult.Ok && missingResult.ErrorCode == "hub_exe_missing", "autostart runner: missing exe fails cleanly");
            Check(calls.Count == 3, "autostart runner: no CLI call without exe");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void TestHubProgramAutostartCliHelpers()
    {
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(null, out _, out _, out _), "hub cli: null args rejected");
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart" }, out _, out _, out _), "hub cli: missing action rejected");
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart", "bogus" }, out _, out _, out _), "hub cli: unknown action rejected");
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart", "status", "--port", "1" }, out _, out _, out _), "hub cli: unknown option rejected");
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart", "install", "--state-dir" }, out _, out _, out _), "hub cli: missing state dir rejected");
        Check(!WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart", "install", "--state-dir", "a", "--state-dir", "b" }, out _, out _, out _), "hub cli: duplicate state dir rejected");

        foreach (string action in new[] { "install", "remove", "status" })
        {
            bool ok = WinControlBar.Hub.Program.TryParseAutostartArgs(new[] { "autostart", action }, out string parsedAction, out string? stateDir, out string? error);
            Check(ok && parsedAction == action && stateDir == null && error == null, "hub cli: parses " + action);
        }
        bool withDir = WinControlBar.Hub.Program.TryParseAutostartArgs(
            new[] { "autostart", "install", "--state-dir", @"C:\state dir" }, out string dirAction, out string? dirValue, out _);
        Check(withDir && dirAction == "install" && dirValue == @"C:\state dir", "hub cli: parses optional state dir");

        var state = new AutostartState(true, true, false, @"C:\secret\Command", @"C:\secret\Expected", null);
        string formatted = WinControlBar.Hub.Program.FormatAutostartState(state);
        Check(formatted == "installed=true\nupToDate=true\nchanged=false\nlastError=none\n", "hub cli: fixed status output");
        Check(!formatted.Contains("secret", StringComparison.OrdinalIgnoreCase) && !formatted.Contains(":\\", StringComparison.Ordinal),
            "hub cli: output never includes command paths");
        Check(WinControlBar.Hub.Program.AutostartExitCode(state) == 0, "hub cli: success exit 0");
        var failed = new AutostartState(false, false, false, null, null, "autostart_registry_error");
        string failedText = WinControlBar.Hub.Program.FormatAutostartState(failed);
        Check(failedText.Contains("lastError=autostart_registry_error", StringComparison.Ordinal) &&
              WinControlBar.Hub.Program.AutostartExitCode(failed) == 1, "hub cli: failure exit 1 with code");
    }

    // ------------------------------------------------------------------ source contracts
    private static void TestSourceContracts()
    {
        string appCs = ReadSource("src/app-v3/App.xaml.cs");
        Check(!appCs.Contains("StartupService", StringComparison.Ordinal), "source: App startup never touches StartupService");
        Check(!appCs.Contains("SetAutoStart", StringComparison.Ordinal), "source: App startup never registers App autostart");
        Check(appCs.Contains("HubLifecycleRules.ShouldUseLegacyInjector", StringComparison.Ordinal), "source: App checks native vs legacy discovery");
        MatchCollection startWatching = Regex.Matches(appCs, @"\bInjector\.StartWatching\(\)");
        Check(startWatching.Count == 1, "source: StartWatching appears exactly once");
        Check(Regex.IsMatch(appCs, @"if\s*\(LegacyInjectorActive\)\s*\{\s*Injector\.StartWatching\(\);"),
            "source: App only starts legacy injector behind LegacyInjectorActive");
        Check(appCs.Contains("HubLifecycle = new HubLifecycleService()", StringComparison.Ordinal), "source: App constructs Hub lifecycle service");

        string mainWindow = ReadSource("src/app-v3/MainWindow.xaml.cs");
        Check(!mainWindow.Contains("App.HubLifecycle", StringComparison.Ordinal) ||
              mainWindow.Contains("App.HubLifecycle.Dispose()", StringComparison.Ordinal),
            "source: MainWindow disposes lifecycle at exit");
        Check(mainWindow.Contains("if (App.LegacyInjectorActive)", StringComparison.Ordinal), "source: tray takeover actions branch on legacy mode");
        Check(!mainWindow.Contains("Kill(", StringComparison.Ordinal) || mainWindow.Contains("ExitApplication", StringComparison.Ordinal),
            "source: MainWindow does not kill the Hub");

        string overviewCs = ReadSource("src/app-v3/Views/OverviewPage.xaml.cs");
        string overviewXaml = ReadSource("src/app-v3/Views/OverviewPage.xaml");
        Check(overviewCs.Contains("App.HubLifecycle.RefreshAsync()", StringComparison.Ordinal), "source: Overview refreshes native Hub status");
        Check(overviewCs.Contains("TimeSpan.FromSeconds(2)", StringComparison.Ordinal) &&
              overviewCs.Contains("_hubTimer.Start()", StringComparison.Ordinal) &&
              overviewCs.Contains("_hubTimer.Stop()", StringComparison.Ordinal),
            "source: Overview polls Hub status on a 2s timer and stops on unload");
        Check(overviewCs.Contains("App.HubLifecycle.StartAsync()", StringComparison.Ordinal), "source: Overview starts native Hub");
        Check(overviewCs.Contains("HubLifecycleRules.MapHookState(", StringComparison.Ordinal), "source: Overview maps Hub hook status");
        Check(overviewCs.Contains("App.LegacyInjectorActive", StringComparison.Ordinal), "source: Overview keeps legacy fallback branch");
        Check(Regex.Matches(overviewCs, @"\bDetachTakeoverAsync\(\)").Count == 1 &&
              Regex.IsMatch(overviewCs, @"if\s*\(!App\.LegacyInjectorActive\)\s*\{[^}]*Enabled = false;"),
            "source: native detach only writes config, legacy-only DetachTakeoverAsync");
        Check(Regex.Matches(overviewCs, @"\bResetAndReconnectAsync\(\)").Count == 1,
            "source: native reset does not call legacy ResetAndReconnectAsync");
        Check(overviewCs.Contains("HubAutostartCheck.IsChecked = App.Config.Current.HubAutoStart;", StringComparison.Ordinal) &&
              overviewCs.Contains("SetAutostartAsync(true)", StringComparison.Ordinal) &&
              overviewCs.Contains("SetAutostartAsync(enabled)", StringComparison.Ordinal),
            "source: Overview autostart checkbox and CLI apply are wired");
        Check(overviewCs.Contains("hub_legacy_hint", StringComparison.Ordinal) &&
              overviewCs.Contains("hub_start_failed", StringComparison.Ordinal) &&
              overviewCs.Contains("hub_mcp_note", StringComparison.Ordinal),
            "source: Overview has legacy/start-failure/MCP copy paths");
        Check(!overviewCs.Contains("manageToken", StringComparison.Ordinal) &&
              !overviewCs.Contains("readToken", StringComparison.Ordinal) &&
              !overviewCs.Contains("bridgeToken", StringComparison.Ordinal),
            "source: Overview never handles tokens");
        Check(overviewXaml.Contains("x:Name=\"HubStatusText\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"StartHubBtn\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"RefreshHubBtn\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"HubAutostartCheck\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"HubMcpNoteText\"", StringComparison.Ordinal),
            "source: Overview XAML contains background-service card controls");
        Check(!Regex.IsMatch(overviewXaml, @"manageToken|readToken|bridgeToken|token", RegexOptions.IgnoreCase),
            "source: Overview XAML has no token text");
        Check(!Regex.IsMatch(overviewCs, "[\u4e00-\u9fff]"), "source: OverviewPage.xaml.cs has no hard-coded CJK");

        string settingsCs = ReadSource("src/app-v3/Views/SettingsPage.xaml.cs");
        Check(settingsCs.Contains("HubAutoStartToggle", StringComparison.Ordinal) &&
              settingsCs.Contains("SetAutostartAsync(enabled)", StringComparison.Ordinal),
            "source: Settings exposes Hub autostart toggle via CLI");
        MatchCollection setAuto = Regex.Matches(settingsCs, @"StartupService\.SetAutoStart\(");
        Check(setAuto.Count == 1, "source: App autostart write only in explicit legacy toggle handler");
        Check(!Regex.IsMatch(settingsCs, "[\u4e00-\u9fff]"), "source: SettingsPage.xaml.cs has no hard-coded CJK");

        string lifecycle = ReadSource("src/app-v3/Services/HubLifecycleService.cs");
        Check(lifecycle.Contains("Arguments = BackgroundArgument", StringComparison.Ordinal) &&
              lifecycle.Contains("BackgroundArgument = \"--background\"", StringComparison.Ordinal),
            "source: Hub lifecycle starts with --background only");
        Check(lifecycle.Contains("UseShellExecute = false", StringComparison.Ordinal) &&
              lifecycle.Contains("CreateNoWindow = true", StringComparison.Ordinal),
            "source: Hub start info is non-shell/no-window");
        Check(!lifecycle.Contains(".Kill(", StringComparison.Ordinal) &&
              !lifecycle.Contains("Kill(", StringComparison.Ordinal) &&
              !lifecycle.Contains("Process.GetProcessesByName", StringComparison.Ordinal),
            "source: Hub lifecycle never kills processes");
        Check(!lifecycle.Contains("Console.Write", StringComparison.Ordinal) &&
              !lifecycle.Contains("Debug.Write", StringComparison.Ordinal) &&
              !lifecycle.Contains("manageToken =", StringComparison.Ordinal),
            "source: Hub lifecycle logs no token/status secrets");
        Check(lifecycle.Contains("--state-dir") == false && lifecycle.Contains("--port") == false,
            "source: Hub lifecycle passes no port/state-dir/secret startup options");
        Check(lifecycle.Contains("autostart") && lifecycle.Contains("\"install\"") && lifecycle.Contains("\"remove\"") && lifecycle.Contains("\"status\""),
            "source: Hub lifecycle uses explicit autostart CLI actions");

        string hubProgram = ReadSource("src/hub-native/WinControlBar.Hub/Program.cs");
        Check(hubProgram.Contains("args[0], \"autostart\"", StringComparison.Ordinal) &&
              hubProgram.Contains("AutostartService.CreateCurrentUser(stateDir)", StringComparison.Ordinal) &&
              hubProgram.Contains("return RunAutostart(args);", StringComparison.Ordinal),
            "source: Hub Program autostart branch uses AutostartService");
        int autostartBranch = hubProgram.IndexOf("return RunAutostart(args);", StringComparison.Ordinal);
        int parseCall = hubProgram.IndexOf("HubCommandLine.Parse(args)", StringComparison.Ordinal);
        Check(autostartBranch > 0 && parseCall > autostartBranch, "source: autostart branch runs before HubCommandLine.Parse");
        string formatMethod = ExtractMethodBody(hubProgram, "public static string FormatAutostartState(");
        Check(!formatMethod.Contains("Command", StringComparison.OrdinalIgnoreCase) &&
              !formatMethod.Contains("ExpectedCommand", StringComparison.Ordinal),
            "source: Hub autostart output omits command paths");

        string aboutXaml = ReadSource("src/app-v3/Views/AboutPage.xaml");
        string aboutCode = ReadSource("src/app-v3/Views/AboutPage.xaml.cs");
        Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal) &&
              !aboutCode.Contains("Text =", StringComparison.Ordinal),
            "source: About stays blank");
    }

    private static void TestLocalizationKeys()
    {
        string[] files =
        {
            "src/app-v3/Views/OverviewPage.xaml.cs",
            "src/app-v3/Views/SettingsPage.xaml.cs",
            "src/app-v3/Services/HubLifecycleService.cs",
        };
        foreach (string file in files)
        {
            string src = ReadSource(file);
            Check(!Regex.IsMatch(src, "[\u4e00-\u9fff]"), "l10n: no hard-coded CJK in " + file);
        }
        foreach (string file in new[] { "src/app-v3/Views/OverviewPage.xaml.cs", "src/app-v3/Views/SettingsPage.xaml.cs" })
        {
            string src = ReadSource(file);
            foreach (Match m in Regex.Matches(src, "(?:\\bL|Loc\\.T)\\(\"([a-z0-9_]+)\"\\)"))
            {
                string key = m.Groups[1].Value;
                Loc.SetLanguage(Loc.EnUs);
                string en = Loc.T(key);
                Check(en.Length > 0 && en != key && !Regex.IsMatch(en, "[\u3000-\u303f\u3400-\u9fff\uff00-\uffef]"),
                    "l10n en resolves without CJK: " + key);
                Loc.SetLanguage(Loc.ZhCn);
                string zh = Loc.T(key);
                Check(zh.Length > 0 && zh != key, "l10n zh resolves: " + key);
            }
        }
        string[] requiredKeys =
        {
            "hub_title", "hub_desc", "hub_state_running", "hub_state_not_running", "hub_state_starting",
            "hub_state_legacy", "hub_state_unsupported", "hub_state_unreachable", "hub_start", "hub_refresh",
            "hub_exe_missing", "hub_legacy_hint", "hub_start_failed", "hub_mcp_note", "hub_autostart",
            "hub_autostart_hint", "hub_autostart_off_hint", "hub_autostart_failed",
            "eng_hub_not_running", "eng_hub_disabled", "eng_hub_waiting", "eng_hub_injected_waiting",
            "eng_hub_connected", "eng_hub_missing_component", "eng_hub_failed", "eng_hub_guard",
            "st_hub_autostart_title", "st_hub_autostart_desc", "st_hub_autostart_status_on", "st_hub_autostart_status_off",
        };
        foreach (string key in requiredKeys)
        {
            Loc.SetLanguage(Loc.EnUs);
            string en = Loc.T(key);
            Check(en != key && en.Length > 0 && !Regex.IsMatch(en, "[\u3000-\u303f\u3400-\u9fff\uff00-\uffef]"), "l10n required key en: " + key);
            Loc.SetLanguage(Loc.ZhCn);
            string zh = Loc.T(key);
            Check(zh != key && zh.Length > 0, "l10n required key zh: " + key);
        }
        Loc.SetLanguage(Loc.ZhCn);
    }

    // ------------------------------------------------------------------ helpers
    private static string BuildStatusJson(
        bool hookEnabled = true, bool injected = true, int? targetPid = 4321, string? hookLastError = null,
        bool bridgeHookConnected = true, string runtime = "csharp", int apiVersion = 1)
    {
        string json = """
        {"ok":true,"name":"wincontrolbar-hub-native","runtime":"__RUNTIME__","runtimeVersion":"0.1.0","runtimeApiVersion":__APIVER__,"hubInstanceId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","pid":1234,"startedAt":1766966400.125,"uptimeSec":12.5,"stateDir":"C:\\state","port":8765,"leaseTtlSec":6.0,"legacyProviderPublish":false,"bridge":{"enabled":true,"port":8766,"hookConnected":__BRIDGE__},"hook":{"enabled":__HOOKEN__,"injected":__INJ__,"targetPid":__PID__,"lastError":__ERR__},"deployments":{"active":0,"retired":0,"revisionsRetained":0},"providers":[],"catalog":{"v4Available":true,"v4Version":"2026.12.27.1","v4Hash":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","legacyAvailable":false}}
        """;
        return json
            .Replace("__RUNTIME__", runtime)
            .Replace("__APIVER__", apiVersion.ToString())
            .Replace("__BRIDGE__", bridgeHookConnected ? "true" : "false")
            .Replace("__HOOKEN__", hookEnabled ? "true" : "false")
            .Replace("__INJ__", injected ? "true" : "false")
            .Replace("__PID__", targetPid.HasValue ? targetPid.Value.ToString() : "null")
            .Replace("__ERR__", hookLastError == null ? "null" : "\"" + hookLastError + "\"");
    }

    private static void WriteDiscovery(string path, int port, string? manageToken, string? runtime)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tokenPart = manageToken == null ? "null" : "\"" + manageToken + "\"";
        string runtimePart = runtime == null ? "null" : "\"" + runtime + "\"";
        string json =
            "{\"api\":2,\"proto\":2,\"hubInstanceId\":\"" + new string('a', 32) + "\"," +
            "\"url\":\"http://127.0.0.1:" + port + "\",\"port\":" + port + "," +
            "\"token\":\"" + Hex('b') + "\",\"readToken\":\"" + Hex('c') + "\"," +
            "\"manageToken\":" + tokenPart + ",\"pid\":1234,\"startedAt\":1766966400.125," +
            "\"leaseTtlSec\":6.0,\"schemaVersion\":2,\"catalogVersion\":null,\"catalogHash\":null," +
            "\"catalogAvailable\":false,\"runtime\":" + runtimePart + ",\"runtimeVersion\":\"0.1.0\"}";
        File.WriteAllText(path, json);
    }

    private static string ReadSource(string relative)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            Failures.Add("source missing: " + relative);
            return "";
        }
        return File.ReadAllText(path);
    }

    private static string ExtractMethodBody(string source, string signaturePrefix)
    {
        int start = source.IndexOf(signaturePrefix, StringComparison.Ordinal);
        if (start < 0) return "";
        int brace = source.IndexOf('{', start);
        if (brace < 0) return "";
        int depth = 0;
        for (int i = brace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(brace, i - brace + 1);
            }
        }
        return "";
    }

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            try
            {
                DirectoryInfo? dir = new DirectoryInfo(Path.GetFullPath(start));
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "src", "app-v3", "WinControlBar.App.csproj")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
            }
            catch
            {
            }
        }
        throw new Exception("repository root not found");
    }

    private sealed class FakeHubServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public int Port { get; }
        public int StatusCode { get; set; } = 200;
        public string Body { get; set; } = "";

        public FakeHubServer()
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient? client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    var buffer = new byte[8192];
                    var request = new StringBuilder();
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int read = await stream.ReadAsync(buffer).ConfigureAwait(false);
                        if (read <= 0) return;
                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }
                    byte[] body = Encoding.UTF8.GetBytes(Body ?? "");
                    string header =
                        "HTTP/1.1 " + StatusCode + " X\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        "Content-Length: " + body.Length + "\r\n" +
                        "Connection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header)).ConfigureAwait(false);
                    await stream.WriteAsync(body).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Fake server transport shut down.
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _loop.Wait(1000); } catch { }
            _cts.Dispose();
        }
    }
}
