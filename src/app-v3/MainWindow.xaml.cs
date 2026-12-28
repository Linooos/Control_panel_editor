using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using WinControlBar.App.Services;
using WinControlBar.App.Views;
using Windows.Graphics;
using WinRT.Interop;

namespace WinControlBar.App;

public sealed partial class MainWindow : Window
{
    // In Minimal display mode (window narrower than CompactModeThresholdWidth) the
    // NavigationView pane collapses into an overlay TogglePaneButton drawn at the
    // top-left of the content area. Reserve that strip so page titles never sit
    // underneath the hamburger button; Expanded/Compact layouts keep zero margin.
    private const double MinimalNavigationSafeTop = 48;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly AppWindow _appWindow;
    private readonly TrayIconService _tray;
    private readonly TrayMenuWindow _trayMenu;
    private bool _reallyExiting;
    private bool _cleanedUp;

    public MainWindow(bool startHidden)
    {
        InitializeComponent();

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        IntPtr hwnd = WindowNative.GetWindowHandle(this);
        WindowId windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "WinControlBar.ico");
        if (File.Exists(iconPath))
        {
            _appWindow.SetIcon(iconPath);
            TitleBarIcon.Source = new BitmapImage(new Uri(iconPath));
        }

        uint dpi = GetDpiForWindow(hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        var displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
        var work = displayArea.WorkArea;

        int targetW = (int)Math.Min(1040 * scale, work.Width * 0.88);
        int targetH = (int)Math.Min(720 * scale, work.Height * 0.88);
        targetW = Math.Max(targetW, Math.Min((int)(640 * scale), work.Width));
        targetH = Math.Max(targetH, Math.Min((int)(480 * scale), work.Height));

        int posX = work.X + (work.Width - targetW) / 2;
        int posY = work.Y + (work.Height - targetH) / 2;
        _appWindow.MoveAndResize(new RectInt32(posX, posY, targetW, targetH));

        double logicalW = targetW / scale;
        if (logicalW < 920)
        {
            NavView.IsPaneOpen = false;
        }

        _appWindow.Closing += AppWindow_Closing;

        _trayMenu = new TrayMenuWindow();
        _trayMenu.SettingsClicked += () => DispatcherQueue.TryEnqueue(ShowAndBringToFront);
        _trayMenu.ResetClicked += () => DispatcherQueue.TryEnqueue(async () =>
        {
            App.Config.Current.Enabled = true;
            App.Config.Save(notifyHook: true);
            if (App.LegacyInjectorActive)
            {
                await App.Injector.ResetAndReconnectAsync();
            }
        });
        _trayMenu.StopAndExitClicked += () => DispatcherQueue.TryEnqueue(async () =>
        {
            App.Config.Current.Enabled = false;
            App.Config.Save(notifyHook: true);
            if (App.LegacyInjectorActive)
            {
                await App.Injector.DetachTakeoverAsync();
            }
            ExitApplication();
        });

        _tray = new TrayIconService(hwnd, App.Config.Current.ShowTrayIcon);
        _tray.ShowRequested += () => DispatcherQueue.TryEnqueue(ShowAndBringToFront);
        _tray.ContextMenuRequested += (x, y) => DispatcherQueue.TryEnqueue(() => _trayMenu.ShowAtCursor(x, y));

        App.Injector.NotificationRequested += OnNotificationRequested;
        Loc.LanguageChanged += OnLanguageChanged;
        NavView.Loaded += (_, _) =>
        {
            ApplyLanguage();
            ApplyNavigationSafeArea();
        };
        NavView.DisplayModeChanged += (_, _) => ApplyNavigationSafeArea();
        NavView.SizeChanged += (_, _) => ApplyNavigationSafeArea();
        ApplyLanguage();

        if (startHidden)
        {
            _appWindow.Hide();
        }

        ContentFrame.Navigate(typeof(OverviewPage));
    }

    private void ApplyNavigationSafeArea()
    {
        double top = NavView.DisplayMode == NavigationViewDisplayMode.Minimal
            ? MinimalNavigationSafeTop
            : 0;
        var margin = new Thickness(0, top, 0, 0);
        if (ContentFrame.Margin != margin)
        {
            ContentFrame.Margin = margin;
        }
    }

    private void OnNotificationRequested(string title, string body) =>
        DispatcherQueue.TryEnqueue(() => _tray.ShowNotification(title, body));

    private void OnLanguageChanged() =>
        DispatcherQueue.TryEnqueue(ApplyLanguage);

    private void ApplyLanguage()
    {
        TitleBadgeText.Text = Loc.T("title_badge");
        NavOverview.Content = Loc.T("nav_overview");
        NavTiles.Content = Loc.T("nav_tiles");
        NavActions.Content = Loc.T("nav_actions");
        NavSliderArea.Content = Loc.T("nav_slider_area");
        NavMcp.Content = Loc.T("nav_mcp");
        NavAbout.Content = Loc.T("nav_about");
        if (NavView.SettingsItem is NavigationViewItem settingsItem)
        {
            settingsItem.Content = Loc.T("nav_settings");
        }
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_reallyExiting && App.Config.Current.MinimizeToTray)
        {
            args.Cancel = true;
            // Never leave the MCP listener running without a visible window:
            // hiding to tray stops it; showing again requires an explicit gesture.
            App.Mcp.Stop();
            _appWindow.Hide();
            return;
        }
        CleanupBeforeExit();
    }

    public void ShowAndBringToFront()
    {
        _appWindow.Show();
        Activate();
    }

    public void SetTrayIconVisible(bool visible)
    {
        _tray.SetVisible(visible);
        if (!visible) _trayMenu.HideMenu();
    }

    public void ExitApplication()
    {
        _reallyExiting = true;
        CleanupBeforeExit();
        Close();
    }

    private void CleanupBeforeExit()
    {
        if (_cleanedUp) return;
        _cleanedUp = true;
        // Stop MCP listener before the original injector/tray cleanup. This is
        // idempotent and runs only once even if Closing is raised twice.
        App.Mcp.Stop();
        Loc.LanguageChanged -= OnLanguageChanged;
        App.Injector.NotificationRequested -= OnNotificationRequested;
        _trayMenu.Cleanup();
        _tray.Dispose();
        App.Injector.Dispose();
        App.HubLifecycle.Dispose();
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            switch (tag)
            {
                case "overview": ContentFrame.Navigate(typeof(OverviewPage)); break;
                case "tiles": ContentFrame.Navigate(typeof(TilesPage)); break;
                case "actions": ContentFrame.Navigate(typeof(CustomActionsPage)); break;
                case "sliderarea": ContentFrame.Navigate(typeof(SliderAreaPage)); break;
                case "mcp": ContentFrame.Navigate(typeof(McpPage)); break;
                case "about": ContentFrame.Navigate(typeof(AboutPage)); break;
            }
        }
    }
}
