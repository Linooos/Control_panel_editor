using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

public sealed partial class SliderAreaPage : Page
{
    private readonly V2HubClient _hub = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loaded;
    private bool _refreshing;
    private bool _loadingToggles;
    private int _generation;
    private int _failCount;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;

    public SliderAreaPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _timer.Tick += OnTick;
    }

    private static string L(string key) => Loc.T(key);

    private static Brush ThemeBrush(string key, Brush fallback)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b) return b;
        }
        catch { }
        return fallback;
    }

    private static string Str(Dictionary<string, JsonElement>? p, string key, string fallback = "")
    {
        if (p != null && p.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? fallback;
        return fallback;
    }

    private static double Num(Dictionary<string, JsonElement>? p, string key, double fallback)
    {
        if (p != null && p.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)) return d;
        return fallback;
    }

    private static string FormatNumber(double value)
    {
        if (Math.Abs(value - Math.Round(value)) < 0.000001) return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _generation++;
        _failCount = 0;
        _nextPoll = DateTimeOffset.MinValue;
        ApplyLanguage();
        SyncOperatorToggles();
        _timer.Start();
        _ = RefreshAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _generation++;
        _timer.Stop();
    }

    private async void OnTick(object? sender, object e)
    {
        if (!_loaded || _refreshing || DateTimeOffset.UtcNow < _nextPoll) return;
        await RefreshAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _failCount = 0;
        _nextPoll = DateTimeOffset.MinValue;
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        int gen = _generation;
        try
        {
            var res = await _hub.FetchAsync();
            if (!_loaded || gen != _generation) return;
            ApplyResult(res);
            if (res.IsOk)
            {
                _failCount = 0;
                _nextPoll = DateTimeOffset.UtcNow.AddSeconds(1);
            }
            else
            {
                _failCount++;
                int delay = _failCount == 1 ? 2 : _failCount == 2 ? 5 : 15;
                _nextPoll = DateTimeOffset.UtcNow.AddSeconds(delay);
            }
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyResult(V2HubPollResult res)
    {
        switch (res.State)
        {
            case V2HubViewState.Ok when res.Snapshot != null:
                StatusTitleText.Text = L("sa_status_ok_title");
                StatusDetailText.Text = L("sa_status_ok_detail");
                RenderSnapshot(res.Snapshot);
                break;
            case V2HubViewState.NoDiscovery:
                SetUnavailable(L("sa_status_no_hub"), L("sa_status_no_hub_detail"));
                break;
            case V2HubViewState.InvalidDiscovery:
                SetUnavailable(L("sa_status_bad_discovery"), L("sa_status_bad_discovery_detail"));
                break;
            case V2HubViewState.Unauthorized:
                SetUnavailable(L("sa_status_unauthorized"), L("sa_status_unauthorized_detail"));
                break;
            case V2HubViewState.Incompatible:
                SetUnavailable(L("sa_status_incompatible"), L("sa_status_incompatible_detail"));
                break;
            default:
                SetUnavailable(L("sa_status_unavailable"), L("sa_status_unavailable_detail"));
                break;
        }
    }

    private void SetUnavailable(string title, string detail)
    {
        StatusTitleText.Text = title;
        StatusDetailText.Text = detail;
        CatalogText.Text = "";
        HookStateText.Text = "";
        SeqText.Text = "";
        LeaseText.Text = "";
        ProvidersText.Text = "-";
        RowsPanel.Children.Clear();
        TilesPanel.Children.Clear();
        RowsPanel.Children.Add(PlaceholderText(L("sa_empty_unavailable")));
        TilesPanel.Children.Add(PlaceholderText(L("sa_empty_unavailable")));
        TruncatedText.Visibility = Visibility.Collapsed;
    }

    private void RenderSnapshot(V2AppSnapshotView snap)
    {
        var cat = snap.Catalog;
        CatalogText.Text = string.Format(L("sa_catalog_fmt"), cat.Available ? (cat.Version ?? "-") : L("sa_catalog_bad"),
            cat.Hash ?? "-");
        HookStateText.Text = string.Format(L("sa_hook_fmt"), snap.HookConnected ? L("sa_yes") : L("sa_no_hook"));
        SeqText.Text = string.Format(L("sa_seq_fmt"), snap.Seq);
        LeaseText.Text = string.Format(L("sa_lease_fmt"), FormatNumber(snap.LeaseTtlSec));
        TruncatedText.Visibility = snap.Truncated ? Visibility.Visible : Visibility.Collapsed;

        if (snap.Providers.Count == 0)
        {
            ProvidersText.Text = L("sa_no_providers");
        }
        else
        {
            ProvidersText.Text = string.Join("\n", snap.Providers.Select(p =>
                string.Format(L("sa_provider_line_fmt"), p.Title, p.Provider, p.Online ? L("sa_online") : L("sa_offline"))));
        }

        RowsPreviewTitleText.Text = App.Config.Current.V2ProviderRowsEnabled
            ? L("sa_rows_preview") : L("sa_rows_preview_hidden");
        TilesPreviewTitleText.Text = App.Config.Current.V2ProviderTilesEnabled
            ? L("sa_tiles_preview") : L("sa_tiles_preview_hidden");

        RowsPanel.Children.Clear();
        if (snap.Rows.Count == 0) RowsPanel.Children.Add(PlaceholderText(L("sa_empty_rows")));
        else foreach (var row in snap.Rows) RowsPanel.Children.Add(BuildRowPreview(row));

        TilesPanel.Children.Clear();
        if (snap.Tiles.Count == 0) TilesPanel.Children.Add(PlaceholderText(L("sa_empty_tiles")));
        else
        {
            var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var t in snap.Tiles) wrap.Children.Add(BuildTilePreview(t));
            TilesPanel.Children.Add(wrap);
        }
    }

    private TextBlock PlaceholderText(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Opacity = 0.72,
        FontSize = 12
    };

    private Border BuildRowPreview(V2RowView row)
    {
        var secondary = ThemeBrush("CardBackgroundFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        var header = new TextBlock
        {
            Text = string.Format(L("sa_row_header_fmt"), row.Title, row.Id, row.Template,
                row.Online ? L("sa_online") : L("sa_offline"), row.LayoutRev, row.LeaseEpoch),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78
        };
        var items = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var item in row.Items) items.Children.Add(BuildItemPreview(item));
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(header);
        body.Children.Add(items);
        return new Border
        {
            Background = secondary,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Opacity = row.Online ? 1.0 : 0.62,
            Child = body
        };
    }

    private FrameworkElement BuildItemPreview(V2ItemView item)
    {
        var props = item.Props;
        switch (item.Primitive)
        {
            case "icon.lead":
                return new FontIcon { Glyph = Str(props, "glyph", "\uE9CA"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
            case "text.detail":
                return new TextBlock { Text = Str(props, "text", ""), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            case "button.icon":
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                panel.Children.Add(new FontIcon { Glyph = Str(props, "glyph", "\uE768"), FontSize = 14 });
                var label = Str(props, "label");
                if (!string.IsNullOrEmpty(label)) panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                return new Border
                {
                    Background = ThemeBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent)),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8, 5, 8, 5),
                    Child = panel
                };
            }
            case "slider.main":
            {
                double min = Num(props, "min", 0), max = Num(props, "max", 100), val = Num(props, "value", min);
                var panel = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
                var label = Str(props, "label");
                var unit = Str(props, "unit");
                var head = new TextBlock { Text = (string.IsNullOrEmpty(label) ? "" : label + "  ") + FormatNumber(val) + unit, FontSize = 12 };
                panel.Children.Add(head);
                panel.Children.Add(new ProgressBar
                {
                    Minimum = min,
                    Maximum = max > min ? max : min + 1,
                    Value = val,
                    Width = 150,
                    IsHitTestVisible = false
                });
                return panel;
            }
            default:
                return new TextBlock { Text = "[" + item.Primitive + "]", VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
        }
    }

    private Border BuildTilePreview(V2TileView tile)
    {
        var secondary = ThemeBrush("CardBackgroundFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
        var accent = ThemeBrush("AccentFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.SteelBlue));
        var panel = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = string.IsNullOrEmpty(tile.Glyph) ? "\uE713" : tile.Glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = tile.Title, FontSize = 12, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 120 });
        string state = tile.Kind == "action" ? "action" : (tile.Active == true ? L("sa_active") : L("sa_inactive"));
        panel.Children.Add(new TextBlock { Text = tile.Kind + " · " + state, FontSize = 10, Opacity = 0.72, HorizontalAlignment = HorizontalAlignment.Center });
        return new Border
        {
            Width = 138,
            MinHeight = 82,
            Padding = new Thickness(8, 8, 8, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = tile.Active == true ? accent : ThemeBrush("CardStrokeColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray)),
            Background = secondary,
            Opacity = tile.Online ? 1.0 : 0.62,
            Child = panel
        };
    }

    private void SyncOperatorToggles()
    {
        _loadingToggles = true;
        try
        {
            RowsToggle.IsOn = App.Config.Current.V2ProviderRowsEnabled;
            TilesToggle.IsOn = App.Config.Current.V2ProviderTilesEnabled;
        }
        finally { _loadingToggles = false; }
        SaveErrorBar.IsOpen = false;
    }

    private void RowsToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingToggles) return;
        bool desired = RowsToggle.IsOn;
        bool old = App.Config.Current.V2ProviderRowsEnabled;
        App.Config.Current.V2ProviderRowsEnabled = desired;
        if (!App.Config.Save())
        {
            App.Config.Current.V2ProviderRowsEnabled = old;
            _loadingToggles = true;
            RowsToggle.IsOn = old;
            _loadingToggles = false;
            ShowSaveError();
        }
        else
        {
            SaveErrorBar.IsOpen = false;
            RowsPreviewTitleText.Text = desired ? L("sa_rows_preview") : L("sa_rows_preview_hidden");
        }
    }

    private void TilesToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loadingToggles) return;
        bool desired = TilesToggle.IsOn;
        bool old = App.Config.Current.V2ProviderTilesEnabled;
        App.Config.Current.V2ProviderTilesEnabled = desired;
        if (!App.Config.Save())
        {
            App.Config.Current.V2ProviderTilesEnabled = old;
            _loadingToggles = true;
            TilesToggle.IsOn = old;
            _loadingToggles = false;
            ShowSaveError();
        }
        else
        {
            SaveErrorBar.IsOpen = false;
            TilesPreviewTitleText.Text = desired ? L("sa_tiles_preview") : L("sa_tiles_preview_hidden");
        }
    }

    private void ShowSaveError()
    {
        SaveErrorBar.Title = L("sa_save_failed_title");
        SaveErrorBar.Message = App.Config.LastSaveError ?? L("sa_save_failed_detail");
        SaveErrorBar.IsOpen = true;
    }

    private void ApplyLanguage()
    {
        SaTitleText.Text = L("sa_title");
        SaDescText.Text = L("sa_desc");
        RefreshButton.Content = L("sa_refresh");
        VisibilityTitleText.Text = L("sa_visibility_title");
        RowsToggleLabel.Text = L("sa_rows_toggle");
        RowsToggleDesc.Text = L("sa_rows_toggle_desc");
        TilesToggleLabel.Text = L("sa_tiles_toggle");
        TilesToggleDesc.Text = L("sa_tiles_toggle_desc");
        ProvidersTitleText.Text = L("sa_providers_title");
        RowsPreviewTitleText.Text = App.Config.Current.V2ProviderRowsEnabled ? L("sa_rows_preview") : L("sa_rows_preview_hidden");
        TilesPreviewTitleText.Text = App.Config.Current.V2ProviderTilesEnabled ? L("sa_tiles_preview") : L("sa_tiles_preview_hidden");
        PreviewHintText.Text = L("sa_preview_hint");
        TruncatedText.Text = L("sa_truncated");
        if (!_loaded) StatusTitleText.Text = L("sa_status_loading");
    }
}
