using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinControlBar.App.Mcp;
using WinControlBar.App.Services;
using Windows.ApplicationModel.DataTransfer;

namespace WinControlBar.App.Views;

public sealed partial class McpPage : Page
{
    private readonly DispatcherTimer _auditTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _loaded;
    private bool _syncingToggle;
    private bool _syncingDraft;
    private bool _busy;
    private bool _revealed;

    public McpPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _auditTimer.Tick += (_, _) => RenderAudit();
    }

    private static string L(string key) => Loc.T(key);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _revealed = false;
        App.Mcp.StateChanged += OnServiceChanged;
        ApplyLanguage();
        SyncFromService();
        RenderAudit();
        _auditTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _auditTimer.Stop();
        App.Mcp.StateChanged -= OnServiceChanged;
    }

    private void OnServiceChanged()
    {
        if (!_loaded) return;
        DispatcherQueue.TryEnqueue(() => { SyncFromService(); RenderAudit(); });
    }

    private void ApplyLanguage()
    {
        McpTitleText.Text = L("mcp_title");
        McpDescText.Text = L("mcp_desc");
        McpTokenTitleText.Text = L("mcp_token_title");
        McpTokenDescText.Text = L("mcp_token_desc");
        McpToolsTitleText.Text = L("mcp_tools_title");
        McpDraftUnavailableText.Text = L("mcp_tools_draft_unavailable");
        McpFooterText.Text = L("mcp_footer");
        SyncFromService();
    }

    private void SyncFromService()
    {
        _syncingToggle = true;
        try { McpEnableToggle.IsOn = App.Mcp.IsRunning; }
        finally { _syncingToggle = false; }
        bool on = App.Mcp.IsRunning;
        McpStatusTitleText.Text = on ? L("mcp_status_on") : L("mcp_status_off");
        McpStatusDetailText.Text = on ? L("mcp_status_on_detail") : L("mcp_status_off_detail");
        McpEndpointText.Text = on ? (L("mcp_endpoint_fmt").Replace("{0}", App.Mcp.Endpoint ?? "")) : "";
        McpLevelText.Text = on ? L("mcp_level_readonly") : "";
        if (on && App.Mcp.AccessLevel == McpAccessLevel.Draft) McpLevelText.Text = L("mcp_level_draft");
        _syncingDraft = true;
        try
        {
            McpDraftToggle.IsOn = on && App.Mcp.AccessLevel == McpAccessLevel.Draft;
            McpDraftToggle.IsEnabled = on && !_busy;
        }
        finally { _syncingDraft = false; }
        McpDraftToggleLabel.Text = L("mcp_draft_toggle");
        McpDraftToggleDesc.Text = L("mcp_draft_toggle_desc");
        McpRevealButton.Content = _revealed ? L("mcp_hide") : L("mcp_show");
        McpCopyTokenButton.IsEnabled = on;
        McpRotateButton.IsEnabled = on && !_busy;
        McpCopyConfigButton.IsEnabled = on;
        McpEnableToggle.IsEnabled = !_busy;
        McpTokenValueText.Text = on ? (_revealed && App.Mcp.TryCopyToken(out var tok) ? tok : "••••••••••••••••  ·  " + App.Mcp.TokenFingerprint) : "—";
        McpCopyHintText.Text = "";
        if (on)
        {
            var tools = App.Mcp.Tools();
            McpToolsText.Text = string.Join("\n", tools.Select(t => t.Name + " — " + t.Description));
        }
        else McpToolsText.Text = "—";
    }

    private void ShowError(string code)
    {
        McpErrorBar.Title = L("mcp_error_title");
        McpErrorBar.Message = L("mcp_error_generic") + " [" + code + "]";
        McpErrorBar.IsOpen = true;
    }

    private async void McpEnableToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingToggle || _busy) return;
        bool want = McpEnableToggle.IsOn;
        _busy = true;
        try
        {
            if (want)
            {
                bool ok = await Task.Run(() => App.Mcp.Start());
                if (!ok)
                {
                    ShowError(App.Mcp.LastErrorCode ?? "start_failed");
                }
                else
                {
                    McpErrorBar.IsOpen = false;
                }
            }
            else
            {
                await App.Mcp.StopAsync();
                McpErrorBar.IsOpen = false;
            }
        }
        finally
        {
            _busy = false;
            _revealed = false;
            SyncFromService();
            RenderAudit();
        }
    }

    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        if (!App.Mcp.IsRunning) return;
        _revealed = !_revealed;
        SyncFromService();
    }

    private void McpDraftToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingDraft || _busy || !App.Mcp.IsRunning) return;
        bool want = McpDraftToggle.IsOn;
        _busy = true;
        try
        {
            if (!App.Mcp.SetDraftWritesEnabled(want))
            {
                ShowError("draft_level_unavailable");
            }
            else
            {
                McpErrorBar.IsOpen = false;
            }
        }
        finally
        {
            _busy = false;
            SyncFromService();
        }
    }

    private void CopyText(string text, string okKey)
    {
        var dp = new DataPackage();
        dp.SetText(text);
        Clipboard.SetContent(dp);
        McpCopyHintText.Text = L(okKey);
    }

    private void CopyToken_Click(object sender, RoutedEventArgs e)
    {
        if (App.Mcp.TryCopyToken(out var token)) CopyText(token, "mcp_copied_token");
    }

    private void CopyConfig_Click(object sender, RoutedEventArgs e)
    {
        var json = App.Mcp.BuildClientConfigJson(includeToken: true);
        if (json != null) CopyText(json, "mcp_copied_config");
    }

    private void Rotate_Click(object sender, RoutedEventArgs e)
    {
        _revealed = false;
        if (!App.Mcp.TryRotateToken(out var code))
        {
            ShowError(code);
            return;
        }
        McpErrorBar.IsOpen = false;
        McpCopyHintText.Text = L("mcp_rotated");
        SyncFromService();
        McpCopyHintText.Text = L("mcp_rotated");
    }

    private void RefreshAudit_Click(object sender, RoutedEventArgs e) => RenderAudit();

    private void RenderAudit()
    {
        if (!_loaded) return;
        var entries = App.Mcp.Audit();
        McpAuditPanel.Children.Clear();
        McpAuditEmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in entries.Reverse().Take(24))
        {
            McpAuditPanel.Children.Add(new TextBlock
            {
                Text = $"{a.At.ToLocalTime():HH:mm:ss}  {a.Tool} → {a.ResultCode}  ({a.ElapsedMs} ms, fp {a.TokenFingerprint})",
                FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }
    }
}
