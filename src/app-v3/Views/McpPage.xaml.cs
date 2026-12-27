using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
        ApplyLanguage(); Sync();
    }
    private async void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false; _revealed = false;
        App.Mcp.StateChanged -= OnServiceChanged;
        await ClearOwnedClipboardAsync();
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
        McpPermissionTitleText.Text = L("mcp_permission_title");
        McpPermissionDetailText.Text = L("mcp_permission_detail");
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
        _syncing = true;
        try { McpEnableToggle.IsOn = on; McpEnableToggle.IsEnabled = !_busy; }
        finally { _syncing = false; }
        McpStatusDetailText.Text = on ? L("mcp_status_on_detail") : L("mcp_status_off_detail");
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
    private async void McpEnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing || _busy) return;
        bool want = McpEnableToggle.IsOn;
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
        finally { _busy = false; Sync(); }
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
