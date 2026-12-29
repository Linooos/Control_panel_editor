using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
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

    private static async Task<int> Main()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        _root = FindRepoRoot();

        await Run("composer.all_five_templates_closed_json", TestComposerAllTemplates);
        await Run("composer.store_flow_and_draft_schema_untouched", TestComposerStoreFlow);
        await Run("composer.rejects_bad_state_validation_provider_order_id", TestComposerRejections);
        await Run("composer.revision_plan_and_overflow", TestRevisionPlan);
        await Run("composer.merge_target_resolution_rules", TestMergeTargetResolutionRules);
        await Run("composer.merge_two_drafts_same_provider", TestMergeTwoDraftsSameProvider);
        await Run("composer.merge_preserves_groups_limits_and_mismatch", TestMergePreservesGroupsLimitsAndMismatch);
        await Run("client.discovery_old_hub_and_loopback_only", TestDiscoveryFailures);
        await Run("client.status_headers_and_no_secrets", TestStatusAndHeaders);
        await Run("client.deploy_put_201_and_200", TestDeploy201And200);
        await Run("client.get_list_rollback_retire", TestGetListRollbackRetire);
        await Run("client.error_mapping_token_safe", TestErrorMapping);
        await Run("client.redirect_proxy_and_strict_json", TestRedirectProxyAndStrictJson);
        await Run("client.timeout_cancel_dispose_oversize", TestTimeoutCancelOversize);
        await Run("ui.preview_model_approval_gate", TestPreviewModelApprovalGate);
        await Run("ui.source_approval_button_dialog_and_readonly_preview", TestUiSourceContract);
        await Run("ui.loc_deploy_copy_bilingual_and_about_blank", TestLocAndAbout);
        await Run("ui.deployment_management_helpers_and_history_bounds", TestDeploymentManagementHelpers);
        await Run("ui.deployed_management_dialogs_and_actions", TestDeploymentManagementUiContract);
        await Run("ui.deployed_provider_groups_single_multi_actions", TestDeployedProviderGroupsUiContract);
        await Run("ui.approval_dialog_merges_existing_provider_groups", TestMergeUiDialogContract);

        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed, {_passed + _failed} total");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task Run(string name, Func<Task> body)
    {
        try
        {
            await body();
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

    // ------------------------------------------------------------------ composer
    private static async Task TestComposerAllTemplates()
    {
        foreach (ControlDraftRecord draft in Fixtures.AllFiveReadyDrafts())
        {
            DeploymentComposeResult result = ApprovedDeploymentComposer.Compose(draft, Fixtures.DefaultInput());
            Check(result.Ok && result.Request != null,
                "compose ok for " + draft.Envelope.Template + " error=" + result.Error?.Code + " path=" + result.Error?.Path);
            DeploymentPutRequest request = result.Request!;
            Check(request.DeploymentId == draft.Envelope.Id, "deployment id defaults to draft id");
            Check(request.Revision == 1 && request.BaseRevision == 0, "revision 1 base 0");
            Check(request.ApprovedAt == "2026-12-28T12:00:00.000Z", "approvedAt UTC RFC3339: " + request.ApprovedAt);
            Check(request.ApprovedBy == "local-operator", "approvedBy local-operator");
            Check(request.Blueprint.Provider.Id == "fan.provider" &&
                  request.Blueprint.Provider.Title == "Fan Controls" &&
                  request.Blueprint.Provider.Order == 100, "provider binding");
            Check(request.Blueprint.Groups.Count == 1, "single group");
            ControlGroupV4 group = request.Blueprint.Groups[0];
            Check(group.Id == draft.Envelope.Id && group.Title == draft.Envelope.Title &&
                  group.Template == draft.Envelope.Template, "group identity/template preserved");
            Check(group.Items.Count == draft.Envelope.Items.Count, "item count preserved");
            for (int i = 0; i < group.Items.Count; i++)
            {
                ControlItemV4 actual = group.Items[i];
                ControlDraftItem expected = draft.Envelope.Items[i];
                Check(actual.Id == expected.Id && actual.Slot == expected.Slot && actual.Kind == expected.Kind,
                    "item id/slot/kind preserved");
                Check(actual.StateRev == 0, "item stateRev is 0");
            }

            byte[] bytes = DeploymentRequestJson.Serialize(request);
            string json = Encoding.UTF8.GetString(bytes);
            Check(!json.Contains("draftSchemaVersion", StringComparison.Ordinal),
                "request JSON has no draftSchemaVersion");
            using JsonDocument doc = JsonDocument.Parse(bytes);
            JsonElement root = doc.RootElement;
            CheckKeys(root, "$", new[] { "deploymentId", "revision", "baseRevision", "approvedAt", "approvedBy", "blueprint" });
            Check(root.GetProperty("deploymentId").GetString() == draft.Envelope.Id, "json deploymentId");
            Check(root.GetProperty("revision").GetInt64() == 1, "json revision");
            Check(root.GetProperty("baseRevision").GetInt64() == 0, "json baseRevision");
            Check(root.GetProperty("approvedAt").GetString() == "2026-12-28T12:00:00.000Z", "json approvedAt");
            Check(root.GetProperty("approvedBy").GetString() == "local-operator", "json approvedBy");
            JsonElement blueprint = root.GetProperty("blueprint");
            CheckKeys(blueprint, "$.blueprint", new[] { "provider", "groups" });
            JsonElement provider = blueprint.GetProperty("provider");
            CheckKeys(provider, "$.blueprint.provider", new[] { "id", "title", "order" });
            Check(provider.GetProperty("id").GetString() == "fan.provider", "json provider id");
            Check(provider.GetProperty("title").GetString() == "Fan Controls", "json provider title");
            Check(provider.GetProperty("order").GetInt32() == 100, "json provider order");
            JsonElement groups = blueprint.GetProperty("groups");
            Check(groups.ValueKind == JsonValueKind.Array && groups.GetArrayLength() == 1, "json groups length");
            JsonElement jGroup = groups[0];
            CheckKeys(jGroup, "$.blueprint.groups[0]", new[] { "id", "title", "template", "items" });
            JsonElement items = jGroup.GetProperty("items");
            Check(items.GetArrayLength() == draft.Envelope.Items.Count, "json items length");
            for (int i = 0; i < items.GetArrayLength(); i++)
            {
                JsonElement jItem = items[i];
                CheckKeys(jItem, "$.blueprint.groups[0].items[" + i + "]",
                    new[] { "id", "slot", "kind", "stateRev", "props" });
                Check(jItem.GetProperty("stateRev").GetInt64() == 0, "json item stateRev 0");
                Check(jItem.GetProperty("id").GetString() == draft.Envelope.Items[i].Id, "json item id");
                Check(jItem.GetProperty("slot").GetString() == draft.Envelope.Items[i].Slot, "json item slot");
                Check(jItem.GetProperty("kind").GetString() == draft.Envelope.Items[i].Kind, "json item kind");
                JsonNode actualProps = JsonNode.Parse(jItem.GetProperty("props").GetRawText())!;
                JsonNode expectedProps = JsonNode.Parse(SerializeProps(draft.Envelope.Items[i].Props))!;
                Check(JsonNode.DeepEquals(actualProps, expectedProps),
                    "json props complete/matching for " + draft.Envelope.Template + " item " + i);
            }
        }

        // Explicit deploymentId is allowed when valid, but the draft id must
        // still itself be a valid deployment id (no silent renaming).
        ControlDraftRecord info = Fixtures.ReadyInfoRow();
        DeploymentComposeResult overrideResult = ApprovedDeploymentComposer.Compose(
            info, Fixtures.DefaultInput() with { DeploymentId = "fan-controls-2" });
        Check(overrideResult.Ok && overrideResult.Request!.DeploymentId == "fan-controls-2",
            "explicit valid deploymentId used");
        await Task.CompletedTask;
    }

    private static string SerializeProps(ControlPropsV4 props)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) DeploymentRequestJson.WriteProps(writer, props);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void CheckKeys(JsonElement obj, string path, string[] expected)
    {
        Check(obj.ValueKind == JsonValueKind.Object, "object expected at " + path);
        var actual = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in obj.EnumerateObject()) actual.Add(property.Name);
        Check(actual.SetEquals(expected),
            "closed keys mismatch at " + path + ": " + string.Join(",", actual.OrderBy(x => x, StringComparer.Ordinal)));
    }

    private static async Task TestComposerStoreFlow()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "wcb-v4-deploy-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            string root = Path.Combine(baseDir, "root");
            var store = new ControlGroupDraftStore(root);
            ControlDraftRecord created = store.CreateDraft(Fixtures.ValidInfoRowEnvelopeJson("draft_info", "Draft info"));
            Check(created.Status == ControlDraftStatus.Draft, "new draft is status draft");
            DeploymentComposeResult beforeValidation = ApprovedDeploymentComposer.Compose(
                created, Fixtures.DefaultInput());
            Check(!beforeValidation.Ok && beforeValidation.Error?.Code == "draft_not_ready",
                "draft status rejected: " + beforeValidation.Error?.Code);

            ControlDraftValidation validation = store.ValidateDraft("draft_info", created.BaseSha256);
            Check(validation.Ok, "store validation ok");
            ControlDraftRecord validated = store.ReadDraft("draft_info");
            Check(validated.Status == ControlDraftStatus.Draft && validated.Validation?.Ok == true,
                "validated draft still draft status");
            DeploymentComposeResult afterValidate = ApprovedDeploymentComposer.Compose(
                validated, Fixtures.DefaultInput());
            Check(!afterValidate.Ok && afterValidate.Error?.Code == "draft_not_ready",
                "validated but not ready-for-review rejected");

            ControlDraftRecord ready = store.RequestReview("draft_info", created.BaseSha256);
            Check(ready.Status == ControlDraftStatus.ReadyForReview, "ready for review");
            string envelopePath = Path.Combine(root, "drafts", "draft_info", "envelope.json");
            string envelopeBefore = File.ReadAllText(envelopePath);
            Check(!envelopeBefore.Contains("stateRev", StringComparison.Ordinal),
                "draft store envelope has no stateRev field");

            DeploymentComposeResult composed = ApprovedDeploymentComposer.Compose(ready, Fixtures.DefaultInput());
            Check(composed.Ok && composed.Request != null, "store-ready draft composes");
            Check(composed.Request!.DeploymentId == "draft_info", "store draft id used as deployment id");
            string envelopeAfter = File.ReadAllText(envelopePath);
            Check(envelopeBefore == envelopeAfter, "composing never modifies the draft store");
            Check(store.ReadDraft("draft_info").BaseSha256 == ready.BaseSha256, "draft hash unchanged");

            // Preview model gate agrees with the store flow.
            ControlDraftPreviewItem previewItem = Fixtures.ToPreviewItem(ready);
            ControlPreviewEntry entry = ControlPreviewBuilder.FromDraft(previewItem);
            Check(entry.Previewable && entry.CanApproveAndDeploy, "ready store draft is approvable in preview model");
        }
        finally
        {
            TryDelete(baseDir);
        }
        await Task.CompletedTask;
    }

    private static async Task TestComposerRejections()
    {
        ControlDraftRecord baseDraft = Fixtures.ReadyInfoRow();
        DeploymentApprovalInput input = Fixtures.DefaultInput();
        void ExpectError(ControlDraftRecord? draft, DeploymentApprovalInput? approval, string code)
        {
            DeploymentComposeResult r = ApprovedDeploymentComposer.Compose(draft, approval);
            Check(!r.Ok && r.Request == null && r.Error?.Code == code,
                "expected " + code + ", got " + (r.Error?.Code ?? "ok") + " path=" + r.Error?.Path);
            if (r.Error != null)
                Check(r.Error.Path == null || r.Error.Path.StartsWith("$", StringComparison.Ordinal),
                    "error path is JSON-pointer-like");
        }
        ControlDraftRecord With(ControlDraftRecord draft, string? status = null, ControlDraftValidation? validation = null,
            ControlDraftEnvelope? envelope = null) => new()
        {
            Envelope = envelope ?? draft.Envelope,
            BaseSha256 = draft.BaseSha256,
            Status = status ?? draft.Status,
            Validation = validation ?? draft.Validation,
            UpdatedAt = draft.UpdatedAt,
        };

        ExpectError(null, input, "invalid_draft");
        ExpectError(baseDraft, null, "invalid_draft");
        ExpectError(With(baseDraft, status: ControlDraftStatus.Draft), input, "draft_not_ready");
        ExpectError(new ControlDraftRecord
        {
            Envelope = baseDraft.Envelope,
            BaseSha256 = baseDraft.BaseSha256,
            Status = ControlDraftStatus.ReadyForReview,
            Validation = null,
            UpdatedAt = baseDraft.UpdatedAt,
        }, input, "draft_not_validated");
        ExpectError(With(baseDraft, validation: new ControlDraftValidation { Ok = false }, status: ControlDraftStatus.ReadyForReview),
            input, "draft_validation_failed");

        ControlDraftEnvelope badVersion = new()
        {
            DraftSchemaVersion = 2, Id = baseDraft.Envelope.Id, Title = baseDraft.Envelope.Title,
            Template = baseDraft.Envelope.Template, Items = baseDraft.Envelope.Items,
        };
        ExpectError(With(baseDraft, envelope: badVersion), input, "invalid_draft");

        foreach (string badId in new[] { "Bad Upper", "with space", "-leading", "", "bad!", new string('a', 65) })
        {
            ControlDraftEnvelope badEnvelope = new()
            {
                DraftSchemaVersion = 1, Id = badId, Title = baseDraft.Envelope.Title,
                Template = baseDraft.Envelope.Template, Items = baseDraft.Envelope.Items,
            };
            ExpectError(With(baseDraft, envelope: badEnvelope), input, "invalid_deployment_id");
        }
        // An invalid draft id cannot be rescued by an explicit valid deploymentId.
        ControlDraftEnvelope invalidDraftIdEnvelope = new()
        {
            DraftSchemaVersion = 1, Id = "Bad Upper", Title = baseDraft.Envelope.Title,
            Template = baseDraft.Envelope.Template, Items = baseDraft.Envelope.Items,
        };
        ExpectError(With(baseDraft, envelope: invalidDraftIdEnvelope), input with { DeploymentId = "valid-id" },
            "invalid_deployment_id");
        ExpectError(baseDraft, input with { DeploymentId = "bad id" }, "invalid_deployment_id");

        foreach (string badProvider in new[] { "", "Fan", "-bad", "bad id", "bad!", new string('a', 49) })
            ExpectError(baseDraft, input with { ProviderId = badProvider }, "invalid_provider_id");
        foreach (string badTitle in new[] { "", "   ", "line\nbreak", "\u202Ebad", new string('a', 65) })
            ExpectError(baseDraft, input with { ProviderTitle = badTitle }, "invalid_provider_title");
        ExpectError(baseDraft, input with { ProviderOrder = -1001 }, "invalid_order");
        ExpectError(baseDraft, input with { ProviderOrder = 1001 }, "invalid_order");
        Check(ApprovedDeploymentComposer.Compose(baseDraft, input with { ProviderOrder = -1000 }).Ok, "order -1000 accepted");
        Check(ApprovedDeploymentComposer.Compose(baseDraft, input with { ProviderOrder = 1000 }).Ok, "order 1000 accepted");
        ExpectError(baseDraft, input with { BaseRevision = -1 }, "invalid_revision");
        ExpectError(baseDraft, input with { BaseRevision = long.MaxValue }, "invalid_revision");
        ExpectError(baseDraft, input with { ApprovedBy = "\n" }, "invalid_approved_by");
        ExpectError(baseDraft, input with { ApprovedBy = "\u202E" }, "invalid_approved_by");
        ExpectError(baseDraft, input with { ApprovedBy = new string('a', 129) }, "invalid_approved_by");

        // Validator re-check rejects tampered envelopes even when metadata claims ready+ok.
        ControlDraftRecord badQuantized = Fixtures.ReadyRecord("bad_quant", "Bad quant", "v4.slider_row",
            Fixtures.DItem("duty", "main", "v4.slider", Fixtures.SliderProps(43)));
        ExpectError(badQuantized, input, "validation_failed");
        ControlDraftRecord unknownTemplate = Fixtures.ReadyRecord("bad_tpl", "Bad template", "v4.unknown",
            Fixtures.DItem("lead", "lead", "v4.icon", Fixtures.IconProps()));
        ExpectError(unknownTemplate, input, "validation_failed");
        ControlDraftRecord emptyItems = new()
        {
            Envelope = new ControlDraftEnvelope
            {
                DraftSchemaVersion = 1, Id = "empty_items", Title = "Empty", Template = "v4.info_row",
                Items = Array.Empty<ControlDraftItem>(),
            },
            Status = ControlDraftStatus.ReadyForReview,
            Validation = new ControlDraftValidation { Ok = true },
        };
        ExpectError(emptyItems, input, "validation_failed");
        ControlDraftRecord nullItem = new()
        {
            Envelope = new ControlDraftEnvelope
            {
                DraftSchemaVersion = 1, Id = "null_item", Title = "Null item", Template = "v4.info_row",
                Items = new ControlDraftItem[]
                {
                    null!,
                    Fixtures.DItem("detail", "text", "v4.text", Fixtures.TextProps("x")),
                },
            },
            Status = ControlDraftStatus.ReadyForReview,
            Validation = new ControlDraftValidation { Ok = true },
        };
        ExpectError(nullItem, input, "validation_failed");
        ControlDraftRecord extraProp = Fixtures.ReadyRecord("extra_prop", "Extra prop", "v4.slider_row",
            Fixtures.DItem("duty", "main", "v4.slider", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Min = 0, Max = 100, Step = 5, Value = 40,
                Unit = "%", ShowValue = true, Label = "not allowed on slider",
            }));
        ExpectError(extraProp, input, "validation_failed");
        ControlDraftRecord nanValue = Fixtures.ReadyRecord("nan_value", "NaN value", "v4.slider_row",
            Fixtures.DItem("duty", "main", "v4.slider", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Min = 0, Max = 100, Step = 5,
                Value = double.NaN, Unit = "%", ShowValue = true,
            }));
        ExpectError(nanValue, input, "validation_failed");
        ControlDraftRecord missingRequiredSlot = Fixtures.ReadyRecord("missing_slot", "Missing slot", "v4.info_row",
            Fixtures.DItem("lead", "lead", "v4.icon", Fixtures.IconProps()),
            Fixtures.DItem("action", "action", "v4.button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Label = "Go", Variant = "standard",
            }));
        ExpectError(missingRequiredSlot, input, "validation_failed");
        await Task.CompletedTask;
    }

    private static async Task TestRevisionPlan()
    {
        DeploymentRevisionPlan? first = ApprovedDeploymentComposer.ResolveRevision(null);
        Check(first != null && first.BaseRevision == 0 && first.NextRevision == 1, "new slot plan 0->1");
        DeploymentRevisionPlan? third = ApprovedDeploymentComposer.ResolveRevision(3);
        Check(third != null && third.BaseRevision == 3 && third.NextRevision == 4, "active slot plan 3->4");
        DeploymentRevisionPlan? zero = ApprovedDeploymentComposer.ResolveRevision(0);
        Check(zero != null && zero.BaseRevision == 0 && zero.NextRevision == 1, "zero current plan 0->1");
        Check(ApprovedDeploymentComposer.ResolveRevision(-1) == null, "negative current rejected");
        Check(ApprovedDeploymentComposer.ResolveRevision(long.MaxValue) == null, "overflow rejected");
        Check(ApprovedDeploymentComposer.ResolveRevision(long.MaxValue - 1) is { NextRevision: long.MaxValue },
            "max-1 -> max allowed");
        DeploymentComposeResult result = ApprovedDeploymentComposer.Compose(
            Fixtures.ReadyInfoRow(), Fixtures.DefaultInput(baseRevision: 5));
        Check(result.Ok && result.Request!.Revision == 6 && result.Request.BaseRevision == 5,
            "compose uses base+1 revision");
        await Task.CompletedTask;
    }

    // ------------------------------------------------------------------ multi-group merge composer
    private static async Task TestMergeTargetResolutionRules()
    {
        ControlDraftRecord draft = Fixtures.ReadyInfoRow("power_preview", "Power preview");
        Check(ApprovedDeploymentComposer.ResolveTarget(null, "fan.provider", null) == null,
            "null draft has no target");
        ControlDraftRecord badIdDraft = new()
        {
            Envelope = new ControlDraftEnvelope
            {
                DraftSchemaVersion = 1, Id = "Bad Id", Title = "Bad", Template = "v4.info_row",
                Items = draft.Envelope.Items,
            },
            Status = ControlDraftStatus.ReadyForReview,
            Validation = new ControlDraftValidation { Ok = true },
        };
        Check(ApprovedDeploymentComposer.ResolveTarget(badIdDraft, "fan.provider", null) == null,
            "invalid draft id has no target");

        DeploymentTarget? fresh = ApprovedDeploymentComposer.ResolveTarget(draft, "fan.provider", null);
        Check(fresh != null && !fresh.IsMerge && !fresh.ReplacesGroup && !fresh.ExceedsGroupLimit &&
              fresh.DeploymentId == "power_preview" && fresh.BaseRevision == 0 && fresh.NextRevision == 1 &&
              fresh.GroupCount == 1 && fresh.Existing == null,
            "no active deployment -> new slot base 0 -> 1 with one group");
        DeploymentTarget? freshEmpty = ApprovedDeploymentComposer.ResolveTarget(
            draft, "", Array.Empty<HubDeploymentRecord>());
        Check(freshEmpty != null && !freshEmpty.IsMerge && freshEmpty.DeploymentId == "power_preview",
            "empty list/manual provider -> new slot");

        ControlGroupV4 info = Fixtures.ValidInfoGroup("info");
        HubDeploymentRecord fan = Fixtures.RecordFromGroups(
            "fan-controls", 3, "fan.provider", "Fan Controls", 100, new[] { info });
        HubDeploymentRecord night = Fixtures.RecordFromGroups(
            "night-controls", 1, "night.provider", "Night", 50, new[] { Fixtures.ValidInfoGroup("night") });
        HubDeploymentRecord retired = Fixtures.RecordFromGroups(
            "power_preview", 9, "fan.provider", "Old", 100, new[] { Fixtures.ValidInfoGroup("old") }, "retired");

        // Rule b: selected provider already bound -> merge into that active deployment.
        DeploymentTarget? merge = ApprovedDeploymentComposer.ResolveTarget(
            draft, "fan.provider", new[] { retired, night, fan });
        Check(merge != null && merge.IsMerge && !merge.ReplacesGroup && merge.GroupCount == 2 &&
              merge.DeploymentId == "fan-controls" && merge.BaseRevision == 3 && merge.NextRevision == 4 &&
              ReferenceEquals(merge.Existing, fan),
            "selected provider bound to active -> merge target with base current and +1 group");
        DeploymentTarget? otherProvider = ApprovedDeploymentComposer.ResolveTarget(
            draft, "night.provider", new[] { fan, night });
        Check(otherProvider != null && otherProvider.IsMerge && otherProvider.DeploymentId == "night-controls" &&
              otherProvider.BaseRevision == 1 && otherProvider.GroupCount == 2,
            "another selected provider resolves to its own bound deployment");
        DeploymentTarget? unbound = ApprovedDeploymentComposer.ResolveTarget(
            draft, "manual.provider", new[] { fan, night });
        Check(unbound != null && !unbound.IsMerge && unbound.DeploymentId == "power_preview" &&
              unbound.BaseRevision == 0 && unbound.NextRevision == 1,
            "unbound/unregistered provider -> new slot (valid provider id checked by composer)");

        // Rule a: same deploymentId wins over provider binding.
        ControlDraftRecord sameSlotDraft = Fixtures.ReadyInfoRow("fan-controls", "Fan same slot");
        DeploymentTarget? sameSlot = ApprovedDeploymentComposer.ResolveTarget(
            sameSlotDraft, "night.provider", new[] { fan, night });
        Check(sameSlot != null && sameSlot.IsMerge && sameSlot.DeploymentId == "fan-controls" &&
              sameSlot.BaseRevision == 3 && sameSlot.NextRevision == 4 && !sameSlot.ReplacesGroup &&
              sameSlot.GroupCount == 2 && ReferenceEquals(sameSlot.Existing, fan),
            "same slot wins over provider binding and appends when group id absent");
        ControlDraftRecord replaceDraft = Fixtures.ReadyInfoRow("info", "Info replaced");
        DeploymentTarget? replace = ApprovedDeploymentComposer.ResolveTarget(
            replaceDraft, "fan.provider", new[] { fan });
        Check(replace != null && replace.IsMerge && replace.ReplacesGroup && replace.GroupCount == 1 &&
              replace.DeploymentId == "fan-controls" && replace.BaseRevision == 3 && replace.NextRevision == 4,
            "same group id replaces in place without increasing group count");
        DeploymentTarget? replaceBound = ApprovedDeploymentComposer.ResolveTarget(
            replaceDraft, "fan.provider", new[] { fan });
        Check(replaceBound != null && replaceBound.ReplacesGroup && replaceBound.GroupCount == 1,
            "provider merge with existing group id replaces instead of duplicating");

        // Duplicate active provider records: first active in list order is deterministic.
        HubDeploymentRecord fanDup = Fixtures.RecordFromGroups(
            "fan-second", 2, "fan.provider", "Fan dup", 100, new[] { Fixtures.ValidInfoGroup("other") });
        DeploymentTarget? dup = ApprovedDeploymentComposer.ResolveTarget(
            draft, "fan.provider", new[] { fan, fanDup });
        Check(dup != null && dup.DeploymentId == "fan-controls" && ReferenceEquals(dup.Existing, fan),
            "duplicate provider binding resolves first active record deterministically");

        HubDeploymentRecord maxRev = Fixtures.RecordFromGroups(
            "max-rev", long.MaxValue, "fan.provider", "Fan", 100, new[] { info });
        Check(ApprovedDeploymentComposer.ResolveTarget(draft, "fan.provider", new[] { maxRev }) == null,
            "existing revision overflow yields no target");
        HubDeploymentRecord zeroRev = Fixtures.RecordFromGroups(
            "zero-rev", 0, "fan.provider", "Fan", 100, new[] { info });
        Check(ApprovedDeploymentComposer.ResolveTarget(draft, "fan.provider", new[] { zeroRev }) == null,
            "existing revision below 1 yields no target");

        Check(ReferenceEquals(ApprovedDeploymentComposer.FindActiveForProvider(new[] { retired, night, fan }, "fan.provider"), fan) &&
              ApprovedDeploymentComposer.FindActiveForProvider(new[] { retired }, "fan.provider") == null &&
              ApprovedDeploymentComposer.FindActiveForProvider(null, "fan.provider") == null &&
              ApprovedDeploymentComposer.FindActiveForProvider(new[] { fan }, "") == null,
            "FindActiveForProvider ignores inactive/null/empty and matches active provider");
        await Task.CompletedTask;
    }

    private static async Task TestMergeTwoDraftsSameProvider()
    {
        ControlDraftRecord fanDraft = Fixtures.ReadySliderRow("fan_preview", "Fan preview");
        ControlDraftRecord powerDraft = Fixtures.ReadyActionTile("power_preview", "Power preview");
        const string providerId = "fan.provider";
        var active = new List<HubDeploymentRecord>();

        // 1) first draft -> new slot fan_preview rev1 base0
        DeploymentTarget? t1 = ApprovedDeploymentComposer.ResolveTarget(fanDraft, providerId, active);
        Check(t1 != null && !t1.IsMerge && !t1.ReplacesGroup && t1.GroupCount == 1 &&
              t1.DeploymentId == "fan_preview" && t1.BaseRevision == 0 && t1.NextRevision == 1 &&
              t1.Existing == null,
            "first draft resolves to new slot fan_preview base 0 -> 1");
        DeploymentComposeResult r1 = ApprovedDeploymentComposer.Compose(
            fanDraft, Fixtures.InputForTarget(t1!, providerId));
        Check(r1.Ok && r1.Request != null, "first draft compose ok: " + r1.Error?.Code);
        DeploymentPutRequest req1 = r1.Request!;
        Check(req1.DeploymentId == "fan_preview" && req1.BaseRevision == 0 && req1.Revision == 1 &&
              req1.Blueprint.Groups.Count == 1 && req1.Blueprint.Groups[0].Id == "fan_preview",
            "first request is rev1 base0 with one group");
        HubDeploymentRecord afterFirst = Fixtures.RoundTripRecord(req1);
        active.Add(afterFirst);

        // 2) second draft selecting the same provider -> merges into first slot
        DeploymentTarget? t2 = ApprovedDeploymentComposer.ResolveTarget(powerDraft, providerId, active);
        Check(t2 != null && t2.IsMerge && !t2.ReplacesGroup && t2.GroupCount == 2 &&
              t2.DeploymentId == "fan_preview" && t2.BaseRevision == 1 && t2.NextRevision == 2 &&
              ReferenceEquals(t2.Existing, afterFirst),
            "second draft with same provider targets fan_preview base 1 -> 2 with 2 groups");
        DeploymentComposeResult r2 = ApprovedDeploymentComposer.Compose(
            powerDraft, Fixtures.InputForTarget(t2!, providerId));
        Check(r2.Ok && r2.Request != null,
            "second draft compose ok: " + r2.Error?.Code + " path=" + r2.Error?.Path);
        DeploymentPutRequest req2 = r2.Request!;
        Check(req2.DeploymentId == "fan_preview" && req2.BaseRevision == 1 && req2.Revision == 2,
            "second request deploymentId=fan_preview base=1 rev=2");
        Check(req2.Blueprint.Groups.Count == 2 &&
              req2.Blueprint.Groups[0].Id == "fan_preview" &&
              req2.Blueprint.Groups[1].Id == "power_preview" &&
              req2.Blueprint.Groups[0].Title == fanDraft.Envelope.Title &&
              req2.Blueprint.Groups[1].Title == powerDraft.Envelope.Title,
            "second request keeps existing order then appends new group");
        using (JsonDocument j1 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req1)))
        using (JsonDocument j2 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req2)))
        {
            JsonElement g1 = j1.RootElement.GetProperty("blueprint").GetProperty("groups")[0];
            JsonElement g2 = j2.RootElement.GetProperty("blueprint").GetProperty("groups")[0];
            Check(JsonNode.DeepEquals(JsonNode.Parse(g1.GetRawText()), JsonNode.Parse(g2.GetRawText())),
                "existing fan_preview group preserved verbatim in merged request");
            JsonElement groupsEl = j2.RootElement.GetProperty("blueprint").GetProperty("groups");
            Check(groupsEl.GetArrayLength() == 2, "json groups length 2");
            foreach (JsonElement groupEl in groupsEl.EnumerateArray())
            {
                ControlGroupV4 validated = ControlV4Validator.ValidateGroup(groupEl);
                Check(validated != null && validated.Items.Count > 0, "merged groups still pass validator");
            }
            Check(groupsEl[0].GetProperty("items")[0].GetProperty("stateRev").GetInt64() == 0 &&
                  !j2.RootElement.GetRawText().Contains("draftSchemaVersion", StringComparison.Ordinal),
                "merged request keeps closed group JSON and stateRev 0 for new draft groups");
        }
        HubDeploymentRecord afterSecond = Fixtures.RoundTripRecord(req2);
        active.Clear();
        active.Add(afterSecond);

        // 3) update fan_preview group again -> replaces at same position, keeps power_preview
        ControlDraftRecord fanDraft2 = Fixtures.ReadySliderRow("fan_preview", "Fan preview v2");
        DeploymentTarget? t3 = ApprovedDeploymentComposer.ResolveTarget(fanDraft2, providerId, active);
        Check(t3 != null && t3.IsMerge && t3.ReplacesGroup && t3.GroupCount == 2 &&
              t3.DeploymentId == "fan_preview" && t3.BaseRevision == 2 && t3.NextRevision == 3,
            "updating fan_preview replaces it without increasing count (base 2 -> 3)");
        DeploymentComposeResult r3 = ApprovedDeploymentComposer.Compose(
            fanDraft2, Fixtures.InputForTarget(t3!, providerId));
        Check(r3.Ok && r3.Request != null, "third compose ok: " + r3.Error?.Code);
        DeploymentPutRequest req3 = r3.Request!;
        Check(req3.Revision == 3 && req3.BaseRevision == 2 &&
              req3.Blueprint.Groups.Count == 2 &&
              req3.Blueprint.Groups[0].Id == "fan_preview" &&
              req3.Blueprint.Groups[0].Title == "Fan preview v2" &&
              req3.Blueprint.Groups[1].Id == "power_preview" &&
              req3.Blueprint.Groups[1].Title == "Power preview",
            "replacement keeps order and the other group intact");
        using (JsonDocument j2 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req2)))
        using (JsonDocument j3 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req3)))
        {
            JsonElement oldPower = j2.RootElement.GetProperty("blueprint").GetProperty("groups")[1];
            JsonElement newPower = j3.RootElement.GetProperty("blueprint").GetProperty("groups")[1];
            Check(JsonNode.DeepEquals(JsonNode.Parse(oldPower.GetRawText()), JsonNode.Parse(newPower.GetRawText())),
                "untouched power_preview group is byte-equivalent after replacing fan_preview");
        }
        HubDeploymentRecord afterThird = Fixtures.RoundTripRecord(req3);
        active.Clear();
        active.Add(afterThird);

        // 4) update power_preview only -> fan_preview v2 preserved
        ControlDraftRecord powerDraft2 = Fixtures.ReadyActionTile("power_preview", "Power preview v2");
        DeploymentTarget? t4 = ApprovedDeploymentComposer.ResolveTarget(powerDraft2, providerId, active);
        Check(t4 != null && t4.IsMerge && t4.ReplacesGroup && t4.GroupCount == 2 &&
              t4.BaseRevision == 3 && t4.NextRevision == 4,
            "updating power_preview replaces at base 3 -> 4");
        DeploymentComposeResult r4 = ApprovedDeploymentComposer.Compose(
            powerDraft2, Fixtures.InputForTarget(t4!, providerId));
        Check(r4.Ok && r4.Request != null, "fourth compose ok: " + r4.Error?.Code);
        DeploymentPutRequest req4 = r4.Request!;
        Check(req4.DeploymentId == "fan_preview" && req4.Revision == 4 &&
              req4.Blueprint.Groups.Count == 2 &&
              req4.Blueprint.Groups[0].Id == "fan_preview" &&
              req4.Blueprint.Groups[0].Title == "Fan preview v2" &&
              req4.Blueprint.Groups[1].Id == "power_preview" &&
              req4.Blueprint.Groups[1].Title == "Power preview v2",
            "updating the second group replaces only it and keeps the previously updated group");
        using (JsonDocument j3 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req3)))
        using (JsonDocument j4 = JsonDocument.Parse(DeploymentRequestJson.Serialize(req4)))
        {
            JsonElement oldFan = j3.RootElement.GetProperty("blueprint").GetProperty("groups")[0];
            JsonElement newFan = j4.RootElement.GetProperty("blueprint").GetProperty("groups")[0];
            Check(JsonNode.DeepEquals(JsonNode.Parse(oldFan.GetRawText()), JsonNode.Parse(newFan.GetRawText())),
                "previously replaced fan_preview stays untouched when power_preview is updated");
        }
        await Task.CompletedTask;
    }

    private static async Task TestMergePreservesGroupsLimitsAndMismatch()
    {
        // Existing groups loaded from Hub JSON keep static props, stateRev and ackOpId.
        ControlGroupV4 existingInfo = Fixtures.ValidInfoGroup(
            "info_existing", "Existing info", stateRev: 2, ackOpId: "op-1");
        DeploymentPutRequest tileRequest = ApprovedDeploymentComposer.Compose(
            Fixtures.ReadyActionTile("tile_existing", "Existing tile"), Fixtures.DefaultInput()).Request!;
        ControlGroupV4 existingTile = tileRequest.Blueprint.Groups[0];
        HubDeploymentRecord existing = Fixtures.RecordFromHubJson(
            "fan-controls", 5, "fan.provider", "Fan Controls", 100,
            new[] { existingInfo, existingTile });
        Check(existing.Blueprint.Groups.Count == 2 &&
              existing.Blueprint.Groups[0].Items.All(i => i.StateRev == 2 && i.AckOpId == "op-1") &&
              existing.Blueprint.Groups[1].Id == "tile_existing",
            "roundtripped Hub record retains existing stateRev/ackOpId");

        ControlDraftRecord newDraft = Fixtures.ReadyInfoRow("new_group", "New group");
        DeploymentTarget? target = ApprovedDeploymentComposer.ResolveTarget(
            newDraft, "fan.provider", new[] { existing });
        Check(target != null && target.IsMerge && !target.ReplacesGroup && target.GroupCount == 3 &&
              target.BaseRevision == 5 && target.NextRevision == 6 &&
              target.DeploymentId == "fan-controls",
            "merge target sees two existing groups and increments count");
        DeploymentComposeResult merged = ApprovedDeploymentComposer.Compose(
            newDraft, Fixtures.InputForTarget(target!));
        Check(merged.Ok && merged.Request != null, "merge with roundtripped groups composes: " + merged.Error?.Code);
        DeploymentPutRequest req = merged.Request!;
        Check(req.DeploymentId == "fan-controls" && req.BaseRevision == 5 && req.Revision == 6 &&
              req.Blueprint.Groups.Count == 3 &&
              req.Blueprint.Groups[0].Id == "info_existing" &&
              req.Blueprint.Groups[1].Id == "tile_existing" &&
              req.Blueprint.Groups[2].Id == "new_group",
            "existing order preserved and new group appended at end");
        using (JsonDocument doc = JsonDocument.Parse(DeploymentRequestJson.Serialize(req)))
        {
            JsonElement groupsEl = doc.RootElement.GetProperty("blueprint").GetProperty("groups");
            JsonNode sent0 = JsonNode.Parse(groupsEl[0].GetRawText())!;
            JsonNode sent1 = JsonNode.Parse(groupsEl[1].GetRawText())!;
            JsonNode expected0 = JsonNode.Parse(SerializeSingleGroup(existingInfo))!;
            JsonNode expected1 = JsonNode.Parse(SerializeSingleGroup(existingTile))!;
            Check(JsonNode.DeepEquals(sent0, expected0),
                "existing info group preserved verbatim including stateRev/ackOpId/props");
            Check(JsonNode.DeepEquals(sent1, expected1),
                "existing tile group preserved verbatim including static props");
            Check(groupsEl[0].GetProperty("items")[0].GetProperty("stateRev").GetInt64() == 2 &&
                  groupsEl[0].GetProperty("items")[0].GetProperty("ackOpId").GetString() == "op-1",
                "existing item stateRev=2 and ackOpId preserved on the wire");
            foreach (JsonElement groupEl in groupsEl.EnumerateArray())
                Check(ControlV4Validator.ValidateGroup(groupEl) != null, "sent group passes v4 validator");
            JsonElement newItem = groupsEl[2].GetProperty("items")[0];
            Check(newItem.GetProperty("stateRev").GetInt64() == 0 &&
                  !newItem.TryGetProperty("ackOpId", out _),
                "new draft group still uses stateRev 0 and no ackOpId");
        }

        // 16-group limit: append rejected locally; replace allowed without changing count.
        var groups16 = new List<ControlGroupV4>();
        for (int i = 1; i <= 16; i++)
            groups16.Add(Fixtures.ValidInfoGroup("g" + i.ToString("00", CultureInfo.InvariantCulture),
                "Group " + i.ToString("00", CultureInfo.InvariantCulture)));
        HubDeploymentRecord sixteen = Fixtures.RecordFromGroups(
            "sixteen-slot", 7, "fan.provider", "Fan Controls", 100, groups16);
        ControlDraftRecord extra = Fixtures.ReadyInfoRow("extra_group", "Extra group");
        DeploymentTarget? over = ApprovedDeploymentComposer.ResolveTarget(extra, "fan.provider", new[] { sixteen });
        Check(over != null && over.IsMerge && !over.ReplacesGroup && over.GroupCount == 17 &&
              over.ExceedsGroupLimit,
            "appending a 17th group is flagged before compose");
        DeploymentComposeResult overResult = ApprovedDeploymentComposer.Compose(
            extra, Fixtures.InputForTarget(over!));
        Check(!overResult.Ok && overResult.Request == null && overResult.Error?.Code == "too_many_groups",
            "17th group rejected locally with too_many_groups");
        ControlDraftRecord replaceDraft = Fixtures.ReadyInfoRow("g05", "Replaced 05");
        DeploymentTarget? replace = ApprovedDeploymentComposer.ResolveTarget(
            replaceDraft, "fan.provider", new[] { sixteen });
        Check(replace != null && replace.IsMerge && replace.ReplacesGroup && replace.GroupCount == 16 &&
              !replace.ExceedsGroupLimit,
            "replacing an existing group at 16 keeps count and is allowed");
        DeploymentComposeResult replaceResult = ApprovedDeploymentComposer.Compose(
            replaceDraft, Fixtures.InputForTarget(replace!));
        Check(replaceResult.Ok && replaceResult.Request != null &&
              replaceResult.Request.Blueprint.Groups.Count == 16 &&
              replaceResult.Request.Blueprint.Groups[4].Id == "g05" &&
              replaceResult.Request.Blueprint.Groups[4].Title == "Replaced 05" &&
              replaceResult.Request.Blueprint.Groups[3].Id == "g04" &&
              replaceResult.Request.Blueprint.Groups[5].Id == "g06" &&
              replaceResult.Request.Blueprint.Groups.Select(g => g.Id).Distinct(StringComparer.Ordinal).Count() == 16,
            "16-group replacement stays unique and ordered");

        HubDeploymentRecord fifteen = Fixtures.RecordFromGroups(
            "fifteen-slot", 2, "fan.provider", "Fan Controls", 100, groups16.Take(15));
        DeploymentTarget? toSixteen = ApprovedDeploymentComposer.ResolveTarget(
            extra, "fan.provider", new[] { fifteen });
        Check(toSixteen != null && toSixteen.GroupCount == 16 && !toSixteen.ExceedsGroupLimit,
            "15 existing + 1 new = 16 allowed");
        DeploymentComposeResult toSixteenResult = ApprovedDeploymentComposer.Compose(
            extra, Fixtures.InputForTarget(toSixteen!));
        Check(toSixteenResult.Ok && toSixteenResult.Request != null &&
              toSixteenResult.Request.Blueprint.Groups.Count == 16,
            "16th group appends successfully");

        HubDeploymentRecord seventeen = Fixtures.RecordFromGroups(
            "seventeen-slot", 1, "fan.provider", "Fan Controls", 100,
            groups16.Append(Fixtures.ValidInfoGroup("g17", "Group 17")));
        DeploymentTarget? overExistingTarget = ApprovedDeploymentComposer.ResolveTarget(
            extra, "fan.provider", new[] { seventeen });
        Check(overExistingTarget != null && overExistingTarget.GroupCount == 18 &&
              overExistingTarget.ExceedsGroupLimit,
            "existing oversized deployment flagged");
        DeploymentComposeResult overExisting = ApprovedDeploymentComposer.Compose(
            extra, Fixtures.InputForTarget(overExistingTarget!));
        Check(!overExisting.Ok && overExisting.Error?.Code == "too_many_groups",
            "existing >16 groups rejected with too_many_groups");

        // Duplicate ids may only occur through replacement; duplicate existing ids are rejected.
        HubDeploymentRecord dupExisting = Fixtures.RecordFromGroups(
            "dup-slot", 1, "fan.provider", "Fan Controls", 100,
            new[] { Fixtures.ValidInfoGroup("dup"), Fixtures.ValidInfoGroup("dup") });
        DeploymentTarget? dupTarget = ApprovedDeploymentComposer.ResolveTarget(
            Fixtures.ReadyInfoRow("dup"), "fan.provider", new[] { dupExisting });
        Check(dupTarget != null && dupTarget.ReplacesGroup && dupTarget.GroupCount == 2,
            "duplicate target flagged as replacement");
        DeploymentComposeResult dupResult = ApprovedDeploymentComposer.Compose(
            Fixtures.ReadyInfoRow("dup"), Fixtures.InputForTarget(dupTarget!));
        Check(!dupResult.Ok && dupResult.Error?.Code == "duplicate_id",
            "duplicate existing group ids rejected");

        // Provider/title/order validation and target consistency on merge.
        DeploymentTarget baseTarget = ApprovedDeploymentComposer.ResolveTarget(
            newDraft, "fan.provider", new[] { existing })!;
        DeploymentApprovalInput good = Fixtures.InputForTarget(baseTarget);
        DeploymentComposeResult Bad(DeploymentApprovalInput inp) =>
            ApprovedDeploymentComposer.Compose(newDraft, inp);
        Check(Bad(good with { ProviderId = "" }).Error?.Code == "invalid_provider_id",
            "empty provider rejected on merge");
        Check(Bad(good with { ProviderId = "Fan" }).Error?.Code == "invalid_provider_id",
            "bad provider rejected on merge");
        Check(Bad(good with { ProviderTitle = "" }).Error?.Code == "invalid_provider_title",
            "bad title rejected on merge");
        Check(Bad(good with { ProviderOrder = 1001 }).Error?.Code == "invalid_order",
            "order > 1000 rejected on merge");
        Check(Bad(good with { ProviderOrder = -1001 }).Error?.Code == "invalid_order",
            "order < -1000 rejected on merge");
        Check(Bad(good with { BaseRevision = 4 }).Error?.Code == "invalid_revision",
            "base mismatch with existing rejected");
        Check(Bad(good with { DeploymentId = "other-slot" }).Error?.Code == "invalid_deployment_id",
            "deploymentId mismatch with existing rejected");
        DeploymentComposeResult rebind = Bad(good with
        {
            ProviderId = "manual.provider",
            ProviderTitle = "Manual Provider",
            ProviderOrder = 20,
        });
        Check(rebind.Ok && rebind.Request != null &&
              rebind.Request.Blueprint.Provider.Id == "manual.provider" &&
              rebind.Request.Blueprint.Provider.Title == "Manual Provider" &&
              rebind.Request.Blueprint.Provider.Order == 20 &&
              rebind.Request.Blueprint.Groups.Count == 3,
            "existing slot may rebind to another valid provider while preserving groups");
        DeploymentComposeResult freshManual = ApprovedDeploymentComposer.Compose(
            newDraft, Fixtures.DefaultInput(providerId: "manual.provider", providerTitle: "Manual Provider", providerOrder: 20));
        Check(freshManual.Ok && freshManual.Request != null &&
              freshManual.Request.Blueprint.Provider.Id == "manual.provider" &&
              freshManual.Request.Blueprint.Groups.Count == 1 &&
              freshManual.Request.Revision == 1,
            "valid unregistered provider id creates a new slot");

        HubDeploymentRecord retiredExisting = Fixtures.RecordFromGroups(
            "fan-retired", 2, "fan.provider", "Fan Controls", 100, new[] { existingInfo }, "retired");
        Check(ApprovedDeploymentComposer.Compose(newDraft, Fixtures.DefaultInput() with
        {
            DeploymentId = "fan-retired",
            BaseRevision = 2,
            ExistingDeployment = retiredExisting,
        }).Error?.Code == "deployment_retired", "retired existing target rejected with deployment_retired");

        HubDeploymentRecord zeroExisting = Fixtures.RecordFromGroups(
            "zero-slot", 0, "fan.provider", "Fan Controls", 100, new[] { existingInfo });
        Check(ApprovedDeploymentComposer.Compose(newDraft, Fixtures.DefaultInput() with
        {
            DeploymentId = "zero-slot",
            ExistingDeployment = zeroExisting,
        }).Error?.Code == "invalid_revision", "existing revision 0 rejected with invalid_revision");

        ControlGroupV4 invalidExisting = new()
        {
            Id = "broken", Title = "Broken", Template = "v4.info_row",
            Items = Array.Empty<ControlItemV4>(),
        };
        HubDeploymentRecord broken = Fixtures.RecordFromGroups(
            "broken-slot", 1, "fan.provider", "Fan Controls", 100, new[] { invalidExisting });
        DeploymentComposeResult brokenResult = ApprovedDeploymentComposer.Compose(newDraft, new DeploymentApprovalInput
        {
            DeploymentId = "broken-slot", ProviderId = "fan.provider", ProviderTitle = "Fan Controls",
            ProviderOrder = 100, BaseRevision = 1, ExistingDeployment = broken,
            ApprovedAt = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero),
        });
        Check(!brokenResult.Ok && brokenResult.Error?.Code == "validation_failed",
            "invalid existing group rejected by validator");
        await Task.CompletedTask;
    }

    private static string SerializeSingleGroup(ControlGroupV4 group)
    {
        var probe = new DeploymentPutRequest
        {
            DeploymentId = "probe",
            Revision = 1,
            BaseRevision = 0,
            ApprovedAt = "2026-12-28T12:00:00.000Z",
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding { Id = "fan.provider", Title = "Fan Controls", Order = 100 },
                Groups = new[] { group },
            },
        };
        using JsonDocument doc = JsonDocument.Parse(DeploymentRequestJson.Serialize(probe));
        return doc.RootElement.GetProperty("blueprint").GetProperty("groups")[0].GetRawText();
    }

    // ------------------------------------------------------------------ client helpers
    private static string NewTempDir(string label)
    {
        string dir = Path.Combine(Path.GetTempPath(), "wcb-v4-deploy-tests",
            label + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
    }

    private static string DiscoveryJson(
        int port, string? manageToken = Fixtures.ManageToken, string? url = null, int api = 2)
    {
        var obj = new JsonObject
        {
            ["api"] = api,
            ["proto"] = 2,
            ["hubInstanceId"] = Fixtures.HubInstanceId,
            ["url"] = url ?? "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture),
            ["port"] = port,
            ["token"] = Fixtures.TokenValue,
            ["readToken"] = Fixtures.ReadToken,
            ["pid"] = 1234,
            ["startedAt"] = 1766966400.125,
            ["leaseTtlSec"] = 6.0,
            ["schemaVersion"] = 2,
            ["catalogVersion"] = "2026.12.27.1",
            ["catalogHash"] = new string('f', 64),
            ["catalogAvailable"] = true,
            ["runtime"] = "wincontrolbar-hub-native",
            ["runtimeVersion"] = "0.1.0",
        };
        if (manageToken != null) obj["manageToken"] = manageToken;
        return obj.ToJsonString();
    }

    private static string WriteHub(string dir, string json, string fileName = "hub.json")
    {
        string path = Path.Combine(dir, fileName);
        File.WriteAllText(path, json, new UTF8Encoding(false));
        return path;
    }

    private static async Task WithServer(
        Func<CapturedControlRequest, CancellationToken, Task<FakeControlResponse>> handler,
        Func<FakeControlServer, string, Task> body)
    {
        string dir = NewTempDir("srv");
        await using var server = new FakeControlServer(handler);
        try
        {
            string hubPath = WriteHub(dir, DiscoveryJson(server.Port));
            await body(server, hubPath);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static void CheckAuth(CapturedControlRequest request, string expectedMethod, string expectedPath,
        int expectedPort)
    {
        Check(request.Method == expectedMethod, "method " + expectedMethod + ", got " + request.Method);
        Check(request.Path == expectedPath, "path " + expectedPath + ", got " + request.Path);
        Check(request.Header("Authorization") == "Bearer " + Fixtures.ManageToken,
            "Authorization header uses manageToken bearer");
        Check(request.Header("Host") == "127.0.0.1:" + expectedPort.ToString(CultureInfo.InvariantCulture),
            "Host header is loopback hub port");
    }

    // ------------------------------------------------------------------ client tests
    private static async Task TestDiscoveryFailures()
    {
        string dir = NewTempDir("disc");
        try
        {
            using (var client = new HubControlClient(Path.Combine(dir, "missing.json")))
            {
                HubControlResult<HubStatusView> missing = await client.GetStatusAsync();
                Check(!missing.Ok && missing.Error?.Code == "no_hub_discovery", "missing discovery");
            }

            await using var server = new FakeControlServer((_, _) =>
                Task.FromResult(FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString())));

            string oldHub = WriteHub(dir, DiscoveryJson(server.Port, manageToken: null), "old.json");
            using (var client = new HubControlClient(oldHub))
            {
                HubControlResult<HubStatusView> old = await client.GetStatusAsync();
                Check(!old.Ok && old.Error?.Code == "manage_unavailable",
                    "old Python hub without manageToken -> manage_unavailable, got " + old.Error?.Code);
                HubControlResult<IReadOnlyList<HubDeploymentRecord>> list = await client.ListDeploymentsAsync();
                Check(!list.Ok && list.Error?.Code == "manage_unavailable", "old hub list unavailable");
            }
            Check(server.Requests.Length == 0, "no request sent to old hub");

            foreach (var (name, json) in new[]
                     {
                         ("external-url", DiscoveryJson(server.Port, url: "http://192.168.1.50:" + server.Port)),
                         ("localhost-url", DiscoveryJson(server.Port, url: "http://localhost:" + server.Port)),
                         ("port-mismatch", DiscoveryJson(server.Port, url: "http://127.0.0.1:" + (server.Port + 1))),
                         ("bad-token", DiscoveryJson(server.Port, manageToken: "not-a-token")),
                         ("bad-api", DiscoveryJson(server.Port, api: 1)),
                         ("bad-port", DiscoveryJson(server.Port).Replace("\"port\":" + server.Port, "\"port\":70000")),
                         ("bad-json", "{ this is not json"),
                         ("duplicate-keys", "{\"api\":2,\"api\":2}"),
                     })
            {
                string path = WriteHub(dir, json, name + ".json");
                using var client = new HubControlClient(path);
                HubControlResult<HubStatusView> result = await client.GetStatusAsync();
                Check(!result.Ok && result.Error?.Code == "invalid_discovery",
                    name + " -> invalid_discovery, got " + result.Error?.Code);
            }
            string hugePath = WriteHub(dir, new string(' ', 70 * 1024), "huge.json");
            using (var client = new HubControlClient(hugePath))
            {
                HubControlResult<HubStatusView> huge = await client.GetStatusAsync();
                Check(!huge.Ok && huge.Error?.Code == "invalid_discovery", "oversized discovery rejected");
            }
            string bomPath = Path.Combine(dir, "bom.json");
            File.WriteAllBytes(bomPath, new byte[] { 0xEF, 0xBB, 0xBF }
                .Concat(Encoding.UTF8.GetBytes(DiscoveryJson(server.Port))).ToArray());
            using (var client = new HubControlClient(bomPath))
            {
                HubControlResult<HubStatusView> bom = await client.GetStatusAsync();
                Check(!bom.Ok && bom.Error?.Code == "invalid_discovery", "BOM discovery rejected");
            }
            Check(server.Requests.Length == 0, "malformed discovery never sends a request");

            string emptyTokenPath = WriteHub(dir, DiscoveryJson(server.Port, manageToken: ""), "empty-token.json");
            using (var client = new HubControlClient(emptyTokenPath))
            {
                HubControlResult<HubStatusView> emptyToken = await client.GetStatusAsync();
                Check(!emptyToken.Ok && emptyToken.Error?.Code == "manage_unavailable",
                    "empty manageToken -> manage_unavailable");
            }
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task TestStatusAndHeaders()
    {
        await WithServer(
            (_, _) => Task.FromResult(FakeControlResponse.Json(200, Fixtures.StatusObject(
                ("beta.tool", false, false),
                ("fan.provider", true, true),
                ("quiet.provider", false, true)).ToJsonString())),
            async (server, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                HubControlResult<HubStatusView> result = await client.GetStatusAsync();
                Check(result.Ok && result.Value != null, "status ok, got " + result.Error?.Code);
                Check(server.Requests.Length == 1, "one status request");
                CheckAuth(server.Requests[0], "GET", "/control/v1/status", server.Port);
                Check(server.Requests[0].Body.Length == 0, "GET has no body");

                HubStatusView status = result.Value!;
                Check(status.Name == "wincontrolbar-hub-native" && status.Runtime == "csharp" &&
                      status.RuntimeVersion == "0.1.0" && status.RuntimeApiVersion == 1, "status identity");
                Check(status.Pid == 12345 && status.StartedAt == 1766966400.125 &&
                      status.UptimeSec == 12.345 && status.LeaseTtlSec == 6.0, "status numbers");
                Check(status.Hook.Enabled && !status.Hook.Injected && status.Hook.TargetPid == null, "hook status");
                Check(status.Deployments.Active == 1 && status.Deployments.Retired == 0 &&
                      status.Deployments.RevisionsRetained == 3, "deployment counts");
                Check(status.Providers.Count == 3, "provider count");
                Check(status.Providers[0].Id == "beta.tool" && !status.Providers[0].Registered &&
                      !status.Providers[0].Online, "unregistered provider parsed");
                Check(status.Providers[1].Id == "fan.provider" && status.Providers[1].Registered &&
                      status.Providers[1].Online && status.Providers[1].LeaseEpoch == 3, "registered provider parsed");
                Check(status.Providers[2].Id == "quiet.provider" && status.Providers[2].Registered &&
                      !status.Providers[2].Online && status.Providers[2].LeaseExpiresAt == null,
                    "registered offline provider parsed");
                Check(status.Catalog.V4Available && status.Catalog.V4Version == "2026.12.27.1" &&
                      !status.Catalog.LegacyAvailable, "catalog status");

                string serialized = JsonSerializer.Serialize(status);
                Check(!serialized.Contains(Fixtures.ManageToken, StringComparison.Ordinal) &&
                      !serialized.Contains(Fixtures.ReadToken, StringComparison.Ordinal) &&
                      !serialized.Contains(Fixtures.TokenValue, StringComparison.Ordinal),
                    "status DTO never carries credentials");
                Check(!serialized.Contains("stateDir", StringComparison.Ordinal) &&
                      !serialized.Contains("AppData", StringComparison.Ordinal),
                    "status DTO drops stateDir");
                Check(typeof(HubStatusView).GetProperties().All(p =>
                        !p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase) &&
                        !p.Name.Contains("StateDir", StringComparison.OrdinalIgnoreCase)),
                    "HubStatusView has no token/stateDir properties");
                Check(typeof(HubProviderStatusView).GetProperties().All(p =>
                        !p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase)),
                    "provider status has no token property");
            });
    }

    private static async Task TestDeploy201And200()
    {
        ControlDraftRecord draft = Fixtures.ReadyInfoRow();
        DeploymentPutRequest request = ApprovedDeploymentComposer.Compose(
            draft, Fixtures.DefaultInput()).Request!;
        int call = 0;
        await WithServer(
            (_, _) =>
            {
                int index = Interlocked.Increment(ref call);
                return Task.FromResult(index == 1
                    ? FakeControlResponse.Json(201, new JsonObject
                    {
                        ["ok"] = true,
                        ["deployment"] = Fixtures.RecordObject("draft_info", 1),
                    })
                    : FakeControlResponse.Json(200, new JsonObject
                    {
                        ["ok"] = true,
                        ["deployment"] = Fixtures.RecordObject("draft_info", 2),
                    }));
            },
            async (server, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                HubControlResult<HubDeploymentRecord> first = await client.DeployAsync(request);
                Check(first.Ok && first.Value != null, "201 accepted, got " + first.Error?.Code);
                Check(first.Value!.DeploymentId == "draft_info" && first.Value.Revision == 1 &&
                      first.Value.Status == "active" && first.Value.IsActive, "201 record parsed");
                Check(first.Value.Blueprint.Provider.Id == "fan.provider" &&
                      first.Value.Blueprint.Groups.Count == 1 &&
                      first.Value.Blueprint.Groups[0].Items.Count == 4, "record blueprint validated/parsed");
                Check(server.Requests.Length == 1, "first request captured");
                CapturedControlRequest sent = server.Requests[0];
                CheckAuth(sent, "PUT", "/control/v1/deployments/draft_info", server.Port);
                Check(sent.Header("Content-Type")?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true,
                    "PUT Content-Type application/json");
                Check(sent.Header("Authorization") != "Bearer " + Fixtures.ReadToken &&
                      sent.Header("Authorization") != "Bearer " + Fixtures.TokenValue,
                    "PUT does not use read/provider token");
                Check(sent.BodyText == Encoding.UTF8.GetString(DeploymentRequestJson.Serialize(request)),
                    "PUT body equals closed request JSON");
                Check(!sent.BodyText.Contains("draftSchemaVersion", StringComparison.Ordinal), "PUT body has no draft schema version");
                using JsonDocument sentDoc = JsonDocument.Parse(sent.Body);
                CheckKeys(sentDoc.RootElement, "$", new[] { "deploymentId", "revision", "baseRevision", "approvedAt", "approvedBy", "blueprint" });
                JsonElement sentItem = sentDoc.RootElement.GetProperty("blueprint").GetProperty("groups")[0].GetProperty("items")[0];
                Check(sentItem.GetProperty("stateRev").GetInt64() == 0, "sent item stateRev 0");

                DeploymentPutRequest upgrade = ApprovedDeploymentComposer.Compose(
                    draft, Fixtures.DefaultInput(baseRevision: 1)).Request!;
                HubControlResult<HubDeploymentRecord> second = await client.DeployAsync(upgrade);
                Check(second.Ok && second.Value != null && second.Value.Revision == 2, "200 accepted");
                Check(server.Requests.Length == 2, "second request captured");
                CheckAuth(server.Requests[1], "PUT", "/control/v1/deployments/draft_info", server.Port);
                using JsonDocument upDoc = JsonDocument.Parse(server.Requests[1].Body);
                Check(upDoc.RootElement.GetProperty("revision").GetInt64() == 2 &&
                      upDoc.RootElement.GetProperty("baseRevision").GetInt64() == 1, "upgrade revision fields");
            });
    }

    private static async Task TestGetListRollbackRetire()
    {
        await WithServer(
            (request, _) =>
            {
                string key = request.Method + " " + request.Path;
                return key switch
                {
                    "GET /control/v1/deployments" => Task.FromResult(FakeControlResponse.Json(200, new JsonObject
                    {
                        ["deployments"] = new JsonArray(
                            Fixtures.RecordObject("fan-a", 1, order: 20),
                            Fixtures.RecordObject("fan-b", 2, providerId: "fan.b", providerTitle: "Fan B", order: 10)),
                    })),
                    "GET /control/v1/deployments/fan-a" => Task.FromResult(FakeControlResponse.Json(200, new JsonObject
                    {
                        ["deployment"] = Fixtures.RecordObject("fan-a", 1),
                    })),
                    "GET /control/v1/deployments/fan-a?revision=2" => Task.FromResult(FakeControlResponse.Json(200, new JsonObject
                    {
                        ["deployment"] = Fixtures.RecordObject("fan-a", 2),
                    })),
                    "POST /control/v1/deployments/fan-a/rollback" => Task.FromResult(FakeControlResponse.Json(200, new JsonObject
                    {
                        ["ok"] = true,
                        ["deployment"] = Fixtures.RecordObject("fan-a", 3, rollbackOf: 1),
                    })),
                    "POST /control/v1/deployments/fan-a/retire" => Task.FromResult(FakeControlResponse.Json(200, new JsonObject
                    {
                        ["ok"] = true,
                        ["deployment"] = Fixtures.RecordObject("fan-a", 3, status: "retired"),
                    })),
                    _ => Task.FromResult(FakeControlResponse.Json(404,
                        "{\"error\":{\"code\":\"unknown_deployment\",\"message\":\"deployment does not exist\"}}")),
                };
            },
            async (server, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                HubControlResult<IReadOnlyList<HubDeploymentRecord>> list = await client.ListDeploymentsAsync();
                Check(list.Ok && list.Value != null && list.Value.Count == 2, "list ok");
                Check(list.Value![0].DeploymentId == "fan-a" && list.Value[1].DeploymentId == "fan-b",
                    "list records parsed in order");
                Check(list.Value[1].Blueprint.Provider.Id == "fan.b" &&
                      list.Value[1].Blueprint.Provider.Title == "Fan B" &&
                      list.Value[1].Blueprint.Provider.Order == 10, "list provider bindings parsed");
                CheckAuth(server.Requests[0], "GET", "/control/v1/deployments", server.Port);

                HubControlResult<HubDeploymentRecord> get = await client.GetDeploymentAsync("fan-a");
                Check(get.Ok && get.Value?.Revision == 1, "get deployment");
                CheckAuth(server.Requests[1], "GET", "/control/v1/deployments/fan-a", server.Port);

                HubControlResult<HubDeploymentRecord> history = await client.GetDeploymentAsync("fan-a", 2);
                Check(history.Ok && history.Value?.Revision == 2, "get deployment history revision");
                CheckAuth(server.Requests[2], "GET", "/control/v1/deployments/fan-a?revision=2", server.Port);

                HubControlResult<HubDeploymentRecord> rollback = await client.RollbackAsync("fan-a", 2, 1);
                Check(rollback.Ok && rollback.Value?.Revision == 3 && rollback.Value.RollbackOf == 1, "rollback ok");
                CapturedControlRequest rollbackReq = server.Requests[3];
                CheckAuth(rollbackReq, "POST", "/control/v1/deployments/fan-a/rollback", server.Port);
                Check(rollbackReq.BodyText == "{\"baseRevision\":2,\"toRevision\":1}", "rollback body exact");
                Check(rollbackReq.Header("Content-Type")?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true,
                    "rollback content type");

                HubControlResult<HubDeploymentRecord> retire = await client.RetireAsync("fan-a", 3);
                Check(retire.Ok && retire.Value?.Status == "retired" && !retire.Value.IsActive, "retire ok");
                CapturedControlRequest retireReq = server.Requests[4];
                CheckAuth(retireReq, "POST", "/control/v1/deployments/fan-a/retire", server.Port);
                Check(retireReq.BodyText == "{\"baseRevision\":3}", "retire body exact");

                HubControlResult<HubDeploymentRecord> unknown = await client.GetDeploymentAsync("missing-slot");
                Check(!unknown.Ok && unknown.Error?.Code == "unknown_deployment", "404 unknown_deployment mapped");

                int before = server.Requests.Length;
                Check((await client.GetDeploymentAsync("Bad Upper")).Error?.Code == "invalid_request", "bad id local reject");
                Check((await client.GetDeploymentAsync("fan-a", 0)).Error?.Code == "invalid_request", "bad revision local reject");
                Check((await client.RollbackAsync("fan-a", 1, 1)).Error?.Code == "invalid_request", "rollback same revision reject");
                Check((await client.RollbackAsync("fan-a", 0, 1)).Error?.Code == "invalid_request", "rollback base 0 reject");
                Check((await client.RetireAsync("fan-a", 0)).Error?.Code == "invalid_request", "retire base 0 reject");
                Check((await client.RetireAsync("bad id", 1)).Error?.Code == "invalid_request", "retire bad id reject");
                DeploymentPutRequest badRequest = new()
                {
                    DeploymentId = "Bad Upper", Revision = 1, BaseRevision = 0,
                    ApprovedAt = "2026-12-28T12:00:00Z", ApprovedBy = "local-operator",
                    Blueprint = new DeploymentBlueprintPayload(),
                };
                Check((await client.DeployAsync(badRequest)).Error?.Code == "invalid_request", "deploy bad id local reject");
                Check(server.Requests.Length == before, "local validation sends no requests");
            });
    }

    private static async Task TestErrorMapping()
    {
        string token = Fixtures.ManageToken;
        var queue = new Queue<FakeControlResponse>(new[]
        {
            FakeControlResponse.Json(401,
                "{\"error\":{\"code\":\"unauthorized\",\"message\":\"token " + token + " leaked\",\"path\":\"$.token\"}}"),
            FakeControlResponse.Json(403,
                "{\"error\":{\"code\":\"token_role_forbidden\",\"message\":\"role\",\"path\":\"$\"}}"),
            FakeControlResponse.Json(409,
                "{\"error\":{\"code\":\"revision_conflict\",\"message\":\"conflict\",\"path\":\"$.baseRevision\",\"currentRevision\":7}}"),
            FakeControlResponse.Json(422,
                "{\"error\":{\"code\":\"unknown_field\",\"message\":\"unknown\",\"path\":\"$.blueprint.groups[0].items[0].props.label\"}}"),
            FakeControlResponse.Json(404,
                "{\"error\":{\"code\":\"unknown_deployment\",\"message\":\"missing\"}}"),
            FakeControlResponse.Json(500,
                "{\"error\":{\"code\":\"deployment_store_failed\",\"message\":\"disk failed\"}}"),
            FakeControlResponse.Json(422,
                "{\"error\":{\"code\":\"bad code <" + token + ">\",\"message\":\"echo " + token +
                "\",\"path\":\"C:\\\\Users\\\\secret\\\\hub.json\",\"currentRevision\":-4}}"),
            FakeControlResponse.Json(500, "<html>raw failure " + token + "</html>"),
            FakeControlResponse.Json(422,
                "{\"error\":{\"code\":\"bad_request\",\"code\":\"bad_request\",\"message\":\"dup\"}}"),
            FakeControlResponse.Json(409,
                "{\"error\":{\"code\":\"revision_conflict\",\"message\":\"conflict\",\"currentRevision\":5}}"),
        });
        await WithServer(
            (_, _) => Task.FromResult(queue.Dequeue()),
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);

                HubControlResult<HubStatusView> r1 = await client.GetStatusAsync();
                Check(!r1.Ok && r1.Error?.Code == "unauthorized" && r1.Error.HttpStatus == 401, "401 unauthorized");
                Check(r1.Error!.Path == "$.token", "401 path preserved when safe");
                Check(r1.Error.Message == "The management credential was rejected." &&
                      !r1.Error.Message.Contains(token, StringComparison.Ordinal), "401 server message/token not copied");
                CheckSafeError(r1.Error);

                HubControlResult<HubStatusView> r2 = await client.GetStatusAsync();
                Check(!r2.Ok && r2.Error?.Code == "token_role_forbidden" && r2.Error.HttpStatus == 403, "403 role forbidden");

                HubControlResult<HubStatusView> r3 = await client.GetStatusAsync();
                Check(!r3.Ok && r3.Error?.Code == "revision_conflict" && r3.Error.CurrentRevision == 7 &&
                      r3.Error.Path == "$.baseRevision" && r3.Error.HttpStatus == 409, "409 conflict extras");

                HubControlResult<HubStatusView> r4 = await client.GetStatusAsync();
                Check(!r4.Ok && r4.Error?.Code == "unknown_field" &&
                      r4.Error.Path == "$.blueprint.groups[0].items[0].props.label" && r4.Error.HttpStatus == 422,
                    "422 path preserved");

                HubControlResult<HubStatusView> r5 = await client.GetStatusAsync();
                Check(!r5.Ok && r5.Error?.Code == "unknown_deployment" && r5.Error.HttpStatus == 404, "404 mapped");

                HubControlResult<HubStatusView> r6 = await client.GetStatusAsync();
                Check(!r6.Ok && r6.Error?.Code == "deployment_store_failed" && r6.Error.HttpStatus == 500, "500 mapped");

                HubControlResult<HubStatusView> r7 = await client.GetStatusAsync();
                Check(!r7.Ok && r7.Error?.Code == "validation_failed" && r7.Error.HttpStatus == 422,
                    "unsafe server code falls back by status");
                Check(r7.Error!.Path == null && r7.Error.CurrentRevision == null, "unsafe path/negative revision ignored");
                CheckSafeError(r7.Error);

                HubControlResult<HubStatusView> r8 = await client.GetStatusAsync();
                Check(!r8.Ok && r8.Error?.Code == "hub_error" && r8.Error.HttpStatus == 500, "non-JSON error fallback");
                CheckSafeError(r8.Error!);

                HubControlResult<HubStatusView> r9 = await client.GetStatusAsync();
                Check(!r9.Ok && r9.Error?.Code == "validation_failed", "duplicate-key error body falls back");
                CheckSafeError(r9.Error!);

                HubControlResult<HubStatusView> r10 = await client.GetStatusAsync();
                Check(!r10.Ok && r10.Error?.Code == "revision_conflict" &&
                      r10.Error.CurrentRevision == 5 && r10.Error.Path == null, "conflict without path");
            });
    }

    private static void CheckSafeError(HubControlError error)
    {
        Check(error.Message == HubControlError.FixedMessage(error.Code), "error message is fixed mapping");
        string serialized = JsonSerializer.Serialize(error);
        foreach (string secret in new[]
                 {
                     Fixtures.ManageToken, Fixtures.ReadToken, Fixtures.TokenValue,
                     "leaked", "secret", "C:\\\\Users", "echo ",
                 })
        {
            Check(!serialized.Contains(secret, StringComparison.Ordinal),
                "error object never contains " + secret);
        }
    }

    private static async Task TestRedirectProxyAndStrictJson()
    {
        int requests = 0;
        await WithServer(
            (request, _) =>
            {
                Interlocked.Increment(ref requests);
                if (request.Path == "/control/v1/status" && requests == 1)
                    return Task.FromResult(new FakeControlResponse(302, Array.Empty<byte>(), "/control/v1/deployments"));
                return Task.FromResult(FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString()));
            },
            async (server, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                HubControlResult<HubStatusView> redirect = await client.GetStatusAsync();
                Check(!redirect.Ok && redirect.Error?.HttpStatus == 302, "302 is not followed");
                Check(server.Requests.Length == 1 && server.Requests[0].Path == "/control/v1/status",
                    "redirect target never requested");
                Check(redirect.Error?.Code == "http_error", "302 mapped to safe code");

                // A configured proxy environment must not hijack the loopback call.
                string? oldHttp = Environment.GetEnvironmentVariable("HTTP_PROXY");
                string? oldHttps = Environment.GetEnvironmentVariable("HTTPS_PROXY");
                string? oldAll = Environment.GetEnvironmentVariable("ALL_PROXY");
                try
                {
                    Environment.SetEnvironmentVariable("HTTP_PROXY", "http://127.0.0.1:1");
                    Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://127.0.0.1:1");
                    Environment.SetEnvironmentVariable("ALL_PROXY", "http://127.0.0.1:1");
                    HubControlResult<HubStatusView> direct = await client.GetStatusAsync();
                    Check(direct.Ok, "UseProxy=false bypasses proxy env, got " + direct.Error?.Code);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("HTTP_PROXY", oldHttp);
                    Environment.SetEnvironmentVariable("HTTPS_PROXY", oldHttps);
                    Environment.SetEnvironmentVariable("ALL_PROXY", oldAll);
                }
            });

        // Strict response JSON / closed sets.
        JsonObject status = Fixtures.StatusObject();
        string statusJson = status.ToJsonString();
        byte[] withBom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(statusJson)).ToArray();

        JsonObject unknownField = Fixtures.StatusObject();
        unknownField["extra"] = true;
        JsonObject wrongType = Fixtures.StatusObject();
        wrongType["runtimeApiVersion"] = "1";
        string duplicateRoot = "{\"ok\":true," + statusJson[1..];
        string nonFinite = statusJson.Replace("\"uptimeSec\":12.345", "\"uptimeSec\":NaN", StringComparison.Ordinal);

        var queue = new Queue<FakeControlResponse>(new[]
        {
            new FakeControlResponse(200, withBom),
            FakeControlResponse.Json(200, duplicateRoot),
            FakeControlResponse.Json(200, unknownField.ToJsonString()),
            FakeControlResponse.Json(200, wrongType.ToJsonString()),
            FakeControlResponse.Json(200, nonFinite),
        });
        await WithServer(
            (_, _) => Task.FromResult(queue.Dequeue()),
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                for (int i = 0; i < 5; i++)
                {
                    HubControlResult<HubStatusView> bad = await client.GetStatusAsync();
                    Check(!bad.Ok && bad.Error?.Code == "invalid_response",
                        "strict response case " + i + " rejected, got " + bad.Error?.Code);
                }
            });

        // Deployment response with an extra top-level field is rejected too.
        await WithServer(
            (_, _) =>
            {
                var envelope = new JsonObject
                {
                    ["ok"] = true,
                    ["deployment"] = Fixtures.RecordObject("draft_info", 1),
                    ["extra"] = 1,
                };
                return Task.FromResult(FakeControlResponse.Json(201, envelope));
            },
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                DeploymentPutRequest request = ApprovedDeploymentComposer.Compose(
                    Fixtures.ReadyInfoRow(), Fixtures.DefaultInput()).Request!;
                HubControlResult<HubDeploymentRecord> result = await client.DeployAsync(request);
                Check(!result.Ok && result.Error?.Code == "invalid_response", "closed deployment envelope enforced");
            });
    }

    private static async Task TestTimeoutCancelOversize()
    {
        // Timeout followed by a healthy request on the same client.
        int calls = 0;
        await WithServer(
            async (_, ct) =>
            {
                int index = Interlocked.Increment(ref calls);
                if (index == 1)
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                    return FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString());
                }
                return FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString());
            },
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath, TimeSpan.FromMilliseconds(250));
                var watch = Stopwatch.StartNew();
                HubControlResult<HubStatusView> timeout = await client.GetStatusAsync();
                watch.Stop();
                Check(!timeout.Ok && timeout.Error?.Code == "timeout", "timeout mapped, got " + timeout.Error?.Code);
                Check(watch.ElapsedMilliseconds < 1500, "timeout bounded: " + watch.ElapsedMilliseconds);
                HubControlResult<HubStatusView> afterTimeout = await client.GetStatusAsync();
                Check(afterTimeout.Ok, "client remains usable after timeout");
            });

        calls = 0;
        await WithServer(
            async (_, ct) =>
            {
                int index = Interlocked.Increment(ref calls);
                if (index == 1)
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                    return FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString());
                }
                return FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString());
            },
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath, TimeSpan.FromMilliseconds(3000));
                using var cts = new CancellationTokenSource(80);
                HubControlResult<HubStatusView> canceled = await client.GetStatusAsync(cts.Token);
                Check(!canceled.Ok && canceled.Error?.Code == "canceled",
                    "cancellation mapped, got " + canceled.Error?.Code);
                HubControlResult<HubStatusView> afterCancel = await client.GetStatusAsync();
                Check(afterCancel.Ok, "client remains usable after cancel");
            });

        // Disposed client is a safe error and sends nothing.
        int disposedCalls = 0;
        await WithServer(
            (_, _) =>
            {
                Interlocked.Increment(ref disposedCalls);
                return Task.FromResult(FakeControlResponse.Json(200, Fixtures.StatusObject().ToJsonString()));
            },
            async (_, hubPath) =>
            {
                var client = new HubControlClient(hubPath);
                client.Dispose();
                HubControlResult<HubStatusView> disposed = await client.GetStatusAsync();
                Check(!disposed.Ok && disposed.Error?.Code == "disposed", "disposed error");
            });
        Check(disposedCalls == 0, "disposed client sends no request");

        // Oversized success and error bodies are bounded.
        var oversizeQueue = new Queue<FakeControlResponse>(new[]
        {
            new FakeControlResponse(200, Encoding.UTF8.GetBytes(new string(' ', 270000))),
            new FakeControlResponse(500, Encoding.UTF8.GetBytes(new string(' ', 270000))),
        });
        await WithServer(
            (_, _) => Task.FromResult(oversizeQueue.Dequeue()),
            async (_, hubPath) =>
            {
                using var client = new HubControlClient(hubPath);
                HubControlResult<HubStatusView> hugeSuccess = await client.GetStatusAsync();
                Check(!hugeSuccess.Ok && hugeSuccess.Error?.Code == "response_too_large",
                    "oversized success -> response_too_large, got " + hugeSuccess.Error?.Code);
                HubControlResult<HubStatusView> hugeError = await client.GetStatusAsync();
                Check(!hugeError.Ok && hugeError.Error?.Code == "hub_error",
                    "oversized error body falls back by status, got " + hugeError.Error?.Code);
            });
    }

    // ------------------------------------------------------------------ UI / model tests
    private static async Task TestPreviewModelApprovalGate()
    {
        foreach (ControlDraftRecord record in Fixtures.AllFiveReadyDrafts())
        {
            ControlDraftPreviewItem item = Fixtures.ToPreviewItem(record);
            ControlPreviewEntry entry = ControlPreviewBuilder.FromDraft(item);
            Check(entry.Previewable, "ready draft previewable: " + record.Envelope.Template);
            Check(entry.CanApproveAndDeploy, "ready + validation ok shows approval: " + record.Envelope.Template);
        }

        ControlDraftRecord ready = Fixtures.ReadyInfoRow();
        ControlDraftPreviewItem readyItem = Fixtures.ToPreviewItem(ready);
        ControlDraftPreviewItem draftStatus = new()
        {
            Id = readyItem.Id, Title = readyItem.Title, Template = readyItem.Template,
            Status = ControlDraftStatus.Draft, ValidationOk = true, Items = readyItem.Items,
        };
        Check(!ControlPreviewBuilder.FromDraft(draftStatus).CanApproveAndDeploy,
            "draft status hides approval even if validation ok");
        ControlDraftPreviewItem notValidated = new()
        {
            Id = readyItem.Id, Title = readyItem.Title, Template = readyItem.Template,
            Status = ControlDraftStatus.ReadyForReview, ValidationOk = null, Items = readyItem.Items,
        };
        Check(!ControlPreviewBuilder.FromDraft(notValidated).CanApproveAndDeploy,
            "ready without validation.ok hides approval");
        ControlDraftPreviewItem failedValidation = new()
        {
            Id = readyItem.Id, Title = readyItem.Title, Template = readyItem.Template,
            Status = ControlDraftStatus.ReadyForReview, ValidationOk = false, Items = readyItem.Items,
        };
        Check(!ControlPreviewBuilder.FromDraft(failedValidation).CanApproveAndDeploy,
            "ready with validation failed hides approval");
        ControlPreviewEntry published = ControlPreviewBuilder.FromPublished(
            new V4LiveProviderView { Id = "fan", Title = "Fan", Online = true, Order = 100 },
            new V4LiveGroupView { Id = "info", Title = "Info", Template = "v4.info_row", Items = Array.Empty<V4LiveItemView>() });
        Check(!published.CanApproveAndDeploy, "published entry never shows approval");
        await Task.CompletedTask;
    }

    private static async Task TestUiSourceContract()
    {
        string model = ReadSource("src/app-v3/Views/ControlPreviewModel.cs");
        Check(model.Contains("public bool CanApproveAndDeploy", StringComparison.Ordinal) &&
              model.Contains("IsApprovableDraft(Source, DraftStatus, DraftValidationOk)", StringComparison.Ordinal) &&
              model.Contains("source == ControlPreviewSource.ReviewDraft", StringComparison.Ordinal) &&
              model.Contains("ControlDraftStatus.ReadyForReview", StringComparison.Ordinal) &&
              model.Contains("validationOk == true", StringComparison.Ordinal),
            "preview model gates approval on draft ready_for_review + validation ok only");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        string grouping = ReadSource("src/app-v3/Views/DeployedProviderGroupModel.cs");

        string draftsState = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(draftsState.Contains("foreach (ControlPreviewEntry entry in _draftEntries)", StringComparison.Ordinal) &&
              draftsState.Contains("if (entry.CanApproveAndDeploy)", StringComparison.Ordinal) &&
              draftsState.Contains("CreateActionButton(L(\"cg_deploy_button\"))", StringComparison.Ordinal) &&
              draftsState.Contains("approveButton.Click += async (_, _) => await BeginApproveDeployAsync(draftId);", StringComparison.Ordinal) &&
              draftsState.Contains("V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)", StringComparison.Ordinal) &&
              !draftsState.Contains("host.Children.Add(preview)", StringComparison.Ordinal),
            "draft entry injects a conditional approval action into the card header");
        string entryMethod = ExtractMethodBody(renderer, "public static FrameworkElement BuildPreviewEntry(");
        Check(entryMethod.Contains("BuildCardHeader(entry, actions)", StringComparison.Ordinal) &&
              entryMethod.IndexOf("BuildCardHeader(entry, actions)", StringComparison.Ordinal) <
              entryMethod.IndexOf("BuildPreviewSurface(entry)", StringComparison.Ordinal) &&
              !ExtractMethodBody(renderer, "private static FrameworkElement BuildPreviewSurface(")
                  .Contains("actions", StringComparison.Ordinal),
            "approval action sits in the card header, outside the read-only preview surface");
        Check(Regex.Matches(page, @"\bnew\s+Button\b").Count == 1 &&
              page.Contains("private static Button CreateActionButton(string text) => new Button", StringComparison.Ordinal),
            "page creates action buttons only through its single button helper");
        Check(!Regex.IsMatch(page,
                @"\bnew\s+(ToggleButton|SplitButton|ToggleSwitch|Slider|CheckBox|RadioButton|HyperlinkButton)\b"),
            "page creates no other interactive controls");
        Check(page.Contains("if (!_draftItemsById.TryGetValue(draftId, out ControlDraftPreviewItem? draftItem)) return;", StringComparison.Ordinal) &&
              page.Contains("draftItem.Status != ControlDraftStatus.ReadyForReview || draftItem.ValidationOk != true", StringComparison.Ordinal),
            "click handler re-checks draft ready + validation ok");

        // The preview surface renderer itself stays non-interactive.
        Check(renderer.Contains("IsHitTestVisible = false", StringComparison.Ordinal) &&
              renderer.Contains("IsTabStop = false", StringComparison.Ordinal) &&
              renderer.Contains("private static T Static<T>(T element)", StringComparison.Ordinal),
            "preview renderer keeps all elements non-hit-testable/non-focusable");
        Check(!renderer.Contains("new Button", StringComparison.Ordinal) &&
              !renderer.Contains("new Slider", StringComparison.Ordinal) &&
              !renderer.Contains("new Toggle", StringComparison.Ordinal) &&
              !renderer.Contains("ContentDialog", StringComparison.Ordinal) &&
              !Regex.IsMatch(renderer, @"\b(Click|Tapped|SelectionChanged|TextChanged|PrimaryButtonClick)\s*\+="),
            "preview renderer has no approval/interactive controls or event handlers");
        Check(renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry, FrameworkElement? actions = null)", StringComparison.Ordinal) &&
              !renderer.Contains("CanApproveAndDeploy", StringComparison.Ordinal),
            "renderer does not own the approval action");

        // Dialog contract: summary, provider defaults, revision line, boundary explanation.
        Check(page.Contains("new ContentDialog", StringComparison.Ordinal) &&
              page.Contains("Title = L(\"cg_deploy_dialog_title\")", StringComparison.Ordinal) &&
              page.Contains("PrimaryButtonText = L(\"cg_deploy_confirm\")", StringComparison.Ordinal) &&
              page.Contains("CloseButtonText = L(\"cg_deploy_cancel\")", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_boundary", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_summary_fmt", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_new_revision_fmt", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_update_revision_fmt", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_replace_revision_fmt", StringComparison.Ordinal) &&
              page.Contains("cg_deploy_unavailable", StringComparison.Ordinal),
            "confirmation dialog structure and copy keys present");
        Check(page.Contains("provider.Registered", StringComparison.Ordinal) &&
              page.Contains("registered.Count > 0 ? registered[0] : \"\"", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.DefaultProviderOrder", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.DefaultApprovedBy", StringComparison.Ordinal),
            "provider defaults: first registered / manual fallback, title=providerId, order 100");
        Check(page.Contains("ApprovedDeploymentComposer.ResolveTarget(", StringComparison.Ordinal) &&
              page.Contains("DeploymentTarget? target = ApprovedDeploymentComposer.ResolveTarget(", StringComparison.Ordinal) &&
              page.Contains("ExistingDeployment = target.Existing", StringComparison.Ordinal) &&
              page.Contains("target.IsMerge", StringComparison.Ordinal) &&
              page.Contains("target.ReplacesGroup", StringComparison.Ordinal) &&
              page.Contains("target.GroupCount", StringComparison.Ordinal),
            "dialog resolves merge target from active deployments and passes it into composer input");
        Check(page.Contains("_deployHub.DeployAsync(composed.Request)", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.Compose(draftRecord, input)", StringComparison.Ordinal) &&
              page.Contains("HubControlCodes.RevisionConflict", StringComparison.Ordinal) &&
              page.Contains("RefreshDeploymentForIdAsync(target.DeploymentId)", StringComparison.Ordinal) &&
              page.Contains("await RefreshAsync(force: true);", StringComparison.Ordinal) &&
              page.Contains("ShowDeployNotice", StringComparison.Ordinal),
            "approval flow composes, deploys, handles CAS conflict, refreshes snapshot and shows notice");
        Check(page.Contains("RefreshDeployContextAsync()", StringComparison.Ordinal) &&
              page.Contains("_deployHub.GetStatusAsync()", StringComparison.Ordinal) &&
              page.Contains("_deployHub.ListDeploymentsAsync()", StringComparison.Ordinal),
            "status/deployments loaded in background without blocking preview");
        Check(page.Contains("_deployHub.RetireAsync(current.DeploymentId, current.Revision)", StringComparison.Ordinal) &&
              page.Contains("_deployHub.RollbackAsync(current.DeploymentId, current.Revision, target)", StringComparison.Ordinal),
            "management dialogs call RetireAsync/RollbackAsync with current revision and selected target");
        Check(grouping.Contains("DeploymentManagement.FindForProvider(activeDeployments, provider.Id, groupIds)", StringComparison.Ordinal) &&
              page.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal) &&
              page.Contains("V4ReadOnlyRenderer.BuildProviderDivider()", StringComparison.Ordinal) &&
              page.Contains("DeploymentManagement.CanRollback(deployment)", StringComparison.Ordinal) &&
              page.Contains("L(\"cg_manage_rollback_button\")", StringComparison.Ordinal) &&
              page.Contains("L(\"cg_manage_retire_button\")", StringComparison.Ordinal),
            "deployed provider groups expose management actions once from a matched active deployment record");
        Check(!page.Contains("RequestReview", StringComparison.Ordinal) &&
              !page.Contains("UpdateDraft", StringComparison.Ordinal) &&
              !page.Contains("ValidateDraft", StringComparison.Ordinal),
            "approval flow never mutates the draft store");
        Check(xaml.Contains("x:Name=\"SaDeployStatusText\"", StringComparison.Ordinal) &&
              xaml.Contains("x:Name=\"SaDeployedStatusText\"", StringComparison.Ordinal) &&
              Regex.Matches(xaml, "<Button\\b").Count == 2 &&
              Regex.Matches(xaml, "Click=\"").Count == 2,
            "XAML adds only a status TextBlock; only chrome buttons remain in XAML");

        // Client source contract.
        string client = ReadSource("src/app-v3/Services/HubControlClient.cs");
        Check(client.Contains("UseProxy = false", StringComparison.Ordinal) &&
              client.Contains("AllowAutoRedirect = false", StringComparison.Ordinal) &&
              client.Contains("AutomaticDecompression = DecompressionMethods.None", StringComparison.Ordinal) &&
              client.Contains("ConnectTimeout =", StringComparison.Ordinal) &&
              client.Contains("MaxResponseContentBufferSize = MaxResponseBytes", StringComparison.Ordinal),
            "client disables proxy/redirect/decompression and bounds timeout/response");
        Check(client.Contains("new AuthenticationHeaderValue(\"Bearer\", discovery.ManageToken)", StringComparison.Ordinal) &&
              client.Contains("relativePath.StartsWith(\"/control/v1/\", StringComparison.Ordinal)", StringComparison.Ordinal) &&
              client.Contains("\"http://127.0.0.1:\"", StringComparison.Ordinal) &&
              !client.Contains("https://", StringComparison.Ordinal),
            "client is loopback-HTTP only and puts manageToken only in Authorization header");
        Check(Regex.Matches(client, "http://127\\.0\\.0\\.1:").Count >= 2 &&
              !client.Contains("http://localhost", StringComparison.Ordinal) &&
              !client.Contains("http://0.0.0.0", StringComparison.Ordinal),
            "all HTTP URL templates are loopback 127.0.0.1 only");
        Check(client.Contains("HttpMethod.Put", StringComparison.Ordinal) &&
              client.Contains("HttpMethod.Post", StringComparison.Ordinal) &&
              client.Contains("\"/control/v1/status\"", StringComparison.Ordinal) &&
              client.Contains("\"/control/v1/deployments\"", StringComparison.Ordinal) &&
              client.Contains("\"/rollback\"", StringComparison.Ordinal) &&
              client.Contains("\"/retire\"", StringComparison.Ordinal) &&
              client.Contains("new[] { 200, 201 }", StringComparison.Ordinal),
            "client exposes status/list/get/put deploy(201/200)/rollback/retire routes");
        Check(client.Contains("manageToken", StringComparison.Ordinal) &&
              client.Contains("HubControlCodes.ManageUnavailable", StringComparison.Ordinal) &&
              client.Contains("private sealed class DiscoveryLoad", StringComparison.Ordinal),
            "client reads manageToken internally; old hub -> manage_unavailable");
        foreach (Type publicDto in new[]
                 {
                     typeof(HubStatusView), typeof(HubProviderStatusView), typeof(HubDeploymentRecord),
                     typeof(HubDeploymentCounts), typeof(HubCatalogStatus), typeof(HubHookStatus),
                     typeof(HubBridgeStatus), typeof(DeploymentPutRequest),
                 })
        {
            foreach (var property in publicDto.GetProperties())
            {
                Check(!property.Name.Contains("Token", StringComparison.OrdinalIgnoreCase) &&
                      !property.Name.Contains("StateDir", StringComparison.OrdinalIgnoreCase),
                    publicDto.Name + " exposes no token/stateDir property (" + property.Name + ")");
            }
        }
        Check(!client.Contains("Console.", StringComparison.Ordinal) &&
              !client.Contains("Debug.", StringComparison.Ordinal) &&
              !client.Contains("Trace.", StringComparison.Ordinal) &&
              !Regex.IsMatch(client, @"\bex\.(?:Message|ToString)\b"),
            "client never logs or exposes raw exceptions");

        // Composer source contract.
        string composer = ReadSource("src/app-v3/Drafting/ApprovedDeploymentComposer.cs");
        Check(composer.Contains("draft.Status != ControlDraftStatus.ReadyForReview", StringComparison.Ordinal) &&
              composer.Contains("draft.Validation == null", StringComparison.Ordinal) &&
              composer.Contains("!draft.Validation.Ok", StringComparison.Ordinal) &&
              composer.Contains("ControlV4Validator.ValidateGroup(groupBytes)", StringComparison.Ordinal) &&
              composer.Contains("writer.WriteNumber(\"stateRev\", 0)", StringComparison.Ordinal) &&
              composer.Contains("DefaultApprovedBy = \"local-operator\"", StringComparison.Ordinal) &&
              composer.Contains("MinProviderOrder = -1000", StringComparison.Ordinal) &&
              composer.Contains("MaxProviderOrder = 1000", StringComparison.Ordinal),
            "composer enforces readiness/validation, re-validates group, writes stateRev 0 and operator defaults");
        Check(!composer.Contains("CreateDraft", StringComparison.Ordinal) &&
              !composer.Contains("RequestReview", StringComparison.Ordinal) &&
              !composer.Contains("HttpClient", StringComparison.Ordinal) &&
              !composer.Contains("File.", StringComparison.Ordinal),
            "composer is pure logic with no store/network/file writes");
        await Task.CompletedTask;
    }

    private static HubDeploymentRecord DeploymentRecord(
        string id, long revision, string providerId, string status = "active", params string[] groupIds)
    {
        var groups = new List<ControlGroupV4>();
        foreach (string groupId in groupIds)
            groups.Add(new ControlGroupV4 { Id = groupId, Title = groupId, Template = "v4.info_row" });
        return new HubDeploymentRecord
        {
            DeploymentId = id,
            Revision = revision,
            Status = status,
            ApprovedAt = "2026-12-28T12:00:00.000Z",
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding { Id = providerId, Title = providerId, Order = 100 },
                Groups = groups.AsReadOnly(),
            },
        };
    }

    private static async Task TestDeploymentManagementHelpers()
    {
        HubDeploymentRecord alpha1 = DeploymentRecord("alpha-1", 1, "alpha", "active", "fan");
        HubDeploymentRecord alpha2 = DeploymentRecord("alpha-2", 2, "alpha", "active", "fan");
        HubDeploymentRecord beta = DeploymentRecord("beta-1", 4, "beta", "active", "night", "tile");
        HubDeploymentRecord retired = DeploymentRecord("retired-1", 3, "gamma", "retired", "old");

        Check(DeploymentManagement.FindForProvider(null, "alpha") == null, "null list -> no deployment");
        Check(DeploymentManagement.FindForProvider(Array.Empty<HubDeploymentRecord>(), "alpha") == null,
            "empty list -> no deployment");
        Check(DeploymentManagement.FindForProvider(new[] { alpha1 }, "") == null &&
              DeploymentManagement.FindForProvider(new[] { alpha1 }, null) == null,
            "empty provider id -> no deployment");
        Check(DeploymentManagement.FindForProvider(new[] { alpha1 }, "alpha") == alpha1,
            "single active provider match");
        Check(DeploymentManagement.FindForProvider(new[] { alpha1 }, "beta") == null,
            "provider mismatch -> no deployment");
        Check(DeploymentManagement.FindForProvider(new[] { retired }, "gamma") == null,
            "retired deployment never matches");
        Check(DeploymentManagement.FindForProvider(new[] { retired, beta }, "beta") == beta,
            "inactive records are skipped");
        Check(DeploymentManagement.FindForProvider(new[] { alpha1 }, "alpha", new[] { "different" }) == alpha1,
            "single provider match stays authoritative even if snapshot groups are stale");
        Check(DeploymentManagement.FindForProvider(new[] { alpha1, alpha2 }, "alpha", new[] { "fan" }) == null,
            "ambiguous duplicate provider matches offer no action");
        HubDeploymentRecord uniqueA = DeploymentRecord("dup-a", 1, "alpha", "active", "one");
        HubDeploymentRecord uniqueB = DeploymentRecord("dup-b", 2, "alpha", "active", "two");
        Check(DeploymentManagement.FindForProvider(new[] { uniqueA, uniqueB }, "alpha", new[] { "two" }) == uniqueB,
            "duplicate stale records resolve only by unique group-id match");
        Check(DeploymentManagement.FindForProvider(new[] { uniqueA, uniqueB }, "alpha", new[] { "one", "two" }) == null,
            "overlapping duplicate records stay ambiguous and safe");
        Check(DeploymentManagement.FindForProvider(new[] { uniqueA, uniqueB }, "alpha") == null,
            "duplicate records without group ids stay safe");

        Check(DeploymentManagement.FindActiveById(new[] { retired, beta }, "beta-1") == beta, "find active by id");
        Check(DeploymentManagement.FindActiveById(new[] { retired }, "retired-1") == null,
            "find active ignores retired");
        Check(DeploymentManagement.FindActiveById(new[] { beta }, "missing") == null, "find active missing id");

        Check(!DeploymentManagement.CanRollback(null) && !DeploymentManagement.CanRollback(alpha1) &&
              !DeploymentManagement.CanRollback(retired) && DeploymentManagement.CanRollback(alpha2) &&
              DeploymentManagement.CanRollback(beta),
            "rollback action only for active deployments with revision > 1");

        Check(DeploymentManagement.HistoryCandidateRevisions(1).Count == 0 &&
              DeploymentManagement.HistoryCandidateRevisions(0).Count == 0 &&
              DeploymentManagement.HistoryCandidateRevisions(-5).Count == 0,
            "revision <= 1 has no rollback history");
        Check(DeploymentManagement.HistoryCandidateRevisions(2).SequenceEqual(new long[] { 1 }),
            "revision 2 proposes only revision 1");
        Check(DeploymentManagement.HistoryCandidateRevisions(3).SequenceEqual(new long[] { 2, 1 }),
            "revision 3 proposes 2 then 1");
        IReadOnlyList<long> mid = DeploymentManagement.HistoryCandidateRevisions(33);
        Check(mid.Count == 31 && mid[0] == 32 && mid[^1] == 2,
            "revision 33 probes 31 bounded candidates newest first");
        IReadOnlyList<long> high = DeploymentManagement.HistoryCandidateRevisions(100);
        Check(high.Count == 31 && high[0] == 99 && high[^1] == 69,
            "high revision probes only the retained 31-window");
        Check(DeploymentManagement.HistoryCandidateRevisions(long.MaxValue).Count == 31,
            "overflow-adjacent current revision stays bounded");

        string expected = DateTimeOffset.Parse(
                "2026-12-28T12:00:00.000Z",
                CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal)
            .ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);
        Check(DeploymentManagement.FormatHistoryTime("2026-12-28T12:00:00.000Z") == expected &&
              expected.Length == 16,
            "history time is formatted in local short form");
        Check(DeploymentManagement.FormatHistoryTime(null) == "" &&
              DeploymentManagement.FormatHistoryTime("") == "" &&
              DeploymentManagement.FormatHistoryTime("not-a-time") == "",
            "unparseable history time returns empty without leaking raw text");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        Check(!page.Contains("Digest", StringComparison.Ordinal) &&
              !page.Contains("digest", StringComparison.Ordinal) &&
              page.Contains("DeploymentManagement.FormatHistoryTime(item.ApprovedAt)", StringComparison.Ordinal) &&
              page.Contains("item.RollbackOf is long rollbackOf", StringComparison.Ordinal),
            "history list shows revision/local time/rollback marker only, never digest");
        await Task.CompletedTask;
    }

    private static async Task TestDeploymentManagementUiContract()
    {
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");

        string retire = ExtractMethodBody(page, "private async Task ShowRetireDialogAsync(");
        Check(retire.Length > 0 &&
              retire.Contains("Title = L(\"cg_manage_retire_title\")", StringComparison.Ordinal) &&
              retire.Contains("PrimaryButtonText = L(\"cg_manage_retire_confirm\")", StringComparison.Ordinal) &&
              retire.Contains("CloseButtonText = L(\"cg_deploy_cancel\")", StringComparison.Ordinal) &&
              retire.Contains("DefaultButton = ContentDialogButton.Close", StringComparison.Ordinal) &&
              retire.Contains("L(\"cg_manage_retire_summary_fmt\")", StringComparison.Ordinal) &&
              retire.Contains("L(\"cg_manage_retire_provider_fmt\")", StringComparison.Ordinal) &&
              retire.Contains("L(\"cg_manage_retire_body\")", StringComparison.Ordinal),
            "retire confirmation dialog shows group/provider, boundary copy and safe Cancel default");
        Check(retire.Contains("_deployHub.RetireAsync(current.DeploymentId, current.Revision)", StringComparison.Ordinal) &&
              retire.Contains("MergeActiveDeployment(_activeDeployments, saved)", StringComparison.Ordinal) &&
              retire.Contains("L(\"cg_manage_retire_success_fmt\")", StringComparison.Ordinal) &&
              retire.Contains("ClearDeployNotice();", StringComparison.Ordinal) &&
              retire.Contains("await RefreshAfterDeployAsync();", StringComparison.Ordinal) &&
              retire.Contains("await RefreshDeployContextNowAsync();", StringComparison.Ordinal) &&
              retire.Contains("await RefreshDraftsAsync(force: false);", StringComparison.Ordinal),
            "successful retire updates local active list, refreshes snapshot/deployments/drafts and shows a short notice");
        Check(retire.Contains("args.Cancel = true;", StringComparison.Ordinal) &&
              retire.Contains("MapManageError(failure.Code)", StringComparison.Ordinal) &&
              retire.Contains("HubControlCodes.RevisionConflict", StringComparison.Ordinal) &&
              retire.Contains("RefreshDeploymentForIdAsync(current.DeploymentId)", StringComparison.Ordinal) &&
              retire.Contains("L(\"cg_manage_err_conflict\")", StringComparison.Ordinal) &&
              retire.Contains("current = latest;", StringComparison.Ordinal) &&
              retire.Contains("allowRetry = false;", StringComparison.Ordinal),
            "failed retire keeps the dialog open, maps errors safely and refreshes on revision conflict");

        string rollback = ExtractMethodBody(page, "private async Task ShowRollbackDialogAsync(");
        Check(rollback.Length > 0 &&
              rollback.Contains("Title = L(\"cg_manage_rollback_title\")", StringComparison.Ordinal) &&
              rollback.Contains("PrimaryButtonText = L(\"cg_manage_rollback_confirm\")", StringComparison.Ordinal) &&
              rollback.Contains("CloseButtonText = L(\"cg_deploy_cancel\")", StringComparison.Ordinal) &&
              rollback.Contains("DefaultButton = ContentDialogButton.Close", StringComparison.Ordinal) &&
              rollback.Contains("IsPrimaryButtonEnabled = false", StringComparison.Ordinal),
            "rollback dialog defaults to Cancel and starts with confirmation disabled");
        Check(rollback.Contains("DeploymentManagement.HistoryCandidateRevisions(targetCurrent)", StringComparison.Ordinal) &&
              rollback.Contains("_deployHub.GetDeploymentAsync(current.DeploymentId, revision)", StringComparison.Ordinal) &&
              rollback.Contains("\"unknown_revision\"", StringComparison.Ordinal) &&
              rollback.Contains("new RadioButtons", StringComparison.Ordinal) &&
              rollback.Contains("radios.SelectionChanged +=", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_rollback_desc_fmt\")", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_rollback_choose\")", StringComparison.Ordinal),
            "rollback dialog probes bounded retained history, ignores unknown_revision and lists selectable revisions");
        Check(rollback.Contains("_deployHub.RollbackAsync(current.DeploymentId, current.Revision, target)", StringComparison.Ordinal) &&
              rollback.Contains("MergeActiveDeployment(_activeDeployments, saved)", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_rollback_success_fmt\")", StringComparison.Ordinal) &&
              rollback.Contains("ClearDeployNotice();", StringComparison.Ordinal) &&
              rollback.Contains("await RefreshAfterDeployAsync();", StringComparison.Ordinal) &&
              rollback.Contains("await RefreshDeployContextNowAsync();", StringComparison.Ordinal),
            "rollback calls the client with current revision + target, refreshes live/deployments and shows a notice");
        Check(rollback.Contains("L(\"cg_manage_rollback_current_fmt\")", StringComparison.Ordinal) &&
              rollback.Contains("currentText.Text = string.Format(CultureInfo.CurrentCulture,", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_rollback_current_fmt\"), targetCurrent)", StringComparison.Ordinal),
            "rollback dialog identifies the current revision and refreshes that label on conflict");
        Check(page.Contains("private void ClearDeployNotice()", StringComparison.Ordinal) &&
              page.Contains("SaDeployStatusText.Visibility = Visibility.Collapsed;", StringComparison.Ordinal),
            "retire/rollback success clears the old approval notice so deployed state never contradicts live state");
        Check(rollback.Contains("args.Cancel = true;", StringComparison.Ordinal) &&
              rollback.Contains("HubControlCodes.RevisionConflict", StringComparison.Ordinal) &&
              rollback.Contains("await LoadHistoryAsync();", StringComparison.Ordinal) &&
              rollback.Contains("current = latest;", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_err_conflict\")", StringComparison.Ordinal) &&
              rollback.Contains("L(\"cg_manage_err_revision_missing\")", StringComparison.Ordinal),
            "rollback conflict/missing-revision failures refresh history and require explicit retry");

        string beginRetire = ExtractMethodBody(page, "private async Task BeginRetireAsync(string deploymentId)");
        string beginRollback = ExtractMethodBody(page, "private async Task BeginRollbackAsync(string deploymentId)");
        Check(beginRetire.Contains("DeploymentManagement.FindActiveById(_activeDeployments, deploymentId)", StringComparison.Ordinal) &&
              beginRetire.Contains("ShowRetireDialogAsync(record)", StringComparison.Ordinal) &&
              beginRollback.Contains("DeploymentManagement.FindActiveById(_activeDeployments, deploymentId)", StringComparison.Ordinal) &&
              beginRollback.Contains("DeploymentManagement.CanRollback(record)", StringComparison.Ordinal) &&
              beginRollback.Contains("ShowRollbackDialogAsync(record)", StringComparison.Ordinal) &&
              page.Contains("_approvalFlowActive || _manageFlowActive", StringComparison.Ordinal),
            "management actions start only from a current active record and are mutually exclusive with other dialogs");

        string renderLive = ExtractMethodBody(page, "private void RenderV4Live(V4LiveSnapshotView live)");
        Check(renderLive.Contains("IReadOnlyList<HubDeploymentRecord> deployments = _deploymentsListOk", StringComparison.Ordinal) &&
              renderLive.Contains("Array.Empty<HubDeploymentRecord>()", StringComparison.Ordinal) &&
              page.Contains("_deploymentsListOk = false;", StringComparison.Ordinal) &&
              page.Contains("RerenderDeployedForDeployments();", StringComparison.Ordinal) &&
              renderLive.Contains("DeployedProviderGrouping.FromLive(live, deployments)", StringComparison.Ordinal) &&
              renderLive.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal),
            "old/unavailable Hub hides management actions while live provider-grouped preview stays visible");
        Check(!page.Contains("Digest", StringComparison.Ordinal) &&
              !page.Contains("manageToken", StringComparison.Ordinal) &&
              !page.Contains("Authorization", StringComparison.Ordinal) &&
              !page.Contains("hub.json", StringComparison.Ordinal) &&
              !page.Contains("RemoveDraft", StringComparison.Ordinal) &&
              !page.Contains("DeleteDraft", StringComparison.Ordinal),
            "management UI surfaces no digest/token/path and never deletes drafts");

        string mapManage = ExtractMethodBody(page, "private static string MapManageError(");
        Check(mapManage.Length > 0 &&
              mapManage.Contains("HubControlCodes.ManageUnavailable", StringComparison.Ordinal) &&
              mapManage.Contains("HubControlCodes.RevisionConflict", StringComparison.Ordinal) &&
              mapManage.Contains("HubControlCodes.DeploymentRetired", StringComparison.Ordinal) &&
              mapManage.Contains("\"unknown_revision\"", StringComparison.Ordinal) &&
              mapManage.Contains("HubControlCodes.ProviderDeploymentConflict", StringComparison.Ordinal) &&
              mapManage.Contains("HubControlCodes.Unauthorized", StringComparison.Ordinal) &&
              mapManage.Contains("L(\"cg_manage_err_unavailable\")", StringComparison.Ordinal) &&
              mapManage.Contains("L(\"cg_manage_err_generic\")", StringComparison.Ordinal) &&
              !mapManage.Contains("Path", StringComparison.Ordinal),
            "management errors map to short user copy without tokens/paths");

        Check(xaml.Contains("SaPreviewSection", StringComparison.Ordinal) &&
              xaml.IndexOf("SaPreviewSection", StringComparison.Ordinal) <
              xaml.IndexOf("SaDeployedSection", StringComparison.Ordinal) &&
              !xaml.Contains("SaDescText", StringComparison.Ordinal) &&
              !xaml.Contains("SaPreviewNote", StringComparison.Ordinal) &&
              !xaml.Contains("SaDraftsNote", StringComparison.Ordinal),
            "page uses two short sections with no long explanatory copy");
        Check(!renderer.Contains("new Button", StringComparison.Ordinal) &&
              !renderer.Contains("ContentDialog", StringComparison.Ordinal) &&
              !renderer.Contains("RetireAsync", StringComparison.Ordinal) &&
              !renderer.Contains("RollbackAsync", StringComparison.Ordinal) &&
              renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry, FrameworkElement? actions = null)", StringComparison.Ordinal),
            "renderer stays passive and only hosts page-owned action elements in the card header");
        await Task.CompletedTask;
    }

    private static async Task TestDeployedProviderGroupsUiContract()
    {
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string renderer = ReadSource("src/app-v3/Views/V4ReadOnlyRenderer.cs");
        string xaml = ReadSource("src/app-v3/Views/SliderAreaPage.xaml");
        string grouping = ReadSource("src/app-v3/Views/DeployedProviderGroupModel.cs");

        V4LiveGroupView Group(string id, string template = "v4.info_row") =>
            new() { Id = id, Title = id, Template = template };
        HubDeploymentRecord Deployment(string deploymentId, string providerId, string title, int order,
            params ControlGroupV4[] groups) => new()
        {
            DeploymentId = deploymentId,
            Revision = 1,
            Status = "active",
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding { Id = providerId, Title = title, Order = order },
                Groups = groups,
            },
        };
        ControlGroupV4 BlueprintGroup(string id) => new() { Id = id, Title = id, Template = "v4.info_row" };

        // Single provider -> one bucket, one provider line/header, one action host.
        var singleLive = new V4LiveSnapshotView
        {
            Providers = new[]
            {
                new V4LiveProviderView
                {
                    Id = "fan.provider", Title = "Fan Controls", Online = true, Order = 100,
                    Groups = new[] { Group("fan_preview", "v4.slider_row"), Group("power_preview", "v4.action_tile") },
                },
            },
        };
        var fanDeploy = Deployment("fan_preview", "fan.provider", "Fan Controls", 100,
            BlueprintGroup("fan_preview"), BlueprintGroup("power_preview"));
        IReadOnlyList<DeployedProviderGroup> single =
            DeployedProviderGrouping.FromLive(singleLive, new[] { fanDeploy });
        Check(single.Count == 1 && single[0].Entries.Count == 2 &&
              single[0].Entries[0].GroupId == "fan_preview" && single[0].Entries[1].GroupId == "power_preview",
            "single provider with two groups renders as one provider bucket in group order");
        Check(single[0].DeploymentId == "fan_preview",
            "single provider bucket binds actions to its active deployment id");
        Check(singleLive.Providers[0].Groups.Count == 2 &&
              DeployedProviderGrouping.FromLive(singleLive, Array.Empty<HubDeploymentRecord>())[0].Deployment == null,
            "old Hub without deployment list keeps the live groups but exposes no management action");

        // Multiple providers -> ordered buckets, one matching deployment id each.
        var multiLive = new V4LiveSnapshotView
        {
            Providers = new[]
            {
                new V4LiveProviderView
                {
                    Id = "night.provider", Title = "Night", Online = false, Order = 200,
                    Groups = new[] { Group("night_shift", "v4.action_tile") },
                },
                new V4LiveProviderView
                {
                    Id = "fan.provider", Title = "Fan Controls", Online = true, Order = 100,
                    Groups = new[] { Group("fan_preview", "v4.slider_row"), Group("fan_extra", "v4.split_tile") },
                },
            },
        };
        var nightDeploy = Deployment("night_shift", "night.provider", "Night", 200,
            BlueprintGroup("night_shift"));
        IReadOnlyList<DeployedProviderGroup> multi =
            DeployedProviderGrouping.FromLive(multiLive, new[] { nightDeploy, fanDeploy });
        Check(multi.Count == 2 && multi[0].ProviderId == "fan.provider" && multi[1].ProviderId == "night.provider",
            "multiple providers are ordered as live providers and become separate buckets");
        Check(multi[0].Entries.Count == 2 && multi[0].DeploymentId == "fan_preview" &&
              multi[1].Entries.Count == 1 && multi[1].DeploymentId == "night_shift",
            "each provider bucket keeps its own active deployment id");

        // Active deployments: one deployment can hold multiple groups; provider
        // order and blueprint group order stay intact.
        IReadOnlyList<DeployedProviderRecordGroup> active =
            DeployedProviderGrouping.ActiveDeploymentsByProvider(new[] { nightDeploy, fanDeploy });
        Check(active.Count == 2 && active[0].ProviderId == "fan.provider" &&
              active[0].Groups.Count == 2 && active[0].Groups[0].Id == "fan_preview" &&
              active[0].Groups[1].Id == "power_preview" && active[1].ProviderId == "night.provider",
            "multi-group deployment stays one provider bucket and preserves blueprint group order");

        // Source contract: provider line / actions once in bucket header, cards
        // below render without their own provider line or action host; divider
        // appears only between buckets (no leading/trailing divider).
        string renderLive = ExtractMethodBody(page, "private void RenderV4Live(V4LiveSnapshotView live)");
        Check(renderLive.Contains("for (int i = 0; i < providerGroups.Count; i++)", StringComparison.Ordinal) &&
              renderLive.Contains("if (i > 0) SaGroupsPanel.Children.Add(V4ReadOnlyRenderer.BuildProviderDivider());", StringComparison.Ordinal) &&
              Regex.Matches(renderLive, "BuildProviderDivider").Count == 1,
            "provider dividers appear only between buckets: single provider gets none and there is no trailing divider");
        Check(Regex.Matches(renderLive, "BuildDeploymentActions\\(").Count == 1 &&
              renderLive.Contains("if (providerGroup.Deployment is HubDeploymentRecord deployment && deployment.IsActive)", StringComparison.Ordinal) &&
              renderLive.Contains("actions = BuildDeploymentActions(deployment);", StringComparison.Ordinal) &&
              renderLive.Contains("V4ReadOnlyRenderer.BuildProviderGroup(providerGroup, actions)", StringComparison.Ordinal),
            "management actions are built at most once per provider bucket, never per group");
        string providerGroup = ExtractMethodBody(renderer, "public static FrameworkElement BuildProviderGroup(");
        Check(providerGroup.Contains("BuildProviderGroupHeader(group, actions)", StringComparison.Ordinal) &&
              providerGroup.Contains("BuildPreviewEntry(entry, null)", StringComparison.Ordinal) &&
              !providerGroup.Contains("BuildPreviewEntry(entry, actions)", StringComparison.Ordinal),
            "provider bucket passes actions only to its header and renders nested group cards without actions");
        string providerHeader = ExtractMethodBody(renderer, "private static FrameworkElement BuildProviderGroupHeader(");
        Check(Regex.Matches(providerHeader, "BuildProviderLine\\(").Count == 1 &&
              providerHeader.Contains("Grid.SetColumn(actions, 1)", StringComparison.Ordinal),
            "provider line appears once in the bucket header and actions sit at its right");
        Check(!ExtractMethodBody(renderer, "private static FrameworkElement BuildCardHeader(")
                  .Contains("BuildProviderLine", StringComparison.Ordinal),
            "nested group cards no longer repeat the provider line");
        string providerDivider = ExtractMethodBody(renderer, "public static FrameworkElement BuildProviderDivider(");
        Check(providerDivider.Contains("Height = 1", StringComparison.Ordinal) &&
              providerDivider.Contains("DividerStrokeColorDefaultBrush", StringComparison.Ordinal) &&
              providerDivider.Contains("ThemeBrush", StringComparison.Ordinal),
            "provider divider is a thin 1-DIP theme-resource line (light/dark aware)");
        Check(xaml.Contains("x:Name=\"SaGroupsPanel\" Spacing=\"12\"", StringComparison.Ordinal) &&
              Regex.Matches(xaml, "<Button\\b").Count == 2 &&
              Regex.Matches(xaml, "Click=\"").Count == 2,
            "buckets live in the existing stretchable vertical panel with spacing and no new chrome buttons");

        string actionsMethod = ExtractMethodBody(page, "private FrameworkElement BuildDeploymentActions(HubDeploymentRecord deployment)");
        Check(actionsMethod.Contains("string deploymentId = deployment.DeploymentId;", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRollbackAsync(deploymentId)", StringComparison.Ordinal) &&
              actionsMethod.Contains("BeginRetireAsync(deploymentId)", StringComparison.Ordinal) &&
              !actionsMethod.Contains("BeginRollbackAsync(\"\")", StringComparison.Ordinal),
            "rollback/retire handlers use the provider bucket's matched deploymentId");
        Check(grouping.Contains("entries.Count == 0", StringComparison.Ordinal) &&
              renderer.Contains("if (group.Entries.Count == 0)", StringComparison.Ordinal) &&
              renderer.Contains("BuildProviderEmptyCard(group.Provider)", StringComparison.Ordinal) &&
              renderer.Contains("L(\"cg_group_empty\")", StringComparison.Ordinal),
            "empty provider buckets keep the localized empty fallback");
        await Task.CompletedTask;
    }

    private static async Task TestMergeUiDialogContract()
    {
        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        string dialog = ExtractMethodBody(page, "private async Task ShowApproveDialogAsync(");
        Check(dialog.Length > 0, "approval dialog method found");
        Check(!dialog.Contains("hadExisting", StringComparison.Ordinal) &&
              !dialog.Contains("currentBase", StringComparison.Ordinal) &&
              !dialog.Contains("FormatRevisionLine", StringComparison.Ordinal),
            "dialog no longer computes revision from draft-id-only state");
        Check(dialog.Contains("ApprovedDeploymentComposer.ResolveTarget(", StringComparison.Ordinal) &&
              dialog.Contains("_activeDeployments", StringComparison.Ordinal) &&
              dialog.Contains("DeploymentManagement.FindActiveById(_activeDeployments, draftItem.Id)", StringComparison.Ordinal) &&
              dialog.Contains("ApprovedDeploymentComposer.FindActiveForProvider(_activeDeployments, defaultProviderId)", StringComparison.Ordinal) &&
              dialog.Contains("registered.Count > 0 ? registered[0] : \"\"", StringComparison.Ordinal),
            "dialog resolves initial target from same-slot/bound active deployment or default registered provider");
        Check(dialog.Contains("ApprovedDeploymentComposer.FindActiveForProvider(_activeDeployments, providerId)", StringComparison.Ordinal) &&
              dialog.Contains("lastDefaultTitle", StringComparison.Ordinal) &&
              dialog.Contains("lastDefaultOrder", StringComparison.Ordinal) &&
              dialog.Contains("titleWasDefault", StringComparison.Ordinal) &&
              dialog.Contains("orderWasDefault", StringComparison.Ordinal) &&
              dialog.Contains("ApplyProviderChange(", StringComparison.Ordinal) &&
              dialog.Contains("RefreshProviderDefaults(", StringComparison.Ordinal) &&
              dialog.Contains("RefreshTargetDisplay(", StringComparison.Ordinal) &&
              dialog.Contains("providerCombo.SelectionChanged +=", StringComparison.Ordinal) &&
              dialog.Contains("providerIdBox.TextChanged +=", StringComparison.Ordinal),
            "provider combo/id changes refresh untouched title/order defaults and target hint");
        Check(dialog.Contains("ExistingDeployment = target.Existing", StringComparison.Ordinal) &&
              dialog.Contains("DeploymentId = target.DeploymentId", StringComparison.Ordinal) &&
              dialog.Contains("BaseRevision = target.BaseRevision", StringComparison.Ordinal) &&
              dialog.Contains("targetText.Text = FormatTargetLine(target, draftTitle);", StringComparison.Ordinal) &&
              dialog.Contains("string noticeName = target.IsMerge ? saved.DeploymentId : deployedTitle;", StringComparison.Ordinal),
            "submit uses resolved target fields and new/merge success notice");
        Check(dialog.Contains("await RefreshDeploymentForIdAsync(target.DeploymentId);", StringComparison.Ordinal) &&
              dialog.Contains("DeploymentTarget? refreshed = ApprovedDeploymentComposer.ResolveTarget(", StringComparison.Ordinal) &&
              dialog.Contains("targetText.Text = FormatTargetLine(refreshed, draftTitle);", StringComparison.Ordinal) &&
              !dialog.Contains("RefreshDeploymentForIdAsync(deploymentId)", StringComparison.Ordinal),
            "revision_conflict refreshes the resolved target deployment id and updates target display");
        string formatTarget = ExtractMethodBody(page, "private static string FormatTargetLine(");
        Check(formatTarget.Contains("cg_deploy_new_revision_fmt", StringComparison.Ordinal) &&
              formatTarget.Contains("cg_deploy_replace_revision_fmt", StringComparison.Ordinal) &&
              formatTarget.Contains("cg_deploy_update_revision_fmt", StringComparison.Ordinal) &&
              formatTarget.Contains("target.DeploymentId, target.NextRevision, target.GroupCount", StringComparison.Ordinal) &&
              formatTarget.Contains("target.DeploymentId, target.NextRevision, draftTitle", StringComparison.Ordinal),
            "target hint selects short new/merge/replace localized formats");
        string fetch = ExtractMethodBody(page, "private async Task<DeployContextFetch> FetchDeployContextForDraftAsync(");
        Check(fetch.Contains("_activeDeployments = listTask.Result.Value;", StringComparison.Ordinal) &&
              fetch.Contains("_activeDeployments = MergeActiveDeployment(_activeDeployments, getResult.Value);", StringComparison.Ordinal) &&
              !fetch.Contains("ActiveDeployment =", StringComparison.Ordinal) &&
              !fetch.Contains("FailureCode = getResult.Error?.Code", StringComparison.Ordinal),
            "approval context keeps the full active deployment list and treats unavailable list as no active");
        string mapDeploy = ExtractMethodBody(page, "private static string MapDeployError(");
        Check(mapDeploy.Contains("\"too_many_groups\" => L(\"cg_deploy_err_too_many_groups\")", StringComparison.Ordinal),
            "too_many_groups maps to an explicit short local message");
        Check(!dialog.Contains("v4.", StringComparison.Ordinal) &&
              !dialog.Contains("draftSchemaVersion", StringComparison.Ordinal) &&
              !dialog.Contains("StateRev", StringComparison.Ordinal) &&
              !dialog.Contains("AckOpId", StringComparison.Ordinal),
            "dialog shows no template ids or internal deployment metadata");
        Check(page.Contains("if (entry.CanApproveAndDeploy)", StringComparison.Ordinal) &&
              page.Contains("draftItem.Status != ControlDraftStatus.ReadyForReview || draftItem.ValidationOk != true", StringComparison.Ordinal),
            "approval remains limited to ready + validated drafts");
        await Task.CompletedTask;
    }

    private static async Task TestLocAndAbout()
    {
        Loc.SetLanguage(Loc.ZhCn);
        Check(Loc.T("cg_deploy_button") == "批准并部署…", "zh approval button copy");
        Check(Loc.T("cg_deploy_confirm") == "批准并部署", "zh confirm copy");
        Check(Loc.T("cg_deploy_cancel") == "取消", "zh cancel copy");
        string zhBoundary = Loc.T("cg_deploy_boundary");
        Check(zhBoundary.Contains("批准后", StringComparison.Ordinal) &&
              zhBoundary.Contains("只读草稿", StringComparison.Ordinal) &&
              zhBoundary.Contains("Provider 只能更新运行状态", StringComparison.Ordinal) &&
              zhBoundary.Contains("不能更改布局", StringComparison.Ordinal) &&
              zhBoundary.Contains("不会执行草稿中的脚本或代码", StringComparison.Ordinal) &&
              zhBoundary.Contains("App 退出后", StringComparison.Ordinal) &&
              zhBoundary.Contains("仍由后台运行", StringComparison.Ordinal),
            "zh boundary copy states approval/read-only provider boundary/no execution/App exit keeps running");

        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_deploy_button") == "Approve and deploy…", "en approval button copy");
        Check(Loc.T("cg_deploy_confirm") == "Approve and deploy", "en confirm copy");
        Check(Loc.T("cg_deploy_cancel") == "Cancel", "en cancel copy");
        string enBoundary = Loc.T("cg_deploy_boundary");
        Check(enBoundary.Contains("read-only draft", StringComparison.OrdinalIgnoreCase) &&
              enBoundary.Contains("Providers can update runtime state only", StringComparison.Ordinal) &&
              enBoundary.Contains("cannot change the layout", StringComparison.Ordinal) &&
              enBoundary.Contains("scripts or code are never executed", StringComparison.OrdinalIgnoreCase) &&
              enBoundary.Contains("after the App exits", StringComparison.Ordinal) &&
              enBoundary.Contains("keep running in the background", StringComparison.Ordinal),
            "en boundary copy states approval/read-only provider boundary/no execution/App exit keeps running");
        Check(!HasCjkOrFullwidth(enBoundary), "en boundary copy has no CJK/fullwidth punctuation");

        Loc.SetLanguage(Loc.ZhCn);
        Check(Loc.T("cg_deploy_new_revision_fmt") == "首次部署 · 第 1 版",
            "zh new deployment hint copy");
        Check(Loc.T("cg_deploy_update_revision_fmt") == "更新部署 {0} · 第 {1} 版 · 共 {2} 个控件组",
            "zh merge-update hint copy includes deployment id/revision/group count");
        Check(Loc.T("cg_deploy_replace_revision_fmt") == "更新部署 {0} · 第 {1} 版 · 替换“{2}”",
            "zh replacement hint copy includes deployment id/revision/title");
        Check(Loc.T("cg_deploy_err_too_many_groups") == "最多 16 个控件组，无法再添加新组。",
            "zh group-limit error copy");
        Loc.SetLanguage(Loc.EnUs);
        Check(Loc.T("cg_deploy_new_revision_fmt") == "First deployment · revision 1",
            "en new deployment hint copy");
        Check(Loc.T("cg_deploy_update_revision_fmt") == "Update deployment {0} · revision {1} · {2} groups",
            "en merge-update hint copy includes deployment id/revision/group count");
        Check(Loc.T("cg_deploy_replace_revision_fmt") == "Update deployment {0} · revision {1} · replace \"{2}\"",
            "en replacement hint copy includes deployment id/revision/title");
        Check(Loc.T("cg_deploy_err_too_many_groups") == "At most 16 control groups are allowed; a new group cannot be added.",
            "en group-limit error copy");
        Check(!HasCjkOrFullwidth(Loc.T("cg_deploy_err_too_many_groups")),
            "en group-limit error copy has no CJK/fullwidth punctuation");

        string locSource = ReadSource("src/app-v3/Services/Loc.cs");
        int split = locSource.IndexOf("private static string GetEn", StringComparison.Ordinal);
        Check(split > 0, "Loc.cs GetEn split found");
        string zhPart = locSource[..split];
        string enPart = locSource[split..];
        var pairRegex = new Regex("\"([a-z0-9_]+)\"\\s*=>\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant);
        var zhMap = pairRegex.Matches(zhPart).Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var enMap = pairRegex.Matches(enPart).Cast<Match>().ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        string[] deployKeys = zhMap.Keys.Where(k => k.StartsWith("cg_deploy_", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Check(deployKeys.Length >= 23, "cg_deploy_* key family found: " + deployKeys.Length);
        foreach (string key in deployKeys)
        {
            Check(enMap.ContainsKey(key), "en deploy key present: " + key);
            if (!enMap.TryGetValue(key, out string? enValue)) continue;
            Check(enValue.Length >= 2 && enValue != key && !HasCjkOrFullwidth(enValue),
                "en deploy key clean copy: " + key);
            Check(zhMap[key].Length >= 1 && zhMap[key] != key, "zh deploy key copy: " + key);
        }
        foreach (string key in enMap.Keys.Where(k => k.StartsWith("cg_deploy_", StringComparison.Ordinal)))
            Check(zhMap.ContainsKey(key), "zh deploy key present: " + key);

        string[] manageKeys = zhMap.Keys.Where(k => k.StartsWith("cg_manage_", StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Check(manageKeys.Length >= 27, "cg_manage_* key family found: " + manageKeys.Length);
        foreach (string key in manageKeys)
        {
            Check(enMap.ContainsKey(key), "en manage key present: " + key);
            if (!enMap.TryGetValue(key, out string? enValue)) continue;
            Check(enValue.Length >= 2 && enValue != key && !HasCjkOrFullwidth(enValue),
                "en manage key clean copy: " + key);
            Check(zhMap[key].Length >= 1 && zhMap[key] != key, "zh manage key copy: " + key);
        }
        foreach (string key in enMap.Keys.Where(k => k.StartsWith("cg_manage_", StringComparison.Ordinal)))
            Check(zhMap.ContainsKey(key), "zh manage key present: " + key);
        Check(zhMap["cg_manage_retire_body"].Contains("Control Center", StringComparison.Ordinal) &&
              zhMap["cg_manage_retire_body"].Contains("不会删除 Provider 本身或草稿", StringComparison.Ordinal) &&
              enMap["cg_manage_retire_body"].Contains("Control Center", StringComparison.Ordinal) &&
              enMap["cg_manage_retire_body"].Contains("not deleted", StringComparison.OrdinalIgnoreCase),
            "retire confirmation copy states removal and preserves Provider/drafts in both languages");
        Check(zhMap["cg_manage_rollback_desc_fmt"].Contains("将创建第 {0} 版并恢复第 {1} 版布局", StringComparison.Ordinal) &&
              enMap["cg_manage_rollback_desc_fmt"].Contains("create revision {0}", StringComparison.Ordinal) &&
              enMap["cg_manage_rollback_desc_fmt"].Contains("restore the layout", StringComparison.Ordinal),
            "rollback confirmation copy states new revision and restored layout in both languages");
        Check(zhMap["cg_section_preview"] == "预览" && zhMap["cg_section_deployed"] == "已部署" &&
              enMap["cg_section_preview"] == "Preview" && enMap["cg_section_deployed"] == "Deployed",
            "two section titles are short Preview/Deployed in both languages");
        Check(zhMap["cg_entry_id_fmt"] == "ID {0}" && enMap["cg_entry_id_fmt"] == "ID {0}" &&
              !zhMap.ContainsKey("cg_entry_identity_fmt") && !enMap.ContainsKey("cg_entry_identity_fmt"),
            "entry ID uses the short ID-only format");

        string page = ReadSource("src/app-v3/Views/SliderAreaPage.xaml.cs");
        var pageKeys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(page, "(?:\\bL|Loc\\.T)\\(\"([a-z0-9_]+)\"\\)"))
            pageKeys.Add(m.Groups[1].Value);
        Check(pageKeys.Count >= 10, "page references localized deploy keys: " + pageKeys.Count);
        foreach (string key in pageKeys)
        {
            Check(zhMap.ContainsKey(key) && enMap.ContainsKey(key), "page key exists in zh/en: " + key);
            Loc.SetLanguage(Loc.EnUs);
            string en = Loc.T(key);
            Check(en != key && en.Length > 0 && !HasCjkOrFullwidth(en), "page key resolves clean en: " + key);
            Loc.SetLanguage(Loc.ZhCn);
            string zh = Loc.T(key);
            Check(zh != key && zh.Length > 0, "page key resolves zh: " + key);
        }

        foreach (string file in new[]
                 {
                     "src/app-v3/Views/SliderAreaPage.xaml.cs", "src/app-v3/Views/SliderAreaPage.xaml",
                     "src/app-v3/Views/ControlPreviewModel.cs", "src/app-v3/Views/V4ReadOnlyRenderer.cs",
                     "src/app-v3/Views/DeployedProviderGroupModel.cs",
                     "src/app-v3/Services/HubControlClient.cs", "src/app-v3/Drafting/ApprovedDeploymentComposer.cs",
                 })
        {
            string src = ReadSource(file);
            Check(!HasCjkOrFullwidth(src), file + " has no hard-coded CJK/fullwidth copy");
        }
        var literalAssignment = new Regex(
            @"\.(?:Text|Content|Title|Message|PrimaryButtonText|CloseButtonText|OnContent|OffContent)\s*=\s*""([^""]*)""",
            RegexOptions.CultureInvariant);
        foreach (Match m in literalAssignment.Matches(page))
            Check(m.Groups[1].Value.Length == 0, "page has no literal visible text: " + m.Value);

        string aboutXaml = ReadSource("src/app-v3/Views/AboutPage.xaml");
        string aboutCode = ReadSource("src/app-v3/Views/AboutPage.xaml.cs");
        string aboutNoNs = aboutXaml
            .Replace("http://schemas.microsoft.com/winfx/2006/xaml/presentation", "", StringComparison.Ordinal)
            .Replace("http://schemas.microsoft.com/winfx/2006/xaml", "", StringComparison.Ordinal);
        Check(aboutXaml.Contains("<Grid x:Name=\"AboutRoot\" />", StringComparison.Ordinal),
            "About page stays empty root Grid");
        foreach (string forbidden in new[]
                 {
                     "TextBlock", "Image", "Button", "Hyperlink", "WebView", "Text=", "Content=",
                     "Source=", "NavigateUri", "http", "Copyright", "License", "©",
                 })
        {
            Check(!aboutNoNs.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "About XAML stays blank (no " + forbidden + ")");
        }
        foreach (string forbidden in new[]
                 {
                     "Text =", "Content =", "Loc.", "L(", "http", "Copyright", "License", "©",
                     "GitHub", "Author", "Attribution",
                 })
        {
            Check(!aboutCode.Contains(forbidden, StringComparison.OrdinalIgnoreCase),
                "About code-behind stays blank (no " + forbidden + ")");
        }
        Loc.SetLanguage(Loc.ZhCn);
        await Task.CompletedTask;
    }

    private static bool HasCjkOrFullwidth(string text) =>
        text.Any(c => (c >= '\u3400' && c <= '\u9fff') ||
                      (c >= '\u3000' && c <= '\u303f') ||
                      (c >= '\uff00' && c <= '\uffef'));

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
