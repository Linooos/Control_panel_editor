using System.Security.Cryptography;
using System.Text;
using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class CatalogTests
{
    private static LObject Prims(LObject doc) => J.AsObj(doc["primitives"], "primitives");
    private static LObject Tpls(LObject doc) => J.AsObj(doc["templates"], "templates");

    private static void BadRaw(byte[] raw, string code, string? path, string name) =>
        Check.ThrowsCatalog(() => LegacyCatalogLoader.LoadBytes(raw), code, path, name);

    private static void BadDoc(LObject doc, string code, string? path, string name) =>
        BadRaw(Fx.CatalogBytes(doc), code, path, name);

    private static LObject CatWithLength(LJson length)
    {
        LObject d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["slider.main"], "slider.main").Add("length", length);
        return d;
    }

    private static LObject LenCfg(string def, int min, int max, bool allowFixed)
    {
        LJson defNode = long.TryParse(def, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long parsed)
            ? LNumber.FromLong(parsed)
            : new LString(def);
        return new LObject().Add("default", defNode).Add("min", min).Add("max", max).Add("allowFixed", allowFixed);
    }

    public static void Run()
    {
        ValidIdentityAndNormalization();
        ParseFileErrors(); // keep section name below in output
        RootSchemaAndVersion();
        Primitives();
        FixedTemplates();
        FlexTemplates();
    }

    private static void ValidIdentityAndNormalization()
    {
        Check.Section("catalog: valid identity/hash/normalization");
        byte[] raw = Fx.CatalogBytes();
        LegacyCatalogSnapshot snap = LegacyCatalogLoader.LoadBytes(raw);
        string expected = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant();
        Check.Eq(snap.CatalogHash, expected, "hash equals sha256(raw)");
        Check.Eq(snap.CatalogVersion, "2026.12.26.2", "catalogVersion");
        Check.Eq(snap.SchemaVersion, 2, "schemaVersion");

        LObject doc = snap.ToDocument();
        Check.Eq(J.S(doc["catalogHash"]!), expected, "document catalogHash");
        Check.JsonEq(
            J.AsObj(Prims(doc)["icon.lead"], "icon.lead"),
            new LObject().Add("kernel", "icon"),
            "icon primitive normalized");
        Check.JsonEq(
            J.AsObj(Prims(doc)["slider.main"], "slider.main"),
            new LObject().Add("kernel", "slider").Add(
                "length",
                new LObject().Add("default", "fill").Add("min", 96).Add("max", 480).Add("allowFixed", true)),
            "slider primitive normalized");
        Check.JsonEq(J.AsObj(Tpls(doc)["inline-slider"], "tpl"), J.AsObj(Tpls(Fx.BaseCatalog())["inline-slider"], "tpl"), "fixed template roundtrip");
        Check.JsonEq(J.AsObj(Tpls(doc)["flex-left"], "tpl"), J.AsObj(Tpls(Fx.BaseCatalog())["flex-left"], "tpl"), "flex template roundtrip");

        // Returned document is a fresh copy; the snapshot stays immutable.
        J.AsObj(Prims(doc)["icon.lead"], "icon.lead").Add("kernel", "hacked");
        J.AsArr(J.AsObj(Tpls(doc)["flex-left"], "tpl")["allowed"], "allowed").Add("x.y");
        LObject again = snap.ToDocument();
        Check.Eq(J.S(J.AsObj(Prims(again)["icon.lead"], "icon.lead")["kernel"]!), "icon", "snapshot immutable primitive");
        Check.Eq(J.AsArr(J.AsObj(Tpls(again)["flex-left"], "tpl")["allowed"], "allowed").Count, 4, "snapshot immutable allowed");

        // Raw bytes identity (whitespace/indent/CRLF/trailing bytes all hash differently).
        string baseText = Encoding.UTF8.GetString(raw);
        byte[][] variants =
        {
            raw,
            Encoding.UTF8.GetBytes(baseText.Replace(":", ": ", StringComparison.Ordinal)),
            Encoding.UTF8.GetBytes(baseText.Replace(",", ",\n  ", StringComparison.Ordinal)),
            Encoding.UTF8.GetBytes(baseText + " \n\t\r\n"),
        };
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (byte[] variant in variants)
        {
            LegacyCatalogSnapshot s = LegacyCatalogLoader.LoadBytes(variant);
            hashes.Add(s.CatalogHash);
            Check.Eq(s.CatalogHash, Convert.ToHexString(SHA256.HashData(variant)).ToLowerInvariant(), "variant raw hash");
            LObject d = s.ToDocument();
            d.Remove("catalogHash");
            LObject b = snap.ToDocument();
            b.Remove("catalogHash");
            Check.JsonEq(d, b, "variant normalized doc equal");
        }
        Check.Eq(hashes.Count, 4, "four raw variants => four hashes");

        LObject doc2 = Fx.BaseCatalog();
        doc2.Add("catalogVersion", "2026.12.26.3");
        LegacyCatalogSnapshot s3 = LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(doc2));
        Check.NotEq(s3.CatalogHash, expected, "version change changes hash");
        Check.Eq(s3.CatalogVersion, "2026.12.26.3", "version change label");

        // Slider default length when omitted.
        LegacyCatalogSnapshot sDefault = LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(Fx.MixedCatalog()));
        Check.JsonEq(
            J.AsObj(Prims(sDefault.ToDocument())["slider.main"], "slider.main")["length"],
            new LObject().Add("default", "fill").Add("min", 96).Add("max", 480).Add("allowFixed", true),
            "slider kernel default length");

        foreach (LObject cfg in new[]
                 {
                     LenCfg("120", 100, 200, true),
                     LenCfg("fill", 96, 480, false),
                     LenCfg("96", 96, 96, true),
                     LenCfg("480", 96, 480, true),
                 })
        {
            LegacyCatalogSnapshot s = LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(CatWithLength(cfg)));
            Check.JsonEq(J.AsObj(Prims(s.ToDocument())["slider.main"], "slider.main")["length"], cfg, "narrowed length accepted");
        }
    }

    private static void ParseFileErrors()
    {
        Check.Section("catalog: parser/file errors");
        using var tmp = new TempDir();
        string missing = Path.Combine(tmp.Path, "nope.json");
        Check.ThrowsCatalog(() => LegacyCatalogLoader.LoadFile(missing), "catalog_missing", "$", "missing file");
        Check.ThrowsCatalog(() => LegacyCatalogLoader.LoadFile(tmp.Path), "catalog_unreadable", "$", "directory unreadable");
        Check.ThrowsCatalog(() => LegacyCatalogLoader.LoadFile(null), "catalog_unreadable", "$", "null path unreadable");

        byte[] raw = Fx.CatalogBytes();
        byte[] big = [.. raw, .. Enumerable.Repeat((byte)' ', 131072)];
        string bigPath = Path.Combine(tmp.Path, "big.json");
        File.WriteAllBytes(bigPath, big);
        Check.ThrowsCatalog(() => LegacyCatalogLoader.LoadFile(bigPath), "catalog_too_large", "$", "oversize file");
        BadRaw(big, "catalog_too_large", "$", "oversize bytes");
        byte[] padded = [.. raw, .. Enumerable.Repeat((byte)' ', 131072 - raw.Length)];
        Check.Eq(padded.Length, 131072, "padded exact limit length");
        Check.Eq(LegacyCatalogLoader.LoadBytes(padded).CatalogVersion, "2026.12.26.2", "exact byte limit accepted");

        BadRaw([0xEF, 0xBB, 0xBF, .. raw], "catalog_bom", "$", "BOM rejected");
        BadRaw([.. Encoding.ASCII.GetBytes("{\"schemaVersion\":2,\"catalogVersion\":\""), 0xFF, (byte)'"', (byte)'}'], "catalog_invalid_utf8", "$", "invalid utf8");
        BadRaw([], "catalog_invalid_json", null, "empty body");
        BadRaw(Encoding.ASCII.GetBytes("   \n"), "catalog_invalid_json", null, "whitespace only");
        BadRaw(raw[..25], "catalog_invalid_json", null, "truncated json");
        BadRaw([.. raw, .. Encoding.ASCII.GetBytes(" garbage")], "catalog_invalid_json", null, "trailing garbage");
        BadRaw(Encoding.ASCII.GetBytes("{\"schemaVersion\":NaN}"), "catalog_invalid_json", null, "NaN rejected");
        BadRaw(Encoding.ASCII.GetBytes("{\"schemaVersion\":Infinity}"), "catalog_invalid_json", null, "Infinity rejected");
        string deep = "{\"a\":" + new string('[', 20) + new string(']', 20) + "}";
        BadRaw(Encoding.ASCII.GetBytes(deep), "catalog_depth_exceeded", "$", "depth >16");
        BadRaw(Encoding.ASCII.GetBytes("{\"schemaVersion\":2,\"schemaVersion\":2}"), "catalog_duplicate_key", "$", "top duplicate key");
        string dupNested = Encoding.UTF8.GetString(raw).Replace("\"kernel\":\"icon\"", "\"kernel\":\"icon\",\"kernel\":\"icon\"", StringComparison.Ordinal);
        BadRaw(Encoding.UTF8.GetBytes(dupNested), "catalog_duplicate_key", "$", "nested duplicate key");
        string ctl = Encoding.UTF8.GetString(raw).Replace("2026.12.26.2", "2026.12.26.2\u0000", StringComparison.Ordinal);
        BadRaw(Encoding.UTF8.GetBytes(ctl), "catalog_invalid_json", null, "raw control char rejected");
    }

    private static void RootSchemaAndVersion()
    {
        Check.Section("catalog: root/schema/version");
        BadRaw(Encoding.ASCII.GetBytes("[]"), "catalog_invalid_type", "$", "root array");
        BadRaw(Encoding.ASCII.GetBytes("\"x\""), "catalog_invalid_type", "$", "root string");
        BadRaw(Encoding.ASCII.GetBytes("null"), "catalog_invalid_type", "$", "root null");
        BadRaw(Encoding.ASCII.GetBytes("{}"), "catalog_missing_field", "$.schemaVersion", "empty object");

        LObject d = Fx.BaseCatalog();
        d.Add("styleProfile", new LObject());
        BadDoc(d, "catalog_unknown_field", "$.styleProfile", "unknown styleProfile");
        d = Fx.BaseCatalog();
        d.Add("tiles", new LArray());
        BadDoc(d, "catalog_unknown_field", "$.tiles", "unknown tiles");

        foreach ((LJson bad, string code) in new (LJson, string)[]
                 {
                     (LNumber.FromLong(3), "catalog_invalid_schema_version"),
                     (LNumber.FromLong(1), "catalog_invalid_schema_version"),
                     (LNumber.FromRaw("1000000000000000000000000000000", true), "catalog_invalid_schema_version"),
                     (LNumber.FromRaw("2.0", false), "catalog_invalid_type"),
                     (LBool.True, "catalog_invalid_type"),
                     (new LString("2"), "catalog_invalid_type"),
                     (LNull.Instance, "catalog_invalid_type"),
                 })
        {
            d = Fx.BaseCatalog();
            d.Add("schemaVersion", bad);
            BadDoc(d, code, "$.schemaVersion", "bad schemaVersion " + bad.ToJsonString());
        }

        foreach (string badLabel in new[] { "", "-abc", "_abc", "a b", new string('x', 33), "版本", "abc\n" })
        {
            d = Fx.BaseCatalog();
            d.Add("catalogVersion", badLabel);
            BadDoc(d, "catalog_invalid_version", "$.catalogVersion", "bad catalogVersion label");
        }
        foreach (string goodLabel in new[] { "a", "0", "A.b-c_0", new string('x', 32), "2026.12.26.2" })
        {
            d = Fx.BaseCatalog();
            d.Add("catalogVersion", goodLabel);
            Check.Eq(LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(d)).CatalogVersion, goodLabel, "good catalogVersion " + goodLabel);
        }
        d = Fx.BaseCatalog();
        d.Add("catalogVersion", 5);
        BadDoc(d, "catalog_invalid_type", "$.catalogVersion", "catalogVersion number");

        string escaped = Encoding.UTF8.GetString(Fx.CatalogBytes()).Replace("\"2026.12.26.2\"", "\"\\u0032026.12.26.2\"", StringComparison.Ordinal);
        Check.Eq(LegacyCatalogLoader.LoadBytes(Encoding.UTF8.GetBytes(escaped)).CatalogVersion, "2026.12.26.2", "unicode escape decoded in label");
    }

    private static void Primitives()
    {
        Check.Section("catalog: primitives/kernels/lengths");
        LObject d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["icon.lead"], "icon.lead").Add("kernel", "toggle");
        BadDoc(d, "catalog_unknown_kernel", "$.primitives['icon.lead'].kernel", "unknown kernel");
        d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["icon.lead"], "icon.lead").Remove("kernel");
        BadDoc(d, "catalog_missing_field", "$.primitives['icon.lead'].kernel", "missing kernel");
        d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["icon.lead"], "icon.lead").Add("kernel", 7);
        BadDoc(d, "catalog_invalid_type", "$.primitives['icon.lead'].kernel", "kernel not string");
        d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["icon.lead"], "icon.lead").Add("props", new LObject().Add("glyph", "x"));
        BadDoc(d, "catalog_unknown_field", "$.primitives['icon.lead'].props", "primitive extra field");
        d = Fx.BaseCatalog();
        Prims(d).Add("text.detail", "text.detail");
        BadDoc(d, "catalog_invalid_type", "$.primitives['text.detail']", "primitive desc not object");

        foreach (string pid in new[] { "icon.lead", "text.detail", "button.icon" })
        {
            d = Fx.BaseCatalog();
            J.AsObj(Prims(d)[pid], pid).Add("length", LenCfg("fill", 96, 480, true));
            BadDoc(d, "catalog_invalid_length", $"$.primitives['{pid}'].length", "non-slider length " + pid);
        }
        d = Fx.BaseCatalog();
        J.AsObj(Prims(d)["slider.main"], "slider.main").Add("length", new LArray());
        BadDoc(d, "catalog_invalid_type", "$.primitives['slider.main'].length", "slider length array");

        void BadLen(LJson cfg, string code, string suffix, string name)
        {
            string path = "$.primitives['slider.main'].length" + suffix;
            BadDoc(CatWithLength(cfg), code, path, name);
        }

        BadLen(LenCfg("fill", 95, 480, true), "catalog_invalid_length", "", "min < 96");
        BadLen(LenCfg("fill", 96, 481, true), "catalog_invalid_length", "", "max > 480");
        BadLen(LenCfg("fill", 200, 100, true), "catalog_invalid_length", "", "min > max");
        BadLen(new LObject().Add("default", "fill").Add("min", 96).Add("max", 480).Add("allowFixed", false).Add("extra", 1), "catalog_unknown_field", ".extra", "length unknown field");
        BadLen(LenCfg("120", 96, 480, false), "catalog_invalid_length", ".default", "fixed default without allowFixed");
        BadLen(LenCfg("500", 96, 480, true), "catalog_invalid_length", ".default", "default above max");
        BadLen(LenCfg("50", 96, 480, true), "catalog_invalid_length", ".default", "default below min");
        BadLen(LenCfg("auto", 96, 480, true), "catalog_invalid_length", ".default", "default auto");
        BadLen(new LObject().Add("default", true).Add("min", 96).Add("max", 480).Add("allowFixed", true), "catalog_invalid_type", ".default", "default bool");
        BadLen(new LObject().Add("default", LNumber.FromRaw("120.0", false)).Add("min", 96).Add("max", 480).Add("allowFixed", true), "catalog_invalid_type", ".default", "default float");
        BadLen(new LObject().Add("default", "fill").Add("min", "96").Add("max", 480).Add("allowFixed", true), "catalog_invalid_type", ".min", "min string");
        BadLen(new LObject().Add("default", "fill").Add("min", 96).Add("max", 480).Add("allowFixed", 1), "catalog_invalid_type", ".allowFixed", "allowFixed int");
        BadLen(new LObject().Add("default", "fill").Add("min", 96).Add("allowFixed", true), "catalog_missing_field", ".max", "length missing max");
        BadLen(new LObject().Add("default", "fill").Add("min", 96).Add("max", 480), "catalog_missing_field", ".allowFixed", "length missing allowFixed");

        foreach (string bad in new[] { "Icon.lead", "icon", "icon.", ".icon", "icon.lead.extra", "icon..lead", "icon.LEAD", "_a.b", "1a.b", "a.b c" })
        {
            d = Fx.BaseCatalog();
            Prims(d).Add(bad, new LObject().Add("kernel", "icon"));
            BadDoc(d, "catalog_invalid_id", "$.primitives", "bad primitive id " + bad);
        }
        d = Fx.BaseCatalog();
        for (int i = 0; i < 124; i++)
            Prims(d).Add($"p{i}.k{i}", new LObject().Add("kernel", "icon"));
        Check.Eq(Prims(LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(d)).ToDocument()).Count, 128, "128 primitives accepted");
        Prims(d).Add("p124.k124", new LObject().Add("kernel", "icon"));
        BadDoc(d, "catalog_limit_exceeded", "$.primitives", "129 primitives rejected");
        d = Fx.BaseCatalog();
        d.Add("primitives", new LArray());
        BadDoc(d, "catalog_invalid_type", "$.primitives", "primitives array");
    }

    private static void FixedTemplates()
    {
        Check.Section("catalog: templates/fixed/flex strict validation");
        foreach (string bad in new[] { "Flex-left", "flex_left", "flex.left", "1flex", new string('f', 33), "" })
        {
            LObject badIdDoc = Fx.BaseCatalog();
            Tpls(badIdDoc).Add(bad, J.AsObj(Tpls(Fx.BaseCatalog())["flex-left"], "flex").DeepClone());
            BadDoc(badIdDoc, "catalog_invalid_id", "$.templates", "bad template id " + bad);
        }
        LObject d64 = Fx.BaseCatalog();
        for (int i = 0; i < 62; i++)
            Tpls(d64).Add($"extra-{i}", J.AsObj(Tpls(Fx.BaseCatalog())["flex-left"], "flex").DeepClone());
        Check.Eq(Tpls(LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(d64)).ToDocument()).Count, 64, "64 templates accepted");
        Tpls(d64).Add("extra-62", J.AsObj(Tpls(Fx.BaseCatalog())["flex-left"], "flex").DeepClone());
        BadDoc(d64, "catalog_limit_exceeded", "$.templates", "65 templates rejected");

        LObject d = Fx.BaseCatalog();
        Tpls(d).Add("x", new LArray());
        BadDoc(d, "catalog_invalid_type", "$.templates.x", "template desc array");
        d = Fx.BaseCatalog();
        J.AsObj(Tpls(d)["flex-left"], "flex").Remove("kind");
        BadDoc(d, "catalog_missing_field", "$.templates['flex-left'].kind", "template missing kind");
        d = Fx.BaseCatalog();
        J.AsObj(Tpls(d)["flex-left"], "flex").Add("kind", 5);
        BadDoc(d, "catalog_invalid_type", "$.templates['flex-left'].kind", "template kind number");
        d = Fx.BaseCatalog();
        J.AsObj(Tpls(d)["flex-left"], "flex").Add("kind", "grid");
        BadDoc(d, "catalog_invalid_kind", "$.templates['flex-left'].kind", "template kind grid");
        d = Fx.BaseCatalog();
        J.AsObj(Tpls(d)["flex-left"], "flex").Add("row", new LArray());
        BadDoc(d, "catalog_unknown_field", "$.templates['flex-left'].row", "flex with row field");

        const string fixedBase = "$.templates['inline-slider'].row";
        void FixedBad(Action<LObject> mutate, string code, string? path, string name)
        {
            LObject dd = Fx.BaseCatalog();
            mutate(J.AsObj(Tpls(dd)["inline-slider"], "inline-slider"));
            BadDoc(dd, code, path, name);
        }

        FixedBad(t => { t.Add("row", new LArray()); }, "catalog_invalid_limits", fixedBase, "empty fixed row");
        FixedBad(
            t =>
            {
                var row = new LArray();
                for (int i = 0; i < 5; i++)
                    row.Add(new LObject().Add("slot", $"s{i}").Add("primitive", "icon.lead").Add("required", false));
                t.Add("row", row);
            },
            "catalog_limit_exceeded",
            fixedBase,
            "five fixed slots");
        FixedBad(t => t.Add("row", "nope"), "catalog_invalid_type", fixedBase, "fixed row string");
        FixedBad(t => t.Add("style", new LObject()), "catalog_unknown_field", "$.templates['inline-slider'].style", "fixed extra style");
        FixedBad(t => t.Remove("row"), "catalog_missing_field", "$.templates['inline-slider'].row", "fixed missing row");
        FixedBad(t => J.AsArr(t["row"], "row").Add("x"), "catalog_invalid_type", fixedBase + "[3]", "fixed slot string");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Remove("required"), "catalog_missing_field", fixedBase + "[0].required", "slot missing required");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("required", "yes"), "catalog_invalid_type", fixedBase + "[0].required", "slot required string");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("width", 100), "catalog_unknown_field", fixedBase + "[0].width", "slot unknown width");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("slot", "Lead"), "catalog_invalid_id", fixedBase + "[0].slot", "slot bad id Lead");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("slot", "a_b"), "catalog_invalid_id", fixedBase + "[0].slot", "slot bad id a_b");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("slot", "lead"), "catalog_duplicate_entry", fixedBase + "[1].slot", "duplicate fixed slot");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("primitive", "ghost.preset"), "catalog_unknown_primitive", fixedBase + "[0].primitive", "slot ghost primitive");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("primitive", 7), "catalog_invalid_type", fixedBase + "[0].primitive", "slot primitive number");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[0], "slot").Add("length", "fill"), "catalog_invalid_length", fixedBase + "[0].length", "non-slider pin");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("length", "auto"), "catalog_invalid_length", fixedBase + "[1].length", "bad slider pin auto");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("length", 50), "catalog_invalid_length", fixedBase + "[1].length", "slider pin 50");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("length", 500), "catalog_invalid_length", fixedBase + "[1].length", "slider pin 500");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("length", true), "catalog_invalid_length", fixedBase + "[1].length", "slider pin bool");
        FixedBad(t => J.AsObj(J.AsArr(t["row"], "row")[1], "slot").Add("length", LNull.Instance), "catalog_invalid_length", fixedBase + "[1].length", "slider pin null");

        foreach (LJson pin in new LJson[] { LNumber.FromLong(120), LNumber.FromLong(96), LNumber.FromLong(480), new LString("fill") })
        {
            LObject dd = Fx.BaseCatalog();
            J.AsObj(J.AsArr(J.AsObj(Tpls(dd)["inline-slider"], "inline-slider")["row"], "row")[1], "slot").Add("length", pin);
            LegacyCatalogSnapshot s = LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(dd));
            Check.JsonEq(
                J.AsObj(J.AsArr(J.AsObj(Tpls(s.ToDocument())["inline-slider"], "inline-slider")["row"], "row")[1], "slot")["length"],
                pin,
                "slider pin accepted " + pin.ToJsonString());
        }
        LObject noFixed = Fx.BaseCatalog();
        J.AsObj(Prims(noFixed)["slider.main"], "slider.main").Add("length", LenCfg("fill", 96, 480, false));
        J.AsObj(J.AsArr(J.AsObj(Tpls(noFixed)["inline-slider"], "inline-slider")["row"], "row")[1], "slot").Add("length", 120);
        BadDoc(noFixed, "catalog_invalid_length", fixedBase + "[1].length", "allowFixed false forbids pin 120");
        J.AsObj(J.AsArr(J.AsObj(Tpls(noFixed)["inline-slider"], "inline-slider")["row"], "row")[1], "slot").Add("length", "fill");
        Check.Eq(LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(noFixed)).CatalogVersion, "2026.12.26.2", "allowFixed false accepts fill pin");

        // Flex strict validation.
        const string flexBase = "$.templates['flex-left']";
        void FlexBad(Action<LObject> mutate, string code, string? path, string name)
        {
            LObject dd = Fx.BaseCatalog();
            mutate(J.AsObj(Tpls(dd)["flex-left"], "flex-left"));
            BadDoc(dd, code, path, name);
        }

        FlexBad(t => t.Add("allowed", new LArray()), "catalog_invalid_limits", flexBase + ".allowed", "empty allowed");
        FlexBad(t => t.Add("allowed", "icon.lead"), "catalog_invalid_type", flexBase + ".allowed", "allowed string");
        FlexBad(t => t.Add("allowed", new LArray().Add("icon.lead").Add(5)), "catalog_invalid_type", flexBase + ".allowed[1]", "allowed entry number");
        FlexBad(t => t.Add("allowed", new LArray().Add("icon.lead").Add("ghost.preset")), "catalog_unknown_primitive", flexBase + ".allowed[1]", "allowed ghost preset");
        FlexBad(t => t.Add("allowed", new LArray().Add("icon.lead").Add("icon.lead")), "catalog_duplicate_entry", flexBase + ".allowed[1]", "allowed duplicate");
        FlexBad(
            t =>
            {
                var arr = new LArray();
                for (int i = 0; i < 129; i++)
                    arr.Add($"p{i}.k{i}");
                t.Add("allowed", arr);
            },
            "catalog_limit_exceeded",
            flexBase + ".allowed",
            "allowed >128");
        FlexBad(t => t.Remove("allowed"), "catalog_missing_field", flexBase + ".allowed", "missing allowed");
        FlexBad(t => t.Add("style", new LObject()), "catalog_unknown_field", flexBase + ".style", "flex style unknown");
        FlexBad(t => t.Add("limits", new LArray()), "catalog_invalid_type", flexBase + ".limits", "limits array");
        FlexBad(t => J.AsObj(t["limits"], "limits").Remove("maxItems"), "catalog_missing_field", flexBase + ".limits.maxItems", "limits missing maxItems");
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("gap", 4), "catalog_unknown_field", flexBase + ".limits.gap", "limits unknown gap");
        foreach (string key in new[] { "minItems", "maxItems", "maxSlider", "maxButtons" })
        {
            foreach (LJson badVal in new LJson[] { new LString("1"), LBool.True, LNumber.FromRaw("1.0", false), LNull.Instance })
            {
                FlexBad(
                    t => J.AsObj(t["limits"], "limits").Add(key, badVal),
                    "catalog_invalid_type",
                    flexBase + ".limits." + key,
                    $"limits {key} bad type");
            }
        }
        foreach ((string key, long badVal) in new (string, long)[]
                 {
                     ("minItems", 0), ("minItems", -1), ("maxItems", 5), ("maxItems", 0),
                 })
        {
            FlexBad(t => J.AsObj(t["limits"], "limits").Add(key, badVal), "catalog_invalid_limits", flexBase + ".limits", $"limit over {key}={badVal}");
        }
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("minItems", 3).Add("maxItems", 2), "catalog_invalid_limits", flexBase + ".limits", "minItems > maxItems");
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("maxSlider", 2), "catalog_invalid_limits", flexBase + ".limits", "maxSlider 2");
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("maxSlider", -1), "catalog_invalid_limits", flexBase + ".limits", "maxSlider -1");
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("maxButtons", 3), "catalog_invalid_limits", flexBase + ".limits", "maxButtons 3");
        FlexBad(t => J.AsObj(t["limits"], "limits").Add("maxButtons", -1), "catalog_invalid_limits", flexBase + ".limits", "maxButtons -1");
        FlexBad(
            t => J.AsObj(t["limits"], "limits").Add("maxItems", 1).Add("maxSlider", 1).Add("maxButtons", 1),
            "catalog_invalid_limits",
            flexBase + ".limits",
            "maxSlider+maxButtons > maxItems");
        FlexBad(
            t => t.Add("allowed", new LArray().Add("icon.lead").Add("text.detail")),
            "catalog_invalid_limits",
            flexBase + ".limits",
            "maxSlider>0 without slider preset");
        LObject flexZero = Fx.BaseCatalog();
        J.AsObj(Tpls(flexZero)["flex-left"], "flex-left").Add("allowed", new LArray().Add("icon.lead").Add("text.detail"));
        J.AsObj(J.AsObj(Tpls(flexZero)["flex-left"], "flex-left")["limits"], "limits").Add("maxSlider", 0).Add("maxButtons", 0);
        LegacyCatalogSnapshot sz = LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(flexZero));
        Check.JsonEq(
            J.AsObj(J.AsObj(Tpls(sz.ToDocument())["flex-left"], "flex-left")["limits"], "limits"),
            new LObject().Add("minItems", 1).Add("maxItems", 4).Add("maxSlider", 0).Add("maxButtons", 0),
            "flex zero capabilities normalized");
        LObject flexButtons = Fx.BaseCatalog();
        J.AsObj(Tpls(flexButtons)["flex-left"], "flex-left").Add("allowed", new LArray().Add("button.icon"));
        J.AsObj(J.AsObj(Tpls(flexButtons)["flex-left"], "flex-left")["limits"], "limits")
            .Add("maxSlider", 0).Add("maxButtons", 2).Add("maxItems", 2).Add("minItems", 1);
        Check.Eq(
            J.L(J.AsObj(J.AsObj(Tpls(LegacyCatalogLoader.LoadBytes(Fx.CatalogBytes(flexButtons)).ToDocument())["flex-left"], "flex-left")["limits"], "limits")["maxButtons"]!),
            2L,
            "flex button-only accepted");
    }

    private static void FlexTemplates()
    {
        // Kept as a separate hook for readability; assertions live in FixedTemplates above.
        _ = nameof(FlexTemplates);
    }
}
