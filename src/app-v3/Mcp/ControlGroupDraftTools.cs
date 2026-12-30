using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Drafting;
using WinControlBar.App.Validation;

namespace WinControlBar.App.Mcp;

/// <summary>
/// v4 declarative control-group draft and provider-proposal tool family.
/// Read-only tools expose only status, the authoring guide/catalog and the
/// legacy v2 compatibility snapshot. Draft tools describe, validate, store and
/// mark declarative drafts for review, and record a pending Provider backend
/// launch proposal. They never approve, install, execute, launch, stop,
/// register a backend or touch a device, and draft tools are only listed at
/// the Draft access level. Every input schema is closed
/// (additionalProperties:false at every object level), and each draft item
/// pairs its kind with that primitive's exact props schema via if/then
/// conditionals (the base props union remains as a fallback for consumers
/// that ignore if/then).
/// </summary>
internal static class ControlGroupDraftTools
{
    public const string StatusTool = "wcb_status";
    public const string GuideTool = "wcb_authoring_guide";
    public const string CatalogTool = "wcb_catalog_describe";
    public const string SnapshotTool = "wcb_snapshot_read";

    public const string ListTool = "control_group_draft_list";
    public const string ReadTool = "control_group_draft_read";
    public const string CreateTool = "control_group_draft_create";
    public const string UpdateTool = "control_group_draft_update";
    public const string ValidateTool = "control_group_draft_validate";
    public const string RequestReviewTool = "control_group_draft_request_review";
    public const string ProviderBackendProposeTool = "provider_backend_propose";

    public const string AuthoringCatalogVersion = "2026.12.27.1";

    public const string RoleText =
        "You are a feature editor for WindowsControlBar (WinControlBar). Read current connection/control status, " +
        "create or modify previewable control-group drafts per user request, and write a matching Provider backend " +
        "implementation. Provider supplies control information/state for the App, receives user input events from " +
        "Hub, and performs the corresponding feature control. You may write Provider code, but you cannot approve " +
        "or deploy, activate Provider auto-start, or bypass user confirmation in App.";

    public const string RecommendedProviderLocation = @"%APPDATA%\WinControlBar\providers\<providerId>\<version>\";

    public static readonly string[] DraftToolNames =
    {
        ListTool, ReadTool, CreateTool, UpdateTool, ValidateTool, RequestReviewTool, ProviderBackendProposeTool
    };

    private const string IdPattern = "^[a-z][a-z0-9_.-]{0,47}$";
    private const string SlotPattern = "^[a-z][a-z0-9_]{0,15}$";
    private const string Sha256Pattern = "^[0-9a-f]{64}$";
    private const string ErrorCodePattern = "^[a-z][a-z0-9_.-]{0,31}$";
    private const string VersionPattern = "^[A-Za-z0-9._+-]{1,32}$";
    private const string WindowsAbsolutePathPattern = "^[A-Za-z]:[\\\\/]";
    private const int MaxIdLength = 48;
    private const int MaxTitleLength = 64;
    private const int MaxPathLength = ProviderBackendProposalStore.MaxPathLength;
    private const int MaxArguments = ProviderBackendProposalStore.MaxArguments;
    private const int MaxArgumentLength = ProviderBackendProposalStore.MaxArgumentLength;
    private const double MaxAbsNumber = 1_000_000_000d;

    private static readonly string[] Glyphs =
    {
        "\ue713", "\ue777", "\ue768", "\ue7e8", "\ue945", "\ue9ca",
        "\ue8d8", "\ueb50", "\uece4", "\ue70f", "\ue721", "\ue735"
    };

    private sealed record TemplateSlotDef(string Slot, bool Required, string[] Primitives);

    private sealed record TemplateDef(string Id, TemplateSlotDef[] Slots);

    private static readonly TemplateDef[] TemplateDefs =
    {
        new("v4.slider_row", new[]
        {
            new TemplateSlotDef("main", true, new[] { "v4.slider" }),
            new TemplateSlotDef("lead", false, new[] { "v4.icon" }),
            new TemplateSlotDef("trail", false, new[] { "v4.slider_trailing_button" }),
            new TemplateSlotDef("value", false, new[] { "v4.text" }),
            new TemplateSlotDef("spacer", false, new[] { "v4.spacer" }),
        }),
        new("v4.slider_with_state", new[]
        {
            new TemplateSlotDef("main", true, new[] { "v4.slider" }),
            new TemplateSlotDef("state", true, new[] { "v4.state_button" }),
            new TemplateSlotDef("lead", false, new[] { "v4.icon" }),
            new TemplateSlotDef("value", false, new[] { "v4.text" }),
            new TemplateSlotDef("spacer", false, new[] { "v4.spacer" }),
        }),
        new("v4.action_tile", new[]
        {
            new TemplateSlotDef("action", true, new[] { "v4.button", "v4.state_button" }),
            new TemplateSlotDef("badge", false, new[] { "v4.icon" }),
            new TemplateSlotDef("label", false, new[] { "v4.text" }),
            new TemplateSlotDef("spacer", false, new[] { "v4.spacer" }),
        }),
        new("v4.split_tile", new[]
        {
            new TemplateSlotDef("action", true, new[] { "v4.split_state_button" }),
            new TemplateSlotDef("badge", false, new[] { "v4.icon" }),
            new TemplateSlotDef("label", false, new[] { "v4.text" }),
            new TemplateSlotDef("spacer", false, new[] { "v4.spacer" }),
        }),
        new("v4.info_row", new[]
        {
            new TemplateSlotDef("lead", true, new[] { "v4.icon" }),
            new TemplateSlotDef("text", true, new[] { "v4.text" }),
            new TemplateSlotDef("action", false, new[] { "v4.button" }),
            new TemplateSlotDef("spacer", false, new[] { "v4.spacer" }),
        }),
    };

    /// <summary>
    /// Closed primitive -> kernel and props-schema pairing. Each factory
    /// returns fresh JSON nodes on every call (a JsonNode can only have one
    /// parent). This is the single source for draft item schemas and for the
    /// static v4 authoring catalog.
    /// </summary>
    private static readonly (string Id, string Kernel, Func<JsonObject> Props)[] PrimitiveDefs =
    {
        ("v4.button", "button", () => ButtonFamilyProps(withChecked: false, withSplit: false)),
        ("v4.state_button", "state_button", () => ButtonFamilyProps(withChecked: true, withSplit: false)),
        ("v4.split_state_button", "split_state_button", () => ButtonFamilyProps(withChecked: true, withSplit: true)),
        ("v4.icon", "icon", IconProps),
        ("v4.text", "text", TextProps),
        ("v4.slider", "slider", SliderProps),
        ("v4.slider_trailing_button", "slider_trailing_button", TrailingProps),
        ("v4.spacer", "spacer", SpacerProps),
    };

    private static readonly string[] Templates = TemplateDefs.Select(definition => definition.Id).ToArray();

    private static readonly string[] Kinds = PrimitiveDefs.Select(definition => definition.Id).ToArray();

    public static bool IsDraftTool(string tool) => Array.IndexOf(DraftToolNames, tool) >= 0;

    public static string AccessLevelName(McpAccessLevel level)
        => level == McpAccessLevel.Draft ? "draft" : "read_only";

    /// <summary>The read-only tier: four no-argument wcb_* tools.</summary>
    public static IReadOnlyList<McpToolDefinition> ReadOnlyTools() => new[]
    {
        new McpToolDefinition(
            StatusTool,
            "Read WinControlBar MCP status: current access level (read_only or draft), whether draft tools are available, and Hub connection/control status. Never returns tokens or secrets.",
            EmptyObjectSchema()),
        new McpToolDefinition(
            GuideTool,
            "Read the authoritative feature-editor guide for this server: role, current access level, end-to-end workflow, draft rules, Provider backend responsibilities/limits, recommended provider location, approval boundary, and notes. Call this before authoring a control group or Provider.",
            EmptyObjectSchema()),
        new McpToolDefinition(
            CatalogTool,
            "Read the static v4 draft-authoring catalog: templates with slots and allowed primitives, primitives with kernel and closed props schemas, glyphs, and limits. This is the authoritative closed set for control_group_draft_create/update and requires no Hub connection.",
            EmptyObjectSchema()),
        new McpToolDefinition(
            SnapshotTool,
            "Read the legacy v2 compatibility snapshot from the Hub (legacy rows/tiles projection only). This is NOT the current v4 control model and does not list v4 control groups or drafts; use the v4 draft tools for authoring.",
            EmptyObjectSchema())
    };

    /// <summary>The Draft tier: six declarative draft tools plus one backend launch proposal tool.</summary>
    public static IReadOnlyList<McpToolDefinition> DraftTools() => new[]
    {
        new McpToolDefinition(
            ListTool,
            "List declarative control-group drafts as summaries {id,title,template,baseSha256,status,validation?,updatedAt}. Envelopes/items are never included; use read for the full envelope. Drafts have no execution, approval, install or device authority.",
            RootSchema(Array.Empty<string>(), new JsonObject())),
        new McpToolDefinition(
            ReadTool,
            "Read one declarative control-group draft by id.",
            RootSchema(new[] { "id" }, new JsonObject { ["id"] = IdSchema() })),
        new McpToolDefinition(
            CreateTool,
            "Create a declarative control-group draft from a closed-set envelope. Stores draft data only; never executes it. Use the user's language and functional semantics for title and control text; never use template/primitive technical names as titles and never put code or long explanations in controls.",
            RootSchema(new[] { "envelope" }, new JsonObject { ["envelope"] = EnvelopeSchema() })),
        new McpToolDefinition(
            UpdateTool,
            "Replace a declarative control-group draft using compare-and-swap (baseSha256). Stores draft data only; never executes it. Read the draft first and pass its current baseSha256.",
            RootSchema(
                new[] { "id", "envelope", "baseSha256" },
                new JsonObject
                {
                    ["id"] = IdSchema(),
                    ["envelope"] = EnvelopeSchema(),
                    ["baseSha256"] = Sha256Schema()
                })),
        new McpToolDefinition(
            ValidateTool,
            "Validate a stored declarative control-group draft and record the result. Never executes it; fix any reported error, update the draft, then re-validate before request_review.",
            RootSchema(
                new[] { "id" },
                new JsonObject
                {
                    ["id"] = IdSchema(),
                    ["baseSha256"] = Sha256Schema()
                })),
        new McpToolDefinition(
            RequestReviewTool,
            "Mark a validated declarative control-group draft as ready_for_review. Review is not approval, installation, deployment or execution; the user must still preview and approve/deploy it in the App.",
            RootSchema(
                new[] { "id", "baseSha256" },
                new JsonObject
                {
                    ["id"] = IdSchema(),
                    ["baseSha256"] = Sha256Schema()
                })),
        new McpToolDefinition(
            ProviderBackendProposeTool,
            "Record a pending Provider backend launch proposal for an existing draft whose baseSha256 matches; never starts, registers, installs or approves the Provider. " +
            "For a newly written provider the recommended location is %APPDATA%\\WinControlBar\\providers\\<providerId>\\<version>\\; if the user specifies a custom location, use that absolute path instead. " +
            "Custom paths are shown with a warning and the executable path is hashed at approval. The tool only stores the proposal for explicit user approval in the App.",
            RootSchema(
                new[] { "draftId", "baseSha256", "providerId", "executablePath" },
                new JsonObject
                {
                    ["draftId"] = IdSchema(),
                    ["baseSha256"] = Sha256Schema(),
                    ["providerId"] = ProviderIdSchema(),
                    ["executablePath"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 3,
                        ["maxLength"] = MaxPathLength,
                        ["pattern"] = WindowsAbsolutePathPattern,
                        ["description"] = "Absolute local Windows path (drive letter, no UNC) to the Provider backend executable. Recommended: %APPDATA%\\WinControlBar\\providers\\<providerId>\\<version>\\; custom user-specified absolute paths are allowed."
                    },
                    ["arguments"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["maxItems"] = MaxArguments,
                        ["items"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["minLength"] = 1,
                            ["maxLength"] = MaxArgumentLength,
                            ["pattern"] = "^[^\\u0000\\r\\n]+$",
                            ["description"] = "One command-line argument (1-256 characters, no NUL or newline)."
                        },
                        ["description"] = "Optional command-line arguments passed to the Provider backend at launch."
                    },
                    ["workingDirectory"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 3,
                        ["maxLength"] = MaxPathLength,
                        ["pattern"] = WindowsAbsolutePathPattern,
                        ["description"] = "Optional absolute local Windows working directory for the Provider backend."
                    },
                    ["version"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["minLength"] = 1,
                        ["maxLength"] = 32,
                        ["pattern"] = VersionPattern,
                        ["description"] = "Optional provider version label used with the recommended %APPDATA%\\WinControlBar\\providers\\<providerId>\\<version>\\ location."
                    }
                }))
    };

    /// <summary>
    /// Static v4 draft-authoring catalog derived from the same closed sets as
    /// the draft tools; no Hub connection or token is involved.
    /// </summary>
    public static JsonObject BuildAuthoringCatalog()
    {
        var templates = new JsonArray();
        foreach (var template in TemplateDefs)
        {
            var slots = new JsonArray();
            foreach (var slot in template.Slots)
            {
                var primitives = new JsonArray();
                foreach (string primitive in slot.Primitives)
                    primitives.Add(primitive);
                slots.Add(new JsonObject
                {
                    ["slot"] = slot.Slot,
                    ["required"] = slot.Required,
                    ["primitives"] = primitives
                });
            }
            templates.Add(new JsonObject
            {
                ["id"] = template.Id,
                ["slots"] = slots
            });
        }

        var primitivesArray = new JsonArray();
        foreach (var primitive in PrimitiveDefs)
        {
            primitivesArray.Add(new JsonObject
            {
                ["id"] = primitive.Id,
                ["kernel"] = primitive.Kernel,
                ["props"] = primitive.Props()
            });
        }

        var glyphs = new JsonArray();
        foreach (string glyph in Glyphs)
            glyphs.Add(glyph);

        var limits = new JsonObject
        {
            ["maxItemsPerGroup"] = ControlV4Validator.MaxItemsPerGroup,
            ["maxTitleLength"] = MaxTitleLength,
            ["maxItemIdLength"] = MaxIdLength,
            ["maxEnvelopeBytes"] = ControlGroupDraftStore.MaxEnvelopeBytes,
            ["maxDraftsTotal"] = ControlGroupDraftStore.MaxDraftsTotal,
            ["maxTemplates"] = TemplateDefs.Length,
            ["maxPrimitives"] = PrimitiveDefs.Length,
            ["maxSlotsPerTemplate"] = ControlV4Validator.MaxSlotsPerTemplate,
            ["maxAbsNumber"] = MaxAbsNumber,
            ["maxArgumentCount"] = MaxArguments,
            ["maxArgumentLength"] = MaxArgumentLength,
            ["maxPathLength"] = MaxPathLength
        };

        return new JsonObject
        {
            ["schemaVersion"] = 1,
            ["kind"] = "v4-authoring-catalog",
            ["catalogVersion"] = AuthoringCatalogVersion,
            ["templates"] = templates,
            ["primitives"] = primitivesArray,
            ["glyphs"] = glyphs,
            ["limits"] = limits
        };
    }

    /// <summary>
    /// Structured read-only guide returned by wcb_authoring_guide. The
    /// current access tier is resolved by the backend from the engine level.
    /// </summary>
    public static JsonObject BuildAuthoringGuide(McpAccessLevel level)
    {
        string access = AccessLevelName(level);
        var workflow = new JsonArray();
        AddRange(workflow, new[]
        {
            "Call wcb_status to read Hub connection/control status and the current MCP access tier (mcp.level / draftToolsAvailable).",
            "Call wcb_authoring_guide for this contract and wcb_catalog_describe for the v4 draft-authoring catalog (templates, slots, primitives, props, glyphs, limits). wcb_snapshot_read is only a legacy v2 compatibility snapshot, not current v4 controls.",
            "Read existing drafts with control_group_draft_list and control_group_draft_read before editing; preserve the user's intent and wording where possible.",
            "Create with control_group_draft_create, or update with control_group_draft_update using the current baseSha256 compare-and-swap value.",
            "Validate with control_group_draft_validate; if validation fails, fix the draft, update it again, and re-validate.",
            "Call control_group_draft_request_review with a fresh baseSha256. Review is not approval, deployment or execution.",
            "Write the matching Provider backend implementation that supplies control state, receives input events from Hub, and performs the real feature control.",
            "Record the backend launch address with provider_backend_propose, bound to the draft's current baseSha256. Only use a custom absolute path if the user specified one; otherwise use the recommended provider location.",
            "Tell the user to open the App control-group page, preview the draft, and approve/deploy it. Drafts and proposals never run, register, deploy or auto-start by themselves."
        });

        var responsibilities = new JsonArray();
        AddRange(responsibilities, new[]
        {
            "Supply the control information and runtime state the App displays for the draft's control group.",
            "Register as this Provider with the Hub and keep its lease alive with heartbeats.",
            "Receive user input events from Hub for the deployed controls and perform the corresponding real feature control.",
            "Patch only whitelisted runtime state fields allowed for each control kind using this Provider's own Provider write credential."
        });

        var lifecycle = new JsonArray();
        AddRange(lifecycle, new[]
        {
            "Discover Hub from hub.json or the --hub-file argument (loopback only).",
            "Register with this Provider's own Provider write credential; register accepts an empty body or {} and rejects metadata.",
            "Heartbeat to stay online and pull input events from Hub.",
            "Handle events, apply whitelisted runtime state patches, and execute the real feature control.",
            "Exit cleanly when the user or App stops the Provider; only the App may approve, deploy, roll back, retire, or enable Provider auto-start."
        });

        var forbidden = new JsonArray();
        AddRange(forbidden, new[]
        {
            "Never publish layouts, templates, or static properties; Provider publish endpoints are forbidden.",
            "Never use manageToken or any other Provider's credentials.",
            "Never call App-only deployment, rollback, retire, or control endpoints.",
            "Never approve, deploy, activate Provider auto-start, or bypass user confirmation in App.",
            "Never put code, template/primitive technical names, or long explanations into control titles or content."
        });

        var draft = new JsonObject
        {
            ["schemaVersion"] = ControlGroupDraftStore.DraftSchemaVersion,
            ["statuses"] = StringArray("draft", "ready_for_review"),
            ["envelopeSchema"] = new JsonObject
            {
                ["required"] = StringArray("draftSchemaVersion", "id", "title", "template", "items"),
                ["draftSchemaVersion"] = ControlGroupDraftStore.DraftSchemaVersion,
                ["idPattern"] = IdPattern,
                ["titleMaxLength"] = MaxTitleLength,
                ["itemsMin"] = 1,
                ["itemsMax"] = ControlV4Validator.MaxItemsPerGroup
            },
            ["contentRules"] = StringArray(
                "Use the user's language for title and control content.",
                "Use functional semantics; never use template or primitive technical ids (for example v4.slider_row or v4.button) as titles or labels.",
                "Keep controls concise; do not put code or long explanations into controls.",
                "Use wcb_catalog_describe for the authoritative closed templates, slots, primitives, props schemas, glyphs, and limits."),
            ["tools"] = StringArray(DraftToolNames),
            ["execution"] = "Draft operations store and validate data only. They never execute, approve, install, deploy, launch a backend, bind a Provider, or control a device."
        };

        return new JsonObject
        {
            ["role"] = RoleText,
            ["currentAccess"] = access,
            ["workflow"] = workflow,
            ["provider"] = new JsonObject
            {
                ["responsibilities"] = responsibilities,
                ["lifecycle"] = lifecycle,
                ["forbidden"] = forbidden,
                ["tokens"] = new JsonObject
                {
                    ["providerWriteCredential"] = "Use only this Provider's own Provider write credential for register, heartbeat, event pull, whitelisted runtime state patch, and actual feature execution.",
                    ["manageToken"] = "Forbidden for Provider backends; only the App uses manageToken for deployment control.",
                    ["otherProviderCredentials"] = "Forbidden; never read or use another Provider's credential."
                },
                ["discovery"] = new JsonObject
                {
                    ["hubJson"] = "Default Hub discovery file: %LOCALAPPDATA%\\WinControlBarDeck\\v2\\hub.json",
                    ["argument"] = "--hub-file <path>",
                    ["loopbackOnly"] = true
                },
                ["recommendedLocation"] = RecommendedProviderLocation,
                ["customLocation"] = "If the user specifies a custom location, use that absolute path. Custom paths are shown with a warning and the executable path is hashed at approval.",
                ["addressProposalTool"] = ProviderBackendProposeTool,
                ["userApprovalRequired"] = true
            },
            ["draft"] = draft,
            ["notes"] = StringArray(
                "Read-only is the default tier and lists only the four read-only tools (wcb_status, wcb_authoring_guide, wcb_catalog_describe, wcb_snapshot_read). Writing drafts or provider proposals requires the user to enable draft permission in the App \"Connect Agent\" (\"连接 Agent\") screen and reconnect; the draft tier adds the control_group_draft_* tools and provider_backend_propose.",
                "Permission is memory-only for the current App session and returns to read_only when draft permission is disabled, MCP stops, or the App exits. Always trust the tool list and wcb_status.mcp.level / draftToolsAvailable for the current tier.",
                "If draft tools are not listed, ask the user to enable draft permission in the App and reconnect; never try to bypass access checks.",
                "wcb_catalog_describe returns the v4 draft-authoring catalog. wcb_snapshot_read is only a legacy v2 compatibility snapshot.",
                "provider_backend_propose only records a pending launch proposal for an existing draft with matching baseSha256; it never starts, registers, or approves a Provider.",
                "Nothing runs or deploys automatically: the user must preview and approve/deploy the draft in the App control-group page.",
                "Never put secrets, tokens, credentials, or executable code into drafts, control text, or proposal arguments."
            )
        };
    }

    /// <summary>
    /// Concise authoritative initialize.instructions text. The tier sentence
    /// reflects the engine's current access level at initialize time.
    /// </summary>
    public static string BuildInstructions(McpAccessLevel level)
    {
        bool draft = level == McpAccessLevel.Draft;
        var builder = new StringBuilder();
        builder.Append(RoleText).Append("\n\n");
        if (draft)
        {
            builder.Append("Current MCP access tier: draft. The tool list contains the four read-only tools plus the six control_group_draft_* tools and provider_backend_propose. Access is memory-only for this App session and returns to read_only when draft permission is disabled, MCP stops, or the App exits; the current tier is always authoritative from the tool list and wcb_status.mcp.level.\n\n");
        }
        else
        {
            builder.Append("Current MCP access tier: read_only (default). Read-only default tools=3 core wcb tools (wcb_status, wcb_catalog_describe, wcb_snapshot_read) + wcb_authoring_guide = 4 read-only tools; no draft tools or provider_backend_propose are available. Writing drafts or provider proposals requires the user to enable draft permission in the App \"Connect Agent\" (\"连接 Agent\") screen and reconnect; the current tier is always authoritative from the tool list and wcb_status.mcp.level.\n\n");
        }
        builder.Append("Workflow:\n");
        builder.Append("1. Call wcb_status to read Hub connection/control status and the current MCP access tier.\n");
        builder.Append("2. Call wcb_authoring_guide for this contract and wcb_catalog_describe for the v4 draft-authoring catalog (templates, slots, primitives, props schemas, glyphs, limits). wcb_snapshot_read is only a legacy v2 compatibility snapshot, not current v4 controls.\n");
        builder.Append("3. Read existing drafts with control_group_draft_list and control_group_draft_read before editing.\n");
        builder.Append("4. Create with control_group_draft_create or update with control_group_draft_update using compare-and-swap baseSha256.\n");
        builder.Append("5. Validate with control_group_draft_validate; fix all errors, update again if needed, and re-validate.\n");
        builder.Append("6. Mark ready for review with control_group_draft_request_review using a fresh baseSha256. Review is not approval or deployment.\n");
        builder.Append("7. Write the matching Provider backend implementation.\n");
        builder.Append("8. Submit the backend launch address with provider_backend_propose, bound to the draft's current baseSha256.\n");
        builder.Append("9. Tell the user to preview the draft in the App control-group page and approve/deploy it. Drafts and proposals never run, register, or deploy automatically.\n\n");
        builder.Append("Provider backend contract:\n");
        builder.Append("- Discover Hub from hub.json (default %LOCALAPPDATA%\\WinControlBarDeck\\v2\\hub.json) or the --hub-file argument.\n");
        builder.Append("- Use only this Provider's own Provider write credential for register, heartbeat, event pull, whitelisted runtime state patch, and actual feature execution.\n");
        builder.Append("- Supply the App's control information/state, receive user input events from Hub, and perform the corresponding real feature control.\n");
        builder.Append("- Never publish layouts/templates/static properties; never use manageToken or any other Provider's credential.\n");
        builder.Append("- Only the App/user may approve, deploy, activate Provider auto-start, roll back, retire, or bypass user confirmation; you cannot.\n");
        builder.Append("- Recommended location for a newly written provider: " + RecommendedProviderLocation + ". If the user specifies a custom location, use that absolute path; custom paths are shown with a warning and the executable path is hashed at approval.\n\n");
        builder.Append("Content rules:\n");
        builder.Append("- Title and control content use the user's language and functional semantics; never use template or primitive technical names as titles.\n");
        builder.Append("- Do not put code or long explanations into controls.\n");
        builder.Append("- provider_backend_propose only records a pending proposal for user approval; it never starts, registers, or deploys a Provider.");
        return builder.ToString();
    }

    /// <summary>
    /// Closed-set argument validation shared by the engine (pre-dispatch) and
    /// the backend (defence in depth). Envelope internals are validated by the
    /// draft store, which applies the full v4 model validator.
    /// </summary>
    public static bool TryValidateArguments(
        string tool,
        JsonElement arguments,
        out string errorCode,
        out string? errorPath)
    {
        errorCode = "";
        errorPath = null;

        string[] allowed;
        string[] required;
        switch (tool)
        {
            case StatusTool:
            case GuideTool:
            case CatalogTool:
            case SnapshotTool:
            case ListTool:
                allowed = Array.Empty<string>();
                required = Array.Empty<string>();
                break;
            case ReadTool:
                allowed = new[] { "id" };
                required = new[] { "id" };
                break;
            case CreateTool:
                allowed = new[] { "envelope" };
                required = new[] { "envelope" };
                break;
            case UpdateTool:
                allowed = new[] { "id", "envelope", "baseSha256" };
                required = new[] { "id", "envelope", "baseSha256" };
                break;
            case ValidateTool:
                allowed = new[] { "id", "baseSha256" };
                required = new[] { "id" };
                break;
            case RequestReviewTool:
                allowed = new[] { "id", "baseSha256" };
                required = new[] { "id", "baseSha256" };
                break;
            case ProviderBackendProposeTool:
                allowed = new[]
                {
                    "draftId", "baseSha256", "providerId", "executablePath",
                    "arguments", "workingDirectory", "version"
                };
                required = new[] { "draftId", "baseSha256", "providerId", "executablePath" };
                break;
            default:
                errorCode = "unknown_tool";
                errorPath = "$";
                return false;
        }

        if (arguments.ValueKind != JsonValueKind.Object && arguments.ValueKind != JsonValueKind.Undefined)
        {
            errorCode = "invalid_argument";
            errorPath = "$";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in arguments.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    errorCode = "duplicate_argument";
                    errorPath = "$";
                    return false;
                }
                if (Array.IndexOf(allowed, property.Name) < 0)
                {
                    errorCode = "unexpected_argument";
                    errorPath = "$";
                    return false;
                }
                switch (property.Name)
                {
                    case "id":
                    case "draftId":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsDraftId(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$." + property.Name;
                            return false;
                        }
                        break;
                    case "providerId":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsProviderId(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.providerId";
                            return false;
                        }
                        break;
                    case "baseSha256":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsLowerSha256(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.baseSha256";
                            return false;
                        }
                        break;
                    case "envelope":
                        if (property.Value.ValueKind != JsonValueKind.Object)
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.envelope";
                            return false;
                        }
                        break;
                    case "executablePath":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsLocalAbsoluteWindowsPath(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.executablePath";
                            return false;
                        }
                        break;
                    case "workingDirectory":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsLocalAbsoluteWindowsPath(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.workingDirectory";
                            return false;
                        }
                        break;
                    case "version":
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsProviderVersion(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.version";
                            return false;
                        }
                        break;
                    case "arguments":
                        if (property.Value.ValueKind != JsonValueKind.Array ||
                            !AreValidArguments(property.Value))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.arguments";
                            return false;
                        }
                        break;
                }
            }
        }

        foreach (string name in required)
        {
            if (!seen.Contains(name))
            {
                errorCode = "missing_argument";
                errorPath = "$." + name;
                return false;
            }
        }
        return true;
    }

    private static bool IsDraftId(string value)
    {
        if (value.Length < 1 || value.Length > MaxIdLength || value[0] < 'a' || value[0] > 'z')
            return false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-'))
                return false;
        }
        return true;
    }

    private static bool IsProviderId(string value)
        => IsDraftId(value) && !value.EndsWith('.');

    private static bool IsLowerSha256(string value)
    {
        if (value.Length != 64)
            return false;
        foreach (char c in value)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
                return false;
        }
        return true;
    }

    private static bool IsLocalAbsoluteWindowsPath(string value)
    {
        if (value.Length < 3 || value.Length > MaxPathLength)
            return false;
        if (!((value[0] >= 'A' && value[0] <= 'Z') || (value[0] >= 'a' && value[0] <= 'z')))
            return false;
        if (value[1] != ':')
            return false;
        if (value[2] != '\\' && value[2] != '/')
            return false;
        foreach (char c in value)
        {
            if (char.IsControl(c))
                return false;
        }
        return true;
    }

    private static bool IsProviderVersion(string value)
    {
        if (value.Length < 1 || value.Length > 32 || value == "." || value == "..")
            return false;
        foreach (char c in value)
        {
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                      c == '.' || c == '_' || c == '+' || c == '-';
            if (!ok)
                return false;
        }
        return true;
    }

    private static bool AreValidArguments(JsonElement array)
    {
        if (array.GetArrayLength() > MaxArguments)
            return false;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                return false;
            string? value = item.GetString();
            if (value == null || value.Length < 1 || value.Length > MaxArgumentLength)
                return false;
            if (value.IndexOf('\0') >= 0 || value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0)
                return false;
        }
        return true;
    }

    // ---------- schema builders (fresh objects on every call) ----------

    private static JsonObject EmptyObjectSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(),
        ["additionalProperties"] = false
    };

    private static JsonObject RootSchema(string[] required, JsonObject properties) => new()
    {
        ["type"] = "object",
        ["required"] = Arr(required),
        ["properties"] = properties,
        ["additionalProperties"] = false
    };

    private static JsonArray Arr(params string[] values)
    {
        var array = new JsonArray();
        foreach (string value in values)
            array.Add(value);
        return array;
    }

    private static JsonArray StringArray(params string[] values) => Arr(values);

    private static void AddRange(JsonArray array, IEnumerable<string> values)
    {
        foreach (string value in values)
            array.Add(value);
    }

    private static JsonObject IdSchema() => new()
    {
        ["type"] = "string",
        ["minLength"] = 1,
        ["maxLength"] = MaxIdLength,
        ["pattern"] = IdPattern
    };

    private static JsonObject ProviderIdSchema() => new()
    {
        ["type"] = "string",
        ["minLength"] = 1,
        ["maxLength"] = MaxIdLength,
        ["pattern"] = IdPattern,
        ["description"] = "Provider identifier (lowercase letters, digits, '_', '.', '-'; must start with a lowercase letter)."
    };

    private static JsonObject Sha256Schema() => new()
    {
        ["type"] = "string",
        ["minLength"] = 64,
        ["maxLength"] = 64,
        ["pattern"] = Sha256Pattern
    };

    private static JsonObject BoolSchema() => new() { ["type"] = "boolean" };

    private static JsonObject TextSchema(int maxLength, int minLength = 0) => new()
    {
        ["type"] = "string",
        ["minLength"] = minLength,
        ["maxLength"] = maxLength
    };

    private static JsonObject EnumSchema(int maxLength, params string[] values) => new()
    {
        ["type"] = "string",
        ["maxLength"] = maxLength,
        ["enum"] = Arr(values)
    };

    private static JsonObject GlyphSchema() => EnumSchema(1, Glyphs);

    private static JsonObject NumberSchema(bool positiveOnly = false)
    {
        var schema = new JsonObject
        {
            ["type"] = "number",
            ["maximum"] = MaxAbsNumber
        };
        if (positiveOnly)
            schema["exclusiveMinimum"] = 0;
        else
            schema["minimum"] = -MaxAbsNumber;
        return schema;
    }

    private static JsonObject ClosedProps(string[] required, JsonObject properties, JsonArray? anyOf = null)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["required"] = Arr(required),
            ["properties"] = properties,
            ["additionalProperties"] = false
        };
        if (anyOf != null)
            schema["anyOf"] = anyOf;
        return schema;
    }

    private static JsonObject InteractiveProps()
    {
        return new JsonObject
        {
            ["visible"] = BoolSchema(),
            ["enabled"] = BoolSchema(),
            ["automationName"] = TextSchema(128),
            ["status"] = EnumSchema(16, "ok", "busy", "warning", "error", "offline"),
            ["statusText"] = TextSchema(32),
            ["errorCode"] = new JsonObject
            {
                ["type"] = "string",
                ["minLength"] = 1,
                ["maxLength"] = 32,
                ["pattern"] = ErrorCodePattern
            }
        };
    }

    private static JsonObject ButtonFamilyProps(bool withChecked, bool withSplit)
    {
        var props = InteractiveProps();
        props["variant"] = EnumSchema(16, "standard", "accent", "subtle", "danger");
        props["glyph"] = GlyphSchema();
        props["label"] = TextSchema(128, minLength: 1);
        if (withChecked)
            props["checked"] = BoolSchema();
        if (withChecked || withSplit)
            props["busy"] = BoolSchema();
        if (withSplit)
        {
            props["moreGlyph"] = GlyphSchema();
            props["moreEnabled"] = BoolSchema();
        }
        var anyOf = new JsonArray(
            new JsonObject { ["required"] = Arr("glyph") },
            new JsonObject { ["required"] = Arr("label") });
        return ClosedProps(Array.Empty<string>(), props, anyOf);
    }

    private static JsonObject IconProps()
    {
        var props = new JsonObject
        {
            ["visible"] = BoolSchema(),
            ["glyph"] = GlyphSchema(),
            ["size"] = EnumSchema(16, "small", "medium", "large"),
            ["tone"] = EnumSchema(16, "default", "secondary", "accent", "success", "warning", "danger"),
            ["automationName"] = TextSchema(128)
        };
        return ClosedProps(new[] { "glyph" }, props);
    }

    private static JsonObject TextProps()
    {
        var props = new JsonObject
        {
            ["visible"] = BoolSchema(),
            ["text"] = TextSchema(512),
            ["typography"] = EnumSchema(16, "title", "body", "caption", "value"),
            ["tone"] = EnumSchema(16, "default", "secondary", "accent", "success", "warning", "danger"),
            ["maxLines"] = new JsonObject
            {
                ["type"] = "integer",
                ["minimum"] = 1,
                ["maximum"] = 3
            },
            ["automationName"] = TextSchema(128)
        };
        return ClosedProps(new[] { "text" }, props);
    }

    private static JsonObject SliderProps()
    {
        var props = InteractiveProps();
        props["busy"] = BoolSchema();
        props["min"] = NumberSchema();
        props["max"] = NumberSchema();
        props["step"] = NumberSchema(positiveOnly: true);
        props["value"] = NumberSchema();
        props["unit"] = TextSchema(32);
        props["showValue"] = BoolSchema();
        return ClosedProps(new[] { "min", "max", "step", "value" }, props);
    }

    private static JsonObject TrailingProps()
    {
        JsonObject Branch(string mode, bool withChecked)
        {
            var props = InteractiveProps();
            props["mode"] = EnumSchema(8, mode);
            props["glyph"] = GlyphSchema();
            var required = new List<string> { "mode", "glyph" };
            if (withChecked)
            {
                props["checked"] = BoolSchema();
                required.Add("checked");
            }
            return ClosedProps(required.ToArray(), props);
        }

        return new JsonObject
        {
            ["anyOf"] = new JsonArray(Branch("click", withChecked: false), Branch("toggle", withChecked: true))
        };
    }

    private static JsonObject SpacerProps()
    {
        var props = new JsonObject
        {
            ["visible"] = BoolSchema(),
            ["width"] = new JsonObject
            {
                ["type"] = "number",
                ["minimum"] = 0,
                ["maximum"] = 480
            },
            ["grow"] = BoolSchema()
        };
        return ClosedProps(Array.Empty<string>(), props);
    }

    private static JsonObject PropsUnion()
    {
        var branches = new JsonArray();
        foreach (var primitive in PrimitiveDefs)
            branches.Add(primitive.Props());
        return new JsonObject { ["anyOf"] = branches };
    }

    /// <summary>
    /// One if/then refinement per primitive kind: when the item's kind is K,
    /// its props must satisfy exactly K's closed props schema. This only
    /// narrows the advertised contract (it can never admit an argument that
    /// the executor would have rejected); server-side argument validation is
    /// unchanged.
    /// </summary>
    private static JsonArray KindPropsConditionals()
    {
        var conditionals = new JsonArray();
        foreach (var primitive in PrimitiveDefs)
        {
            conditionals.Add(new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["kind"] = new JsonObject { ["enum"] = Arr(primitive.Id) }
                    },
                    ["required"] = Arr("kind")
                },
                ["then"] = new JsonObject
                {
                    ["properties"] = new JsonObject { ["props"] = primitive.Props() }
                }
            });
        }
        return conditionals;
    }

    private static JsonObject ItemSchema() => new()
    {
        ["type"] = "object",
        ["required"] = Arr("id", "slot", "kind", "props"),
        ["properties"] = new JsonObject
        {
            ["id"] = IdSchema(),
            ["slot"] = new JsonObject
            {
                ["type"] = "string",
                ["minLength"] = 1,
                ["maxLength"] = 16,
                ["pattern"] = SlotPattern
            },
            ["kind"] = EnumSchema(32, Kinds),
            ["props"] = PropsUnion()
        },
        ["additionalProperties"] = false,
        ["allOf"] = KindPropsConditionals()
    };

    private static JsonObject EnvelopeSchema() => new()
    {
        ["type"] = "object",
        ["required"] = Arr("draftSchemaVersion", "id", "title", "template", "items"),
        ["properties"] = new JsonObject
        {
            ["draftSchemaVersion"] = new JsonObject
            {
                ["type"] = "integer",
                ["enum"] = new JsonArray { 1 }
            },
            ["id"] = IdSchema(),
            ["title"] = TextSchema(MaxTitleLength, minLength: 1),
            ["template"] = EnumSchema(32, Templates),
            ["items"] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 1,
                ["maxItems"] = ControlV4Validator.MaxItemsPerGroup,
                ["items"] = ItemSchema()
            }
        },
        ["additionalProperties"] = false
    };
}
