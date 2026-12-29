using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WinControlBar.Hub.Core.Legacy;

/// <summary>
/// Structured legacy v2 catalog rejection (stable code, JSON path, optional line).
/// </summary>
public sealed class LegacyCatalogException : Exception
{
    public LegacyCatalogException(string code, string path, string message, int? line = null)
        : base(message)
    {
        Code = code;
        Path = path;
        Line = line;
    }

    public string Code { get; }
    public string Path { get; }
    public int? Line { get; }

    public LObject ToErrorObject()
    {
        var obj = new LObject().Add("code", Code).Add("path", Path).Add("message", Message);
        if (Line.HasValue)
            obj.Add("line", Line.Value);
        return obj;
    }
}

public sealed class LegacyCatalogSnapshot
{
    internal LegacyCatalogSnapshot(
        int schemaVersion,
        string catalogVersion,
        string catalogHash,
        List<KeyValuePair<string, LegacyPrimitive>> primitives,
        List<KeyValuePair<string, LegacyTemplate>> templates)
    {
        SchemaVersion = schemaVersion;
        CatalogVersion = catalogVersion;
        CatalogHash = catalogHash;
        Primitives = primitives;
        Templates = templates;
    }

    public int SchemaVersion { get; }
    public string CatalogVersion { get; }
    public string CatalogHash { get; }
    internal List<KeyValuePair<string, LegacyPrimitive>> Primitives { get; }
    internal List<KeyValuePair<string, LegacyTemplate>> Templates { get; }

    internal bool TryGetPrimitive(string id, out LegacyPrimitive primitive)
    {
        foreach (KeyValuePair<string, LegacyPrimitive> kv in Primitives)
        {
            if (string.Equals(kv.Key, id, StringComparison.Ordinal))
            {
                primitive = kv.Value;
                return true;
            }
        }
        primitive = null!;
        return false;
    }

    internal bool TryGetTemplate(string id, out LegacyTemplate template)
    {
        foreach (KeyValuePair<string, LegacyTemplate> kv in Templates)
        {
            if (string.Equals(kv.Key, id, StringComparison.Ordinal))
            {
                template = kv.Value;
                return true;
            }
        }
        template = null!;
        return false;
    }

    public LObject ToDocument()
    {
        var primitives = new LObject();
        foreach (KeyValuePair<string, LegacyPrimitive> kv in Primitives)
        {
            var p = new LObject().Add("kernel", kv.Value.Kernel);
            if (kv.Value.Length is not null)
                p.Add("length", kv.Value.Length.ToJson());
            primitives.Add(kv.Key, p);
        }

        var templates = new LObject();
        foreach (KeyValuePair<string, LegacyTemplate> kv in Templates)
        {
            LObject tpl;
            if (kv.Value is LegacyFixedTemplate fixedTemplate)
            {
                var row = new LArray();
                foreach (LegacyFixedSlot slot in fixedTemplate.Row)
                {
                    var so = new LObject()
                        .Add("slot", slot.Slot)
                        .Add("primitive", slot.Primitive)
                        .Add("required", slot.Required);
                    if (slot.HasLength)
                        so.Add("length", slot.Length!.DeepClone());
                    row.Add(so);
                }
                tpl = new LObject()
                    .Add("kind", "fixed")
                    .Add("frame", fixedTemplate.Frame.ToJson())
                    .Add("row", row);
            }
            else if (kv.Value is LegacyFlexTemplate flexTemplate)
            {
                var allowed = new LArray();
                foreach (string id in flexTemplate.Allowed)
                    allowed.Add(id);
                var limits = new LObject()
                    .Add("minItems", flexTemplate.MinItems)
                    .Add("maxItems", flexTemplate.MaxItems)
                    .Add("maxSlider", flexTemplate.MaxSlider)
                    .Add("maxButtons", flexTemplate.MaxButtons);
                tpl = new LObject()
                    .Add("kind", "flex")
                    .Add("justify", flexTemplate.Justify)
                    .Add("frame", flexTemplate.Frame.ToJson())
                    .Add("allowed", allowed)
                    .Add("limits", limits);
            }
            else
            {
                continue;
            }
            templates.Add(kv.Key, tpl);
        }

        return new LObject()
            .Add("schemaVersion", SchemaVersion)
            .Add("catalogVersion", CatalogVersion)
            .Add("catalogHash", CatalogHash)
            .Add("primitives", primitives)
            .Add("templates", templates);
    }
}

internal sealed class LegacyLengthConfig
{
    public LegacyLengthConfig(LJson defaultValue, long min, long max, bool allowFixed)
    {
        Default = defaultValue;
        Min = min;
        Max = max;
        AllowFixed = allowFixed;
    }

    public LJson Default { get; }
    public long Min { get; }
    public long Max { get; }
    public bool AllowFixed { get; }

    public LObject ToJson() =>
        new LObject()
            .Add("default", Default.DeepClone())
            .Add("min", Min)
            .Add("max", Max)
            .Add("allowFixed", AllowFixed);

    public static LegacyLengthConfig KernelDefault() =>
        new(new LString("fill"), Constants.SliderLengthAbsMin, Constants.SliderLengthAbsMax, true);
}

internal sealed class LegacyPrimitive
{
    public LegacyPrimitive(string kernel, LegacyLengthConfig? length)
    {
        Kernel = kernel;
        Length = length;
    }

    public string Kernel { get; }
    public LegacyLengthConfig? Length { get; }
}

internal abstract class LegacyTemplate
{
    protected LegacyTemplate(string kind, LegacyFrameConfig frame)
    {
        Kind = kind;
        Frame = frame;
    }

    public string Kind { get; }
    public LegacyFrameConfig Frame { get; }
}

internal sealed class LegacyFrameConfig
{
    public LegacyFrameConfig(string mode, long heightDip)
    {
        Mode = mode;
        HeightDip = heightDip;
    }

    public string Mode { get; }
    public long HeightDip { get; }

    public LObject ToJson() =>
        new LObject()
            .Add("mode", Mode)
            .Add("heightDip", HeightDip);
}

internal sealed class LegacyFixedSlot
{
    public LegacyFixedSlot(string slot, string primitive, bool required, bool hasLength, LJson? length)
    {
        Slot = slot;
        Primitive = primitive;
        Required = required;
        HasLength = hasLength;
        Length = length;
    }

    public string Slot { get; }
    public string Primitive { get; }
    public bool Required { get; }
    public bool HasLength { get; }
    public LJson? Length { get; }
}

internal sealed class LegacyFixedTemplate : LegacyTemplate
{
    public LegacyFixedTemplate(LegacyFrameConfig frame, List<LegacyFixedSlot> row) : base("fixed", frame)
    {
        Row = row;
    }

    public List<LegacyFixedSlot> Row { get; }
}

internal sealed class LegacyFlexTemplate : LegacyTemplate
{
    public LegacyFlexTemplate(
        string justify,
        LegacyFrameConfig frame,
        List<string> allowed,
        long minItems,
        long maxItems,
        long maxSlider,
        long maxButtons)
        : base("flex", frame)
    {
        Justify = justify;
        Allowed = allowed;
        MinItems = minItems;
        MaxItems = maxItems;
        MaxSlider = maxSlider;
        MaxButtons = maxButtons;
    }

    public string Justify { get; }
    public List<string> Allowed { get; }
    public long MinItems { get; }
    public long MaxItems { get; }
    public long MaxSlider { get; }
    public long MaxButtons { get; }
}

internal static class Constants
{
    public const int Api = 2;
    public const int Proto = 2;
    public const int SchemaVersion = 2;
    public const int Contract = 2;
    public const string HubName = "wincontrolbar-deck";

    public const int MaxFrameBytes = 262144;
    public const int MaxHttpBodyBytes = 262144;
    public const int MaxCatalogBytes = 131072;
    public const int MaxCatalogDepth = 16;
    public const int MaxCatalogPrimitives = 128;
    public const int MaxCatalogTemplates = 64;

    public const int MaxProviders = 32;
    public const int MaxRowsPerProvider = 16;
    public const int MaxRowsTotal = 64;
    public const int MaxItemsPerRow = 4;
    public const int MaxPrimitivesTotal = 128;
    public const int MaxTilesPerProvider = 4;
    public const int MaxTilesTotal = 16;
    public const int MaxSliderSlotsTotal = 128;
    public const int MaxDiscreteSlotsTotal = 128;
    public const int MaxDiscreteSlotFifo = 16;
    public const int MaxDiscretePending = 256;
    public const int MaxSliderSlotsPending = 128;

    public const int MaxActivePollsTotal = 32;
    public const double LeaseTtlDefault = 6.0;
    public const double EventWaitMax = 25.0;
    public const double RateCap = 240.0;
    public const double RateRefill = 120.0;

    public const int MaxRetiredTombstones = 256;
    public const int AppSnapshotSchema = 1;
    public const int AppSnapshotMaxBytes = 256 * 1024;
    public const int MaxFlexAllowed = 128;

    public const int SliderLengthAbsMin = 96;
    public const int SliderLengthAbsMax = 480;
    public const int KernelFlexMaxItems = MaxItemsPerRow;
    public const int KernelFlexMaxSlider = 1;
    public const int KernelFlexMaxButtons = 2;
    public const int KernelFlexMinItems = 1;
    public const int MinFrameHeightDip = 1;
    public const int MaxFrameHeightDip = 512;

    public static readonly string[] KernelNames = ["icon", "slider", "text.detail", "button.icon"];
    public static readonly string[] TileKinds = ["action", "toggle", "toggle-split"];
    public static readonly string[] ToggleKinds = ["toggle", "toggle-split"];

    public static readonly string[] KernelPropsIcon = ["glyph"];
    public static readonly string[] KernelPropsSlider = ["label", "min", "max", "step", "value", "unit"];
    public static readonly string[] KernelPropsText = ["text"];
    public static readonly string[] KernelPropsButton = ["glyph", "label"];

    public static readonly string[] KernelRequiredIcon = ["glyph"];
    public static readonly string[] KernelRequiredSlider = ["min", "max", "step", "value"];
    public static readonly string[] KernelRequiredText = ["text"];
    public static readonly string[] KernelRequiredButton = ["glyph", "label"];

    public static readonly string[] KernelPatchIcon = [];
    public static readonly string[] KernelPatchSlider = ["value", "enabled"];
    public static readonly string[] KernelPatchText = ["text"];
    public static readonly string[] KernelPatchButton = ["enabled"];
}

public static class LegacyCatalogLoader
{
    private static readonly Regex PresetIdRegex =
        new(@"\A[a-z][a-z0-9-]{0,15}\.[a-z][a-z0-9-]{0,15}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TemplateIdRegex =
        new(@"\A[a-z][a-z0-9-]{0,31}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SlotRegex =
        new(@"\A[a-z][a-z0-9-]{0,15}\z", RegexOptions.CultureInvariant);
    private static readonly Regex CatalogVersionRegex =
        new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,31}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SimpleKeyRegex =
        new(@"\A[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant);

    public static string DefaultCatalogPath()
    {
        string? programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        if (string.IsNullOrEmpty(programFiles))
            programFiles = Environment.GetEnvironmentVariable("PROGRAMFILES");
        if (string.IsNullOrEmpty(programFiles))
            programFiles = @"C:\Program Files";
        return Path.Combine(programFiles, "WinControlBar", "renderer", "catalog.json");
    }

    public static LegacyCatalogSnapshot LoadFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            throw new LegacyCatalogException("catalog_unreadable", "$", "catalog path is invalid");
        byte[] raw;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] buffer = new byte[Constants.MaxCatalogBytes + 1];
            int total = 0;
            while (total < buffer.Length)
            {
                int n = fs.Read(buffer, total, buffer.Length - total);
                if (n <= 0)
                    break;
                total += n;
            }
            if (total > Constants.MaxCatalogBytes)
                throw new LegacyCatalogException("catalog_too_large", "$", $"catalog exceeds {Constants.MaxCatalogBytes} bytes");
            raw = buffer[..total];
        }
        catch (LegacyCatalogException)
        {
            throw;
        }
        catch (FileNotFoundException)
        {
            throw new LegacyCatalogException("catalog_missing", "$", "catalog file does not exist");
        }
        catch (DirectoryNotFoundException)
        {
            throw new LegacyCatalogException("catalog_missing", "$", "catalog file does not exist");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                      NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            throw new LegacyCatalogException("catalog_unreadable", "$", "catalog file could not be read");
        }
        return LoadBytes(raw);
    }

    public static LegacyCatalogSnapshot LoadBytes(byte[] raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        string catalogHash = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        if (raw.Length > Constants.MaxCatalogBytes)
            throw new LegacyCatalogException("catalog_too_large", "$", $"catalog exceeds {Constants.MaxCatalogBytes} bytes");
        if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
            throw new LegacyCatalogException("catalog_bom", "$", "UTF-8 BOM is not allowed");

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(raw);
        }
        catch (DecoderFallbackException ex)
        {
            throw new LegacyCatalogException("catalog_invalid_utf8", "$", $"invalid UTF-8 at byte {Math.Max(0, ex.Index)}");
        }

        LJson doc;
        try
        {
            doc = LegacyJson.Parse(text, rejectDuplicateKeys: true, allowNonFiniteConstants: false);
        }
        catch (LegacyJsonException ex)
        {
            if (ex.IsDuplicateKey)
                throw new LegacyCatalogException("catalog_duplicate_key", "$", "duplicate object key");
            if (ex.IsDepthExceeded)
                throw new LegacyCatalogException("catalog_depth_exceeded", "$", $"nesting exceeds {Constants.MaxCatalogDepth}");
            throw new LegacyCatalogException("catalog_invalid_json", "$", "invalid JSON", ex.Line);
        }

        if (DepthExceeded(doc, Constants.MaxCatalogDepth))
            throw new LegacyCatalogException("catalog_depth_exceeded", "$", $"nesting exceeds {Constants.MaxCatalogDepth}");

        return Validate(doc, catalogHash);
    }

    private static bool DepthExceeded(LJson root, int maxDepth)
    {
        var stack = new Stack<(LJson Node, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            (LJson node, int depth) = stack.Pop();
            if (node is LObject obj)
            {
                int next = depth + 1;
                if (next > maxDepth)
                    return true;
                foreach (KeyValuePair<string, LJson> kv in obj.Properties)
                    stack.Push((kv.Value, next));
            }
            else if (node is LArray arr)
            {
                int next = depth + 1;
                if (next > maxDepth)
                    return true;
                foreach (LJson item in arr.Items)
                    stack.Push((item, next));
            }
        }
        return false;
    }

    private static LegacyCatalogSnapshot Validate(LJson docNode, string hash)
    {
        if (docNode is not LObject doc)
            throw new LegacyCatalogException("catalog_invalid_type", "$", "catalog root must be an object");
        UnknownAndMissing(
            doc,
            ["schemaVersion", "catalogVersion", "primitives", "templates"],
            ["schemaVersion", "catalogVersion", "primitives", "templates"],
            "$",
            hash);

        LJson sv = doc["schemaVersion"]!;
        if (sv is not LNumber svNum || !svNum.IsInteger || svNum.IsNonFinite)
            throw new LegacyCatalogException("catalog_invalid_type", "$.schemaVersion", "schemaVersion must be an integer");
        if (!svNum.IsIntValue(Constants.SchemaVersion))
            throw new LegacyCatalogException("catalog_invalid_schema_version", "$.schemaVersion", "schemaVersion must be 2");

        LJson cv = doc["catalogVersion"]!;
        if (cv is not LString cvStr)
            throw new LegacyCatalogException("catalog_invalid_type", "$.catalogVersion", "catalogVersion must be a string");
        if (!CatalogVersionRegex.IsMatch(cvStr.Value))
            throw new LegacyCatalogException("catalog_invalid_version", "$.catalogVersion", "invalid catalogVersion label");

        List<KeyValuePair<string, LegacyPrimitive>> primitives = ValidatePrimitives(doc["primitives"]!, hash);
        List<KeyValuePair<string, LegacyTemplate>> templates = ValidateTemplates(doc["templates"]!, primitives, hash);
        return new LegacyCatalogSnapshot(
            Constants.SchemaVersion,
            cvStr.Value,
            hash,
            primitives,
            templates);
    }

    private static void UnknownAndMissing(
        LObject obj,
        string[] allowed,
        string[] required,
        string path,
        string hash)
    {
        foreach (KeyValuePair<string, LJson> kv in obj.Properties)
        {
            bool ok = false;
            foreach (string candidate in allowed)
            {
                if (string.Equals(candidate, kv.Key, StringComparison.Ordinal))
                {
                    ok = true;
                    break;
                }
            }
            if (!ok)
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(basePath: path, key: kv.Key), "unknown field");
        }
        foreach (string key in required)
        {
            if (!obj.ContainsKey(key))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(path, key), "missing required field");
        }
        _ = hash;
    }

    private static List<KeyValuePair<string, LegacyPrimitive>> ValidatePrimitives(LJson node, string hash)
    {
        const string path = "$.primitives";
        if (node is not LObject prims)
            throw new LegacyCatalogException("catalog_invalid_type", path, "primitives must be an object");
        if (prims.Count > Constants.MaxCatalogPrimitives)
            throw new LegacyCatalogException("catalog_limit_exceeded", path, $"at most {Constants.MaxCatalogPrimitives} primitives");
        var result = new List<KeyValuePair<string, LegacyPrimitive>>();
        foreach (KeyValuePair<string, LJson> kv in prims.Properties)
        {
            if (!PresetIdRegex.IsMatch(kv.Key))
                throw new LegacyCatalogException("catalog_invalid_id", path, "invalid primitive preset id");
            string p = JsonPath(path, kv.Key);
            if (kv.Value is not LObject desc)
                throw new LegacyCatalogException("catalog_invalid_type", p, "primitive preset must be an object");
            foreach (KeyValuePair<string, LJson> dk in desc.Properties)
            {
                if (dk.Key is not ("kernel" or "length"))
                    throw new LegacyCatalogException("catalog_unknown_field", JsonPath(p, dk.Key), "unknown field");
            }
            if (!desc.TryGetValue("kernel", out LJson? kernelNode))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(p, "kernel"), "missing required field");
            if (kernelNode is not LString kernelStr)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(p, "kernel"), "kernel must be a string");
            string kernel = kernelStr.Value;
            if (!Constants.KernelNames.Contains(kernel))
                throw new LegacyCatalogException("catalog_unknown_kernel", JsonPath(p, "kernel"), "unknown kernel");
            if (string.Equals(kernel, "slider", StringComparison.Ordinal))
            {
                LegacyLengthConfig cfg;
                if (desc.TryGetValue("length", out LJson? lengthNode))
                    cfg = ValidateLengthConfig(lengthNode!, JsonPath(p, "length"));
                else
                    cfg = LegacyLengthConfig.KernelDefault();
                result.Add(new KeyValuePair<string, LegacyPrimitive>(kv.Key, new LegacyPrimitive("slider", cfg)));
            }
            else
            {
                if (desc.ContainsKey("length"))
                {
                    throw new LegacyCatalogException(
                        "catalog_invalid_length",
                        JsonPath(p, "length"),
                        "this kernel does not support length");
                }
                result.Add(new KeyValuePair<string, LegacyPrimitive>(kv.Key, new LegacyPrimitive(kernel, null)));
            }
        }
        _ = hash;
        return result;
    }

    private static LegacyLengthConfig ValidateLengthConfig(LJson node, string path)
    {
        if (node is not LObject cfg)
            throw new LegacyCatalogException("catalog_invalid_type", path, "length must be an object");
        string[] keys = ["default", "min", "max", "allowFixed"];
        foreach (KeyValuePair<string, LJson> kv in cfg.Properties)
        {
            if (!keys.Contains(kv.Key))
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(path, kv.Key), "unknown field");
        }
        foreach (string key in keys)
        {
            if (!cfg.ContainsKey(key))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(path, key), "missing required field");
        }

        LJson defaultNode = cfg["default"]!;
        LNumber? defaultInt = null;
        if (defaultNode is LString ds)
        {
            if (!string.Equals(ds.Value, "fill", StringComparison.Ordinal))
            {
                throw new LegacyCatalogException(
                    "catalog_invalid_length",
                    JsonPath(path, "default"),
                    "default must be 'fill' or an integer");
            }
        }
        else if (defaultNode is LNumber dn && dn.IsInteger && !dn.IsNonFinite)
        {
            defaultInt = dn;
        }
        else
        {
            throw new LegacyCatalogException(
                "catalog_invalid_type",
                JsonPath(path, "default"),
                "default must be 'fill' or an integer");
        }

        foreach (string key in new[] { "min", "max" })
        {
            if (cfg[key] is not LNumber num || !num.IsInteger || num.IsNonFinite)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(path, key), $"{key} must be an integer");
        }
        if (cfg["allowFixed"] is not LBool afBool)
        {
            throw new LegacyCatalogException(
                "catalog_invalid_type",
                JsonPath(path, "allowFixed"),
                "allowFixed must be boolean");
        }

        LNumber mnNum = (LNumber)cfg["min"]!;
        LNumber mxNum = (LNumber)cfg["max"]!;
        bool intsOk = mnNum.TryGetInt64(out long mn) & mxNum.TryGetInt64(out long mx);
        if (!intsOk || mn < Constants.SliderLengthAbsMin || mx > Constants.SliderLengthAbsMax || mn > mx)
        {
            throw new LegacyCatalogException(
                "catalog_invalid_length",
                path,
                $"slider length must satisfy {Constants.SliderLengthAbsMin} <= min <= max <= {Constants.SliderLengthAbsMax}");
        }
        bool allowFixed = afBool.Value;
        if (defaultInt is not null)
        {
            bool dvOk = defaultInt.TryGetInt64(out long dv);
            if (!allowFixed || !dvOk || dv < mn || dv > mx)
            {
                throw new LegacyCatalogException(
                    "catalog_invalid_length",
                    JsonPath(path, "default"),
                    "fixed default requires allowFixed and must lie within [min,max]");
            }
        }
        return new LegacyLengthConfig(defaultNode.DeepClone(), mn, mx, allowFixed);
    }

    private static List<KeyValuePair<string, LegacyTemplate>> ValidateTemplates(
        LJson node,
        List<KeyValuePair<string, LegacyPrimitive>> primitives,
        string hash)
    {
        const string path = "$.templates";
        if (node is not LObject tpls)
            throw new LegacyCatalogException("catalog_invalid_type", path, "templates must be an object");
        if (tpls.Count > Constants.MaxCatalogTemplates)
            throw new LegacyCatalogException("catalog_limit_exceeded", path, $"at most {Constants.MaxCatalogTemplates} templates");
        var result = new List<KeyValuePair<string, LegacyTemplate>>();
        foreach (KeyValuePair<string, LJson> kv in tpls.Properties)
        {
            if (!TemplateIdRegex.IsMatch(kv.Key))
                throw new LegacyCatalogException("catalog_invalid_id", path, "invalid template id");
            string p = JsonPath(path, kv.Key);
            if (kv.Value is not LObject desc)
                throw new LegacyCatalogException("catalog_invalid_type", p, "template must be an object");
            if (!desc.TryGetValue("kind", out LJson? kindNode))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(p, "kind"), "missing required field");
            if (kindNode is not LString kindStr)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(p, "kind"), "kind must be a string");
            LegacyTemplate template;
            if (string.Equals(kindStr.Value, "fixed", StringComparison.Ordinal))
                template = ValidateFixed(desc, p, primitives, hash);
            else if (string.Equals(kindStr.Value, "flex", StringComparison.Ordinal))
                template = ValidateFlex(desc, p, primitives, hash);
            else
                throw new LegacyCatalogException("catalog_invalid_kind", JsonPath(p, "kind"), "unknown template kind");
            result.Add(new KeyValuePair<string, LegacyTemplate>(kv.Key, template));
        }
        return result;
    }

    private static LegacyFixedTemplate ValidateFixed(
        LObject desc,
        string path,
        List<KeyValuePair<string, LegacyPrimitive>> primitives,
        string hash)
    {
        string[] allowed = ["kind", "frame", "row"];
        foreach (KeyValuePair<string, LJson> kv in desc.Properties)
        {
            if (!allowed.Contains(kv.Key))
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(path, kv.Key), "unknown field");
        }
        if (!desc.TryGetValue("row", out LJson? rowNode))
            throw new LegacyCatalogException("catalog_missing_field", JsonPath(path, "row"), "missing required field");
        if (!desc.TryGetValue("frame", out LJson? frameNode))
            throw new LegacyCatalogException("catalog_missing_field", JsonPath(path, "frame"), "missing required field");
        LegacyFrameConfig frame = ValidateFrame(frameNode!, path);
        string rp = JsonPath(path, "row");
        if (rowNode is not LArray row)
            throw new LegacyCatalogException("catalog_invalid_type", rp, "row must be an array");
        if (row.Count == 0)
            throw new LegacyCatalogException("catalog_invalid_limits", rp, "a fixed template row must not be empty");
        if (row.Count > Constants.MaxItemsPerRow)
            throw new LegacyCatalogException("catalog_limit_exceeded", rp, $"a row has at most {Constants.MaxItemsPerRow} slots");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var slots = new List<LegacyFixedSlot>();
        for (int i = 0; i < row.Count; i++)
        {
            string sp = rp + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            if (row[i] is not LObject slot)
                throw new LegacyCatalogException("catalog_invalid_type", sp, "slot must be an object");
            UnknownAndMissing(slot, ["slot", "primitive", "required", "length"], ["slot", "primitive", "required"], sp, hash);
            if (slot["slot"] is not LString nameStr)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(sp, "slot"), "slot must be a string");
            string name = nameStr.Value;
            if (!SlotRegex.IsMatch(name))
                throw new LegacyCatalogException("catalog_invalid_id", JsonPath(sp, "slot"), "invalid slot name");
            if (!seen.Add(name))
                throw new LegacyCatalogException("catalog_duplicate_entry", JsonPath(sp, "slot"), "duplicate slot in fixed template");
            if (slot["primitive"] is not LString primStr)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(sp, "primitive"), "primitive must be a string");
            string prim = primStr.Value;
            if (!TryGetPrimitive(primitives, prim, out LegacyPrimitive? preset))
                throw new LegacyCatalogException("catalog_unknown_primitive", JsonPath(sp, "primitive"), "unknown primitive preset");
            if (slot["required"] is not LBool reqBool)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(sp, "required"), "required must be boolean");

            bool hasLength = false;
            LJson? length = null;
            if (slot.TryGetValue("length", out LJson? lvNode))
            {
                string lp = JsonPath(sp, "length");
                if (!string.Equals(preset!.Kernel, "slider", StringComparison.Ordinal))
                    throw new LegacyCatalogException("catalog_invalid_length", lp, "only slider slots may pin a length");
                LegacyLengthConfig cfg = preset!.Length!;
                if (lvNode is LString lvStr)
                {
                    if (!string.Equals(lvStr.Value, "fill", StringComparison.Ordinal))
                        throw new LegacyCatalogException("catalog_invalid_length", lp, "length must be 'fill' or an integer");
                }
                else if (lvNode is LNumber lvNum && lvNum.IsInteger && !lvNum.IsNonFinite)
                {
                    bool lvOk = lvNum.TryGetInt64(out long lv);
                    if (!cfg.AllowFixed || !lvOk || lv < cfg.Min || lv > cfg.Max)
                        throw new LegacyCatalogException("catalog_invalid_length", lp, "fixed length is not allowed by this preset");
                }
                else
                {
                    throw new LegacyCatalogException("catalog_invalid_length", lp, "length must be 'fill' or an integer");
                }
                hasLength = true;
                length = lvNode!.DeepClone();
            }
            slots.Add(new LegacyFixedSlot(name, prim, reqBool.Value, hasLength, length));
        }
        return new LegacyFixedTemplate(frame, slots);
    }

    private static LegacyFrameConfig ValidateFrame(LJson node, string templatePath)
    {
        string fp = JsonPath(templatePath, "frame");
        if (node is not LObject frame)
            throw new LegacyCatalogException("catalog_invalid_type", fp, "frame must be an object");
        if (!frame.TryGetValue("mode", out LJson? modeNode))
            throw new LegacyCatalogException("catalog_missing_field", JsonPath(fp, "mode"), "missing required field");
        if (modeNode is not LString modeStr)
            throw new LegacyCatalogException("catalog_invalid_type", JsonPath(fp, "mode"), "frame mode must be a string");
        if (!string.Equals(modeStr.Value, "row", StringComparison.Ordinal))
            throw new LegacyCatalogException("catalog_invalid_frame", JsonPath(fp, "mode"), "unsupported frame mode");
        foreach (KeyValuePair<string, LJson> kv in frame.Properties)
        {
            if (kv.Key is not ("mode" or "heightDip"))
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(fp, kv.Key), "unknown field");
        }
        if (!frame.TryGetValue("heightDip", out LJson? heightNode))
            throw new LegacyCatalogException("catalog_missing_field", JsonPath(fp, "heightDip"), "missing required field");
        string hp = JsonPath(fp, "heightDip");
        if (heightNode is not LNumber heightNum || !heightNum.IsInteger || heightNum.IsNonFinite)
            throw new LegacyCatalogException("catalog_invalid_type", hp, "frame heightDip must be an integer");
        if (!heightNum.TryGetInt64(out long height) ||
            height < Constants.MinFrameHeightDip || height > Constants.MaxFrameHeightDip)
        {
            throw new LegacyCatalogException("catalog_invalid_frame", hp, "frame heightDip outside allowed range");
        }
        return new LegacyFrameConfig("row", height);
    }

    private static LegacyFlexTemplate ValidateFlex(
        LObject desc,
        string path,
        List<KeyValuePair<string, LegacyPrimitive>> primitives,
        string hash)
    {
        string[] allowedKeys = ["kind", "justify", "frame", "allowed", "limits"];
        foreach (KeyValuePair<string, LJson> kv in desc.Properties)
        {
            if (!allowedKeys.Contains(kv.Key))
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(path, kv.Key), "unknown field");
        }
        foreach (string key in new[] { "justify", "frame", "allowed", "limits" })
        {
            if (!desc.ContainsKey(key))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(path, key), "missing required field");
        }
        string jp = JsonPath(path, "justify");
        if (desc["justify"] is not LString justifyStr)
            throw new LegacyCatalogException("catalog_invalid_type", jp, "justify must be a string");
        string justify = justifyStr.Value;
        if (justify is not ("start" or "space-between"))
            throw new LegacyCatalogException("catalog_invalid_justify", jp, "justify must be 'start' or 'space-between'");
        LegacyFrameConfig frame = ValidateFrame(desc["frame"]!, path);
        string ap = JsonPath(path, "allowed");
        if (desc["allowed"] is not LArray arr)
            throw new LegacyCatalogException("catalog_invalid_type", ap, "allowed must be an array");
        if (arr.Count == 0)
            throw new LegacyCatalogException("catalog_invalid_limits", ap, "allowed must not be empty");
        if (arr.Count > Constants.MaxFlexAllowed)
            throw new LegacyCatalogException("catalog_limit_exceeded", ap, $"allowed has at most {Constants.MaxFlexAllowed} entries");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var allowed = new List<string>();
        for (int i = 0; i < arr.Count; i++)
        {
            string ep = ap + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]";
            if (arr[i] is not LString pidStr)
                throw new LegacyCatalogException("catalog_invalid_type", ep, "allowed entries must be primitive ids");
            string pid = pidStr.Value;
            if (!TryGetPrimitive(primitives, pid, out _))
                throw new LegacyCatalogException("catalog_unknown_primitive", ep, "unknown primitive preset");
            if (!seen.Add(pid))
                throw new LegacyCatalogException("catalog_duplicate_entry", ep, "duplicate allowed primitive");
            allowed.Add(pid);
        }

        string lp = JsonPath(path, "limits");
        if (desc["limits"] is not LObject lim)
            throw new LegacyCatalogException("catalog_invalid_type", lp, "limits must be an object");
        string[] keys = ["minItems", "maxItems", "maxSlider", "maxButtons"];
        foreach (KeyValuePair<string, LJson> kv in lim.Properties)
        {
            if (!keys.Contains(kv.Key))
                throw new LegacyCatalogException("catalog_unknown_field", JsonPath(lp, kv.Key), "unknown field");
        }
        foreach (string key in keys)
        {
            if (!lim.ContainsKey(key))
                throw new LegacyCatalogException("catalog_missing_field", JsonPath(lp, key), "missing required field");
        }
        long[] values = new long[4];
        bool intsOk = true;
        for (int i = 0; i < keys.Length; i++)
        {
            if (lim[keys[i]] is not LNumber num || !num.IsInteger || num.IsNonFinite)
                throw new LegacyCatalogException("catalog_invalid_type", JsonPath(lp, keys[i]), $"{keys[i]} must be an integer");
            if (!num.TryGetInt64(out values[i]))
                intsOk = false;
        }
        long mn = values[0], mx = values[1], ms = values[2], mb = values[3];
        bool bad = !intsOk
                   || mn < Constants.KernelFlexMinItems || mx > Constants.KernelFlexMaxItems || mn > mx
                   || ms < 0 || ms > Constants.KernelFlexMaxSlider || ms > mx
                   || mb < 0 || mb > Constants.KernelFlexMaxButtons || mb > mx
                   || ms + mb > mx;
        if (bad)
            throw new LegacyCatalogException("catalog_invalid_limits", lp, "flex limits are outside kernel bounds or inconsistent");
        if (ms > 0 && !allowed.Any(p => TryGetPrimitive(primitives, p, out LegacyPrimitive? prim) && prim!.Kernel == "slider"))
            throw new LegacyCatalogException("catalog_invalid_limits", lp, "maxSlider > 0 requires an allowed slider preset");
        if (mb > 0 && !allowed.Any(p => TryGetPrimitive(primitives, p, out LegacyPrimitive? prim) && prim!.Kernel == "button.icon"))
            throw new LegacyCatalogException("catalog_invalid_limits", lp, "maxButtons > 0 requires an allowed button.icon preset");
        _ = hash;
        return new LegacyFlexTemplate(justify, frame, allowed, mn, mx, ms, mb);
    }

    private static bool TryGetPrimitive(
        List<KeyValuePair<string, LegacyPrimitive>> primitives,
        string id,
        out LegacyPrimitive? primitive)
    {
        foreach (KeyValuePair<string, LegacyPrimitive> kv in primitives)
        {
            if (string.Equals(kv.Key, id, StringComparison.Ordinal))
            {
                primitive = kv.Value;
                return true;
            }
        }
        primitive = null;
        return false;
    }

    private static string JsonPath(string basePath, string key)
    {
        if (SimpleKeyRegex.IsMatch(key))
            return basePath + "." + key;
        return basePath + "[" + PythonAsciiRepr(key) + "]";
    }

    private static string PythonAsciiRepr(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('\'');
        for (int i = 0; i < value.Length; i++)
        {
            int cp = value[i];
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                cp = char.ConvertToUtf32(value[i], value[i + 1]);
                i++;
            }
            if (cp == '\'')
                sb.Append("\\'");
            else if (cp == '\\')
                sb.Append("\\\\");
            else if (cp == '\n')
                sb.Append("\\n");
            else if (cp == '\r')
                sb.Append("\\r");
            else if (cp == '\t')
                sb.Append("\\t");
            else if (cp < 0x20 || cp == 0x7F)
                sb.Append("\\x").Append(cp.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            else if (cp < 0x7F)
                sb.Append((char)cp);
            else if (cp <= 0xFF)
                sb.Append("\\x").Append(cp.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            else if (cp <= 0xFFFF)
                sb.Append("\\u").Append(cp.ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
            else
                sb.Append("\\U").Append(cp.ToString("x8", System.Globalization.CultureInfo.InvariantCulture));
        }
        sb.Append('\'');
        return sb.ToString();
    }
}
