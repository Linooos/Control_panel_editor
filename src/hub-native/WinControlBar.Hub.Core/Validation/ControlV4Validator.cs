// Native Hub copy of src/app-v3/Validation/ControlV4Validator.cs.
// Keep validation semantics identical to the shared Control Model v4 contract;
// only the namespace differs so Hub.Core never references the App assembly/UI.
using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace WinControlBar.Hub.Core.Validation;

public sealed class ControlV4Exception : Exception
{
    public ControlV4Exception(string code, string path = "$", string detail = "")
        : base(code + " at " + path + (detail.Length > 0 ? ": " + detail : ""))
    {
        Code = code;
        Path = path;
        Detail = detail;
    }

    public string Code { get; }
    public string Path { get; }
    public string Detail { get; }
}

public sealed class ControlCatalogV4
{
    public int SchemaVersion { get; init; }
    public string CatalogVersion { get; init; } = "";
    public IReadOnlyDictionary<string, ControlPrimitiveV4> Primitives { get; init; } =
        new ReadOnlyDictionary<string, ControlPrimitiveV4>(
            new Dictionary<string, ControlPrimitiveV4>(StringComparer.Ordinal));
    public IReadOnlyDictionary<string, ControlTemplateV4> Templates { get; init; } =
        new ReadOnlyDictionary<string, ControlTemplateV4>(
            new Dictionary<string, ControlTemplateV4>(StringComparer.Ordinal));
}

public sealed class ControlPrimitiveV4
{
    public string Id { get; init; } = "";
    public string Kernel { get; init; } = "";
}

public sealed class ControlTemplateV4
{
    public string Id { get; init; } = "";
    public IReadOnlyList<ControlTemplateSlotV4> Slots { get; init; } =
        Array.Empty<ControlTemplateSlotV4>();
}

public sealed class ControlTemplateSlotV4
{
    public string Slot { get; init; } = "";
    public IReadOnlyList<string> Primitives { get; init; } = Array.Empty<string>();
    public bool Required { get; init; }
}

public sealed class ControlGroupV4
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Template { get; init; } = "";
    public IReadOnlyList<ControlItemV4> Items { get; init; } = Array.Empty<ControlItemV4>();
}

public sealed class ControlItemV4
{
    public string Id { get; init; } = "";
    public string Slot { get; init; } = "";
    public string Kind { get; init; } = "";
    public long StateRev { get; init; }
    public string? AckOpId { get; init; }
    public ControlPropsV4 Props { get; init; } = new();
}

public sealed class ControlPropsV4
{
    public bool? Visible { get; init; }
    public bool? Enabled { get; init; }
    public bool? Busy { get; init; }
    public string? AutomationName { get; init; }
    public string? Status { get; init; }
    public string? StatusText { get; init; }
    public string? ErrorCode { get; init; }
    public string? Variant { get; init; }
    public string? Glyph { get; init; }
    public string? Label { get; init; }
    public bool? Checked { get; init; }
    public string? MoreGlyph { get; init; }
    public bool? MoreEnabled { get; init; }
    public string? Size { get; init; }
    public string? Tone { get; init; }
    public string? Text { get; init; }
    public string? Typography { get; init; }
    public int? MaxLines { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public double? Value { get; init; }
    public string? Unit { get; init; }
    public bool? ShowValue { get; init; }
    public string? Mode { get; init; }
    public double? Width { get; init; }
    public bool? Grow { get; init; }

    public bool EffectiveVisible => Visible ?? true;
    public bool EffectiveEnabled => Enabled ?? true;
    public bool EffectiveBusy => Busy ?? false;
    public bool EffectiveShowValue => ShowValue ?? true;
    public bool EffectiveMoreEnabled => MoreEnabled ?? true;
    public double EffectiveWidth => Width ?? 0.0;
    public bool EffectiveGrow => Grow ?? false;
}

public sealed class ControlEventV4
{
    public int SchemaVersion { get; init; }
    public string Type { get; init; } = "";
    public string GroupId { get; init; } = "";
    public string ItemId { get; init; } = "";
    public string? OpId { get; init; }
    public string? GestureId { get; init; }
    public bool? ToggleValue { get; init; }
    public double? NumericValue { get; init; }
}

public static class ControlV4Validator
{
    public const int SchemaVersion = 4;
    public const int MaxFrameBytes = 256 * 1024;
    public const int MaxCatalogBytes = 128 * 1024;
    public const int MaxDepth = 16;
    public const int MaxGroupsPerProvider = 16;
    public const int MaxGroupsTotal = 64;
    public const int MaxItemsPerGroup = 5;
    public const int MaxPrimitives = 128;
    public const int MaxTemplates = 64;
    public const int MaxSlotsPerTemplate = 5;
    public const double MaxAbsNumber = 1_000_000_000.0;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static readonly HashSet<char> AllowedGlyphs = new()
    {
        '\ue713', '\ue777', '\ue768', '\ue7e8', '\ue945', '\ue9ca',
        '\ue8d8', '\ueb50', '\uece4', '\ue70f', '\ue721', '\ue735',
    };

    private static readonly HashSet<string> StatusSet = Set("ok", "busy", "warning", "error", "offline");
    private static readonly HashSet<string> VariantSet = Set("standard", "accent", "subtle", "danger");
    private static readonly HashSet<string> SizeSet = Set("small", "medium", "large");
    private static readonly HashSet<string> ToneSet = Set("default", "secondary", "accent", "success", "warning", "danger");
    private static readonly HashSet<string> TypographySet = Set("title", "body", "caption", "value");
    private static readonly HashSet<string> ModeSet = Set("click", "toggle");

    private static readonly HashSet<string> CommonInteractive = Set(
        "visible", "enabled", "automationName", "status", "statusText", "errorCode");
    private static readonly HashSet<string> ButtonFields = With(CommonInteractive, "variant", "glyph", "label");
    private static readonly HashSet<string> StateFields = With(ButtonFields, "checked", "busy");
    private static readonly HashSet<string> SplitFields = With(ButtonFields, "checked", "busy", "moreGlyph", "moreEnabled");

    private static readonly Dictionary<string, string> PrimitiveKernels = new(StringComparer.Ordinal)
    {
        ["v4.button"] = "button",
        ["v4.state_button"] = "state_button",
        ["v4.split_state_button"] = "split_state_button",
        ["v4.icon"] = "icon",
        ["v4.text"] = "text",
        ["v4.slider"] = "slider",
        ["v4.slider_trailing_button"] = "slider_trailing_button",
        ["v4.spacer"] = "spacer",
    };

    private static readonly Dictionary<string, HashSet<string>> PropsByKind = new(StringComparer.Ordinal)
    {
        ["v4.button"] = ButtonFields,
        ["v4.state_button"] = StateFields,
        ["v4.split_state_button"] = SplitFields,
        ["v4.icon"] = Set("visible", "glyph", "size", "tone", "automationName"),
        ["v4.text"] = Set("visible", "text", "typography", "tone", "maxLines", "automationName"),
        ["v4.slider"] = With(CommonInteractive, "busy", "min", "max", "step", "value", "unit", "showValue"),
        ["v4.slider_trailing_button"] = With(CommonInteractive, "mode", "checked", "glyph"),
        ["v4.spacer"] = Set("visible", "width", "grow"),
    };

    private static readonly Dictionary<string, TemplateSpec> TemplateSpecs = new(StringComparer.Ordinal)
    {
        ["v4.slider_row"] = new TemplateSpec(
            "v4.slider_row",
            new SlotSpec("main", true, "v4.slider"),
            new SlotSpec("lead", false, "v4.icon"),
            new SlotSpec("trail", false, "v4.slider_trailing_button"),
            new SlotSpec("value", false, "v4.text"),
            new SlotSpec("spacer", false, "v4.spacer")),
        ["v4.slider_with_state"] = new TemplateSpec(
            "v4.slider_with_state",
            new SlotSpec("main", true, "v4.slider"),
            new SlotSpec("state", true, "v4.state_button"),
            new SlotSpec("lead", false, "v4.icon"),
            new SlotSpec("value", false, "v4.text"),
            new SlotSpec("spacer", false, "v4.spacer")),
        ["v4.action_tile"] = new TemplateSpec(
            "v4.action_tile",
            new SlotSpec("action", true, "v4.button", "v4.state_button"),
            new SlotSpec("badge", false, "v4.icon"),
            new SlotSpec("label", false, "v4.text"),
            new SlotSpec("spacer", false, "v4.spacer")),
        ["v4.split_tile"] = new TemplateSpec(
            "v4.split_tile",
            new SlotSpec("action", true, "v4.split_state_button"),
            new SlotSpec("badge", false, "v4.icon"),
            new SlotSpec("label", false, "v4.text"),
            new SlotSpec("spacer", false, "v4.spacer")),
        ["v4.info_row"] = new TemplateSpec(
            "v4.info_row",
            new SlotSpec("lead", true, "v4.icon"),
            new SlotSpec("text", true, "v4.text"),
            new SlotSpec("action", false, "v4.button"),
            new SlotSpec("spacer", false, "v4.spacer")),
    };

    private static readonly string[] GroupRequired = { "id", "title", "template", "items" };
    private static readonly string[] ItemRequired = { "id", "slot", "kind", "stateRev", "props" };
    private static readonly string[] ItemAllowed = { "id", "slot", "kind", "stateRev", "ackOpId", "props" };
    private static readonly string[] CatalogRequired = { "schemaVersion", "catalogVersion", "primitives", "templates" };

    public static ControlGroupV4 ParseGroup(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return ValidateGroupCore(ParseStrict(raw, catalog: false));
    }

    public static ControlGroupV4 ParseGroup(string json) => ParseGroup(EncodeJson(json));

    public static ControlGroupV4 ValidateGroup(byte[] raw) => ParseGroup(raw);

    public static ControlGroupV4 ValidateGroup(string json) => ParseGroup(json);

    public static ControlGroupV4 ValidateGroup(JsonElement group) => ValidateGroupCore(ConvertElement(group));

    public static ControlItemV4 ValidateItem(JsonElement item, string templateId, string path = "$.items")
    {
        ArgumentNullException.ThrowIfNull(templateId);
        return ValidateItemCore(ConvertElement(item), templateId, path);
    }

    public static ControlCatalogV4 ParseCatalog(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return ValidateCatalogCore(ParseStrict(raw, catalog: true));
    }

    public static ControlCatalogV4 ParseCatalog(string json) => ParseCatalog(EncodeJson(json));

    public static ControlCatalogV4 ValidateCatalog(byte[] raw) => ParseCatalog(raw);

    public static ControlCatalogV4 ValidateCatalog(string json) => ParseCatalog(json);

    public static ControlCatalogV4 ValidateCatalog(JsonElement catalog) => ValidateCatalogCore(ConvertElement(catalog));

    public static ControlEventV4 ParseEvent(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return ValidateEventCore(ParseStrict(raw, catalog: false));
    }

    public static ControlEventV4 ParseEvent(string json) => ParseEvent(EncodeJson(json));

    public static ControlEventV4 ValidateEvent(byte[] raw) => ParseEvent(raw);

    public static ControlEventV4 ValidateEvent(string json) => ParseEvent(json);

    public static ControlEventV4 ValidateEvent(JsonElement ev) => ValidateEventCore(ConvertElement(ev));

    public static IReadOnlyList<ControlGroupV4> ParseGroups(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return ValidateGroupsCore(ParseStrict(raw, catalog: false));
    }

    public static IReadOnlyList<ControlGroupV4> ParseGroups(string json) => ParseGroups(EncodeJson(json));

    public static IReadOnlyList<ControlGroupV4> ValidateGroups(JsonElement groups)
    {
        if (groups.ValueKind != JsonValueKind.Array ||
            groups.GetArrayLength() > MaxGroupsTotal)
        {
            throw Err("too_many_groups", "$.groups");
        }
        var values = new List<JsonElement>(groups.GetArrayLength());
        foreach (var group in groups.EnumerateArray())
            values.Add(group);
        return ValidateGroups(values);
    }

    public static IReadOnlyList<ControlGroupV4> ValidateGroups(IReadOnlyList<JsonElement> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count > MaxGroupsTotal)
            throw Err("too_many_groups", "$.groups");
        var values = new JsonValue[groups.Count];
        for (int i = 0; i < groups.Count; i++)
            values[i] = ConvertElement(groups[i]);
        return ValidateGroupValues(values);
    }

    private static IReadOnlyList<ControlGroupV4> ValidateGroupsCore(JsonValue doc)
    {
        if (doc is not JsonArray array || array.Items.Count > MaxGroupsTotal)
            throw Err("too_many_groups", "$.groups");
        var values = array.Items.ToArray();
        return ValidateGroupValues(values);
    }

    private static IReadOnlyList<ControlGroupV4> ValidateGroupValues(JsonValue[] values)
    {
        var result = new List<ControlGroupV4>(values.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < values.Length; i++)
        {
            var group = ValidateGroupCore(values[i]);
            if (!seen.Add(group.Id))
                throw Err("duplicate_id", "$.groups[" + i.ToString(CultureInfo.InvariantCulture) + "].id");
            result.Add(group);
        }
        return result.AsReadOnly();
    }

    private static ControlCatalogV4 ValidateCatalogCore(JsonValue doc)
    {
        EnsureDepth(doc);
        var obj = ExpectObject(doc, "$", CatalogRequired, CatalogRequired);

        var schemaValue = obj.Get("schemaVersion");
        if (schemaValue is not JsonNumber { IsInteger: true } schemaNumber ||
            schemaNumber.Integer != SchemaVersion)
        {
            throw Err("invalid_version", "$.schemaVersion");
        }

        string catalogVersion = ExpectText(obj.Get("catalogVersion"), "$.catalogVersion", 64, allowEmpty: false);

        var primValue = obj.Get("primitives");
        if (primValue is not JsonObject primObj || primObj.Count < 1 || primObj.Count > MaxPrimitives)
            throw Err("invalid_catalog", "$.primitives");

        var templatesValue = obj.Get("templates");
        if (templatesValue is not JsonObject templatesObj ||
            templatesObj.Count < 1 || templatesObj.Count > MaxTemplates)
        {
            throw Err("invalid_catalog", "$.templates");
        }

        var primitives = new Dictionary<string, ControlPrimitiveV4>(StringComparer.Ordinal);
        foreach (string pid in primObj.Keys)
        {
            string path = "$.primitives." + pid;
            if (!PrimitiveKernels.TryGetValue(pid, out string? expectedKernel))
                throw Err("unknown_primitive", path);
            var body = ExpectObject(primObj.Get(pid), path, new[] { "kernel" }, new[] { "kernel" });
            var kernelValue = body.Get("kernel");
            if (kernelValue is not JsonString kernelString || kernelString.Value != expectedKernel)
                throw Err("invalid_kind", path + ".kernel");
            primitives.Add(pid, new ControlPrimitiveV4 { Id = pid, Kernel = kernelString.Value });
        }

        var templates = new Dictionary<string, ControlTemplateV4>(StringComparer.Ordinal);
        foreach (string tid in templatesObj.Keys)
        {
            string path = "$.templates." + tid;
            if (!TemplateSpecs.TryGetValue(tid, out TemplateSpec? expectedTemplate))
                throw Err("unknown_template", path);
            var body = ExpectObject(templatesObj.Get(tid), path, new[] { "slots" }, new[] { "slots" });
            var slotsValue = body.Get("slots");
            if (slotsValue is not JsonArray slotsArray || slotsArray.Items.Count > MaxSlotsPerTemplate)
                throw Err("invalid_catalog", path + ".slots");

            var seenSlots = new HashSet<string>(StringComparer.Ordinal);
            var builtSlots = new List<ControlTemplateSlotV4>();
            for (int index = 0; index < slotsArray.Items.Count; index++)
            {
                string sp = path + ".slots[" + index.ToString(CultureInfo.InvariantCulture) + "]";
                var entry = ExpectObject(
                    slotsArray.Items[index],
                    sp,
                    new[] { "slot", "primitive", "required" },
                    new[] { "slot", "primitive", "required" });

                var slotValue = entry.Get("slot");
                if (slotValue is not JsonString slotString ||
                    !expectedTemplate.TryGetSlot(slotString.Value, out SlotSpec? slotSpec))
                {
                    throw Err("unknown_slot", sp + ".slot");
                }
                if (!seenSlots.Add(slotString.Value))
                    throw Err("duplicate_slot", sp + ".slot");

                bool required = ExpectBool(entry.Get("required"), sp + ".required");
                if (required != slotSpec.Required)
                    throw Err("invalid_catalog", sp + ".required");

                var primitiveList = entry.Get("primitive");
                if (primitiveList is not JsonArray primitiveArray || primitiveArray.Items.Count == 0)
                    throw Err("invalid_catalog", sp + ".primitive");

                var allowedPrimitives = new List<string>(primitiveArray.Items.Count);
                for (int j = 0; j < primitiveArray.Items.Count; j++)
                {
                    var pidValue = primitiveArray.Items[j];
                    if (pidValue is not JsonString pidString ||
                        !slotSpec.AllowedKinds.Contains(pidString.Value, StringComparer.Ordinal))
                    {
                        throw Err(
                            "unknown_primitive",
                            sp + ".primitive[" + j.ToString(CultureInfo.InvariantCulture) + "]");
                    }
                    allowedPrimitives.Add(pidString.Value);
                }

                builtSlots.Add(new ControlTemplateSlotV4
                {
                    Slot = slotString.Value,
                    Primitives = allowedPrimitives.AsReadOnly(),
                    Required = required,
                });
            }

            foreach (var slotSpec in expectedTemplate.Slots)
            {
                if (slotSpec.Required && !seenSlots.Contains(slotSpec.Name))
                    throw Err("missing_slot", path + ".slots." + slotSpec.Name);
            }

            templates.Add(tid, new ControlTemplateV4
            {
                Id = tid,
                Slots = builtSlots.AsReadOnly(),
            });
        }

        return new ControlCatalogV4
        {
            SchemaVersion = SchemaVersion,
            CatalogVersion = catalogVersion,
            Primitives = new ReadOnlyDictionary<string, ControlPrimitiveV4>(primitives),
            Templates = new ReadOnlyDictionary<string, ControlTemplateV4>(templates),
        };
    }

    private static ControlGroupV4 ValidateGroupCore(JsonValue doc)
    {
        EnsureDepth(doc);
        var obj = ExpectObject(doc, "$", GroupRequired, GroupRequired);

        var idValue = obj.Get("id");
        if (!IsValidId(idValue, out string id))
            throw Err("invalid_id", "$.id");

        string title = ExpectText(obj.Get("title"), "$.title", 64, allowEmpty: false);

        var templateValue = obj.Get("template");
        if (templateValue is not JsonString templateString ||
            !TemplateSpecs.ContainsKey(templateString.Value))
        {
            throw Err("unknown_template", "$.template");
        }
        string templateId = templateString.Value;

        var itemsValue = obj.Get("items");
        if (itemsValue is not JsonArray itemsArray ||
            itemsArray.Items.Count < 1 || itemsArray.Items.Count > MaxItemsPerGroup)
        {
            throw Err("too_many_items", "$.items");
        }

        var items = new List<ControlItemV4>(itemsArray.Items.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var seenSlots = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < itemsArray.Items.Count; index++)
        {
            string path = "$.items[" + index.ToString(CultureInfo.InvariantCulture) + "]";
            var item = ValidateItemCore(itemsArray.Items[index], templateId, path);
            if (!seenIds.Add(item.Id))
                throw Err("duplicate_id", path + ".id");
            if (!seenSlots.Add(item.Slot))
                throw Err("duplicate_slot", path + ".slot");
            items.Add(item);
        }

        foreach (var slotSpec in TemplateSpecs[templateId].Slots)
        {
            if (slotSpec.Required && !seenSlots.Contains(slotSpec.Name))
                throw Err("missing_slot", "$.items." + slotSpec.Name);
        }

        return new ControlGroupV4
        {
            Id = id,
            Title = title,
            Template = templateId,
            Items = items.AsReadOnly(),
        };
    }

    private static ControlItemV4 ValidateItemCore(JsonValue value, string templateId, string path)
    {
        var obj = ExpectObject(value, path, ItemRequired, ItemAllowed);

        var idValue = obj.Get("id");
        if (!IsValidId(idValue, out string id))
            throw Err("invalid_id", path + ".id");

        var slotValue = obj.Get("slot");
        if (!IsValidSlot(slotValue, out string slot))
            throw Err("invalid_slot", path + ".slot");

        var kindValue = obj.Get("kind");
        if (kindValue is not JsonString kindString || !PrimitiveKernels.ContainsKey(kindString.Value))
            throw Err("invalid_kind", path + ".kind");
        string kind = kindString.Value;

        long stateRev = ExpectLong(obj.Get("stateRev"), path + ".stateRev", 0, long.MaxValue);

        string? ackOpId = null;
        if (obj.TryGet("ackOpId", out var ackValue))
        {
            if (!IsValidOpId(ackValue, out string ackText))
                throw Err("invalid_text", path + ".ackOpId");
            ackOpId = ackText;
        }

        var props = ValidateProps(kind, obj.Get("props"), path + ".props");

        if (!TemplateSpecs.TryGetValue(templateId, out TemplateSpec? templateSpec))
            throw Err("unknown_template", "$.template");
        if (!templateSpec.TryGetSlot(slot, out SlotSpec? slotSpec))
            throw Err("unknown_slot", path + ".slot");
        if (!slotSpec.AllowedKinds.Contains(kind, StringComparer.Ordinal))
            throw Err("invalid_kind", path + ".kind");

        return new ControlItemV4
        {
            Id = id,
            Slot = slot,
            Kind = kind,
            StateRev = stateRev,
            AckOpId = ackOpId,
            Props = props,
        };
    }

    private static ControlPropsV4 ValidateProps(string kind, JsonValue value, string path)
    {
        if (value is not JsonObject props)
            throw Err("invalid_type", path);
        var allowed = PropsByKind[kind];
        foreach (string key in props.Keys)
        {
            if (!allowed.Contains(key))
                throw Err("unknown_field", path + "." + key);
        }

        bool? visible = null;
        bool? enabled = null;
        bool? busy = null;
        bool? checkedValue = null;
        bool? moreEnabled = null;
        bool? showValue = null;
        string? automationName = null;
        string? status = null;
        string? statusText = null;
        string? errorCode = null;
        string? variant = null;
        string? glyph = null;
        string? label = null;
        string? moreGlyph = null;
        string? size = null;
        string? tone = null;
        string? text = null;
        string? typography = null;
        int? maxLines = null;
        double? min = null;
        double? max = null;
        double? step = null;
        double? sliderValue = null;
        string? unit = null;
        string? mode = null;
        double? width = null;
        bool? grow = null;

        if (props.TryGet("visible", out var v))
            visible = ExpectBool(v, path + ".visible");
        if (props.TryGet("enabled", out v))
            enabled = ExpectBool(v, path + ".enabled");
        if (props.TryGet("busy", out v))
            busy = ExpectBool(v, path + ".busy");
        if (props.TryGet("automationName", out v))
            automationName = ExpectText(v, path + ".automationName", 128);
        if (props.TryGet("status", out v))
            status = ExpectEnum(v, path + ".status", StatusSet);
        if (props.TryGet("statusText", out v))
            statusText = ExpectText(v, path + ".statusText", 32);
        if (props.TryGet("errorCode", out v))
        {
            if (!IsValidErrorCode(v, out string errorCodeText))
                throw Err("invalid_text", path + ".errorCode");
            errorCode = errorCodeText;
        }
        if (props.TryGet("variant", out v))
            variant = ExpectEnum(v, path + ".variant", VariantSet);

        if (kind is "v4.button" or "v4.state_button" or "v4.split_state_button")
        {
            if (props.TryGet("glyph", out v))
                glyph = ExpectGlyph(v, path + ".glyph");
            if (props.TryGet("label", out v))
                label = ExpectText(v, path + ".label", 128, allowEmpty: false);
            if (!props.TryGet("glyph", out _) && !props.TryGet("label", out _))
                throw Err("missing_field", path + ".label");
            if (props.TryGet("checked", out v))
                checkedValue = ExpectBool(v, path + ".checked");
            if (kind == "v4.split_state_button")
            {
                if (props.TryGet("moreGlyph", out v))
                    moreGlyph = ExpectGlyph(v, path + ".moreGlyph");
                if (props.TryGet("moreEnabled", out v))
                    moreEnabled = ExpectBool(v, path + ".moreEnabled");
            }
        }
        else if (kind == "v4.icon")
        {
            if (!props.TryGet("glyph", out var glyphValue))
                throw Err("missing_field", path + ".glyph");
            glyph = ExpectGlyph(glyphValue, path + ".glyph");
            if (props.TryGet("size", out v))
                size = ExpectEnum(v, path + ".size", SizeSet);
            if (props.TryGet("tone", out v))
                tone = ExpectEnum(v, path + ".tone", ToneSet);
        }
        else if (kind == "v4.text")
        {
            if (!props.TryGet("text", out var textValue))
                throw Err("missing_field", path + ".text");
            text = ExpectText(textValue, path + ".text", 512, allowLf: true);
            if (props.TryGet("typography", out v))
                typography = ExpectEnum(v, path + ".typography", TypographySet);
            if (props.TryGet("tone", out v))
                tone = ExpectEnum(v, path + ".tone", ToneSet);
            if (props.TryGet("maxLines", out v))
                maxLines = (int)ExpectLong(v, path + ".maxLines", 1, 3);
        }
        else if (kind == "v4.slider")
        {
            foreach (string key in new[] { "min", "max", "step", "value" })
            {
                if (!props.TryGet(key, out _))
                    throw Err("missing_field", path + "." + key);
            }
            min = ExpectNumber(props.Get("min"), path + ".min");
            max = ExpectNumber(props.Get("max"), path + ".max");
            step = ExpectNumber(props.Get("step"), path + ".step");
            sliderValue = ExpectNumber(props.Get("value"), path + ".value");
            if (!(min.Value < max.Value) || step.Value <= 0)
                throw Err("value_out_of_range", path);
            if (!(min.Value <= sliderValue.Value && sliderValue.Value <= max.Value))
                throw Err("value_out_of_range", path + ".value");
            double ratio = (sliderValue.Value - min.Value) / step.Value;
            if (!double.IsFinite(ratio) || Math.Abs(ratio - Math.Round(ratio)) > 1e-9)
                throw Err("not_quantized", path + ".value");
            if (props.TryGet("unit", out v))
                unit = ExpectText(v, path + ".unit", 32);
            if (props.TryGet("showValue", out v))
                showValue = ExpectBool(v, path + ".showValue");
        }
        else if (kind == "v4.slider_trailing_button")
        {
            if (!props.TryGet("mode", out var modeValue))
                throw Err("missing_field", path + ".mode");
            mode = ExpectEnum(modeValue, path + ".mode", ModeSet);
            if (!props.TryGet("glyph", out var glyphValue))
                throw Err("missing_field", path + ".glyph");
            glyph = ExpectGlyph(glyphValue, path + ".glyph");
            if (mode == "toggle")
            {
                if (!props.TryGet("checked", out var checkedNode))
                    throw Err("missing_field", path + ".checked");
                checkedValue = ExpectBool(checkedNode, path + ".checked");
            }
            else if (props.TryGet("checked", out _))
            {
                throw Err("unknown_field", path + ".checked");
            }
        }
        else if (kind == "v4.spacer")
        {
            double spacerWidth = 0.0;
            if (props.TryGet("width", out var widthValue))
            {
                width = ExpectNumber(widthValue, path + ".width");
                if (width.Value < 0.0 || width.Value > 480.0)
                    throw Err("value_out_of_range", path + ".width");
                spacerWidth = width.Value;
            }
            bool spacerGrow = false;
            if (props.TryGet("grow", out var growValue))
            {
                spacerGrow = ExpectBool(growValue, path + ".grow");
                grow = spacerGrow;
            }
            if (!(spacerWidth > 0.0) && !spacerGrow)
                throw Err("invalid_spacer", path);
        }

        return new ControlPropsV4
        {
            Visible = visible,
            Enabled = enabled,
            Busy = busy,
            AutomationName = automationName,
            Status = status,
            StatusText = statusText,
            ErrorCode = errorCode,
            Variant = variant,
            Glyph = glyph,
            Label = label,
            Checked = checkedValue,
            MoreGlyph = moreGlyph,
            MoreEnabled = moreEnabled,
            Size = size,
            Tone = tone,
            Text = text,
            Typography = typography,
            MaxLines = maxLines,
            Min = min,
            Max = max,
            Step = step,
            Value = sliderValue,
            Unit = unit,
            ShowValue = showValue,
            Mode = mode,
            Width = width,
            Grow = grow,
        };
    }

    private static ControlEventV4 ValidateEventCore(JsonValue value)
    {
        if (value is not JsonObject ev)
            throw Err("invalid_type", "$");

        string type;
        if (!ev.TryGet("type", out var typeValue) || typeValue is not JsonString typeString ||
            typeString.Value is not ("click" or "toggle" or "more" or "change" or "commit"))
        {
            throw Err("invalid_enum", "$.type");
        }
        type = typeString.Value;

        string[] required;
        string[] allowed;
        if (type == "change")
        {
            required = new[] { "schemaVersion", "type", "groupId", "itemId", "value", "gestureId" };
            allowed = required;
        }
        else if (type == "commit")
        {
            required = new[] { "schemaVersion", "type", "groupId", "itemId", "opId", "value", "gestureId" };
            allowed = required;
        }
        else if (type == "toggle")
        {
            required = new[] { "schemaVersion", "type", "groupId", "itemId", "opId", "value" };
            allowed = required;
        }
        else
        {
            required = new[] { "schemaVersion", "type", "groupId", "itemId", "opId" };
            allowed = required;
        }

        ev = ExpectObject(ev, "$", required, allowed);

        var schemaValue = ev.Get("schemaVersion");
        if (schemaValue is not JsonNumber { IsInteger: true } schemaNumber ||
            schemaNumber.Integer != SchemaVersion)
        {
            throw Err("invalid_version", "$.schemaVersion");
        }

        if (!IsValidId(ev.Get("groupId"), out string groupId))
            throw Err("invalid_id", "$.groupId");
        if (!IsValidId(ev.Get("itemId"), out string itemId))
            throw Err("invalid_id", "$.itemId");

        string? opId = null;
        if (ev.TryGet("opId", out var opValue))
        {
            if (!IsValidOpId(opValue, out string opText))
                throw Err("invalid_text", "$.opId");
            opId = opText;
        }

        string? gestureId = null;
        if (ev.TryGet("gestureId", out var gestureValue))
        {
            if (!IsValidOpId(gestureValue, out string gestureText))
                throw Err("invalid_text", "$.gestureId");
            gestureId = gestureText;
        }

        bool? toggleValue = null;
        double? numericValue = null;
        if (type == "toggle")
            toggleValue = ExpectBool(ev.Get("value"), "$.value");
        else if (type is "change" or "commit")
            numericValue = ExpectNumber(ev.Get("value"), "$.value");

        return new ControlEventV4
        {
            SchemaVersion = SchemaVersion,
            Type = type,
            GroupId = groupId,
            ItemId = itemId,
            OpId = opId,
            GestureId = gestureId,
            ToggleValue = toggleValue,
            NumericValue = numericValue,
        };
    }

    private static JsonObject ExpectObject(
        JsonValue? value,
        string path,
        string[] required,
        string[] allowed)
    {
        if (value is not JsonObject obj)
            throw Err("invalid_type", path);
        foreach (string key in required)
        {
            if (!obj.TryGet(key, out _))
                throw Err("missing_field", path + "." + key);
        }
        foreach (string key in obj.Keys)
        {
            if (Array.IndexOf(allowed, key) < 0)
                throw Err("unknown_field", path + "." + key);
        }
        return obj;
    }

    private static bool ExpectBool(JsonValue value, string path)
    {
        if (value is not JsonBool b)
            throw Err("invalid_type", path);
        return b.Value;
    }

    private static long ExpectLong(JsonValue value, string path, long low, long high)
    {
        if (value is not JsonNumber { IsInteger: true } n || n.Integer < low || n.Integer > high)
            throw Err("invalid_number", path);
        return (long)n.Integer;
    }

    private static double ExpectNumber(JsonValue value, string path)
    {
        if (value is not JsonNumber n)
            throw Err("invalid_number", path);
        double d = n.IsInteger ? (double)n.Integer : n.Double;
        if (!double.IsFinite(d) || Math.Abs(d) > MaxAbsNumber)
            throw Err("invalid_number", path);
        return d;
    }

    private static string ExpectText(
        JsonValue value,
        string path,
        int limit,
        bool allowLf = false,
        bool allowEmpty = true)
    {
        if (value is not JsonString js)
            throw Err("invalid_type", path);
        string s = js.Value;
        if (!allowEmpty && s.Length == 0)
            throw Err("invalid_text", path);
        if (CountScalars(s) > limit)
            throw Err("text_too_long", path);

        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                i++;
                continue;
            }
            if (char.IsSurrogate(ch))
                throw Err("invalid_text", path);
            int cp = ch;
            if (IsBidi(cp))
                throw Err("invalid_text", path);
            if (cp < 0x20)
            {
                if (allowLf && cp == '\n')
                    continue;
                throw Err("invalid_text", path);
            }
            if ((cp >= 0x7F && cp <= 0x9F) || cp == 0x2028 || cp == 0x2029)
                throw Err("invalid_text", path);
        }
        return s;
    }

    private static string ExpectGlyph(JsonValue value, string path)
    {
        if (value is not JsonString js || js.Value.Length != 1 || !AllowedGlyphs.Contains(js.Value[0]))
            throw Err("invalid_glyph", path);
        return js.Value;
    }

    private static string ExpectEnum(JsonValue value, string path, HashSet<string> allowed)
    {
        if (value is not JsonString js)
            throw Err("invalid_type", path);
        if (!allowed.Contains(js.Value))
            throw Err("invalid_enum", path);
        return js.Value;
    }

    private static bool IsValidId(JsonValue value, out string text)
    {
        text = "";
        if (value is not JsonString js)
            return false;
        string s = js.Value;
        if (s.Length < 1 || s.Length > 48 || !IsLower(s[0]))
            return false;
        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!IsLower(c) && !IsDigit(c) && c != '_' && c != '.' && c != '-')
                return false;
        }
        text = s;
        return true;
    }

    private static bool IsValidSlot(JsonValue value, out string text)
    {
        text = "";
        if (value is not JsonString js)
            return false;
        string s = js.Value;
        if (s.Length < 1 || s.Length > 16 || !IsLower(s[0]))
            return false;
        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!IsLower(c) && !IsDigit(c) && c != '_')
                return false;
        }
        text = s;
        return true;
    }

    private static bool IsValidOpId(JsonValue value, out string text)
    {
        text = "";
        if (value is not JsonString js)
            return false;
        string s = js.Value;
        if (s.Length < 1 || s.Length > 64)
            return false;
        foreach (char c in s)
        {
            if (!IsAsciiLetter(c) && !IsDigit(c) && c != ':' && c != '_' && c != '.' && c != '-')
                return false;
        }
        text = s;
        return true;
    }

    private static bool IsValidErrorCode(JsonValue value, out string text)
    {
        text = "";
        if (value is not JsonString js)
            return false;
        string s = js.Value;
        if (s.Length < 1 || s.Length > 32 || !IsLower(s[0]))
            return false;
        for (int i = 1; i < s.Length; i++)
        {
            char c = s[i];
            if (!IsLower(c) && !IsDigit(c) && c != '_' && c != '.' && c != '-')
                return false;
        }
        text = s;
        return true;
    }

    private static bool IsLower(char c) => c >= 'a' && c <= 'z';
    private static bool IsDigit(char c) => c >= '0' && c <= '9';
    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static bool IsBidi(int cp) =>
        cp == 0x061C ||
        cp == 0x200E || cp == 0x200F ||
        (cp >= 0x202A && cp <= 0x202E) ||
        (cp >= 0x2066 && cp <= 0x2069);

    private static int CountScalars(string s)
    {
        int count = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                i++;
            count++;
        }
        return count;
    }

    private static HashSet<string> Set(params string[] values) => new(values, StringComparer.Ordinal);

    private static HashSet<string> With(HashSet<string> source, params string[] values)
    {
        var result = new HashSet<string>(source, StringComparer.Ordinal);
        foreach (string value in values)
            result.Add(value);
        return result;
    }

    private static byte[] EncodeJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            return StrictUtf8.GetBytes(json);
        }
        catch (EncoderFallbackException)
        {
            throw Err("invalid_json", "$");
        }
    }

    private static JsonValue ParseStrict(byte[] raw, bool catalog)
    {
        int limit = catalog ? MaxCatalogBytes : MaxFrameBytes;
        if (raw.Length > limit)
            throw Err("frame_too_large", "$");

        string text;
        try
        {
            text = StrictUtf8.GetString(raw);
        }
        catch (DecoderFallbackException)
        {
            throw Err("invalid_json", "$", "utf8");
        }

        var doc = new StrictJsonParser(text).Parse();
        EnsureDepth(doc);
        return doc;
    }

    private static void EnsureDepth(JsonValue value) => CheckDepth(value, 0);

    private static void CheckDepth(JsonValue value, int depth)
    {
        var pending = new Stack<(JsonValue Value, int Depth)>();
        pending.Push((value, depth));
        while (pending.Count > 0)
        {
            var (current, currentDepth) = pending.Pop();
            if (currentDepth > MaxDepth)
                throw Err("too_deep", "$");
            if (current is JsonObject obj)
            {
                foreach (string key in obj.Keys)
                    pending.Push((obj.Get(key), currentDepth + 1));
            }
            else if (current is JsonArray array)
            {
                foreach (var item in array.Items)
                    pending.Push((item, currentDepth + 1));
            }
        }
    }

    private static JsonValue ConvertElement(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var pairs = new List<KeyValuePair<string, JsonValue>>();
                foreach (var property in element.EnumerateObject())
                    pairs.Add(new KeyValuePair<string, JsonValue>(property.Name, ConvertElement(property.Value)));
                return JsonObject.FromPairs(pairs);
            }
            case JsonValueKind.Array:
            {
                var items = new List<JsonValue>();
                foreach (var item in element.EnumerateArray())
                    items.Add(ConvertElement(item));
                return new JsonArray(items);
            }
            case JsonValueKind.String:
                return new JsonString(element.GetString() ?? "");
            case JsonValueKind.Number:
            {
                string token = element.GetRawText();
                var number = ParseNumberToken(token, 0, out int end);
                if (end != token.Length)
                    throw Err("invalid_json", "$");
                return number;
            }
            case JsonValueKind.True:
                return new JsonBool(true);
            case JsonValueKind.False:
                return new JsonBool(false);
            case JsonValueKind.Null:
                return JsonNull.Instance;
            default:
                throw Err("invalid_json", "$");
        }
    }

    private static JsonNumber ParseNumberToken(string s, int start, out int end)
    {
        int i = start;
        int n = s.Length;
        if (i < n && s[i] == '-')
            i++;
        if (i >= n)
            throw Err("invalid_json", "$");

        if (s[i] == '0')
        {
            i++;
            if (i < n && IsDigit(s[i]))
                throw Err("invalid_json", "$");
        }
        else if (s[i] >= '1' && s[i] <= '9')
        {
            i++;
            while (i < n && IsDigit(s[i]))
                i++;
        }
        else
        {
            throw Err("invalid_json", "$");
        }

        bool isFloat = false;
        if (i < n && s[i] == '.')
        {
            isFloat = true;
            i++;
            int digits = i;
            while (i < n && IsDigit(s[i]))
                i++;
            if (i == digits)
                throw Err("invalid_json", "$");
        }
        if (i < n && (s[i] == 'e' || s[i] == 'E'))
        {
            isFloat = true;
            i++;
            if (i < n && (s[i] == '+' || s[i] == '-'))
                i++;
            int digits = i;
            while (i < n && IsDigit(s[i]))
                i++;
            if (i == digits)
                throw Err("invalid_json", "$");
        }

        end = i;
        string token = s.Substring(start, i - start);
        if (!isFloat)
        {
            var integer = BigInteger.Parse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return new JsonNumber(integer);
        }

        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
        {
            d = token.StartsWith("-", StringComparison.Ordinal)
                ? double.NegativeInfinity
                : double.PositiveInfinity;
        }
        return new JsonNumber(d);
    }

    private static ControlV4Exception Err(string code, string path, string detail = "") =>
        new(code, path, detail);

    private sealed class TemplateSpec
    {
        private readonly Dictionary<string, SlotSpec> _slotMap;

        public TemplateSpec(string id, params SlotSpec[] slots)
        {
            Id = id;
            Slots = slots;
            _slotMap = slots.ToDictionary(slot => slot.Name, StringComparer.Ordinal);
        }

        public string Id { get; }
        public IReadOnlyList<SlotSpec> Slots { get; }

        public bool TryGetSlot(string slot, out SlotSpec spec) => _slotMap.TryGetValue(slot, out spec!);
    }

    private sealed class SlotSpec
    {
        public SlotSpec(string name, bool required, params string[] allowedKinds)
        {
            Name = name;
            Required = required;
            AllowedKinds = allowedKinds;
        }

        public string Name { get; }
        public bool Required { get; }
        public string[] AllowedKinds { get; }
    }

    private abstract class JsonValue
    {
    }

    private sealed class JsonObject : JsonValue
    {
        private readonly Dictionary<string, JsonValue> _values;

        private JsonObject(Dictionary<string, JsonValue> values, List<string> keys)
        {
            _values = values;
            Keys = keys;
        }

        public List<string> Keys { get; }
        public int Count => Keys.Count;

        public JsonValue Get(string key) => _values[key];

        public bool TryGet(string key, out JsonValue value) => _values.TryGetValue(key, out value!);

        public static JsonObject FromPairs(IEnumerable<KeyValuePair<string, JsonValue>> pairs)
        {
            var values = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
            var keys = new List<string>();
            foreach (var pair in pairs)
            {
                if (values.ContainsKey(pair.Key))
                    throw Err("duplicate_key", "$." + pair.Key);
                values.Add(pair.Key, pair.Value);
                keys.Add(pair.Key);
            }
            return new JsonObject(values, keys);
        }
    }

    private sealed class JsonArray : JsonValue
    {
        public JsonArray(List<JsonValue> items)
        {
            Items = items;
        }

        public List<JsonValue> Items { get; }
    }

    private sealed class JsonString : JsonValue
    {
        public JsonString(string value)
        {
            Value = value;
        }

        public string Value { get; }
    }

    private sealed class JsonNumber : JsonValue
    {
        public JsonNumber(BigInteger integer)
        {
            IsInteger = true;
            Integer = integer;
        }

        public JsonNumber(double value)
        {
            IsInteger = false;
            Double = value;
        }

        public bool IsInteger { get; }
        public BigInteger Integer { get; }
        public double Double { get; }
    }

    private sealed class JsonBool : JsonValue
    {
        public JsonBool(bool value)
        {
            Value = value;
        }

        public bool Value { get; }
    }

    private sealed class JsonNull : JsonValue
    {
        public static readonly JsonNull Instance = new();
        private JsonNull()
        {
        }
    }

    private sealed class StrictJsonParser
    {
        private const int NestingGuard = 256;
        private readonly string _text;
        private int _index;
        private int _nesting;

        public StrictJsonParser(string text)
        {
            _text = text;
        }

        public JsonValue Parse()
        {
            SkipWhitespace();
            if (_index >= _text.Length)
                throw Err("invalid_json", "$");
            var value = ParseValue();
            SkipWhitespace();
            if (_index != _text.Length)
                throw Err("invalid_json", "$");
            return value;
        }

        private JsonValue ParseValue()
        {
            SkipWhitespace();
            if (_index >= _text.Length)
                throw Err("invalid_json", "$");

            if (StartsWith("NaN"))
            {
                _index += 3;
                throw Err("non_finite_number", "$", "NaN");
            }
            if (StartsWith("Infinity"))
            {
                _index += 8;
                throw Err("non_finite_number", "$", "Infinity");
            }
            if (StartsWith("-Infinity"))
            {
                _index += 9;
                throw Err("non_finite_number", "$", "-Infinity");
            }

            char c = _text[_index];
            if (c == '{' || c == '[')
            {
                if (_nesting >= NestingGuard)
                    throw Err("too_deep", "$");
                _nesting++;
                try
                {
                    return c == '{' ? ParseObject() : ParseArray();
                }
                finally
                {
                    _nesting--;
                }
            }
            switch (c)
            {
                case '"':
                    return new JsonString(ParseString());
                case 't':
                    MatchLiteral("true");
                    return new JsonBool(true);
                case 'f':
                    MatchLiteral("false");
                    return new JsonBool(false);
                case 'n':
                    MatchLiteral("null");
                    return JsonNull.Instance;
                default:
                    if (c == '-' || IsDigit(c))
                    {
                        var number = ParseNumberToken(_text, _index, out int end);
                        _index = end;
                        return number;
                    }
                    throw Err("invalid_json", "$");
            }
        }

        private JsonValue ParseObject()
        {
            _index++;
            SkipWhitespace();
            var pairs = new List<KeyValuePair<string, JsonValue>>();
            if (TryConsume('}'))
                return JsonObject.FromPairs(pairs);

            while (true)
            {
                SkipWhitespace();
                if (_index >= _text.Length || _text[_index] != '"')
                    throw Err("invalid_json", "$");
                string key = ParseString();
                SkipWhitespace();
                if (!TryConsume(':'))
                    throw Err("invalid_json", "$");
                var value = ParseValue();
                pairs.Add(new KeyValuePair<string, JsonValue>(key, value));
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume('}'))
                    break;
                throw Err("invalid_json", "$");
            }
            return JsonObject.FromPairs(pairs);
        }

        private JsonValue ParseArray()
        {
            _index++;
            SkipWhitespace();
            var items = new List<JsonValue>();
            if (TryConsume(']'))
                return new JsonArray(items);

            while (true)
            {
                items.Add(ParseValue());
                SkipWhitespace();
                if (TryConsume(','))
                    continue;
                if (TryConsume(']'))
                    break;
                throw Err("invalid_json", "$");
            }
            return new JsonArray(items);
        }

        private string ParseString()
        {
            _index++;
            var builder = new StringBuilder();
            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == '"')
                    return builder.ToString();
                if (c == '\\')
                {
                    if (_index >= _text.Length)
                        throw Err("invalid_json", "$");
                    char escape = _text[_index++];
                    switch (escape)
                    {
                        case '"':
                            builder.Append('"');
                            break;
                        case '\\':
                            builder.Append('\\');
                            break;
                        case '/':
                            builder.Append('/');
                            break;
                        case 'b':
                            builder.Append('\b');
                            break;
                        case 'f':
                            builder.Append('\f');
                            break;
                        case 'n':
                            builder.Append('\n');
                            break;
                        case 'r':
                            builder.Append('\r');
                            break;
                        case 't':
                            builder.Append('\t');
                            break;
                        case 'u':
                        {
                            if (_index + 4 > _text.Length)
                                throw Err("invalid_json", "$");
                            int code = 0;
                            for (int j = 0; j < 4; j++)
                            {
                                int digit = HexValue(_text[_index++]);
                                if (digit < 0)
                                    throw Err("invalid_json", "$");
                                code = (code << 4) | digit;
                            }
                            builder.Append((char)code);
                            break;
                        }
                        default:
                            throw Err("invalid_json", "$");
                    }
                }
                else if (c < 0x20)
                {
                    throw Err("invalid_json", "$");
                }
                else
                {
                    builder.Append(c);
                }
            }
            throw Err("invalid_json", "$");
        }

        private void MatchLiteral(string literal)
        {
            if (_index + literal.Length > _text.Length ||
                string.CompareOrdinal(_text, _index, literal, 0, literal.Length) != 0)
            {
                throw Err("invalid_json", "$");
            }
            _index += literal.Length;
        }

        private bool StartsWith(string value) =>
            _index + value.Length <= _text.Length &&
            string.CompareOrdinal(_text, _index, value, 0, value.Length) == 0;

        private bool TryConsume(char expected)
        {
            if (_index < _text.Length && _text[_index] == expected)
            {
                _index++;
                return true;
            }
            return false;
        }

        private void SkipWhitespace()
        {
            while (_index < _text.Length)
            {
                char c = _text[_index];
                if (c != ' ' && c != '\t' && c != '\n' && c != '\r')
                    break;
                _index++;
            }
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9')
                return c - '0';
            if (c >= 'a' && c <= 'f')
                return c - 'a' + 10;
            if (c >= 'A' && c <= 'F')
                return c - 'A' + 10;
            return -1;
        }
    }
}
