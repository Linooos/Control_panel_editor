using System.Globalization;
using System.Text.RegularExpressions;

namespace WinControlBar.Hub.Core.Legacy;

internal sealed class LegacyItem
{
    public LegacyItem(
        string slot,
        string primitive,
        string kernel,
        bool hasLength,
        LJson? length,
        LObject props,
        LObject? state)
    {
        Slot = slot;
        Primitive = primitive;
        Kernel = kernel;
        HasLength = hasLength;
        Length = length;
        Props = props;
        State = state;
    }

    public string Slot { get; }
    public string Primitive { get; }
    public string Kernel { get; }
    public bool HasLength { get; }
    public LJson? Length { get; }
    public LObject Props { get; }
    public LObject? State { get; }

    public LObject ToSnapshotObject()
    {
        var obj = new LObject()
            .Add("slot", Slot)
            .Add("primitive", Primitive)
            .Add("kernel", Kernel);
        if (HasLength)
            obj.Add("length", Length!.DeepClone());
        obj.Add("props", Props.DeepClone());
        if (State is not null)
            obj.Add("state", State.DeepClone());
        return obj;
    }
}

internal sealed class LegacyRow
{
    public LegacyRow(string id, string template, List<LegacyItem> items)
    {
        Id = id;
        Template = template;
        Items = items;
    }

    public string Id { get; }
    public string Template { get; }
    public List<LegacyItem> Items { get; }

    public LObject ToSnapshotObject(
        string providerId,
        string providerTitle,
        int providerOrder,
        bool providerOnline,
        long layoutRev,
        long leaseEpoch)
    {
        var items = new LArray();
        foreach (LegacyItem item in Items)
            items.Add(item.ToSnapshotObject());
        return new LObject()
            .Add("provider", providerId)
            .Add("title", providerTitle)
            .Add("order", providerOrder)
            .Add("online", providerOnline)
            .Add("id", Id)
            .Add("template", Template)
            .Add("items", items)
            .Add("layoutRev", layoutRev)
            .Add("leaseEpoch", leaseEpoch);
    }
}

internal sealed class LegacyTile
{
    public LegacyTile(string id, string kind, string glyph, string title, LObject state)
    {
        Id = id;
        Kind = kind;
        Glyph = glyph;
        Title = title;
        State = state;
    }

    public string Id { get; }
    public string Kind { get; }
    public string Glyph { get; }
    public string Title { get; }
    public LObject State { get; }

    public bool IsToggleKind =>
        string.Equals(Kind, "toggle", StringComparison.Ordinal) ||
        string.Equals(Kind, "toggle-split", StringComparison.Ordinal);

    public LObject ToPublicObject(
        string providerId,
        string providerTitle,
        int providerOrder,
        bool providerOnline,
        long layoutRev,
        long leaseEpoch)
    {
        var obj = new LObject()
            .Add("provider", providerId)
            .Add("providerTitle", providerTitle)
            .Add("title", Title)
            .Add("order", providerOrder)
            .Add("online", providerOnline)
            .Add("id", Id)
            .Add("kind", Kind)
            .Add("glyph", Glyph);
        if (IsToggleKind)
            obj.Add("active", ((LBool)State["active"]!).Value);
        obj.Add("layoutRev", layoutRev);
        obj.Add("leaseEpoch", leaseEpoch);
        return obj;
    }
}

internal readonly record struct PlannedPatch(
    string Domain,
    string TargetId,
    string? Slot,
    string Field,
    LJson Value);

internal static class LegacyModel
{
    private static readonly Regex RowIdRegex =
        new(@"\A[a-z0-9][a-z0-9._-]{0,47}\z", RegexOptions.CultureInvariant);
    private static readonly Regex SlotRegex =
        new(@"\A[a-z][a-z0-9-]{0,15}\z", RegexOptions.CultureInvariant);

    private static LegacyApiException Err(int status, string code, string message) =>
        new(status, code, message);

    public static bool IsBool(LJson? node, out bool value)
    {
        if (node is LBool b)
        {
            value = b.Value;
            return true;
        }
        value = false;
        return false;
    }

    public static bool TextOk(string s, int minCp = 0, int? maxCp = null, int? maxBytes = null, bool allowNewline = false)
    {
        int count = 0;
        int bytes = 0;
        for (int i = 0; i < s.Length; i++)
        {
            int cp = s[i];
            if (char.IsHighSurrogate(s[i]))
            {
                if (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]))
                    return false;
                cp = char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
            }
            else if (char.IsLowSurrogate(s[i]))
            {
                return false;
            }

            count++;
            if (count > (maxCp ?? int.MaxValue))
                return false;
            if (cp == 0 || (cp >= 0x7F && cp <= 0x9F))
                return false;
            if (cp < 0x20 && !(allowNewline && cp is '\r' or '\n' or '\t'))
                return false;
            if ((cp >= 0x202A && cp <= 0x202E) || (cp >= 0x2066 && cp <= 0x2069) ||
                cp == 0x200E || cp == 0x200F)
            {
                return false;
            }
            bytes += cp <= 0x7F ? 1 : cp <= 0x7FF ? 2 : cp <= 0xFFFF ? 3 : 4;
            if (maxBytes.HasValue && bytes > maxBytes.Value)
                return false;
        }
        return count >= minCp;
    }

    public static bool TrySingleCodePoint(string s, out int codePoint)
    {
        if (s.Length == 0)
        {
            codePoint = 0;
            return false;
        }
        if (char.IsHighSurrogate(s[0]))
        {
            if (s.Length == 2 && char.IsLowSurrogate(s[1]))
            {
                codePoint = char.ConvertToUtf32(s[0], s[1]);
                return true;
            }
            codePoint = 0;
            return false;
        }
        if (char.IsLowSurrogate(s[0]))
        {
            codePoint = 0;
            return false;
        }
        if (s.Length != 1)
        {
            codePoint = 0;
            return false;
        }
        codePoint = s[0];
        return true;
    }

    public static string ValidateGlyph(LJson? node)
    {
        if (node is not LString s ||
            !TrySingleCodePoint(s.Value, out int cp) ||
            cp < 0x20 ||
            !TextOk(s.Value, 1, 1, 8))
        {
            throw Err(422, "invalid_glyph", "glyph must be one non-control character");
        }
        return s.Value;
    }

    public static long ToMilli(LJson? node, string field = "value")
    {
        if (node is not LNumber number)
            throw Err(422, "invalid_number", $"{field} must be a number");
        if (number.IsNonFinite)
            throw Err(422, "invalid_number", $"{field} must be finite");
        if (!number.TryGetDecimal(out decimal d))
            throw Err(422, "number_out_of_range", $"{field} out of range");
        decimal scaled;
        decimal rounded;
        try
        {
            scaled = d * 1000m;
            rounded = decimal.Round(scaled, 0, MidpointRounding.AwayFromZero);
        }
        catch (OverflowException)
        {
            throw Err(422, "number_out_of_range", $"{field} out of range");
        }
        if (rounded > 1_000_000_000m || rounded < -1_000_000_000m)
            throw Err(422, "number_out_of_range", $"{field} out of range");
        return (long)rounded;
    }

    public static LNumber MilliOut(long milli) => LNumber.FromMilli(milli);

    public static long QuantizeValue(long m, long min, long max, long step)
    {
        if (m < min)
            m = min;
        if (m > max)
            m = max;
        long steps = (m - min) / step;
        long rem = (m - min) - steps * step;
        if (rem * 2 >= step)
            steps++;
        long q = min + steps * step;
        if (q < min)
            q = min;
        if (q > max)
            q = max;
        return q;
    }

    private static void ClosedProps(LObject props, string kernel)
    {
        string[] allowed;
        string[] required;
        switch (kernel)
        {
            case "icon":
                allowed = Constants.KernelPropsIcon;
                required = Constants.KernelRequiredIcon;
                break;
            case "slider":
                allowed = Constants.KernelPropsSlider;
                required = Constants.KernelRequiredSlider;
                break;
            case "text.detail":
                allowed = Constants.KernelPropsText;
                required = Constants.KernelRequiredText;
                break;
            case "button.icon":
                allowed = Constants.KernelPropsButton;
                required = Constants.KernelRequiredButton;
                break;
            default:
                throw Err(422, "unknown_kernel", "unsupported kernel");
        }
        foreach (KeyValuePair<string, LJson> kv in props.Properties)
        {
            if (!allowed.Contains(kv.Key))
                throw Err(422, "unknown_props_field", $"field not allowed in {kernel} props: '{kv.Key}'");
        }
        foreach (string key in required)
        {
            if (!props.ContainsKey(key))
                throw Err(422, "missing_field", $"{kernel} props require {key}");
        }
    }

    private static LObject PropsIcon(LJson? node)
    {
        if (node is not LObject props)
            throw Err(422, "invalid_props", "props must be an object");
        ClosedProps(props, "icon");
        return new LObject().Add("glyph", ValidateGlyph(props["glyph"]));
    }

    private static LObject PropsButton(LJson? node)
    {
        if (node is not LObject props)
            throw Err(422, "invalid_props", "props must be an object");
        ClosedProps(props, "button.icon");
        string glyph = ValidateGlyph(props["glyph"]);
        if (props["label"] is not LString label || !TextOk(label.Value, 0, 32, 128))
            throw Err(422, "invalid_label", "button label must be <=32 chars");
        return new LObject().Add("glyph", glyph).Add("label", label.Value);
    }

    private static LObject PropsText(LJson? node)
    {
        if (node is not LObject props)
            throw Err(422, "invalid_props", "props must be an object");
        ClosedProps(props, "text.detail");
        if (props["text"] is not LString text || !TextOk(text.Value, 0, 64, 256))
            throw Err(422, "invalid_text", "text must be a string of at most 64 characters / 256 bytes");
        return new LObject().Add("text", text.Value);
    }

    private static (LObject Props, LObject State) PropsSlider(LJson? node, string rowId)
    {
        if (node is not LObject props)
            throw Err(422, "invalid_props", "props must be an object");
        ClosedProps(props, "slider");

        string label;
        if (!props.TryGetValue("label", out LJson? labelNode) || labelNode is LNull)
        {
            label = rowId;
        }
        else if (labelNode is LString labelStr)
        {
            label = labelStr.Value;
        }
        else
        {
            throw Err(422, "invalid_label", "label must be 1..32 characters / 128 bytes");
        }
        if (!TextOk(label, 1, 32, 128))
            throw Err(422, "invalid_label", "label must be 1..32 characters / 128 bytes");

        string unit;
        if (!props.TryGetValue("unit", out LJson? unitNode) || unitNode is LNull)
        {
            unit = "";
        }
        else if (unitNode is LString unitStr)
        {
            unit = unitStr.Value;
        }
        else
        {
            throw Err(422, "invalid_unit", "unit must be at most 8 characters / 24 bytes");
        }
        if (!TextOk(unit, 0, 8, 24))
            throw Err(422, "invalid_unit", "unit must be at most 8 characters / 24 bytes");

        long minM = ToMilli(props["min"], "min");
        long maxM = ToMilli(props["max"], "max");
        long stepM = ToMilli(props["step"], "step");
        if (maxM <= minM)
            throw Err(422, "invalid_range", "max must exceed min");
        if (stepM <= 0 || stepM > maxM - minM)
            throw Err(422, "invalid_step", "bad step");
        if ((maxM - minM) % stepM != 0)
            throw Err(422, "range_not_step_aligned", "max-min must be a multiple of step");
        long valM = QuantizeValue(ToMilli(props["value"], "value"), minM, maxM, stepM);
        LNumber publicValue = MilliOut(valM);
        var publicProps = new LObject()
            .Add("label", label)
            .Add("min", MilliOut(minM))
            .Add("max", MilliOut(maxM))
            .Add("step", MilliOut(stepM))
            .Add("value", publicValue)
            .Add("unit", unit);
        var state = new LObject().Add("value", publicValue).Add("enabled", true);
        return (publicProps, state);
    }

    private static LJson ValidateLengthValue(LJson node, LegacyLengthConfig cfg)
    {
        if (node is LString s)
        {
            if (string.Equals(s.Value, "fill", StringComparison.Ordinal))
                return s.DeepClone();
            throw Err(422, "invalid_length", "length must be 'fill' or an integer DIP");
        }
        if (node is LNumber n && n.IsInteger && !n.IsNonFinite)
        {
            bool ok = n.TryGetInt64(out long lv);
            if (!cfg.AllowFixed || !ok || lv < cfg.Min || lv > cfg.Max)
                throw Err(422, "invalid_length", "fixed length is not allowed by this preset");
            return n.DeepClone();
        }
        throw Err(422, "invalid_length", "length must be 'fill' or an integer DIP");
    }

    private static bool LengthEqual(LJson a, LJson b)
    {
        if (a is LString sa && b is LString sb)
            return string.Equals(sa.Value, sb.Value, StringComparison.Ordinal);
        if (a is LNumber na && b is LNumber nb && na.IsInteger && nb.IsInteger && !na.IsNonFinite && !nb.IsNonFinite)
        {
            if (na.TryGetInt64(out long la) && nb.TryGetInt64(out long lb))
                return la == lb;
            return na.ValueEquals(nb);
        }
        return false;
    }

    private static LJson? ResolveItemLength(LObject raw, LegacyPrimitive preset, bool hasPin = false, LJson? pin = null)
    {
        bool hasRaw = raw.ContainsKey("length");
        string kernel = preset.Kernel;
        if (!string.Equals(kernel, "slider", StringComparison.Ordinal))
        {
            if (hasRaw)
                throw Err(422, "length_not_supported", "this primitive does not accept a length");
            return null;
        }
        LegacyLengthConfig cfg = preset.Length!;
        if (hasPin)
        {
            if (hasRaw && pin is not null && !LengthEqual(raw["length"]!, pin))
                throw Err(422, "length_pinned", "template pins a different length for this slot");
            return pin!.DeepClone();
        }
        if (hasRaw)
            return ValidateLengthValue(raw["length"]!, cfg);
        return cfg.Default.DeepClone();
    }

    private static (string Slot, string Primitive, LegacyPrimitive Preset) ItemEnvelope(
        LegacyCatalogSnapshot catalog,
        LJson rawNode)
    {
        if (rawNode is not LObject raw)
            throw Err(422, "invalid_item", "each row item must be an object");
        foreach (KeyValuePair<string, LJson> kv in raw.Properties)
        {
            if (kv.Key is not ("slot" or "primitive" or "props" or "length"))
                throw Err(422, "unknown_item_field", $"unknown item field: '{kv.Key}'");
        }
        foreach (string key in new[] { "slot", "primitive", "props" })
        {
            if (!raw.ContainsKey(key))
                throw Err(422, "missing_field", $"item requires {key}");
        }
        if (raw["slot"] is not LString slotStr || !SlotRegex.IsMatch(slotStr.Value))
            throw Err(422, "invalid_slot", "slot must match ^[a-z][a-z0-9-]{0,15}$");
        if (raw["primitive"] is not LString primStr || !catalog.TryGetPrimitive(primStr.Value, out LegacyPrimitive? preset))
            throw Err(422, "unknown_primitive", "primitive preset is not declared by the catalog");
        return (slotStr.Value, primStr.Value, preset!);
    }

    private static LegacyItem BuildItem(
        string slot,
        string prim,
        LegacyPrimitive preset,
        LObject raw,
        string rowId,
        LJson? length)
    {
        string kernel = preset.Kernel;
        LJson? propsNode = raw["props"];
        if (string.Equals(kernel, "icon", StringComparison.Ordinal))
        {
            return new LegacyItem(slot, prim, "icon", false, null, PropsIcon(propsNode), null);
        }
        if (string.Equals(kernel, "slider", StringComparison.Ordinal))
        {
            (LObject p, LObject s) = PropsSlider(propsNode, rowId);
            return new LegacyItem(slot, prim, "slider", true, length, p, s);
        }
        if (string.Equals(kernel, "text.detail", StringComparison.Ordinal))
        {
            LObject p = PropsText(propsNode);
            var state = new LObject().Add("text", ((LString)p["text"]!).Value);
            return new LegacyItem(slot, prim, "text.detail", false, null, p, state);
        }
        if (string.Equals(kernel, "button.icon", StringComparison.Ordinal))
        {
            LObject p = PropsButton(propsNode);
            var state = new LObject().Add("enabled", true);
            return new LegacyItem(slot, prim, "button.icon", false, null, p, state);
        }
        throw Err(422, "unknown_kernel", "unsupported kernel");
    }

    private static List<LegacyItem> ItemsFixed(
        LegacyCatalogSnapshot catalog,
        LegacyFixedTemplate tpl,
        LArray itemsRaw,
        string rowId)
    {
        var slots = new Dictionary<string, LegacyFixedSlot>(StringComparer.Ordinal);
        foreach (LegacyFixedSlot s in tpl.Row)
            slots[s.Slot] = s;
        var bySlot = new Dictionary<string, LegacyItem>(StringComparer.Ordinal);
        foreach (LJson rawNode in itemsRaw.Items)
        {
            (string slot, string prim, LegacyPrimitive preset) = ItemEnvelope(catalog, rawNode);
            var raw = (LObject)rawNode;
            if (!slots.TryGetValue(slot, out LegacyFixedSlot? sdef))
                throw Err(422, "unknown_slot", $"slot '{slot}' is not declared by template");
            if (bySlot.ContainsKey(slot))
                throw Err(422, "duplicate_slot", $"slot '{slot}' appears more than once");
            if (!string.Equals(prim, sdef.Primitive, StringComparison.Ordinal))
                throw Err(422, "primitive_mismatch", $"slot '{slot}' requires primitive '{sdef.Primitive}'");
            LJson? length = ResolveItemLength(raw, preset, sdef.HasLength, sdef.Length);
            bySlot[slot] = BuildItem(slot, prim, preset, raw, rowId, length);
        }
        var result = new List<LegacyItem>();
        foreach (LegacyFixedSlot sdef in tpl.Row)
        {
            if (bySlot.TryGetValue(sdef.Slot, out LegacyItem? item))
                result.Add(item);
            else if (sdef.Required)
                throw Err(422, "missing_slot", $"required slot '{sdef.Slot}' is missing");
        }
        return result;
    }

    private static List<LegacyItem> ItemsFlex(
        LegacyCatalogSnapshot catalog,
        LegacyFlexTemplate tpl,
        LArray itemsRaw,
        string rowId)
    {
        int count = itemsRaw.Count;
        if (count < tpl.MinItems || count > tpl.MaxItems)
            throw Err(422, "item_limit", $"flex template accepts {tpl.MinItems}..{tpl.MaxItems} items");
        var allowed = new HashSet<string>(tpl.Allowed, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LegacyItem>();
        long sliders = 0;
        long buttons = 0;
        foreach (LJson rawNode in itemsRaw.Items)
        {
            (string slot, string prim, LegacyPrimitive preset) = ItemEnvelope(catalog, rawNode);
            var raw = (LObject)rawNode;
            if (!seen.Add(slot))
                throw Err(422, "duplicate_slot", $"slot '{slot}' appears more than once");
            if (!allowed.Contains(prim))
                throw Err(422, "primitive_not_allowed", $"primitive '{prim}' is not allowed by template");
            string kernel = preset.Kernel;
            if (string.Equals(kernel, "slider", StringComparison.Ordinal))
            {
                sliders++;
                if (sliders > tpl.MaxSlider)
                    throw Err(422, "slider_limit", "too many sliders for this flex template");
            }
            else if (string.Equals(kernel, "button.icon", StringComparison.Ordinal))
            {
                buttons++;
                if (buttons > tpl.MaxButtons)
                    throw Err(422, "button_limit", "too many buttons for this flex template");
            }
            LJson? length = ResolveItemLength(raw, preset);
            result.Add(BuildItem(slot, prim, preset, raw, rowId, length));
        }
        return result;
    }

    public static List<LegacyRow> NormalizeRows(LegacyCatalogSnapshot catalog, LJson? rowsNode)
    {
        if (rowsNode is not LArray rawRows)
            throw Err(422, "invalid_rows", "rows must be an array");
        if (rawRows.Count > Constants.MaxRowsPerProvider)
            throw Err(422, "row_limit", $"at most {Constants.MaxRowsPerProvider} rows per provider");
        var result = new List<LegacyRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (LJson rawNode in rawRows.Items)
        {
            if (rawNode is not LObject raw)
                throw Err(422, "invalid_row", "each row must be an object");
            foreach (KeyValuePair<string, LJson> kv in raw.Properties)
            {
                if (kv.Key is not ("id" or "template" or "items"))
                    throw Err(422, "unknown_row_field", $"unknown row field: '{kv.Key}'");
            }
            foreach (string key in new[] { "id", "template", "items" })
            {
                if (!raw.ContainsKey(key))
                    throw Err(422, "missing_field", $"row requires {key}");
            }
            if (raw["id"] is not LString idStr || !RowIdRegex.IsMatch(idStr.Value))
                throw Err(422, "invalid_row_id", "row id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
            string rid = idStr.Value;
            if (!seen.Add(rid))
                throw Err(422, "duplicate_row_id", $"duplicate row id '{rid}'");
            if (raw["template"] is not LString tplStr || !catalog.TryGetTemplate(tplStr.Value, out LegacyTemplate? tpl))
                throw Err(422, "unknown_template", "template is not declared by the catalog");
            if (raw["items"] is not LArray itemsRaw)
                throw Err(422, "invalid_items", "row items must be an array");
            if (itemsRaw.Count > Constants.MaxItemsPerRow)
                throw Err(422, "item_limit", $"at most {Constants.MaxItemsPerRow} items per row");
            List<LegacyItem> items = tpl is LegacyFixedTemplate fixedTpl
                ? ItemsFixed(catalog, fixedTpl, itemsRaw, rid)
                : ItemsFlex(catalog, (LegacyFlexTemplate)tpl!, itemsRaw, rid);
            result.Add(new LegacyRow(rid, tplStr.Value, items));
        }
        return result;
    }

    public static List<LegacyTile> NormalizeTiles(LJson? tilesNode)
    {
        if (tilesNode is not LArray rawTiles)
            throw Err(422, "invalid_tiles", "tiles must be an array");
        if (rawTiles.Count > Constants.MaxTilesPerProvider)
            throw Err(422, "tile_limit", $"at most {Constants.MaxTilesPerProvider} tiles per provider");
        var result = new List<LegacyTile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (LJson rawNode in rawTiles.Items)
        {
            if (rawNode is not LObject raw)
                throw Err(422, "invalid_tile", "each tile must be an object");
            foreach (KeyValuePair<string, LJson> kv in raw.Properties)
            {
                if (kv.Key is not ("id" or "kind" or "glyph" or "title" or "active"))
                    throw Err(422, "unknown_tile_field", $"unknown tile field: '{kv.Key}'");
            }
            foreach (string key in new[] { "id", "kind", "glyph", "title" })
            {
                if (!raw.ContainsKey(key))
                    throw Err(422, "missing_field", $"tile requires {key}");
            }
            if (raw["id"] is not LString idStr || !RowIdRegex.IsMatch(idStr.Value))
                throw Err(422, "invalid_tile_id", "tile id must match ^[a-z0-9][a-z0-9._-]{0,47}$");
            string tid = idStr.Value;
            if (!seen.Add(tid))
                throw Err(422, "duplicate_tile_id", $"duplicate tile id '{tid}'");
            if (raw["kind"] is not LString kindStr || !Constants.TileKinds.Contains(kindStr.Value))
                throw Err(422, "unsupported_tile_kind", "tile kind must be action, toggle or toggle-split");
            string kind = kindStr.Value;
            string glyph = ValidateGlyph(raw["glyph"]);
            if (raw["title"] is not LString titleStr || !TextOk(titleStr.Value, 1, 32, 128))
                throw Err(422, "invalid_title", "tile title must be 1..32 characters / 128 bytes");
            LObject state;
            if (string.Equals(kind, "action", StringComparison.Ordinal))
            {
                if (raw.ContainsKey("active"))
                    throw Err(422, "invalid_active", "action tiles do not take active");
                state = new LObject();
            }
            else
            {
                if (!raw.ContainsKey("active"))
                    throw Err(422, "missing_field", $"{kind} tile requires active");
                if (!IsBool(raw["active"], out bool active))
                    throw Err(422, "invalid_bool", "active must be boolean");
                state = new LObject().Add("active", active);
            }
            result.Add(new LegacyTile(tid, kind, glyph, titleStr.Value, state));
        }
        return result;
    }

    public static int CountSliderSlots(IEnumerable<LegacyRow> rows)
    {
        int n = 0;
        foreach (LegacyRow row in rows)
        {
            foreach (LegacyItem item in row.Items)
            {
                if (string.Equals(item.Kernel, "slider", StringComparison.Ordinal))
                    n++;
            }
        }
        return n;
    }

    public static int CountRowDiscreteSlots(IEnumerable<LegacyRow> rows)
    {
        int n = 0;
        foreach (LegacyRow row in rows)
        {
            foreach (LegacyItem item in row.Items)
            {
                if (string.Equals(item.Kernel, "button.icon", StringComparison.Ordinal))
                    n++;
            }
        }
        return n;
    }

    public static int CountTileDiscreteSlots(IEnumerable<LegacyTile> tiles)
    {
        int n = 0;
        foreach (LegacyTile tile in tiles)
            n += string.Equals(tile.Kind, "toggle-split", StringComparison.Ordinal) ? 2 : 1;
        return n;
    }

    public static LegacyItem? FindItem(LegacyRow? row, string slot)
    {
        if (row is null)
            return null;
        foreach (LegacyItem item in row.Items)
        {
            if (string.Equals(item.Slot, slot, StringComparison.Ordinal))
                return item;
        }
        return null;
    }

    public static LegacyRow? FindRow(List<LegacyRow> rows, string rowId)
    {
        foreach (LegacyRow row in rows)
        {
            if (string.Equals(row.Id, rowId, StringComparison.Ordinal))
                return row;
        }
        return null;
    }

    public static LegacyTile? FindTile(List<LegacyTile> tiles, string tileId)
    {
        foreach (LegacyTile tile in tiles)
        {
            if (string.Equals(tile.Id, tileId, StringComparison.Ordinal))
                return tile;
        }
        return null;
    }

    public static (long Min, long Max, long Step) SliderBounds(LegacyItem item)
    {
        long min = ToMilli(item.Props["min"], "min");
        long max = ToMilli(item.Props["max"], "max");
        long step = ToMilli(item.Props["step"], "step");
        return (min, max, step);
    }

    public static List<PlannedPatch> ValidateStatePatches(
        List<LegacyRow> rows,
        List<LegacyTile> tiles,
        LObject rowsPatch,
        LObject tilesPatch)
    {
        var planned = new List<PlannedPatch>();
        foreach (KeyValuePair<string, LJson> rowKv in rowsPatch.Properties)
        {
            string rid = rowKv.Key;
            LegacyRow? row = FindRow(rows, rid);
            if (row is null)
                throw Err(404, "row_not_found", "unknown row id in patch");
            if (rowKv.Value is not LObject slotMap || slotMap.Count == 0)
                throw Err(422, "invalid_patch", "each row patch must be a non-empty object");
            foreach (KeyValuePair<string, LJson> slotKv in slotMap.Properties)
            {
                string slot = slotKv.Key;
                LegacyItem? item = FindItem(row, slot);
                if (item is null)
                    throw Err(404, "slot_not_found", "unknown slot in row patch");
                if (slotKv.Value is not LObject fields || fields.Count == 0)
                    throw Err(422, "invalid_patch", "each slot patch must be a non-empty object");
                string kernel = item.Kernel;
                string[] allowed;
                switch (kernel)
                {
                    case "slider":
                        allowed = Constants.KernelPatchSlider;
                        break;
                    case "text.detail":
                        allowed = Constants.KernelPatchText;
                        break;
                    case "button.icon":
                        allowed = Constants.KernelPatchButton;
                        break;
                    default:
                        allowed = Constants.KernelPatchIcon;
                        break;
                }
                foreach (KeyValuePair<string, LJson> fieldKv in fields.Properties)
                {
                    string field = fieldKv.Key;
                    LJson val = fieldKv.Value;
                    if (!allowed.Contains(field))
                        throw Err(422, "unknown_patch_field", $"field '{field}' is not patchable for {kernel}");
                    if (string.Equals(kernel, "slider", StringComparison.Ordinal))
                    {
                        if (string.Equals(field, "value", StringComparison.Ordinal))
                        {
                            (long mn, long mx, long st) = SliderBounds(item);
                            long q = QuantizeValue(ToMilli(val, "value"), mn, mx, st);
                            planned.Add(new PlannedPatch("rows", rid, slot, field, MilliOut(q)));
                        }
                        else
                        {
                            if (!IsBool(val, out bool enabled))
                                throw Err(422, "invalid_bool", "enabled must be boolean");
                            planned.Add(new PlannedPatch("rows", rid, slot, field, enabled ? LBool.True : LBool.False));
                        }
                    }
                    else if (string.Equals(kernel, "text.detail", StringComparison.Ordinal))
                    {
                        if (val is not LString textStr || !TextOk(textStr.Value, 0, 64, 256))
                            throw Err(422, "invalid_text", "text must be a string of at most 64 characters / 256 bytes");
                        planned.Add(new PlannedPatch("rows", rid, slot, field, new LString(textStr.Value)));
                    }
                    else if (string.Equals(kernel, "button.icon", StringComparison.Ordinal))
                    {
                        if (!IsBool(val, out bool enabled))
                            throw Err(422, "invalid_bool", "enabled must be boolean");
                        planned.Add(new PlannedPatch("rows", rid, slot, field, enabled ? LBool.True : LBool.False));
                    }
                }
            }
        }

        foreach (KeyValuePair<string, LJson> tileKv in tilesPatch.Properties)
        {
            string tid = tileKv.Key;
            LegacyTile? tile = FindTile(tiles, tid);
            if (tile is null)
                throw Err(404, "tile_not_found", "unknown tile id in patch");
            if (tileKv.Value is not LObject fields || fields.Count == 0)
                throw Err(422, "invalid_patch", "each tile patch must be a non-empty object");
            foreach (KeyValuePair<string, LJson> fieldKv in fields.Properties)
            {
                string field = fieldKv.Key;
                if (!tile.IsToggleKind || !string.Equals(field, "active", StringComparison.Ordinal))
                    throw Err(422, "unknown_patch_field", "only active on toggle tiles is patchable");
                if (!IsBool(fieldKv.Value, out bool active))
                    throw Err(422, "invalid_bool", "active must be boolean");
                planned.Add(new PlannedPatch("tiles", tid, null, field, active ? LBool.True : LBool.False));
            }
        }
        return planned;
    }
}
