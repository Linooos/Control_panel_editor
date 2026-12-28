using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

public sealed partial class SettingsPage : Page
{
    private bool _initializing;
    private bool _hubAutostartFailed;
    private readonly V2HubClient _diagHub = new();

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged += OnLanguageChanged;
        _initializing = true;
        LangCombo.SelectedIndex = Loc.IsZh ? 1 : 0;
        AutoStartToggle.IsOn = StartupService.IsAutoStartEnabled();
        HubAutoStartToggle.IsOn = App.Config.Current.HubAutoStart;
        HubAutoStartToggle.IsEnabled = App.HubLifecycle.HasExecutable;
        TrayToggle.IsOn = App.Config.Current.MinimizeToTray;
        ShowTrayToggle.IsOn = App.Config.Current.ShowTrayIcon;
        RememberPosToggle.IsOn = App.Config.Current.RememberScrollPosition;
        DiagRowsToggle.IsOn = App.Config.Current.V2ProviderRowsEnabled;
        DiagTilesToggle.IsOn = App.Config.Current.V2ProviderTilesEnabled;
        _initializing = false;
        _hubAutostartFailed = false;
        ApplyLanguage();
    }

    private void SettingsPage_Unloaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged() => DispatcherQueue.TryEnqueue(ApplyLanguage);

    private void ApplyLanguage()
    {
        StTitleText.Text = Loc.T("st_title");
        LangLabelText.Text = Loc.T("st_lang_label");
        LangDescText.Text = Loc.T("st_lang_desc");
        AutoStartTitleText.Text = Loc.T("st_autostart_title");
        AutoStartDescText.Text = Loc.T("st_autostart_desc");
        HubAutoStartTitleText.Text = Loc.T("st_hub_autostart_title");
        HubAutoStartDescText.Text = Loc.T("st_hub_autostart_desc");
        TrayTitleText.Text = Loc.T("st_tray_title");
        TrayDescText.Text = Loc.T("st_tray_desc");
        ShowTrayTitleText.Text = Loc.T("st_show_tray_title");
        ShowTrayDescText.Text = Loc.T("st_show_tray_desc");
        RememberPosTitleText.Text = Loc.T("st_remember_pos_title");
        RememberPosDescText.Text = Loc.T("st_remember_pos_desc");
        DataTitleText.Text = Loc.T("st_data_title");
        DataDirText.Text = string.Format(Loc.T("st_data_dir_fmt"), ConfigService.DataDir);
        OpenDataDirBtn.Content = Loc.T("st_open_dir");
        ResetDefaultsBtn.Content = Loc.T("st_reset_cfg");
        ExitAppBtn.Content = Loc.T("st_exit");
        AboutTitleText.Text = Loc.T("st_about_title");
        AboutVerText.Text = Loc.T("st_about_ver");
        AdvancedDiagTitle.Text = Loc.T("adv_title");
        AdvancedDiagSubtitle.Text = Loc.T("adv_subtitle");
        DiagRefreshButton.Content = Loc.T("adv_refresh");
        DiagAuditTitle.Text = Loc.T("adv_audit_title");
        DiagLegacyTitle.Text = Loc.T("adv_legacy_title");
        DiagRowsToggle.Header = Loc.T("adv_legacy_rows");
        DiagTilesToggle.Header = Loc.T("adv_legacy_tiles");
        // ToggleSwitch On/Off text is framework-provided and follows the OS
        // display language unless set explicitly. App-owned diagnostic toggles
        // follow the in-app language instead.
        DiagRowsToggle.OnContent = Loc.T("common_on");
        DiagRowsToggle.OffContent = Loc.T("common_off");
        DiagTilesToggle.OnContent = Loc.T("common_on");
        DiagTilesToggle.OffContent = Loc.T("common_off");
        // The setting labels are sibling TextBlocks; mirror the localized visible
        // text into AutomationProperties.Name so screen readers announce each use.
        AutomationProperties.SetName(LangCombo, Loc.T("st_lang_label"));
        AutomationProperties.SetName(AutoStartToggle, Loc.T("st_autostart_title"));
        AutomationProperties.SetName(HubAutoStartToggle, Loc.T("st_hub_autostart_title"));
        AutomationProperties.SetName(TrayToggle, Loc.T("st_tray_title"));
        AutomationProperties.SetName(ShowTrayToggle, Loc.T("st_show_tray_title"));
        AutomationProperties.SetName(RememberPosToggle, Loc.T("st_remember_pos_title"));
        AutomationProperties.SetName(DiagRowsToggle, Loc.T("adv_legacy_rows"));
        AutomationProperties.SetName(DiagTilesToggle, Loc.T("adv_legacy_tiles"));
        UpdateHubAutostartStatus();
    }

    private void UpdateHubAutostartStatus()
    {
        if (!App.HubLifecycle.HasExecutable)
            HubAutoStartStatusText.Text = Loc.T("hub_exe_missing");
        else if (_hubAutostartFailed)
            HubAutoStartStatusText.Text = Loc.T("hub_autostart_failed");
        else
            HubAutoStartStatusText.Text = Loc.T(
                App.Config.Current.HubAutoStart ? "st_hub_autostart_status_on" : "st_hub_autostart_status_off");
    }

    private void LangCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (LangCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string tag)
        {
            App.Config.Current.Language = tag;
            // Translate untouched factory default button titles before saving so
            // the persisted file and the Hook see the new language immediately.
            // User-renamed titles are left alone by the helper.
            bool titlesChanged = DefaultActionLocalization.LocalizeDefaultActions(App.Config.Current.CustomActions, tag);
            App.Config.Save(notifyHook: titlesChanged);
            Loc.SetLanguage(tag);
        }
    }

    private void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        StartupService.SetAutoStart(AutoStartToggle.IsOn);
    }

    private async void HubAutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool enabled = HubAutoStartToggle.IsOn;
        App.Config.Current.HubAutoStart = enabled;
        App.Config.Save(notifyHook: false);
        _hubAutostartFailed = false;
        try
        {
            AutostartCliResult result = await App.HubLifecycle.SetAutostartAsync(enabled);
            _hubAutostartFailed = !result.Ok;
        }
        catch
        {
            _hubAutostartFailed = true;
        }
        UpdateHubAutostartStatus();
    }

    private void TrayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.Config.Current.MinimizeToTray = TrayToggle.IsOn;
        App.Config.Save(notifyHook: false);
    }

    private void ShowTrayToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.Config.Current.ShowTrayIcon = ShowTrayToggle.IsOn;
        App.Config.Save(notifyHook: false);
        App.MainWindowInstance?.SetTrayIconVisible(ShowTrayToggle.IsOn);
    }

    private void RememberPosToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        App.Config.Current.RememberScrollPosition = RememberPosToggle.IsOn;
        App.Config.Save(notifyHook: true);
    }

    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigService.DataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", ConfigService.DataDir) { UseShellExecute = true });
    }

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        App.Config.ResetDefaults();
        Loc.SetLanguage(App.Config.Current.Language);
        _initializing = true;
        LangCombo.SelectedIndex = Loc.IsZh ? 1 : 0;
        TrayToggle.IsOn = App.Config.Current.MinimizeToTray;
        ShowTrayToggle.IsOn = App.Config.Current.ShowTrayIcon;
        RememberPosToggle.IsOn = App.Config.Current.RememberScrollPosition;
        HubAutoStartToggle.IsOn = App.Config.Current.HubAutoStart;
        HubAutoStartToggle.IsEnabled = App.HubLifecycle.HasExecutable;
        _hubAutostartFailed = false;
        DiagRowsToggle.IsOn = App.Config.Current.V2ProviderRowsEnabled;
        DiagTilesToggle.IsOn = App.Config.Current.V2ProviderTilesEnabled;
        App.MainWindowInstance?.SetTrayIconVisible(ShowTrayToggle.IsOn);
        _initializing = false;
        ApplyLanguage();
    }

    private void ExitApp_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindowInstance?.ExitApplication();
    }


    private async void AdvancedDiagExpander_Expanding(Expander sender, ExpanderExpandingEventArgs args)
        => await RefreshDiagnosticsAsync();
    private async void DiagRefresh_Click(object sender, RoutedEventArgs e)
        => await RefreshDiagnosticsAsync();

    private async Task RefreshDiagnosticsAsync()
    {
        var sb = new StringBuilder();
        try
        {
            var res = await _diagHub.FetchAsync();
            sb.AppendLine("Hub: " + res.State + (res.ErrorCode != null ? " (" + res.ErrorCode + ")" : ""));
            if (res.IsOk && res.Snapshot != null)
            {
                var s = res.Snapshot;
                sb.AppendLine($"Catalog: available={s.Catalog.Available} version={s.Catalog.Version ?? "-"} hash={s.Catalog.Hash ?? "-"}");
                sb.AppendLine($"HookConnected: {s.HookConnected}  seq: {s.Seq}  leaseTtlSec: {s.LeaseTtlSec}");
                sb.AppendLine($"Providers: {s.Providers.Count}  Rows: {s.Rows.Count}  Tiles: {s.Tiles.Count}  truncated: {s.Truncated}");
            }
        }
        catch { sb.AppendLine("Hub: diagnostics_read_failed"); }
        string mcpLevel = !App.Mcp.IsRunning ? "-" :
            App.Mcp.AccessLevel == Mcp.McpAccessLevel.Draft ? "draft_authoring" : "read_only";
        sb.AppendLine($"MCP: running={App.Mcp.IsRunning} endpoint={App.Mcp.Endpoint ?? "-"} level={mcpLevel} tools={App.Mcp.Tools().Count}");
        if (App.Mcp.LastErrorCode != null) sb.AppendLine("MCP last error: " + App.Mcp.LastErrorCode);
        DiagStatusText.Text = sb.ToString();
        var audit = App.Mcp.Audit();
        DiagAuditText.Text = audit.Count == 0 ? Loc.T("adv_no_activity") :
            string.Join("\n", audit.Reverse().Take(30).Select(a =>
                $"{a.At.ToLocalTime():HH:mm:ss} {a.Tool} -> {a.ResultCode} ({a.ElapsedMs} ms, fp {a.TokenFingerprint})"));
    }

    private void DiagRowsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool old = App.Config.Current.V2ProviderRowsEnabled;
        App.Config.Current.V2ProviderRowsEnabled = DiagRowsToggle.IsOn;
        if (!App.Config.Save())
        {
            App.Config.Current.V2ProviderRowsEnabled = old;
            _initializing = true; try { DiagRowsToggle.IsOn = old; } finally { _initializing = false; }
        }
    }
    private void DiagTilesToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        bool old = App.Config.Current.V2ProviderTilesEnabled;
        App.Config.Current.V2ProviderTilesEnabled = DiagTilesToggle.IsOn;
        if (!App.Config.Save())
        {
            App.Config.Current.V2ProviderTilesEnabled = old;
            _initializing = true; try { DiagTilesToggle.IsOn = old; } finally { _initializing = false; }
        }
    }


}
