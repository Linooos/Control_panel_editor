using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinControlBar.App.Mcp;

/// <summary>
/// v4 P4 declarative control-group draft tool family. The six
/// control_group_draft_* tools can only describe, validate, store and mark
/// declarative drafts for review. They never approve, install, execute,
/// launch, stop, bind a backend or touch a device, and they are only listed
/// at the Draft access level. Every input schema is closed
/// (additionalProperties:false at every object level), and each draft item
/// pairs its kind with that primitive's exact props schema via if/then
/// conditionals (the base props union remains as a fallback for consumers
/// that ignore if/then).
/// </summary>
internal static class ControlGroupDraftTools
{
    public const string ListTool = "control_group_draft_list";
    public const string ReadTool = "control_group_draft_read";
    public const string CreateTool = "control_group_draft_create";
    public const string UpdateTool = "control_group_draft_update";
    public const string ValidateTool = "control_group_draft_validate";
    public const string RequestReviewTool = "control_group_draft_request_review";

    public static readonly string[] DraftToolNames =
    {
        ListTool, ReadTool, CreateTool, UpdateTool, ValidateTool, RequestReviewTool
    };

    private const string IdPattern = "^[a-z][a-z0-9_.-]{0,47}$";
    private const string SlotPattern = "^[a-z][a-z0-9_]{0,15}$";
    private const string Sha256Pattern = "^[0-9a-f]{64}$";
    private const string ErrorCodePattern = "^[a-z][a-z0-9_.-]{0,31}$";
    private const double MaxAbsNumber = 1_000_000_000d;

    private static readonly string[] Glyphs =
    {
        "\ue713", "\ue777", "\ue768", "\ue7e8", "\ue945", "\ue9ca",
        "\ue8d8", "\ueb50", "\uece4", "\ue70f", "\ue721", "\ue735"
    };

    private static readonly string[] Templates =
    {
        "v4.slider_row", "v4.slider_with_state", "v4.action_tile", "v4.split_tile", "v4.info_row"
    };

    private static readonly string[] Kinds =
    {
        "v4.button", "v4.state_button", "v4.split_state_button", "v4.icon",
        "v4.text", "v4.slider", "v4.slider_trailing_button", "v4.spacer"
    };

    /// <summary>
    /// Closed kind -> props-schema pairing. Each factory returns fresh JSON
    /// nodes on every call (a JsonNode can only have one parent).
    /// </summary>
    private static readonly (string Kind, Func<JsonObject> Props)[] KindPropsBranches =
    {
        ("v4.button", () => ButtonFamilyProps(withChecked: false, withSplit: false)),
        ("v4.state_button", () => ButtonFamilyProps(withChecked: true, withSplit: false)),
        ("v4.split_state_button", () => ButtonFamilyProps(withChecked: true, withSplit: true)),
        ("v4.icon", IconProps),
        ("v4.text", TextProps),
        ("v4.slider", SliderProps),
        ("v4.slider_trailing_button", TrailingProps),
        ("v4.spacer", SpacerProps),
    };

    public static bool IsDraftTool(string tool) => Array.IndexOf(DraftToolNames, tool) >= 0;

    /// <summary>The unchanged read-only tier: three no-argument wcb_* tools.</summary>
    public static IReadOnlyList<McpToolDefinition> ReadOnlyTools() => new[]
    {
        new McpToolDefinition("wcb_status", "Read connection status.", EmptyObjectSchema()),
        new McpToolDefinition("wcb_catalog_describe", "Read the allowed catalog summary.", EmptyObjectSchema()),
        new McpToolDefinition("wcb_snapshot_read", "Read the whitelisted control snapshot.", EmptyObjectSchema())
    };

    /// <summary>The Draft tier: six additional declarative draft tools.</summary>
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
            "Create a declarative control-group draft from a closed-set envelope. Stores draft data only; never executes it.",
            RootSchema(new[] { "envelope" }, new JsonObject { ["envelope"] = EnvelopeSchema() })),
        new McpToolDefinition(
            UpdateTool,
            "Replace a declarative control-group draft using compare-and-swap (baseSha256). Stores draft data only; never executes it.",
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
            "Validate a stored declarative control-group draft and record the result. Never executes it; use request_review to mark it for review.",
            RootSchema(
                new[] { "id" },
                new JsonObject
                {
                    ["id"] = IdSchema(),
                    ["baseSha256"] = Sha256Schema()
                })),
        new McpToolDefinition(
            RequestReviewTool,
            "Mark a validated declarative control-group draft as ready_for_review. Review is not approval, installation or execution.",
            RootSchema(
                new[] { "id", "baseSha256" },
                new JsonObject
                {
                    ["id"] = IdSchema(),
                    ["baseSha256"] = Sha256Schema()
                }))
    };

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
            case "wcb_status":
            case "wcb_catalog_describe":
            case "wcb_snapshot_read":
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
                        if (property.Value.ValueKind != JsonValueKind.String ||
                            !IsDraftId(property.Value.GetString()!))
                        {
                            errorCode = "invalid_argument";
                            errorPath = "$.id";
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
        if (value.Length < 1 || value.Length > 48 || value[0] < 'a' || value[0] > 'z')
            return false;
        for (int i = 1; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-'))
                return false;
        }
        return true;
    }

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

    private static JsonObject IdSchema() => new()
    {
        ["type"] = "string",
        ["minLength"] = 1,
        ["maxLength"] = 48,
        ["pattern"] = IdPattern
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
        foreach (var (_, props) in KindPropsBranches)
            branches.Add(props());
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
        foreach (var (kind, props) in KindPropsBranches)
        {
            conditionals.Add(new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject
                    {
                        ["kind"] = new JsonObject { ["enum"] = Arr(kind) }
                    },
                    ["required"] = Arr("kind")
                },
                ["then"] = new JsonObject
                {
                    ["properties"] = new JsonObject { ["props"] = props() }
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
            ["title"] = TextSchema(64, minLength: 1),
            ["template"] = EnumSchema(32, Templates),
            ["items"] = new JsonObject
            {
                ["type"] = "array",
                ["minItems"] = 1,
                ["maxItems"] = 5,
                ["items"] = ItemSchema()
            }
        },
        ["additionalProperties"] = false
    };
}
