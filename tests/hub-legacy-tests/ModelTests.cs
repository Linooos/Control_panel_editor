using WinControlBar.Hub.Core.Legacy;

namespace HubLegacyTests;

internal static class ModelTests
{
    private static LArray Arr(params LObject[] items)
    {
        var arr = new LArray();
        foreach (LObject item in items)
            arr.Add(item);
        return arr;
    }

    private static LObject RowWithSlider(LObject slider) => Fx.FixedRow("fan", new LArray().Add(slider));

    private static LObject RowWithProps(Action<LObject> mutate)
    {
        LObject item = Fx.Slider();
        mutate(J.AsObj(item["props"], "props"));
        return RowWithSlider(item);
    }

    private static LObject ReplaceProp(string key, LJson value)
    {
        LObject item = Fx.Slider();
        J.AsObj(item["props"], "props").Add(key, value);
        return RowWithSlider(item);
    }

    private static LObject RemoveProp(string key)
    {
        LObject item = Fx.Slider();
        J.AsObj(item["props"], "props").Remove(key);
        return RowWithSlider(item);
    }

    public static void Run()
    {
        FixedAndFlexNormalization();
        RowAndItemRejections();
        PropsRejections();
        TilesValidation();
        ManifestAtomicity();
    }

    private static void FixedAndFlexNormalization()
    {
        Check.Section("model: fixed/flex normalization");
        using var env = new Env();
        LObject s = Fx.Slider(20, 100, 5, 57.56, includeLabel: false, includeUnit: false);
        LObject row = Fx.FixedRow("fan", new LArray().Add(Fx.Detail("57.56%")).Add(s).Add(Fx.Icon()));
        Resp r = env.Publish("local.fan", Fx.Manifest(new LArray().Add(row), title: "Fan", order: 3));
        Check.RespOk(r, 201, "publish fixed");
        Check.Eq(J.L(r.Body["revision"]!), 1L, "publish revision");
        Check.Eq(J.L(r.Body["layoutRevision"]!), 1L, "publish layoutRevision");
        Check.Eq(J.L(r.Body["leaseEpoch"]!), 1L, "publish leaseEpoch");
        Check.Eq(J.L(r.Body["stateRev"]!), 0L, "publish stateRev");
        Check.Eq(J.D(r.Body["leaseTtlSec"]!), 30.0, "publish leaseTtlSec");
        Check.ArrStr(J.AsArr(r.Body["acceptedRows"], "rows"), ["fan"], "publish acceptedRows");
        Check.ArrStr(J.AsArr(r.Body["acceptedTiles"], "tiles"), [], "publish acceptedTiles");
        Check.False(r.Body.ContainsKey("noop"), "publish no noop");

        LObject snap = env.DebugSnapshot();
        Check.Keys(snap, ["proto", "schemaVersion", "catalogVersion", "catalogHash", "hubInstanceId", "seq", "connected", "rows", "tiles"], "snapshot keys");
        Check.Eq(J.L(snap["proto"]!), 2L, "snapshot proto");
        Check.Eq(J.L(snap["schemaVersion"]!), 2L, "snapshot schemaVersion");
        Check.Eq(J.B(snap["connected"]!), true, "snapshot connected");
        Check.Eq(J.S(snap["catalogVersion"]!), env.Runtime.CatalogVersion!, "snapshot catalogVersion");
        Check.Eq(J.S(snap["catalogHash"]!), env.CatalogHash, "snapshot catalogHash");
        Check.Eq(J.S(snap["hubInstanceId"]!), env.HubId, "snapshot hubInstanceId");
        Check.Eq(J.L(snap["seq"]!), 1L, "snapshot seq 1");
        Check.Eq(J.AsArr(snap["rows"], "rows").Count, 1, "snapshot row count");

        LObject pubRow = Fx.SnapRow(snap, "fan");
        Check.Keys(pubRow, ["provider", "title", "order", "online", "id", "template", "items", "layoutRev", "leaseEpoch"], "public row keys");
        Check.Eq(J.S(pubRow["provider"]!), "local.fan", "row provider");
        Check.Eq(J.S(pubRow["title"]!), "Fan", "row title");
        Check.Eq(J.L(pubRow["order"]!), 3L, "row order");
        Check.Eq(J.B(pubRow["online"]!), true, "row online");
        Check.Eq(J.S(pubRow["template"]!), "inline-slider", "row template");
        Check.Eq(J.L(pubRow["layoutRev"]!), 1L, "row layoutRev");
        Check.Eq(J.L(pubRow["leaseEpoch"]!), 1L, "row leaseEpoch");

        LArray items = J.AsArr(pubRow["items"], "items");
        string[] slots = items.Items.Select(it => J.S(J.AsObj(it, "item")["slot"]!)).ToArray();
        Check.Eq(string.Join(",", slots), "lead,main,detail", "fixed slot order");
        LObject icon = J.AsObj(items[0], "icon");
        Check.JsonEq(icon, new LObject().Add("slot", "lead").Add("primitive", "icon.lead").Add("kernel", "icon").Add("props", new LObject().Add("glyph", Fx.GlyphIcon)), "icon item normalized");
        LObject sliderItem = J.AsObj(items[1], "main");
        Check.Keys(sliderItem, ["slot", "primitive", "kernel", "length", "props", "state"], "slider item keys");
        Check.Eq(J.S(sliderItem["kernel"]!), "slider", "slider kernel");
        Check.Eq(J.S(sliderItem["length"]!), "fill", "slider length");
        Check.JsonEq(J.AsObj(sliderItem["props"], "props"), new LObject().Add("label", "fan").Add("min", 20).Add("max", 100).Add("step", 5).Add("value", 60).Add("unit", ""), "slider props normalized");
        Check.JsonEq(J.AsObj(sliderItem["state"], "state"), new LObject().Add("value", 60).Add("enabled", true), "slider state normalized");
        LObject detail = J.AsObj(items[2], "detail");
        Check.JsonEq(detail, new LObject().Add("slot", "detail").Add("primitive", "text.detail").Add("kernel", "text.detail").Add("props", new LObject().Add("text", "57.56%")).Add("state", new LObject().Add("text", "57.56%")), "detail normalized");

        // Optional slots may be omitted; required main missing is rejected.
        Resp solo = env.Publish("local.only", Fx.Manifest(new LArray().Add(Fx.FixedRow("solo", new LArray().Add(Fx.Slider(0, 10, 1, 7, "Solo", ""))))));
        Check.RespOk(solo, 201, "publish solo slider");
        LObject soloSnap = J.AsObj(env.Debug().Body["snapshot"]!, "snapshot");
        LObject soloRow = Fx.SnapRow(soloSnap, "solo");
        Check.Eq(J.AsArr(soloRow["items"], "items").Count, 1, "solo only main item");
        Check.JsonEq(J.AsObj(Fx.SnapItem(soloSnap, "solo", "main")["props"], "props"), new LObject().Add("label", "Solo").Add("min", 0).Add("max", 10).Add("step", 1).Add("value", 7).Add("unit", ""), "solo props");
        Check.RespErr(env.Publish("local.bad", Fx.Manifest(new LArray().Add(Fx.FixedRow("bad", new LArray().Add(Fx.Icon()).Add(Fx.Detail("x")))))), 422, "missing_slot", "missing required main");

        // Flex rows preserve provider item order and resolve lengths.
        var flexItems = new LArray()
            .Add(Fx.Button("go", Fx.GlyphButton, ""))
            .Add(Fx.Icon(slot: "kind"))
            .Add(Fx.Slider(0, 10, 1, 3, "Level", "", "level", includeLength: true, length: 180))
            .Add(Fx.Button("back", Fx.GlyphReset, "Back"));
        Resp fr = env.Publish("local.flex", Fx.Manifest(new LArray().Add(Fx.FlexRow("ctl", flexItems))));
        Check.RespOk(fr, 201, "publish flex");
        LObject fsnap = J.AsObj(env.Debug().Body["snapshot"]!, "snapshot");
        LObject frow = Fx.SnapRow(fsnap, "ctl");
        string[] flexSlots = J.AsArr(frow["items"], "items").Items.Select(it => J.S(J.AsObj(it, "it")["slot"]!)).ToArray();
        Check.Eq(string.Join(",", flexSlots), "go,kind,level,back", "flex order preserved");
        Check.JsonEq(J.AsObj(J.AsArr(frow["items"], "items")[0], "go"), new LObject().Add("slot", "go").Add("primitive", "button.icon").Add("kernel", "button.icon").Add("props", new LObject().Add("glyph", Fx.GlyphButton).Add("label", "")).Add("state", new LObject().Add("enabled", true)), "flex button empty label");
        Check.Eq(J.L(J.AsObj(J.AsArr(frow["items"], "items")[2], "level")["length"]!), 180L, "flex explicit length 180");

        Resp fr2 = env.Publish("local.flex2", Fx.Manifest(new LArray().Add(Fx.FlexRow("solo", new LArray().Add(Fx.Slider())))));
        Check.RespOk(fr2, 201, "publish flex default length");
        LObject fs2 = J.AsObj(env.Debug().Body["snapshot"]!, "snapshot");
        Check.Eq(J.S(Fx.SnapItem(fs2, "solo", "main")["length"]!), "fill", "flex default length fill");

        // flex-fill shares flex allowed/limits; frame/justify stay template-owned
        // and never enter the provider blueprint or public snapshot row.
        var fillItems = new LArray()
            .Add(Fx.Icon(slot: "lead"))
            .Add(Fx.Slider(0, 10, 1, 3, "Level", "", "level", includeLength: true, length: 150))
            .Add(Fx.Detail("idle", "status"))
            .Add(Fx.Button("ack", Fx.GlyphButton, "Ack"));
        Resp ffr = env.Publish(
            "local.fill",
            Fx.Manifest(new LArray().Add(Fx.FlexRow("spread", fillItems, "flex-fill"))));
        Check.RespOk(ffr, 201, "publish flex-fill");
        LObject ffsnap = J.AsObj(env.Debug().Body["snapshot"]!, "snapshot");
        LObject ffrow = Fx.SnapRow(ffsnap, "spread");
        Check.Keys(
            ffrow,
            ["provider", "title", "order", "online", "id", "template", "items", "layoutRev", "leaseEpoch"],
            "flex-fill row keys exclude frame/height/justify");
        Check.Eq(J.S(ffrow["template"]!), "flex-fill", "flex-fill template preserved");
        string[] fillSlots = J.AsArr(ffrow["items"], "items").Items
            .Select(it => J.S(J.AsObj(it, "it")["slot"]!)).ToArray();
        Check.Eq(string.Join(",", fillSlots), "lead,level,status,ack", "flex-fill order preserved");
        Check.Eq(J.L(Fx.SnapItem(ffsnap, "spread", "level")["length"]!), 150L, "flex-fill fixed slider length");
        Check.False(ffrow.ToJsonString().Contains("heightDip", StringComparison.Ordinal),
            "flex-fill snapshot row has no heightDip");
        Check.False(ffrow.ToJsonString().Contains("justify", StringComparison.Ordinal),
            "flex-fill snapshot row has no justify");

        // Flex bounds and validations.
        BadRows(
            env,
            new LArray().Add(
                Fx.FlexRow(
                    "x",
                    new LArray()
                        .Add(Fx.Icon(slot: "s0"))
                        .Add(Fx.Icon(slot: "s1"))
                        .Add(Fx.Icon(slot: "s2"))
                        .Add(Fx.Icon(slot: "s3"))
                        .Add(Fx.Icon(slot: "s4")))),
            "item_limit",
            "flex 5 items");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray())), "item_limit", "flex 0 items");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider(slot: "a")).Add(Fx.Slider(slot: "b")))), "slider_limit", "flex 2 sliders");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Button("a")).Add(Fx.Button("b")).Add(Fx.Button("c")))), "button_limit", "flex 3 buttons");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Button("a")).Add(Fx.Icon(slot: "a")))), "duplicate_slot", "flex duplicate slot");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Icon(slot: "Lead")))), "invalid_slot", "flex slot Lead");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Icon(slot: "a_b")))), "invalid_slot", "flex slot a_b");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Icon(primitive: "ghost.preset")))), "unknown_primitive", "flex ghost primitive");
        BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Icon(primitive: "5")))), "unknown_primitive", "flex primitive numeric string");

        int lenOkIndex = 0;
        foreach (LJson good in new LJson[] { LNumber.FromLong(96), LNumber.FromLong(480), new LString("fill") })
        {
            Resp ok = env.Publish($"local.lenok{lenOkIndex}", Fx.Manifest(new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider(includeLength: true, length: good))))));
            Check.RespOk(ok, 201, "flex length ok " + good.ToJsonString());
            lenOkIndex++;
        }
        foreach (LJson bad in new LJson[]
                 {
                     LNumber.FromLong(95), LNumber.FromLong(481), LNumber.FromLong(50), new LString("auto"),
                     new LString("480"), LBool.True, LBool.False, LNull.Instance, LNumber.FromRaw("120.5", false),
                     new LArray(), new LObject(),
                 })
        {
            BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider(includeLength: true, length: bad)))), "invalid_length", "flex length bad " + bad.ToJsonString());
        }
        foreach (LObject item in new[] { Fx.Icon(slot: "i"), Fx.Detail("x", "d"), Fx.Button("b") })
        {
            item.Add("length", "fill");
            BadRows(env, new LArray().Add(Fx.FlexRow("x", new LArray().Add(item))), "length_not_supported", "non-slider length rejected");
        }

        // Narrowed catalog: allowed whitelist and fixed-length policy.
        LObject narrowedDoc = Fx.BaseCatalog();
        J.AsObj(J.AsObj(narrowedDoc["templates"]!, "t")["flex-left"]!, "flex")
            .Add("allowed", new LArray().Add("slider.main").Add("button.icon").Add("text.detail"));
        using var narrowed = new Env(catalogDoc: narrowedDoc);
        Check.RespErr(narrowed.Publish("local.narrow", Fx.Manifest(new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Icon()))))), 422, "primitive_not_allowed", "narrowed disallows icon");
        Check.RespOk(narrowed.Publish("local.narrow", Fx.Manifest(new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider()).Add(Fx.Button("a")))))), 201, "narrowed allows slider+button");

        LObject noFixedDoc = Fx.BaseCatalog();
        J.AsObj(J.AsObj(noFixedDoc["primitives"]!, "p")["slider.main"]!, "slider")
            .Add("length", new LObject().Add("default", "fill").Add("min", 120).Add("max", 200).Add("allowFixed", false));
        using var noFixed = new Env(catalogDoc: noFixedDoc);
        Check.RespOk(noFixed.Publish("local.nofixed", Fx.Manifest(new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider()))))), 201, "no-fixed default accepted");
        Check.RespErr(noFixed.Publish("local.nofixed", Fx.Manifest(new LArray().Add(Fx.FlexRow("y", new LArray().Add(Fx.Slider(includeLength: true, length: 150))))), "procA", 1), 422, "invalid_length", "no-fixed rejects 150");

        LObject fixedDefaultDoc = Fx.BaseCatalog();
        J.AsObj(J.AsObj(fixedDefaultDoc["primitives"]!, "p")["slider.main"]!, "slider")
            .Add("length", new LObject().Add("default", 120).Add("min", 100).Add("max", 200).Add("allowFixed", true));
        using var fixedDefault = new Env(catalogDoc: fixedDefaultDoc);
        Check.RespOk(fixedDefault.Publish("local.fixeddefault", Fx.Manifest(new LArray().Add(Fx.FlexRow("x", new LArray().Add(Fx.Slider()))))), 201, "fixed default accepted");
        LObject fdSnap = J.AsObj(fixedDefault.Debug().Body["snapshot"]!, "snapshot");
        Check.Eq(J.L(Fx.SnapItem(fdSnap, "x", "main")["length"]!), 120L, "fixed default applied");
    }

    private static void BadRows(Env env, LJson rows, string code, string name, string pid = "local.bad")
    {
        Resp r = env.Publish(pid, new LObject().Add("title", "Bad").Add("order", 10).Add("rows", rows));
        Check.RespErr(r, 422, code, name);
    }

    private static void RowAndItemRejections()
    {
        Check.Section("model: row/item rejections");
        using var env = new Env();
        BadRows(env, LNull.Instance, "invalid_rows", "rows null");
        BadRows(env, new LObject(), "invalid_rows", "rows object");
        BadRows(env, new LArray().Add("x"), "invalid_row", "row string");
        var seventeen = new LArray();
        for (int i = 0; i < 17; i++)
            seventeen.Add(Fx.FixedRow($"r{i}"));
        BadRows(env, seventeen, "row_limit", "17 rows");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan")).Add(Fx.FixedRow("fan")), "duplicate_row_id", "duplicate row id");
        foreach (LJson badId in new LJson[] { new LString("Fan"), new LString(""), new LString("a b"), new LString("_x"), new LString(new string('a', 49)), LNumber.FromLong(5) })
        {
            LObject row = Fx.FixedRow("fan");
            row.Add("id", badId);
            BadRows(env, new LArray().Add(row), "invalid_row_id", "bad row id " + badId.ToJsonString());
        }
        LObject withStyle = Fx.FixedRow("fan");
        withStyle.Add("style", new LObject());
        BadRows(env, new LArray().Add(withStyle), "unknown_row_field", "row extra style");
        foreach (string key in new[] { "id", "template", "items" })
        {
            LObject row = Fx.FixedRow("fan");
            row.Remove(key);
            BadRows(env, new LArray().Add(row), "missing_field", "row missing " + key);
        }
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", template: "grid-row")), "unknown_template", "unknown template");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", template: "5")), "unknown_template", "template numeric string");
        var badItems = Fx.FixedRow("fan");
        badItems.Add("items", "x");
        BadRows(env, new LArray().Add(badItems), "invalid_items", "items string");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(Fx.Slider()).Add(Fx.Button()))), "unknown_slot", "fixed unknown slot");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(Fx.Slider()).Add(Fx.Slider(slot: "main", value: 50)))), "duplicate_slot", "fixed duplicate slot");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Detail("x", slot: "lead")).Add(Fx.Slider()))), "primitive_mismatch", "fixed primitive mismatch");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add("not-an-object"))), "invalid_item", "item string");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon()).Add(new LObject().Add("slot", "main").Add("primitive", "slider.main")))), "missing_field", "item missing props");
        LObject extraItem = Fx.Slider();
        extraItem.Add("style", "x");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(extraItem))), "unknown_item_field", "item extra field");
        foreach (string glyph in new[] { "ab", "", "\u0001", "\u202e" })
        {
            BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Icon(glyph: glyph)).Add(Fx.Slider()))), "invalid_glyph", "bad glyph " + glyph.Length);
        }
        LObject detailNoText = new LObject().Add("slot", "detail").Add("primitive", "text.detail").Add("props", new LObject());
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(detailNoText))), "missing_field", "detail missing text");
        LObject iconPropsArr = Fx.Icon();
        iconPropsArr.Add("props", new LArray());
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(iconPropsArr).Add(Fx.Slider()))), "invalid_props", "icon props array");
        LObject iconExtraProp = Fx.Icon();
        J.AsObj(iconExtraProp["props"], "props").Add("brightness", 2);
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(iconExtraProp).Add(Fx.Slider()))), "unknown_props_field", "icon extra prop");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(includeLength: true, length: 200)))), "length_pinned", "fixed pin fill cannot be overridden");
        Check.RespOk(env.Publish("local.ok", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(includeLength: true, length: "fill")))))), 201, "fixed pin fill equal accepted");
        Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 1, "rejections did not create providers");
    }

    private static void PropsRejections()
    {
        Check.Section("model: props rejections/quantization");
        using var env = new Env();
        BadRows(env, new LArray().Add(RowWithSlider(Fx.Slider(primitive: "icon.lead"))), "primitive_mismatch", "slider primitive mismatch");
        foreach (string field in new[] { "enabled", "detail", "glyph", "visible", "type" })
            BadRows(env, new LArray().Add(ReplaceProp(field, LBool.True)), "unknown_props_field", "slider prop unknown " + field);
        foreach (string key in new[] { "min", "max", "step", "value" })
            BadRows(env, new LArray().Add(RemoveProp(key)), "missing_field", "slider prop missing " + key);
        BadRows(env, new LArray().Add(ReplaceProp("min", LBool.True)), "invalid_number", "min bool");
        BadRows(env, new LArray().Add(ReplaceProp("value", "fast")), "invalid_number", "value string");
        BadRows(env, new LArray().Add(ReplaceProp("value", LNull.Instance)), "invalid_number", "value null");
        BadRows(env, new LArray().Add(ReplaceProp("value", LNumber.FromRaw("1000000000000", true))), "number_out_of_range", "value 1e12");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(min: 100, max: 100)))), "invalid_range", "min == max");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(min: 100, max: 20)))), "invalid_range", "min > max");
        foreach (double step in new[] { 0.0, -1.0, 1000.0, 81.0 })
            BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(min: 20, max: 100, step: step)))), "invalid_step", "bad step " + step);
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider(min: 20, max: 100, step: 7)))), "range_not_step_aligned", "step not aligned");
        BadRows(env, new LArray().Add(ReplaceProp("label", new string('x', 33))), "invalid_label", "label too long");
        BadRows(env, new LArray().Add(ReplaceProp("label", "\u202eFan")), "invalid_label", "label bidi");
        BadRows(env, new LArray().Add(ReplaceProp("label", "")), "invalid_label", "label empty");
        BadRows(env, new LArray().Add(ReplaceProp("unit", "123456789")), "invalid_unit", "unit too long");
        BadRows(env, new LArray().Add(ReplaceProp("unit", "a\u0001b")), "invalid_unit", "unit control");
        LObject nullSlider = Fx.Slider(20, 100, 5, 40, includeLabel: true, label: null, includeUnit: true, unit: null);
        Check.RespOk(env.Publish("local.unitnull", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan", new LArray().Add(nullSlider))))), 201, "label/unit null default");
        LObject nullProps = J.AsObj(Fx.SnapItem(env.DebugSnapshot(), "fan", "main")["props"], "props");
        Check.Eq(J.S(nullProps["unit"]!), "", "unit null -> empty");
        Check.Eq(J.S(nullProps["label"]!), "fan", "label null -> row id");

        // quantization/clamping and decimals.
        (double RawValue, long Expected)[] quantCases =
        {
            (57.56, 60), (57.5, 60), (57.49, 55), (1000.0, 100), (-100.0, 20), (39.996, 40),
        };
        bool firstQuant = true;
        foreach ((double rawValue, long expected) in quantCases)
        {
            LObject item = Fx.Slider(20, 100, 5, rawValue);
            Resp qr = env.Publish("local.q", Fx.Manifest(new LArray().Add(RowWithSlider(item))), "procA", firstQuant ? null : 1);
            Check.RespOk(qr, firstQuant ? 201 : 200, "quantize publish " + rawValue);
            firstQuant = false;
            LObject snap = J.AsObj(env.Debug().Body["snapshot"]!, "snapshot");
            LObject si = Fx.SnapItem(snap, "fan", "main");
            Check.Eq(J.L(J.AsObj(si["state"], "state")["value"]!), expected, "quantized state " + rawValue);
            Check.Eq(J.L(J.AsObj(si["props"], "props")["value"]!), expected, "quantized props " + rawValue);
        }
        LObject decItem = Fx.SliderN(LNumber.FromRaw("33.333", false), LNumber.FromRaw("73.293", false), LNumber.FromRaw("0.333", false), LNumber.FromRaw("50.5", false), "Fan", "%");
        Check.RespOk(env.Publish("local.dec", Fx.Manifest(new LArray().Add(RowWithSlider(decItem)))), 201, "decimal slider publish");
        LObject decProps = J.AsObj(Fx.SnapItem(J.AsObj(env.Debug().Body["snapshot"]!, "snapshot"), "fan", "main")["props"], "props");
        Check.Eq(J.D(decProps["min"]!), 33.333, "decimal min");
        Check.Eq(J.D(decProps["max"]!), 73.293, "decimal max");
        Check.Eq(J.D(decProps["step"]!), 0.333, "decimal step");

        // text.detail and button.icon.
        Check.RespOk(env.Publish("local.txtok", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(Fx.Detail("")))))), 201, "detail empty ok");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(Fx.Detail(new string('x', 65))))), "invalid_text", "detail 65 chars");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(Fx.Detail("a\u0000b")))), "invalid_text", "detail NUL");
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(Fx.Detail("\u202eabc")))), "invalid_text", "detail bidi");
        LObject detailNum = Fx.Detail("x");
        J.AsObj(detailNum["props"], "props").Add("text", 5);
        BadRows(env, new LArray().Add(Fx.FixedRow("fan", new LArray().Add(Fx.Slider()).Add(detailNum))), "invalid_text", "detail number");
        Check.RespOk(env.Publish("local.btnok", Fx.Manifest(new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", label: "")))))), 201, "button empty label ok");
        Check.RespOk(env.Publish("local.btnok", Fx.Manifest(new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", label: new string('x', 32)))))), "procA", 1), 200, "button 32 label ok");
        BadRows(env, new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", label: new string('x', 33))))), "invalid_label", "button 33 label");
        BadRows(env, new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", label: "\u202e")))), "invalid_label", "button bidi");
        BadRows(env, new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", includeLabel: false)))), "missing_field", "button missing label");
        BadRows(env, new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(Fx.Button("go", glyph: "xy")))), "invalid_glyph", "button bad glyph");
        LObject buttonEnabled = Fx.Button("go");
        J.AsObj(buttonEnabled["props"], "props").Add("enabled", true);
        BadRows(env, new LArray().Add(Fx.FlexRow("ctl", new LArray().Add(buttonEnabled))), "unknown_props_field", "button enabled prop");
    }

    private static void TilesValidation()
    {
        Check.Section("model: tiles");
        using var env = new Env();
        var tiles = new LArray()
            .Add(Fx.Tile("sync", "action", Fx.GlyphSync, "Sync"))
            .Add(Fx.Tile("power", "toggle", Fx.GlyphPower, "Power", LBool.False))
            .Add(Fx.Tile("mode", "toggle-split", Fx.GlyphSplit, "Mode", LBool.True));
        Resp r = env.Publish("local.tiles", Fx.Manifest(new LArray(), tiles, "Top", 2));
        Check.RespOk(r, 201, "publish tiles");
        Check.ArrStr(J.AsArr(r.Body["acceptedRows"], "rows"), [], "tiles acceptedRows empty");
        Check.ArrStr(J.AsArr(r.Body["acceptedTiles"], "tiles"), ["mode", "power", "sync"], "acceptedTiles sorted");
        LObject snap = env.DebugSnapshot();
        Check.Eq(J.AsArr(snap["rows"], "rows").Count, 0, "tile-only no rows");
        LArray got = J.AsArr(snap["tiles"], "tiles");
        Check.Eq(string.Join(",", got.Items.Select(t => J.S(J.AsObj(t, "t")["id"]!))), "mode,power,sync", "snapshot tiles sorted");
        LObject mode = J.AsObj(got[0], "mode");
        Check.Keys(mode, ["provider", "providerTitle", "title", "order", "online", "id", "kind", "glyph", "active", "layoutRev", "leaseEpoch"], "toggle tile keys");
        Check.Eq(J.S(mode["providerTitle"]!), "Top", "tile providerTitle");
        Check.Eq(J.L(mode["order"]!), 2L, "tile order");
        Check.Eq(J.B(mode["active"]!), true, "tile active true");
        LObject sync = J.AsObj(got[2], "sync");
        Check.False(sync.ContainsKey("active"), "action tile has no active");

        void TileBad(Action<LObject> mutate, string code, string name, int status = 422)
        {
            LObject t = Fx.Tile("sync", "action", Fx.GlyphSync, "Sync");
            mutate(t);
            Resp bad = env.Publish("local.tbad", Fx.Manifest(new LArray(), new LArray().Add(t)));
            Check.RespErr(bad, status, code, name);
        }

        TileBad(t => t.Add("style", "x"), "unknown_tile_field", "tile extra field");
        TileBad(t => t.Add("enabled", false), "unknown_tile_field", "tile enabled field");
        TileBad(t => t.Add("active", false), "invalid_active", "action tile active");
        TileBad(t => t.Add("kind", "slider"), "unsupported_tile_kind", "tile bad kind");
        TileBad(t => t.Remove("kind"), "missing_field", "tile missing kind");
        TileBad(t => t.Add("id", "Sync"), "invalid_tile_id", "tile id Sync");
        TileBad(t => t.Add("id", "a b"), "invalid_tile_id", "tile id spaces");
        TileBad(t => t.Add("title", ""), "invalid_title", "tile title empty");
        TileBad(t => t.Add("title", new string('x', 33)), "invalid_title", "tile title long");
        TileBad(t => t.Add("title", "\u202eabc"), "invalid_title", "tile title bidi");
        TileBad(t => t.Add("glyph", "ab"), "invalid_glyph", "tile glyph long");
        TileBad(t => t.Add("glyph", "\u0001"), "invalid_glyph", "tile glyph control");
        TileBad(t => t.Remove("glyph"), "missing_field", "tile missing glyph");
        LObject tog = Fx.Tile("power", "toggle");
        tog.Remove("active");
        Check.RespErr(env.Publish("local.tbad", Fx.Manifest(new LArray(), new LArray().Add(tog))), 422, "missing_field", "toggle requiring active");
        foreach (LJson badActive in new LJson[] { new LString("yes"), LNumber.FromLong(1), LNull.Instance })
        {
            LObject t = Fx.Tile("power", "toggle");
            t.Add("active", badActive);
            Check.RespErr(env.Publish("local.tbad", Fx.Manifest(new LArray(), new LArray().Add(t))), 422, "invalid_bool", "toggle active type " + badActive.ToJsonString());
        }
        Check.RespErr(env.Publish("local.tbad", Fx.Manifest(new LArray(), new LArray().Add(Fx.Tile("dup", "action")).Add(Fx.Tile("dup", "action")))), 422, "duplicate_tile_id", "duplicate tile id");
        Check.RespErr(env.Publish("local.tbad", Fx.Manifest(new LArray(), new LArray().Add("x"))), 422, "invalid_tile", "tile string");
        Check.RespErr(env.Publish("local.tbad", new LObject().Add("rows", new LArray()).Add("tiles", new LObject())), 422, "invalid_tiles", "tiles object");
        var five = new LArray();
        for (int i = 0; i < 5; i++)
            five.Add(Fx.Tile($"t{i}", "action"));
        Check.RespErr(env.Publish("local.tbad", Fx.Manifest(new LArray(), five)), 422, "tile_limit", "5 tiles");
    }

    private static void ManifestAtomicity()
    {
        Check.Section("model: manifest atomicity/field rejections");
        using var env = new Env();
        Check.RespOk(env.Publish("local.ok", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan")), title: "OK", order: 1)), 201, "baseline publish");
        LObject beforeSnap = env.DebugSnapshot();
        long beforeSeq = env.Runtime.SnapshotSeq;
        LObject beforeProvider = env.DebugProvider("local.ok");
        LArray goodRows = new LArray().Add(Fx.FixedRow("fan"));

        (LJson body, int status, string code)[] cases =
        {
            (LNull.Instance, 422, "invalid_manifest"),
            (new LObject().Add("rows", goodRows).Add("styleProfile", new LObject()), 422, "unknown_field"),
            (new LObject().Add("rows", goodRows).Add("catalogHash", new string('0', 64)), 422, "unknown_field"),
            (new LObject().Add("rows", goodRows).Add("layout", new LObject()), 422, "unknown_field"),
            (new LObject().Add("rows", goodRows).Add("title", ""), 422, "invalid_title"),
            (new LObject().Add("rows", goodRows).Add("title", new string('x', 33)), 422, "invalid_title"),
            (new LObject().Add("rows", goodRows).Add("title", "\u202eabc"), 422, "invalid_title"),
            (new LObject().Add("rows", goodRows).Add("title", 5), 422, "invalid_title"),
            (new LObject().Add("rows", goodRows).Add("order", LBool.True), 422, "invalid_order"),
            (new LObject().Add("rows", goodRows).Add("order", 1001), 422, "invalid_order"),
            (new LObject().Add("rows", goodRows).Add("order", 1.5), 422, "invalid_order"),
            (new LObject().Add("rows", goodRows).Add("order", "1"), 422, "invalid_order"),
            (new LObject().Add("title", "OK"), 422, "missing_field"),
            (new LObject().Add("rows", new LObject()), 422, "invalid_rows"),
            (new LObject().Add("rows", goodRows).Add("tiles", new LObject()), 422, "invalid_tiles"),
            (new LObject().Add("rows", goodRows).Add("instance", "procB"), 409, "superseded"),
            (new LObject().Add("rows", new LArray().Add(Fx.FixedRow("fan")).Add(Fx.FixedRow("bad", new LArray().Add(Fx.Icon())))), 422, "missing_slot"),
            (new LObject().Add("rows", goodRows).Add("tiles", new LArray().Add(Fx.Tile("t", "action", active: LBool.True))), 422, "invalid_active"),
        };
        int idx = 0;
        foreach ((LJson body, int status, string code) in cases)
        {
            Resp bad = env.Publish("local.ok", body, "procA", 1);
            Check.RespErr(bad, status, code, $"atomic manifest case {idx}");
            Check.JsonEq(env.DebugSnapshot(), beforeSnap, $"case {idx} snapshot unchanged");
            Check.Eq(env.Runtime.SnapshotSeq, beforeSeq, $"case {idx} seq unchanged");
            LObject p = env.DebugProvider("local.ok");
            Check.Eq(J.L(p["layoutRevision"]!), J.L(beforeProvider["layoutRevision"]!), $"case {idx} layout unchanged");
            Check.Eq(J.L(p["stateRev"]!), 0L, $"case {idx} stateRev unchanged");
            idx++;
        }
        Check.RespErr(env.Publish("local.newbad", Fx.Manifest(new LArray().Add(Fx.FixedRow("fan")).Add(Fx.FixedRow("bad", new LArray().Add(Fx.Icon()))))), 422, "missing_slot", "new provider invalid manifest");
        Check.Eq(J.AsArr(env.Debug().Body["providers"], "providers").Count, 1, "invalid new provider not created");
        Check.JsonEq(env.DebugSnapshot(), beforeSnap, "snapshot unchanged after new invalid");
        Check.RespOk(env.Publish("local.empty", Fx.Manifest(new LArray())), 201, "empty rows valid tile-only");
    }
}
