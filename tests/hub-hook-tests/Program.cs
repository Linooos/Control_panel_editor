using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace HubHookTests;

internal static class Program
{
    private static int _checks;
    private static int _failures;

    private static async Task<int> Main()
    {
        RunLocatorAndOptionsTests();
        RunHookSupervisorOptionValidationTests();
        RunExplorerGuardUnitTests();
        await RunDisabledSupervisorTests();
        await RunMissingDllTests();
        await RunNoTargetThenAppearTests();
        await RunRestartAndPidReuseTests();
        await RunFailureRetryTests();
        await RunProbeErrorTests();
        await RunBridgeCallbackTests();
        await RunExplorerGuardIntegrationTests();
        await RunExplorerGuardWindowIntegrationTests();
        await RunStopAndCancellationTests();
        await RunStopDeadTargetAndKillFailureTests();
        await RunStopDuringInjectionRaceTests();
        await RunCanceledStartTokenRaceTests();
        RunAutostartCommandTests();
        RunAutostartServiceTests();

        Console.WriteLine((_failures == 0 ? "PASS" : "FAIL") + $": {_checks} checks, {_failures} failure(s)");
        return _failures == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- assertions

    private static void Section(string name) => Console.WriteLine("== " + name);

    private static void Check(bool condition, string name)
    {
        _checks++;
        if (condition) return;
        _failures++;
        Console.Error.WriteLine("FAIL: " + name);
    }

    private static void Equal<T>(T actual, T expected, string name)
    {
        _checks++;
        if (EqualityComparer<T>.Default.Equals(actual, expected)) return;
        _failures++;
        Console.Error.WriteLine($"FAIL: {name} (expected={expected}, actual={actual})");
    }

    private static void Expect<T>(Action action, string name) where T : Exception
    {
        _checks++;
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (ex is T) return;
            _failures++;
            Console.Error.WriteLine($"FAIL: {name} (expected {typeof(T).Name}, got {ex.GetType().Name})");
            return;
        }
        _failures++;
        Console.Error.WriteLine($"FAIL: {name} (no exception, expected {typeof(T).Name})");
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs = 4000)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (predicate()) return true;
            if (sw.ElapsedMilliseconds >= timeoutMs) return predicate();
            await Task.Delay(5).ConfigureAwait(false);
        }
    }

    // ---------------------------------------------------------------- temp files

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hub-hook-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateDummyDll(string dir)
    {
        string dll = Path.Combine(dir, "WinControlBar.Hook.dll");
        File.WriteAllBytes(dll, new byte[] { 0x4D, 0x5A }); // "MZ" only; never loaded by tests
        return dll;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception) { }
    }

    private static HookSupervisorOptions FastOptions(string dllPath, string dataDir) => new()
    {
        Enabled = true,
        HookDllPath = dllPath,
        DataDir = dataDir,
        PollInterval = TimeSpan.FromMilliseconds(15),
        ExplorerRestartWindow = TimeSpan.FromSeconds(30),
        ExplorerRestartLimit = 2,
        RestoreWait = TimeSpan.Zero,
    };

    // ---------------------------------------------------------------- A. locator & options

    private static void RunLocatorAndOptionsTests()
    {
        Section("Hook locator / options / injector constants");
        string root = NewTempDir();
        try
        {
            string hubDir = Path.Combine(root, "hub");
            Directory.CreateDirectory(hubDir);
            string pf = Path.Combine(root, "pf");
            string pfApp = Path.Combine(pf, "WinControlBar");
            Directory.CreateDirectory(pfApp);
            string local = Path.Combine(root, "local");
            Directory.CreateDirectory(local);
            string hubDll = Path.Combine(hubDir, "WinControlBar.Hook.dll");
            string pfDll = Path.Combine(pfApp, "WinControlBar.Hook.dll");

            IReadOnlyList<string> c1 = HookDllLocator.DefaultCandidates(hubDir, pf);
            Equal(c1.Count, 2, "two default candidates");
            Equal(c1[0], hubDll, "first candidate is hub dir");
            Equal(c1[1], pfDll, "second candidate is app install dir");
            IReadOnlyList<string> cDup = HookDllLocator.DefaultCandidates(pfApp, pf);
            Equal(cDup.Count, 1, "duplicate candidate removed");
            Equal(cDup[0], pfDll, "dedupe keeps app install path");
            Equal(HookDllLocator.DefaultCandidates(hubDir, null).Count, 1, "hub-only candidate count");

            string explicitPath = Path.Combine(root, "pinned", "custom.dll");
            Equal(HookDllLocator.Resolve(explicitPath, hubDir, pf), Path.GetFullPath(explicitPath), "explicit path wins");
            Equal(HookDllLocator.Resolve(null, hubDir, pf), hubDll, "nothing exists -> hub default");
            Equal(HookDllLocator.Resolve("   ", hubDir, pf), hubDll, "whitespace explicit treated as absent");
            Equal(HookDllLocator.Resolve(null, "", null), "WinControlBar.Hook.dll", "degenerate no dirs -> bare filename");

            File.WriteAllBytes(pfDll, new byte[] { 0x4D, 0x5A });
            Equal(HookDllLocator.Resolve(null, hubDir, pf), pfDll, "only app install exists -> app dir fallback");
            File.WriteAllBytes(hubDll, new byte[] { 0x4D, 0x5A });
            Equal(HookDllLocator.Resolve(null, hubDir, pf), hubDll, "hub dll preferred when both exist");
            Equal(HookDllLocator.Resolve(null, "", pf), pfDll, "empty hub dir falls to app dir");

            var defaults = new HookSupervisorOptions();
            Check(defaults.Enabled, "options default enabled");
            Equal(defaults.TargetProcessName, "ShellHost", "options target name");
            Equal(defaults.PollInterval, TimeSpan.FromMilliseconds(1500), "options poll 1500ms");
            Equal(defaults.ExplorerRestartWindow, TimeSpan.FromSeconds(30), "options window 30s");
            Equal(defaults.ExplorerRestartLimit, 2, "options limit 2");
            Equal(defaults.RestoreWait, TimeSpan.FromMilliseconds(300), "options restore wait 300ms");
            Check(defaults.RestoreOnStop, "options restore on stop default true");
            Equal(HookSupervisorOptions.DefaultDataDir(local), Path.Combine(local, "WinControlBar"), "default data dir under local appdata");

            HubCommandLineResult parsedDefault = HubCommandLine.Parse(Array.Empty<string>());
            Equal(parsedDefault.Kind, HubCommandLineKind.Run, "hub options parse default kind");
            HookSupervisorOptions fromDefault = HookSupervisorOptions.FromHubOptions(parsedDefault.Options!, hubDir, pf, local);
            Check(fromDefault.Enabled, "FromHubOptions enabled by default");
            Equal(fromDefault.HookDllPath, hubDll, "FromHubOptions resolves hub dll");
            Equal(fromDefault.DataDir, Path.Combine(local, "WinControlBar"), "FromHubOptions data dir");

            HubCommandLineResult parsedNoHook = HubCommandLine.Parse(new[] { "--no-hook" });
            HookSupervisorOptions fromNoHook = HookSupervisorOptions.FromHubOptions(parsedNoHook.Options!, hubDir, pf, local);
            Check(!fromNoHook.Enabled, "FromHubOptions --no-hook disables");

            string pinned = Path.Combine(root, "missing-pinned.dll");
            HubCommandLineResult parsedPinned = HubCommandLine.Parse(new[] { "--hook-dll", pinned });
            HookSupervisorOptions fromPinned = HookSupervisorOptions.FromHubOptions(parsedPinned.Options!, hubDir, pf, local);
            Check(fromPinned.Enabled, "FromHubOptions pinned still enabled");
            Equal(fromPinned.HookDllPath, pinned, "FromHubOptions pinned dll path kept verbatim (no fallback)");

            Equal(XamlDiagnosticsHookInjector.EndpointName, "VisualDiagConnection1", "injector endpoint constant");
            Equal(XamlDiagnosticsHookInjector.HookClsid, new Guid("C4B1A920-6E54-4B3D-9A1F-802411260001"), "injector CLSID constant");
            Equal(NamedEventHookReloadSignal.EventName, @"Local\WinControlBar_ReloadEvent", "reload event name constant");

            var injectMethod = typeof(XamlDiagnosticsHookInjector).GetMethod(
                "InitializeXamlDiagnosticsEx",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Check(injectMethod is not null, "injector P/Invoke exists");
            if (injectMethod is not null)
            {
                ParameterInfo[] ps = injectMethod.GetParameters();
                Equal(ps.Length, 6, "injector P/Invoke arity");
                Check(ps[0].ParameterType == typeof(string)
                      && ps[1].ParameterType == typeof(uint)
                      && ps[2].ParameterType == typeof(string)
                      && ps[3].ParameterType == typeof(string)
                      && ps[4].ParameterType == typeof(Guid)
                      && ps[5].ParameterType == typeof(string), "injector P/Invoke parameter types match App");
                Equal(injectMethod.ReturnType, typeof(int), "injector P/Invoke returns HRESULT int");
                DllImportAttribute? import = injectMethod.GetCustomAttributes(typeof(DllImportAttribute), false)
                    .OfType<DllImportAttribute>().FirstOrDefault();
                Check(import is not null && import.Value == "Windows.UI.Xaml.dll" && import.CharSet == CharSet.Unicode,
                    "injector DllImport targets Windows.UI.Xaml.dll Unicode");
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void RunHookSupervisorOptionValidationTests()
    {
        Section("HookSupervisor construction validation");
        var probe = new FakeProcessProbe();
        var injector = new FakeInjector();
        Expect<ArgumentNullException>(() => new HookSupervisor(null!, probe, injector), "null options rejected");
        Expect<ArgumentNullException>(() => new HookSupervisor(FastOptions("x", "y"), null!, injector), "null probe rejected");
        Expect<ArgumentNullException>(() => new HookSupervisor(FastOptions("x", "y"), probe, null!), "null injector rejected");
        Expect<ArgumentOutOfRangeException>(() => new HookSupervisor(FastOptions("x", "y") with { PollInterval = TimeSpan.Zero }, probe, injector), "zero poll rejected");
        Expect<ArgumentOutOfRangeException>(() => new HookSupervisor(FastOptions("x", "y") with { PollInterval = TimeSpan.FromMilliseconds(-1) }, probe, injector), "negative poll rejected");
        Expect<ArgumentOutOfRangeException>(() => new HookSupervisor(FastOptions("x", "y") with { ExplorerRestartWindow = TimeSpan.Zero }, probe, injector), "zero explorer window rejected");
        Expect<ArgumentOutOfRangeException>(() => new HookSupervisor(FastOptions("x", "y") with { ExplorerRestartLimit = 0 }, probe, injector), "zero explorer limit rejected");
        Expect<ArgumentOutOfRangeException>(() => new HookSupervisor(FastOptions("x", "y") with { RestoreWait = TimeSpan.FromMilliseconds(-1) }, probe, injector), "negative restore wait rejected");
        Expect<ArgumentException>(() => new WindowsHookProcessProbe(" "), "probe rejects empty target name");
        Expect<ArgumentException>(() => new WindowsHookProcessProbe("ShellHost", ""), "probe rejects empty explorer name");
    }

    // ---------------------------------------------------------------- B. explorer guard unit

    private static void RunExplorerGuardUnitTests()
    {
        Section("ExplorerRestartGuard (pure)");
        var t0 = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var g = new ExplorerRestartGuard(TimeSpan.FromSeconds(30), 2);
        Check(!g.Observe(0, t0), "guard ignores pid 0");
        Check(!g.Observe(10, t0), "guard baseline does not trip");
        Check(!g.Observe(10, t0.AddSeconds(5)), "guard same pid no trip");
        Check(!g.Observe(11, t0.AddSeconds(10)), "guard first restart no trip");
        Check(g.Observe(12, t0.AddSeconds(11)), "guard second restart in window trips");
        Check(!g.Observe(13, t0.AddSeconds(12)), "guard next change after trip starts new count");

        var g2 = new ExplorerRestartGuard(TimeSpan.FromSeconds(30), 2);
        Check(!g2.Observe(10, t0), "g2 baseline");
        Check(!g2.Observe(11, t0.AddSeconds(1)), "g2 first change");
        Check(!g2.Observe(12, t0.AddSeconds(31.001)), "g2 stale entry rolled out of window");
        Check(g2.Observe(13, t0.AddSeconds(32)), "g2 second change in fresh window trips");

        var g3 = new ExplorerRestartGuard(TimeSpan.FromSeconds(30), 2);
        Check(!g3.Observe(10, t0), "g3 baseline");
        Check(!g3.Observe(0, t0.AddSeconds(1)), "g3 pid 0 ignored");
        Check(!g3.Observe(10, t0.AddSeconds(1.5)), "g3 baseline restored after pid 0");
        Check(!g3.Observe(11, t0.AddSeconds(2)), "g3 first change");
        Check(g3.Observe(12, t0.AddSeconds(3)), "g3 second change trips");

        var g4 = new ExplorerRestartGuard(TimeSpan.FromSeconds(30), 3);
        Check(!g4.Observe(1, t0), "g4 baseline");
        Check(!g4.Observe(2, t0.AddSeconds(1)), "g4 change 1");
        Check(!g4.Observe(3, t0.AddSeconds(2)), "g4 change 2");
        Check(g4.Observe(4, t0.AddSeconds(3)), "g4 change 3 trips at limit 3");

        Expect<ArgumentOutOfRangeException>(() => new ExplorerRestartGuard(TimeSpan.Zero, 2), "guard rejects zero window");
        Expect<ArgumentOutOfRangeException>(() => new ExplorerRestartGuard(TimeSpan.FromSeconds(1), 0), "guard rejects zero limit");
    }

    // ---------------------------------------------------------------- C. HookSupervisor (fakes only)

    private static async Task RunDisabledSupervisorTests()
    {
        Section("HookSupervisor --no-hook / disabled");
        string dir = NewTempDir();
        try
        {
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(500, 99) };
            var injector = new FakeInjector { Handler = _ => throw new InvalidOperationException("must not inject when disabled") };
            var reload = new FakeReloadSignal();
            var logs = new LogSink();
            bool bridgeCalled = false;
            var sup = new HookSupervisor(
                FastOptions(Path.Combine(dir, "missing.dll"), dir) with { Enabled = false },
                probe, injector, reload,
                () => { bridgeCalled = true; return true; },
                logs.Add);

            HookSupervisorStatus s = sup.Status;
            Check(!s.Enabled && !s.Injected && s.TargetPid is null && !s.BridgeConnected && s.LastError is null, "disabled initial status");
            Check(!sup.IsRunning, "disabled not running before start");

            await sup.StartAsync();
            Check(!sup.IsRunning, "disabled not running after start");
            Equal(probe.ExplorerCalls, 0, "disabled never probes explorer");
            Equal(probe.FindCalls, 0, "disabled never finds target");
            Equal(injector.CallCount, 0, "disabled never injects");
            Check(!bridgeCalled, "disabled status never invokes bridge callback");
            await Task.Delay(50);
            Equal(injector.CallCount, 0, "disabled loop never starts");

            await sup.StopAsync();
            Equal(probe.TerminateCalls, 0, "disabled stop never terminates");
            s = sup.Status;
            Check(!s.Enabled && !s.Injected && s.TargetPid is null && !s.BridgeConnected && s.LastError is null, "disabled status stable");
            await sup.DisposeAsync();
            await sup.DisposeAsync();
            await sup.StopAsync();
            Equal(injector.CallCount, 0, "disabled dispose leaves no work");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunMissingDllTests()
    {
        Section("HookSupervisor missing DLL degrades safely and self-heals");
        string dir = NewTempDir();
        try
        {
            string dll = Path.Combine(dir, "WinControlBar.Hook.dll");
            string dataDir = Path.Combine(dir, "data");
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(701, 5) };
            var injector = new FakeInjector();
            var reload = new FakeReloadSignal();
            var logs = new LogSink();
            var sup = new HookSupervisor(FastOptions(dll, dataDir), probe, injector, reload, null, logs.Add);

            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null && !s.BridgeConnected, "enabled pre-start status");

            var sw = Stopwatch.StartNew();
            await sup.StartAsync();
            Check(sw.ElapsedMilliseconds < 2000, "missing dll StartAsync returns quickly");
            s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError == HookSupervisorErrorCodes.HookDllMissing, "missing dll fixed status code");
            Equal(injector.CallCount, 0, "missing dll never calls injector");
            Equal(probe.FindCalls, 0, "missing dll never looks for target");
            Check(await WaitUntilAsync(() => probe.ExplorerCalls >= 3), "loop keeps ticking while dll missing");
            Equal(injector.CallCount, 0, "still no inject while dll missing");

            File.WriteAllBytes(dll, new byte[] { 0x4D, 0x5A });
            Check(await WaitUntilAsync(() => sup.Status.Injected), "dll appears -> self-heal injection");
            s = sup.Status;
            Check(s.Enabled && s.Injected && s.TargetPid == 701 && s.LastError is null, "status after self-heal");
            Equal(injector.CallCount, 1, "single inject after heal");
            Equal(injector.Calls[0].Pid, 701, "inject target pid");
            Equal(injector.Calls[0].Dll, dll, "inject dll path");
            Equal(injector.Calls[0].DataDir, dataDir, "inject data dir");
            Equal(reload.Signals, 1, "reload signaled after success");
            string joined = logs.Joined;
            Check(joined.Contains("hook.error code=hook_dll_missing"), "dll missing logged once");
            Check(joined.Contains("hook.injected pid=701"), "inject success logged");
            Check(!joined.Contains(dir, StringComparison.OrdinalIgnoreCase), "log lines carry no dll/data paths");

            await sup.DisposeAsync();
            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 1, "dispose terminates injected target once");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunNoTargetThenAppearTests()
    {
        Section("HookSupervisor no target / target appears / bridge callback");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            string dataDir = Path.Combine(dir, "data");
            var probe = new FakeProcessProbe();
            var injector = new FakeInjector();
            var reload = new FakeReloadSignal();
            bool bridgeFlag = false;
            int bridgeCalls = 0;
            var sup = new HookSupervisor(
                FastOptions(dll, dataDir), probe, injector, reload,
                () => { bridgeCalls++; return bridgeFlag; });

            var sw = Stopwatch.StartNew();
            await sup.StartAsync();
            Check(sw.ElapsedMilliseconds < 2000, "no-target StartAsync returns quickly");
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError == HookSupervisorErrorCodes.TargetNotFound && !s.BridgeConnected, "no-target status");
            Equal(injector.CallCount, 0, "no target -> no inject");
            Equal(bridgeCalls, 0, "bridge callback not invoked while not injected");
            Check(await WaitUntilAsync(() => probe.FindCalls >= 3), "loop retries target lookup");
            s = sup.Status;
            Check(s.LastError == HookSupervisorErrorCodes.TargetNotFound && !s.Injected, "still target_not_found after retries");

            var target = new HookTargetProcess(4242, 777);
            probe.Target = target;
            Check(await WaitUntilAsync(() => sup.Status.Injected), "target appears -> injected");
            s = sup.Status;
            Check(s.Enabled && s.Injected && s.TargetPid == 4242 && s.LastError is null && !s.BridgeConnected, "injected status with bridge false");
            Equal(injector.CallCount, 1, "injected once");
            Equal(injector.Calls[0], (4242, dll, dataDir), "inject arguments");
            Equal(reload.Signals, 1, "reload signaled once");
            int callsAtInject = injector.CallCount;
            await Task.Delay(60);
            Equal(injector.CallCount, callsAtInject, "no duplicate injection while target alive");

            bridgeFlag = true;
            s = sup.Status;
            Check(s.BridgeConnected && s.Injected, "bridge true when injected and callback true");
            s = sup.Status;
            Check(bridgeCalls >= 2, "bridge callback evaluated per status read");

            probe.Target = null;
            Check(await WaitUntilAsync(() => !sup.Status.Injected && sup.Status.LastError == HookSupervisorErrorCodes.TargetNotFound),
                "target disappears -> waiting state");
            s = sup.Status;
            Check(!s.BridgeConnected && s.TargetPid is null && s.LastError == HookSupervisorErrorCodes.TargetNotFound, "bridge false after target lost");

            probe.Target = new HookTargetProcess(5353, 888);
            Check(await WaitUntilAsync(() => sup.Status.Injected && sup.Status.TargetPid == 5353), "target reappears -> re-injected");
            Equal(injector.CallCount, 2, "injected twice total");
            Equal(reload.Signals, 2, "reload signaled twice total");
            Check(await WaitUntilAsync(() => sup.Status.BridgeConnected), "bridge true again when injected");

            await sup.StopAsync();
            Equal(probe.TerminateCalls, 1, "stop terminates injected target");
            Equal(probe.Terminated[0], new HookTargetProcess(5353, 888), "stop terminates exact identity");
            s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && !s.BridgeConnected && s.LastError is null, "post-stop status");
            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 1, "dispose after stop does not terminate twice");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunRestartAndPidReuseTests()
    {
        Section("HookSupervisor ShellHost restart & PID reuse");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(1001, 1) };
            var injector = new FakeInjector();
            var reload = new FakeReloadSignal();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, reload);

            await sup.StartAsync();
            Check(sup.Status.Injected && sup.Status.TargetPid == 1001, "initial injection pid 1001");
            Equal(reload.Signals, 1, "initial reload signal");

            probe.Target = new HookTargetProcess(2002, 2);
            Check(await WaitUntilAsync(() => sup.Status.Injected && sup.Status.TargetPid == 2002), "restart -> reinject new pid");
            Equal(injector.CallCount, 2, "restart inject count");
            Equal(injector.Calls[1].Pid, 2002, "second inject pid");
            Equal(reload.Signals, 2, "restart reload signal");

            // Same numeric PID, new start time => PID reuse must be detected.
            probe.Target = new HookTargetProcess(2002, 3);
            Check(await WaitUntilAsync(() => injector.CallCount >= 3), "PID reuse detected via start time");
            Check(await WaitUntilAsync(() => sup.Status.Injected && sup.Status.TargetPid == 2002), "reinjected after PID reuse");
            Equal(injector.Calls[2].Pid, 2002, "PID reuse reinjects same numeric pid");
            Equal(reload.Signals, 3, "PID reuse reload signal");

            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 1, "dispose terminates current target once");
            Equal(probe.Terminated[0], new HookTargetProcess(2002, 3), "dispose kills current identity, not stale pid");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunFailureRetryTests()
    {
        Section("HookSupervisor inject failures / normalization / exceptions");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(9001, 1) };
            var injector = new FakeInjector();
            injector.Enqueue(HookInjectionResult.Failed(HookSupervisorErrorCodes.InjectionFailed, unchecked((int)0x80004005)));
            injector.Enqueue(HookInjectionResult.Failed("token=deadbeef secret C:\\data", 42));
            injector.Enqueue(HookInjectionResult.Ok());
            var reload = new FakeReloadSignal();
            var logs = new LogSink();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, reload, null, logs.Add);

            await sup.StartAsync();
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError == HookSupervisorErrorCodes.InjectionFailed, "first failure fixed code");
            Check(await WaitUntilAsync(() => sup.Status.Injected), "third attempt succeeds");
            Equal(injector.CallCount, 3, "three inject attempts");
            Equal(reload.Signals, 1, "reload only on success");
            s = sup.Status;
            Check(s.Injected && s.TargetPid == 9001 && s.LastError is null, "status cleared after success");
            string joined = logs.Joined;
            Check(joined.Contains("hook.error code=injection_failed hr=0x80004005"), "log includes fixed code + HRESULT");
            Check(joined.Contains("hook.injected pid=9001"), "log includes inject success");
            Check(!joined.Contains("secret", StringComparison.OrdinalIgnoreCase) && !joined.Contains("deadbeef", StringComparison.OrdinalIgnoreCase), "logs never carry injector error text/token");
            Check(!joined.Contains(dir, StringComparison.OrdinalIgnoreCase), "logs never carry dll/data paths");
            await sup.DisposeAsync();

            // Always failing with arbitrary text: status/log stay on the fixed allowlist.
            var weirdProbe = new FakeProcessProbe { Target = new HookTargetProcess(9002, 1) };
            var weirdInjector = new FakeInjector { Handler = _ => HookInjectionResult.Failed("C:\\secret token=abc weird code", 7) };
            var weirdLogs = new LogSink();
            var weirdSup = new HookSupervisor(FastOptions(dll, dir), weirdProbe, weirdInjector, null, null, weirdLogs.Add);
            await weirdSup.StartAsync();
            Check(weirdSup.Status.LastError == HookSupervisorErrorCodes.InjectionFailed, "unknown injector code normalized to injection_failed");
            Check(!weirdSup.Status.Injected && weirdSup.Status.TargetPid is null, "failed injection keeps not injected");
            Check(await WaitUntilAsync(() => weirdInjector.CallCount >= 3), "failed injection retried");
            string weirdJoined = weirdLogs.Joined;
            Check(!weirdJoined.Contains("secret", StringComparison.OrdinalIgnoreCase) && !weirdJoined.Contains("token", StringComparison.OrdinalIgnoreCase) && !weirdJoined.Contains("weird code"), "injector text never reaches status/log");
            Equal(weirdSup.Status.LastError, HookSupervisorErrorCodes.InjectionFailed, "status stays normalized");
            await weirdSup.DisposeAsync();

            // Injector throws: bounded to injection_exception, loop recovers on later success.
            var throwProbe = new FakeProcessProbe { Target = new HookTargetProcess(9003, 1) };
            int attempt = 0;
            var throwInjector = new FakeInjector();
            throwInjector.Handler = _ =>
            {
                attempt++;
                if (attempt <= 2) throw new InvalidOperationException("boom token=abc C:\\private");
                return HookInjectionResult.Ok();
            };
            var throwReload = new FakeReloadSignal();
            var throwLogs = new LogSink();
            var throwSup = new HookSupervisor(FastOptions(dll, dir), throwProbe, throwInjector, throwReload, null, throwLogs.Add);
            await throwSup.StartAsync();
            Check(throwSup.Status.LastError == HookSupervisorErrorCodes.InjectionException, "injector throw -> injection_exception");
            Check(await WaitUntilAsync(() => throwSup.Status.Injected), "recovers after injector exceptions");
            Equal(throwReload.Signals, 1, "reload once after exception recovery");
            Check(!throwLogs.Joined.Contains("boom", StringComparison.OrdinalIgnoreCase) && !throwLogs.Joined.Contains("private", StringComparison.OrdinalIgnoreCase), "exception text never logged");
            await throwSup.DisposeAsync();
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunProbeErrorTests()
    {
        Section("HookSupervisor probe failures stay bounded");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(600, 1), FindThrowsRemaining = 2 };
            var injector = new FakeInjector();
            var logs = new LogSink();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, null, null, logs.Add);
            await sup.StartAsync();
            Check(sup.Status.LastError == HookSupervisorErrorCodes.SupervisorError && !sup.Status.Injected, "FindTarget throw -> supervisor_error");
            Check(await WaitUntilAsync(() => sup.Status.Injected), "recovers after probe stops throwing");
            Equal(injector.CallCount, 1, "inject only after probe recovers");
            Check(!logs.Joined.Contains("secret", StringComparison.OrdinalIgnoreCase), "probe exception text never logged");
            await sup.DisposeAsync();

            var probe2 = new FakeProcessProbe { Target = null, ExplorerThrows = true };
            var injector2 = new FakeInjector();
            var sup2 = new HookSupervisor(FastOptions(dll, dir), probe2, injector2, null, null, null);
            await sup2.StartAsync();
            Check(sup2.Status.Enabled && !sup2.Status.Injected && sup2.Status.LastError == HookSupervisorErrorCodes.TargetNotFound, "explorer probe throw skipped, target missing reported");
            probe2.Target = new HookTargetProcess(601, 1);
            Check(await WaitUntilAsync(() => sup2.Status.Injected), "injection works while explorer probe throws");
            Check(probe2.ExplorerCalls >= 2, "explorer probe keeps being retried");
            await sup2.DisposeAsync();
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunBridgeCallbackTests()
    {
        Section("HookSupervisor bridge callback isolation");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(777, 1) };
            var injector = new FakeInjector();
            bool shouldThrow = true;
            int bridgeCalls = 0;
            Func<bool> bridge = () =>
            {
                bridgeCalls++;
                if (shouldThrow) throw new InvalidOperationException("bridge token=abc");
                return true;
            };
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, null, bridge, null);
            await sup.StartAsync();
            HookSupervisorStatus s = sup.Status;
            Check(s.Injected && !s.BridgeConnected && s.LastError is null, "throwing bridge callback -> false, no status error");
            shouldThrow = false;
            s = sup.Status;
            Check(s.BridgeConnected, "bridge true after callback recovers");
            probe.Target = null;
            Check(await WaitUntilAsync(() => !sup.Status.Injected), "injected clears after target exit");
            int calls = bridgeCalls;
            s = sup.Status;
            Check(!s.BridgeConnected, "bridge false when not injected");
            Equal(bridgeCalls, calls, "bridge callback not invoked when not injected");
            await sup.DisposeAsync();
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunExplorerGuardIntegrationTests()
    {
        Section("HookSupervisor explorer restart guard (integration, fake clock)");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(800, 1), ExplorerPid = 10 };
            var injector = new FakeInjector();
            var reload = new FakeReloadSignal();
            var logs = new LogSink();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, reload, null, logs.Add, () => clock.Now);

            await sup.StartAsync();
            Check(sup.Status.Injected && sup.Status.Enabled && sup.Status.LastError is null, "guard baseline injected");

            int observed = probe.ExplorerCalls;
            clock.Now = clock.Now.AddSeconds(1);
            probe.ExplorerPid = 11;
            Check(await WaitUntilAsync(() => probe.ExplorerCalls >= observed + 2), "first explorer change observed");
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && s.Injected && s.LastError is null, "one explorer restart does not trip");
            Equal(probe.TerminateCalls, 0, "no restore on first explorer restart");

            observed = probe.ExplorerCalls;
            clock.Now = clock.Now.AddSeconds(1);
            probe.ExplorerPid = 12;
            Check(await WaitUntilAsync(() => !sup.Status.Enabled), "second explorer restart in window trips guard");
            s = sup.Status;
            Check(!s.Enabled && !s.Injected && s.TargetPid is null && !s.BridgeConnected && s.LastError == HookSupervisorErrorCodes.ExplorerRestartGuard, "guard-tripped status");
            Check(await WaitUntilAsync(() => probe.TerminateCalls == 1), "guard trip restores injected target");
            Equal(probe.Terminated[0], new HookTargetProcess(800, 1), "guard terminates exact injected target");
            Equal(injector.CallCount, 1, "no new injection on guard trip");
            Check(logs.Joined.Contains("hook.guard.tripped code=explorer_restart_guard"), "guard trip logged");

            probe.Target = new HookTargetProcess(801, 2);
            probe.ExplorerPid = 13;
            clock.Now = clock.Now.AddSeconds(1);
            await Task.Delay(80);
            Equal(injector.CallCount, 1, "latched guard prevents any further injection");

            await sup.StopAsync();
            Equal(probe.TerminateCalls, 1, "stop after guard trip does not kill again");
            s = sup.Status;
            Check(!s.Enabled && !s.Injected && s.LastError == HookSupervisorErrorCodes.ExplorerRestartGuard, "guard latch survives stop");

            await sup.StartAsync();
            await Task.Delay(60);
            Equal(injector.CallCount, 1, "restart after guard trip does not inject");
            s = sup.Status;
            Check(!s.Enabled && !s.Injected && s.TargetPid is null && s.LastError == HookSupervisorErrorCodes.ExplorerRestartGuard, "guard latch survives explicit restart");
            await sup.DisposeAsync();
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunExplorerGuardWindowIntegrationTests()
    {
        Section("HookSupervisor explorer guard window rolls with clock");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var clock = new FakeClock(new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero));
            var probe = new FakeProcessProbe { Target = null, ExplorerPid = 20 };
            var injector = new FakeInjector();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, null, null, null, () => clock.Now);
            await sup.StartAsync();
            Check(sup.Status.Enabled && sup.Status.LastError == HookSupervisorErrorCodes.TargetNotFound, "window test baseline");

            int observed = probe.ExplorerCalls;
            clock.Now = clock.Now.AddSeconds(1);
            probe.ExplorerPid = 21;
            Check(await WaitUntilAsync(() => probe.ExplorerCalls >= observed + 2), "window: change 1 observed");

            observed = probe.ExplorerCalls;
            clock.Now = clock.Now.AddSeconds(40);
            probe.ExplorerPid = 22;
            Check(await WaitUntilAsync(() => probe.ExplorerCalls >= observed + 2), "window: change 2 observed outside window");
            Check(sup.Status.Enabled && sup.Status.LastError == HookSupervisorErrorCodes.TargetNotFound, "stale explorer restart does not trip");

            observed = probe.ExplorerCalls;
            clock.Now = clock.Now.AddSeconds(1);
            probe.ExplorerPid = 23;
            Check(await WaitUntilAsync(() => !sup.Status.Enabled), "change inside window trips guard");
            Check(probe.ExplorerCalls >= observed + 1, "guard observed the change before latching off");
            Equal(sup.Status.LastError, HookSupervisorErrorCodes.ExplorerRestartGuard, "window trip code");
            Equal(probe.TerminateCalls, 0, "no target existed so trip does not kill");
            await sup.DisposeAsync();
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunStopAndCancellationTests()
    {
        Section("HookSupervisor start/stop idempotency, cancel, restart, dispose");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);

            // Canceled token at StartAsync entry: throws, changes nothing.
            var cts = new CancellationTokenSource();
            cts.Cancel();
            var cProbe = new FakeProcessProbe { Target = new HookTargetProcess(2999, 1) };
            var cInjector = new FakeInjector();
            var cSup = new HookSupervisor(FastOptions(dll, dir), cProbe, cInjector);
            bool threw = false;
            try { await cSup.StartAsync(cts.Token); }
            catch (OperationCanceledException) { threw = true; }
            Check(threw, "canceled StartAsync throws OperationCanceledException");
            Check(!cSup.IsRunning, "canceled start leaves not running");
            Equal(cProbe.ExplorerCalls, 0, "canceled start probes nothing");
            Equal(cInjector.CallCount, 0, "canceled start injects nothing");
            HookSupervisorStatus cs = cSup.Status;
            Check(cs.Enabled && !cs.Injected && cs.TargetPid is null && cs.LastError is null, "canceled start leaves clean status");
            await cSup.DisposeAsync();

            // Concurrent starts + stop + restart + dispose.
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(3001, 7) };
            var injector = new FakeInjector();
            var reload = new FakeReloadSignal();
            var sup = new HookSupervisor(FastOptions(dll, dir), probe, injector, reload);

            await Task.WhenAll(sup.StartAsync(), sup.StartAsync());
            Check(sup.IsRunning, "running after concurrent starts");
            Equal(injector.CallCount, 1, "concurrent starts inject once");
            await sup.StartAsync();
            Equal(injector.CallCount, 1, "idempotent start does not re-inject");
            Check(await WaitUntilAsync(() => sup.Status.Injected), "injected after starts");

            await sup.StopAsync();
            Check(!sup.IsRunning, "not running after stop");
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null && !s.BridgeConnected, "clean status after stop");
            Equal(probe.TerminateCalls, 1, "stop terminates once");
            Equal(probe.Terminated[0], new HookTargetProcess(3001, 7), "stop terminates exact identity");
            Equal(probe.Target, null, "target gone after terminate");

            int findCount = probe.FindCalls;
            int explorerCount = probe.ExplorerCalls;
            int injectCount = injector.CallCount;
            probe.Target = new HookTargetProcess(3002, 8);
            await Task.Delay(80);
            Equal(probe.FindCalls, findCount, "stopped loop stops target discovery");
            Equal(probe.ExplorerCalls, explorerCount, "stopped loop stops explorer polling");
            Equal(injector.CallCount, injectCount, "stopped loop never re-injects");

            await sup.StopAsync();
            Equal(probe.TerminateCalls, 1, "second stop does not terminate again");

            await sup.StartAsync();
            Check(await WaitUntilAsync(() => sup.Status.Injected && sup.Status.TargetPid == 3002), "restart after stop injects");
            Equal(injector.CallCount, 2, "inject after restart");

            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 2, "dispose terminates again");
            Equal(probe.Terminated[1], new HookTargetProcess(3002, 8), "dispose terminates exact identity");
            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 2, "second dispose idempotent");

            bool ode = false;
            try { await sup.StartAsync(); }
            catch (ObjectDisposedException) { ode = true; }
            Check(ode, "StartAsync after dispose throws ObjectDisposedException");
            await sup.StopAsync();
            Equal(probe.TerminateCalls, 2, "StopAsync after dispose is a no-op");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunStopDeadTargetAndKillFailureTests()
    {
        Section("HookSupervisor stop with dead target / failing kill");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);

            // Target died before the loop's next tick (long poll interval keeps it from noticing first).
            var logs = new LogSink();
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(4001, 1) };
            var injector = new FakeInjector();
            var sup = new HookSupervisor(
                FastOptions(dll, dir) with { PollInterval = TimeSpan.FromMilliseconds(60000) },
                probe, injector, null, null, logs.Add);
            await sup.StartAsync();
            Check(sup.Status.Injected, "dead-target test injected first");
            probe.Target = null;
            await sup.StopAsync();
            Equal(probe.TerminateCalls, 0, "stop does not kill an already-dead target");
            Check(logs.Joined.Contains("hook.restore.skipped pid=4001"), "dead target restore skipped logged");
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null, "dead target stop clears status");
            await sup.DisposeAsync();

            // Target alive but terminating it fails: Hub state still clears, log fixed code only.
            var failLogs = new LogSink();
            var probe2 = new FakeProcessProbe { Target = new HookTargetProcess(4101, 1), TerminateResult = false };
            var sup2 = new HookSupervisor(FastOptions(dll, dir), probe2, new FakeInjector(), null, null, failLogs.Add);
            await sup2.StartAsync();
            Check(sup2.Status.Injected, "kill-failure test injected first");
            await sup2.StopAsync();
            Equal(probe2.TerminateCalls, 1, "terminate attempted once");
            Equal(probe2.Target, new HookTargetProcess(4101, 1), "failed terminate leaves target alive");
            s = sup2.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null, "failed kill still clears hub state");
            Check(failLogs.Joined.Contains("hook.restore.failed code=restore_failed pid=4101"), "kill failure logs fixed restore code");
            await sup2.DisposeAsync();
            Equal(probe2.TerminateCalls, 1, "dispose after failed stop does not retry kill");

            // RestoreOnStop=false is an explicit opt-out for hosts that restore some other way.
            var keepProbe = new FakeProcessProbe { Target = new HookTargetProcess(4201, 1) };
            var keepSup = new HookSupervisor(FastOptions(dll, dir) with { RestoreOnStop = false }, keepProbe, new FakeInjector());
            await keepSup.StartAsync();
            Check(keepSup.Status.Injected, "restore-opt-out test injected first");
            await keepSup.StopAsync();
            Equal(keepProbe.TerminateCalls, 0, "RestoreOnStop=false skips target termination");
            Equal(keepProbe.Target, new HookTargetProcess(4201, 1), "RestoreOnStop=false leaves target alive");
            s = keepSup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null, "RestoreOnStop=false still clears hub state");
            await keepSup.DisposeAsync();
            Equal(keepProbe.TerminateCalls, 0, "dispose honors RestoreOnStop=false");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunStopDuringInjectionRaceTests()
    {
        Section("HookSupervisor StopAsync racing an in-flight successful injection");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(5001, 1) };
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var injector = new FakeInjector();
            injector.Handler = _ =>
            {
                entered.Set();
                release.Wait(3000);
                return HookInjectionResult.Ok();
            };
            var reload = new FakeReloadSignal();
            var logs = new LogSink();
            var sup = new HookSupervisor(FastOptions(dll, dir) with { PollInterval = TimeSpan.FromMilliseconds(20) }, probe, injector, reload, null, logs.Add);

            Task startTask = sup.StartAsync();
            Check(entered.Wait(3000), "injector entered (stop race)");
            Task stopTask = sup.StopAsync();
            release.Set();
            await Task.WhenAll(startTask, stopTask);

            Check(sup.Status is { Injected: false, TargetPid: null, LastError: null, Enabled: true }, "stop race leaves no injected state");
            Equal(probe.TerminateCalls, 1, "in-flight successful injection is restored on stop race");
            Check(probe.Target is null, "target terminated on stop race");
            Equal(reload.Signals, 0, "no reload signal when stopped before commit");
            Equal(injector.CallCount, 1, "stop race injects once");
            int calls = injector.CallCount;
            await Task.Delay(70);
            Equal(injector.CallCount, calls, "loop exits after stop race without retry");
            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 1, "dispose after stop race does not double kill");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunCanceledStartTokenRaceTests()
    {
        Section("HookSupervisor StartAsync token cancellation while injection is in flight");
        string dir = NewTempDir();
        try
        {
            string dll = CreateDummyDll(dir);
            var probe = new FakeProcessProbe { Target = new HookTargetProcess(5101, 1) };
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var injector = new FakeInjector();
            injector.Handler = _ =>
            {
                entered.Set();
                release.Wait(3000);
                return HookInjectionResult.Ok();
            };
            var reload = new FakeReloadSignal();
            var sup = new HookSupervisor(FastOptions(dll, dir) with { PollInterval = TimeSpan.FromMilliseconds(20) }, probe, injector, reload, null, null);

            using var startCts = new CancellationTokenSource();
            Task startTask = sup.StartAsync(startCts.Token);
            Check(entered.Wait(3000), "injector entered (cancel race)");
            Task cancelTask = Task.Run(async () =>
            {
                await Task.Delay(20);
                startCts.Cancel();
                release.Set();
            });
            bool oce = false;
            try { await startTask; }
            catch (OperationCanceledException) { oce = true; }
            Check(oce, "StartAsync surfaces OperationCanceledException when start token cancels");
            await cancelTask;

            Check(!sup.IsRunning, "supervisor stopped after canceled start");
            Check(probe.Target is null, "in-flight injection cleaned up after canceled start");
            Equal(probe.TerminateCalls, 1, "canceled start restores target once");
            HookSupervisorStatus s = sup.Status;
            Check(s.Enabled && !s.Injected && s.TargetPid is null && s.LastError is null, "clean status after canceled start");
            Equal(reload.Signals, 0, "no reload signal after canceled start");
            await sup.DisposeAsync();
            Equal(probe.TerminateCalls, 1, "dispose after canceled start does not double kill");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    // ---------------------------------------------------------------- D. Autostart command

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static string[] SplitCommandLine(string commandLine)
    {
        IntPtr argv = CommandLineToArgvW(commandLine, out int count);
        if (argv == IntPtr.Zero) throw new InvalidOperationException("CommandLineToArgvW failed");
        try
        {
            var result = new string[count];
            for (int i = 0; i < count; i++)
            {
                IntPtr arg = Marshal.ReadIntPtr(argv, i * IntPtr.Size);
                result[i] = Marshal.PtrToStringUni(arg) ?? "";
            }
            return result;
        }
        finally
        {
            LocalFree(argv);
        }
    }

    private static void RunAutostartCommandTests()
    {
        Section("Autostart command builder / quoting");
        const string exe = @"C:\Program Files\WinControlBar\WinControlBar.Hub.exe";
        const string local = @"C:\Users\User\AppData\Local\WinControlBarDeck\v2";

        Check(AutostartCommand.TryBuild(exe, local, local, out string cmd, out string? err), "build default state dir succeeds");
        Equal(err, null, "build default no error");
        Equal(cmd, "\"" + exe + "\" --background", "default state dir omitted from command");
        string[] tokens = SplitCommandLine(cmd);
        Equal(tokens.Length, 2, "default command token count");
        Equal(tokens[0], exe, "default command token exe");
        Equal(tokens[1], "--background", "default command token background");

        Check(AutostartCommand.TryBuild(exe, @"c:\users\user\appdata\local\wincontrolbardeck\v2\", local, out cmd, out err), "default variant case/trailing slash ok");
        Equal(cmd, "\"" + exe + "\" --background", "default variant omitted");

        Check(AutostartCommand.TryBuild(exe, null, local, out cmd, out err), "null state dir ok");
        Equal(cmd, "\"" + exe + "\" --background", "null state dir omitted");

        Check(AutostartCommand.TryBuild(exe, @"D:\WCB Data\hub\", local, out cmd, out err), "custom state dir ok");
        Equal(cmd, "\"" + exe + "\" --background --state-dir \"D:\\WCB Data\\hub\"", "custom state dir quoted and normalized");
        tokens = SplitCommandLine(cmd);
        Equal(tokens.Length, 4, "custom command token count");
        Equal(tokens[0], exe, "custom token exe");
        Equal(tokens[1], "--background", "custom token background");
        Equal(tokens[2], "--state-dir", "custom token state-dir flag");
        Equal(tokens[3], @"D:\WCB Data\hub", "custom token dir roundtrip");

        Check(AutostartCommand.TryBuild(exe, @"D:\", local, out cmd, out err), "root state dir ok");
        Equal(cmd, "\"" + exe + "\" --background --state-dir \"D:\\\\\"", "root state dir doubles trailing backslash");
        tokens = SplitCommandLine(cmd);
        Equal(tokens.Length, 4, "root command token count");
        Equal(tokens[3], @"D:\", "root state dir roundtrips");

        string systemDefault = HubCommandLine.DefaultStateDir();
        Check(AutostartCommand.TryBuild(exe, systemDefault, null, out cmd, out err), "system default state dir ok");
        Equal(cmd, "\"" + exe + "\" --background", "system default omitted when defaultStateDir null");
        Equal(AutostartCommand.DefaultStateDir(), systemDefault, "AutostartCommand default state dir matches HubCommandLine");

        string ampExe = @"C:\Users\A&B Corp\Hub\WinControlBar.Hub.exe";
        Check(AutostartCommand.TryBuild(ampExe, @"C:\data & more\state", local, out cmd, out err), "metachar path ok (no shell involved)");
        tokens = SplitCommandLine(cmd);
        Equal(tokens[0], ampExe, "ampersand exe roundtrips as one argument");
        Equal(tokens[3], @"C:\data & more\state", "ampersand state dir roundtrips");

        Equal(AutostartCommand.QuoteArgument(@"D:\foo\"), "\"D:\\foo\\\\\"", "quote doubles trailing backslash");
        Expect<ArgumentException>(() => AutostartCommand.QuoteArgument("C:\\x\" y"), "quote rejects embedded quote");
        Expect<ArgumentException>(() => AutostartCommand.QuoteArgument("C:\\x\ny"), "quote rejects newline");
        Expect<ArgumentException>(() => AutostartCommand.QuoteArgument("C:\\x\ty"), "quote rejects tab");
        Expect<ArgumentNullException>(() => AutostartCommand.QuoteArgument(null!), "quote rejects null");

        void RejectExe(string? candidate, string name)
        {
            bool ok = AutostartCommand.TryBuild(candidate, null, local, out string c, out string? e);
            Check(!ok, name + " rejected");
            Equal(e, AutostartErrorCodes.InvalidExecutable, name + " code");
            Equal(c, "", name + " no command produced");
        }

        RejectExe(null, "null exe");
        RejectExe("", "empty exe");
        RejectExe("   ", "whitespace exe");
        RejectExe("WinControlBar.Hub.exe", "relative exe");
        RejectExe(@"relative\WinControlBar.Hub.exe", "relative dir exe");
        RejectExe(@"C:\Hub\WinControlBar.Hub.exe\", "trailing separator exe");
        RejectExe(@"C:\Hub\WinControlBar.Hub.dll", "non-exe");
        RejectExe("C:\\Hub\\Win\"Bar.exe", "embedded quote exe");
        RejectExe("C:\\Hub\\Win\nBar.exe", "newline exe");
        RejectExe("C:\\Hub\\Win\tBar.exe", "tab exe");

        void RejectDir(string stateDir, string name)
        {
            bool ok = AutostartCommand.TryBuild(exe, stateDir, local, out string c, out string? e);
            Check(!ok, name + " rejected");
            Equal(e, AutostartErrorCodes.InvalidStateDir, name + " code");
            Equal(c, "", name + " no command produced");
        }

        RejectDir("   ", "whitespace state dir");
        RejectDir(@"..\state", "relative state dir");
        RejectDir(@"D:\state\" + "\" --port 1", "quoted state dir injection");
        RejectDir("D:\\state\n--port 1", "newline state dir injection");
        RejectDir("C:\\st\tate", "control char state dir");
        RejectDir("D:\\st\"ate", "embedded quote state dir");

        Equal(AutostartCommand.RunKeyPath, @"Software\Microsoft\Windows\CurrentVersion\Run", "Run key path exact");
        Equal(AutostartCommand.ValueName, "WinControlBar.Hub", "Hub value name exact");
        Equal(AutostartCommand.AppValueName, "WinControlBar", "App value name left alone");
        Check(AutostartCommand.ValueName != AutostartCommand.AppValueName, "Hub value differs from App value");
    }

    // ---------------------------------------------------------------- E. AutostartService (fake registry)

    private static void RunAutostartServiceTests()
    {
        Section("AutostartService (in-memory registry fake; real HKCU untouched)");
        const string exe1 = @"C:\Program Files\WinControlBar\WinControlBar.Hub.exe";
        const string exe2 = @"D:\Moved Apps\WinControlBar\WinControlBar.Hub.exe";
        const string local = @"C:\Users\User\AppData\Local\WinControlBarDeck\v2";
        const string custom = @"D:\WCB Data\hub";
        const string appValue = "\"C:\\Program Files\\WinControlBar\\WinControlBar.exe\" --background";
        const string otherValue = "\"C:\\Users\\User\\OneDrive\\OneDrive.exe\" /background";

        var reg = new FakeAutostartRegistry();
        reg.Values["WinControlBar"] = (true, appValue);
        reg.Values["OneDrive"] = (true, otherValue);

        var svc = new AutostartService(reg, exe1, local, local);
        AutostartState q0 = svc.Query();
        Check(!q0.Installed && !q0.UpToDate && !q0.Changed && q0.Command is null && q0.LastError is null, "query empty state");
        Equal(q0.ExpectedCommand, "\"" + exe1 + "\" --background", "query expected command");
        Equal(reg.SetCalls, 0, "construct/query never writes registry");
        Equal(reg.DeleteCalls, 0, "construct/query never deletes registry");

        AutostartState e1 = svc.Enable();
        Check(e1.Installed && e1.UpToDate && e1.Changed && e1.LastError is null, "enable first state");
        Equal(e1.Command, "\"" + exe1 + "\" --background", "enable first command");
        Equal(e1.ExpectedCommand, e1.Command, "enable expected == command");
        Equal(reg.SetCalls, 1, "enable writes once");
        Check(reg.Values.TryGetValue("WinControlBar.Hub", out var stored) && stored.IsRegSz && stored.Value == e1.Command, "enable stores REG_SZ under Hub value");
        Check(reg.Values.TryGetValue("WinControlBar", out var appStored) && appStored == (true, appValue), "App Run value untouched by enable");
        Check(reg.Values.TryGetValue("OneDrive", out var otherStored) && otherStored == (true, otherValue), "other Run value untouched by enable");

        AutostartState e2 = svc.Enable();
        Check(e2.Installed && e2.UpToDate && !e2.Changed && e2.LastError is null, "second enable idempotent state");
        Equal(reg.SetCalls, 1, "second enable does not rewrite");
        Equal(e2.Command, e1.Command, "idempotent same command");

        AutostartState q1 = svc.Query();
        Check(q1.Installed && q1.UpToDate && !q1.Changed && q1.Command == e1.Command && q1.ExpectedCommand == e1.Command && q1.LastError is null, "query installed up-to-date");
        Equal(reg.SetCalls, 1, "query still no writes");

        // Executable relocated: query reports stale, enable rewrites.
        var moved = new AutostartService(reg, exe2, local, local);
        AutostartState qm = moved.Query();
        Check(qm.Installed && !qm.UpToDate && !qm.Changed && qm.Command == e1.Command && qm.ExpectedCommand == "\"" + exe2 + "\" --background" && qm.LastError is null, "moved exe query reports stale");
        AutostartState em = moved.Enable();
        Check(em.Installed && em.UpToDate && em.Changed && em.Command == "\"" + exe2 + "\" --background", "moved exe enable rewrites");
        Equal(reg.SetCalls, 2, "moved exe writes once");

        // Custom state dir appended.
        var customSvc = new AutostartService(reg, exe2, custom, local);
        AutostartState ec = customSvc.Enable();
        Check(ec.Changed && ec.UpToDate && ec.Installed && ec.LastError is null, "custom state dir written");
        Equal(ec.Command, "\"" + exe2 + "\" --background --state-dir \"" + custom + "\"", "custom state dir command");
        string[] tc = SplitCommandLine(ec.Command!);
        Equal(tc.Length, 4, "custom stored command token count");
        Equal(tc[3], custom, "custom stored token dir");

        // Wrong value type (e.g. REG_EXPAND_SZ / other) even with identical text.
        var plainSvc = new AutostartService(reg, exe2, local, local);
        string plainCmd = "\"" + exe2 + "\" --background";
        reg.Values["WinControlBar.Hub"] = (false, plainCmd);
        AutostartState qw = plainSvc.Query();
        Check(qw.Installed && !qw.UpToDate && qw.LastError == AutostartErrorCodes.ValueWrongType && qw.Command == plainCmd, "wrong value type detected even with same text");
        int setsBefore = reg.SetCalls;
        AutostartState ew = plainSvc.Enable();
        Check(ew.Changed && ew.UpToDate && ew.Installed && ew.LastError is null, "enable replaces wrong-typed value");
        Equal(reg.SetCalls, setsBefore + 1, "wrong-typed value rewritten");
        Check(reg.Values["WinControlBar.Hub"].IsRegSz, "stored value now REG_SZ");

        // Disable removes only the Hub value and is idempotent.
        int setsBeforeDisable = reg.SetCalls;
        AutostartState d1 = plainSvc.Disable();
        Check(!d1.Installed && !d1.UpToDate && d1.Changed && d1.Command is null && d1.LastError is null, "disable removes value");
        Equal(d1.ExpectedCommand, plainCmd, "disable still reports expected command");
        Check(!reg.Values.ContainsKey("WinControlBar.Hub"), "Hub value gone after disable");
        Check(reg.Values.TryGetValue("WinControlBar", out appStored) && appStored == (true, appValue), "App Run value untouched by disable");
        Check(reg.Values.TryGetValue("OneDrive", out otherStored) && otherStored == (true, otherValue), "other Run value untouched by disable");
        Equal(reg.DeleteCalls, 1, "delete attempted once");
        AutostartState d2 = plainSvc.Disable();
        Check(!d2.Installed && !d2.Changed && d2.LastError is null, "second disable idempotent");
        Equal(reg.DeleteCalls, 2, "second disable calls delete again harmlessly");
        Equal(reg.SetCalls, setsBeforeDisable, "disable performs no writes");

        // Invalid executable: no write, reports existing value, disable still works.
        var noExeReg = new FakeAutostartRegistry();
        noExeReg.Values["WinControlBar.Hub"] = (true, "stale");
        var badExeSvc = new AutostartService(noExeReg, "WinControlBar.Hub.exe", local, local);
        AutostartState qb = badExeSvc.Query();
        Check(qb.Installed && !qb.UpToDate && qb.Command == "stale" && qb.ExpectedCommand is null && qb.LastError == AutostartErrorCodes.InvalidExecutable, "invalid exe query reports existing value + fixed code");
        AutostartState eb = badExeSvc.Enable();
        Check(noExeReg.SetCalls == 0 && eb.LastError == AutostartErrorCodes.InvalidExecutable && !eb.Changed && eb.Installed && eb.Command == "stale", "invalid exe enable performs no write");
        AutostartState db = badExeSvc.Disable();
        Check(!db.Installed && db.Changed && db.LastError is null, "invalid exe can still be disabled");
        Equal(noExeReg.SetCalls, 0, "invalid exe never writes");

        // Invalid state dir: no write.
        var badDirReg = new FakeAutostartRegistry();
        var badDirSvc = new AutostartService(badDirReg, exe1, @"..\relative", local);
        AutostartState qbd = badDirSvc.Query();
        Check(!qbd.Installed && qbd.ExpectedCommand is null && qbd.LastError == AutostartErrorCodes.InvalidStateDir, "invalid state dir query state");
        AutostartState ebd = badDirSvc.Enable();
        Check(badDirReg.SetCalls == 0 && ebd.LastError == AutostartErrorCodes.InvalidStateDir && !ebd.Changed && ebd.ExpectedCommand is null, "invalid state dir enable no write");

        // Registry failures: fixed codes, never exceptions.
        var allFailReg = new FakeAutostartRegistry { ThrowOnGet = true, ThrowOnSet = true, ThrowOnDelete = true };
        allFailReg.Values["WinControlBar.Hub"] = (true, "x");
        var allFailSvc = new AutostartService(allFailReg, exe1, local, local);
        AutostartState qt = allFailSvc.Query();
        Check(!qt.Installed && qt.LastError == AutostartErrorCodes.RegistryError && !qt.Changed, "query registry error fixed code");
        AutostartState et = allFailSvc.Enable();
        Check(et.LastError == AutostartErrorCodes.RegistryError && !et.Changed && !et.UpToDate, "enable registry error fixed code");
        AutostartState dt = allFailSvc.Disable();
        Check(dt.LastError == AutostartErrorCodes.RegistryError && !dt.Changed && !dt.Installed, "disable registry error fixed code");

        var setFailReg = new FakeAutostartRegistry { ThrowOnSet = true };
        var setFailSvc = new AutostartService(setFailReg, exe1, local, local);
        AutostartState es = setFailSvc.Enable();
        Check(es.LastError == AutostartErrorCodes.RegistryError && !es.Changed && !es.Installed && es.ExpectedCommand == "\"" + exe1 + "\" --background", "set failure reports registry_error without throw");
        Equal(setFailReg.SetCalls, 1, "set failure attempted one write");

        var delFailReg = new FakeAutostartRegistry { ThrowOnDelete = true };
        delFailReg.Values["WinControlBar.Hub"] = (true, "x");
        var delFailSvc = new AutostartService(delFailReg, exe1, local, local);
        AutostartState dd = delFailSvc.Disable();
        Check(delFailReg.DeleteCalls == 1 && dd.LastError == AutostartErrorCodes.RegistryError && !dd.Changed && dd.Installed && dd.Command == "x", "delete failure keeps installed state with fixed code");

        // Applied command parses to exactly the Hub CLI arguments accepted by HubCommandLine.Parse.
        AutostartState fresh = new AutostartService(new FakeAutostartRegistry(), exe1, custom, local).Enable();
        string[] argv = SplitCommandLine(fresh.Command!);
        HubCommandLineResult hubParsed = HubCommandLine.Parse(argv.Skip(1).ToArray());
        Equal(hubParsed.Kind, HubCommandLineKind.Run, "installed argv parses as Hub run options");
        Check(hubParsed.Options!.Background, "installed argv carries --background");
        Equal(hubParsed.Options.StateDir, custom, "installed argv carries custom --state-dir");
    }
}

// ---------------------------------------------------------------- fakes

internal sealed class FakeProcessProbe : IHookProcessProbe
{
    private readonly object _sync = new();
    private HookTargetProcess? _target;
    private int _explorerPid = 100;
    private bool _terminateResult = true;
    private bool _explorerThrows;
    private int _findThrowsRemaining;
    private int _findCalls;
    private int _isAliveCalls;
    private int _explorerCalls;
    private int _terminateCalls;
    private readonly List<HookTargetProcess> _terminated = new();

    public HookTargetProcess? Target
    {
        get { lock (_sync) return _target; }
        set { lock (_sync) _target = value; }
    }

    public int ExplorerPid
    {
        get { lock (_sync) return _explorerPid; }
        set { lock (_sync) _explorerPid = value; }
    }

    public bool TerminateResult
    {
        get { lock (_sync) return _terminateResult; }
        set { lock (_sync) _terminateResult = value; }
    }

    public bool ExplorerThrows
    {
        get { lock (_sync) return _explorerThrows; }
        set { lock (_sync) _explorerThrows = value; }
    }

    public int FindThrowsRemaining
    {
        get { lock (_sync) return _findThrowsRemaining; }
        set { lock (_sync) _findThrowsRemaining = value; }
    }

    public int FindCalls { get { lock (_sync) return _findCalls; } }
    public int IsAliveCalls { get { lock (_sync) return _isAliveCalls; } }
    public int ExplorerCalls { get { lock (_sync) return _explorerCalls; } }
    public int TerminateCalls { get { lock (_sync) return _terminateCalls; } }

    public HookTargetProcess[] Terminated
    {
        get { lock (_sync) return _terminated.ToArray(); }
    }

    public HookTargetProcess? FindTarget()
    {
        lock (_sync)
        {
            _findCalls++;
            if (_findThrowsRemaining > 0)
            {
                _findThrowsRemaining--;
                throw new InvalidOperationException("probe failure token=secret");
            }
            return _target;
        }
    }

    public bool IsAlive(HookTargetProcess target)
    {
        lock (_sync)
        {
            _isAliveCalls++;
            return _target is not null && _target.Pid == target.Pid && _target.StartTimeUtcTicks == target.StartTimeUtcTicks;
        }
    }

    public int GetExplorerPid()
    {
        lock (_sync)
        {
            _explorerCalls++;
            if (_explorerThrows) throw new InvalidOperationException("explorer failure token=secret");
            return _explorerPid;
        }
    }

    public bool Terminate(HookTargetProcess target)
    {
        lock (_sync)
        {
            _terminateCalls++;
            _terminated.Add(target);
            if (!_terminateResult) return false;
            if (_target is not null && _target.Pid == target.Pid && _target.StartTimeUtcTicks == target.StartTimeUtcTicks)
                _target = null;
            return true;
        }
    }
}

internal sealed class FakeInjector : IHookInjector
{
    private readonly object _sync = new();
    private readonly List<(int Pid, string Dll, string DataDir)> _calls = new();
    private readonly Queue<Func<HookInjectionResult>> _results = new();
    private Func<int, HookInjectionResult>? _handler;

    public Func<int, HookInjectionResult>? Handler
    {
        get { lock (_sync) return _handler; }
        set { lock (_sync) _handler = value; }
    }

    public (int Pid, string Dll, string DataDir)[] Calls
    {
        get { lock (_sync) return _calls.ToArray(); }
    }

    public int CallCount
    {
        get { lock (_sync) return _calls.Count; }
    }

    public void Enqueue(HookInjectionResult result)
    {
        lock (_sync) _results.Enqueue(() => result);
    }

    public HookInjectionResult Inject(int targetPid, string hookDllPath, string dataDir)
    {
        Func<int, HookInjectionResult>? handler;
        Func<HookInjectionResult>? queued = null;
        lock (_sync)
        {
            _calls.Add((targetPid, hookDllPath, dataDir));
            handler = _handler;
            if (handler is null && _results.Count > 0) queued = _results.Dequeue();
        }
        if (handler is not null) return handler(targetPid);
        if (queued is not null) return queued();
        return HookInjectionResult.Ok();
    }
}

internal sealed class FakeReloadSignal : IHookReloadSignal
{
    private int _signals;

    public int Signals => Volatile.Read(ref _signals);

    public void Signal() => Interlocked.Increment(ref _signals);
}

internal sealed class FakeClock
{
    private readonly object _sync = new();
    private DateTimeOffset _now;

    public FakeClock(DateTimeOffset start) => _now = start;

    public DateTimeOffset Now
    {
        get { lock (_sync) return _now; }
        set { lock (_sync) _now = value; }
    }
}

internal sealed class LogSink
{
    private readonly object _sync = new();
    private readonly List<string> _lines = new();

    public void Add(string line)
    {
        lock (_sync) _lines.Add(line);
    }

    public string[] Snapshot()
    {
        lock (_sync) return _lines.ToArray();
    }

    public string Joined => string.Join("\n", Snapshot());
}

internal sealed class FakeAutostartRegistry : IAutostartRegistry
{
    private readonly object _sync = new();

    public readonly Dictionary<string, (bool IsRegSz, string? Value)> Values = new(StringComparer.Ordinal);
    public bool ThrowOnGet;
    public bool ThrowOnSet;
    public bool ThrowOnDelete;
    public int GetCalls;
    public int SetCalls;
    public int DeleteCalls;

    public AutostartRegistryValue GetValue(string valueName)
    {
        lock (_sync)
        {
            GetCalls++;
            if (ThrowOnGet) throw new InvalidOperationException("fake registry get failure token=abc");
            if (Values.TryGetValue(valueName, out var v)) return new AutostartRegistryValue(true, v.IsRegSz, v.Value);
            return new AutostartRegistryValue(false, false, null);
        }
    }

    public void SetString(string valueName, string value)
    {
        lock (_sync)
        {
            SetCalls++;
            if (ThrowOnSet) throw new InvalidOperationException("fake registry set failure token=abc");
            Values[valueName] = (true, value);
        }
    }

    public bool DeleteValue(string valueName)
    {
        lock (_sync)
        {
            DeleteCalls++;
            if (ThrowOnDelete) throw new InvalidOperationException("fake registry delete failure token=abc");
            return Values.Remove(valueName);
        }
    }
}
