using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

public sealed class PreviewTileItem
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "\uE713";
    public ImageSource? CustomImageSource { get; init; }
    public Visibility GlyphVisibility => CustomImageSource == null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ImageVisibility => CustomImageSource != null ? Visibility.Visible : Visibility.Collapsed;
    public bool IsCustom { get; init; }
    public Brush TileBackground { get; init; } = null!;
    public Brush TileBorderBrush { get; init; } = null!;
    public Brush IconForeground { get; init; } = null!;
}

public sealed partial class OverviewPage : Page
{
    private readonly ObservableCollection<PreviewTileItem> _previewItems = new();
    private readonly DispatcherTimer _hubTimer;
    private HubServiceSnapshot _hubSnapshot = new();
    private bool _initializing;
    private bool _isCompactLayout;
    private bool _savingOrder;
    private bool _themeSubscribed;
    private bool _hubLoaded;
    private bool _hubBusy;
    private bool _hubRefreshing;
    private bool _hubInitializing;
    private bool _startFailed;
    private bool _autostartError;

    public OverviewPage()
    {
        InitializeComponent();
        PreviewGridView.ItemsSource = _previewItems;
        _hubTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _hubTimer.Tick += HubTimer_Tick;
        Loaded += OverviewPage_Loaded;
        Unloaded += OverviewPage_Unloaded;
    }

    private void OverviewPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ActualThemeChanged += OverviewPage_ActualThemeChanged;
            _themeSubscribed = true;
        }
        App.Injector.StatusChanged += OnInjectorStatusChanged;
        App.Config.ConfigChanged += OnConfigChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        UpdateResponsiveLayout(ActualWidth);
        ApplyLanguage();
        RefreshUI();
        _hubLoaded = true;
        _hubTimer.Start();
        _ = RefreshHubAsync();
    }

    private void OverviewPage_Unloaded(object sender, RoutedEventArgs e)
    {
        if (_themeSubscribed)
        {
            ActualThemeChanged -= OverviewPage_ActualThemeChanged;
            _themeSubscribed = false;
        }
        App.Injector.StatusChanged -= OnInjectorStatusChanged;
        App.Config.ConfigChanged -= OnConfigChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        _hubLoaded = false;
        _hubTimer.Stop();
    }

    private void OverviewPage_ActualThemeChanged(FrameworkElement sender, object args)
    {
        // Both the status dot and the programmatic preview tiles hold local
        // Brush values; resolve them again from the new theme.
        RefreshStatus();
        BuildPreview();
        ApplyHubUi();
    }

    private void OnLanguageChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        ApplyLanguage();
        RefreshUI();
    });

    private void ApplyLanguage()
    {
        OvTitleText.Text = Loc.T("ov_title");
        OvDescText.Text = Loc.T("ov_desc");
        OvEnableTitleText.Text = Loc.T("ov_enable_title");
        OvEnableDescText.Text = Loc.T("ov_enable_desc");
        OvEngineTitleText.Text = Loc.T("ov_engine_title");
        OvOpenCcText.Text = Loc.T("ov_open_cc");
        ResetHookBtn.Content = Loc.T("ov_reset_hook");
        DetachHookBtn.Content = Loc.T("ov_detach_hook");
        // The visible title/label is a sibling TextBlock, so give the interactive
        // controls the same localized text as their accessible name.
        AutomationProperties.SetName(MasterToggle, Loc.T("ov_enable_title"));
        AutomationProperties.SetName(OpenControlCenterBtn, Loc.T("ov_open_cc"));
        OvPreviewTitleText.Text = Loc.T("ov_preview_title");
        OvPreviewDescText.Text = Loc.T("ov_preview_desc");
        OvHubTitleText.Text = Loc.T("hub_title");
        OvHubDescText.Text = Loc.T("hub_desc");
        HubStartText.Text = Loc.T("hub_start");
        RefreshHubBtn.Content = Loc.T("hub_refresh");
        HubAutostartCheck.Content = Loc.T("hub_autostart");
        HubMcpNoteText.Text = Loc.T("hub_mcp_note");
        AutomationProperties.SetName(StartHubBtn, Loc.T("hub_start"));
        AutomationProperties.SetName(RefreshHubBtn, Loc.T("hub_refresh"));
        AutomationProperties.SetName(HubAutostartCheck, Loc.T("hub_autostart"));
        UpdateCompatWarning();
        ApplyHubUi();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OSVERSIONINFOW
    {
        public uint dwOSVersionInfoSize;
        public uint dwMajorVersion;
        public uint dwMinorVersion;
        public uint dwBuildNumber;
        public uint dwPlatformId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szCSDVersion;
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetVersion(ref OSVERSIONINFOW versionInfo);

    private static (uint major, uint build) GetRealWindowsVersion()
    {
        var info = new OSVERSIONINFOW { dwOSVersionInfoSize = (uint)Marshal.SizeOf<OSVERSIONINFOW>() };
        if (RtlGetVersion(ref info) == 0)
        {
            return (info.dwMajorVersion, info.dwBuildNumber);
        }
        var v = Environment.OSVersion.Version;
        return ((uint)v.Major, (uint)v.Build);
    }

    private void UpdateCompatWarning()
    {
        var (major, build) = GetRealWindowsVersion();

        bool inRange = major == 10 && build >= 26100 && build < 26400;

        if (inRange)
        {
            CompatWarningBar.IsOpen = false;
            return;
        }

        CompatWarningBar.Title = Loc.T("ov_compat_title");
        CompatWarningBar.Message = Loc.T("ov_compat_out_of_range");
        CompatWarningBar.IsOpen = true;
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
    }

    private void UpdateResponsiveLayout(double width)
    {
        bool compact = width < 760;
        if (compact == _isCompactLayout && width > 0) return;
        _isCompactLayout = compact;

        if (compact)
        {
            PreviewCol.Width = new GridLength(0);
            Grid.SetRow(PreviewSection, 1);
            Grid.SetColumn(PreviewSection, 0);
            Grid.SetColumnSpan(ControlsSection, 2);
            Grid.SetColumnSpan(PreviewSection, 2);
            PreviewSection.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            PreviewCol.Width = new GridLength(356);
            Grid.SetRow(PreviewSection, 0);
            Grid.SetColumn(PreviewSection, 1);
            Grid.SetColumnSpan(ControlsSection, 1);
            Grid.SetColumnSpan(PreviewSection, 1);
            PreviewSection.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
    }

    private void OnInjectorStatusChanged() => DispatcherQueue.TryEnqueue(RefreshStatus);
    private void OnConfigChanged()
    {
        if (_savingOrder) return;
        DispatcherQueue.TryEnqueue(RefreshUI);
    }

    private void RefreshStatus()
    {
        if (App.LegacyInjectorActive)
        {
            // Legacy compatibility fallback only: the App still owns injection
            // when a non-native Hub was discovered.
            StatusText.Text = App.Injector.StatusMessage;
            SetDot(StatusDot, App.Injector.IsConnected ? "SystemFillColorSuccessBrush" : "SystemFillColorCautionBrush");
            return;
        }

        HubHookStatus? hook = _hubSnapshot.HasNativeStatus ? _hubSnapshot.Status!.Hook : null;
        if (hook != null)
        {
            HubHookUiState hookState = HubLifecycleRules.MapHookState(
                hook, _hubSnapshot.Status!.Bridge.HookConnected);
            StatusText.Text = Loc.T(HubLifecycleRules.HookStateCopyKey(hookState));
            SetDot(StatusDot, hookState == HubHookUiState.Connected
                ? "SystemFillColorSuccessBrush"
                : hookState is HubHookUiState.MissingComponent or HubHookUiState.Failed or HubHookUiState.PausedByGuard
                    ? "SystemFillColorCriticalBrush"
                    : "SystemFillColorCautionBrush");
            return;
        }

        StatusText.Text = Loc.T(HubLifecycleRules.HookStateCopyKey(HubHookUiState.NotRunning));
        SetDot(StatusDot, "SystemFillColorCautionBrush");
    }

    private static void SetDot(Ellipse dot, string resourceKey)
    {
        dot.Fill = Application.Current.Resources.TryGetValue(resourceKey, out object value) && value is Brush brush
            ? brush
            : new SolidColorBrush(Colors.Gray);
    }

    private void RefreshUI()
    {
        _initializing = true;
        MasterToggle.IsOn = App.Config.Current.Enabled;
        _initializing = false;

        ApplyHubUi();
        BuildPreview();
    }

    private void HubTimer_Tick(object? sender, object e)
    {
        _ = RefreshHubAsync();
    }

    private async Task RefreshHubAsync()
    {
        if (_hubRefreshing || _hubBusy) return;
        _hubRefreshing = true;
        try
        {
            HubServiceSnapshot snapshot = await App.HubLifecycle.RefreshAsync();
            if (!_hubLoaded) return;
            _hubSnapshot = snapshot;
            ApplyHubUi();
        }
        catch
        {
            // Keep the last known state; the next timer tick retries.
        }
        finally
        {
            _hubRefreshing = false;
        }
    }

    private void ApplyHubUi()
    {
        _hubInitializing = true;
        HubAutostartCheck.IsChecked = App.Config.Current.HubAutoStart;
        _hubInitializing = false;

        string stateKey = _hubBusy
            ? "hub_state_starting"
            : HubLifecycleRules.ServiceStateCopyKey(_hubSnapshot.State);
        HubStatusText.Text = Loc.T(stateKey);
        SetDot(HubStatusDot, _hubSnapshot.State switch
        {
            HubServiceState.Running => "SystemFillColorSuccessBrush",
            HubServiceState.Starting => "SystemFillColorCautionBrush",
            HubServiceState.LegacyUnsupported or HubServiceState.VersionUnsupported => "SystemFillColorCautionBrush",
            _ => "SystemFillColorCautionBrush",
        });

        bool exeAvailable = _hubSnapshot.HubExeAvailable;
        StartHubBtn.IsEnabled = !_hubBusy && HubLifecycleRules.CanStart(_hubSnapshot.State, exeAvailable);
        RefreshHubBtn.IsEnabled = !_hubBusy;
        HubAutostartCheck.IsEnabled = exeAvailable && !_hubBusy;

        string hintKey = App.Config.Current.HubAutoStart ? "hub_autostart_hint" : "hub_autostart_off_hint";
        HubAutostartHintText.Text = Loc.T(hintKey);

        string detail = "";
        if (!_hubBusy)
        {
            if (_hubSnapshot.State == HubServiceState.LegacyUnsupported)
                detail = Loc.T("hub_legacy_hint");
            else if (!exeAvailable)
                detail = Loc.T("hub_exe_missing");
            else if (_autostartError)
                detail = Loc.T("hub_autostart_failed");
            else if (_startFailed)
                detail = Loc.T("hub_start_failed");
        }
        HubDetailText.Text = detail;
        HubDetailText.Visibility = detail.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        ApplyHookButtons();
        RefreshStatus();
    }

    private void ApplyHookButtons()
    {
        bool canUseHook = !_hubBusy &&
            HubLifecycleRules.CanUseHookActions(_hubSnapshot.State, App.LegacyInjectorActive);
        ResetHookBtn.IsEnabled = canUseHook;
        DetachHookBtn.IsEnabled = canUseHook;
    }

    private void BuildPreview()
    {
        var cfg = App.Config.Current;
        var allTiles = App.Config.GetMergedTiles();
        var hidden = new HashSet<string>(cfg.HiddenTileIds, StringComparer.OrdinalIgnoreCase);

        var neutralBg = (Brush)Application.Current.Resources["ControlFillColorDefaultBrush"];
        var neutralBorder = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        var neutralFg = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

        _previewItems.Clear();

        var nativeById = allTiles.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        var customById = cfg.CustomActions
            .Where(a => a.Enabled && a.Placement != "footer")
            .ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);

        var addedNative = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addedCustom = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddNative(string id)
        {
            if (cfg.Enabled && hidden.Contains(id)) return;
            if (!addedNative.Add(id)) return;
            if (!nativeById.TryGetValue(id, out var tile)) return;
            _previewItems.Add(new PreviewTileItem
            {
                Id = tile.Id,
                Title = tile.Title,
                Glyph = tile.Glyph,
                IsCustom = false,
                TileBackground = neutralBg,
                TileBorderBrush = neutralBorder,
                IconForeground = neutralFg
            });
        }

        void AddCustom(string id)
        {
            if (!cfg.Enabled) return;
            if (!addedCustom.Add(id)) return;
            if (!customById.TryGetValue(id, out var act)) return;
            string? imgPath = IconService.ResolveThemeIconPath(act.IconDarkPath, act.IconLightPath, ActualTheme);
            _previewItems.Add(new PreviewTileItem
            {
                Id = act.Id,
                Title = act.Title,
                Glyph = act.Glyph,
                CustomImageSource = imgPath != null ? new BitmapImage(new Uri(imgPath)) : null,
                IsCustom = true,
                TileBackground = neutralBg,
                TileBorderBrush = neutralBorder,
                IconForeground = neutralFg
            });
        }

        if (cfg.TileOrder != null)
        {
            foreach (var entry in cfg.TileOrder)
            {
                if (entry.StartsWith("custom:", StringComparison.OrdinalIgnoreCase))
                    AddCustom(entry["custom:".Length..]);
                else
                    AddNative(entry);
            }
        }

        foreach (var tile in allTiles) AddNative(tile.Id);
        foreach (var act in cfg.CustomActions.Where(a => a.Enabled && a.Placement != "footer")) AddCustom(act.Id);

        PreviewFooterPanel.Children.Clear();
        if (cfg.Enabled)
        {
            foreach (var act in cfg.CustomActions.Where(a => a.Enabled && a.Placement == "footer"))
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                sp.Children.Add(IconService.CreateIconElement(act.Glyph, act.IconDarkPath, act.IconLightPath, ActualTheme, 13));
                sp.Children.Add(new TextBlock { Text = act.Title, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
                PreviewFooterPanel.Children.Add(new Button
                {
                    Height = 30,
                    Padding = new Thickness(8, 0, 8, 0),
                    Content = sp,
                    IsHitTestVisible = false
                });
            }
        }
    }

    private void PreviewGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        try
        {
            _savingOrder = true;

            var unifiedOrder = _previewItems
                .Select(x => x.IsCustom ? $"custom:{x.Id}" : x.Id)
                .ToList();

            var presentNative = new HashSet<string>(
                _previewItems.Where(x => !x.IsCustom).Select(x => x.Id),
                StringComparer.OrdinalIgnoreCase);
            foreach (var t in App.Config.GetMergedTiles())
            {
                if (!presentNative.Contains(t.Id)) unifiedOrder.Add(t.Id);
            }
            App.Config.Current.TileOrder = unifiedOrder;

            var draggedCustomIds = _previewItems.Where(x => x.IsCustom).Select(x => x.Id).ToList();
            var byId = App.Config.Current.CustomActions.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
            var reorderedCustom = new List<Models.CustomActionItem>();
            foreach (var cid in draggedCustomIds)
            {
                if (byId.TryGetValue(cid, out var item)) reorderedCustom.Add(item);
            }
            var addedSet = new HashSet<string>(draggedCustomIds, StringComparer.OrdinalIgnoreCase);
            foreach (var a in App.Config.Current.CustomActions)
            {
                if (!addedSet.Contains(a.Id)) reorderedCustom.Add(a);
            }
            App.Config.Current.CustomActions = reorderedCustom;

            App.Config.Save();
        }
        finally
        {
            _savingOrder = false;
        }
    }

    private void MasterToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.Config.Current.Enabled = MasterToggle.IsOn;
        App.Config.Save();
        if (MasterToggle.IsOn && App.LegacyInjectorActive)
        {
            App.Injector.ResumeFromDetached();
        }
        if (!App.LegacyInjectorActive)
        {
            // Native Hub keeps supervising; Save already signaled the Hook reload.
            _ = RefreshHubAsync();
        }
    }

    private void OpenControlCenter_Click(object sender, RoutedEventArgs e)
    {
        HookInjectorService.OpenControlCenter();
    }

    private async void StartHub_Click(object sender, RoutedEventArgs e)
    {
        if (_hubBusy) return;
        _hubBusy = true;
        _startFailed = false;
        _autostartError = false;
        ApplyHubUi();
        try
        {
            HubStartOutcome outcome = await App.HubLifecycle.StartAsync();
            _startFailed = outcome is HubStartOutcome.Failed or HubStartOutcome.TimedOut;
            bool running = outcome is HubStartOutcome.Started or HubStartOutcome.AlreadyRunning;
            if (running && App.Config.Current.HubAutoStart)
            {
                AutostartCliResult autostart = await App.HubLifecycle.SetAutostartAsync(true);
                _autostartError = !autostart.Ok;
            }
        }
        catch
        {
            _startFailed = true;
        }
        finally
        {
            _hubBusy = false;
        }
        await RefreshHubAsync();
        ApplyHubUi();
    }

    private async void RefreshHub_Click(object sender, RoutedEventArgs e)
    {
        _startFailed = false;
        await RefreshHubAsync();
        ApplyHubUi();
    }

    private async void HubAutostart_Changed(object sender, RoutedEventArgs e)
    {
        if (_hubInitializing) return;
        bool enabled = HubAutostartCheck.IsChecked == true;
        App.Config.Current.HubAutoStart = enabled;
        App.Config.Save(notifyHook: false);
        _autostartError = false;
        try
        {
            AutostartCliResult result = await App.HubLifecycle.SetAutostartAsync(enabled);
            _autostartError = !result.Ok;
        }
        catch
        {
            _autostartError = true;
        }
        ApplyHubUi();
    }

    private async void ResetHook_Click(object sender, RoutedEventArgs e)
    {
        if (!App.LegacyInjectorActive)
        {
            // Native Hub path: only update the shared config. Saving writes
            // config.json and signals the Hook reload event; the Hub supervisor
            // owns ShellHost and is never killed from here.
            App.Config.Current.Enabled = true;
            App.Config.Save();
            await RefreshHubAsync();
            ApplyHubUi();
            return;
        }
        ResetHookBtn.IsEnabled = false;
        DetachHookBtn.IsEnabled = false;
        try
        {
            App.Config.Current.Enabled = true;
            App.Config.Save(notifyHook: false);
            await App.Injector.ResetAndReconnectAsync();
        }
        finally
        {
            ResetHookBtn.IsEnabled = true;
            DetachHookBtn.IsEnabled = true;
        }
    }

    private async void DetachHook_Click(object sender, RoutedEventArgs e)
    {
        if (!App.LegacyInjectorActive)
        {
            // Native Hub path: enabled=false plus reload signal restores the
            // native Control Center in place. Do not call DetachTakeoverAsync,
            // which would kill the ShellHost that the Hub is supervising.
            App.Config.Current.Enabled = false;
            App.Config.Save();
            await RefreshHubAsync();
            ApplyHubUi();
            return;
        }
        ResetHookBtn.IsEnabled = false;
        DetachHookBtn.IsEnabled = false;
        try
        {
            await App.Injector.DetachTakeoverAsync();
        }
        finally
        {
            ResetHookBtn.IsEnabled = true;
            DetachHookBtn.IsEnabled = true;
        }
    }
}
