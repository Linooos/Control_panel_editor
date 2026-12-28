using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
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
        Run("loc.v4_edge_draft_copy_bilingual", TestLocDraftKeys);
        Run("live.view_model_templates_primitives_spacer_pending", TestLiveViewModel);
        Run("live.fail_closed_and_legacy_fallback_selection", TestLiveFailClosedAndSelection);
        Run("live.boundaries_all_bad_duplicates_props_pending", TestLiveBoundaries);
        Run("live.source_readonly_and_render_contract", TestLiveSourceContracts);
        Run("live.source_theme_readability_and_tile_bounds", TestLiveThemeAndReadability);
        Run("live.source_theme_runtime_refresh_and_no_brush_cache", TestThemeRuntimeRefresh);
        Run("live.source_no_write_device_process_network_calls", TestSourceSafety);
        Run("live.source_ui_copy_audit_and_about_blank", TestUiCopyAndAbout);
        Run("draft.loader_spacer_blank_and_other_primitives", TestDraftLoaderAndModel);
        Run("draft.source_spacer_no_placeholder", TestDraftSourceContract);
        Run("draft.loader_fail_closed_states_and_corruption", TestDraftFailClosedStates);
        Run("draft.loader_permission_denied_fail_closed", TestDraftPermissionDenied);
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

    private static void TestLocDraftKeys()
    {
        var pairs = new (string Key, string Zh, string En)[]
        {
            ("cg_preview_note", "仅预览，不会更改你的设备。当前为外观示意，不代表最终原生效果。",
                "Preview only — it will not change your devices. This is an illustrative appearance, not the final native look."),
            ("cg_drafts_title", "待审草稿（仅预览）", "Review drafts (preview only)"),
            ("cg_drafts_note", "草稿仅预览，不会安装或运行。", "Drafts are preview only — they are not installed or run."),
            ("cg_loading_title", "正在加载控件…", "Loading controls…"),
            ("cg_loading_detail", "正在连接本机控件服务。", "Connecting to the local control service."),
            ("cg_empty_title", "还没有控件", "No controls yet"),
            ("cg_empty_detail", "连接 Agent 后，可以在这里查看控件。", "Connect an Agent to view controls here."),
            ("cg_error_title", "暂时无法加载控件", "Controls are unavailable"),
            ("cg_error_detail", "请确认控件服务正在运行，然后重试。", "Make sure the control service is running, then retry."),
            ("cg_drafts_loading", "正在读取待审草稿…", "Loading review drafts…"),
            ("cg_drafts_empty", "暂无待审草稿", "No review drafts yet"),
            ("cg_drafts_error", "暂时无法读取待审草稿，请稍后重试。", "Review drafts are unavailable right now. Try again later."),
            ("cg_draft_no_visible_items", "没有可预览的控件。", "Nothing to preview."),
            ("cg_unnamed", "未命名控件", "Unnamed control"),
            ("cg_group_empty", "暂无可用控件", "No controls available"),
            ("cg_online", "在线", "Online"),
            ("cg_offline", "离线", "Offline"),
            ("cg_truncated", "控件较多，部分内容未显示。", "Some controls are not shown because there are too many."),
        };
        foreach (var (key, zh, en) in pairs)
        {
            Loc.SetLanguage(Loc.ZhCn);
            string zhText = Loc.T(key);
            Check(zhText == zh, "zh copy mismatch for " + key + ": " + zhText);
            Check(zhText.Length > 0 && zhText != key, "zh copy nonempty for " + key);
            Loc.SetLanguage(Loc.EnUs);
            string enText = Loc.T(key);
            Check(enText == en, "en copy mismatch for " + key + ": " + enText);
            Check(enText.Length > 0 && enText != key, "en copy nonempty for " + key);
            Check(!enText.Any(c => c >= '\u4e00' && c <= '\u9fff'), "en copy has no CJK: " + key);
        }
        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_preview_note").Contains("Preview only", StringComparison.Ordinal), "preview-only English copy present");
        Check(Loc.T("cg_drafts_note").Contains("preview only", StringComparison.OrdinalIgnoreCase), "draft preview-only English copy present");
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

    private static void TestLiveBoundaries()
    {
        V4LiveSnapshotView nullView = V4LiveViewBuilder.Build(null);
        Check(!nullView.HasContent && nullView.Providers.Count == 0, "null snapshot -> empty view");
        V4LiveSnapshotView nullProviders = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Truncated = true,
            Providers = null!,
        });
        Check(!nullProviders.HasContent && nullProviders.Providers.Count == 0 && nullProviders.Truncated,
            "null provider list -> empty/truncated view");
        V4LiveSnapshotView noProviders = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = Array.Empty<V4ProviderView>(),
        });
        Check(!noProviders.HasContent && noProviders.Providers.Count == 0, "no providers -> empty view");

        // Missing provider title, offline state, empty groups and null entries.
        var unnamed = new V4ProviderView
        {
            Id = "unnamed", Title = null!, Order = 1, Online = false, Groups = null!,
        };
        V4LiveSnapshotView boundaryProviders = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = new V4ProviderView[] { null!, unnamed },
        });
        Check(boundaryProviders.Providers.Count == 1, "null provider skipped, unnamed kept");
        V4LiveProviderView keptUnnamed = boundaryProviders.Providers[0];
        Check(keptUnnamed.Title == "" && !keptUnnamed.Online && keptUnnamed.Groups.Count == 0,
            "missing title/offline/no groups preserved without crashing");

        var invalidTitleProviders = new List<V4ProviderView>
        {
            new()
            {
                Id = "bidi", Title = "bad\u202Etitle", Order = 1, Online = true,
                Groups = new[] { InfoRowGroup("g", "Good", "ok") },
            },
            new()
            {
                Id = "long", Title = new string('a', 65), Order = 2, Online = true,
                Groups = new[] { InfoRowGroup("g", "Good", "ok") },
            },
            new()
            {
                Id = "Bad Upper", Title = "Bad id", Order = 3, Online = true,
                Groups = new[] { InfoRowGroup("g", "Good", "ok") },
            },
        };
        V4LiveSnapshotView invalidProviders = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = invalidTitleProviders,
        });
        Check(!invalidProviders.HasContent && invalidProviders.Providers.Count == 0,
            "malformed provider id/title fails closed");

        // Duplicate provider ids: only the first is kept.
        var duplicateProviders = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = new[]
            {
                new V4ProviderView { Id = "same", Title = "First", Order = 1, Groups = Array.Empty<V4GroupView>() },
                new V4ProviderView { Id = "same", Title = "Second", Order = 2, Groups = Array.Empty<V4GroupView>() },
            },
        });
        Check(duplicateProviders.Providers.Count == 1 && duplicateProviders.Providers[0].Title == "First",
            "duplicate provider id skipped");

        // All groups bad: provider placeholder remains, but no invalid group data.
        var allBadProvider = new V4ProviderView
        {
            Id = "allbad", Title = "All bad", Order = 3, Online = true,
            Groups = new[]
            {
                SliderRowGroup("too_wide", "Too wide", 40, spacer: SpacerProps(480.01, false)),
                new V4GroupView
                {
                    Id = "unknown_layout", Title = "Unknown", Template = "v4.unknown_layout",
                    Items = new[] { Item("lead", "lead", "v4.icon", IconProps()) },
                },
            },
        };
        V4LiveSnapshotView allBadView = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Truncated = true,
            Providers = new[] { allBadProvider },
        });
        Check(allBadView.Truncated && allBadView.HasContent && allBadView.Providers.Count == 1,
            "all-bad provider preserved with truncated flag");
        Check(allBadView.Providers[0].Groups.Count == 0, "all bad groups are dropped");

        // Duplicate group id within one provider: first wins, second is dropped.
        V4LiveSnapshotView duplicateGroups = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = new[]
            {
                new V4ProviderView
                {
                    Id = "dupgroup", Title = "Dup group", Order = 1, Online = true,
                    Groups = new[]
                    {
                        InfoRowGroup("dup", "First", "ok"),
                        InfoRowGroup("dup", "Second", "nope"),
                    },
                },
            },
        });
        Check(duplicateGroups.Providers.Count == 1 && duplicateGroups.Providers[0].Groups.Count == 1 &&
              duplicateGroups.Providers[0].Groups[0].Title == "First",
            "duplicate group id skipped");

        // Duplicate item id, empty title, empty items and duplicate slot fail closed.
        var duplicateItemId = new V4GroupView
        {
            Id = "dupitem", Title = "Dup item", Template = V4LiveViewBuilder.TemplateSliderRow,
            Items = new[]
            {
                Item("dup", "lead", "v4.icon", IconProps()),
                Item("dup", "main", "v4.slider", SliderProps()),
            },
        };
        var emptyTitle = InfoRowGroup("empty_title", "", "text");
        var emptyItems = new V4GroupView
        {
            Id = "empty_items", Title = "Empty items", Template = V4LiveViewBuilder.TemplateInfoRow,
            Items = Array.Empty<V4ItemView>(),
        };
        V4LiveSnapshotView malformedGroups = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = new[]
            {
                new V4ProviderView
                {
                    Id = "malformed", Title = "Malformed", Order = 1, Online = true,
                    Groups = new[] { duplicateItemId, emptyTitle, emptyItems, InfoRowGroup("good", "Good", "ok") },
                },
            },
        });
        Check(malformedGroups.Providers.Count == 1 && malformedGroups.Providers[0].Groups.Count == 1 &&
              malformedGroups.Providers[0].Groups[0].Title == "Good",
            "duplicate item id, empty title and empty items fail closed");

        // Invalid props are rejected by the same validator as the wire parser.
        var invalidGroups = new List<V4GroupView>
        {
            ActionTileGroup("bad_button_checked", "Bad button checked", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Label = "Go", Variant = "accent", Checked = true })),
            ActionTileGroup("bad_button_required", "Bad button required", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Variant = "standard" })),
            ActionTileGroup("bad_button_variant", "Bad button variant", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Label = "Go", Variant = "loud" })),
            ActionTileGroup("bad_button_glyph", "Bad button glyph", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Glyph = "A" })),
            ActionTileGroup("bad_button_status", "Bad button status", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Label = "Go", Status = "weird" })),
            ActionTileGroup("bad_button_code", "Bad button code", Item("action", "action", "v4.button",
                new V4PropsView { Visible = true, Enabled = true, Label = "Go", ErrorCode = "BAD!" })),
            SliderRowGroup("bad_slider_quant", "Bad slider quant", 43),
            SliderRowGroup("bad_slider_nan", "Bad slider nan", double.NaN),
            SliderRowGroup("bad_slider_range", "Bad slider range", 101),
            SliderRowGroup("bad_spacer_wide", "Bad spacer wide", 40, spacer: SpacerProps(480.001, false)),
            SliderRowGroup("bad_spacer_negative", "Bad spacer negative", 40, spacer: SpacerProps(-1, false)),
            SliderRowGroup("bad_spacer_inf", "Bad spacer inf", 40, spacer: SpacerProps(double.PositiveInfinity, false)),
            new V4GroupView
            {
                Id = "bad_trailing_click", Title = "Bad trailing click", Template = V4LiveViewBuilder.TemplateSliderRow,
                Items = new[]
                {
                    Item("duty", "main", "v4.slider", SliderProps()),
                    Item("trail", "trail", "v4.slider_trailing_button",
                        new V4PropsView { Visible = true, Enabled = true, Mode = "click", Checked = true, Glyph = "\ue777" }),
                },
            },
            InfoRowGroupWith("bad_icon_extra", "Bad icon extra",
                Item("lead", "lead", "v4.icon",
                    new V4PropsView { Visible = true, Glyph = "\ue9ca", Label = "not allowed" })),
            InfoRowGroupWith("bad_text_typography", "Bad text typography",
                Item("text", "text", "v4.text", TextProps("x", "giant"))),
            InfoRowGroupWith("bad_text_long", "Bad text long",
                Item("text", "text", "v4.text", TextProps(new string('a', 513)))),
            InfoRowGroupWith("bad_maxlines", "Bad maxlines",
                Item("text", "text", "v4.text",
                    new V4PropsView { Visible = true, Text = "x", MaxLines = 4 })),
        };
        for (int i = 0; i < invalidGroups.Count; i++)
        {
            V4GroupView bad = invalidGroups[i];
            V4LiveSnapshotView built = V4LiveViewBuilder.Build(new V4SnapshotView
            {
                Providers = new[]
                {
                    new V4ProviderView
                    {
                        Id = "bad" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Title = "Bad", Order = 1, Online = true,
                        Groups = new[] { bad, InfoRowGroup("good_anchor", "Good anchor", "ok") },
                    },
                },
            });
            Check(built.Providers.Count == 1 && built.Providers[0].Groups.Count == 1 &&
                  built.Providers[0].Groups[0].Title == "Good anchor",
                "invalid props fail closed: " + bad.Id);
        }

        // Unknown / malformed pending is rejected without exposing pending internals.
        var badPendingGroups = new List<V4GroupView>
        {
            SliderRowGroup("pending_unknown", "Pending unknown", 40,
                sliderPending: new V4PendingView { OpId = "op:1", Type = "cancel", Deadline = 1 }),
            SliderRowGroup("pending_unquantized", "Pending unquantized", 40,
                sliderPending: CommitPending(43, "op:1")),
            SliderRowGroup("pending_bad_deadline", "Pending bad deadline", 40,
                sliderPending: new V4PendingView { OpId = "op:1", Type = "commit", DesiredValue = 45, Deadline = double.NaN }),
            SliderRowGroup("pending_bad_opid", "Pending bad opid", 40,
                sliderPending: CommitPending(45, "bad op")),
            new V4GroupView
            {
                Id = "pending_commit_state", Title = "Pending commit state",
                Template = V4LiveViewBuilder.TemplateSliderWithState,
                Items = new[]
                {
                    Item("duty", "main", "v4.slider", SliderProps()),
                    Item("state", "state", "v4.state_button",
                        new V4PropsView { Visible = true, Enabled = true, Label = "Boost" },
                        CommitPending(45, "op:1")),
                },
            },
            new V4GroupView
            {
                Id = "pending_mixed_fields", Title = "Pending mixed fields",
                Template = V4LiveViewBuilder.TemplateSliderRow,
                Items = new[]
                {
                    Item("duty", "main", "v4.slider", SliderProps(),
                        new V4PendingView
                        {
                            OpId = "op:1", Type = "commit", DesiredValue = 45,
                            DesiredToggle = true, Deadline = 1,
                        }),
                },
            },
            new V4GroupView
            {
                Id = "pending_trailing_click", Title = "Pending trailing click",
                Template = V4LiveViewBuilder.TemplateSliderRow,
                Items = new[]
                {
                    Item("duty", "main", "v4.slider", SliderProps()),
                    Item("trail", "trail", "v4.slider_trailing_button",
                        new V4PropsView { Visible = true, Enabled = true, Mode = "click", Glyph = "\ue777" },
                        TogglePending(true, "op:1")),
                },
            },
        };
        for (int i = 0; i < badPendingGroups.Count; i++)
        {
            V4GroupView bad = badPendingGroups[i];
            V4LiveSnapshotView built = V4LiveViewBuilder.Build(new V4SnapshotView
            {
                Providers = new[]
                {
                    new V4ProviderView
                    {
                        Id = "p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Title = "Pending", Order = 1, Online = true,
                        Groups = new[] { bad, InfoRowGroup("good_anchor", "Good anchor", "ok") },
                    },
                },
            });
            Check(built.Providers.Count == 1 && built.Providers[0].Groups.Count == 1,
                "malformed pending fail closed: " + bad.Id);
            Check(built.Providers[0].Groups[0].Items.All(it => !it.HasPending),
                "bad pending metadata never survives: " + bad.Id);
        }

        // Boundary-valid props remain accepted (480 width, grow, trailing click without checked).
        var boundaryProvider = new V4ProviderView
        {
            Id = "boundary", Title = "Boundary", Order = 4, Online = true,
            Groups = new[]
            {
                SliderRowGroup("wide480", "Wide 480", 40, spacer: SpacerProps(480, false)),
                new V4GroupView
                {
                    Id = "grow480", Title = "Grow 480", Template = V4LiveViewBuilder.TemplateSliderRow,
                    Items = new[]
                    {
                        Item("duty", "main", "v4.slider", SliderProps()),
                        Item("gap", "spacer", "v4.spacer", SpacerProps(480, true)),
                    },
                },
                new V4GroupView
                {
                    Id = "trail_click", Title = "Trail click", Template = V4LiveViewBuilder.TemplateSliderRow,
                    Items = new[]
                    {
                        Item("duty", "main", "v4.slider", SliderProps()),
                        Item("trail", "trail", "v4.slider_trailing_button",
                            new V4PropsView { Visible = true, Enabled = true, Mode = "click", Glyph = "\ue777" }),
                    },
                },
            },
        };
        V4LiveSnapshotView boundary = V4LiveViewBuilder.Build(new V4SnapshotView
        {
            Providers = new[] { boundaryProvider },
        });
        Check(boundary.Providers.Count == 1 && boundary.Providers[0].Groups.Count == 3,
            "boundary-valid props accepted");
        Check(boundary.Providers[0].Groups[0].Items.Single(i => i.Slot == "spacer").SpacerWidth == 480,
            "480-DIP spacer accepted by view model");
        Check(boundary.Providers[0].Groups[1].Items.Single(i => i.Slot == "spacer") is
              { SpacerGrow: true, SpacerWidth: 480 }, "grow + base width 480 accepted");
        Check(!boundary.Providers[0].Groups[2].Items.Single(i => i.Slot == "trail").AuthoritativeChecked,
            "trailing click has no optimistic checked value");
    }

    private static V4GroupView ActionTileGroup(string id, string title, V4ItemView action) => new()
    {
        Id = id, Title = title, Template = V4LiveViewBuilder.TemplateActionTile,
        Items = new[] { action },
    };

    private static V4GroupView InfoRowGroupWith(string id, string title, V4ItemView overridden)
    {
        var items = new List<V4ItemView>
        {
            Item("lead", "lead", "v4.icon", IconProps()),
            Item("detail", "text", "v4.text", TextProps("ok")),
        };
        items.RemoveAll(i => i.Slot == overridden.Slot);
        items.Add(overridden);
        return new V4GroupView
        {
            Id = id, Title = title, Template = V4LiveViewBuilder.TemplateInfoRow,
            Items = items,
        };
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
        Check(builder.Contains("ControlV4Validator.ValidateGroup", StringComparison.Ordinal),
            "builder re-runs authoritative schema validation over DTO props");
        Check(builder.Contains("seenProviderIds", StringComparison.Ordinal) &&
              builder.Contains("seenGroupIds", StringComparison.Ordinal),
            "builder rejects duplicate provider/group ids");
        Check(builder.Contains("OpIdRegex", StringComparison.Ordinal) &&
              builder.Contains("DesiredToggle is not null", StringComparison.Ordinal) &&
              builder.Contains("DesiredValue is not null", StringComparison.Ordinal),
            "builder rejects malformed/mixed pending payloads");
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
        Check(renderer.Contains("string.IsNullOrWhiteSpace(provider.Title) ? L(\"cg_unnamed\")", StringComparison.Ordinal),
            "missing provider title renders localized unnamed fallback");
        Check(renderer.Contains("string.IsNullOrWhiteSpace(group.Title) ? L(\"cg_unnamed\")", StringComparison.Ordinal),
            "missing group title renders localized unnamed fallback");
        Check(renderer.Contains("if (provider.Groups.Count == 0)", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_group_empty\")", StringComparison.Ordinal),
            "empty provider groups render localized empty fallback, not blank");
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

    private static void TestLiveThemeAndReadability()
    {
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        Check(!renderer.Contains("Microsoft.UI.Colors.", StringComparison.Ordinal),
            "renderer has no hard-coded color literals");
        Check(!renderer.Contains("new SolidColorBrush", StringComparison.Ordinal),
            "renderer leaves theme colors to resources/defaults, not bespoke brushes");
        Check(renderer.Contains("Application.Current.Resources.TryGetValue(key, out object value)", StringComparison.Ordinal) &&
              renderer.Contains("return null;", StringComparison.Ordinal),
            "renderer resolves theme resources and lets missing ones inherit defaults");
        Check(!Regex.IsMatch(renderer, @"ThemeBrush\(""[^""]+"",\s*"), "ThemeBrush has no hard-coded fallback argument");
        foreach (string key in new[]
                 {
                     "CardBackgroundFillColorDefaultBrush", "CardBackgroundFillColorSecondaryBrush",
                     "CardStrokeColorDefaultBrush", "TextFillColorPrimaryBrush",
                     "TextFillColorSecondaryBrush", "AccentFillColorDefaultBrush",
                     "AccentTextFillColorPrimaryBrush", "TextOnAccentFillColorPrimaryBrush",
                     "ControlFillColorDefaultBrush", "ControlStrokeColorDefaultBrush",
                     "SubtleFillColorSecondaryBrush", "SystemFillColorSuccessBrush",
                     "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush",
                 })
        {
            Check(renderer.Contains("\"" + key + "\"", StringComparison.Ordinal), "renderer uses theme key " + key);
        }

        Check(renderer.Contains("private const double TileCardWidth = 300;", StringComparison.Ordinal) &&
              renderer.Contains("private const double TileCardInnerWidth = 276;", StringComparison.Ordinal),
            "tile logical width constants documented");
        Check(renderer.Contains("card.Width = TileCardWidth;", StringComparison.Ordinal) &&
              renderer.Contains("card.MaxWidth = TileCardWidth;", StringComparison.Ordinal),
            "tile width is capped by MaxWidth without changing the 300-DIP roomy layout");
        Check(renderer.Contains("TextTrimming.CharacterEllipsis", StringComparison.Ordinal) &&
              renderer.Contains("block.MaxLines = lines;", StringComparison.Ordinal),
            "bounded multi-line text uses ellipsis when a max line count is supplied");
        Check(Regex.Matches(renderer, @"maxLines:\s*2").Count >= 2,
            "provider/group/tile titles are bounded to two lines");
        Check(renderer.Contains("maxLines: props.MaxLines", StringComparison.Ordinal),
            "v4.text maxLines is forwarded to the bounded text helper");
        Check(renderer.Contains("textMaxWidth: TileCardInnerWidth", StringComparison.Ordinal),
            "tile label is constrained to inner card width");
        Check(renderer.Contains("RowSpacerMaxWidth = 64", StringComparison.Ordinal) &&
              renderer.Contains("TileSpacerMaxWidth = 32", StringComparison.Ordinal),
            "large legal spacers are capped in rows/tiles to avoid horizontal clipping");
        Check(renderer.Contains("Math.Clamp(spacer.SpacerWidth, 0, 480)", StringComparison.Ordinal) &&
              renderer.Contains("if (double.IsFinite(maxWidth) && maxWidth >= 0 && width > maxWidth) width = maxWidth;",
                  StringComparison.Ordinal),
            "spacer render width is clamped and viewport-bounded");
        Check(renderer.Contains("textMaxWidth: grow ? 276 : 360", StringComparison.Ordinal),
            "grow info rows use a bounded text width at 640-DIP content width");
        Check(renderer.Contains("maxWidth: statusMaxWidth", StringComparison.Ordinal),
            "status text is bounded by its host column instead of overflowing tiles");

        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        Check(xaml.Contains("HorizontalScrollBarVisibility=\"Disabled\"", StringComparison.Ordinal) &&
              xaml.Contains("TextWrapping=\"Wrap\"", StringComparison.Ordinal),
            "page disables horizontal scrolling and wraps page copy");
        Check(!Regex.IsMatch(xaml, @"\bWidth=""[0-9]"), "page XAML has no fixed numeric widths");
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        Check(page.Contains("SaGroupsPanel", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderCard(provider)", StringComparison.Ordinal),
            "page hosts live cards in the stretchable vertical panel");
    }

    private static void TestThemeRuntimeRefresh()
    {
        string slider = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string sliderLoaded = ExtractMethodBody(slider, "private void OnLoaded(");
        string sliderUnloaded = ExtractMethodBody(slider, "private void OnUnloaded(");
        Check(sliderLoaded.Length > 0 &&
              sliderLoaded.Contains("ActualThemeChanged += OnActualThemeChanged;", StringComparison.Ordinal),
            "SliderAreaPage subscribes to ActualThemeChanged when loaded");
        Check(sliderUnloaded.Length > 0 &&
              sliderUnloaded.Contains("ActualThemeChanged -= OnActualThemeChanged;", StringComparison.Ordinal),
            "SliderAreaPage unsubscribes from ActualThemeChanged when unloaded");
        string sliderThemeChanged = ExtractMethodBody(slider, "private void OnActualThemeChanged(");
        Check(sliderThemeChanged.Contains("RefreshThemedContent()", StringComparison.Ordinal),
            "SliderAreaPage ActualThemeChanged forces a themed rebuild");
        string sliderRefresh = ExtractMethodBody(slider, "private void RefreshThemedContent()");
        Check(sliderRefresh.Contains("_renderedMode = null;", StringComparison.Ordinal) &&
              sliderRefresh.Contains("_renderedSignature = \"\";", StringComparison.Ordinal) &&
              sliderRefresh.Contains("RenderCurrentState()", StringComparison.Ordinal),
            "SliderAreaPage clears render dedupe state and rerenders current state");
        string sliderState = ExtractMethodBody(slider, "private void RenderCurrentState()");
        Check(sliderState.Contains("RenderCurrent()", StringComparison.Ordinal) &&
              sliderState.Contains("RenderDraftsState()", StringComparison.Ordinal) &&
              sliderState.Contains("_renderedTheme = ActualTheme;", StringComparison.Ordinal),
            "SliderAreaPage rebuilds live/legacy and draft cards from the new theme");
        string sliderEnsure = ExtractMethodBody(slider, "private void EnsureThemeFresh()");
        Check(sliderEnsure.Contains("_renderedTheme != ActualTheme", StringComparison.Ordinal) &&
              sliderEnsure.Contains("RefreshThemedContent()", StringComparison.Ordinal),
            "SliderAreaPage compares ActualTheme to catch a missed theme event");
        string sliderTick = ExtractMethodBody(slider, "private async void OnTick(");
        Check(sliderTick.Contains("EnsureThemeFresh();", StringComparison.Ordinal),
            "SliderAreaPage checks theme freshness on each poll tick");
        Check(!Regex.IsMatch(slider, @"static\s+(?:readonly\s+)?(?:Brush|SolidColorBrush)\??\s+\w+\s*[;=]"),
            "SliderAreaPage keeps no static Brush cache across rebuilds");

        string tiles = ReadSource("src/app-v3/Views/TilesPage.xaml.cs");
        Check(ExtractMethodBody(tiles, "private void TilesPage_Loaded(")
                  .Contains("ActualThemeChanged += TilesPage_ActualThemeChanged;", StringComparison.Ordinal) &&
              ExtractMethodBody(tiles, "private void TilesPage_Unloaded(")
                  .Contains("ActualThemeChanged -= TilesPage_ActualThemeChanged;", StringComparison.Ordinal),
            "TilesPage subscribes and unsubscribes ActualThemeChanged with its load lifecycle");
        Check(ExtractMethodBody(tiles, "private void TilesPage_ActualThemeChanged(")
                  .Contains("RenderTileList();", StringComparison.Ordinal),
            "TilesPage rebuilds explicit-brush tile cards when the theme changes");

        string overview = ReadSource("src/app-v3/Views/OverviewPage.xaml.cs");
        Check(ExtractMethodBody(overview, "private void OverviewPage_Loaded(")
                  .Contains("ActualThemeChanged += OverviewPage_ActualThemeChanged;", StringComparison.Ordinal) &&
              ExtractMethodBody(overview, "private void OverviewPage_Unloaded(")
                  .Contains("ActualThemeChanged -= OverviewPage_ActualThemeChanged;", StringComparison.Ordinal),
            "OverviewPage subscribes and unsubscribes ActualThemeChanged with its load lifecycle");
        string overviewThemeChanged = ExtractMethodBody(overview, "private void OverviewPage_ActualThemeChanged(");
        Check(overviewThemeChanged.Contains("RefreshStatus();", StringComparison.Ordinal) &&
              overviewThemeChanged.Contains("BuildPreview();", StringComparison.Ordinal),
            "OverviewPage refreshes status dot and preview brushes on theme change");
        Check(overview.Contains("SystemFillColorSuccessBrush", StringComparison.Ordinal) &&
              overview.Contains("SystemFillColorCautionBrush", StringComparison.Ordinal) &&
              !overview.Contains("Colors.LimeGreen", StringComparison.Ordinal) &&
              !overview.Contains("Colors.Orange", StringComparison.Ordinal),
            "OverviewPage status colors resolve from theme resources instead of fixed colors");

        string actions = ReadSource("src/app-v3/Views/CustomActionsPage.xaml.cs");
        Check(ExtractMethodBody(actions, "private void CustomActionsPage_Loaded(")
                  .Contains("ActualThemeChanged += CustomActionsPage_ActualThemeChanged;", StringComparison.Ordinal) &&
              ExtractMethodBody(actions, "private void CustomActionsPage_Unloaded(")
                  .Contains("ActualThemeChanged -= CustomActionsPage_ActualThemeChanged;", StringComparison.Ordinal),
            "CustomActionsPage subscribes and unsubscribes ActualThemeChanged with its load lifecycle");
        Check(ExtractMethodBody(actions, "private void CustomActionsPage_ActualThemeChanged(")
                  .Contains("Populate();", StringComparison.Ordinal),
            "CustomActionsPage rebuilds cards and theme-specific icons on theme change");

        foreach (string file in new[]
                 {
                     "src/app-v3/Views/SettingsPage.xaml.cs",
                     "src/app-v3/Views/McpPage.xaml.cs",
                 })
        {
            string src = ReadSource(file);
            Check(!Regex.IsMatch(src, @"\.(?:Foreground|Background|BorderBrush|Fill)\s*=") &&
                  !src.Contains("ThemeBrush(", StringComparison.Ordinal),
                file + " has no code-behind theme brush snapshots; XAML ThemeResource refreshes itself");
        }

        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        Check(!Regex.IsMatch(renderer, @"static\s+(?:readonly\s+)?(?:Brush|SolidColorBrush)\??\s+\w+\s*[;=]") &&
              !Regex.IsMatch(renderer, @"Dictionary\s*<[^>]*Brush"),
            "V4ReadOnlyRenderer keeps no static Brush cache");
        string themeBrush = ExtractMethodBody(renderer, "private static Brush? ThemeBrush(");
        Check(themeBrush.Contains("Application.Current.Resources.TryGetValue(key, out object value)", StringComparison.Ordinal) &&
              themeBrush.Contains("return brush;", StringComparison.Ordinal),
            "V4ReadOnlyRenderer resolves each themed Brush during each rebuild");

        string aboutXaml = ReadSource("src/app-v3/Views/AboutPage.xaml");
        string aboutCode = ReadSource("src/app-v3/Views/AboutPage.xaml.cs");
        Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal) &&
              !aboutCode.Contains("ActualTheme", StringComparison.Ordinal) &&
              !aboutCode.Contains("ThemeBrush", StringComparison.Ordinal),
            "AboutPage remains the empty theme-neutral root grid");
    }

    private static void TestSourceSafety()
    {
        string[] pureFiles =
        {
            "src/app-v3/Views/V4LiveViewBuilder.cs",
            "src/app-v3/Views/V4ReadOnlyRenderer.cs",
            "src/app-v3/Views/ControlDraftPreviewLoader.cs",
        };
        string[] forbiddenPure =
        {
            "HttpClient", "HttpRequestMessage", "HttpResponseMessage", "WebRequest", "WebClient",
            "WebSocket", "Socket", "TcpClient", "TcpListener", "UdpClient", "Process", "ProcessStartInfo",
            "System.Diagnostics", "Registry", "Windows.Devices", "HidDevice", "SerialPort", "NamedPipe",
            "DllImport", "LibraryImport", "extern ", "SendInput", "keybd_event", "mouse_event",
            "PostMessage", "SendMessage", "SetForegroundWindow", "Clipboard", "DeviceInformation",
            "File.Write", "File.Append", "File.Delete", "File.Move", "File.Copy",
            "Directory.CreateDirectory", "Directory.Delete", "Directory.Move",
            "CreateDraft", "UpdateDraft", "RequestReview", "ValidateDraft", "SetDraftAuthoringEnabled",
            "StateChanged", "Tapped +=", "Click +=", "PointerPressed +=", "ValueChanged +=",
        };
        foreach (string file in pureFiles)
        {
            string src = ReadSource(file);
            foreach (string forbidden in forbiddenPure)
            {
                Check(!src.Contains(forbidden, StringComparison.Ordinal),
                    file + " has no write/device/event/process/network call: " + forbidden);
            }
            Check(!src.Contains("+=", StringComparison.Ordinal), file + " has no event subscription");
        }

        string loader = ReadSource("src/app-v3/Views/ControlDraftPreviewLoader.cs");
        Check(loader.Contains("store.ListDrafts()", StringComparison.Ordinal) &&
              loader.Contains("store.ReadDraft(", StringComparison.Ordinal),
            "draft loader only uses read-only store APIs");
        Check(loader.Contains("File.GetAttributes(path)", StringComparison.Ordinal) &&
              loader.Contains("(attributes & FileAttributes.Directory) != 0", StringComparison.Ordinal) &&
              !loader.Contains("Directory.Exists(root)", StringComparison.Ordinal) &&
              !loader.Contains("Directory.Exists(draftsDir)", StringComparison.Ordinal),
            "loader probes existence strictly instead of swallowing permission failures");
        Check(loader.Contains("State = ControlDraftLoadState.Error", StringComparison.Ordinal) &&
              !loader.Contains("ex.Message", StringComparison.Ordinal) &&
              !loader.Contains("ex.ToString", StringComparison.Ordinal),
            "loader maps every failure to a generic error without exception text");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string[] forbiddenPage =
        {
            "HttpClient", "HttpRequestMessage", "WebRequest", "WebClient", "WebSocket", "Socket",
            "Process.", "ProcessStartInfo", "System.Diagnostics", "Registry", "Windows.Devices",
            "HidDevice", "SerialPort", "NamedPipe", "DllImport", "LibraryImport", "SendInput",
            "keybd_event", "mouse_event", "PostMessage", "SendMessage", "SetForegroundWindow",
            "Clipboard", "File.Write", "File.Append", "File.Delete", "File.Move", "File.Copy",
            "Directory.CreateDirectory", "Directory.Delete", "Directory.Move",
            "SetDraftAuthoringEnabled", "CreateDraft", "UpdateDraft", "RequestReview", "ValidateDraft",
            "HttpMethod.Post", "HttpMethod.Put", "HttpMethod.Patch", "HttpMethod.Delete",
            "PostAsync", "PutAsync", "PatchAsync", "DeleteAsync", "writeToken",
        };
        foreach (string forbidden in forbiddenPage)
        {
            Check(!page.Contains(forbidden, StringComparison.Ordinal),
                "page has no write/device/process/network call: " + forbidden);
        }
        Check(page.Contains("_v4Hub.FetchSnapshotAsync(ct)", StringComparison.Ordinal) &&
              page.Contains("_hub.FetchAsync(ct)", StringComparison.Ordinal),
            "page only invokes the two read-only snapshot fetches");
        Check(page.Contains("if (gen == _draftsGeneration) _draftsRefreshing = false;", StringComparison.Ordinal),
            "stale draft refresh generation cannot clear a newer page refresh guard");
        var subscriptions = Regex.Matches(page, @"\b(?:Loaded|Unloaded|_timer\.Tick|ActualThemeChanged)\s*\+=");
        Check(subscriptions.Count == 4 &&
              Regex.Matches(page, @"\+=").Count == 4,
            "page subscribes only to Loaded/Unloaded/timer.Tick/ActualThemeChanged (plus two XAML chrome clicks)");
        Check(!page.Contains("StateRev", StringComparison.Ordinal) &&
              !page.Contains("AckOpId", StringComparison.Ordinal) &&
              !page.Contains(".Seq", StringComparison.Ordinal) &&
              !page.Contains("ErrorCode", StringComparison.Ordinal),
            "page does not surface internal metadata");
        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        Check(Regex.Matches(xaml, "Click=\"").Count == 2, "XAML keeps only two chrome click handlers");

        string client = ReadSource("src/app-v3/Services/V4HubClient.cs");
        Check(client.Contains("HttpMethod.Get", StringComparison.Ordinal) &&
              !Regex.IsMatch(client, @"HttpMethod\.(Post|Put|Patch|Delete|Head|Options)"),
            "V4HubClient uses read-only GET only");
        Check(client.Contains("UseProxy = false", StringComparison.Ordinal) &&
              client.Contains("AllowAutoRedirect = false", StringComparison.Ordinal),
            "V4HubClient stays loopback/direct without redirects");
    }

    private static void TestUiCopyAndAbout()
    {
        string[] viewFiles =
        {
            "src/app-v3/Views/SliderAreaPage.xaml",
            "src/app-v3/Views/SliderAreaPage.xaml.cs",
            "src/app-v3/Views/V4LiveViewBuilder.cs",
            "src/app-v3/Views/V4ReadOnlyRenderer.cs",
            "src/app-v3/Views/ControlDraftPreviewLoader.cs",
            "src/app-v3/Views/AboutPage.xaml",
            "src/app-v3/Views/AboutPage.xaml.cs",
            "src/app-v3/Views/McpPage.xaml",
            "src/app-v3/Views/McpPage.xaml.cs",
        };
        foreach (string file in viewFiles)
        {
            string src = ReadSource(file);
            Check(!Regex.IsMatch(src, "[\u4e00-\u9fff]"), file + " contains no hard-coded CJK UI copy");
        }

        var literalAssignment = new Regex(
            @"\.(?:Text|Content|Title|Message|PrimaryButtonText|CloseButtonText|OnContent|OffContent)\s*=\s*""([^""]*)""",
            RegexOptions.CultureInvariant);
        string[] codeFiles =
        {
            "src/app-v3/Views/SliderAreaPage.xaml.cs", "src/app-v3/Views/V4LiveViewBuilder.cs",
            "src/app-v3/Views/V4ReadOnlyRenderer.cs", "src/app-v3/Views/ControlDraftPreviewLoader.cs",
            "src/app-v3/Views/McpPage.xaml.cs", "src/app-v3/Views/AboutPage.xaml.cs",
        };
        foreach (string file in codeFiles)
        {
            string src = ReadSource(file);
            foreach (Match m in literalAssignment.Matches(src))
            {
                Check(m.Groups[1].Value.Length == 0,
                    file + " has non-empty literal visible text: " + m.Value);
            }
        }

        var xamlLiteral = new Regex(
            @"\b(?:Text|Content|Title|Message|OnContent|OffContent)=""([^""]*)""",
            RegexOptions.CultureInvariant);
        foreach (string file in new[]
                 {
                     "src/app-v3/Views/SliderAreaPage.xaml", "src/app-v3/Views/McpPage.xaml",
                     "src/app-v3/Views/AboutPage.xaml",
                 })
        {
            foreach (Match m in xamlLiteral.Matches(ReadSource(file)))
            {
                string value = m.Groups[1].Value;
                Check(value.Length == 0 || value.StartsWith("{", StringComparison.Ordinal),
                    file + " has static literal visible text: " + m.Value);
            }
        }

        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        Check(!Regex.IsMatch(renderer, @"NewText\(\s*"""), "renderer never passes literal copy to NewText");
        var iconLiterals = new Regex(@"NewIcon\(\s*""([^""]*)""", RegexOptions.CultureInvariant);
        foreach (Match m in iconLiterals.Matches(renderer))
        {
            Check(Regex.IsMatch(m.Groups[1].Value, @"\A\\u[0-9A-Fa-f]{4}\z"),
                "renderer NewIcon literal is a theme glyph only: " + m.Value);
        }

        // Every explicit Loc key referenced by the audited pages/renderer must resolve in both languages.
        Loc.SetLanguage(Loc.EnUs);
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string file in new[]
                 {
                     "src/app-v3/Views/SliderAreaPage.xaml.cs", "src/app-v3/Views/V4ReadOnlyRenderer.cs",
                     "src/app-v3/Views/McpPage.xaml.cs",
                 })
        {
            foreach (Match m in Regex.Matches(ReadSource(file), "(?:\\bL|Loc\\.T)\\(\"([a-z0-9_]+)\"\\)"))
                keys.Add(m.Groups[1].Value);
        }
        Check(keys.Count >= 35, "audited views reference a substantial Loc key set");
        foreach (string key in keys)
        {
            string en = Loc.T(key);
            Check(en.Length > 0 && en != key && !Regex.IsMatch(en, "[\u4e00-\u9fff]"),
                "English Loc key resolves without CJK: " + key);
            Loc.SetLanguage(Loc.ZhCn);
            string zh = Loc.T(key);
            Check(zh.Length > 0 && zh != key, "Chinese Loc key resolves: " + key);
            Loc.SetLanguage(Loc.EnUs);
        }
        Loc.SetLanguage(Loc.ZhCn);

        // About page stays completely blank and carries no origin/license/attribution.
        string aboutXaml = ReadSource("src/app-v3/Views/AboutPage.xaml");
        string aboutCode = ReadSource("src/app-v3/Views/AboutPage.xaml.cs");
        string aboutXamlNoNamespaces = aboutXaml
            .Replace("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "", StringComparison.Ordinal)
            .Replace("http://schemas.microsoft.com/winfx/2006/xaml", "", StringComparison.Ordinal);
        foreach (string forbidden in new[]
                 {
                     "TextBlock", "Image", "Button", "Hyperlink", "WebView", "TextBox", "RichTextBlock",
                     "Text=", "Content=", "Source=", "NavigateUri", "http", "Copyright", "License", "©",
                 })
        {
            Check(!aboutXamlNoNamespaces.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "AboutPage.xaml stays blank (no " + forbidden + ")");
        }
        Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal) &&
              !aboutXamlNoNamespaces.Contains("<StackPanel", StringComparison.Ordinal),
            "AboutPage has only the empty root Grid");
        foreach (string forbidden in new[]
                 {
                     "Text =", "Content =", "Loc.", "L(", "http", "Copyright", "License", "©",
                     "GitHub", "Author", "Attribution",
                 })
        {
            Check(!aboutCode.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "AboutPage.xaml.cs stays blank (no " + forbidden + ")");
        }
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

        string renderDrafts = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(renderDrafts.Length > 0, "RenderDraftsState method found");
        Check(renderDrafts.Contains("L(\"cg_drafts_loading\")", StringComparison.Ordinal) &&
              renderDrafts.Contains("L(\"cg_drafts_empty\")", StringComparison.Ordinal) &&
              renderDrafts.Contains("L(\"cg_drafts_error\")", StringComparison.Ordinal),
            "draft loading/empty/error states use localized copy");
        Check(renderDrafts.Contains("SaDraftsPanel.Children.Clear();", StringComparison.Ordinal) &&
              renderDrafts.Contains("if (_draftState != ControlDraftLoadState.Loaded) return;", StringComparison.Ordinal),
            "non-loaded draft states clear previous cards before returning");
        Check(!renderDrafts.Contains("Exception", StringComparison.Ordinal) &&
              !renderDrafts.Contains(".Message", StringComparison.Ordinal) &&
              !renderDrafts.Contains("Path", StringComparison.Ordinal),
            "draft error UI carries no exception/path detail");

        string refreshDrafts = ExtractMethodBody(page, "private async Task RefreshDraftsAsync(bool force)");
        Check(refreshDrafts.Length > 0, "RefreshDraftsAsync method found");
        Check(refreshDrafts.Contains("_draftState = ControlDraftLoadState.Error;", StringComparison.Ordinal) &&
              refreshDrafts.Contains("_draftItems = Array.Empty<ControlDraftPreviewItem>();", StringComparison.Ordinal),
            "draft refresh failure resets to generic Error with no cards");
        Check(!refreshDrafts.Contains("result.Message", StringComparison.Ordinal) &&
              !refreshDrafts.Contains("ex.Message", StringComparison.Ordinal),
            "draft refresh does not surface loader/exception messages");
    }

    private static void TestDraftFailClosedStates()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "wcb-v4-draft-edge-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Existing layout but no drafts: Empty (fail closed, no error copy).
            string emptyRoot = Path.Combine(baseDir, "emptyroot");
            Directory.CreateDirectory(Path.Combine(emptyRoot, "drafts"));
            ControlDraftLoadResult empty = ControlDraftPreviewLoader.Load(null, emptyRoot);
            Check(empty.State == ControlDraftLoadState.Empty && empty.Drafts.Count == 0 &&
                  empty.Signature == "", "empty drafts dir -> Empty");

            // A regular file in place of the root is not a draft store -> Empty.
            string fileRoot = Path.Combine(baseDir, "fileroot");
            File.WriteAllText(fileRoot, "not a directory");
            ControlDraftLoadResult fileRootResult = ControlDraftPreviewLoader.Load(null, fileRoot);
            Check(fileRootResult.State == ControlDraftLoadState.Empty,
                "non-directory root -> Empty");

            ControlDraftLoadResult badRoot = ControlDraftPreviewLoader.Load(null, "");
            Check(badRoot.State == ControlDraftLoadState.Error && badRoot.Drafts.Count == 0,
                "blank root -> generic Error");

            // Only generic fields exist on the result; no path/message/detail channel.
            var resultProps = typeof(ControlDraftLoadResult).GetProperties()
                .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            Check(resultProps.SetEquals(new[] { "State", "Changed", "Signature", "Drafts" }),
                "loader result exposes no path/message/detail fields");

            // Partially corrupt store -> whole table Error, no healthy-card preview.
            string partialRoot = Path.Combine(baseDir, "partial");
            var partialStore = new ControlGroupDraftStore(partialRoot);
            partialStore.CreateDraft(DraftJson("healthy", "Healthy draft", 8, false, true));
            partialStore.CreateDraft(DraftJson("broken", "Broken draft", 12, false, true));
            RewriteEnvelopeAndMeta(partialRoot, "broken", "{ this is not json", updateHash: true);
            ControlDraftLoadResult partial = ControlDraftPreviewLoader.Load(null, partialRoot);
            Check(partial.State == ControlDraftLoadState.Error && partial.Changed &&
                  partial.Drafts.Count == 0 && partial.Signature == null,
                "partial corruption fails closed for the whole table");

            // All drafts corrupt.
            string allRoot = Path.Combine(baseDir, "allbad");
            var allStore = new ControlGroupDraftStore(allRoot);
            allStore.CreateDraft(DraftJson("first", "First", 8, false, true));
            allStore.CreateDraft(DraftJson("second", "Second", 12, false, true));
            File.Delete(Path.Combine(allRoot, "drafts", "first", "envelope.json"));
            RewriteEnvelopeAndMeta(allRoot, "second", "null", updateHash: true);
            ControlDraftLoadResult all = ControlDraftPreviewLoader.Load(null, allRoot);
            Check(all.State == ControlDraftLoadState.Error && all.Drafts.Count == 0 && all.Signature == null,
                "all corrupt drafts fail closed");

            // Bad JSON + matching meta hash must fail in schema validation (not just hash check).
            string badJsonRoot = Path.Combine(baseDir, "badjson");
            var badJsonStore = new ControlGroupDraftStore(badJsonRoot);
            badJsonStore.CreateDraft(DraftJson("draft", "Draft", 8, false, true));
            RewriteEnvelopeAndMeta(badJsonRoot, "draft", "{\"draftSchemaVersion\":1,", updateHash: true);
            ControlDraftLoadResult badJson = ControlDraftPreviewLoader.Load(null, badJsonRoot);
            Check(badJson.State == ControlDraftLoadState.Error, "bad JSON with matching hash -> Error");

            // Unknown fields (including provider/truncated) are rejected by the draft validator.
            foreach (string extraField in new[] { "provider", "truncated" })
            {
                string unknownRoot = Path.Combine(baseDir, "unknown-" + extraField);
                var unknownStore = new ControlGroupDraftStore(unknownRoot);
                unknownStore.CreateDraft(DraftJson("draft", "Draft", 8, false, true));
                string valid = File.ReadAllText(Path.Combine(unknownRoot, "drafts", "draft", "envelope.json"));
                JsonObject envelope = JsonNode.Parse(valid)!.AsObject();
                envelope[extraField] = extraField == "truncated" ? true : "unexpected-provider";
                RewriteEnvelopeAndMeta(unknownRoot, "draft", envelope.ToJsonString(), updateHash: true);
                ControlDraftLoadResult unknown = ControlDraftPreviewLoader.Load(null, unknownRoot);
                Check(unknown.State == ControlDraftLoadState.Error && unknown.Drafts.Count == 0,
                    "unknown envelope field fails closed: " + extraField);
            }

            // Oversized envelope (above the store's 64 KiB limit).
            string hugeRoot = Path.Combine(baseDir, "huge");
            var hugeStore = new ControlGroupDraftStore(hugeRoot);
            hugeStore.CreateDraft(DraftJson("draft", "Draft", 8, false, true));
            string hugeValid = File.ReadAllText(Path.Combine(hugeRoot, "drafts", "draft", "envelope.json"));
            int pad = ControlGroupDraftStore.MaxEnvelopeBytes + 32 - Encoding.UTF8.GetByteCount(hugeValid);
            string huge = hugeValid + new string(' ', Math.Max(1, pad));
            RewriteEnvelopeAndMeta(hugeRoot, "draft", huge, updateHash: true);
            ControlDraftLoadResult hugeResult = ControlDraftPreviewLoader.Load(null, hugeRoot);
            Check(hugeResult.State == ControlDraftLoadState.Error && hugeResult.Drafts.Count == 0,
                "oversized envelope fails closed");

            // Recovery: fixing the store clears the error on the next forced load.
            RewriteEnvelopeAndMeta(partialRoot, "broken", DraftJson("broken", "Broken draft", 12, false, true), updateHash: true);
            ControlDraftLoadResult recovered = ControlDraftPreviewLoader.Load(null, partialRoot);
            Check(recovered.State == ControlDraftLoadState.Loaded && recovered.Drafts.Count == 2,
                "healthy store recovers after corruption is fixed");
        }
        finally
        {
            try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
        }
    }

    private static void TestDraftPermissionDenied()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "wcb-v4-draft-acl-" + Guid.NewGuid().ToString("N"));
        string? sid = null;
        bool denied = false;
        try
        {
            string root = Path.Combine(baseDir, "root");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(DraftJson("draft", "Draft", 8, false, true));
            string draftsDir = Path.Combine(root, "drafts");
            sid = WindowsIdentity.GetCurrent().User?.Value;
            Check(!string.IsNullOrEmpty(sid), "current Windows SID available");
            RunIcacls(baseDir, draftsDir, "/deny", "*" + sid + ":(OI)(CI)(RX)");
            denied = true;

            ControlDraftLoadResult deniedResult = ControlDraftPreviewLoader.Load(null, root);
            Check(deniedResult.State == ControlDraftLoadState.Error &&
                  deniedResult.Drafts.Count == 0 && deniedResult.Signature == null,
                "permission-denied drafts directory -> generic Error (not Empty)");

            RunIcacls(baseDir, draftsDir, "/remove:d", "*" + sid);
            denied = false;
            ControlDraftLoadResult recovered = ControlDraftPreviewLoader.Load(null, root);
            Check(recovered.State == ControlDraftLoadState.Loaded && recovered.Drafts.Count == 1,
                "permission recovery reloads drafts");
        }
        finally
        {
            if (denied && sid != null)
            {
                try { RunIcacls(baseDir, Path.Combine(baseDir, "root", "drafts"), "/remove:d", "*" + sid); }
                catch { }
            }
            try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
        }
    }

    private static void RewriteEnvelopeAndMeta(string root, string id, string envelopeText, bool updateHash)
    {
        string dir = Path.Combine(root, "drafts", id);
        string envelopePath = Path.Combine(dir, "envelope.json");
        string metaPath = Path.Combine(dir, "meta.json");
        File.WriteAllText(envelopePath, envelopeText, new UTF8Encoding(false));
        if (!updateHash) return;
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(envelopePath))).ToLowerInvariant();
        JsonObject meta = JsonNode.Parse(File.ReadAllText(metaPath))!.AsObject();
        meta["baseSha256"] = hash;
        File.WriteAllText(metaPath, meta.ToJsonString(), new UTF8Encoding(false));
    }

    private static void RunIcacls(string baseDir, string path, string action, string trustee)
    {
        var psi = new ProcessStartInfo("icacls")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = baseDir,
        };
        psi.ArgumentList.Add(path);
        psi.ArgumentList.Add(action);
        psi.ArgumentList.Add(trustee);
        using Process process = Process.Start(psi) ?? throw new Exception("icacls did not start");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new Exception("icacls failed: " + stdout + " " + stderr);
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
