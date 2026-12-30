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

    private enum UpdateUiPhase
    {
        Idle,
        Checking,
        UpToDate,
        Available,
        Downloading,
        DownloadReady,
        CheckFailed,
        DownloadFailed,
        ConfirmFailed,
        InstallLaunchFailed,
    }

    private UpdateService? _updateService;
    private CancellationTokenSource? _updateCts;
    private UpdateCheckResult? _availableUpdate;
    private UpdateUiPhase _updatePhase = UpdateUiPhase.Idle;
    private UpdateFailureCode _updateFailure = UpdateFailureCode.None;
    private bool _updateBusy;
    private double _updateProgress;
    private int _updateGeneration;
    private string _updateCurrentDisplay = AppVersion.Display;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        Unloaded += SettingsPage_Unloaded;
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        Loc.LanguageChanged += OnLanguageChanged;
        ResetUpdateState();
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
        _updateGeneration++;
        _updateBusy = false;
        if (_updateCts is { } cts)
        {
            _updateCts = null;
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
        _updateService?.Dispose();
        _updateService = null;
    }

    private void ResetUpdateState()
    {
        _updateGeneration++;
        if (_updateCts is { } oldCts)
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }
        _updateService?.Dispose();
        _availableUpdate = null;
        _updatePhase = UpdateUiPhase.Idle;
        _updateFailure = UpdateFailureCode.None;
        _updateBusy = false;
        _updateProgress = 0;
        _updateCurrentDisplay = AppVersion.Display;
        try
        {
            _updateService = new UpdateService();
            _updateCts = new CancellationTokenSource();
        }
        catch
        {
            _updateService = null;
            _updateCts = null;
            _updatePhase = UpdateUiPhase.CheckFailed;
            _updateFailure = UpdateFailureCode.Unexpected;
        }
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
        AboutVerText.Text = string.Format(Loc.T("st_about_ver_fmt"), AppVersion.Display);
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
        ApplyUpdateLanguage();
        UpdateHubAutostartStatus();
    }

    private void ApplyUpdateLanguage()
    {
        UpdateTitleText.Text = Loc.T("update_title");
        UpdateCurrentText.Text = string.Format(Loc.T("update_current_fmt"), AppVersion.Display);
        CheckUpdateButton.Content = Loc.T(_updatePhase == UpdateUiPhase.Checking ? "update_checking" : "update_check");
        CheckUpdateButton.IsEnabled = !_updateBusy && _updateService is not null
            && _updatePhase is not (UpdateUiPhase.Checking or UpdateUiPhase.Downloading or UpdateUiPhase.DownloadReady);

        string status = BuildUpdateStatus();
        UpdateStatusText.Text = status;
        UpdateStatusText.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;

        string notes = _availableUpdate?.Notes ?? string.Empty;
        bool showNotes = notes.Length > 0
            && _updatePhase is UpdateUiPhase.Available or UpdateUiPhase.Downloading or UpdateUiPhase.DownloadReady
                or UpdateUiPhase.DownloadFailed or UpdateUiPhase.ConfirmFailed or UpdateUiPhase.InstallLaunchFailed;
        UpdateNotesText.Text = showNotes ? notes : string.Empty;
        UpdateNotesScroll.Visibility = showNotes ? Visibility.Visible : Visibility.Collapsed;

        bool showProgress = _updatePhase is UpdateUiPhase.Downloading or UpdateUiPhase.DownloadReady;
        UpdateProgressBar.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.Value = Math.Round(Math.Clamp(_updateProgress, 0d, 1d) * 100d);

        bool showInstall = _updatePhase is UpdateUiPhase.Available or UpdateUiPhase.Downloading or UpdateUiPhase.DownloadReady
            or UpdateUiPhase.DownloadFailed or UpdateUiPhase.ConfirmFailed or UpdateUiPhase.InstallLaunchFailed;
        InstallUpdateButton.Visibility = showInstall ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.Content = Loc.T(_updatePhase == UpdateUiPhase.Downloading ? "update_downloading" : "update_download_install");
        InstallUpdateButton.IsEnabled = !_updateBusy
            && _updatePhase is UpdateUiPhase.Available or UpdateUiPhase.DownloadFailed
                or UpdateUiPhase.ConfirmFailed or UpdateUiPhase.InstallLaunchFailed;
    }

    private string BuildUpdateStatus()
    {
        switch (_updatePhase)
        {
            case UpdateUiPhase.Idle:
                return Loc.T("update_idle");
            case UpdateUiPhase.Checking:
                return Loc.T("update_checking");
            case UpdateUiPhase.UpToDate:
                return string.Format(Loc.T("update_up_to_date_fmt"), _updateCurrentDisplay);
            case UpdateUiPhase.Available:
                return _availableUpdate?.VersionDisplay is { } available
                    ? string.Format(Loc.T("update_found_fmt"), available)
                    : Loc.T("update_idle");
            case UpdateUiPhase.Downloading:
                return string.Format(
                    Loc.T("update_download_progress_fmt"),
                    _availableUpdate?.VersionDisplay ?? _updateCurrentDisplay,
                    (int)Math.Round(Math.Clamp(_updateProgress, 0d, 1d) * 100d));
            case UpdateUiPhase.DownloadReady:
                return Loc.T("update_download_ready");
            case UpdateUiPhase.ConfirmFailed:
                return Loc.T("update_confirm_failed");
            case UpdateUiPhase.InstallLaunchFailed:
                return Loc.T("update_launch_failed");
            case UpdateUiPhase.DownloadFailed:
                return UpdateFailureMessage(_updateFailure, downloading: true);
            case UpdateUiPhase.CheckFailed:
                return UpdateFailureMessage(_updateFailure, downloading: false);
            default:
                return Loc.T("update_idle");
        }
    }

    private static string UpdateFailureMessage(UpdateFailureCode code, bool downloading)
    {
        if (downloading)
        {
            return code is UpdateFailureCode.ChecksumMissing or UpdateFailureCode.ChecksumUnavailable
                or UpdateFailureCode.ChecksumInvalid or UpdateFailureCode.ChecksumMismatch
                or UpdateFailureCode.InvalidAssetUrl or UpdateFailureCode.InvalidAssetSize
                or UpdateFailureCode.AssetTooLarge or UpdateFailureCode.SizeMismatch
                ? Loc.T("update_checksum_failed")
                : Loc.T("update_download_failed");
        }
        return code switch
        {
            UpdateFailureCode.NotFound => Loc.T("update_no_release"),
            UpdateFailureCode.RateLimited => Loc.T("update_rate_limited"),
            UpdateFailureCode.ReleaseNotStable or UpdateFailureCode.UnsupportedTag or UpdateFailureCode.LegacyBaseline
                => Loc.T("update_unsupported"),
            _ => Loc.T("update_check_failed"),
        };
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        UpdateService? service = _updateService;
        CancellationTokenSource? cts = _updateCts;
        if (_updateBusy || service is null || cts is null) return;

        int generation = ++_updateGeneration;
        _updateBusy = true;
        _availableUpdate = null;
        _updateFailure = UpdateFailureCode.None;
        _updateProgress = 0;
        _updateCurrentDisplay = AppVersion.Display;
        _updatePhase = UpdateUiPhase.Checking;
        ApplyUpdateLanguage();
        try
        {
            UpdateCheckResult result = await service.CheckForUpdatesAsync(cts.Token);
            if (generation != _updateGeneration) return;
            switch (result.State)
            {
                case UpdateCheckState.UpdateAvailable:
                    _availableUpdate = result;
                    _updatePhase = UpdateUiPhase.Available;
                    break;
                case UpdateCheckState.NoUpdate:
                    _updatePhase = UpdateUiPhase.UpToDate;
                    break;
                case UpdateCheckState.Unsupported:
                case UpdateCheckState.Failed:
                    _updateFailure = result.FailureCode;
                    _updatePhase = UpdateUiPhase.CheckFailed;
                    break;
                default:
                    _updateFailure = UpdateFailureCode.Unexpected;
                    _updatePhase = UpdateUiPhase.CheckFailed;
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == _updateGeneration) _updatePhase = UpdateUiPhase.Idle;
        }
        catch
        {
            if (generation == _updateGeneration)
            {
                _updateFailure = UpdateFailureCode.Unexpected;
                _updatePhase = UpdateUiPhase.CheckFailed;
            }
        }
        finally
        {
            if (generation == _updateGeneration)
            {
                _updateBusy = false;
                ApplyUpdateLanguage();
            }
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        UpdateService? service = _updateService;
        CancellationTokenSource? cts = _updateCts;
        UpdateCheckResult? update = _availableUpdate;
        if (_updateBusy || service is null || cts is null || update is null
            || update.State != UpdateCheckState.UpdateAvailable)
        {
            return;
        }

        int generation = ++_updateGeneration;
        _updateBusy = true;
        _updateFailure = UpdateFailureCode.None;
        _updateProgress = 0;
        _updatePhase = UpdateUiPhase.Downloading;
        ApplyUpdateLanguage();

        UpdateDownloadResult download;
        try
        {
            download = await service.DownloadAsync(
                update, new QueuedUpdateProgress(this, generation), cts.Token);
        }
        catch (OperationCanceledException)
        {
            if (generation == _updateGeneration)
            {
                _updateBusy = false;
                _updatePhase = UpdateUiPhase.Available;
                ApplyUpdateLanguage();
            }
            return;
        }
        catch
        {
            if (generation == _updateGeneration)
            {
                _updateBusy = false;
                _updateFailure = UpdateFailureCode.Unexpected;
                _updatePhase = UpdateUiPhase.DownloadFailed;
                ApplyUpdateLanguage();
            }
            return;
        }
        if (generation != _updateGeneration) return;

        if (!download.Success || string.IsNullOrEmpty(download.FilePath))
        {
            _updateBusy = false;
            _updateFailure = download.FailureCode == UpdateFailureCode.None
                ? UpdateFailureCode.Unexpected
                : download.FailureCode;
            _updatePhase = UpdateUiPhase.DownloadFailed;
            ApplyUpdateLanguage();
            return;
        }

        _updateProgress = 1;
        _updatePhase = UpdateUiPhase.DownloadReady;
        ApplyUpdateLanguage();

        string display = update.VersionDisplay ?? AppVersion.Display;
        ContentDialogResult confirm;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = this.XamlRoot,
                Title = string.Format(Loc.T("update_confirm_title_fmt"), display),
                Content = string.Format(Loc.T("update_confirm_body_fmt"), display),
                PrimaryButtonText = Loc.T("update_confirm_install"),
                CloseButtonText = Loc.T("update_confirm_cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            confirm = await dialog.ShowAsync();
        }
        catch
        {
            if (generation == _updateGeneration)
            {
                _updateBusy = false;
                _updatePhase = UpdateUiPhase.ConfirmFailed;
                ApplyUpdateLanguage();
            }
            return;
        }
        if (generation != _updateGeneration) return;

        if (confirm != ContentDialogResult.Primary)
        {
            _updateBusy = false;
            _updatePhase = UpdateUiPhase.Available;
            ApplyUpdateLanguage();
            return;
        }

        if (!UpdateService.LaunchInstaller(download.FilePath))
        {
            _updateBusy = false;
            _updatePhase = UpdateUiPhase.InstallLaunchFailed;
            ApplyUpdateLanguage();
            return;
        }

        // msiexec was started before exiting; the App itself only stops its UI/MCP.
        _updateBusy = false;
        if (App.MainWindowInstance is { } window)
            window.ExitApplication();
        else
            Application.Current.Exit();
    }

    private void OnUpdateProgress(int generation, double value)
    {
        if (generation != _updateGeneration || _updatePhase != UpdateUiPhase.Downloading) return;
        _updateProgress = Math.Clamp(value, 0d, 1d);
        ApplyUpdateLanguage();
    }

    private sealed class QueuedUpdateProgress : IProgress<double>
    {
        private readonly SettingsPage _page;
        private readonly int _generation;

        public QueuedUpdateProgress(SettingsPage page, int generation)
        {
            _page = page;
            _generation = generation;
        }

        public void Report(double value) =>
            _page.DispatcherQueue.TryEnqueue(() => _page.OnUpdateProgress(_generation, value));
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
