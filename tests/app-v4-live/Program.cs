using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;
using WinControlBar.App.Views;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static string _root = "";

    private static int Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        _root = FindRepoRoot();
        Run("loc.v4_live_keys_bilingual", TestLocKeys);
        Run("live.view_model_templates_primitives_spacer_pending", TestLiveViewModel);
        Run("live.fail_closed_and_legacy_fallback_selection", TestLiveFailClosedAndSelection);
        Run("live.source_readonly_and_render_contract", TestLiveSourceContracts);
        Run("draft.loader_spacer_blank_and_other_primitives", TestDraftLoaderAndModel);
        Run("draft.source_spacer_no_placeholder", TestDraftSourceContract);
        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed, {_passed + _failed} total");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + ex.Message);
        }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
    }

    // ------------------------------------------------------------------ Loc
    private static void TestLocKeys()
    {
        Loc.SetLanguage(Loc.ZhCn);
        Check(Loc.T("cg_v4_pending") == "等待确认…", "zh pending marker");
        Check(Loc.T("cg_v4_busy") == "处理中…", "zh busy marker");
        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_v4_pending") == "Waiting for confirmation…", "en pending marker");
        Check(Loc.T("cg_v4_busy") == "Working…", "en busy marker");
        foreach (string key in new[] { "cg_v4_pending", "cg_v4_busy" })
        {
            string text = Loc.T(key);
            Check(text.Length > 0 && text != key, "en key resolved: " + key);
            Check(!text.Any(c => c >= '\u4e00' && c <= '\u9fff'), "en key has no CJK: " + key);
        }
        Loc.SetLanguage(Loc.ZhCn);
    }

    // ------------------------------------------------------------------ live view model
    private static void TestLiveViewModel()
    {
        V4LiveSnapshotView view = V4LiveViewBuilder.Build(BuildLiveSnapshot(40));
        Check(view.HasContent, "live view has content");
        Check(string.Join(",", view.Providers.Select(p => p.Title)) == "Empty,Alpha,Beta,Zeta",
            "provider order/title: " + string.Join(",", view.Providers.Select(p => p.Title)));
        Check(view.Providers[0].Groups.Count == 0, "provider with no groups is preserved as empty");
        V4LiveProviderView alpha = view.Providers[1];
        Check(alpha.Online && alpha.Order == 5 && alpha.Title == "Alpha", "alpha provider fields");
        Check(alpha.Groups.Count == 5, "alpha has five template groups");
        Check(alpha.Groups.Select(g => g.Template).SequenceEqual(new[]
        {
            V4LiveViewBuilder.TemplateSliderRow,
            V4LiveViewBuilder.TemplateSliderWithState,
            V4LiveViewBuilder.TemplateActionTile,
            V4LiveViewBuilder.TemplateSplitTile,
            V4LiveViewBuilder.TemplateInfoRow,
        }), "all five templates present in order");

        var seenKinds = alpha.Groups.SelectMany(g => g.Items).Select(i => i.Kind).ToHashSet(StringComparer.Ordinal);
        foreach (string kind in new[]
                 {
                     "v4.button", "v4.state_button", "v4.split_state_button", "v4.icon",
                     "v4.text", "v4.slider", "v4.slider_trailing_button", "v4.spacer",
                 })
        {
            Check(seenKinds.Contains(kind), "alpha covers primitive " + kind);
        }
        Check(seenKinds.Count == 8, "exactly eight primitive kinds");

        V4LiveGroupView sliderRow = alpha.Groups[0];
        V4LiveItemView duty = sliderRow.Items.Single(i => i.Slot == "main");
        Check(duty.HasPending && duty.Pending?.DesiredValue == 45, "slider pending commit captured");
        Check(duty.AuthoritativeSliderValue == 40 && duty.AuthoritativeSliderText == "40%",
            "slider authoritative value/unit is 40%");
        Check(!duty.AuthoritativeSliderText.Contains("45", StringComparison.Ordinal),
            "pending desired value never replaces authoritative slider text");

        V4LiveItemView trail = sliderRow.Items.Single(i => i.Slot == "trail");
        Check(trail.HasPending && trail.Pending?.DesiredToggle == true, "trailing pending toggle captured");
        Check(!trail.AuthoritativeChecked, "trailing checked remains authoritative false while pending true");
        V4LiveItemView fixedSpacer = sliderRow.Items.Single(i => i.Slot == "spacer");
        Check(fixedSpacer.IsSpacer && fixedSpacer.Visible && fixedSpacer.SpacerWidth == 24 && !fixedSpacer.SpacerGrow,
            "fixed spacer view");

        V4LiveGroupView withState = alpha.Groups[1];
        V4LiveItemView state = withState.Items.Single(i => i.Slot == "state");
        Check(state.HasPending && state.Pending?.DesiredToggle == true, "state pending toggle captured");
        Check(!state.AuthoritativeChecked, "state button checked remains authoritative false while pending true");
        V4LiveItemView growSpacer = withState.Items.Single(i => i.Slot == "spacer");
        Check(growSpacer.Visible && growSpacer.SpacerGrow && growSpacer.SpacerWidth == 0, "grow spacer view");

        V4LiveGroupView actionTile = alpha.Groups[2];
        V4LiveItemView actionSpacer = actionTile.Items.Single(i => i.Slot == "spacer");
        Check(actionSpacer.SpacerGrow && actionSpacer.SpacerWidth == 10, "grow spacer keeps base width");

        V4LiveGroupView splitTile = alpha.Groups[3];
        V4LiveItemView splitAction = splitTile.Items.Single(i => i.Slot == "action");
        Check(splitAction.AuthoritativeChecked, "split tile checked is authoritative true");

        V4LiveGroupView infoRow = alpha.Groups[4];
        Check(infoRow.Items.Any(i => i.Slot == "text" && i.Kind == "v4.text"), "info row text");
        Check(infoRow.Items.Any(i => i.Slot == "action" && i.Kind == "v4.button"), "info row action button");

        V4LiveProviderView beta = view.Providers[2];
        Check(!beta.Online, "offline provider state preserved");
        V4LiveProviderView zeta = view.Providers[3];
        V4LiveItemView hiddenSpacer = zeta.Groups[0].Items.Single(i => i.Slot == "spacer");
        Check(!hiddenSpacer.Visible && hiddenSpacer.SpacerWidth == 20 && !hiddenSpacer.SpacerGrow,
            "visible=false spacer keeps metadata but is not visible");

        string sig = V4LiveViewBuilder.ComputeSignature(view);
        Check(sig == V4LiveViewBuilder.ComputeSignature(V4LiveViewBuilder.Build(BuildLiveSnapshot(40))),
            "signature stable for identical view");
        Check(sig != V4LiveViewBuilder.ComputeSignature(V4LiveViewBuilder.Build(BuildLiveSnapshot(45))),
            "signature changes when authoritative value changes");
        Check(V4LiveViewBuilder.ComputeSignature(null) == "", "null signature empty");
    }

    private static void TestLiveFailClosedAndSelection()
    {
        var badGroups = new List<V4GroupView>
        {
            new()
            {
                Id = "unknown_template", Title = "Unknown", Template = "v4.custom_layout",
                Items = new[] { Item("lead", "lead", "v4.icon", IconProps()) },
            },
            new()
            {
                Id = "missing_main", Title = "Missing", Template = V4LiveViewBuilder.TemplateSliderRow,
                Items = new[] { Item("lead", "lead", "v4.icon", IconProps()) },
            },
            SliderRowGroup("bad_spacer", "Bad spacer", 40, spacer: SpacerProps(0, false)),
            new()
            {
                Id = "duplicate_slot", Title = "Duplicate", Template = V4LiveViewBuilder.TemplateSliderRow,
                Items = new[]
                {
                    Item("lead", "lead", "v4.icon", IconProps()),
                    Item("lead2", "lead", "v4.icon", IconProps()),
                    Item("duty", "main", "v4.slider", SliderProps()),
                },
            },
            new()
            {
                Id = "wrong_kind", Title = "Wrong kind", Template = V4LiveViewBuilder.TemplateInfoRow,
                Items = new[]
                {
                    Item("lead", "lead", "v4.icon", IconProps()),
                    Item("detail", "text", "v4.text", TextProps("x")),
                    Item("action", "action", "v4.slider", SliderProps()),
                },
            },
            SliderRowGroup("bad_pending", "Bad pending", 40, sliderPending: TogglePending(true, "op:bad")),
            new()
            {
                Id = "unknown_kind", Title = "Unknown kind", Template = V4LiveViewBuilder.TemplateActionTile,
                Items = new[] { Item("action", "action", "v4.slider", SliderProps()) },
            },
            InfoRowGroup("good", "Good", "Still visible"),
        };
        var provider = new V4ProviderView
        {
            Id = "bad", Title = "Bad Provider", Order = 2, Online = true,
            Groups = badGroups.AsReadOnly(),
        };
        V4LiveSnapshotView built = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            SchemaVersion = 4, Seq = 99, Truncated = true,
            Providers = new[] { provider },
        });
        Check(built.HasContent, "provider preserved even with bad groups");
        Check(built.Providers.Count == 1 && built.Providers[0].Groups.Count == 1,
            "invalid groups skipped, valid group kept");
        Check(built.Providers[0].Groups[0].Title == "Good", "only valid group remains");
        Check(built.Truncated, "truncated flag preserved");

        V4LiveSnapshotView none = V4LiveViewBuilder.Build(null);
        Check(!none.HasContent && none.Providers.Count == 0, "null snapshot yields empty view");

        Check(V4LiveViewBuilder.ChooseDisplay(true, true, true, true) == V4ControlGroupDisplay.Live,
            "live content wins over legacy");
        Check(V4LiveViewBuilder.ChooseDisplay(true, false, false, false) == V4ControlGroupDisplay.Live,
            "live content alone shows live");
        Check(V4LiveViewBuilder.ChooseDisplay(false, true, true, true) == V4ControlGroupDisplay.Legacy,
            "no live content falls back to legacy content");
        Check(V4LiveViewBuilder.ChooseDisplay(false, false, true, true) == V4ControlGroupDisplay.Legacy,
            "legacy content shows even without live snapshot");
        Check(V4LiveViewBuilder.ChooseDisplay(false, true, false, false) == V4ControlGroupDisplay.Empty,
            "empty live snapshot shows empty");
        Check(V4LiveViewBuilder.ChooseDisplay(false, false, false, true) == V4ControlGroupDisplay.Empty,
            "empty legacy snapshot shows empty");
        Check(V4LiveViewBuilder.ChooseDisplay(false, true, false, true) == V4ControlGroupDisplay.Empty,
            "both empty snapshots show empty");
        Check(V4LiveViewBuilder.ChooseDisplay(false, false, false, false) == V4ControlGroupDisplay.Error,
            "no snapshot at all shows error");
    }

    private static V4SnapshotView BuildLiveSnapshot(double dutyValue)
    {
        var alpha = new V4ProviderView
        {
            Id = "alpha", Title = "Alpha", Order = 5, Online = true,
            Groups = new[]
            {
                SliderRowGroup("fan", "Fan duty", dutyValue,
                    CommitPending(45, "op:commit-1"), TogglePending(true, "op:toggle-1")),
                new V4GroupView
                {
                    Id = "fanstate", Title = "Fan state", Template = V4LiveViewBuilder.TemplateSliderWithState,
                    Items = new[]
                    {
                        Item("lead", "lead", "v4.icon", IconProps()),
                        Item("main", "main", "v4.slider", SliderProps(60)),
                        Item("state", "state", "v4.state_button",
                            new V4PropsView
                            {
                                Visible = true, Enabled = true, Busy = false, Variant = "accent",
                                Label = "Boost", Glyph = "\ue945", Checked = false,
                            }, TogglePending(true, "op:toggle-2")),
                        Item("value", "value", "v4.text", TextProps("60%", "value")),
                        Item("gap", "spacer", "v4.spacer", SpacerProps(0, true)),
                    },
                },
                new V4GroupView
                {
                    Id = "action", Title = "Action", Template = V4LiveViewBuilder.TemplateActionTile,
                    Items = new[]
                    {
                        Item("action", "action", "v4.button",
                            new V4PropsView
                            {
                                Visible = true, Enabled = true, Label = "Reset", Glyph = "\ue777", Variant = "accent",
                            }),
                        Item("badge", "badge", "v4.icon", IconProps()),
                        Item("label", "label", "v4.text", TextProps("Action label", "caption")),
                        Item("gap", "spacer", "v4.spacer", SpacerProps(10, true)),
                    },
                },
                new V4GroupView
                {
                    Id = "split", Title = "Split tile", Template = V4LiveViewBuilder.TemplateSplitTile,
                    Items = new[]
                    {
                        Item("action", "action", "v4.split_state_button",
                            new V4PropsView
                            {
                                Visible = true, Enabled = true, Busy = false, Variant = "standard",
                                Label = "Wi-Fi", Glyph = "\ue777", Checked = true,
                                MoreGlyph = "\ue70f", MoreEnabled = true,
                            }),
                        Item("badge", "badge", "v4.icon", IconProps()),
                        Item("label", "label", "v4.text", TextProps("Tap chevron for more", "caption")),
                        Item("gap", "spacer", "v4.spacer", SpacerProps(12, false)),
                    },
                },
                InfoRowGroup("info", "All systems", "All systems ready"),
            },
        };
        var beta = new V4ProviderView
        {
            Id = "beta", Title = "Beta", Order = 5, Online = false,
            Groups = new[] { InfoRowGroup("beta_info", "Beta status", "Waiting for input") },
        };
        var empty = new V4ProviderView
        {
            Id = "empty", Title = "Empty", Order = 1, Online = true,
            Groups = Array.Empty<V4GroupView>(),
        };
        var zeta = new V4ProviderView
        {
            Id = "zeta", Title = "Zeta", Order = 20, Online = true,
            Groups = new[]
            {
                new V4GroupView
                {
                    Id = "hidden_gap", Title = "Hidden gap", Template = V4LiveViewBuilder.TemplateSliderRow,
                    Items = new[]
                    {
                        Item("duty", "main", "v4.slider", SliderProps(10, "")),
                        Item("gap", "spacer", "v4.spacer", SpacerProps(20, false, visible: false)),
                    },
                },
            },
        };
        return new V4SnapshotView
        {
            SchemaVersion = 4, Seq = 17, Truncated = false,
            Providers = new[] { zeta, beta, alpha, empty },
        };
    }

    private static V4GroupView SliderRowGroup(string id, string title, double value = 40,
        V4PendingView? sliderPending = null, V4PendingView? trailPending = null,
        V4PropsView? spacer = null)
    {
        string valueText = Math.Abs(value - Math.Round(value)) < 0.000001
            ? ((long)Math.Round(value)).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%"
            : value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%";
        return new V4GroupView
        {
            Id = id, Title = title, Template = V4LiveViewBuilder.TemplateSliderRow,
            Items = new[]
            {
                Item("lead", "lead", "v4.icon", IconProps()),
                Item("duty", "main", "v4.slider", SliderProps(value), sliderPending),
                Item("trail", "trail", "v4.slider_trailing_button", TrailingProps(false), trailPending),
                Item("value", "value", "v4.text", TextProps(valueText, "value")),
                Item("gap", "spacer", "v4.spacer", spacer ?? SpacerProps(24, false)),
            },
        };
    }

    private static V4GroupView InfoRowGroup(string id, string title, string text) => new()
    {
        Id = id, Title = title, Template = V4LiveViewBuilder.TemplateInfoRow,
        Items = new[]
        {
            Item("lead", "lead", "v4.icon", IconProps()),
            Item("detail", "text", "v4.text", TextProps(text)),
            Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Label = "Details", Variant = "subtle" }),
            Item("gap", "spacer", "v4.spacer", SpacerProps(0, true)),
        },
    };

    private static V4PropsView SliderProps(double value = 40, string unit = "%") => new()
    {
        Visible = true, Enabled = true, Busy = false, Min = 0, Max = 100, Step = 5,
        Value = value, Unit = unit, ShowValue = true, AutomationName = "Fan duty",
    };

    private static V4PropsView IconProps() => new()
    {
        Visible = true, Glyph = "\ue9ca", Size = "medium", Tone = "default",
    };

    private static V4PropsView TextProps(string text, string typography = "body") => new()
    {
        Visible = true, Text = text, Typography = typography, Tone = "default",
    };

    private static V4PropsView SpacerProps(double width = 0, bool grow = false, bool visible = true) => new()
    {
        Visible = visible, Width = width, Grow = grow,
    };

    private static V4PropsView TrailingProps(bool isChecked) => new()
    {
        Visible = true, Enabled = true, Mode = "toggle", Checked = isChecked, Glyph = "\ue777",
    };

    private static V4ItemView Item(string id, string slot, string kind, V4PropsView props,
        V4PendingView? pending = null) => new()
    {
        Id = id, Slot = slot, Kind = kind, StateRev = 1, Props = props, Pending = pending,
    };

    private static V4PendingView TogglePending(bool desired, string opId) => new()
    {
        OpId = opId, Type = "toggle", DesiredToggle = desired, Deadline = 1000.5,
    };

    private static V4PendingView CommitPending(double desired, string opId) => new()
    {
        OpId = opId, Type = "commit", DesiredValue = desired, Deadline = 1000.5,
    };

    // ------------------------------------------------------------------ live source assertions
    private static void TestLiveSourceContracts()
    {
        string client = ReadSource("src/app-v3/Services/V4HubClient.cs");
        Check(client.Contains("\"/v4/snapshot\"", StringComparison.Ordinal), "client polls /v4/snapshot");
        Check(client.Contains("HttpMethod.Get", StringComparison.Ordinal), "client uses GET only");
        Check(client.Contains("FetchSnapshotAsync", StringComparison.Ordinal), "client exposes snapshot fetch");
        foreach (string forbidden in new[]
                 {
                     "HttpMethod.Post", "HttpMethod.Put", "HttpMethod.Patch", "HttpMethod.Delete",
                     "PostAsync", "PutAsync", "PatchAsync", "DeleteAsync", "writeToken", "/v4/command",
                 })
        {
            Check(!client.Contains(forbidden, StringComparison.Ordinal), "client has no write path: " + forbidden);
        }

        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        Check(Regex.Matches(xaml, "Click=\"").Count == 2, "page XAML keeps only retry/draft refresh clicks");
        Check(xaml.Contains("Click=\"Retry_Click\"", StringComparison.Ordinal) &&
              xaml.Contains("Click=\"DraftsRefresh_Click\"", StringComparison.Ordinal),
            "page XAML click handlers are retry + draft refresh only");
        Check(Regex.Matches(xaml, "<Button\\b").Count == 2, "page XAML has only two chrome buttons");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        Check(page.Contains("V4HubClient _v4Hub = new();", StringComparison.Ordinal), "page owns V4HubClient");
        Check(page.Contains("_v4Hub.FetchSnapshotAsync(ct)", StringComparison.Ordinal), "page polls v4 snapshot");
        Check(page.Contains("V4LiveViewBuilder.Build(", StringComparison.Ordinal), "page builds safe live view");
        Check(page.Contains("V4LiveViewBuilder.ChooseDisplay(", StringComparison.Ordinal),
            "page uses v4/legacy priority decision");
        Check(page.Contains("V4ReadOnlyRenderer.BuildProviderCard(", StringComparison.Ordinal),
            "page renders live provider cards via static renderer");
        Check(page.Contains("CancellationTokenSource", StringComparison.Ordinal), "page uses cancellation token");
        Check(page.Contains("gen != _generation", StringComparison.Ordinal), "page guards stale generation");
        Check(page.Contains("_timer.Stop();", StringComparison.Ordinal), "page stops timer on leave");
        Check(page.Contains("OnUnloaded", StringComparison.Ordinal), "page reuses unload lifecycle");
        Check(page.Contains("_refreshing", StringComparison.Ordinal), "page has reentrancy guard");
        foreach (string forbidden in new[]
                 {
                     "HttpMethod.Post", "PostAsync", "PutAsync", "PatchAsync", "DeleteAsync",
                     "new HttpClient", "StateRev", "AckOpId", ".Seq", "ErrorCode", "_discoveryPath",
                 })
        {
            Check(!page.Contains(forbidden, StringComparison.Ordinal), "page has no internal/write token: " + forbidden);
        }
        Check(!Regex.IsMatch(page,
                @"\bnew\s+(Button|ToggleButton|SplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton)\b"),
            "page creates no interactive preview control");

        string builder = ReadSource("src/app-v3/Views/V4LiveViewBuilder.cs");
        foreach (string template in new[]
                 {
                     "\"v4.slider_row\"", "\"v4.slider_with_state\"", "\"v4.action_tile\"",
                     "\"v4.split_tile\"", "\"v4.info_row\"",
                 })
        {
            Check(builder.Contains(template, StringComparison.Ordinal), "builder template " + template);
        }
        foreach (string kind in new[]
                 {
                     "\"v4.button\"", "\"v4.state_button\"", "\"v4.split_state_button\"",
                     "\"v4.icon\"", "\"v4.text\"", "\"v4.slider\"",
                     "\"v4.slider_trailing_button\"", "\"v4.spacer\"",
                 })
        {
            Check(builder.Contains(kind, StringComparison.Ordinal), "builder kind " + kind);
        }
        Check(builder.Contains("ChooseDisplay", StringComparison.Ordinal), "builder holds fallback decision");
        Check(builder.Contains("AuthoritativeChecked", StringComparison.Ordinal) &&
              builder.Contains("AuthoritativeSliderText", StringComparison.Ordinal),
            "builder keeps authoritative state separate from pending");
        Check(!builder.Contains("JsonDocument.Parse", StringComparison.Ordinal) &&
              !builder.Contains("JsonSerializer.Deserialize", StringComparison.Ordinal),
            "builder does not parse raw props JSON itself");

        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        foreach (string kind in new[]
                 {
                     "\"v4.button\"", "\"v4.state_button\"", "\"v4.split_state_button\"",
                     "\"v4.icon\"", "\"v4.text\"", "\"v4.slider\"",
                     "\"v4.slider_trailing_button\"",
                 })
        {
            Check(renderer.Contains(kind, StringComparison.Ordinal), "renderer covers " + kind);
        }
        foreach (string template in new[]
                 {
                     "TemplateSliderRow", "TemplateSliderWithState", "TemplateActionTile",
                     "TemplateSplitTile", "TemplateInfoRow",
                 })
        {
            Check(renderer.Contains(template, StringComparison.Ordinal), "renderer covers template " + template);
        }
        Check(renderer.Contains("IsSpacer", StringComparison.Ordinal) &&
              renderer.Contains("SpacerGrow", StringComparison.Ordinal) &&
              renderer.Contains("SpacerWidth", StringComparison.Ordinal),
            "renderer handles spacer metadata");
        Check(!Regex.IsMatch(renderer,
                @"\bnew\s+(Button|ToggleButton|SplitButton|ToggleSplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton|RepeatButton|AppBarButton|CommandBar)\b"),
            "renderer creates no interactive control");
        Check(!Regex.IsMatch(renderer,
                @"\b(Click|Tapped|DoubleTapped|PointerPressed|PointerReleased|PointerEntered|PointerExited|Checked|Unchecked|Toggled|ValueChanged)\s*\+="),
            "renderer subscribes to no event");
        Check(!Regex.IsMatch(renderer, @"\bCommand\s*="), "renderer binds no command");
        foreach (string forbidden in new[]
                 {
                     "HttpClient", "HttpRequestMessage", "WebRequest", "WebSocket", "Process.Start",
                     "System.Diagnostics", "NamedPipe", "SerialPort", "SendAsync", "FetchSnapshotAsync",
                     "FetchAsync", "DeviceInformation", "HidDevice",
                 })
        {
            Check(!renderer.Contains(forbidden, StringComparison.Ordinal),
                "renderer has no network/device/process call: " + forbidden);
        }
        Check(renderer.Contains("IsHitTestVisible = false", StringComparison.Ordinal) &&
              renderer.Contains("IsTabStop = false", StringComparison.Ordinal),
            "renderer marks all preview elements non-hit-test/non-focus");
        Check(renderer.Contains("where T : UIElement", StringComparison.Ordinal),
            "renderer centralizes static UI factory");
        Check(renderer.Contains("item.Visible", StringComparison.Ordinal), "renderer checks visible=false");
        Check(!renderer.Contains("DesiredToggle", StringComparison.Ordinal) &&
              !renderer.Contains("DesiredValue", StringComparison.Ordinal),
            "renderer never consumes optimistic pending desired values");
        Check(renderer.Contains("AuthoritativeChecked", StringComparison.Ordinal) &&
              renderer.Contains("AuthoritativeSliderText", StringComparison.Ordinal) &&
              !renderer.Contains("Props.Checked", StringComparison.Ordinal),
            "renderer uses only authoritative checked/slider text");
        Check(renderer.Contains("cg_v4_pending", StringComparison.Ordinal) &&
              renderer.Contains("BuildStatusPill", StringComparison.Ordinal),
            "renderer shows static pending marker");
        Check(!renderer.Contains("StateRev", StringComparison.Ordinal) &&
              !renderer.Contains("AckOpId", StringComparison.Ordinal) &&
              !renderer.Contains(".Seq", StringComparison.Ordinal) &&
              !renderer.Contains("SchemaVersion", StringComparison.Ordinal) &&
              !renderer.Contains("ErrorCode", StringComparison.Ordinal) &&
              !renderer.Contains("item.Id", StringComparison.Ordinal),
            "renderer does not surface internal metadata");
        Check(renderer.Contains("GridUnitType.Star", StringComparison.Ordinal) &&
              renderer.Contains("MinWidth = width", StringComparison.Ordinal),
            "grow spacer uses Grid star / min width");
        Check(renderer.Contains("WrapPanel", StringComparison.Ordinal), "tile groups use WrapPanel");
        Check(renderer.Contains("CardBackgroundFillColorDefaultBrush", StringComparison.Ordinal) &&
              renderer.Contains("TextFillColorSecondaryBrush", StringComparison.Ordinal) &&
              renderer.Contains("AccentFillColorDefaultBrush", StringComparison.Ordinal),
            "renderer uses existing theme resources");
        Check(!renderer.Contains("Storyboard", StringComparison.Ordinal) &&
              !renderer.Contains("DoubleAnimation", StringComparison.Ordinal) &&
              !renderer.Contains("DispatcherTimer", StringComparison.Ordinal),
            "renderer has no animations/timers");
    }

    // ------------------------------------------------------------------ draft loader
    private static void TestDraftLoaderAndModel()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "wcb-v4-live-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            string missing = Path.Combine(baseDir, "missing");
            ControlDraftLoadResult empty = ControlDraftPreviewLoader.Load(null, missing);
            Check(empty.State == ControlDraftLoadState.Empty, "missing root -> empty");
            Check(!Directory.Exists(missing), "missing root not created");
            Check(empty.Signature == "", "missing root signature empty");

            string root = Path.Combine(baseDir, "root");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(DraftJson("fixed", "Fixed spacer", 18, false, true));
            store.CreateDraft(DraftJson("grow", "Grow spacer", 0, true, true));
            store.CreateDraft(DraftJson("hidden", "Hidden spacer", 14, false, false));

            ControlDraftLoadResult loaded = ControlDraftPreviewLoader.Load(null, root);
            Check(loaded.State == ControlDraftLoadState.Loaded && loaded.Changed, "drafts loaded");
            Check(loaded.Drafts.Count == 3, "three drafts loaded");

            ControlDraftPreviewItem fixedDraft = loaded.Drafts.Single(d => d.Id == "fixed");
            Check(fixedDraft.Items.Count == 2, "fixed draft has slider + spacer");
            var fixedNode = ControlDraftPreviewModel.Describe(fixedDraft.Items.Single(i => i.Kind == "v4.spacer"));
            Check(fixedNode.Kind == ControlDraftPreviewKind.Spacer && fixedNode.IsSpacer,
                "fixed draft item mapped to Spacer, not placeholder");
            Check(fixedNode.Visible && fixedNode.SpacerWidth == 18 && !fixedNode.SpacerGrow,
                "fixed spacer width/grow metadata");
            var sliderNode = ControlDraftPreviewModel.Describe(fixedDraft.Items.Single(i => i.Kind == "v4.slider"));
            Check(sliderNode.Kind == ControlDraftPreviewKind.Slider, "slider mapping unchanged");

            ControlDraftPreviewItem growDraft = loaded.Drafts.Single(d => d.Id == "grow");
            var growNode = ControlDraftPreviewModel.Describe(growDraft.Items.Single(i => i.Kind == "v4.spacer"));
            Check(growNode.Kind == ControlDraftPreviewKind.Spacer && growNode.Visible &&
                  growNode.SpacerGrow && growNode.SpacerWidth == 0, "grow spacer metadata");

            ControlDraftPreviewItem hiddenDraft = loaded.Drafts.Single(d => d.Id == "hidden");
            var hiddenNode = ControlDraftPreviewModel.Describe(hiddenDraft.Items.Single(i => i.Kind == "v4.spacer"));
            Check(hiddenNode.Kind == ControlDraftPreviewKind.Spacer && !hiddenNode.Visible,
                "visible=false draft spacer hidden");
            Check(ControlDraftPreviewModel.Describe(hiddenDraft.Items.Single(i => i.Kind == "v4.spacer")).SpacerWidth == 14,
                "hidden spacer still blank metadata");

            ControlDraftLoadResult unchanged = ControlDraftPreviewLoader.Load(loaded.Signature, root);
            Check(!unchanged.Changed && unchanged.State == ControlDraftLoadState.Loaded,
                "unchanged signature reuses loader state");

            var expected = new (string Kind, ControlDraftPreviewKind Expected)[]
            {
                ("v4.button", ControlDraftPreviewKind.Button),
                ("v4.state_button", ControlDraftPreviewKind.StateButton),
                ("v4.split_state_button", ControlDraftPreviewKind.SplitButton),
                ("v4.icon", ControlDraftPreviewKind.Icon),
                ("v4.text", ControlDraftPreviewKind.Text),
                ("v4.slider", ControlDraftPreviewKind.Slider),
                ("v4.slider_trailing_button", ControlDraftPreviewKind.TrailingButton),
                ("v4.spacer", ControlDraftPreviewKind.Spacer),
                ("v4.unknown", ControlDraftPreviewKind.Unsupported),
            };
            foreach (var (kind, wanted) in expected)
            {
                var node = ControlDraftPreviewModel.Describe(new ControlDraftItem
                {
                    Id = "item", Slot = "main", Kind = kind, Props = new ControlPropsV4(),
                });
                Check(node.Kind == wanted, "draft mapping for " + kind);
            }
        }
        finally
        {
            try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
        }
    }

    private static string DraftJson(string id, string title, double width, bool grow, bool visible) =>
        new JsonObject
        {
            ["draftSchemaVersion"] = 1,
            ["id"] = id,
            ["title"] = title,
            ["template"] = "v4.slider_row",
            ["items"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "duty", ["slot"] = "main", ["kind"] = "v4.slider",
                    ["props"] = new JsonObject
                    {
                        ["visible"] = true, ["enabled"] = true, ["busy"] = false,
                        ["min"] = 0, ["max"] = 100, ["step"] = 5, ["value"] = 40,
                        ["unit"] = "%", ["showValue"] = true,
                    },
                },
                new JsonObject
                {
                    ["id"] = "gap", ["slot"] = "spacer", ["kind"] = "v4.spacer",
                    ["props"] = new JsonObject
                    {
                        ["visible"] = visible, ["width"] = width, ["grow"] = grow,
                    },
                }),
        }.ToJsonString();

    private static void TestDraftSourceContract()
    {
        string loader = ReadSource("src/app-v3/Views/ControlDraftPreviewLoader.cs");
        Check(loader.Contains("\"v4.spacer\" => ControlDraftPreviewKind.Spacer", StringComparison.Ordinal),
            "loader model classifies spacer explicitly");
        Check(loader.Contains("SpacerGrow = props.EffectiveGrow", StringComparison.Ordinal),
            "loader model carries grow");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string buildItem = ExtractMethodBody(page, "private FrameworkElement? BuildDraftItem(");
        Check(buildItem.Length > 0, "BuildDraftItem method found");
        Check(buildItem.Contains("ControlDraftPreviewModel.Describe(item)", StringComparison.Ordinal),
            "draft item uses preview model");
        foreach (string call in new[]
                 {
                     "BuildDraftSlider(p)", "BuildDraftIcon(p)", "BuildDraftText(p)",
                     "BuildDraftButton(\"v4.button\", p)", "BuildDraftButton(\"v4.state_button\", p)",
                     "BuildDraftButton(\"v4.split_state_button\", p)", "BuildDraftTrailingButton(p)",
                 })
        {
            Check(buildItem.Contains(call, StringComparison.Ordinal), "other draft primitive kept: " + call);
        }
        Check(buildItem.Contains("case ControlDraftPreviewKind.Spacer: return BuildDraftSpacer(node);",
                StringComparison.Ordinal),
            "draft spacer dispatches to blank spacer builder");
        Check(buildItem.IndexOf("case ControlDraftPreviewKind.Spacer:", StringComparison.Ordinal) <
              buildItem.IndexOf("default:", StringComparison.Ordinal),
            "draft spacer is not routed through unsupported placeholder");

        string spacerBody = ExtractMethodBody(page, "private static FrameworkElement BuildDraftSpacer(");
        Check(spacerBody.Length > 0, "BuildDraftSpacer method found");
        Check(spacerBody.Contains("GridUnitType.Star", StringComparison.Ordinal),
            "draft grow spacer uses Grid star column");
        Check(spacerBody.Contains("Microsoft.UI.Colors.Transparent", StringComparison.Ordinal),
            "draft spacer is transparent");
        Check(spacerBody.Contains("IsHitTestVisible = false", StringComparison.Ordinal) &&
              spacerBody.Contains("IsTabStop = false", StringComparison.Ordinal),
            "draft spacer non-interactive");
        Check(!spacerBody.Contains("TextBlock", StringComparison.Ordinal) &&
              !spacerBody.Contains(".Text", StringComparison.Ordinal) &&
              !spacerBody.Contains("cg_draft_unsupported", StringComparison.Ordinal) &&
              !spacerBody.Contains("L(", StringComparison.Ordinal) &&
              !spacerBody.Contains("\"spacer\"", StringComparison.Ordinal),
            "draft spacer renders no placeholder text");
    }

    // ------------------------------------------------------------------ helpers
    private static string ReadSource(string relative)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Check(File.Exists(path), "source file exists: " + relative);
        return File.ReadAllText(path);
    }

    private static string ExtractMethodBody(string source, string signaturePrefix)
    {
        int start = source.IndexOf(signaturePrefix, StringComparison.Ordinal);
        if (start < 0) return "";
        int brace = source.IndexOf('{', start);
        if (brace < 0) return "";
        int depth = 0;
        for (int i = brace; i < source.Length; i++)
        {
            if (source[i] == '{') depth++;
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0) return source.Substring(brace, i - brace + 1);
            }
        }
        return "";
    }

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            try
            {
                DirectoryInfo? dir = new DirectoryInfo(Path.GetFullPath(start));
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "src", "app-v3", "WinControlBar.App.csproj")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
            }
            catch
            {
            }
        }
        throw new Exception("repository root not found");
    }
}
