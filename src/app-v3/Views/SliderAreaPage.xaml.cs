using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;

namespace WinControlBar.App.Views;

/// <summary>
/// Control groups page. Published v4 groups and stored review drafts are both
/// shown as read-only Control Center appearance previews through the same
/// ControlPreviewEntry model and renderer. Nothing on this page drives a
/// device, the Hook, or a draft installation.
/// </summary>
public sealed partial class SliderAreaPage : Page
{
    private readonly V2HubClient _hub = new();
    private readonly V4HubClient _v4Hub = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _loaded, _refreshing;
    private int _generation, _failCount;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private string _lastSignature = "";
    private V2AppSnapshotView? _lastSnapshot;
    private CancellationTokenSource? _pollCts;
    private string _lastV4Signature = "";
    private V4LiveSnapshotView? _lastV4Live;
    private V4ControlGroupDisplay? _renderedMode;
    private string _renderedSignature = "";
    private ElementTheme? _renderedTheme;
    private bool _themeSubscribed;
    private bool _hasError;
    private bool _draftsRefreshing;
    private int _draftsGeneration;
    private string? _draftSignature;
    private ControlDraftLoadState _draftState = ControlDraftLoadState.Empty;
    private IReadOnlyList<ControlPreviewEntry> _draftEntries = Array.Empty<ControlPreviewEntry>();
    private readonly Dictionary<string, ControlDraftPreviewItem> _draftItemsById = new(StringComparer.Ordinal);
    private readonly HubControlClient _deployHub = new();
    private HubStatusView? _deployStatus;
    private IReadOnlyList<HubDeploymentRecord> _activeDeployments = Array.Empty<HubDeploymentRecord>();
    private bool _deployContextRefreshing;
    private int _deployContextGeneration;
    private bool _approvalFlowActive;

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
        _loaded = true; _generation++; _refreshing = false; _failCount = 0; _nextPoll = DateTimeOffset.MinValue;
        _lastSignature = ""; _lastSnapshot = null;
        _lastV4Signature = ""; _lastV4Live = null;
        _hasError = false; _renderedMode = null; _renderedSignature = ""; _renderedTheme = null;
        if (!_themeSubscribed)
        {
            ActualThemeChanged += OnActualThemeChanged;
            _themeSubscribed = true;
        }
        _pollCts?.Cancel();
        _pollCts?.Dispose();
        _pollCts = new CancellationTokenSource();
        _draftsGeneration++; _draftsRefreshing = false; _draftSignature = null;
        _draftState = ControlDraftLoadState.Loading; _draftEntries = Array.Empty<ControlPreviewEntry>();
        _draftItemsById.Clear();
        _deployContextGeneration++; _deployContextRefreshing = false;
        _deployStatus = null; _activeDeployments = Array.Empty<HubDeploymentRecord>();
        SaDeployStatusText.Text = ""; SaDeployStatusText.Visibility = Visibility.Collapsed;
        ApplyLanguage();
        ShowLoading();
        _timer.Start();
        _ = RefreshAsync();
        _ = RefreshDraftsAsync(force: true);
        _ = RefreshDeployContextAsync();
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_themeSubscribed)
        {
            ActualThemeChanged -= OnActualThemeChanged;
            _themeSubscribed = false;
        }
        _renderedTheme = null;
        _loaded = false; _generation++; _refreshing = false; _draftsGeneration++; _timer.Stop();
        _deployContextGeneration++; _deployContextRefreshing = false;
        CancellationTokenSource? cts = _pollCts;
        _pollCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }
    }
    private async void OnTick(object? sender, object e)
    {
        EnsureThemeFresh();
        if (!_loaded || _refreshing || DateTimeOffset.UtcNow < _nextPoll) return;
        await RefreshAsync();
        if (_loaded) await RefreshDraftsAsync(force: false);
    }
    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_loaded) RefreshThemedContent();
    }
    private void EnsureThemeFresh()
    {
        if (_loaded && _renderedTheme != ActualTheme) RefreshThemedContent();
    }
    private void RefreshThemedContent()
    {
        if (!_loaded) return;
        // Programmatic brush lookups are one-time snapshots, not ThemeResource
        // references. Drop the dedupe state and rebuild live/legacy entries and
        // draft entries so every explicit Brush is resolved in the new theme.
        _renderedMode = null;
        _renderedSignature = "";
        RenderCurrentState();
    }
    private void RenderCurrentState()
    {
        if (_lastV4Live != null || _lastSnapshot != null) RenderCurrent();
        else if (_hasError) ShowError();
        else ShowLoading();
        RenderDraftsState();
        _renderedTheme = ActualTheme;
    }
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        _failCount = 0; _nextPoll = DateTimeOffset.MinValue;
        _lastSignature = ""; _lastSnapshot = null;
        _lastV4Signature = ""; _lastV4Live = null;
        _hasError = false; _renderedMode = null; _renderedSignature = "";
        ShowLoading();
        await RefreshAsync(force: true);
        await RefreshDraftsAsync(force: true);
        _ = RefreshDeployContextAsync();
    }
    private async void DraftsRefresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDraftsAsync(force: true);
        _ = RefreshDeployContextAsync();
    }
    private void ApplyLanguage()
    {
        SaTitleText.Text = L("cg_title");
        SaDescText.Text = L("cg_desc");
        SaRetryButton.Content = L("cg_retry");
        SaTruncatedText.Text = L("cg_truncated");
        SaPreviewNote.Text = L("cg_preview_note");
        SaDraftsTitle.Text = L("cg_drafts_title");
        SaDraftsNote.Text = L("cg_drafts_note");
        SaDraftsRefreshButton.Content = L("cg_drafts_refresh");
        RenderCurrentState();
    }
    private void ShowLoading()
    {
        _hasError = false;
        _renderedMode = null; _renderedSignature = "";
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_loading_title"); SaStateDetail.Text = L("cg_loading_detail");
        SaRetryButton.Visibility = Visibility.Collapsed;
        SaTruncatedText.Visibility = Visibility.Collapsed;
        SaPreviewNote.Visibility = Visibility.Collapsed;
    }
    private void ShowError()
    {
        _hasError = true;
        _renderedMode = V4ControlGroupDisplay.Error; _renderedSignature = "";
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_error_title"); SaStateDetail.Text = L("cg_error_detail");
        SaRetryButton.Visibility = Visibility.Visible;
        SaTruncatedText.Visibility = Visibility.Collapsed; SaPreviewNote.Visibility = Visibility.Collapsed;
        _lastSignature = ""; _lastV4Signature = "";
    }
    private void ShowEmpty()
    {
        _hasError = false;
        SaStateCard.Visibility = Visibility.Visible; SaGroupsPanel.Visibility = Visibility.Collapsed;
        SaStateTitle.Text = L("cg_empty_title"); SaStateDetail.Text = L("cg_empty_detail");
        SaRetryButton.Visibility = Visibility.Collapsed;
        SaTruncatedText.Visibility = Visibility.Collapsed; SaPreviewNote.Visibility = Visibility.Collapsed;
    }

    private async Task RefreshAsync(bool force = false)
    {
        if (!_loaded || _refreshing) return;
        if (!force && DateTimeOffset.UtcNow < _nextPoll) return;
        _refreshing = true;
        int gen = _generation;
        CancellationToken ct = _pollCts?.Token ?? CancellationToken.None;
        try
        {
            Task<V4HubPollResult> v4Task = _v4Hub.FetchSnapshotAsync(ct);
            Task<V2HubPollResult> v2Task = _hub.FetchAsync(ct);
            try { await Task.WhenAll(v4Task, v2Task); }
            catch (OperationCanceledException) { }
            if (!_loaded || gen != _generation) return;

            V4HubPollResult v4 = v4Task.IsCompletedSuccessfully
                ? v4Task.Result
                : new V4HubPollResult(V4HubViewState.Unavailable, null, "unexpected");
            V2HubPollResult v2 = v2Task.IsCompletedSuccessfully
                ? v2Task.Result
                : new V2HubPollResult(V2HubViewState.Unavailable, null, "unexpected");
            bool v4Ok = v4.IsOk && v4.Snapshot != null;
            bool v2Ok = v2.IsOk && v2.Snapshot != null;

            if (v4Ok)
            {
                V4LiveSnapshotView live = V4LiveViewBuilder.Build(v4.Snapshot);
                string sig = V4LiveViewBuilder.ComputeSignature(live);
                if (!string.Equals(sig, _lastV4Signature, StringComparison.Ordinal))
                {
                    _lastV4Signature = sig;
                    _lastV4Live = live;
                }
            }
            if (v2Ok)
            {
                string sig = Signature(v2.Snapshot!);
                if (!string.Equals(sig, _lastSignature, StringComparison.Ordinal))
                {
                    _lastSignature = sig;
                    _lastSnapshot = v2.Snapshot;
                }
            }

            if (!v4Ok && !v2Ok)
            {
                _failCount++;
                int delay = _failCount == 1 ? 2 : _failCount == 2 ? 5 : 15;
                _nextPoll = DateTimeOffset.UtcNow.AddSeconds(delay);
                RenderIfChanged();
                return;
            }

            _failCount = 0;
            _nextPoll = DateTimeOffset.UtcNow.AddSeconds(1);
            RenderIfChanged();
        }
        catch
        {
            if (_loaded && gen == _generation)
            {
                _failCount++;
                int delay = _failCount == 1 ? 2 : _failCount == 2 ? 5 : 15;
                _nextPoll = DateTimeOffset.UtcNow.AddSeconds(delay);
                RenderIfChanged();
            }
        }
        finally
        {
            if (gen == _generation) _refreshing = false;
        }
    }

    private static bool HasLegacyContent(V2AppSnapshotView snap) =>
        snap.Providers.Count > 0 || snap.Rows.Count > 0 || snap.Tiles.Count > 0;

    private V4ControlGroupDisplay CurrentDisplayMode()
    {
        bool liveContent = _lastV4Live is { HasContent: true };
        bool legacyContent = _lastSnapshot != null && HasLegacyContent(_lastSnapshot);
        return V4LiveViewBuilder.ChooseDisplay(
            liveContent, _lastV4Live != null, legacyContent, _lastSnapshot != null);
    }

    private string CurrentDisplaySignature(V4ControlGroupDisplay mode) => mode switch
    {
        V4ControlGroupDisplay.Live => "v4|" + _lastV4Signature,
        V4ControlGroupDisplay.Legacy => "v2|" + _lastSignature,
        V4ControlGroupDisplay.Empty => "empty",
        _ => "error"
    };

    private void RenderIfChanged()
    {
        EnsureThemeFresh();
        V4ControlGroupDisplay mode = CurrentDisplayMode();
        string sig = CurrentDisplaySignature(mode);
        if (_renderedMode == mode && string.Equals(_renderedSignature, sig, StringComparison.Ordinal)) return;
        RenderMode(mode, sig);
    }

    private void RenderCurrent()
    {
        V4ControlGroupDisplay mode = CurrentDisplayMode();
        RenderMode(mode, CurrentDisplaySignature(mode));
    }

    private void RenderMode(V4ControlGroupDisplay mode, string signature)
    {
        switch (mode)
        {
            case V4ControlGroupDisplay.Live:
                if (_lastV4Live != null) RenderV4Live(_lastV4Live);
                break;
            case V4ControlGroupDisplay.Legacy:
                if (_lastSnapshot != null) RenderSnapshot(_lastSnapshot);
                break;
            case V4ControlGroupDisplay.Empty:
                ShowEmpty();
                break;
            default:
                ShowError();
                break;
        }
        _renderedMode = mode;
        _renderedSignature = signature;
    }

    private void RenderV4Live(V4LiveSnapshotView live)
    {
        SaGroupsPanel.Children.Clear();
        if (!live.HasContent)
        {
            ShowEmpty();
            return;
        }
        _hasError = false;
        SaStateCard.Visibility = Visibility.Collapsed;
        SaGroupsPanel.Visibility = Visibility.Visible;
        SaPreviewNote.Visibility = Visibility.Visible;
        SaTruncatedText.Visibility = live.Truncated ? Visibility.Visible : Visibility.Collapsed;
        foreach (V4LiveProviderView provider in live.Providers)
        {
            // Compact provider line plus one flat preview entry per group; no
            // large card wraps a whole provider.
            var section = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
            section.Children.Add(V4ReadOnlyRenderer.BuildProviderHeader(provider));
            if (provider.Groups.Count == 0)
            {
                section.Children.Add(V4ReadOnlyRenderer.BuildProviderEmptyNote());
            }
            else
            {
                foreach (V4LiveGroupView group in provider.Groups)
                {
                    ControlPreviewEntry entry = ControlPreviewBuilder.FromPublished(provider, group);
                    section.Children.Add(V4ReadOnlyRenderer.BuildPreviewEntry(entry));
                }
            }
            SaGroupsPanel.Children.Add(section);
        }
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

    // ---------- Legacy v2 fallback preview (kept readable) ----------

    private void RenderSnapshot(V2AppSnapshotView snap)
    {
        _lastSnapshot = snap; _hasError = false;
        SaGroupsPanel.Children.Clear();
        if (!HasLegacyContent(snap))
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

    // ---------- Review drafts (read-only Control Center preview) ----------

    private async Task RefreshDraftsAsync(bool force)
    {
        if (!_loaded || _draftsRefreshing) return;
        _draftsRefreshing = true;
        int gen = _draftsGeneration;
            if (force && _draftState != ControlDraftLoadState.Loading)
            {
                _draftState = ControlDraftLoadState.Loading;
                _draftEntries = Array.Empty<ControlPreviewEntry>();
                _draftItemsById.Clear();
                RenderDraftsState();
            }
        try
        {
            string? previous = force ? null : _draftSignature;
            ControlDraftLoadResult result = await Task.Run(() => ControlDraftPreviewLoader.Load(previous));
            if (!_loaded || gen != _draftsGeneration) return;
            if (!result.Changed) return;
            _draftSignature = result.Signature;
            _draftState = result.State;
            _draftEntries = result.State == ControlDraftLoadState.Loaded
                ? ControlPreviewBuilder.FromDrafts(result.Drafts)
                : Array.Empty<ControlPreviewEntry>();
            _draftItemsById.Clear();
            if (result.State == ControlDraftLoadState.Loaded)
            {
                foreach (ControlDraftPreviewItem item in result.Drafts)
                    _draftItemsById[item.Id] = item;
            }
            RenderDraftsState();
        }
        catch
        {
            if (_loaded && gen == _draftsGeneration)
            {
                _draftSignature = null;
                _draftState = ControlDraftLoadState.Error;
                _draftEntries = Array.Empty<ControlPreviewEntry>();
                _draftItemsById.Clear();
                RenderDraftsState();
            }
        }
        finally
        {
            if (gen == _draftsGeneration) _draftsRefreshing = false;
        }
    }

    private void RenderDraftsState()
    {
        SaDraftsRefreshButton.IsEnabled = _draftState != ControlDraftLoadState.Loading;
        switch (_draftState)
        {
            case ControlDraftLoadState.Loading:
                SaDraftsStateText.Text = L("cg_drafts_loading");
                SaDraftsStateText.Visibility = Visibility.Visible;
                break;
            case ControlDraftLoadState.Empty:
                SaDraftsStateText.Text = L("cg_drafts_empty");
                SaDraftsStateText.Visibility = Visibility.Visible;
                break;
            case ControlDraftLoadState.Error:
                SaDraftsStateText.Text = L("cg_drafts_error");
                SaDraftsStateText.Visibility = Visibility.Visible;
                break;
            default:
                SaDraftsStateText.Text = "";
                SaDraftsStateText.Visibility = Visibility.Collapsed;
                break;
        }
        SaDraftsPanel.Children.Clear();
        if (_draftState != ControlDraftLoadState.Loaded) return;
        foreach (ControlPreviewEntry entry in _draftEntries)
        {
            FrameworkElement preview = V4ReadOnlyRenderer.BuildPreviewEntry(entry);
            if (entry.CanApproveAndDeploy)
            {
                var host = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
                host.Children.Add(preview);
                string draftId = entry.GroupId;
                var approveButton = new Button
                {
                    Content = L("cg_deploy_button"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                };
                approveButton.Click += async (_, _) => await BeginApproveDeployAsync(draftId);
                host.Children.Add(approveButton);
                SaDraftsPanel.Children.Add(host);
            }
            else
            {
                SaDraftsPanel.Children.Add(preview);
            }
        }
    }

    // ---------- Approval and deployment (App is the only approval surface) ----------

    private sealed class DeployContextFetch
    {
        public HubStatusView? Status { get; init; }
        public HubDeploymentRecord? ActiveDeployment { get; init; }
        public string? FailureCode { get; init; }
    }

    private async Task RefreshDeployContextAsync()
    {
        if (!_loaded || _deployContextRefreshing) return;
        _deployContextRefreshing = true;
        int gen = _deployContextGeneration;
        try
        {
            Task<HubControlResult<HubStatusView>> statusTask = _deployHub.GetStatusAsync();
            Task<HubControlResult<IReadOnlyList<HubDeploymentRecord>>> listTask = _deployHub.ListDeploymentsAsync();
            try { await Task.WhenAll(statusTask, listTask); } catch { }
            if (!_loaded || gen != _deployContextGeneration) return;
            if (statusTask.IsCompletedSuccessfully && statusTask.Result.Ok && statusTask.Result.Value != null)
                _deployStatus = statusTask.Result.Value;
            if (listTask.IsCompletedSuccessfully && listTask.Result.Ok && listTask.Result.Value != null)
                _activeDeployments = listTask.Result.Value;
        }
        catch
        {
        }
        finally
        {
            if (gen == _deployContextGeneration) _deployContextRefreshing = false;
        }
    }

    private async Task<DeployContextFetch> FetchDeployContextForDraftAsync(string draftId)
    {
        Task<HubControlResult<HubStatusView>> statusTask = _deployHub.GetStatusAsync();
        Task<HubControlResult<IReadOnlyList<HubDeploymentRecord>>> listTask = _deployHub.ListDeploymentsAsync();
        try { await Task.WhenAll(statusTask, listTask); } catch { }

        HubStatusView? status = statusTask.IsCompletedSuccessfully && statusTask.Result.Ok
            ? statusTask.Result.Value
            : null;
        if (status == null)
        {
            string code = statusTask.IsCompletedSuccessfully
                ? statusTask.Result.Error?.Code ?? HubControlCodes.RequestFailed
                : HubControlCodes.RequestFailed;
            return new DeployContextFetch { FailureCode = code };
        }
        _deployStatus = status;

        HubDeploymentRecord? existing = null;
        if (listTask.IsCompletedSuccessfully && listTask.Result.Ok && listTask.Result.Value != null)
        {
            _activeDeployments = listTask.Result.Value;
            existing = FindActiveDeployment(_activeDeployments, draftId);
        }
        else if (ApprovedDeploymentComposer.IsValidDeploymentId(draftId))
        {
            HubControlResult<HubDeploymentRecord> getResult = await _deployHub.GetDeploymentAsync(draftId);
            if (getResult.Ok && getResult.Value != null)
            {
                if (!getResult.Value.IsActive)
                    return new DeployContextFetch { Status = status, FailureCode = HubControlCodes.DeploymentRetired };
                existing = getResult.Value;
            }
            else if (!string.Equals(getResult.Error?.Code, "unknown_deployment", StringComparison.Ordinal))
            {
                return new DeployContextFetch
                {
                    Status = status,
                    FailureCode = getResult.Error?.Code ?? HubControlCodes.RequestFailed,
                };
            }
        }
        return new DeployContextFetch { Status = status, ActiveDeployment = existing };
    }

    private async Task BeginApproveDeployAsync(string draftId)
    {
        if (!_loaded || _approvalFlowActive) return;
        if (!_draftItemsById.TryGetValue(draftId, out ControlDraftPreviewItem? draftItem)) return;
        if (draftItem.Status != ControlDraftStatus.ReadyForReview || draftItem.ValidationOk != true) return;
        if (XamlRoot == null) return;
        _approvalFlowActive = true;
        try
        {
            DeployContextFetch context = await FetchDeployContextForDraftAsync(draftId);
            if (!_loaded) return;
            if (context.Status == null || context.FailureCode != null)
            {
                ShowDeployNotice(context.FailureCode == null
                    ? L("cg_deploy_unavailable")
                    : MapDeployError(context.FailureCode));
                return;
            }
            await ShowApproveDialogAsync(draftItem, context.Status, context.ActiveDeployment);
        }
        catch
        {
            if (_loaded) ShowDeployNotice(L("cg_deploy_error_generic"));
        }
        finally
        {
            _approvalFlowActive = false;
        }
    }

    private async Task ShowApproveDialogAsync(
        ControlDraftPreviewItem draftItem,
        HubStatusView status,
        HubDeploymentRecord? existing)
    {
        ControlDraftRecord draftRecord = ToDraftRecord(draftItem);
        string deploymentId = draftItem.Id;
        bool hadExisting = existing != null && existing.IsActive;
        long currentBase = hadExisting ? existing!.Revision : 0;

        var registered = new List<string>();
        foreach (HubProviderStatusView provider in status.Providers)
        {
            if (provider.Registered) registered.Add(provider.Id);
        }
        string initialProviderId;
        string initialTitle;
        int initialOrder;
        if (hadExisting)
        {
            initialProviderId = existing!.Blueprint.Provider.Id;
            initialTitle = existing.Blueprint.Provider.Title;
            initialOrder = existing.Blueprint.Provider.Order;
        }
        else
        {
            initialProviderId = registered.Count > 0 ? registered[0] : "";
            initialTitle = initialProviderId;
            initialOrder = ApprovedDeploymentComposer.DefaultProviderOrder;
        }

        string draftTitle = string.IsNullOrWhiteSpace(draftItem.Title) ? L("cg_draft_untitled") : draftItem.Title;
        ControlPreviewTemplateKind kind = ControlPreviewTemplates.Classify(draftItem.Template);
        string templateLabel = L(ControlPreviewTemplates.LocalizationKey(kind));
        if (kind != ControlPreviewTemplateKind.Unsupported && draftItem.Template.Length > 0)
            templateLabel = templateLabel + " (" + draftItem.Template + ")";

        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, L("cg_deploy_summary_fmt"), draftTitle, draftItem.Id, templateLabel),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        });
        var revisionText = new TextBlock
        {
            Text = FormatRevisionLine(currentBase, hadExisting),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
        };
        content.Children.Add(revisionText);
        content.Children.Add(new TextBlock
        {
            Text = L("cg_deploy_boundary"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        });

        ComboBox? providerCombo = null;
        if (registered.Count > 0)
        {
            content.Children.Add(FieldLabel("cg_deploy_provider_pick"));
            providerCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (string providerId in registered) providerCombo.Items.Add(providerId);
            int selectedIndex = registered.IndexOf(initialProviderId);
            if (selectedIndex >= 0) providerCombo.SelectedIndex = selectedIndex;
            content.Children.Add(providerCombo);
        }
        else
        {
            content.Children.Add(new TextBlock
            {
                Text = L("cg_deploy_provider_manual"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        content.Children.Add(FieldLabel("cg_deploy_provider_id"));
        var providerIdBox = new TextBox
        {
            Text = initialProviderId,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        content.Children.Add(providerIdBox);
        content.Children.Add(FieldLabel("cg_deploy_provider_name"));
        var titleBox = new TextBox
        {
            Text = initialTitle,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        content.Children.Add(titleBox);
        content.Children.Add(FieldLabel("cg_deploy_provider_order"));
        var orderBox = new TextBox
        {
            Text = initialOrder.ToString(CultureInfo.InvariantCulture),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        content.Children.Add(orderBox);
        var errorText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        content.Children.Add(errorText);

        string lastDefaultTitle = initialTitle;
        if (providerCombo != null)
        {
            providerCombo.SelectionChanged += (_, _) =>
            {
                if (providerCombo.SelectedItem is string chosen && chosen.Length > 0)
                {
                    bool titleWasDefault = string.IsNullOrWhiteSpace(titleBox.Text) ||
                        string.Equals(titleBox.Text, lastDefaultTitle, StringComparison.Ordinal);
                    providerIdBox.Text = chosen;
                    if (titleWasDefault) titleBox.Text = chosen;
                    lastDefaultTitle = chosen;
                }
            };
        }
        providerIdBox.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(titleBox.Text) ||
                string.Equals(titleBox.Text, lastDefaultTitle, StringComparison.Ordinal))
            {
                titleBox.Text = providerIdBox.Text;
                lastDefaultTitle = providerIdBox.Text;
            }
        };

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = L("cg_deploy_dialog_title"),
            PrimaryButtonText = L("cg_deploy_confirm"),
            CloseButtonText = L("cg_deploy_cancel"),
            DefaultButton = ContentDialogButton.Close,
            Content = new ScrollViewer
            {
                Content = content,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            },
        };
        bool submitting = false;
        dialog.PrimaryButtonClick += async (sender, args) =>
        {
            if (submitting)
            {
                args.Cancel = true;
                return;
            }
            submitting = true;
            ContentDialogButtonClickDeferral deferral = args.GetDeferral();
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                errorText.Text = "";
                errorText.Visibility = Visibility.Collapsed;
                if (!int.TryParse(orderBox.Text.Trim(), NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out int order))
                {
                    args.Cancel = true;
                    errorText.Text = L("cg_deploy_invalid_input");
                    errorText.Visibility = Visibility.Visible;
                    return;
                }
                var input = new DeploymentApprovalInput
                {
                    DeploymentId = deploymentId,
                    ProviderId = providerIdBox.Text.Trim(),
                    ProviderTitle = titleBox.Text.Trim(),
                    ProviderOrder = order,
                    BaseRevision = currentBase,
                    ApprovedAt = DateTimeOffset.UtcNow,
                    ApprovedBy = ApprovedDeploymentComposer.DefaultApprovedBy,
                };
                DeploymentComposeResult composed = ApprovedDeploymentComposer.Compose(draftRecord, input);
                if (!composed.Ok || composed.Request == null)
                {
                    args.Cancel = true;
                    errorText.Text = MapComposeFailure(composed.Error);
                    errorText.Visibility = Visibility.Visible;
                    return;
                }
                HubControlResult<HubDeploymentRecord> result = await _deployHub.DeployAsync(composed.Request);
                if (result.Ok && result.Value != null)
                {
                    HubDeploymentRecord saved = result.Value;
                    _activeDeployments = MergeActiveDeployment(_activeDeployments, saved);
                    if (_loaded)
                    {
                        ShowDeployNotice(string.Format(CultureInfo.CurrentCulture,
                            L("cg_deploy_success_fmt"), saved.DeploymentId, saved.Revision));
                        _ = RefreshDeployContextAsync();
                        await RefreshAfterDeployAsync();
                    }
                    return;
                }

                args.Cancel = true;
                HubControlError failure = result.Error ??
                    HubControlError.Create(HubControlCodes.RequestFailed);
                if (string.Equals(failure.Code, HubControlCodes.RevisionConflict, StringComparison.Ordinal))
                {
                    HubDeploymentRecord? latest = await RefreshDeploymentForIdAsync(deploymentId);
                    if (latest != null && latest.IsActive)
                    {
                        currentBase = latest.Revision;
                        hadExisting = true;
                        revisionText.Text = FormatRevisionLine(currentBase, hadExisting);
                    }
                    errorText.Text = L("cg_deploy_err_conflict");
                    _ = RefreshDeployContextAsync();
                }
                else
                {
                    errorText.Text = MapDeployError(failure.Code);
                }
                errorText.Visibility = Visibility.Visible;
            }
            catch
            {
                args.Cancel = true;
                errorText.Text = L("cg_deploy_error_generic");
                errorText.Visibility = Visibility.Visible;
            }
            finally
            {
                dialog.IsPrimaryButtonEnabled = true;
                deferral.Complete();
                submitting = false;
            }
        };
        await dialog.ShowAsync();
    }

    private static TextBlock FieldLabel(string key) => new()
    {
        Text = L(key),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
    };

    private static string FormatRevisionLine(long baseRevision, bool hasExisting)
    {
        if (!hasExisting) return L("cg_deploy_new_revision_fmt");
        long next = baseRevision >= long.MaxValue ? long.MaxValue : baseRevision + 1;
        return string.Format(CultureInfo.CurrentCulture, L("cg_deploy_update_revision_fmt"), next, baseRevision);
    }

    private async Task RefreshAfterDeployAsync()
    {
        _nextPoll = DateTimeOffset.MinValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (!_loaded) return;
            if (!_refreshing)
            {
                await RefreshAsync(force: true);
                return;
            }
            await Task.Delay(40);
        }
    }

    private async Task<HubDeploymentRecord?> RefreshDeploymentForIdAsync(string deploymentId)
    {
        if (!ApprovedDeploymentComposer.IsValidDeploymentId(deploymentId)) return null;
        Task<HubControlResult<IReadOnlyList<HubDeploymentRecord>>> listTask = _deployHub.ListDeploymentsAsync();
        Task<HubControlResult<HubDeploymentRecord>> getTask = _deployHub.GetDeploymentAsync(deploymentId);
        try { await Task.WhenAll(listTask, getTask); } catch { }
        if (listTask.IsCompletedSuccessfully && listTask.Result.Ok && listTask.Result.Value != null)
            _activeDeployments = listTask.Result.Value;
        HubDeploymentRecord? found = null;
        if (getTask.IsCompletedSuccessfully && getTask.Result.Ok && getTask.Result.Value != null)
        {
            found = getTask.Result.Value;
            _activeDeployments = MergeActiveDeployment(_activeDeployments, found);
        }
        return found ?? FindActiveDeployment(_activeDeployments, deploymentId);
    }

    private static HubDeploymentRecord? FindActiveDeployment(
        IReadOnlyList<HubDeploymentRecord> records, string deploymentId)
    {
        foreach (HubDeploymentRecord record in records)
        {
            if (record.IsActive && string.Equals(record.DeploymentId, deploymentId, StringComparison.Ordinal))
                return record;
        }
        return null;
    }

    private static IReadOnlyList<HubDeploymentRecord> MergeActiveDeployment(
        IReadOnlyList<HubDeploymentRecord> current, HubDeploymentRecord record)
    {
        var merged = new List<HubDeploymentRecord>(current.Count + 1);
        foreach (HubDeploymentRecord item in current)
        {
            if (string.Equals(item.DeploymentId, record.DeploymentId, StringComparison.Ordinal)) continue;
            merged.Add(item);
        }
        if (record.IsActive) merged.Add(record);
        merged.Sort((a, b) =>
        {
            int order = a.Blueprint.Provider.Order.CompareTo(b.Blueprint.Provider.Order);
            if (order != 0) return order;
            int id = string.CompareOrdinal(a.Blueprint.Provider.Id, b.Blueprint.Provider.Id);
            if (id != 0) return id;
            return string.CompareOrdinal(a.DeploymentId, b.DeploymentId);
        });
        return merged.AsReadOnly();
    }

    private static ControlDraftRecord ToDraftRecord(ControlDraftPreviewItem item) => new()
    {
        Envelope = new ControlDraftEnvelope
        {
            DraftSchemaVersion = ControlGroupDraftStore.DraftSchemaVersion,
            Id = item.Id,
            Title = item.Title,
            Template = item.Template,
            Items = item.Items,
        },
        Status = item.Status,
        Validation = item.ValidationOk is bool ok ? new ControlDraftValidation { Ok = ok } : null,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    private void ShowDeployNotice(string text)
    {
        SaDeployStatusText.Text = text;
        SaDeployStatusText.Visibility = Visibility.Visible;
    }

    private static string MapComposeFailure(DeploymentComposeError? error) =>
        error == null ? L("cg_deploy_invalid_input") : MapDeployError(error.Code);

    private static string MapDeployError(string? code) => code switch
    {
        HubControlCodes.NoDiscovery or HubControlCodes.InvalidDiscovery or
            HubControlCodes.ManageUnavailable or HubControlCodes.ConnectFailed or
            HubControlCodes.Timeout or HubControlCodes.Disposed or
            HubControlCodes.Canceled => L("cg_deploy_unavailable"),
        HubControlCodes.RevisionConflict => L("cg_deploy_err_conflict"),
        HubControlCodes.DeploymentRetired => L("cg_deploy_err_retired"),
        HubControlCodes.ProviderDeploymentConflict => L("cg_deploy_err_provider_conflict"),
        HubControlCodes.Unauthorized or HubControlCodes.TokenRoleForbidden or
            "forbidden" => L("cg_deploy_err_unauthorized"),
        "invalid_provider_id" or "invalid_provider_title" or "invalid_order" or
            "invalid_approved_by" or "invalid_deployment_id" or "invalid_revision" or
            "invalid_request" =>
            L("cg_deploy_invalid_input"),
        "invalid_draft" or "draft_not_ready" or "draft_not_validated" or
            "draft_validation_failed" or "validation_failed" =>
            L("cg_deploy_err_draft"),
        "deployment_id_mismatch" or "unknown_field" or "missing_field" or "invalid_type" or
            "invalid_id" or "invalid_timestamp" or "invalid_text" or "text_too_long" or
            "invalid_number" or "too_many_groups" or "duplicate_id" or "unknown_template" or
            "unknown_primitive" or "provider_limit" or "deployment_limit" or
            "payload_too_large" or "frame_too_large" or "invalid_json" or "duplicate_key" or
            "non_finite_number" or "too_deep" or "invalid_version" or "invalid_enum" or
            "unknown_slot" or "missing_slot" or "invalid_kind" or "invalid_glyph" or
            "invalid_spacer" or "not_quantized" or "value_out_of_range" =>
            L("cg_deploy_err_validation"),
        _ => L("cg_deploy_error_generic"),
    };
}
