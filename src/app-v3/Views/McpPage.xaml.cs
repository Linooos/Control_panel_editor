using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Mcp;
using WinControlBar.App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace WinControlBar.App.Views;

public sealed partial class McpPage : Page
{
    private bool _loaded, _syncing, _busy, _revealed;
    private string? _clipboardExport;
    public McpPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }
    private static string L(string k) => Loc.T(k);
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true; _revealed = false;
        App.Mcp.StateChanged += OnServiceChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLanguage(); Sync();
    }
    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false; _revealed = false;
        App.Mcp.StateChanged -= OnServiceChanged;
        Loc.LanguageChanged -= OnLanguageChanged;
        await ClearOwnedClipboardAsync();
    }
    private void OnLanguageChanged()
    {
        if (!_loaded) return;
        DispatcherQueue.TryEnqueue(ApplyLanguage);
    }
    private void OnServiceChanged()
    {
        if (!_loaded) return;
        DispatcherQueue.TryEnqueue(() => { Sync(); });
    }
    private void ApplyLanguage()
    {
        McpTitleText.Text = L("mcp_title");
        McpDescText.Text = L("mcp_desc");
        McpStatusTitleText.Text = L("mcp_status_title");
        McpStatusDetailText.Text = L("mcp_status_detail");
        AutomationProperties.SetName(McpEnableToggle, L("mcp_status_title"));
        McpPermissionTitleText.Text = L("mcp_permission_title");
        McpDraftToggleLabel.Text = L("mcp_draft_toggle");
        AutomationProperties.SetName(McpDraftToggle, L("mcp_draft_toggle"));
        McpConnectionTitleText.Text = L("mcp_connection_title");
        McpConnectionOffText.Text = L("mcp_connection_off");
        McpCopyConfigButton.Content = L("mcp_copy_config");
        McpRotateButton.Content = L("mcp_rotate");
        McpFooterText.Text = L("mcp_footer");
        Sync();
    }
    private static string UserError(string? code) => code switch
    {
        "elevated_app_refused" => L("mcp_err_elevated"),
        "port_unavailable" => L("mcp_err_port"),
        "server_start_failed" => L("mcp_err_start"),
        _ => code != null && code.StartsWith("secret_", StringComparison.Ordinal) ? L("mcp_err_secret") : L("mcp_err_generic")
    };
    private void Sync()
    {
        bool on = App.Mcp.IsRunning;
        bool draft = on && App.Mcp.AccessLevel == McpAccessLevel.Draft;
        _syncing = true;
        // Keep the toggle enabled while a start/stop/rotate is in flight. Disabling
        // it moved keyboard focus to the NavigationView hamburger button; the
        // _busy guard in the Toggled handler ignores (and reverts) interim input.
        try
        {
            McpEnableToggle.IsOn = on;
            McpDraftToggle.IsOn = draft;
        }
        finally { _syncing = false; }
        McpDraftToggle.IsEnabled = on && !_busy;
        McpStatusDetailText.Text = on
            ? (draft ? L("mcp_status_on_draft_detail") : L("mcp_status_on_detail"))
            : L("mcp_status_off_detail");
        if (!on)
        {
            McpPermissionSummaryText.Text = L("mcp_access_off");
            McpPermissionDetailText.Text = L("mcp_permission_off");
        }
        else if (draft)
        {
            McpPermissionSummaryText.Text = L("mcp_access_draft");
            McpPermissionDetailText.Text = L("mcp_permission_draft");
        }
        else
        {
            McpPermissionSummaryText.Text = L("mcp_access_readonly");
            McpPermissionDetailText.Text = L("mcp_permission_readonly");
        }
        McpPermissionIcon.Glyph = draft ? "\uE70F" : "\uE72E";
        McpDraftToggleDetail.Text = on ? L("mcp_draft_toggle_desc") : L("mcp_draft_toggle_off_hint");
        McpConnectionOffText.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        McpConnectionContent.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on)
        {
            _revealed = false; McpCopyHintText.Text = "";
            _ = ClearOwnedClipboardAsync();
            return;
        }
        string json = App.Mcp.BuildClientConfigJson(includeToken: _revealed) ?? "";
        if (!_revealed) json = json.Replace("<redacted-token>", "••••••••••••••••", StringComparison.Ordinal);
        McpConfigPreviewText.Text = json;
        McpRevealButton.Content = _revealed ? L("mcp_hide_key") : L("mcp_show_key");
        McpCopyConfigButton.IsEnabled = !_busy;
        McpRotateButton.IsEnabled = !_busy;
        McpRevealButton.IsEnabled = !_busy;
    }
    private void ShowError(string? code)
    {
        McpErrorBar.Title = L("mcp_error_title");
        McpErrorBar.Message = UserError(code);
        McpErrorBar.IsOpen = true;
    }
    private void ShowDraftError()
    {
        McpErrorBar.Title = L("mcp_error_title");
        McpErrorBar.Message = L("mcp_draft_err");
        McpErrorBar.IsOpen = true;
    }
    private async void McpEnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        if (_busy) { Sync(); return; }
        bool want = McpEnableToggle.IsOn;
        FocusState priorFocus = McpEnableToggle.FocusState;
        _busy = true; Sync();
        try
        {
            if (want)
            {
                bool ok = await Task.Run(() => App.Mcp.Start());
                if (!ok) ShowError(App.Mcp.LastErrorCode);
                else McpErrorBar.IsOpen = false;
            }
            else
            {
                await App.Mcp.StopAsync();
                _revealed = false; McpErrorBar.IsOpen = false;
            }
        }
        finally
        {
            _busy = false; Sync();
            RestoreToggleFocusIfLost(priorFocus, McpEnableToggle);
        }
    }
    private void SetDraftAuthoringOffBestEffort()
    {
        try
        {
            if (App.Mcp.IsRunning) App.Mcp.SetDraftAuthoringEnabled(false);
        }
        catch { /* keep the UI off; Sync() reflects the real service state */ }
    }
    private async void McpDraftToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || !_loaded) return;
        if (_busy || !App.Mcp.IsRunning)
        {
            // Permission can only change while MCP is running and no other
            // operation is in flight; revert the visual to the real state.
            Sync();
            return;
        }
        bool want = McpDraftToggle.IsOn;
        FocusState priorFocus = McpDraftToggle.FocusState;

        if (!want)
        {
            // Turning the permission off needs no confirmation.
            _busy = true; Sync();
            try
            {
                bool ok;
                try { ok = App.Mcp.SetDraftAuthoringEnabled(false); }
                catch { ok = false; }
                if (ok) McpErrorBar.IsOpen = false;
                else
                {
                    SetDraftAuthoringOffBestEffort();
                    ShowDraftError();
                }
            }
            finally
            {
                _busy = false; Sync();
                RestoreToggleFocusIfLost(priorFocus, McpDraftToggle);
            }
            return;
        }

        // Turning the permission on is positive: keep the switch off until the
        // operator confirms in the dialog.
        _syncing = true;
        try { McpDraftToggle.IsOn = false; }
        finally { _syncing = false; }
        _busy = true; Sync();
        bool enabled = false;
        try
        {
            if (XamlRoot == null) return;
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = L("mcp_draft_confirm_title"),
                Content = L("mcp_draft_confirm_body"),
                PrimaryButtonText = L("mcp_draft_confirm_yes"),
                CloseButtonText = L("mcp_cancel"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !_loaded) return;
            if (!App.Mcp.IsRunning) return;
            try
            {
                enabled = App.Mcp.SetDraftAuthoringEnabled(true)
                    && App.Mcp.IsRunning
                    && App.Mcp.AccessLevel == McpAccessLevel.Draft;
            }
            catch { enabled = false; }
            if (enabled) McpErrorBar.IsOpen = false;
            else ShowDraftError();
        }
        catch
        {
            enabled = false;
            ShowDraftError();
        }
        finally
        {
            // Stopped or failed switch always falls back to read-only.
            if (!enabled) SetDraftAuthoringOffBestEffort();
            _busy = false; Sync();
            RestoreToggleFocusIfLost(priorFocus, McpDraftToggle);
        }
    }
    private bool IsInsidePage(object? element)
    {
        if (element is not DependencyObject current) return false;
        while (current != null)
        {
            if (ReferenceEquals(current, this)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
    private void RestoreToggleFocusIfLost(FocusState priorFocus, Control target)
    {
        // Recovery path only: with the toggle no longer disabled this normally
        // does nothing. Restore keyboard/programmatic focus only while this page
        // is still loaded, the user has not moved focus to another page control,
        // and focus fell out to navigation chrome (e.g. TogglePaneButton).
        if (priorFocus == FocusState.Unfocused || !_loaded || XamlRoot == null) return;
        if (target.FocusState != FocusState.Unfocused) return;
        var focused = FocusManager.GetFocusedElement(XamlRoot);
        if (focused != null && IsInsidePage(focused)) return;
        target.Focus(priorFocus);
    }
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Mcp.IsRunning) return;
        _revealed = !_revealed; Sync();
    }
    private void CopyConfig_Click(object sender, RoutedEventArgs e)
    {
        var json = App.Mcp.BuildClientConfigJson(includeToken: true);
        if (json == null) return;
        var dp = new DataPackage(); dp.SetText(json); Clipboard.SetContent(dp);
        _clipboardExport = json;
        McpCopyHintText.Text = L("mcp_copied_config");
    }
    private async void Rotate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !App.Mcp.IsRunning) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L("mcp_rotate_confirm_title"),
            Content = L("mcp_rotate_confirm_body"),
            PrimaryButtonText = L("mcp_rotate_confirm_yes"),
            CloseButtonText = L("mcp_cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _busy = true; Sync();
        try
        {
            await ClearOwnedClipboardAsync();
            _revealed = false;
            if (!App.Mcp.TryRotateToken(out var code)) ShowError(code);
            else
            {
                McpErrorBar.IsOpen = false;
                Sync();
                McpCopyHintText.Text = L("mcp_rotated");
            }
        }
        finally { _busy = false; Sync(); }
    }
    private async Task ClearOwnedClipboardAsync()
    {
        string? owned = _clipboardExport;
        _clipboardExport = null;
        if (owned == null) return;
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text) && await content.GetTextAsync() == owned)
                Clipboard.Clear();
        }
        catch { /* clipboard may be locked by another process; never block lifecycle */ }
    }
}
