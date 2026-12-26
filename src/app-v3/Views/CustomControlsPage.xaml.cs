using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinControlBar.App.Controls;
using WinControlBar.App.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace WinControlBar.App.Views;

public sealed partial class CustomControlsPage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, TextBlock> _stateBlocks = new();
    private readonly Dictionary<string, TextBlock> _logBlocks = new();
    private bool _loaded, _busy;

    public CustomControlsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        _timer.Tick += (_, _) => RefreshRunning();
    }
    private static string L(string k) => Loc.T(k);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        App.Controls.StateChanged += OnServiceChanged;
        ApplyLanguage();
        SyncAll();
        _timer.Start();
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        _timer.Stop();
        App.Controls.StateChanged -= OnServiceChanged;
    }
    private void OnServiceChanged()
    {
        if (!_loaded) return;
        DispatcherQueue.TryEnqueue(SyncAll);
    }
    private void ApplyLanguage()
    {
        ControlsTitle.Text = L("controls_title");
        ControlsDesc.Text = L("controls_desc");
        ControlsWarningText.Text = L("controls_warning");
        ControlsElevatedBar.Title = L("controls_elevated_title");
        ControlsElevatedBar.Message = L("controls_elevated_msg");
        ControlsElevatedBar.IsOpen = App.Controls.IsElevated;
        RuntimeTitle.Text = L("controls_runtime_title");
        SelectRuntimeButton.Content = L("controls_select_runtime");
        DraftsTitle.Text = L("controls_drafts_title");
        DraftsEmpty.Text = L("controls_drafts_empty");
        InstalledTitle.Text = L("controls_installed_title");
        InstalledEmpty.Text = L("controls_installed_empty");
    }
    private void ShowError(string code)
    {
        ControlsErrorBar.Title = L("controls_error_title");
        ControlsErrorBar.Message = L("controls_error_prefix") + code;
        ControlsErrorBar.IsOpen = true;
    }

    private static Brush Res(string key)
    {
        try { return (Brush)Application.Current.Resources[key]; }
        catch { return new SolidColorBrush(Windows.UI.Color.FromArgb(20, 128, 128, 128)); }
    }
    private static TextBlock Txt(string text, bool dim = false, bool mono = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
        FontFamily = new FontFamily(mono ? "Consolas" : "Segoe UI Variable Text, Microsoft YaHei UI"),
        Foreground = dim ? Res("TextFillColorSecondaryBrush") : null
    };
    private static Border Card(UIElement child) => new()
    {
        Background = Res("CardBackgroundFillColorDefaultBrush"), BorderBrush = Res("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12),
        Child = child
    };

    private void SyncAll()
    {
        if (!_loaded) return;
        var rt = App.Controls.SelectedRuntime;
        RuntimeDetail.Text = rt == null ? L("controls_runtime_none") :
            rt.AbsolutePath + "\n" + rt.Version + "  ·  SHA-256 " + rt.Sha256;
        ControlsElevatedBar.IsOpen = App.Controls.IsElevated;
        DraftsPanel.Children.Clear();
        var drafts = App.Controls.Drafts();
        DraftsEmpty.Visibility = drafts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in drafts)
        {
            var sp = new StackPanel { Spacing = 6 };
            sp.Children.Add(Txt(d.Id + "  ·  r" + d.Revision + "  ·  " + d.State, false));
            sp.Children.Add(Txt(string.Join("\n", d.Files.Select(f => $"{f.Slot}: {f.Name}  {f.Size} B  sha256 {f.Sha256}")), true, true));
            sp.Children.Add(Txt("baseSha256 " + d.BaseSha256 + "\nvalidation " + (d.ValidationCode ?? "not_run") +
                                 " · syntaxCheck " + (d.SyntaxCheck ?? "not_run"), true, true));
            if (d.State == "ready_for_review")
            {
                var approve = new Button { Content = L("controls_approve"), Tag = (d.Id, d.BaseSha256), IsEnabled = !App.Controls.IsElevated && !_busy };
                approve.Click += Approve_Click;
                sp.Children.Add(approve);
            }
            DraftsPanel.Children.Add(Card(sp));
        }

        InstalledPanel.Children.Clear(); _stateBlocks.Clear(); _logBlocks.Clear();
        var installed = App.Controls.Installed();
        InstalledEmpty.Visibility = installed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var r in installed)
        {
            var sp = new StackPanel { Spacing = 6 };
            var p = App.Controls.GetProcess(r.Id);
            sp.Children.Add(Txt(r.Id + "  ·  r" + r.Revision + "  ·  " + (p == null ? L("controls_state_never_started") : L("controls_process_summary")), false));
            sp.Children.Add(Txt("runtime: " + r.Runtime.AbsolutePath + "  ·  " + r.Runtime.Version + "  ·  " + r.Runtime.Sha256 +
                                 "\nargv: " + string.Join(" ", r.Argv) + "\ncwd: " + r.Cwd +
                                 "\nlauncherSha256 " + r.LauncherSha256 + "\nsdkPayloadSha256 " + r.SdkPayloadSha256, true, true));
            sp.Children.Add(Txt(string.Join("\n", r.Files.Select(f => $"{f.Name}  {f.Size} B  sha256 {f.Sha256}")), true, true));
            var state = Txt("", false);
            sp.Children.Add(state); _stateBlocks[r.Id] = state;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var start = new Button { Content = L("controls_start"), Tag = r.Id, IsEnabled = !App.Controls.IsElevated && !_busy };
            start.Click += Start_Click;
            var stop = new Button { Content = L("controls_stop"), Tag = r.Id, IsEnabled = !_busy };
            stop.Click += Stop_Click;
            var uninstall = new Button { Content = L("controls_uninstall"), Tag = r.Id, IsEnabled = !_busy && p?.State is not (ManagedControlState.Running or ManagedControlState.Starting) };
            uninstall.Click += Uninstall_Click;
            buttons.Children.Add(start); buttons.Children.Add(stop); buttons.Children.Add(uninstall);
            sp.Children.Add(buttons);
            sp.Children.Add(Txt(L("controls_logs_untrusted"), true));
            var log = Txt("", true, true); _logBlocks[r.Id] = log; sp.Children.Add(log);
            InstalledPanel.Children.Add(Card(sp));
        }
        RefreshRunning();
    }

    private void RefreshRunning()
    {
        if (!_loaded) return;
        foreach (var id in _stateBlocks.Keys.ToArray())
        {
            var p = App.Controls.GetProcess(id);
            if (p == null)
            {
                var run = App.Controls.GetRun(id);
                _stateBlocks[id].Text = run == null ? L("controls_state_never_started") :
                    L("controls_process_live") + run.State + " · PID " + run.Pid +
                    (run.ExitCode is int rec ? " · exit " + rec : "") + (run.ErrorCode != null ? " · " + run.ErrorCode : "");
                continue;
            }
            _stateBlocks[id].Text = L("controls_process_live") + " " + p.State + " · PID " + p.Pid +
                                    (p.ExitCode is int ec ? " · exit " + ec : "");
            var lines = p.Log.Snapshot();
            _logBlocks[id].Text = lines.Count == 0 ? "—" : string.Join("\n", lines.TakeLast(40).Select(l => $"[{l.Stream}] {l.Text}"));
        }
    }

    private async void SelectRuntime_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        try
        {
            var picker = new FileOpenPicker { ViewMode = PickerViewMode.List, SuggestedStartLocation = PickerLocationId.ComputerFolder };
            picker.FileTypeFilter.Add(".exe");
            if (App.MainWindowInstance != null)
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindowInstance));
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            _busy = true; SelectRuntimeButton.IsEnabled = false;
            bool ok = await App.Controls.SelectRuntimeAsync(file.Path);
            if (!ok) ShowError(App.Controls.LastErrorCode ?? "runtime_probe_failed");
            else ControlsErrorBar.IsOpen = false;
        }
        finally { _busy = false; SelectRuntimeButton.IsEnabled = true; SyncAll(); }
    }

    private void Approve_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button btn || btn.Tag is not ValueTuple<string, string> tag) return;
        _busy = true;
        try
        {
            var rec = App.Controls.Approve(tag.Item1, tag.Item2, out var code);
            if (rec == null) ShowError(code); else ControlsErrorBar.IsOpen = false;
        }
        finally { _busy = false; SyncAll(); }
    }
    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string id }) return;
        _busy = true;
        try
        {
            var p = App.Controls.Start(id, out var code);
            if (p == null) ShowError(code); else ControlsErrorBar.IsOpen = false;
        }
        finally { _busy = false; RefreshRunning(); }
    }
    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string id }) return;
        _busy = true;
        try { await App.Controls.StopAsync(id); ControlsErrorBar.IsOpen = false; }
        finally { _busy = false; RefreshRunning(); }
    }
    private void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string id }) return;
        _busy = true;
        try
        {
            if (!App.Controls.Uninstall(id, out var code)) ShowError(code); else ControlsErrorBar.IsOpen = false;
        }
        finally { _busy = false; SyncAll(); }
    }
}
