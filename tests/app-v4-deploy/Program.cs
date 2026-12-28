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

        string draftsState = ExtractMethodBody(page, "private void RenderDraftsState()");
        Check(draftsState.Contains("foreach (ControlPreviewEntry entry in _draftEntries)", StringComparison.Ordinal) &&
              draftsState.Contains("FrameworkElement preview = V4ReadOnlyRenderer.BuildPreviewEntry(entry);", StringComparison.Ordinal) &&
              draftsState.Contains("if (entry.CanApproveAndDeploy)", StringComparison.Ordinal) &&
              draftsState.Contains("Content = L(\"cg_deploy_button\")", StringComparison.Ordinal) &&
              draftsState.Contains("approveButton.Click += async (_, _) => await BeginApproveDeployAsync(draftId);", StringComparison.Ordinal),
            "draft entry renders preview then a conditional approval button");
        int previewIndex = draftsState.IndexOf("V4ReadOnlyRenderer.BuildPreviewEntry(entry)", StringComparison.Ordinal);
        int buttonIndex = draftsState.IndexOf("var approveButton = new Button", StringComparison.Ordinal);
        int addPreviewIndex = draftsState.IndexOf("host.Children.Add(preview)", StringComparison.Ordinal);
        int addButtonIndex = draftsState.IndexOf("host.Children.Add(approveButton)", StringComparison.Ordinal);
        Check(previewIndex >= 0 && addPreviewIndex > previewIndex && buttonIndex > addPreviewIndex &&
              addButtonIndex > buttonIndex,
            "approval button sits outside the read-only preview surface");
        Check(Regex.Matches(page, @"\bnew\s+Button\b").Count == 1, "page creates exactly one approval button type");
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
        Check(renderer.Contains("BuildPreviewEntry(ControlPreviewEntry entry)", StringComparison.Ordinal) &&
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
              page.Contains("cg_deploy_unavailable", StringComparison.Ordinal),
            "confirmation dialog structure and copy keys present");
        Check(page.Contains("provider.Registered", StringComparison.Ordinal) &&
              page.Contains("registered.Count > 0 ? registered[0] : \"\"", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.DefaultProviderOrder", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.DefaultApprovedBy", StringComparison.Ordinal),
            "provider defaults: first registered / manual fallback, title=providerId, order 100");
        Check(page.Contains("HadExisting", StringComparison.Ordinal) ||
              page.Contains("hadExisting", StringComparison.Ordinal),
            "dialog distinguishes new deployment vs active update revision");
        Check(page.Contains("_deployHub.DeployAsync(composed.Request)", StringComparison.Ordinal) &&
              page.Contains("ApprovedDeploymentComposer.Compose(draftRecord, input)", StringComparison.Ordinal) &&
              page.Contains("HubControlCodes.RevisionConflict", StringComparison.Ordinal) &&
              page.Contains("RefreshDeploymentForIdAsync(deploymentId)", StringComparison.Ordinal) &&
              page.Contains("await RefreshAsync(force: true);", StringComparison.Ordinal) &&
              page.Contains("ShowDeployNotice", StringComparison.Ordinal),
            "approval flow composes, deploys, handles CAS conflict, refreshes snapshot and shows notice");
        Check(page.Contains("RefreshDeployContextAsync()", StringComparison.Ordinal) &&
              page.Contains("_deployHub.GetStatusAsync()", StringComparison.Ordinal) &&
              page.Contains("_deployHub.ListDeploymentsAsync()", StringComparison.Ordinal),
            "status/deployments loaded in background without blocking preview");
        Check(!page.Contains("RollbackAsync", StringComparison.Ordinal) &&
              !page.Contains("RetireAsync", StringComparison.Ordinal),
            "UI exposes no rollback/retire buttons in this round");
        Check(!page.Contains("RequestReview", StringComparison.Ordinal) &&
              !page.Contains("UpdateDraft", StringComparison.Ordinal) &&
              !page.Contains("ValidateDraft", StringComparison.Ordinal),
            "approval flow never mutates the draft store");
        Check(xaml.Contains("x:Name=\"SaDeployStatusText\"", StringComparison.Ordinal) &&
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
