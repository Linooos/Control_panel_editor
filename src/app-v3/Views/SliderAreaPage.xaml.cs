using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>
/// P1a user-facing control groups page. Read-only illustrative preview only;
/// it is intentionally non-interactive and never drives a device or the Hook.
/// </summary>
public sealed partial class SliderAreaPage : Page
{
    private readonly V2HubClient _hub = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loaded, _refreshing;
    private int _generation, _failCount;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private string _lastSignature = "";
    private V2AppSnapshotView? _lastSnapshot;
    private bool _hasError;

    public SliderAreaPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _timer.Tick += OnTick;
    }
    private static string L(string k) => Loc.T(k);
    private static Brush ThemeBrush(string key, Brush fallback)
    {
        try { if (Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b) return b; } catch { }
        return fallback;
    }
    private static string Str(Dictionary<string, JsonElement>? p, string key, string fallback = "")
        => p != null && p.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
    private static double Num(Dictionary<string, JsonElement>? p, string key, double fallback)
        => p != null && p.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : fallback;
    private static string Number(double v) => Math.Abs(v - Math.Round(v)) < 0.000001
        ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true; _generation++; _failCount = 0; _nextPoll = DateTimeOffset.MinValue; _lastSignature = "";
        ApplyLanguage();
        ShowLoading();
        _timer.Start();
        _ = RefreshAsync();
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false; _generation++; _timer.Stop();
    }
    private async void OnTick(object? sender, object e)
    {
        if (!_loaded || _refreshing || DateTimeOffset.UtcNow < _nextPoll) return;
        await RefreshAsync();
    }
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        _failCount = 0; _nextPoll = DateTimeOffset.MinValue;
        ShowLoading();
        await RefreshAsync();
    }
    private void ApplyLanguage()
    {
        SaTitleText.Text = L("cg_title");
        SaDescText.Text = L("cg_desc");
        SaRetryButton.Content = L("cg_retry");
        SaTruncatedText.Text = L("cg_truncated");
        SaPreviewNote.Text = L("cg_preview_note");
        if (!_loaded && !_hasError) ShowLoading();
        else if (_hasError) ShowError();
        else if (_lastSnapshot != null) RenderSnapshot(_lastSnapshot);
    }
    private void ShowLoading()
    {
        _hasError = false;
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_loading_title"); SaStateDetail.Text = L("cg_loading_detail");
        SaRetryButton.Visibility = Visibility.Collapsed;
        SaTruncatedText.Visibility = Visibility.Collapsed;
        SaPreviewNote.Visibility = Visibility.Collapsed;
    }
    private void ShowError()
    {
        _hasError = true;
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_error_title"); SaStateDetail.Text = L("cg_error_detail");
        SaRetryButton.Visibility = Visibility.Visible;
        SaTruncatedText.Visibility = Visibility.Collapsed; SaPreviewNote.Visibility = Visibility.Collapsed;
        _lastSignature = "";
    }
    private void ShowEmpty()
    {
        _hasError = false;
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_empty_title"); SaStateDetail.Text = L("cg_empty_detail");
        SaRetryButton.Visibility = Visibility.Collapsed;
        SaTruncatedText.Visibility = Visibility.Collapsed; SaPreviewNote.Visibility = Visibility.Collapsed;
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
            if (res.IsOk && res.Snapshot != null)
            {
                _hasError = false; _failCount = 0; _nextPoll = DateTimeOffset.UtcNow.AddSeconds(2);
                string sig = Signature(res.Snapshot);
                if (sig != _lastSignature) { _lastSignature = sig; _lastSnapshot = res.Snapshot; RenderSnapshot(res.Snapshot); }
                else if (_lastSnapshot != null) SaTruncatedText.Visibility = _lastSnapshot.Truncated ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                _failCount++;
                int delay = _failCount == 1 ? 2 : _failCount == 2 ? 5 : 15;
                _nextPoll = DateTimeOffset.UtcNow.AddSeconds(delay);
                if (_lastSnapshot == null) { _lastSnapshot = null; ShowError(); }
            }
        }
        finally { _refreshing = false; }
    }

    private static string Signature(V2AppSnapshotView s)
    {
        var b = new StringBuilder(256);
        foreach (var p in s.Providers) b.Append('P').Append(p.Provider).Append('|').Append(p.Title).Append('|').Append(p.Online).Append(';');
        foreach (var r in s.Rows)
        {
            b.Append('R').Append(r.Provider).Append('|').Append(r.Title).Append('|').Append(r.Online).Append('|').Append(r.Id).Append('|').Append(r.Template);
            foreach (var i in r.Items)
            {
                b.Append('[').Append(i.Slot).Append('|').Append(i.Primitive);
                if (i.Props != null) foreach (var kv in i.Props) b.Append('|').Append(kv.Key).Append('=').Append(kv.Value.GetRawText());
                b.Append(']');
            }
            b.Append(';');
        }
        foreach (var t in s.Tiles) b.Append('T').Append(t.Provider).Append('|').Append(t.Title).Append('|').Append(t.Online).Append('|').Append(t.Id).Append('|').Append(t.Kind).Append('|').Append(t.Glyph).Append('|').Append(t.Active).Append(';');
        b.Append("tr=").Append(s.Truncated);
        return b.ToString();
    }

    private void RenderSnapshot(V2AppSnapshotView snap)
    {
        _lastSnapshot = snap; _hasError = false;
        SaGroupsPanel.Children.Clear();
        if (snap.Providers.Count == 0 && snap.Rows.Count == 0 && snap.Tiles.Count == 0)
        {
            ShowEmpty();
            return;
        }
        SaStateCard.Visibility = Visibility.Collapsed; SaGroupsPanel.Visibility = Visibility.Visible;
        SaPreviewNote.Visibility = Visibility.Visible;
        SaTruncatedText.Visibility = snap.Truncated ? Visibility.Visible : Visibility.Collapsed;
        var byProvider = new Dictionary<string, (string Title, bool Online, List<V2RowView> Rows, List<V2TileView> Tiles)>(StringComparer.Ordinal);
        foreach (var p in snap.Providers) byProvider[p.Provider] = (p.Title, p.Online, new(), new());
        foreach (var r in snap.Rows)
        {
            if (!byProvider.ContainsKey(r.Provider)) byProvider[r.Provider] = (r.Title, r.Online, new(), new());
            var g = byProvider[r.Provider]; g.Rows.Add(r); byProvider[r.Provider] = g;
        }
        foreach (var t in snap.Tiles)
        {
            if (!byProvider.ContainsKey(t.Provider)) byProvider[t.Provider] = (t.Title, t.Online, new(), new());
            var g = byProvider[t.Provider]; g.Tiles.Add(t); byProvider[t.Provider] = g;
        }
        foreach (var g in byProvider.Values.OrderBy(x => string.IsNullOrWhiteSpace(x.Title) ? L("cg_unnamed") : x.Title, StringComparer.CurrentCultureIgnoreCase))
            SaGroupsPanel.Children.Add(BuildGroupCard(g.Title, g.Online, g.Rows, g.Tiles));
    }

    private Border BuildGroupCard(string title, bool online, List<V2RowView> rows, List<V2TileView> tiles)
    {
        var root = new StackPanel { Spacing = 10 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? L("cg_unnamed") : title,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap
        };
        head.Children.Add(name);
        var status = new TextBlock
        {
            Text = online ? L("cg_online") : L("cg_offline"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeBrush("TextFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray))
        };
        if (!online) status.Opacity = 0.9;
        Grid.SetColumn(status, 1); head.Children.Add(status); root.Children.Add(head);
        var preview = new StackPanel { Spacing = 8, IsHitTestVisible = false, Opacity = online ? 1.0 : 0.55 };
        foreach (var r in rows) preview.Children.Add(BuildRow(r));
        if (tiles.Count > 0)
        {
            var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var t in tiles) wrap.Children.Add(BuildTile(t));
            preview.Children.Add(wrap);
        }
        if (rows.Count == 0 && tiles.Count == 0)
            preview.Children.Add(new TextBlock { Text = L("cg_group_empty"), Opacity = 0.7, FontSize = 12 });
        root.Children.Add(preview);
        var card = new Border
        {
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent)),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 14, 18, 14),
            Child = root
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card,
            (string.IsNullOrWhiteSpace(title) ? L("cg_unnamed") : title) + " " + (online ? L("cg_online") : L("cg_offline")));
        return card;
    }

    private FrameworkElement BuildRow(V2RowView row)
    {
        var items = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var item in row.Items) items.Children.Add(BuildItem(item));
        return new Border
        {
            Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent)),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8, 10, 8), Child = items
        };
    }
    private FrameworkElement BuildItem(V2ItemView item)
    {
        var p = item.Props;
        switch (item.Primitive)
        {
            case "icon.lead": return new FontIcon { Glyph = Str(p, "glyph", "\uE9CA"), FontSize = 18, VerticalAlignment = VerticalAlignment.Center, IsTabStop = false };
            case "text.detail": return new TextBlock { Text = Str(p, "text", ""), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            case "button.icon":
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                panel.Children.Add(new FontIcon { Glyph = Str(p, "glyph", "\uE768"), FontSize = 14, IsTabStop = false });
                string label = Str(p, "label"); if (label.Length > 0) panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                return new Border { Background = ThemeBrush("SubtleFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent)), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 5, 8, 5), Child = panel };
            }
            case "slider.main":
            {
                double min = Num(p, "min", 0), max = Num(p, "max", 100), val = Num(p, "value", min), span = max > min ? max - min : 100;
                double shown = Math.Clamp(val, Math.Min(min, max), Math.Max(min, max));
                var panel = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, MinWidth = 150 };
                panel.Children.Add(new TextBlock { Text = (Str(p, "label") is string lab && lab.Length > 0 ? lab + "  " : "") + Number(shown) + Str(p, "unit"), FontSize = 12 });
                panel.Children.Add(new ProgressBar { Minimum = 0, Maximum = span, Value = shown - min, Width = 150, IsHitTestVisible = false, IsTabStop = false });
                return panel;
            }
            default: return new TextBlock { Text = Str(p, "text", "—"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        }
    }
    private FrameworkElement BuildTile(V2TileView tile)
    {
        var panel = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = string.IsNullOrEmpty(tile.Glyph) ? "\uE713" : tile.Glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, IsTabStop = false });
        panel.Children.Add(new TextBlock { Text = tile.Title, FontSize = 12, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 120 });
        return new Border
        {
            Width = 120, MinHeight = 72, Padding = new Thickness(8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
            BorderBrush = ThemeBrush(tile.Active == true ? "AccentFillColorDefaultBrush" : "CardStrokeColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.Gray)),
            Background = ThemeBrush("CardBackgroundFillColorSecondaryBrush", new SolidColorBrush(Microsoft.UI.Colors.Transparent)), Child = panel
        };
    }
}
