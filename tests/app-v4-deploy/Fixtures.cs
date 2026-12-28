using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Drafting;
using WinControlBar.App.Services;
using WinControlBar.App.Validation;
using WinControlBar.App.Views;

internal static class Fixtures
{
    public const string ManageToken =
        "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    public const string ReadToken =
        "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    public const string TokenValue =
        "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    public const string HubInstanceId = "0123456789abcdef0123456789abcdef";

    public static JsonObject StatusObject(params (string Id, bool Online, bool Registered)[] providers)
    {
        if (providers.Length == 0)
            providers = new[] { ("fan.provider", true, true) };
        var providerArray = new JsonArray();
        foreach (var provider in providers)
        {
            providerArray.Add(new JsonObject
            {
                ["id"] = provider.Id,
                ["online"] = provider.Online,
                ["registered"] = provider.Registered,
                ["leaseEpoch"] = provider.Registered ? JsonValue.Create(3) : null,
                ["leaseExpiresAt"] = provider.Online ? JsonValue.Create(1766966412.3) : null,
            });
        }
        return new JsonObject
        {
            ["ok"] = true,
            ["name"] = "wincontrolbar-hub-native",
            ["runtime"] = "csharp",
            ["runtimeVersion"] = "0.1.0",
            ["runtimeApiVersion"] = 1,
            ["hubInstanceId"] = HubInstanceId,
            ["pid"] = 12345,
            ["startedAt"] = 1766966400.125,
            ["uptimeSec"] = 12.345,
            ["stateDir"] = "C:\\Users\\user\\AppData\\Local\\WinControlBarDeck\\v2",
            ["port"] = 8765,
            ["leaseTtlSec"] = 6.0,
            ["legacyProviderPublish"] = false,
            ["bridge"] = new JsonObject
            {
                ["enabled"] = true,
                ["port"] = 8766,
                ["hookConnected"] = false,
            },
            ["hook"] = new JsonObject
            {
                ["enabled"] = true,
                ["injected"] = false,
                ["targetPid"] = null,
                ["lastError"] = null,
            },
            ["deployments"] = new JsonObject
            {
                ["active"] = 1,
                ["retired"] = 0,
                ["revisionsRetained"] = 3,
            },
            ["providers"] = providerArray,
            ["catalog"] = new JsonObject
            {
                ["v4Available"] = true,
                ["v4Version"] = "2026.12.27.1",
                ["v4Hash"] = new string('d', 64),
                ["legacyAvailable"] = false,
            },
        };
    }

    private static JsonArray InfoRowItems(bool withStateRev)
    {
        JsonObject Item(string id, string slot, string kind, JsonObject props)
        {
            var item = new JsonObject
            {
                ["id"] = id,
                ["slot"] = slot,
                ["kind"] = kind,
            };
            if (withStateRev) item["stateRev"] = 0;
            item["props"] = props;
            return item;
        }

        return new JsonArray(
            Item("lead", "lead", "v4.icon", new JsonObject
            {
                ["visible"] = true, ["glyph"] = "\ue9ca", ["size"] = "medium", ["tone"] = "default",
            }),
            Item("detail", "text", "v4.text", new JsonObject
            {
                ["visible"] = true, ["text"] = "All systems ready", ["typography"] = "body", ["tone"] = "default",
            }),
            Item("action", "action", "v4.button", new JsonObject
            {
                ["visible"] = true, ["enabled"] = true, ["label"] = "Details", ["variant"] = "subtle",
            }),
            Item("gap", "spacer", "v4.spacer", new JsonObject
            {
                ["visible"] = true, ["width"] = 0, ["grow"] = true,
            }));
    }

    public static JsonObject InfoRowGroupJson(bool withStateRev = true) => new()
    {
        ["id"] = "info",
        ["title"] = "All systems",
        ["template"] = "v4.info_row",
        ["items"] = InfoRowItems(withStateRev),
    };

    public static JsonObject RecordObject(
        string deploymentId = "fan-controls",
        long revision = 1,
        string status = "active",
        string providerId = "fan.provider",
        string providerTitle = "Fan Controls",
        int order = 100,
        long? rollbackOf = null)
    {
        var record = new JsonObject
        {
            ["deploymentId"] = deploymentId,
            ["revision"] = revision,
            ["status"] = status,
            ["approvedAt"] = "2026-12-28T12:00:00Z",
            ["approvedBy"] = "local-operator",
            ["digest"] = new string('e', 64),
            ["activatedAt"] = 1766966400.125,
            ["blueprint"] = new JsonObject
            {
                ["provider"] = new JsonObject
                {
                    ["id"] = providerId,
                    ["title"] = providerTitle,
                    ["order"] = order,
                },
                ["groups"] = new JsonArray(InfoRowGroupJson()),
            },
        };
        if (rollbackOf.HasValue) record["rollbackOf"] = rollbackOf.Value;
        return record;
    }

    public static string ValidInfoRowEnvelopeJson(string id = "draft_info", string title = "Draft info") => new JsonObject
    {
        ["draftSchemaVersion"] = 1,
        ["id"] = id,
        ["title"] = title,
        ["template"] = "v4.info_row",
        ["items"] = InfoRowItems(withStateRev: false),
    }.ToJsonString();

    public static ControlDraftRecord CreateReadyInStore(
        ControlGroupDraftStore store, string id = "draft_info", string title = "Draft info")
    {
        ControlDraftRecord created = store.CreateDraft(ValidInfoRowEnvelopeJson(id, title));
        ControlDraftValidation validation = store.ValidateDraft(id, created.BaseSha256);
        if (!validation.Ok) throw new Exception("fixture draft validation failed");
        return store.RequestReview(id, created.BaseSha256);
    }

    public static ControlDraftItem DItem(string id, string slot, string kind, ControlPropsV4 props) =>
        new() { Id = id, Slot = slot, Kind = kind, Props = props };

    public static ControlPropsV4 SliderProps(double value = 40) => new()
    {
        Visible = true, Enabled = true, Busy = false, Min = 0, Max = 100, Step = 5,
        Value = value, Unit = "%", ShowValue = true, AutomationName = "Fan duty",
    };

    public static ControlPropsV4 IconProps() => new()
    {
        Visible = true, Glyph = "\ue9ca", Size = "medium", Tone = "default",
    };

    public static ControlPropsV4 TextProps(string text, string typography = "body") => new()
    {
        Visible = true, Text = text, Typography = typography, Tone = "default",
    };

    public static ControlPropsV4 SpacerProps(double width = 0, bool grow = false, bool visible = true) => new()
    {
        Visible = visible, Width = width, Grow = grow,
    };

    public static ControlDraftRecord ReadyRecord(
        string id, string title, string template, params ControlDraftItem[] items) => new()
    {
        Envelope = new ControlDraftEnvelope
        {
            DraftSchemaVersion = ControlGroupDraftStore.DraftSchemaVersion,
            Id = id,
            Title = title,
            Template = template,
            Items = items,
        },
        BaseSha256 = new string('a', 64),
        Status = ControlDraftStatus.ReadyForReview,
        Validation = new ControlDraftValidation { Ok = true },
        UpdatedAt = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero),
    };

    public static ControlDraftRecord ReadySliderRow(string id = "draft_row", string title = "Draft row") =>
        ReadyRecord(id, title, "v4.slider_row",
            DItem("lead", "lead", "v4.icon", IconProps()),
            DItem("duty", "main", "v4.slider", SliderProps(40)),
            DItem("trail", "trail", "v4.slider_trailing_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Mode = "toggle", Checked = false, Glyph = "\ue777",
            }),
            DItem("value", "value", "v4.text", TextProps("40%", "value")),
            DItem("gap", "spacer", "v4.spacer", SpacerProps(24, false)));

    public static ControlDraftRecord ReadySliderWithState(string id = "draft_state", string title = "Draft state") =>
        ReadyRecord(id, title, "v4.slider_with_state",
            DItem("lead", "lead", "v4.icon", IconProps()),
            DItem("duty", "main", "v4.slider", SliderProps(60)),
            DItem("state", "state", "v4.state_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Variant = "accent",
                Label = "Boost", Glyph = "\ue945", Checked = false,
            }),
            DItem("value", "value", "v4.text", TextProps("60%", "value")),
            DItem("gap", "spacer", "v4.spacer", SpacerProps(0, true)));

    public static ControlDraftRecord ReadyActionTile(string id = "draft_action", string title = "Draft action") =>
        ReadyRecord(id, title, "v4.action_tile",
            DItem("action", "action", "v4.button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Label = "Reset", Glyph = "\ue777", Variant = "accent",
            }),
            DItem("badge", "badge", "v4.icon", IconProps()),
            DItem("label", "label", "v4.text", TextProps("Action label", "caption")),
            DItem("gap", "spacer", "v4.spacer", SpacerProps(10, true)));

    public static ControlDraftRecord ReadySplitTile(string id = "draft_split", string title = "Draft split") =>
        ReadyRecord(id, title, "v4.split_tile",
            DItem("action", "action", "v4.split_state_button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Busy = false, Variant = "standard",
                Label = "Wi-Fi", Glyph = "\ue777", Checked = true,
                MoreGlyph = "\ue70f", MoreEnabled = true,
            }),
            DItem("badge", "badge", "v4.icon", IconProps()),
            DItem("label", "label", "v4.text", TextProps("More options", "caption")),
            DItem("gap", "spacer", "v4.spacer", SpacerProps(12, false)));

    public static ControlDraftRecord ReadyInfoRow(string id = "draft_info", string title = "Draft info") =>
        ReadyRecord(id, title, "v4.info_row",
            DItem("lead", "lead", "v4.icon", IconProps()),
            DItem("detail", "text", "v4.text", TextProps("All systems ready")),
            DItem("action", "action", "v4.button", new ControlPropsV4
            {
                Visible = true, Enabled = true, Label = "Details", Variant = "subtle",
            }),
            DItem("gap", "spacer", "v4.spacer", SpacerProps(0, true)));

    public static ControlDraftRecord[] AllFiveReadyDrafts() => new[]
    {
        ReadySliderRow(), ReadySliderWithState(), ReadyActionTile(), ReadySplitTile(), ReadyInfoRow(),
    };

    public static ControlDraftPreviewItem ToPreviewItem(ControlDraftRecord record) => new()
    {
        Id = record.Envelope.Id,
        Title = record.Envelope.Title,
        Template = record.Envelope.Template,
        Status = record.Status,
        ValidationOk = record.Validation?.Ok,
        Items = record.Envelope.Items,
    };

    public static DeploymentApprovalInput DefaultInput(long baseRevision = 0, string providerId = "fan.provider",
        string providerTitle = "Fan Controls", int providerOrder = 100) => new()
    {
        ProviderId = providerId,
        ProviderTitle = providerTitle,
        ProviderOrder = providerOrder,
        BaseRevision = baseRevision,
        ApprovedAt = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero),
    };

    public static DeploymentApprovalInput InputForTarget(
        DeploymentTarget target,
        string providerId = "fan.provider",
        string providerTitle = "Fan Controls",
        int providerOrder = 100) => new()
    {
        DeploymentId = target.DeploymentId,
        ProviderId = providerId,
        ProviderTitle = providerTitle,
        ProviderOrder = providerOrder,
        BaseRevision = target.BaseRevision,
        ExistingDeployment = target.Existing,
        ApprovedAt = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero),
    };

    public static ControlGroupV4 ValidInfoGroup(
        string id, string? title = null, long stateRev = 0, string? ackOpId = null)
    {
        JsonObject group = InfoRowGroupJson();
        group["id"] = id;
        group["title"] = title ?? id;
        foreach (JsonNode? node in (JsonArray)group["items"]!)
        {
            if (node is not JsonObject item) continue;
            item["stateRev"] = stateRev;
            if (ackOpId != null) item["ackOpId"] = ackOpId;
        }
        return ControlV4Validator.ValidateGroup(group.ToJsonString());
    }

    public static HubDeploymentRecord RecordFromGroups(
        string deploymentId,
        long revision,
        string providerId,
        string providerTitle,
        int order,
        IEnumerable<ControlGroupV4> groups,
        string status = "active")
    {
        return new HubDeploymentRecord
        {
            DeploymentId = deploymentId,
            Revision = revision,
            Status = status,
            ApprovedAt = "2026-12-28T12:00:00.000Z",
            ApprovedBy = "local-operator",
            Digest = new string('e', 64),
            ActivatedAt = 1766966400.125,
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding
                {
                    Id = providerId,
                    Title = providerTitle,
                    Order = order,
                },
                Groups = groups.ToList().AsReadOnly(),
            },
        };
    }

    /// <summary>
    /// Serializes a record-shaped JSON document (with the given blueprint
    /// groups) and parses it through the production Hub deployment parser so
    /// tests exercise the same ControlGroupV4 shape the App receives.
    /// </summary>
    public static HubDeploymentRecord RecordFromHubJson(
        string deploymentId,
        long revision,
        string providerId,
        string providerTitle,
        int order,
        IReadOnlyList<ControlGroupV4> groups,
        string status = "active")
    {
        var request = new DeploymentPutRequest
        {
            DeploymentId = deploymentId,
            Revision = revision,
            BaseRevision = revision - 1,
            ApprovedAt = "2026-12-28T12:00:00.000Z",
            ApprovedBy = "local-operator",
            Blueprint = new DeploymentBlueprintPayload
            {
                Provider = new DeploymentProviderBinding
                {
                    Id = providerId,
                    Title = providerTitle,
                    Order = order,
                },
                Groups = groups,
            },
        };
        using JsonDocument reqDoc = JsonDocument.Parse(DeploymentRequestJson.Serialize(request));
        var record = new JsonObject
        {
            ["deploymentId"] = deploymentId,
            ["revision"] = revision,
            ["status"] = status,
            ["approvedAt"] = "2026-12-28T12:00:00Z",
            ["approvedBy"] = "local-operator",
            ["digest"] = new string('e', 64),
            ["activatedAt"] = 1766966400.125,
            ["blueprint"] = JsonNode.Parse(reqDoc.RootElement.GetProperty("blueprint").GetRawText())!,
        };
        var root = new JsonObject { ["deployments"] = new JsonArray(record) };
        using JsonDocument doc = JsonDocument.Parse(root.ToJsonString());
        IReadOnlyList<HubDeploymentRecord> list = HubControlJson.ParseDeploymentList(doc.RootElement);
        return list[0];
    }

    public static HubDeploymentRecord RoundTripRecord(DeploymentPutRequest request, string status = "active") =>
        RecordFromHubJson(
            request.DeploymentId,
            request.Revision,
            request.Blueprint.Provider.Id,
            request.Blueprint.Provider.Title,
            request.Blueprint.Provider.Order,
            request.Blueprint.Groups,
            status);
}
