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
        Run("loc.v4_preview_copy_and_template_keys_bilingual", TestLocPreviewCopy);
        Run("live.view_model_templates_primitives_spacer_pending", TestLiveViewModel);
        Run("live.fail_closed_and_legacy_fallback_selection", TestLiveFailClosedAndSelection);
        Run("live.boundaries_all_bad_duplicates_props_pending", TestLiveBoundaries);
        Run("preview.unified_live_draft_entry_model", TestUnifiedPreviewModel);
        Run("preview.five_template_layout_metadata_and_style", TestFiveTemplatePreviewContract);
        Run("preview.draft_shared_renderer_no_vertical_primitives", TestDraftSharedRendererContract);
        Run("preview.two_sections_card_layout_and_copy_hierarchy", TestTwoSectionsAndCardCopy);
        Run("live.source_readonly_and_render_contract", TestLiveSourceContracts);
        Run("live.source_theme_readability_and_preview_geometry", TestLiveThemeAndReadability);
        Run("live.source_theme_runtime_refresh_and_no_brush_cache", TestThemeRuntimeRefresh);
        Run("live.source_no_write_device_process_network_calls", TestSourceSafety);
        Run("live.source_ui_copy_audit_and_about_blank", TestUiCopyAndAbout);
        Run("draft.loader_spacer_blank_and_shared_mapping", TestDraftLoaderAndModel);
        Run("draft.source_unified_renderer_and_spacer", TestDraftSourceContract);
        Run("draft.loader_fail_closed_states_and_corruption", TestDraftFailClosedStates);
        Run("draft.loader_permission_denied_fail_closed", TestDraftPermissionDenied);
        Run("deployed.provider_groups_order_and_actions", TestDeployedProviderGroups);
        Run("lifecycle.thin_app_background_hub_contract", TestLifecycleThinAppContract);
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
            ("cg_section_preview", "预览", "Preview"),
            ("cg_section_deployed", "已部署", "Deployed"),
            ("cg_entry_id_fmt", "ID {0}", "ID {0}"),
            ("cg_provider_line_fmt", "{0} · {1}", "{0} · {1}"),
            ("cg_loading_title", "正在加载控件…", "Loading controls…"),
            ("cg_loading_detail", "正在连接本机控件服务。", "Connecting to the local control service."),
            ("cg_empty_title", "还没有控件", "No controls yet"),
            ("cg_empty_detail", "批准并部署后会显示在这里。", "Approved and deployed controls appear here."),
            ("cg_error_title", "暂时无法加载控件", "Controls are unavailable"),
            ("cg_error_detail", "请确认控件服务正在运行，然后重试。", "Make sure the control service is running, then retry."),
            ("cg_drafts_loading", "正在加载预览…", "Loading preview…"),
            ("cg_drafts_empty", "暂无草稿", "No drafts yet"),
            ("cg_drafts_error", "暂时无法读取草稿，请稍后重试。", "Drafts are unavailable right now. Try again later."),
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
        foreach (string removed in new[]
                 {
                     "cg_desc", "cg_preview_note", "cg_drafts_title", "cg_drafts_note",
                     "cg_draft_meta_fmt", "cg_draft_validation_fmt", "cg_entry_identity_fmt",
                 })
        {
            Loc.SetLanguage(Loc.ZhCn);
            Check(Loc.T(removed) == removed, "removed verbose preview key absent (zh): " + removed);
            Loc.SetLanguage(Loc.EnUs);
            Check(Loc.T(removed) == removed, "removed verbose preview key absent (en): " + removed);
        }
        Loc.SetLanguage(Loc.ZhCn);
    }

    private static void TestLocPreviewCopy()
    {
        var pairs = new (string Key, string Zh, string En)[]
        {
            ("cg_tpl_slider_row", "滑条行", "Slider row"),
            ("cg_tpl_slider_with_state", "滑条与状态", "Slider with state"),
            ("cg_tpl_action_tile", "操作磁贴", "Action tile"),
            ("cg_tpl_split_tile", "分裂磁贴", "Split tile"),
            ("cg_tpl_info_row", "信息行", "Info row"),
            ("cg_tpl_unknown", "未知模板", "Unknown template"),
            ("cg_unknown_id", "未知 ID", "Unknown ID"),
            ("cg_preview_unsupported", "不支持预览", "Preview unavailable"),
            ("cg_preview_no_controls", "无可用控件", "No controls available"),
            ("cg_manage_rollback_button", "回滚…", "Roll back…"),
            ("cg_manage_retire_button", "停用…", "Retire…"),
            ("cg_manage_rollback_title", "回滚", "Roll back"),
            ("cg_manage_rollback_choose", "选择要恢复的版本。", "Choose a revision to restore."),
            ("cg_manage_rollback_desc_fmt", "将创建第 {0} 版并恢复第 {1} 版布局。",
                "This will create revision {0} and restore the layout from revision {1}."),
            ("cg_manage_rollback_confirm", "回滚到此版本", "Roll back to this revision"),
            ("cg_manage_history_loading", "正在读取历史版本…", "Loading revisions…"),
            ("cg_manage_history_empty", "没有可回滚的历史版本。", "No earlier revisions are available."),
            ("cg_manage_history_error", "暂时无法读取历史版本。", "Revisions are unavailable right now."),
            ("cg_manage_history_item_fmt", "第 {0} 版 · {1}", "Revision {0} · {1}"),
            ("cg_manage_history_rollback_of_fmt", "回滚自第 {0} 版", "rolled back from revision {0}"),
            ("cg_manage_history_unknown_time", "时间未知", "Time unavailable"),
            ("cg_manage_retire_title", "停用部署", "Retire deployment"),
            ("cg_manage_retire_summary_fmt", "将停用：{0}（{1}）", "Retiring: {0} ({1})"),
            ("cg_manage_retire_provider_fmt", "Provider：{0}（{1}）", "Provider: {0} ({1})"),
            ("cg_manage_retire_body", "停用后，该控件会从 Control Center 和本页移除；不会删除 Provider 本身或草稿。",
                "After retiring, this control is removed from Control Center and this page. The Provider itself and your drafts are not deleted."),
            ("cg_manage_retire_confirm", "停用", "Retire"),
            ("cg_manage_retire_success_fmt", "已停用：{0}", "Retired: {0}"),
            ("cg_manage_rollback_success_fmt", "已回滚：{0} · 第 {1} 版", "Rolled back: {0} · revision {1}"),
            ("cg_manage_err_conflict", "部署状态已变化，已刷新，请确认后重试。",
                "The deployment changed and was refreshed. Review it and try again."),
            ("cg_manage_err_unavailable", "后台服务未运行或不支持管理。",
                "The background service is not running or management is unavailable."),
            ("cg_manage_err_unauthorized", "后台服务拒绝了管理凭据，请重启后台服务后重试。",
                "The background service rejected the management credential; restart it and try again."),
            ("cg_manage_err_retired", "该部署已停用。", "This deployment is already retired."),
            ("cg_manage_err_provider_conflict", "Provider 已被其他部署占用，无法回滚。",
                "This provider is already bound to another deployment, so it cannot be rolled back."),
            ("cg_manage_err_revision_missing", "该版本已不可用，请重新选择。",
                "That revision is no longer available. Choose another."),
            ("cg_manage_err_validation", "后台拒绝了该操作，请重试。",
                "The background service rejected the action. Try again."),
            ("cg_manage_err_generic", "操作失败，现有部署未改变。",
                "The action failed; existing deployments were not changed."),
        };
        foreach (var (key, zh, en) in pairs)
        {
            Loc.SetLanguage(Loc.ZhCn);
            Check(Loc.T(key) == zh, "zh preview copy mismatch for " + key + ": " + Loc.T(key));
            Loc.SetLanguage(Loc.EnUs);
            string actualEn = Loc.T(key);
            Check(actualEn == en, "en preview copy mismatch for " + key + ": " + actualEn);
            Check(actualEn.Length > 0 && actualEn != key, "en preview copy nonempty for " + key);
            Check(!actualEn.Any(c => (c >= '\u3400' && c <= '\u9fff') ||
                                     (c >= '\u3000' && c <= '\u303f') ||
                                     (c >= '\uff00' && c <= '\uffef')),
                "en preview copy has no CJK/fullwidth punctuation: " + key);
        }
        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_deploy_summary_fmt") == "Draft: {0} ({1})", "en deploy summary omits template detail");
        Check(Loc.T("cg_deploy_success_fmt") == "Deployed: {0} · revision {1}", "en short deploy success notice");
        string retireEn = Loc.T("cg_manage_retire_body");
        Check(retireEn.Contains("Control Center", StringComparison.Ordinal) &&
              retireEn.Contains("not deleted", StringComparison.OrdinalIgnoreCase) &&
              retireEn.Contains("Provider", StringComparison.Ordinal) &&
              retireEn.Contains("drafts", StringComparison.OrdinalIgnoreCase),
            "en retire copy explains removal and keeps provider/drafts");
        Check(Loc.T("cg_manage_rollback_desc_fmt").Contains("create revision {0}", StringComparison.Ordinal) &&
              Loc.T("cg_manage_rollback_desc_fmt").Contains("restore the layout", StringComparison.Ordinal),
            "en rollback copy states new revision and restored layout");
        Loc.SetLanguage(Loc.ZhCn);
        Check(Loc.T("cg_deploy_summary_fmt") == "草稿：{0}（{1}）", "zh deploy summary omits template detail");
        Check(Loc.T("cg_deploy_success_fmt") == "已部署：{0} · 第 {1} 版", "zh short deploy success notice");
        Check(Loc.T("cg_manage_retire_body").Contains("Control Center", StringComparison.Ordinal) &&
              Loc.T("cg_manage_retire_body").Contains("不会删除 Provider 本身或草稿", StringComparison.Ordinal),
            "zh retire copy explains removal and keeps provider/drafts");
        Check(Loc.T("cg_manage_rollback_desc_fmt").Contains("将创建第 {0} 版并恢复第 {1} 版布局", StringComparison.Ordinal),
            "zh rollback copy states new revision and restored layout");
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

        Check(alpha.Id == "alpha" && alpha.Groups[0].Id == "fan" && alpha.Groups[1].Id == "fanstate" &&
              alpha.Groups[2].Id == "action" && alpha.Groups[3].Id == "split" && alpha.Groups[4].Id == "info",
            "live view carries provider/group ids for the preview metadata head");

        IReadOnlyList<ControlPreviewEntry> entries = ControlPreviewBuilder.FromLive(view);
        Check(entries.Count == 7, "unified published entries cover every live group");
        Check(entries.All(e => e.Source == ControlPreviewSource.Published && e.Previewable), "live entries are published/previewable");
        ControlPreviewEntry fanEntry = entries.Single(e => e.ProviderId == "alpha" && e.GroupId == "fan");
        Check(fanEntry.ProviderTitle == "Alpha" && fanEntry.ProviderOnline && fanEntry.TemplateKind == ControlPreviewTemplateKind.SliderRow,
            "unified published entry provider/template fields");
        Check(fanEntry.Title == "Fan duty" && fanEntry.Template == V4LiveViewBuilder.TemplateSliderRow,
            "unified published entry group title/template");
        Check(fanEntry.Items.Count == 5 && fanEntry.Items.Any(i => i.HasPending), "unified published entry keeps validated items/pending");
        Check(entries.Any(e => e.TemplateKind == ControlPreviewTemplateKind.SliderWithState) &&
              entries.Any(e => e.TemplateKind == ControlPreviewTemplateKind.ActionTile) &&
              entries.Any(e => e.TemplateKind == ControlPreviewTemplateKind.SplitTile) &&
              entries.Any(e => e.TemplateKind == ControlPreviewTemplateKind.InfoRow),
            "unified published entries recognize all templates");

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

    // ------------------------------------------------------------------ unified preview model
    private static ControlDraftItem DItem(string id, string slot, string kind, ControlPropsV4 props) =>
        new() { Id = id, Slot = slot, Kind = kind, Props = props };

    private static ControlPropsV4 DSliderProps(double value = 40) => new()
    {
        Visible = true, Enabled = true, Busy = false, Min = 0, Max = 100, Step = 5,
        Value = value, Unit = "%", ShowValue = true, AutomationName = "Duty",
    };

    private static ControlPropsV4 DIconProps() => new()
    {
        Visible = true, Glyph = "\ue9ca", Size = "medium", Tone = "default",
    };

    private static ControlPropsV4 DTextProps(string text, string typography = "body") => new()
    {
        Visible = true, Text = text, Typography = typography, Tone = "default",
    };

    private static ControlPropsV4 DSpacerProps(double width, bool grow, bool visible = true) => new()
    {
        Visible = visible, Width = width, Grow = grow,
    };

    private static ControlDraftPreviewItem DraftPreview(string id, string title, string template,
        params ControlDraftItem[] items) => new()
    {
        Id = id, Title = title, Template = template,
        Status = ControlDraftStatus.Draft, ValidationOk = null, Items = items,
    };

    private static ControlDraftPreviewItem ValidSliderRowDraft(string id = "draft_row", string title = "Draft row",
        ControlPropsV4? spacer = null) => DraftPreview(id, title, V4LiveViewBuilder.TemplateSliderRow,
        DItem("lead", "lead", "v4.icon", DIconProps()),
        DItem("duty", "main", "v4.slider", DSliderProps()),
        DItem("trail", "trail", "v4.slider_trailing_button",
            new ControlPropsV4 { Visible = true, Enabled = true, Mode = "toggle", Checked = true, Glyph = "\ue777" }),
        DItem("value", "value", "v4.text", DTextProps("40%", "value")),
        DItem("gap", "spacer", "v4.spacer", spacer ?? DSpacerProps(24, false)));

    private static ControlDraftPreviewItem ValidSliderWithStateDraft(string id = "draft_state") =>
        DraftPreview(id, "Draft state", V4LiveViewBuilder.TemplateSliderWithState,
            DItem("duty", "main", "v4.slider", DSliderProps(60)),
            DItem("state", "state", "v4.state_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Variant = "accent",
                Label = "Boost", Glyph = "\ue945", Checked = false,
            }),
            DItem("value", "value", "v4.text", DTextProps("60%", "value")),
            DItem("gap", "spacer", "v4.spacer", DSpacerProps(0, true)));

    private static ControlDraftPreviewItem ValidActionTileDraft(string id = "draft_action") =>
        DraftPreview(id, "Draft action", V4LiveViewBuilder.TemplateActionTile,
            DItem("action", "action", "v4.button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Label = "Reset", Glyph = "\ue777", Variant = "accent",
            }),
            DItem("badge", "badge", "v4.icon", DIconProps()),
            DItem("label", "label", "v4.text", DTextProps("Action label", "caption")),
            DItem("gap", "spacer", "v4.spacer", DSpacerProps(10, true)));

    private static ControlDraftPreviewItem ValidSplitTileDraft(string id = "draft_split") =>
        DraftPreview(id, "Draft split", V4LiveViewBuilder.TemplateSplitTile,
            DItem("action", "action", "v4.split_state_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Variant = "standard",
                Label = "Wi-Fi", Glyph = "\ue777", Checked = true,
                MoreGlyph = "\ue70f", MoreEnabled = true,
            }),
            DItem("badge", "badge", "v4.icon", DIconProps()),
            DItem("label", "label", "v4.text", DTextProps("More options", "caption")),
            DItem("gap", "spacer", "v4.spacer", DSpacerProps(12, false)));

    private static ControlDraftPreviewItem ValidInfoRowDraft(string id = "draft_info") =>
        DraftPreview(id, "Draft info", V4LiveViewBuilder.TemplateInfoRow,
            DItem("lead", "lead", "v4.icon", DIconProps()),
            DItem("detail", "text", "v4.text", DTextProps("All systems ready")),
            DItem("action", "action", "v4.button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Label = "Details", Variant = "subtle",
            }),
            DItem("gap", "spacer", "v4.spacer", DSpacerProps(0, true)));

    private static void TestUnifiedPreviewModel()
    {
        Check(ControlPreviewTemplates.Classify("v4.slider_row") == ControlPreviewTemplateKind.SliderRow, "classify slider_row");
        Check(ControlPreviewTemplates.Classify("v4.slider_with_state") == ControlPreviewTemplateKind.SliderWithState, "classify slider_with_state");
        Check(ControlPreviewTemplates.Classify("v4.action_tile") == ControlPreviewTemplateKind.ActionTile, "classify action_tile");
        Check(ControlPreviewTemplates.Classify("v4.split_tile") == ControlPreviewTemplateKind.SplitTile, "classify split_tile");
        Check(ControlPreviewTemplates.Classify("v4.info_row") == ControlPreviewTemplateKind.InfoRow, "classify info_row");
        Check(ControlPreviewTemplates.Classify("v4.unknown") == ControlPreviewTemplateKind.Unsupported, "classify unknown");
        Check(ControlPreviewTemplates.Classify(null) == ControlPreviewTemplateKind.Unsupported &&
              ControlPreviewTemplates.Classify("") == ControlPreviewTemplateKind.Unsupported,
            "classify null/empty fail closed");
        Check(ControlPreviewTemplates.TemplateId(ControlPreviewTemplateKind.SliderRow) == "v4.slider_row" &&
              ControlPreviewTemplates.TemplateId(ControlPreviewTemplateKind.Unsupported) == "",
            "template id only for known templates");

        var names = new (ControlPreviewTemplateKind Kind, string Zh, string En)[]
        {
            (ControlPreviewTemplateKind.SliderRow, "滑条行", "Slider row"),
            (ControlPreviewTemplateKind.SliderWithState, "滑条与状态", "Slider with state"),
            (ControlPreviewTemplateKind.ActionTile, "操作磁贴", "Action tile"),
            (ControlPreviewTemplateKind.SplitTile, "分裂磁贴", "Split tile"),
            (ControlPreviewTemplateKind.InfoRow, "信息行", "Info row"),
            (ControlPreviewTemplateKind.Unsupported, "未知模板", "Unknown template"),
        };
        foreach (var (kind, zh, en) in names)
        {
            string key = ControlPreviewTemplates.LocalizationKey(kind);
            Loc.SetLanguage(Loc.ZhCn);
            Check(Loc.T(key) == zh, "zh localized template name: " + kind);
            Loc.SetLanguage(Loc.EnUs);
            Check(Loc.T(key) == en, "en localized template name: " + kind);
        }
        Loc.SetLanguage(Loc.ZhCn);

        // Published and draft entries share the exact same shape and fields.
        V4LiveSnapshotView live = V4LiveViewBuilder.Build(BuildLiveSnapshot(40));
        ControlPreviewEntry liveEntry = ControlPreviewBuilder.FromLive(live).Single(e => e.GroupId == "split");
        ControlPreviewEntry draftEntry = ControlPreviewBuilder.FromDraft(ValidSplitTileDraft());
        Check(liveEntry.Source == ControlPreviewSource.Published && draftEntry.Source == ControlPreviewSource.ReviewDraft,
            "unified entry source distinguishes published and draft");
        Check(liveEntry.ProviderTitle == "Alpha" && liveEntry.ProviderOnline && draftEntry.ProviderTitle == "",
            "provider metadata only on published entry");
        Check(draftEntry.DraftStatus == ControlDraftStatus.Draft && draftEntry.DraftValidationOk == null &&
              draftEntry.ProviderOnline && draftEntry.Previewable,
            "draft status/validation carried on shared entry");
        Check(liveEntry.TemplateKind == draftEntry.TemplateKind &&
              liveEntry.TemplateKind == ControlPreviewTemplateKind.SplitTile &&
              liveEntry.Template == draftEntry.Template,
            "live and draft split templates classify identically");
        Check(liveEntry.GroupId == "split" && draftEntry.GroupId == "draft_split" &&
              liveEntry.Title == "Split tile" && draftEntry.Title == "Draft split",
            "group id/title shared fields");
        Check(liveEntry.Items.Count == 4 && draftEntry.Items.Count == 4 &&
              draftEntry.Items.Single(i => i.Slot == "action").AuthoritativeChecked &&
              draftEntry.Items.Single(i => i.Slot == "action").Kind == "v4.split_state_button",
            "draft items mapped through the same authoritative item projection");

        // Five template drafts all map and remain previewable.
        ControlDraftPreviewItem[] validDrafts =
        {
            ValidSliderRowDraft(), ValidSliderWithStateDraft(), ValidActionTileDraft(),
            ValidSplitTileDraft(), ValidInfoRowDraft(),
        };
        IReadOnlyList<ControlPreviewEntry> draftEntries = ControlPreviewBuilder.FromDrafts(validDrafts);
        Check(draftEntries.Count == 5 && draftEntries.All(e => e.Source == ControlPreviewSource.ReviewDraft && e.Previewable),
            "five valid drafts map to previewable shared entries");
        Check(draftEntries.Select(e => e.TemplateKind).SequenceEqual(new[]
        {
            ControlPreviewTemplateKind.SliderRow, ControlPreviewTemplateKind.SliderWithState,
            ControlPreviewTemplateKind.ActionTile, ControlPreviewTemplateKind.SplitTile,
            ControlPreviewTemplateKind.InfoRow,
        }), "five draft templates recognized in order");
        Check(draftEntries[0].Items.Single(i => i.Slot == "main").AuthoritativeSliderValue == 40 &&
              draftEntries[0].Items.Single(i => i.Slot == "main").AuthoritativeSliderText == "40%",
            "draft slider authoritative value/unit mapped");
        Check(!draftEntries[1].Items.Single(i => i.Slot == "state").AuthoritativeChecked,
            "draft state checked false stays false");
        Check(draftEntries[3].Items.Single(i => i.Slot == "action").AuthoritativeChecked,
            "draft checked true stays authoritative true");
        ControlDraftPreviewItem busyDraft = DraftPreview("draft_busy", "Draft busy", V4LiveViewBuilder.TemplateSliderWithState,
            DItem("duty", "main", "v4.slider", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = true, Min = 0, Max = 100, Step = 5,
                Value = 60, Unit = "%", ShowValue = true,
            }),
            DItem("state", "state", "v4.state_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Variant = "accent",
                Label = "Boost", Glyph = "\ue945", Checked = false,
            }));
        ControlPreviewEntry busyEntry = ControlPreviewBuilder.FromDraft(busyDraft);
        V4LiveItemView busySlider = busyEntry.Items.Single(i => i.Slot == "main");
        Check(busyEntry.Previewable && busySlider.IsBusy && !busySlider.HasPending &&
              busySlider.AuthoritativeSliderValue == 60 &&
              ControlPreviewStyle.WaitingKey(busySlider.HasPending, busySlider.IsBusy) == "cg_v4_busy",
            "draft busy shows a static working marker and keeps authoritative value");

        // Spacer fixed/grow/hidden metadata is preserved on shared draft entries.
        ControlPreviewEntry fixedDraft = ControlPreviewBuilder.FromDraft(ValidSliderRowDraft("fixed", "Fixed", DSpacerProps(18, false)));
        ControlPreviewEntry growDraft = ControlPreviewBuilder.FromDraft(ValidSliderRowDraft("grow", "Grow", DSpacerProps(0, true)));
        ControlPreviewEntry hiddenDraft = ControlPreviewBuilder.FromDraft(ValidSliderRowDraft("hidden", "Hidden", DSpacerProps(14, false, visible: false)));
        V4LiveItemView fixedSpacerView = fixedDraft.Items.Single(i => i.Slot == "spacer");
        V4LiveItemView growSpacerView = growDraft.Items.Single(i => i.Slot == "spacer");
        V4LiveItemView hiddenSpacerView = hiddenDraft.Items.Single(i => i.Slot == "spacer");
        Check(fixedDraft.Previewable && fixedSpacerView.Visible && fixedSpacerView.IsSpacer &&
              fixedSpacerView.SpacerWidth == 18 && !fixedSpacerView.SpacerGrow, "draft fixed spacer mapped");
        Check(growDraft.Previewable && growSpacerView.Visible && growSpacerView.SpacerGrow &&
              growSpacerView.SpacerWidth == 0, "draft grow spacer mapped");
        Check(hiddenDraft.Previewable && !hiddenSpacerView.Visible && hiddenSpacerView.SpacerWidth == 14,
            "draft hidden spacer metadata mapped but not visible");

        // Pending/busy are static waiting markers; checked/value stay authoritative.
        ControlPreviewEntry liveFan = ControlPreviewBuilder.FromLive(live).Single(e => e.GroupId == "fan");
        V4LiveItemView liveMain = liveFan.Items.Single(i => i.Slot == "main");
        V4LiveItemView liveTrail = liveFan.Items.Single(i => i.Slot == "trail");
        Check(liveMain.HasPending && liveMain.AuthoritativeSliderValue == 40 &&
              ControlPreviewStyle.SliderRatio(0, 100, liveMain.AuthoritativeSliderValue!.Value) == 0.4,
            "pending slider ratio follows authoritative value only");
        Check(liveTrail.HasPending && !liveTrail.AuthoritativeChecked &&
              ControlPreviewStyle.ResolveTrailingTone(liveTrail.Props.Mode, liveTrail.AuthoritativeChecked) == ControlPreviewButtonTone.Subtle,
            "pending toggle trailing stays subtly unchecked");
        Check(ControlPreviewStyle.WaitingKey(liveMain.HasPending, liveMain.IsBusy) == "cg_v4_pending" &&
              ControlPreviewStyle.WaitingKey(false, true) == "cg_v4_busy" &&
              ControlPreviewStyle.WaitingKey(false, false) == "",
            "static waiting marker keys");
        Check(ControlPreviewStyle.ResolveButtonTone("accent", true, false) == ControlPreviewButtonTone.Accent &&
              ControlPreviewStyle.ResolveButtonTone("danger", false, false) == ControlPreviewButtonTone.Danger &&
              ControlPreviewStyle.ResolveButtonTone("standard", true, true) == ControlPreviewButtonTone.Checked &&
              ControlPreviewStyle.ResolveButtonTone("subtle", false, false) == ControlPreviewButtonTone.Subtle &&
              ControlPreviewStyle.ResolveButtonTone("standard", false, false) == ControlPreviewButtonTone.Standard,
            "button tone resolution follows variant/authoritative checked");

        // Invalid draft identity/template/props/validation fail closed with no partial items.
        Check(ControlPreviewBuilder.FromDraft(null).Previewable == false &&
              ControlPreviewBuilder.FromDraft(null).Items.Count == 0, "null draft fails closed");
        ControlDraftPreviewItem unknownTemplate = DraftPreview("bad_tpl", "Bad template", "v4.custom_layout",
            DItem("lead", "lead", "v4.icon", DIconProps()));
        ControlPreviewEntry unknownTplEntry = ControlPreviewBuilder.FromDraft(unknownTemplate);
        Check(!unknownTplEntry.Previewable && unknownTplEntry.TemplateKind == ControlPreviewTemplateKind.Unsupported &&
              unknownTplEntry.Template == "" && unknownTplEntry.Items.Count == 0,
            "unknown draft template fails closed without raw id");
        ControlDraftPreviewItem badProps = ValidSliderRowDraft("bad_props", "Bad props");
        IReadOnlyList<ControlDraftItem> badItems = badProps.Items.Select(i => i.Slot == "main"
            ? DItem(i.Id, i.Slot, i.Kind, DSliderProps(43))
            : i).ToList();
        ControlPreviewEntry badPropsEntry = ControlPreviewBuilder.FromDraft(new ControlDraftPreviewItem
        {
            Id = badProps.Id, Title = badProps.Title, Template = badProps.Template,
            Status = badProps.Status, ValidationOk = badProps.ValidationOk, Items = badItems,
        });
        Check(!badPropsEntry.Previewable && badPropsEntry.Items.Count == 0,
            "unquantized draft slider props fail closed");
        ControlPreviewEntry badSpacer = ControlPreviewBuilder.FromDraft(
            ValidSliderRowDraft("bad_spacer", "Bad spacer", DSpacerProps(481, false)));
        Check(!badSpacer.Previewable && badSpacer.Items.Count == 0, "out-of-range draft spacer fails closed");
        ControlPreviewEntry failedValidation = ControlPreviewBuilder.FromDraft(new ControlDraftPreviewItem
        {
            Id = "failed", Title = "Failed", Template = V4LiveViewBuilder.TemplateSliderRow,
            Status = ControlDraftStatus.Draft, ValidationOk = false, Items = ValidSliderRowDraft().Items,
        });
        Check(!failedValidation.Previewable && failedValidation.Items.Count == 0 &&
              failedValidation.DraftValidationOk == false,
            "recorded validation failure fails closed");
        ControlPreviewEntry badId = ControlPreviewBuilder.FromDraft(new ControlDraftPreviewItem
        {
            Id = "Bad Upper", Title = "Bad id", Template = V4LiveViewBuilder.TemplateSliderRow,
            Status = ControlDraftStatus.Draft, ValidationOk = true, Items = ValidSliderRowDraft().Items,
        });
        Check(!badId.Previewable && badId.GroupId == "" && badId.Items.Count == 0,
            "invalid draft id fails closed without showing raw id");
        ControlPreviewEntry badTitle = ControlPreviewBuilder.FromDraft(new ControlDraftPreviewItem
        {
            Id = "bad_title", Title = "bad\u202Etitle", Template = V4LiveViewBuilder.TemplateSliderRow,
            Status = ControlDraftStatus.Draft, ValidationOk = true, Items = ValidSliderRowDraft().Items,
        });
        Check(!badTitle.Previewable && badTitle.Title == "" && badTitle.Items.Count == 0,
            "invalid draft title fails closed without showing bidi text");

        // A valid envelope with every control hidden stays valid but has nothing visible.
        ControlDraftPreviewItem hiddenAll = DraftPreview("hidden_all", "Hidden all", V4LiveViewBuilder.TemplateInfoRow,
            DItem("lead", "lead", "v4.icon", new ControlPropsV4 { Visible = false, Glyph = "\ue9ca", Size = "medium", Tone = "default" }),
            DItem("detail", "text", "v4.text", new ControlPropsV4 { Visible = false, Text = "Hidden", Typography = "body", Tone = "default" }),
            DItem("action", "action", "v4.button", new ControlPropsV4 { Visible = false, Enabled = true, Label = "Details", Variant = "subtle" }),
            DItem("gap", "spacer", "v4.spacer", new ControlPropsV4 { Visible = true, Width = 0, Grow = true }));
        ControlPreviewEntry hiddenAllEntry = ControlPreviewBuilder.FromDraft(hiddenAll);
        Check(hiddenAllEntry.Previewable && !hiddenAllEntry.Group.HasVisibleControls,
            "valid draft with all controls hidden still previews as empty");

        IReadOnlyList<ControlPreviewEntry> mixed = ControlPreviewBuilder.FromDrafts(new[]
        {
            ValidInfoRowDraft("mixed_good"), unknownTemplate,
        });
        Check(mixed.Count == 2 && mixed[0].Previewable && !mixed[1].Previewable,
            "one bad draft never drops or contaminates another draft");
    }

    private static void TestFiveTemplatePreviewContract()
    {
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string model = ReadSource("src/app-v3/Views/ControlPreviewModel.cs");

        foreach (string token in new[]
                 {
                     "ControlPreviewTemplateKind.SliderRow => BuildSliderTemplate(entry.Group, withState: false)",
                     "ControlPreviewTemplateKind.SliderWithState => BuildSliderTemplate(entry.Group, withState: true)",
                     "ControlPreviewTemplateKind.ActionTile => BuildTileTemplate(entry.Group, split: false)",
                     "ControlPreviewTemplateKind.SplitTile => BuildTileTemplate(entry.Group, split: true)",
                     "ControlPreviewTemplateKind.InfoRow => BuildInfoTemplate(entry.Group)",
                 })
        {
            Check(renderer.Contains(token, StringComparison.Ordinal), "renderer maps template kind: " + token);
        }

        // Geometry aligned to the Hook/Control Center L1 host measurements and
        // the fixed template frame heights (42/42/60/48/48 DIP).
        Check(renderer.Contains("PreviewSurfaceWidth = 358", StringComparison.Ordinal) &&
              renderer.Contains("PreviewSurfacePadding = 17", StringComparison.Ordinal) &&
              renderer.Contains("PreviewContentWidth = 324", StringComparison.Ordinal) &&
              renderer.Contains("TileSurfaceWidth = 300", StringComparison.Ordinal) &&
              renderer.Contains("RowSpacerMaxWidth = 64", StringComparison.Ordinal) &&
              renderer.Contains("TileSpacerMaxWidth = 32", StringComparison.Ordinal) &&
              renderer.Contains("SliderRowHeight = ControlPreviewTemplates.SliderRowHeight", StringComparison.Ordinal) &&
              renderer.Contains("SliderWithStateHeight = ControlPreviewTemplates.SliderWithStateHeight", StringComparison.Ordinal) &&
              renderer.Contains("InfoRowHeight = ControlPreviewTemplates.InfoRowHeight", StringComparison.Ordinal) &&
              renderer.Contains("ActionTileHeight = ControlPreviewTemplates.ActionTileHeight", StringComparison.Ordinal) &&
              renderer.Contains("SplitTileHeight = ControlPreviewTemplates.SplitTileHeight", StringComparison.Ordinal) &&
              model.Contains("public const double SliderRowHeight = 42;", StringComparison.Ordinal) &&
              model.Contains("public const double SliderWithStateHeight = 42;", StringComparison.Ordinal) &&
              model.Contains("public const double InfoRowHeight = 60;", StringComparison.Ordinal) &&
              model.Contains("public const double ActionTileHeight = 48;", StringComparison.Ordinal) &&
              model.Contains("public const double SplitTileHeight = 48;", StringComparison.Ordinal),
            "preview geometry constants match the Control Center host and fixed template frame contract");
        Check(ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.SliderRow) == 42 &&
              ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.SliderWithState) == 42 &&
              ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.InfoRow) == 60 &&
              ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.ActionTile) == 48 &&
              ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.SplitTile) == 48 &&
              ControlPreviewTemplates.TemplateFrameHeight(ControlPreviewTemplateKind.Unsupported) == 0,
            "pure template frame metadata exposes the 42/42/60/48/48 DIP contract");
        Check(!ExtractMethodBody(model, "private static byte[] SerializeDraftGroupForValidation(")
                  .Contains("Height", StringComparison.Ordinal) &&
              !ExtractMethodBody(model, "private static void WriteProps(")
                  .Contains("Height", StringComparison.Ordinal),
            "template frame heights stay presentation constants and are never serialized into draft data");
        Check(renderer.Contains("surface.Width = PreviewSurfaceWidth;", StringComparison.Ordinal) &&
              renderer.Contains("surface.MaxWidth = PreviewSurfaceWidth;", StringComparison.Ordinal) &&
              renderer.Contains("surface.Padding = new Thickness(PreviewSurfacePadding);", StringComparison.Ordinal) &&
              renderer.Contains("surface.CornerRadius = new CornerRadius(8);", StringComparison.Ordinal) &&
              renderer.Contains("visual.CornerRadius = new CornerRadius(4);", StringComparison.Ordinal),
            "surface 358/17/324 and Hook corner radii applied");
        Check(renderer.Contains("row.Width = TileSurfaceWidth;", StringComparison.Ordinal) &&
              renderer.Contains("row.MaxWidth = TileSurfaceWidth;", StringComparison.Ordinal),
            "tile rows use the ~300 DIP horizontal width");
        Check(renderer.Contains("double actionWidth = split ? 144 : 128;", StringComparison.Ordinal) &&
              renderer.Contains("grow ? new GridLength(120) : new GridLength(1, GridUnitType.Star)", StringComparison.Ordinal) &&
              renderer.Contains("visual.Width = 32;", StringComparison.Ordinal) &&
              renderer.Contains("visual.Height = 32;", StringComparison.Ordinal),
            "Hook action/slider/trailing sizes applied");

        // Slider layout: title, lead, spacer, main slider, state/value, trailing.
        string sliderBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildSliderTemplate(");
        Check(sliderBody.Length > 0 && sliderBody.Contains("withState", StringComparison.Ordinal),
            "slider row and slider_with_state share one layout method");
        Check(sliderBody.Contains("grid.Height = withState ? SliderWithStateHeight : SliderRowHeight;", StringComparison.Ordinal) &&
              sliderBody.Contains("grid.VerticalAlignment = VerticalAlignment.Center;", StringComparison.Ordinal) &&
              !sliderBody.Contains("grid.MinHeight", StringComparison.Ordinal) &&
              sliderBody.Contains("actionHeight: RowActionHeight", StringComparison.Ordinal),
            "slider templates use a fixed 42-DIP root height with vertically centered intrinsic controls");
        int iLead = sliderBody.IndexOf("BuildItem(lead)", StringComparison.Ordinal);
        int iSpacer = sliderBody.IndexOf("BuildSpacerElement(spacer", StringComparison.Ordinal);
        int iMain = sliderBody.IndexOf("BuildItem(main", StringComparison.Ordinal);
        int iState = sliderBody.IndexOf("BuildItem(state", StringComparison.Ordinal);
        int iValue = sliderBody.IndexOf("BuildItem(value", StringComparison.Ordinal);
        int iTrail = sliderBody.IndexOf("BuildItem(trail)", StringComparison.Ordinal);
        Check(iLead >= 0 && iSpacer > iLead && iMain > iSpacer && iState > iMain &&
              iValue > iState && iTrail > iValue,
            "slider templates lay out lead -> spacer -> slider -> state -> value -> trailing horizontally");
        Check(sliderBody.Contains("grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto", StringComparison.Ordinal) &&
              sliderBody.Contains("grow ? new GridLength(120)", StringComparison.Ordinal),
            "slider templates honor fixed/grow spacer columns");
        foreach (string token in new[]
                 {
                     "BuildSliderVisual", "item.AuthoritativeSliderValue", "item.AuthoritativeSliderText",
                     "item.AuthoritativeChecked", "ControlPreviewStyle.ResolveButtonTone",
                     "ControlPreviewStyle.ResolveTrailingTone", "ControlPreviewStyle.SliderRatio",
                     "baseTrack", "thumb", "AuthoritativeSliderText",
                 })
        {
            Check(renderer.Contains(token, StringComparison.Ordinal), "slider visual token present: " + token);
        }

        // Info row: lead, spacer, text, action.
        string infoBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildInfoTemplate(");
        Check(infoBody.Contains("grid.Height = InfoRowHeight;", StringComparison.Ordinal) &&
              infoBody.Contains("grid.VerticalAlignment = VerticalAlignment.Center;", StringComparison.Ordinal) &&
              !infoBody.Contains("grid.MinHeight", StringComparison.Ordinal) &&
              infoBody.Contains("actionHeight: RowActionHeight", StringComparison.Ordinal),
            "info row uses a fixed 60-DIP root height with centered multiline content and intrinsic action");
        int iInfoLead = infoBody.IndexOf("BuildItem(lead)", StringComparison.Ordinal);
        int iInfoSpacer = infoBody.IndexOf("BuildSpacerElement(spacer", StringComparison.Ordinal);
        int iInfoText = infoBody.IndexOf("BuildItem(text", StringComparison.Ordinal);
        int iInfoAction = infoBody.IndexOf("BuildItem(action", StringComparison.Ordinal);
        Check(iInfoLead >= 0 && iInfoSpacer > iInfoLead && iInfoText > iInfoSpacer && iInfoAction > iInfoText,
            "info row lays out lead -> spacer -> text -> action horizontally");
        Check(infoBody.Contains("textMaxWidth: grow ? 168 : 280", StringComparison.Ordinal) &&
              infoBody.Contains("actionMinWidth: 64", StringComparison.Ordinal),
            "info row bounds match Hook grow text and Details button");

        // Tiles: title, spacer, action, badge, caption in one horizontal row.
        string tileBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildTileTemplate(");
        Check(tileBody.Contains("double tileHeight = split ? SplitTileHeight : ActionTileHeight;", StringComparison.Ordinal) &&
              tileBody.Contains("row.Height = tileHeight;", StringComparison.Ordinal) &&
              tileBody.Contains("row.VerticalAlignment = VerticalAlignment.Center;", StringComparison.Ordinal) &&
              !tileBody.Contains("row.MinHeight", StringComparison.Ordinal),
            "tile templates use a fixed 48-DIP root height with centered content");
        int iTileTitle = tileBody.IndexOf("BuildSurfaceTitle(group, TileTitleMaxWidth)", StringComparison.Ordinal);
        int iTileSpacer = tileBody.IndexOf("BuildSpacerElement(spacer", StringComparison.Ordinal);
        int iTileAction = tileBody.IndexOf("BuildItem(action", StringComparison.Ordinal);
        int iTileBadge = tileBody.IndexOf("BuildItem(badge)", StringComparison.Ordinal);
        int iTileLabel = tileBody.IndexOf("BuildItem(label", StringComparison.Ordinal);
        Check(iTileTitle >= 0 && iTileSpacer > iTileTitle && iTileAction > iTileSpacer &&
              iTileBadge > iTileAction && iTileLabel > iTileBadge,
            "tile templates lay out title -> spacer -> action -> badge -> caption horizontally");
        Check(tileBody.Contains("double actionWidth = split ? 144 : 128;", StringComparison.Ordinal) &&
              tileBody.Contains("BuildItem(action", StringComparison.Ordinal) &&
              tileBody.Contains("BuildItem(badge)", StringComparison.Ordinal),
            "action_tile and split_tile share the horizontal tile renderer");

        // Split control: main + more in one frame with divider.
        Check(renderer.Contains("splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });", StringComparison.Ordinal) &&
              renderer.Contains("splitGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });", StringComparison.Ordinal) &&
              renderer.Contains("divider.Width = 1;", StringComparison.Ordinal) &&
              renderer.Contains("props.MoreGlyph", StringComparison.Ordinal) &&
              renderer.Contains("props.EffectiveMoreEnabled", StringComparison.Ordinal),
            "split button draws main and more segments in one bordered frame");

        // Outer card + group-name-first header: no template name, template id,
        // validation result or long identity paragraph in the renderer.
        Check(renderer.Contains("CardCornerRadius = 10", StringComparison.Ordinal) &&
              renderer.Contains("CardPadding = 16", StringComparison.Ordinal) &&
              renderer.Contains("CardSpacing = 12", StringComparison.Ordinal) &&
              renderer.Contains("CardTitleFontSize = 16", StringComparison.Ordinal) &&
              renderer.Contains("CardIdFontSize = 11.5", StringComparison.Ordinal) &&
              renderer.Contains("CardBackgroundFillColorDefaultBrush", StringComparison.Ordinal) &&
              renderer.Contains("CardStrokeColorDefaultBrush", StringComparison.Ordinal),
            "entry cards use rounded labelled-card geometry and theme brushes");
        Check(renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry, FrameworkElement? actions = null)", StringComparison.Ordinal) &&
              renderer.Contains("BuildCardHeader(entry, actions)", StringComparison.Ordinal) &&
              renderer.Contains("BuildPreviewSurface(entry)", StringComparison.Ordinal) &&
              renderer.Contains("NewCard()", StringComparison.Ordinal),
            "one card renderer serves draft and deployed entries with an optional action host");
        Check(!renderer.Contains("LocalizationKey", StringComparison.Ordinal) &&
              !renderer.Contains("TemplateId", StringComparison.Ordinal) &&
              !renderer.Contains("cg_entry_identity_fmt", StringComparison.Ordinal) &&
              !renderer.Contains("cg_draft_meta_fmt", StringComparison.Ordinal) &&
              !renderer.Contains("cg_draft_validation", StringComparison.Ordinal) &&
              !renderer.Contains("v4.slider_row", StringComparison.Ordinal),
            "renderer never prints template type names, template ids or validation metadata");
        Check(renderer.Contains("L(\"cg_entry_id_fmt\")", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_provider_line_fmt\")", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_draft_untitled\")", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_unnamed\")", StringComparison.Ordinal) &&
              renderer.Contains("DraftStatusText(entry.DraftStatus)", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_draft_status_ready\")", StringComparison.Ordinal) &&
              !ExtractMethodBody(renderer, "private static FrameworkElement BuildCardHeader(")
                  .Contains("BuildProviderLine", StringComparison.Ordinal),
            "card header shows group title, small ID line and draft badge only; provider line lives in the provider header");
        Check(renderer.Contains("NewText(DisplayTitle(entry), CardTitleFontSize, PrimaryBrush(), wrap: true, maxLines: 2)", StringComparison.Ordinal) &&
              renderer.Contains("CardIdFontSize, SecondaryBrush(), wrap: false, maxLines: 1)", StringComparison.Ordinal) &&
              renderer.Contains("ApplyStrong(title);", StringComparison.Ordinal) &&
              renderer.Contains("TextTrimming.CharacterEllipsis", StringComparison.Ordinal),
            "group title is the primary 16 semibold text and the ID line is small/muted");
        Check(renderer.Contains("BuildProviderEmptyCard(V4LiveProviderView provider)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderGroup(DeployedProviderGroup group, FrameworkElement? actions = null)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderLine(group.ProviderTitle, group.ProviderOnline)", StringComparison.Ordinal) &&
              renderer.Contains("online ? L(\"cg_online\") : L(\"cg_offline\")", StringComparison.Ordinal) &&
              renderer.Contains("group.ProviderOnline ? L(\"cg_online\") : L(\"cg_offline\")", StringComparison.Ordinal) &&
              !renderer.Contains("BuildMetadataHead", StringComparison.Ordinal) &&
              !renderer.Contains("BuildProviderHeader", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderGroupHeader(DeployedProviderGroup group, FrameworkElement? actions)", StringComparison.Ordinal),
            "provider bucket carries the compact provider line and actions once in its header");

        // Pure model exposes template keys and fail-closed draft validation.
        Check(model.Contains("ControlV4Validator.ValidateGroup(groupBytes)", StringComparison.Ordinal) &&
              model.Contains("Utf8JsonWriter", StringComparison.Ordinal) &&
              model.Contains("class ControlPreviewEntry", StringComparison.Ordinal) &&
              model.Contains("class ControlPreviewGroup", StringComparison.Ordinal) &&
              model.Contains("enum ControlPreviewSource", StringComparison.Ordinal),
            "unified model holds entry/group/source and validates draft envelopes");
        Check(renderer.Contains("maxLines: 1", StringComparison.Ordinal) &&
              renderer.Contains("TextWrapping.Wrap", StringComparison.Ordinal) &&
              renderer.Contains("wrap: lines > 1", StringComparison.Ordinal),
            "preview text wraps or ellipsizes within its bounds");
    }

    private static void TestDraftSharedRendererContract()
    {
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string loader = ReadSource("src/app-v3/Views/ControlDraftPreviewLoader.cs");
        string grouping = ReadSource("src/app-v3/Views/DeployedProviderGroupModel.cs");

        foreach (string removed in new[]
                 {
                     "BuildDraftCard", "BuildDraftItem", "BuildDraftSlider", "BuildDraftIcon",
                     "BuildDraftText", "BuildDraftButton", "BuildDraftTrailingButton", "BuildDraftSpacer",
                     "BuildDraftBadge", "DraftToneBrush", "ControlDraftPreviewModel", "ControlDraftPreviewKind",
                 })
        {
            Check(!page.Contains(removed, StringComparison.Ordinal), "page dropped vertical draft primitive renderer: " + removed);
            Check(!loader.Contains(removed, StringComparison.Ordinal), "loader dropped old draft preview model: " + removed);
        }
        string draftsState = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(draftsState.Length > 0 &&
              draftsState.Contains("foreach (ControlPreviewEntry entry in _draftEntries)", StringComparison.Ordinal) &&
              draftsState.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal) &&
              !draftsState.Contains("draft.Items", StringComparison.Ordinal),
            "draft section renders shared preview entries, not stacked primitives");
        string refreshDrafts = ExtractMethodBody(page, "private async Task RefreshDraftsAsync(bool force)");
        Check(refreshDrafts.Contains("ControlPreviewBuilder.FromDrafts(result.Drafts)", StringComparison.Ordinal),
            "draft loader result is mapped through unified preview builder");

        string liveRender = ExtractMethodBody(page, "private void RenderV4Live(V4LiveSnapshotView live)");
        Check(liveRender.Length > 0 &&
              liveRender.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal) &&
              liveRender.Contains("BuildDeploymentActions(deployment)", StringComparison.Ordinal) &&
              liveRender.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal) &&
              liveRender.Contains("V4ReadOnlyRenderer.BuildProviderDivider()", StringComparison.Ordinal) &&
              grouping.Contains("DeploymentManagement.FindForProvider(activeDeployments, provider.Id, groupIds)", StringComparison.Ordinal) &&
              grouping.Contains("ControlPreviewBuilder.FromPublished(provider, group)", StringComparison.Ordinal) &&
              !liveRender.Contains("BuildGroupCard", StringComparison.Ordinal),
            "deployed section groups shared preview cards by provider with matched management actions");

        string entryMethod = ExtractMethodBody(renderer, "public static FrameworkElement BuildPreviewEntry(");
        Check(entryMethod.Length > 0 &&
              renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry, FrameworkElement? actions = null)", StringComparison.Ordinal) &&
              entryMethod.Contains("BuildCardHeader(entry, actions)", StringComparison.Ordinal) &&
              entryMethod.Contains("BuildPreviewSurface(entry)", StringComparison.Ordinal),
            "single BuildPreviewEntry renders every published/draft entry");
        string surfaceMethod = ExtractMethodBody(renderer, "private static FrameworkElement BuildPreviewSurface(");
        int failClosedIndex = surfaceMethod.IndexOf("if (!entry.Previewable)", StringComparison.Ordinal);
        int templateIndex = surfaceMethod.IndexOf("ControlPreviewTemplateKind.SliderRow", StringComparison.Ordinal);
        Check(failClosedIndex >= 0 && templateIndex > failClosedIndex &&
              surfaceMethod.Contains("BuildUnavailableContent()", StringComparison.Ordinal) &&
              surfaceMethod.Contains("BuildEmptyContent()", StringComparison.Ordinal),
            "unpreviewable entries fail closed before any template layout is chosen");
        Check(surfaceMethod.Contains("entry.TemplateKind switch", StringComparison.Ordinal) &&
              !surfaceMethod.Contains("entry.Source == ControlPreviewSource.ReviewDraft", StringComparison.Ordinal),
            "template layout selection is shared across sources and ignores draft/published origin");
        foreach (string bodyName in new[] { "BuildSliderTemplate(", "BuildTileTemplate(", "BuildInfoTemplate(", "BuildSliderVisual(" })
        {
            string body = ExtractMethodBody(renderer, "private static FrameworkElement? " + bodyName);
            if (body.Length == 0) body = ExtractMethodBody(renderer, "private static FrameworkElement " + bodyName);
            Check(body.Length > 0 && !body.Contains("ReviewDraft", StringComparison.Ordinal) &&
                  !body.Contains("Published", StringComparison.Ordinal),
                "template visual has no source-specific branch: " + bodyName);
        }
        string unavailable = ExtractMethodBody(renderer, "private static FrameworkElement BuildUnavailableContent()");
        Check(unavailable.Contains("L(\"cg_preview_unsupported\")", StringComparison.Ordinal) &&
              unavailable.Contains("L(\"cg_preview_no_controls\")", StringComparison.Ordinal),
            "unavailable draft surface shows localized unsupported/no-controls copy");
        Check(renderer.Contains("L(\"cg_group_empty\")", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_preview_no_controls\")", StringComparison.Ordinal),
            "valid empty group and fail-closed draft surface have localized empty copy");

        // Legacy v2 fallback remains intact and readable.
        foreach (string legacy in new[] { "RenderSnapshot(", "BuildGroupCard(", "BuildRow(", "BuildTile(", "V4ControlGroupDisplay.Legacy" })
        {
            Check(page.Contains(legacy, StringComparison.Ordinal), "legacy v2 fallback retained: " + legacy);
        }
    }

    private static void TestTwoSectionsAndCardCopy()
    {
        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string model = ReadSource("src/app-v3/Views/ControlPreviewModel.cs");

        // Exactly two sections, Preview first and Deployed second.
        int previewSection = xaml.IndexOf("x:Name=\"SaPreviewSection\"", StringComparison.Ordinal);
        int deployedSection = xaml.IndexOf("x:Name=\"SaDeployedSection\"", StringComparison.Ordinal);
        int previewTitle = xaml.IndexOf("x:Name=\"SaPreviewSectionTitle\"", StringComparison.Ordinal);
        int deployedTitle = xaml.IndexOf("x:Name=\"SaDeployedSectionTitle\"", StringComparison.Ordinal);
        Check(previewSection >= 0 && deployedSection > previewSection && previewTitle > previewSection &&
              previewTitle < deployedSection && deployedTitle > previewTitle,
            "page XAML orders the Preview section above the Deployed section");
        foreach (string removed in new[]
                 {
                     "SaDescText", "SaPreviewNote", "SaDraftsNote", "SaDraftsTitle", "SaDraftsSection",
                 })
        {
            Check(!xaml.Contains(removed, StringComparison.Ordinal), "page XAML dropped old verbose chrome: " + removed);
        }
        Check(xaml.Contains("Spacing=\"22\"", StringComparison.Ordinal) &&
              xaml.Contains("x:Name=\"SaDraftsPanel\" Spacing=\"12\"", StringComparison.Ordinal) &&
              xaml.Contains("x:Name=\"SaGroupsPanel\" Spacing=\"12\"", StringComparison.Ordinal),
            "cards use 12 spacing and section spacing is at least 20");
        Check(Regex.Matches(xaml, "Click=\"").Count == 2 &&
              xaml.Contains("Click=\"Retry_Click\"", StringComparison.Ordinal) &&
              xaml.Contains("Click=\"DraftsRefresh_Click\"", StringComparison.Ordinal),
            "only retry and preview refresh remain as XAML chrome buttons");

        // Section titles are short and localized; old long explanations are gone.
        string applyLanguage = ExtractMethodBody(page, "private void ApplyLanguage()");
        Check(applyLanguage.Contains("L(\"cg_section_preview\")", StringComparison.Ordinal) &&
              applyLanguage.Contains("L(\"cg_section_deployed\")", StringComparison.Ordinal),
            "section titles resolve from Preview/Deployed keys only");
        foreach (string removed in new[]
                 {
                     "cg_desc", "cg_preview_note", "cg_drafts_note", "cg_drafts_title",
                     "cg_draft_meta_fmt", "cg_draft_validation", "cg_entry_identity_fmt",
                 })
        {
            Check(!page.Contains(removed, StringComparison.Ordinal), "page no longer references verbose copy key: " + removed);
            Check(!renderer.Contains(removed, StringComparison.Ordinal), "renderer no longer references verbose copy key: " + removed);
            Check(!model.Contains(removed, StringComparison.Ordinal), "model no longer references verbose copy key: " + removed);
        }
        Loc.SetLanguage(Loc.ZhCn);
        Check(Loc.T("cg_section_preview") == "预览" && Loc.T("cg_section_deployed") == "已部署",
            "zh section titles are exactly Preview and Deployed");
        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_section_preview") == "Preview" && Loc.T("cg_section_deployed") == "Deployed",
            "en section titles are exactly Preview and Deployed");
        Loc.SetLanguage(Loc.ZhCn);

        // Group name is king; ID is a small muted line; no template or validation copy.
        Check(!renderer.Contains("LocalizationKey", StringComparison.Ordinal) &&
              !renderer.Contains("TemplateId", StringComparison.Ordinal) &&
              !renderer.Contains("cg_tpl_", StringComparison.Ordinal) &&
              !renderer.Contains("v4.slider_row", StringComparison.Ordinal) &&
              !renderer.Contains("v4.slider_with_state", StringComparison.Ordinal) &&
              !renderer.Contains("v4.action_tile", StringComparison.Ordinal) &&
              !renderer.Contains("v4.split_tile", StringComparison.Ordinal) &&
              !renderer.Contains("v4.info_row", StringComparison.Ordinal),
            "renderer is free of template type names, template ids and validation copy");
        Check(renderer.Contains("CardTitleFontSize = 16", StringComparison.Ordinal) &&
              renderer.Contains("DisplayTitle(entry)", StringComparison.Ordinal) &&
              renderer.Contains("ApplyStrong(title);", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_entry_id_fmt\")", StringComparison.Ordinal) &&
              renderer.Contains("CardIdFontSize = 11.5", StringComparison.Ordinal) &&
              renderer.Contains("SecondaryBrush(), wrap: false, maxLines: 1)", StringComparison.Ordinal),
            "entry header renders the group title at 16 semibold and the ID as small muted text");
        Check(renderer.Contains("BuildDraftBadge(DraftStatusText(entry.DraftStatus)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderLine(string? providerTitle, bool online)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderGroupHeader(DeployedProviderGroup group, FrameworkElement? actions)", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_provider_line_fmt\")", StringComparison.Ordinal) &&
              !ExtractMethodBody(renderer, "private static FrameworkElement BuildCardHeader(")
                  .Contains("BuildProviderLine", StringComparison.Ordinal),
            "draft badge lives on draft cards and the compact provider status line appears only in provider headers");

        // Outer labelled card wraps each group, preview surface stays the second layer.
        Check(renderer.Contains("CardCornerRadius = 10", StringComparison.Ordinal) &&
              renderer.Contains("CardPadding = 16", StringComparison.Ordinal) &&
              renderer.Contains("CardSpacing = 12", StringComparison.Ordinal) &&
              renderer.Contains("BorderThickness = new Thickness(1)", StringComparison.Ordinal) &&
              renderer.Contains("NewCard()", StringComparison.Ordinal) &&
              renderer.Contains("CardBackgroundFillColorDefaultBrush", StringComparison.Ordinal) &&
              renderer.Contains("CardStrokeColorDefaultBrush", StringComparison.Ordinal),
            "every entry is wrapped in a 1px rounded labelled card with theme background");
        string entryMethod = ExtractMethodBody(renderer, "public static FrameworkElement BuildPreviewEntry(");
        int headerIndex = entryMethod.IndexOf("BuildCardHeader(entry, actions)", StringComparison.Ordinal);
        int surfaceIndex = entryMethod.IndexOf("BuildPreviewSurface(entry)", StringComparison.Ordinal);
        Check(headerIndex >= 0 && surfaceIndex > headerIndex &&
              entryMethod.Contains("root.Children.Add(BuildCardHeader(entry, actions));", StringComparison.Ordinal) &&
              entryMethod.Contains("root.Children.Add(BuildPreviewSurface(entry));", StringComparison.Ordinal),
            "card header comes first, read-only preview surface is the second layer");
        Check(renderer.Contains("PreviewSurfaceWidth = 358", StringComparison.Ordinal) &&
              renderer.Contains("PreviewSurfacePadding = 17", StringComparison.Ordinal) &&
              renderer.Contains("surface.CornerRadius = new CornerRadius(8);", StringComparison.Ordinal) &&
              renderer.Contains("surface.Width = PreviewSurfaceWidth;", StringComparison.Ordinal),
            "inner preview surface keeps the 358 DIP Control Center geometry");

        // Draft action only for ready+valid; deployed actions only from a verified deployment.
        string draftsState = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(draftsState.Contains("if (entry.CanApproveAndDeploy)", StringComparison.Ordinal) &&
              draftsState.Contains("CreateActionButton(L(\"cg_deploy_button\"))", StringComparison.Ordinal) &&
              draftsState.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal) &&
              !draftsState.Contains("host.Children.Add(preview)", StringComparison.Ordinal),
            "draft approval action is injected into the card header only when ready+valid");
        string actionsMethod = ExtractMethodBody(page, "private FrameworkElement BuildDeploymentActions(HubDeploymentRecord deployment)");
        Check(actionsMethod.Length > 0 &&
              actionsMethod.Contains("DeploymentManagement.CanRollback(deployment)", StringComparison.Ordinal) &&
              actionsMethod.Contains("L(\"cg_manage_rollback_button\")", StringComparison.Ordinal) &&
              actionsMethod.Contains("L(\"cg_manage_retire_button\")", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRollbackAsync(deploymentId)", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRetireAsync(deploymentId)", StringComparison.Ordinal) &&
              !actionsMethod.Contains("cg_other", StringComparison.Ordinal) &&
              !actionsMethod.Contains("其他功能", StringComparison.Ordinal),
            "deployed card actions are only Roll back (revision>1) and Retire");
        string liveRender = ExtractMethodBody(page, "private void RenderV4Live(V4LiveSnapshotView live)");
        Check(liveRender.Contains("for (int i = 0; i < providerGroups.Count; i++)", StringComparison.Ordinal) &&
              liveRender.Contains("if (i > 0) SaGroupsPanel.Children.Add(V4ReadOnlyRenderer.BuildProviderDivider());", StringComparison.Ordinal) &&
              Regex.Matches(liveRender, "BuildProviderDivider").Count == 1 &&
              liveRender.Contains("FrameworkElement? actions = null;", StringComparison.Ordinal) &&
              liveRender.Contains("if (providerGroup.Deployment is HubDeploymentRecord deployment && deployment.IsActive)", StringComparison.Ordinal) &&
              liveRender.Contains("actions = BuildDeploymentActions(deployment);", StringComparison.Ordinal) &&
              liveRender.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal),
            "provider buckets render one action host per provider and dividers only between providers");
        Check(page.Contains("private static Button CreateActionButton(string text) => new Button", StringComparison.Ordinal) &&
              Regex.Matches(page, @"\bnew\s+Button\b").Count == 1 &&
              !Regex.IsMatch(page, @"\bnew\s+(ToggleButton|SplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton)\b"),
            "page creates action buttons through one helper and no unrelated interactive controls");
    }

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
        string grouping = ReadSource("src/app-v3/Views/DeployedProviderGroupModel.cs");
        Check(page.Contains("V4HubClient _v4Hub = new();", StringComparison.Ordinal), "page owns V4HubClient");
        Check(page.Contains("_v4Hub.FetchSnapshotAsync(ct)", StringComparison.Ordinal), "page polls v4 snapshot");
        Check(page.Contains("V4LiveViewBuilder.Build(", StringComparison.Ordinal), "page builds safe live view");
        Check(page.Contains("V4LiveViewBuilder.ChooseDisplay(", StringComparison.Ordinal),
            "page uses v4/legacy priority decision");
        Check(grouping.Contains("DeploymentManagement.FindForProvider(activeDeployments, provider.Id, groupIds)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal) &&
              page.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderDivider()", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal),
            "page renders draft cards plus provider-grouped deployed previews through static renderers");
        Check(page.Contains("ControlPreviewBuilder.FromDrafts(result.Drafts)", StringComparison.Ordinal),
            "page maps drafts into the shared preview entry model");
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
        Check(Regex.Matches(page, @"\bnew\s+Button\b").Count == 1 &&
              page.Contains("private static Button CreateActionButton(string text) => new Button", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_button", StringComparison.Ordinal) &&
              page.Contains("if (entry.CanApproveAndDeploy)", StringComparison.Ordinal) &&
              !Regex.IsMatch(page,
                  @"\bnew\s+(ToggleButton|SplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton)\b"),
            "page creates all action buttons through one helper and no unrelated interactive controls");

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
        Check(builder.Contains("BuildGroupForPreview", StringComparison.Ordinal) &&
              builder.Contains("Id = providerId", StringComparison.Ordinal) &&
              builder.Contains("Id = group.Id", StringComparison.Ordinal),
            "builder exposes verified group projection and ids for preview metadata");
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
        foreach (string templateBuilder in new[]
                 {
                     "BuildSliderTemplate(entry.Group, withState: false)",
                     "BuildSliderTemplate(entry.Group, withState: true)",
                     "BuildTileTemplate(entry.Group, split: false)",
                     "BuildTileTemplate(entry.Group, split: true)",
                     "BuildInfoTemplate(entry.Group)",
                 })
        {
            Check(renderer.Contains(templateBuilder, StringComparison.Ordinal), "renderer covers template " + templateBuilder);
        }
        Check(renderer.Contains("ControlPreviewTemplateKind.SliderRow", StringComparison.Ordinal) &&
              renderer.Contains("ControlPreviewTemplateKind.SliderWithState", StringComparison.Ordinal) &&
              renderer.Contains("ControlPreviewTemplateKind.ActionTile", StringComparison.Ordinal) &&
              renderer.Contains("ControlPreviewTemplateKind.SplitTile", StringComparison.Ordinal) &&
              renderer.Contains("ControlPreviewTemplateKind.InfoRow", StringComparison.Ordinal),
            "renderer covers all five shared template kinds");
        Check(renderer.Contains("IsSpacer", StringComparison.Ordinal) &&
              renderer.Contains("SpacerGrow", StringComparison.Ordinal) &&
              renderer.Contains("SpacerWidth", StringComparison.Ordinal),
            "renderer handles spacer metadata");
        Check(!Regex.IsMatch(renderer,
                @"\bnew\s+(Button|ToggleButton|SplitButton|ToggleSplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton|RepeatButton|AppBarButton|CommandBar|ProgressRing|TextBox)\b"),
            "renderer creates no interactive control");
        Check(!Regex.IsMatch(renderer,
                @"\b(Click|Tapped|DoubleTapped|PointerPressed|PointerReleased|PointerEntered|PointerExited|Checked|Unchecked|Toggled|ValueChanged)\s*\+="),
            "renderer subscribes to no event");
        Check(!Regex.IsMatch(renderer, @"\bCommand\s*="), "renderer binds no command");
        Check(!Regex.IsMatch(renderer,
                @"\bnew\s+(Button|ToggleButton|SplitButton|ToggleSwitch|Slider|CheckBox|RadioButton)\b"),
            "preview surface uses no real clickable buttons or sliders");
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
        Check(renderer.Contains("if (group.Entries.Count == 0)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderEmptyCard(group.Provider)", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_group_empty\")", StringComparison.Ordinal) &&
              page.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal),
            "empty provider groups render a localized empty fallback inside their provider bucket, not blank");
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
        Check(!renderer.Contains("WrapPanel", StringComparison.Ordinal) &&
              renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry, FrameworkElement? actions = null)", StringComparison.Ordinal),
            "entries render in the vertical stack, not a tile WrapPanel");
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
                     "DividerStrokeColorDefaultBrush", "LayerFillColorDefaultBrush",
                 })
        {
            Check(renderer.Contains("\"" + key + "\"", StringComparison.Ordinal), "renderer uses theme key " + key);
        }

        Check(renderer.Contains("private const double PreviewSurfaceWidth = 358;", StringComparison.Ordinal) &&
              renderer.Contains("private const double PreviewSurfacePadding = 17;", StringComparison.Ordinal) &&
              renderer.Contains("private const double PreviewContentWidth = 324;", StringComparison.Ordinal) &&
              renderer.Contains("private const double TileSurfaceWidth = 300;", StringComparison.Ordinal),
            "Control Center host width, padding, content width and tile width constants documented");
        Check(renderer.Contains("grid.MaxWidth = PreviewContentWidth;", StringComparison.Ordinal),
            "row templates stay within the 324-DIP content width");
        Check(renderer.Contains("row.Width = TileSurfaceWidth;", StringComparison.Ordinal) &&
              renderer.Contains("row.MaxWidth = TileSurfaceWidth;", StringComparison.Ordinal),
            "tile rows are capped at 300 DIP inside the 358-DIP surface");
        Check(renderer.Contains("TextTrimming.CharacterEllipsis", StringComparison.Ordinal) &&
              renderer.Contains("block.MaxLines = lines;", StringComparison.Ordinal),
            "bounded multi-line text uses ellipsis when a max line count is supplied");
        Check(renderer.Contains("CardTitleFontSize, PrimaryBrush(), wrap: true, maxLines: 2)", StringComparison.Ordinal) &&
              renderer.Contains("CardIdFontSize, SecondaryBrush(), wrap: false, maxLines: 1)", StringComparison.Ordinal),
            "group title wraps to two lines and the small ID line is single-line ellipsized");
        Check(renderer.Contains("int lines = props.MaxLines is int max && max > 0 ? Math.Min(max, 3) : 1;", StringComparison.Ordinal) &&
              renderer.Contains("maxWidth: maxWidth, maxLines: lines", StringComparison.Ordinal),
            "v4.text maxLines is forwarded to the bounded text helper");
        Check(renderer.Contains("BuildSurfaceTitle(group, RowTitleMaxWidth)", StringComparison.Ordinal) &&
              renderer.Contains("BuildSurfaceTitle(group, TileTitleMaxWidth)", StringComparison.Ordinal),
            "row/tile surface titles are bounded like the Hook");
        Check(renderer.Contains("RowSpacerMaxWidth = 64", StringComparison.Ordinal) &&
              renderer.Contains("TileSpacerMaxWidth = 32", StringComparison.Ordinal),
            "large legal spacers are capped in rows/tiles to avoid horizontal clipping");
        Check(renderer.Contains("Math.Clamp(spacer.SpacerWidth, 0, 480)", StringComparison.Ordinal) &&
              renderer.Contains("if (double.IsFinite(maxWidth) && maxWidth >= 0 && width > maxWidth) width = maxWidth;",
                  StringComparison.Ordinal),
            "spacer render width is clamped and viewport-bounded");
        Check(renderer.Contains("textMaxWidth: grow ? 168 : 280", StringComparison.Ordinal),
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
              page.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderDivider()", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderEmptyCard(V4LiveProviderView provider)", StringComparison.Ordinal) &&
              renderer.Contains("BuildPreviewEntry(entry, null)", StringComparison.Ordinal),
            "page hosts provider buckets with labelled preview cards in the stretchable vertical panel");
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
            "src/app-v3/Views/ControlPreviewModel.cs",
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

        string model = ReadSource("src/app-v3/Views/ControlPreviewModel.cs");
        Check(model.Contains("Utf8JsonWriter", StringComparison.Ordinal) &&
              !model.Contains("JsonDocument.Parse", StringComparison.Ordinal) &&
              !model.Contains("JsonSerializer.Deserialize", StringComparison.Ordinal),
            "unified model serializes draft props strictly instead of parsing raw JSON");
        Check(model.Contains("ControlV4Validator.ValidateGroup(groupBytes)", StringComparison.Ordinal) &&
              model.Contains("validationOk != false", StringComparison.Ordinal),
            "unified draft mapping never bypasses the authoritative validator or failed validation");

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
            "page polls the two read-only snapshot fetches");
        Check(page.Contains("if (gen == _draftsGeneration) _draftsRefreshing = false;", StringComparison.Ordinal),
            "stale draft refresh generation cannot clear a newer page refresh guard");
        var subscriptions = Regex.Matches(page, @"\b(?:Loaded|Unloaded|_timer\.Tick|ActualThemeChanged)\s*\+=");
        var allowedHandlers = Regex.Matches(page,
            @"\b(?:approveButton\.Click|rollbackButton\.Click|retireButton\.Click|providerCombo\.SelectionChanged|providerIdBox\.TextChanged|dialog\.PrimaryButtonClick|dialog\.Opened|radios\.SelectionChanged)\s*\+=");
        Check(subscriptions.Count == 4 &&
              Regex.Matches(page, @"\+=").Count == subscriptions.Count + allowedHandlers.Count,
            "page subscribes only to lifecycle and known approval/management handlers");
        foreach (string required in new[]
                 {
                     "approveButton.Click +=", "rollbackButton.Click +=", "retireButton.Click +=",
                     "dialog.PrimaryButtonClick +=", "dialog.Opened +=", "radios.SelectionChanged +=",
                 })
        {
            Check(page.Contains(required, StringComparison.Ordinal), "page wires handler: " + required);
        }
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
            "src/app-v3/Views/ControlPreviewModel.cs",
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
            "src/app-v3/Views/ControlPreviewModel.cs", "src/app-v3/Views/V4ReadOnlyRenderer.cs",
            "src/app-v3/Views/ControlDraftPreviewLoader.cs",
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

        // Template-type keys are resolved indirectly through ControlPreviewTemplates.
        foreach (ControlPreviewTemplateKind kind in Enum.GetValues<ControlPreviewTemplateKind>())
        {
            string key = ControlPreviewTemplates.LocalizationKey(kind);
            Loc.SetLanguage(Loc.EnUs);
            string enName = Loc.T(key);
            Check(enName.Length > 0 && enName != key && !Regex.IsMatch(enName, "[\u4e00-\u9fff]"),
                "English template name resolves without CJK: " + key);
            Loc.SetLanguage(Loc.ZhCn);
            string zhName = Loc.T(key);
            Check(zhName.Length > 0 && zhName != key, "Chinese template name resolves: " + key);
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
            ControlPreviewEntry fixedEntry = ControlPreviewBuilder.FromDraft(fixedDraft);
            Check(fixedEntry.Previewable && fixedEntry.TemplateKind == ControlPreviewTemplateKind.SliderRow,
                "fixed draft maps to a previewable shared slider row entry");
            V4LiveItemView fixedSpacer = fixedEntry.Items.Single(i => i.Slot == "spacer");
            Check(fixedSpacer.IsSpacer, "fixed draft item mapped to spacer, not placeholder");
            Check(fixedSpacer.Visible && fixedSpacer.SpacerWidth == 18 && !fixedSpacer.SpacerGrow,
                "fixed spacer width/grow metadata");
            V4LiveItemView sliderItem = fixedEntry.Items.Single(i => i.Slot == "main");
            Check(sliderItem.Kind == "v4.slider" && sliderItem.AuthoritativeSliderValue == 40 &&
                  sliderItem.AuthoritativeSliderText == "40%", "slider mapping uses authoritative value/unit");

            ControlDraftPreviewItem growDraft = loaded.Drafts.Single(d => d.Id == "grow");
            ControlPreviewEntry growEntry = ControlPreviewBuilder.FromDraft(growDraft);
            V4LiveItemView growSpacer = growEntry.Items.Single(i => i.Slot == "spacer");
            Check(growEntry.Previewable && growSpacer.IsSpacer && growSpacer.Visible &&
                  growSpacer.SpacerGrow && growSpacer.SpacerWidth == 0, "grow spacer metadata");

            ControlDraftPreviewItem hiddenDraft = loaded.Drafts.Single(d => d.Id == "hidden");
            ControlPreviewEntry hiddenEntry = ControlPreviewBuilder.FromDraft(hiddenDraft);
            V4LiveItemView hiddenSpacer = hiddenEntry.Items.Single(i => i.Slot == "spacer");
            Check(hiddenEntry.Previewable && hiddenSpacer.IsSpacer && !hiddenSpacer.Visible,
                "visible=false draft spacer hidden");
            Check(hiddenSpacer.SpacerWidth == 14,
                "hidden spacer still blank metadata");

            ControlDraftLoadResult unchanged = ControlDraftPreviewLoader.Load(loaded.Signature, root);
            Check(!unchanged.Changed && unchanged.State == ControlDraftLoadState.Loaded,
                "unchanged signature reuses loader state");

            // All five templates map through the shared model; bad primitives do not.
            IReadOnlyList<ControlPreviewEntry> mapped = ControlPreviewBuilder.FromDrafts(new[]
            {
                ValidSliderRowDraft(), ValidSliderWithStateDraft(), ValidActionTileDraft(),
                ValidSplitTileDraft(), ValidInfoRowDraft(),
            });
            Check(mapped.Count == 5 && mapped.All(e => e.Previewable), "all five draft templates map through shared model");
            var allKinds = mapped.SelectMany(e => e.Items).Select(i => i.Kind).ToHashSet(StringComparer.Ordinal);
            foreach (string kind in new[]
                     {
                         "v4.button", "v4.state_button", "v4.split_state_button", "v4.icon",
                         "v4.text", "v4.slider", "v4.slider_trailing_button", "v4.spacer",
                     })
            {
                Check(allKinds.Contains(kind), "unified draft mapping covers primitive " + kind);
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
        Check(!loader.Contains("ControlDraftPreviewKind", StringComparison.Ordinal) &&
              !loader.Contains("ControlDraftPreviewModel", StringComparison.Ordinal) &&
              loader.Contains("internal sealed class ControlDraftPreviewItem", StringComparison.Ordinal),
            "loader keeps only immutable draft records for the shared preview model");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        foreach (string removed in new[]
                 {
                     "private FrameworkElement? BuildDraftItem(", "BuildDraftSlider(", "BuildDraftIcon(",
                     "BuildDraftText(", "BuildDraftButton(", "BuildDraftTrailingButton(", "BuildDraftSpacer(",
                     "ControlDraftPreviewModel", "ControlDraftPreviewKind",
                 })
        {
            Check(!page.Contains(removed, StringComparison.Ordinal),
                "draft section no longer uses vertical primitive renderer: " + removed);
        }
        string draftsRender = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(draftsRender.Length > 0 &&
              draftsRender.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal),
            "draft section uses the shared template preview renderer");

        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string spacerBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildSpacerElement(");
        Check(spacerBody.Length > 0, "shared BuildSpacerElement method found");
        Check(spacerBody.Contains("if (!spacer.Visible || !spacer.IsSpacer) return null;", StringComparison.Ordinal),
            "hidden or non-spacer items render nothing");
        Check(spacerBody.Contains("Math.Clamp(spacer.SpacerWidth, 0, 480)", StringComparison.Ordinal) &&
              spacerBody.Contains("if (double.IsFinite(maxWidth) && maxWidth >= 0 && width > maxWidth) width = maxWidth;",
                  StringComparison.Ordinal),
            "spacer width is clamped and viewport-bounded");
        Check(spacerBody.Contains("if (spacer.SpacerGrow)", StringComparison.Ordinal) &&
              spacerBody.Contains("blank.MinWidth = width;", StringComparison.Ordinal) &&
              spacerBody.Contains("blank.Width = width;", StringComparison.Ordinal),
            "grow spacer uses star-column minimum width and fixed spacer uses exact width");
        Check(spacerBody.Contains("HorizontalAlignment = HorizontalAlignment.Stretch", StringComparison.Ordinal) &&
              spacerBody.Contains("VerticalAlignment = VerticalAlignment.Stretch", StringComparison.Ordinal),
            "grow spacer stretches through its Grid star column");
        Check(!spacerBody.Contains("TextBlock", StringComparison.Ordinal) &&
              !spacerBody.Contains(".Text", StringComparison.Ordinal) &&
              !spacerBody.Contains("cg_draft_unsupported", StringComparison.Ordinal) &&
              !spacerBody.Contains("L(", StringComparison.Ordinal),
            "spacer renders no placeholder text");
        string sliderBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildSliderTemplate(");
        string tileBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildTileTemplate(");
        string infoBody = ExtractMethodBody(renderer, "private static FrameworkElement? BuildInfoTemplate(");
        Check(sliderBody.Contains("grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto", StringComparison.Ordinal) &&
              tileBody.Contains("grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto", StringComparison.Ordinal) &&
              infoBody.Contains("grow ? new GridLength(1, GridUnitType.Star) : GridLength.Auto", StringComparison.Ordinal),
            "all template layouts use a star column for grow spacers");

        string renderDrafts = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(renderDrafts.Length > 0, "RenderDraftsState method found");
        Check(renderDrafts.Contains("L(\"cg_drafts_loading\")", StringComparison.Ordinal) &&
              renderDrafts.Contains("L(\"cg_drafts_empty\")", StringComparison.Ordinal) &&
              renderDrafts.Contains("L(\"cg_drafts_error\")", StringComparison.Ordinal),
            "draft loading/empty/error states use localized copy");
        Check(renderDrafts.Contains("SaDraftsPanel.Children.Clear();", StringComparison.Ordinal) &&
              renderDrafts.Contains("if (_draftState != ControlDraftLoadState.Loaded) return;", StringComparison.Ordinal),
            "non-loaded draft states clear previous entries before returning");
        Check(!renderDrafts.Contains("Exception", StringComparison.Ordinal) &&
              !renderDrafts.Contains(".Message", StringComparison.Ordinal) &&
              !renderDrafts.Contains("Path", StringComparison.Ordinal),
            "draft error UI carries no exception/path detail");

        string refreshDrafts = ExtractMethodBody(page, "private async Task RefreshDraftsAsync(bool force)");
        Check(refreshDrafts.Length > 0, "RefreshDraftsAsync method found");
        Check(refreshDrafts.Contains("_draftState = ControlDraftLoadState.Error;", StringComparison.Ordinal) &&
              refreshDrafts.Contains("_draftEntries = Array.Empty<ControlPreviewEntry>();", StringComparison.Ordinal),
            "draft refresh failure resets to generic Error with no entries");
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

    // ------------------------------------------------------------------ lifecycle
    private static void TestLifecycleThinAppContract()
    {
        string app = ReadSource("src/app-v3/App.xaml.cs");
        Check(!app.Contains("StartupService", StringComparison.Ordinal) &&
              !app.Contains("SetAutoStart", StringComparison.Ordinal),
            "thin app: App startup never registers App autostart");
        Check(Regex.Matches(app, @"\bInjector\.StartWatching\(\)").Count == 1 &&
              Regex.IsMatch(app, @"if\s*\(LegacyInjectorActive\)\s*\{\s*Injector\.StartWatching\(\);"),
            "thin app: App does not start legacy Hook injector by default");
        Check(app.Contains("HubLifecycle", StringComparison.Ordinal) &&
              app.Contains("LegacyInjectorActive", StringComparison.Ordinal),
            "thin app: App wires the native Hub lifecycle and legacy flag");

        string cfg = ReadSource("src/app-v3/Models/AppConfig.cs");
        Check(Regex.IsMatch(cfg, @"MinimizeToTray\s*\{\s*get;\s*set;\s*\}\s*=\s*false;") &&
              Regex.IsMatch(cfg, @"ShowTrayIcon\s*\{\s*get;\s*set;\s*\}\s*=\s*false;"),
            "thin app: config defaults non-resident and tray-hidden");

        string overview = ReadSource("src/app-v3/Views/OverviewPage.xaml.cs");
        string overviewXaml = ReadSource("src/app-v3/Views/OverviewPage.xaml");
        Check(overview.Contains("App.HubLifecycle.RefreshAsync()", StringComparison.Ordinal) &&
              overview.Contains("App.HubLifecycle.StartAsync()", StringComparison.Ordinal) &&
              overview.Contains("App.HubLifecycle.SetAutostartAsync(", StringComparison.Ordinal),
            "thin app: overview refreshes, starts Hub and toggles Hub autostart");
        Check(overview.Contains("App.LegacyInjectorActive", StringComparison.Ordinal) &&
              Regex.Matches(overview, @"\bDetachTakeoverAsync\(\)").Count == 1 &&
              Regex.Matches(overview, @"\bResetAndReconnectAsync\(\)").Count == 1,
            "thin app: native Hub path does not kill or reconnect Hub-managed ShellHost");
        Check(overview.Contains("HubLifecycleRules.MapHookState(", StringComparison.Ordinal) &&
              overview.Contains("hub_mcp_note", StringComparison.Ordinal) &&
              overview.Contains("hub_legacy_hint", StringComparison.Ordinal) &&
              overview.Contains("hub_exe_missing", StringComparison.Ordinal),
            "thin app: overview uses localized Hub/hook status and user-facing hints");
        Check(!overview.Contains("manageToken", StringComparison.Ordinal) &&
              !overview.Contains("readToken", StringComparison.Ordinal) &&
              !overview.Contains("bridgeToken", StringComparison.Ordinal) &&
              !overviewXaml.Contains("token", StringComparison.OrdinalIgnoreCase),
            "thin app: overview exposes no tokens");
        Check(overviewXaml.Contains("x:Name=\"HubStatusText\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"StartHubBtn\"", StringComparison.Ordinal) &&
              overviewXaml.Contains("x:Name=\"HubAutostartCheck\"", StringComparison.Ordinal),
            "thin app: overview XAML has background-service status/start/autostart");
        Check(!Regex.IsMatch(overview, "[\u4e00-\u9fff]"), "thin app: OverviewPage code has no hard-coded CJK");

        string lifecycle = ReadSource("src/app-v3/Services/HubLifecycleService.cs");
        Check(lifecycle.Contains("BackgroundArgument = \"--background\"", StringComparison.Ordinal) &&
              lifecycle.Contains("Arguments = BackgroundArgument", StringComparison.Ordinal) &&
              lifecycle.Contains("UseShellExecute = false", StringComparison.Ordinal) &&
              lifecycle.Contains("CreateNoWindow = true", StringComparison.Ordinal),
            "thin app: Hub start uses detached --background with no shell/window");
        Check(!lifecycle.Contains("Kill(", StringComparison.Ordinal) &&
              !lifecycle.Contains("Console.Write", StringComparison.Ordinal) &&
              !lifecycle.Contains("--port", StringComparison.Ordinal) &&
              !lifecycle.Contains("--state-dir", StringComparison.Ordinal),
            "thin app: Hub lifecycle never kills, never logs, never passes port/state-dir");
        Check(lifecycle.Contains("\"install\"") && lifecycle.Contains("\"remove\"") && lifecycle.Contains("\"status\"") &&
              lifecycle.Contains("autostart"),
            "thin app: Hub lifecycle toggles per-user autostart via Hub CLI");

        string settings = ReadSource("src/app-v3/Views/SettingsPage.xaml.cs");
        Check(settings.Contains("HubAutoStartToggle", StringComparison.Ordinal) &&
              Regex.Matches(settings, @"StartupService\.SetAutoStart\(").Count == 1,
            "thin app: settings has Hub autostart and keeps App autostart explicit-only");

        string hubProgram = ReadSource("src/hub-native/WinControlBar.Hub/Program.cs");
        int autostart = hubProgram.IndexOf("return RunAutostart(args);", StringComparison.Ordinal);
        int parse = hubProgram.IndexOf("HubCommandLine.Parse(args)", StringComparison.Ordinal);
        Check(autostart > 0 && parse > autostart &&
              hubProgram.Contains("AutostartService.CreateCurrentUser(stateDir)", StringComparison.Ordinal),
            "thin app: Hub Program handles autostart CLI before normal startup");
        string format = ExtractMethodBody(hubProgram, "public static string FormatAutostartState(");
        Check(format.Length > 0 && !format.Contains("Command", StringComparison.Ordinal),
            "thin app: Hub autostart CLI output contains no command path");

        string aboutXaml = ReadSource("src/app-v3/Views/AboutPage.xaml");
        string aboutCode = ReadSource("src/app-v3/Views/AboutPage.xaml.cs");
        Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal) &&
              !aboutCode.Contains("Text =", StringComparison.Ordinal) &&
              !aboutCode.Contains("Loc.", StringComparison.Ordinal),
            "thin app: About remains blank");
    }

    private static void TestDeployedProviderGroups()
    {
        V4LiveGroupView Group(string id, string template = "v4.info_row") =>
            new() { Id = id, Title = id.ToUpperInvariant(), Template = template };
        HubDeploymentRecord Deployment(string deploymentId, string providerId, string providerTitle, int order,
            params ControlGroupV4[] groups) => new()
        {
            DeploymentId = deploymentId,
            Revision = 2,
            Status = "active",
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding { Id = providerId, Title = providerTitle, Order = order },
                Groups = groups,
            },
        };
        ControlGroupV4 BlueprintGroup(string id) => new() { Id = id, Title = id, Template = "v4.info_row" };

        // Provider order stays the live order (Order, then title); groups keep
        // provider.Groups order and each provider picks its own deployment.
        var live = new V4LiveSnapshotView
        {
            Providers = new[]
            {
                new V4LiveProviderView
                {
                    Id = "beta", Title = "Beta", Online = false, Order = 200,
                    Groups = new[] { Group("b1", "v4.action_tile"), Group("b2", "v4.split_tile") },
                },
                new V4LiveProviderView
                {
                    Id = "alpha", Title = "Alpha", Online = true, Order = 100,
                    Groups = new[] { Group("a2", "v4.info_row"), Group("a1", "v4.slider_row") },
                },
            },
        };
        var betaRecord = Deployment("deploy.beta", "beta", "Beta", 200,
            BlueprintGroup("b1"), BlueprintGroup("b2"));
        var alphaRecord = Deployment("deploy.alpha", "alpha", "Alpha", 100,
            BlueprintGroup("a2"), BlueprintGroup("a1"));
        var inactive = Deployment("deploy.old", "beta", "Beta", 200, BlueprintGroup("old"));
        inactive = new HubDeploymentRecord
        {
            DeploymentId = inactive.DeploymentId, Revision = 1, Status = "retired",
            Blueprint = inactive.Blueprint,
        };

        IReadOnlyList<DeployedProviderGroup> groups = DeployedProviderGrouping.FromLive(
            live, new[] { betaRecord, inactive, alphaRecord });
        Check(groups.Count == 2, "two live providers collapse into two provider buckets");
        Check(groups[0].ProviderId == "alpha" && groups[0].ProviderOrder == 100 &&
              groups[0].ProviderTitle == "Alpha" && groups[0].ProviderOnline,
            "first provider bucket keeps provider metadata and online state");
        Check(groups[1].ProviderId == "beta" && groups[1].ProviderOrder == 200 && !groups[1].ProviderOnline,
            "second provider bucket keeps provider order and offline state");
        Check(groups[0].Entries.Count == 2 &&
              groups[0].Entries[0].GroupId == "a2" && groups[0].Entries[1].GroupId == "a1",
            "multi-group provider preserves live/blueprint group order");
        Check(groups[1].Entries.Count == 2 &&
              groups[1].Entries[0].GroupId == "b1" && groups[1].Entries[1].GroupId == "b2",
            "second multi-group provider preserves its group order");
        Check(groups[0].DeploymentId == "deploy.alpha" && groups[1].DeploymentId == "deploy.beta",
            "each provider bucket maps exactly one active deployment id");

        // Single provider bucket has one entry and no extra providers.
        var single = new V4LiveSnapshotView
        {
            Providers = new[]
            {
                new V4LiveProviderView
                {
                    Id = "solo", Title = "Solo", Online = true, Order = 1,
                    Groups = new[] { Group("only") },
                },
            },
        };
        IReadOnlyList<DeployedProviderGroup> singleGroups = DeployedProviderGrouping.FromLive(single, null);
        Check(singleGroups.Count == 1 && singleGroups[0].Entries.Count == 1 &&
              singleGroups[0].Deployment == null && singleGroups[0].DeploymentId == "",
            "single provider with no management surface still renders its live group without actions");

        // Empty providers still get a bucket, with no matched deployment.
        var emptyProviderLive = new V4LiveSnapshotView
        {
            Providers = new[]
            {
                new V4LiveProviderView { Id = "empty", Title = "", Online = false, Order = 5 },
            },
        };
        IReadOnlyList<DeployedProviderGroup> emptyGroups =
            DeployedProviderGrouping.FromLive(emptyProviderLive, new[] { alphaRecord });
        Check(emptyGroups.Count == 1 && emptyGroups[0].Entries.Count == 0 &&
              emptyGroups[0].Deployment == null && emptyGroups[0].ProviderTitle == "",
            "provider with zero groups stays a bucket with no actions");

        // Active deployment grouping: one deployment can carry several groups;
        // provider order is Order/title and blueprint group order is preserved.
        var betaMulti = Deployment("deploy.beta.multi", "beta", "Beta", 200,
            BlueprintGroup("b1"), BlueprintGroup("b2"));
        IReadOnlyList<DeployedProviderRecordGroup> records =
            DeployedProviderGrouping.ActiveDeploymentsByProvider(
                new[] { betaMulti, inactive, alphaRecord, betaRecord });
        Check(records.Count == 2 && records[0].ProviderId == "alpha" && records[1].ProviderId == "beta",
            "active deployments group by Blueprint.Provider in provider order and drop inactive records");
        Check(records[1].Deployments.Count == 2 &&
              records[1].Deployments[0].DeploymentId == "deploy.beta.multi" &&
              records[1].Deployments[1].DeploymentId == "deploy.beta",
            "multiple active deployments for one provider collapse into one provider bucket");
        Check(records[1].Groups.Count == 4 &&
              records[1].Groups[0].Id == "b1" && records[1].Groups[1].Id == "b2" &&
              records[1].Groups[2].Id == "b1" && records[1].Groups[3].Id == "b2",
            "blueprint group order is preserved inside each active deployment");
        Check(DeployedProviderGrouping.FromLive(null).Count == 0 &&
              DeployedProviderGrouping.ActiveDeploymentsByProvider(null).Count == 0,
            "null live/deployment inputs fail closed to empty buckets");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string liveRender = ExtractMethodBody(page, "private void RenderV4Live(V4LiveSnapshotView live)");
        Check(Regex.Matches(liveRender, "BuildDeploymentActions\\(").Count == 1 &&
              !liveRender.Contains("foreach (V4LiveGroupView group in provider.Groups)", StringComparison.Ordinal),
            "management actions are constructed once per provider, never per group");
        string providerGroup = ExtractMethodBody(renderer, "public static FrameworkElement BuildProviderGroup(");
        Check(providerGroup.Contains("BuildProviderGroupHeader(group, actions)", StringComparison.Ordinal) &&
              providerGroup.Contains("BuildPreviewEntry(entry, null)", StringComparison.Ordinal) &&
              Regex.Matches(providerGroup, "BuildCardHeader\\(").Count == 0,
            "provider bucket puts its action host once in the header and nested group cards stay action-free");
        Check(providerGroup.IndexOf("BuildProviderGroupHeader(group, actions)", StringComparison.Ordinal) <
              providerGroup.IndexOf("BuildPreviewEntry(entry, null)", StringComparison.Ordinal),
            "provider header precedes all nested group cards");
        string actionsMethod = ExtractMethodBody(page, "private FrameworkElement BuildDeploymentActions(HubDeploymentRecord deployment)");
        Check(actionsMethod.Contains("string deploymentId = deployment.DeploymentId;", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRollbackAsync(deploymentId)", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRetireAsync(deploymentId)", StringComparison.Ordinal),
            "rollback/retire handlers bind the deploymentId of the provider bucket's active deployment");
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
