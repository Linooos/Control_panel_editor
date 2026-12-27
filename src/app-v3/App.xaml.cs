using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinControlBar.App.Mcp;
using WinControlBar.App.Services;

namespace WinControlBar.App;

public partial class App : Application
{
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static Mutex? _singleInstanceMutex;

    public static ConfigService Config { get; private set; } = null!;
    public static HookInjectorService Injector { get; private set; } = null!;
    public static McpRuntimeService Mcp { get; private set; } = null!;
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        _singleInstanceMutex = new Mutex(true, "Local\\WinControlBar_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            IntPtr existing = FindWindowW(null, "WinControlBar");
            if (existing != IntPtr.Zero)
            {
                ShowWindow(existing, SW_SHOW);
                ShowWindow(existing, SW_RESTORE);
                SetForegroundWindow(existing);
            }
            Environment.Exit(0);
            return;
        }

        InitializeComponent();
        Config = new ConfigService();
        Loc.SetLanguage(Config.Current.Language, raiseEvent: false);
        // Configs written before defaultTitleKey existed still hold a title in
        // whichever language created them. Reconcile untouched factory defaults
        // with the persisted UI language; customized titles stay as-is. Do not
        // save over a damaged main config while it is being recovered.
        if (Config.LastLoadError == null
            && DefaultActionLocalization.LocalizeDefaultActions(Config.Current.CustomActions, Loc.CurrentLanguage))
        {
            Config.Save(notifyHook: false);
        }
        Injector = new HookInjectorService(Config);
        // Always constructed stopped/read-only. Never auto-started by startup or --background.
        Mcp = new McpRuntimeService();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool startInBackground = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));

        MainWindowInstance = new MainWindow(startInBackground);
        Injector.StartWatching();

        if (!startInBackground)
        {
            MainWindowInstance.Activate();
        }
    }
}
