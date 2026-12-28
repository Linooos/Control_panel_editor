using System.Runtime.InteropServices;
using System.Text;
using WinControlBar.Hub.Core.Host;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;

namespace WinControlBar.Hub;

/// <summary>
/// Native Hub executable entry point: parses the fixed process-start options,
/// validates an optional narrowing v4 catalog before touching state, then runs
/// the loopback HTTP host, v4/legacy runtimes, proto2 bridge, optional Hook
/// supervisor and discovery lifecycle until a console/termination signal asks
/// for graceful shutdown. There is no HTTP route that changes these options.
/// </summary>
public static class Program
{
    public const int ExitOk = 0;
    public const int ExitFailure = 1;
    public const int ExitUsage = 2;

    public static async Task<int> Main(string[] args)
    {
        bool backgroundArg = args.Any(a => string.Equals(a, "--background", StringComparison.Ordinal));
        if (args.Length > 0 && string.Equals(args[0], "autostart", StringComparison.Ordinal))
        {
            NativeConsole.Prepare(background: false);
            return RunAutostart(args);
        }

        HubCommandLineResult parsed = HubCommandLine.Parse(args);
        bool background = parsed.Kind == HubCommandLineKind.Run
            ? parsed.Options?.Background == true
            : backgroundArg;
        // WinExe has no console by default. Do this before the first Console
        // access; --background never attaches, creates, or writes to a console.
        NativeConsole.Prepare(background);
        switch (parsed.Kind)
        {
            case HubCommandLineKind.Help:
                Console.Out.WriteLine(HubCommandLine.HelpText);
                return ExitOk;
            case HubCommandLineKind.Version:
                Console.Out.WriteLine(HubCommandLine.VersionLine);
                return ExitOk;
            case HubCommandLineKind.Error:
                if (!background)
                    Console.Error.WriteLine(HubCommandLine.ProductName + ": " + parsed.Error);
                return ExitUsage;
            case HubCommandLineKind.Run:
                return await RunAsync(parsed.Options!).ConfigureAwait(false);
            default:
                if (!background)
                    Console.Error.WriteLine(HubCommandLine.ProductName + ": invalid command line state");
                return ExitUsage;
        }
    }

    /// <summary>
    /// Parses <c>autostart install|remove|status [--state-dir DIR]</c>. Pure and
    /// side-effect free so tests can exercise every shape without touching HKCU.
    /// </summary>
    public static bool TryParseAutostartArgs(
        string[]? args, out string action, out string? stateDir, out string? error)
    {
        action = "";
        stateDir = null;
        error = null;
        if (args == null || args.Length < 2 || !string.Equals(args[0], "autostart", StringComparison.Ordinal))
        {
            error = "autostart requires install, remove, or status";
            return false;
        }
        string candidate = args[1];
        if (candidate is not ("install" or "remove" or "status"))
        {
            error = "autostart action must be install, remove, or status";
            return false;
        }
        action = candidate;
        for (int index = 2; index < args.Length; index++)
        {
            if (!string.Equals(args[index], "--state-dir", StringComparison.Ordinal))
            {
                error = "unexpected autostart argument";
                return false;
            }
            if (stateDir != null || index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]))
            {
                error = "autostart --state-dir requires one directory";
                return false;
            }
            stateDir = args[++index];
        }
        return true;
    }

    /// <summary>Fixed, non-sensitive key=value output for the App-side parser.</summary>
    public static string FormatAutostartState(AutostartState state)
    {
        var builder = new StringBuilder();
        builder.Append("installed=").Append(state.Installed ? "true" : "false").Append('\n');
        builder.Append("upToDate=").Append(state.UpToDate ? "true" : "false").Append('\n');
        builder.Append("changed=").Append(state.Changed ? "true" : "false").Append('\n');
        builder.Append("lastError=").Append(string.IsNullOrEmpty(state.LastError) ? "none" : state.LastError).Append('\n');
        return builder.ToString();
    }

    public static int AutostartExitCode(AutostartState state) =>
        state.LastError is null ? ExitOk : ExitFailure;

    private static int RunAutostart(string[] args)
    {
        if (!TryParseAutostartArgs(args, out string action, out string? stateDir, out string? error))
        {
            Console.Error.WriteLine(HubCommandLine.ProductName + ": " + error);
            return ExitUsage;
        }
        try
        {
            AutostartService service = AutostartService.CreateCurrentUser(stateDir);
            AutostartState state = action switch
            {
                "install" => service.Enable(),
                "remove" => service.Disable(),
                _ => service.Query(),
            };
            Console.Out.Write(FormatAutostartState(state));
            Console.Out.Flush();
            return AutostartExitCode(state);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(HubCommandLine.ProductName + ": autostart failed: " + ex.GetType().Name);
            return ExitFailure;
        }
    }

    private static async Task<int> RunAsync(HubOptions options)
    {
        // Validate an optional narrowing catalog before creating/locking state.
        V4Catalog catalog;
        try
        {
            catalog = options.V4CatalogFile is null
                ? V4Catalog.Default
                : V4Catalog.FromFile(options.V4CatalogFile);
        }
        catch (HubApiException ex)
        {
            if (!options.Background)
                Console.Error.WriteLine(HubCommandLine.ProductName + ": invalid --v4-catalog-file: " + ex.Code);
            return ExitUsage;
        }
        catch (Exception ex)
        {
            if (!options.Background)
                Console.Error.WriteLine(HubCommandLine.ProductName + ": invalid --v4-catalog-file: " + ex.GetType().Name);
            return ExitUsage;
        }

        if (options.Background) TryHideOwnBackgroundConsole();

        HubApplication application;
        try
        {
            application = await HubApplication.StartAsync(
                options,
                catalog: catalog,
                consoleLogger: !options.Background,
                cancellationToken: CancellationToken.None).ConfigureAwait(false);
        }
        catch (HubAlreadyRunningException)
        {
            if (!options.Background)
                Console.Error.WriteLine("already_running");
            return ExitUsage;
        }
        catch (Exception ex)
        {
            if (!options.Background)
                Console.Error.WriteLine(HubCommandLine.ProductName + ": startup failed: " + ex.GetType().Name);
            return ExitFailure;
        }

        using var stop = new CancellationTokenSource();
        using IDisposable registrations = RegisterStopSignals(stop, includeConsoleSignals: !options.Background);
        try
        {
            if (!options.Background)
            {
                Console.Out.WriteLine(application.ReadyLine);
                Console.Out.Flush();
            }
            try
            {
                await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Graceful shutdown requested by console/termination signal.
            }
        }
        finally
        {
            await application.DisposeAsync().ConfigureAwait(false);
        }
        return ExitOk;
    }

    private static IDisposable RegisterStopSignals(CancellationTokenSource stop, bool includeConsoleSignals)
    {
        var disposables = new List<IDisposable>();

        void RequestStop()
        {
            try { stop.Cancel(); } catch (ObjectDisposedException) { /* late signal during exit */ }
        }

        EventHandler processExitHandler = (_, _) => RequestStop();
        AppDomain.CurrentDomain.ProcessExit += processExitHandler;
        disposables.Add(new ActionDisposable(() => AppDomain.CurrentDomain.ProcessExit -= processExitHandler));

        if (!includeConsoleSignals)
            return new CompositeDisposable(disposables);

        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            RequestStop();
        };
        Console.CancelKeyPress += cancelHandler;
        disposables.Add(new ActionDisposable(() => Console.CancelKeyPress -= cancelHandler));

        RegisterPosixSignal(PosixSignal.SIGTERM, RequestStop, disposables);
        RegisterPosixSignal(PosixSignal.SIGINT, RequestStop, disposables);
        RegisterPosixSignal(PosixSignal.SIGQUIT, RequestStop, disposables);
        return new CompositeDisposable(disposables);
    }

    private static void RegisterPosixSignal(PosixSignal signal, Action requestStop, List<IDisposable> disposables)
    {
        try
        {
            PosixSignalRegistration registration = PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                requestStop();
            });
            disposables.Add(registration);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException or ArgumentException)
        {
            // Console.CancelKeyPress remains the portable fallback.
        }
    }

    private static void TryHideOwnBackgroundConsole()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr window = GetConsoleWindow();
            if (window == IntPtr.Zero) return;
            uint[] processes = new uint[2];
            uint count = GetConsoleProcessList(processes, (uint)processes.Length);
            // Only hide a console created solely for this background process; never
            // hide a terminal that is shared with the operator's shell.
            if (count == 1) ShowWindow(window, 0);
        }
        catch
        {
            // Console hiding is best-effort; --background never writes stdout.
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private sealed class ActionDisposable : IDisposable
    {
        private Action? _dispose;

        public ActionDisposable(Action dispose)
        {
            _dispose = dispose;
        }

        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }

    private sealed class CompositeDisposable : IDisposable
    {
        private readonly List<IDisposable> _items;
        private int _disposed;

        public CompositeDisposable(List<IDisposable> items)
        {
            _items = items;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                try { _items[i].Dispose(); } catch { /* best-effort unregistration */ }
            }
        }
    }
}
