using System.Text;
using System.Text.Json;
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Models;
using WinControlBar.Hub.Core.Runtime;
using WinControlBar.Hub.Core.Validation;

namespace HubV4Tests;

internal static class PatchTests
{
    public static void Run()
    {
        AllowedStateForEveryKind();
        StaticFieldsForbidden();
        SchemaAndPriorityErrors();
        StateRevAckPendingInvalidation();
        OfflineExpiredAndFencing();
        DeploymentChangesResetRuntime();
    }

    private static object[] AllKindsBlueprint() => new object[]
    {
        Vectors.Group("row", "v4.slider_row",
            Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps()),
            Vectors.Item("lead", "lead", "v4.icon", 1, Vectors.IconProps()),
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 1, Vectors.TrailingProps(true)),
            Vectors.Item("value", "value", "v4.text", 1, Vectors.TextProps()),
            Vectors.Item("gap", "spacer", "v4.spacer", 1, Vectors.SpacerProps())),
        Vectors.Group("sws", "v4.slider_with_state",
            Vectors.Item("sduty", "main", "v4.slider", 1, Vectors.SliderProps()),
            Vectors.Item("wifi", "state", "v4.state_button", 1, Vectors.StateButtonProps())),
        Vectors.Group("tile", "v4.action_tile",
            Vectors.Item("action", "action", "v4.button", 1, Vectors.ButtonProps())),
        Vectors.Group("split", "v4.split_tile",
            Vectors.Item("boost", "action", "v4.split_state_button", 1, Vectors.SplitProps())),
        Vectors.Group("info", "v4.info_row",
            Vectors.Item("infolead", "lead", "v4.icon", 1, Vectors.IconProps()),
            Vectors.Item("infotext", "text", "v4.text", 1, Vectors.TextProps()),
            Vectors.Item("infoaction", "action", "v4.button", 1, Vectors.ButtonProps())),
    };

    private static Fixture SetupAllKinds(double leaseTtl = 1000.0)
    {
        var fx = new Fixture(leaseTtl: leaseTtl, start: 100.0);
        fx.Deploy("all", "fan.provider", 1, 0, AllKindsBlueprint());
        T.Equal(fx.Register("fan.provider").StatusCode, 201, "setup register provider");
        fx.SetNow(100.0);
        return fx;
    }

    private static void AllowedStateForEveryKind()
    {
        using var fx = SetupAllKinds();

        // v4.button: enabled, status, statusText, errorCode
        Dictionary<string, object?> buttonProps = Vectors.With(
            Vectors.ButtonProps(), ("enabled", false), ("status", "warning"),
            ("statusText", "Hot"), ("errorCode", "hot.temp"));
        HubHttpResponse buttonRes = fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2, buttonProps));
        T.Equal(buttonRes.StatusCode, 200, "button state patch status");
        JsonElement b = T.Json(buttonRes);
        T.Equal(J.S(b, "result"), "accepted", "button state accepted");
        T.Equal(J.B(b, "applied"), true, "button state applied");
        T.Equal(J.B(b, "acked"), false, "button patch not acked");
        T.Equal(J.I(b, "stateRev"), 2L, "button response stateRev");
        T.Equal(J.S(J.O(J.O(b, "item"), "props"), "status"), "warning", "button response item status");
        T.Equal(J.KeyList(J.O(b, "item")), "id,kind,props,slot,stateRev", "patch item without ack/pending keys");
        JsonElement btnSnap = Fixture.ItemIn(fx.Snap(), "tile", "action");
        T.Equal(J.I(btnSnap, "stateRev"), 2L, "button snapshot stateRev");
        T.Equal(J.B(J.O(btnSnap, "props"), "enabled"), false, "button snapshot enabled");
        T.Equal(J.S(J.O(btnSnap, "props"), "status"), "warning", "button snapshot status");
        T.Equal(J.S(J.O(btnSnap, "props"), "statusText"), "Hot", "button snapshot statusText");
        T.Equal(J.S(J.O(btnSnap, "props"), "errorCode"), "hot.temp", "button snapshot errorCode");
        T.Equal(J.S(J.O(btnSnap, "props"), "label"), "Reset", "button static label preserved");
        T.Equal(J.S(J.O(btnSnap, "props"), "glyph"), "\ue713", "button static glyph preserved");

        // v4.state_button: all six state fields
        Dictionary<string, object?> stateProps = Vectors.With(
            Vectors.StateButtonProps(false), ("enabled", true), ("busy", true), ("checked", true),
            ("status", "warning"), ("statusText", "On"), ("errorCode", "wifi.err"));
        HubHttpResponse stateRes = fx.Patch("fan.provider", "sws",
            Vectors.Item("wifi", "state", "v4.state_button", 2, stateProps));
        T.Equal(J.S(T.Json(stateRes), "result"), "accepted", "state_button state accepted");
        JsonElement wifi = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Equal(J.B(J.O(wifi, "props"), "busy"), true, "state_button busy");
        T.Equal(J.B(J.O(wifi, "props"), "checked"), true, "state_button checked");
        T.Equal(J.S(J.O(wifi, "props"), "statusText"), "On", "state_button statusText");
        T.Equal(J.S(J.O(wifi, "props"), "errorCode"), "wifi.err", "state_button errorCode");

        // v4.split_state_button: all six state fields
        Dictionary<string, object?> splitProps = Vectors.With(
            Vectors.SplitProps(false), ("enabled", false), ("busy", true), ("checked", true),
            ("status", "error"), ("statusText", "Err"), ("errorCode", "x.y"));
        HubHttpResponse splitRes = fx.Patch("fan.provider", "split",
            Vectors.Item("boost", "action", "v4.split_state_button", 2, splitProps));
        T.Equal(J.S(T.Json(splitRes), "result"), "accepted", "split state accepted");
        JsonElement boost = Fixture.ItemIn(fx.Snap(), "split", "boost");
        T.Equal(J.B(J.O(boost, "props"), "checked"), true, "split checked");
        T.Equal(J.B(J.O(boost, "props"), "busy"), true, "split busy");
        T.Equal(J.B(J.O(boost, "props"), "enabled"), false, "split enabled");
        T.Equal(J.S(J.O(boost, "props"), "errorCode"), "x.y", "split errorCode");

        // v4.slider: enabled, busy, value, status, statusText, errorCode
        Dictionary<string, object?> sliderProps = Vectors.With(
            Vectors.SliderProps(40), ("enabled", false), ("busy", true), ("value", 45),
            ("status", "busy"), ("statusText", "Moving"), ("errorCode", "slider.err"));
        HubHttpResponse sliderRes = fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, sliderProps));
        T.Equal(J.S(T.Json(sliderRes), "result"), "accepted", "slider state accepted");
        JsonElement duty = Fixture.ItemIn(fx.Snap(), "row", "duty");
        T.Equal(J.D(J.O(duty, "props"), "value"), 45.0, "slider value updated");
        T.Equal(J.B(J.O(duty, "props"), "busy"), true, "slider busy");
        T.Equal(J.B(J.O(duty, "props"), "enabled"), false, "slider enabled");
        T.Equal(J.D(J.O(duty, "props"), "min"), 0.0, "slider min static preserved");
        T.Equal(J.D(J.O(duty, "props"), "max"), 100.0, "slider max static preserved");
        T.Equal(J.D(J.O(duty, "props"), "step"), 5.0, "slider step static preserved");
        T.Equal(J.S(J.O(duty, "props"), "unit"), "%", "slider unit static preserved");

        // v4.slider_trailing_button toggle mode: enabled, checked, status, statusText, errorCode
        Dictionary<string, object?> trailingToggle = Vectors.With(
            Vectors.TrailingProps(true, false), ("enabled", false), ("checked", true),
            ("status", "warning"), ("statusText", "On"), ("errorCode", "t.err"));
        HubHttpResponse trailRes = fx.Patch("fan.provider", "row",
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 2, trailingToggle));
        T.Equal(J.S(T.Json(trailRes), "result"), "accepted", "trailing toggle state accepted");
        JsonElement trail = Fixture.ItemIn(fx.Snap(), "row", "trail");
        T.Equal(J.B(J.O(trail, "props"), "checked"), true, "trailing checked");
        T.Equal(J.B(J.O(trail, "props"), "enabled"), false, "trailing enabled");
        T.Equal(J.S(J.O(trail, "props"), "statusText"), "On", "trailing statusText");

        // v4.slider_trailing_button click mode: enabled, status, statusText, errorCode (no checked)
        using var clickFx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        clickFx.Deploy("click-dep", "fan.provider", 1, 0, new object[]
        {
            Vectors.Group("row", "v4.slider_row",
                Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps()),
                Vectors.Item("trail", "trail", "v4.slider_trailing_button", 1, Vectors.TrailingProps(false))),
        });
        clickFx.Register("fan.provider");
        Dictionary<string, object?> trailingClick = Vectors.With(
            Vectors.TrailingProps(false), ("enabled", false), ("status", "warning"),
            ("statusText", "Click"), ("errorCode", "c.err"));
        HubHttpResponse clickTrailRes = clickFx.Patch("fan.provider", "row",
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 2, trailingClick));
        T.Equal(J.S(T.Json(clickTrailRes), "result"), "accepted", "trailing click state accepted");
        JsonElement clickTrail = Fixture.ItemIn(clickFx.Snap(), "row", "trail");
        T.Equal(J.B(J.O(clickTrail, "props"), "enabled"), false, "trailing click enabled");
        T.Equal(J.S(J.O(clickTrail, "props"), "mode"), "click", "trailing click mode static");
        Dictionary<string, object?> clickWithChecked = Vectors.With(
            Vectors.TrailingProps(false), ("checked", false));
        HubHttpResponse clickChecked = clickFx.Patch("fan.provider", "row",
            Vectors.Item("trail", "trail", "v4.slider_trailing_button", 3, clickWithChecked));
        T.ExpectError(clickChecked, 422, "unknown_field", "trailing click with checked rejected by schema");
        T.Equal(J.S(T.Error(clickChecked), "path"), "$.props.checked", "trailing click checked path");

        // v4.text: text only (including LF)
        HubHttpResponse textRes = fx.Patch("fan.provider", "row",
            Vectors.Item("value", "value", "v4.text", 2, Vectors.TextProps("45%\nDone")));
        T.Equal(J.S(T.Json(textRes), "result"), "accepted", "text state accepted");
        JsonElement text = Fixture.ItemIn(fx.Snap(), "row", "value");
        T.Equal(J.S(J.O(text, "props"), "text"), "45%\nDone", "text updated");
        T.Equal(J.S(J.O(text, "props"), "typography"), "body", "text typography static");
        T.Equal(J.I(J.O(text, "props"), "maxLines"), 2L, "text maxLines static");

        // v4.icon and v4.spacer: no runtime state; a newer revision with identical props applies.
        HubHttpResponse iconRes = fx.Patch("fan.provider", "row",
            Vectors.Item("lead", "lead", "v4.icon", 2, Vectors.IconProps()));
        T.Equal(J.S(T.Json(iconRes), "result"), "accepted", "icon newer rev accepted");
        T.Equal(J.B(T.Json(iconRes), "applied"), true, "icon newer rev applied");
        JsonElement icon = Fixture.ItemIn(fx.Snap(), "row", "lead");
        T.Equal(J.I(icon, "stateRev"), 2L, "icon stateRev updated");
        T.Equal(J.S(J.O(icon, "props"), "glyph"), "\ue9ca", "icon glyph preserved");
        HubHttpResponse spacerRes = fx.Patch("fan.provider", "row",
            Vectors.Item("gap", "spacer", "v4.spacer", 2, Vectors.SpacerProps()));
        T.Equal(J.S(T.Json(spacerRes), "result"), "accepted", "spacer newer rev accepted");
        JsonElement spacer = Fixture.ItemIn(fx.Snap(), "row", "gap");
        T.Equal(J.I(spacer, "stateRev"), 2L, "spacer stateRev updated");
        T.Equal(J.D(J.O(spacer, "props"), "width"), 16.0, "spacer width preserved");

        // Info row button/text allowed state too.
        HubHttpResponse infoBtn = fx.Patch("fan.provider", "info",
            Vectors.Item("infoaction", "action", "v4.button", 2,
                Vectors.With(Vectors.ButtonProps(), ("status", "error"), ("errorCode", "info.fail"))));
        T.Equal(J.S(T.Json(infoBtn), "result"), "accepted", "info row button state accepted");
        HubHttpResponse infoText = fx.Patch("fan.provider", "info",
            Vectors.Item("infotext", "text", "v4.text", 2, Vectors.TextProps("Ready")));
        T.Equal(J.S(T.Json(infoText), "result"), "accepted", "info row text state accepted");
    }

    private static void StaticFieldsForbidden()
    {
        using var fx = SetupAllKinds();
        byte[] snapBefore = fx.Runtime.GetSnapshot(null).Body;
        long seqBefore = fx.Runtime.SnapshotSeq;

        var cases = new List<(string Name, string GroupId, string ItemId, string Slot, string Kind, Dictionary<string, object?> Props, string Field)>();
        void AddButton(string field, Dictionary<string, object?> props) =>
            cases.Add(("button " + field, "tile", "action", "action", "v4.button", props, field));
        void AddState(string field, Dictionary<string, object?> props) =>
            cases.Add(("state_button " + field, "sws", "wifi", "state", "v4.state_button", props, field));
        void AddSplit(string field, Dictionary<string, object?> props) =>
            cases.Add(("split " + field, "split", "boost", "action", "v4.split_state_button", props, field));
        void AddSlider(string field, Dictionary<string, object?> props) =>
            cases.Add(("slider " + field, "row", "duty", "main", "v4.slider", props, field));
        void AddTrailingToggle(string field, Dictionary<string, object?> props) =>
            cases.Add(("trailing toggle " + field, "row", "trail", "trail", "v4.slider_trailing_button", props, field));
        void AddText(string field, Dictionary<string, object?> props) =>
            cases.Add(("text " + field, "row", "value", "value", "v4.text", props, field));
        void AddIcon(string field, Dictionary<string, object?> props) =>
            cases.Add(("icon " + field, "row", "lead", "lead", "v4.icon", props, field));
        void AddSpacer(string field, Dictionary<string, object?> props) =>
            cases.Add(("spacer " + field, "row", "gap", "spacer", "v4.spacer", props, field));

        // visible is static for every kind
        AddButton("visible", Vectors.With(Vectors.ButtonProps(), ("visible", false)));
        AddState("visible", Vectors.With(Vectors.StateButtonProps(), ("visible", false)));
        AddSplit("visible", Vectors.With(Vectors.SplitProps(), ("visible", false)));
        AddSlider("visible", Vectors.With(Vectors.SliderProps(), ("visible", false)));
        AddTrailingToggle("visible", Vectors.With(Vectors.TrailingProps(true), ("visible", false)));
        AddText("visible", Vectors.With(Vectors.TextProps(), ("visible", false)));
        AddIcon("visible", Vectors.With(Vectors.IconProps(), ("visible", false)));
        AddSpacer("visible", Vectors.With(Vectors.SpacerProps(), ("visible", false)));

        AddButton("label", Vectors.With(Vectors.ButtonProps("Power")));
        AddButton("glyph", Vectors.With(Vectors.ButtonProps(), ("glyph", "\ue777")));
        AddButton("variant", Vectors.With(Vectors.ButtonProps(), ("variant", "accent")));
        AddButton("automationName", Vectors.With(Vectors.ButtonProps(), ("automationName", "Hacked")));

        AddState("label", Vectors.With(Vectors.StateButtonProps(), ("label", "Radio")));
        AddState("glyph", Vectors.With(Vectors.StateButtonProps(), ("glyph", "\ue777")));
        AddState("variant", Vectors.With(Vectors.StateButtonProps(), ("variant", "danger")));
        AddState("automationName", Vectors.With(Vectors.StateButtonProps(), ("automationName", "X")));

        AddSplit("label", Vectors.With(Vectors.SplitProps(), ("label", "Turbo")));
        AddSplit("glyph", Vectors.With(Vectors.SplitProps(), ("glyph", "\ue777")));
        AddSplit("variant", Vectors.With(Vectors.SplitProps(), ("variant", "accent")));
        AddSplit("automationName", Vectors.With(Vectors.SplitProps(), ("automationName", "X")));
        AddSplit("moreGlyph", Vectors.With(Vectors.SplitProps(), ("moreGlyph", "\ue713")));
        AddSplit("moreEnabled", Vectors.With(Vectors.SplitProps(), ("moreEnabled", false)));

        AddSlider("min", Vectors.With(Vectors.SliderProps(), ("min", 5)));
        AddSlider("max", Vectors.With(Vectors.SliderProps(), ("max", 200)));
        AddSlider("step", Vectors.With(Vectors.SliderProps(), ("step", 10)));
        AddSlider("unit", Vectors.With(Vectors.SliderProps(), ("unit", "F")));
        AddSlider("showValue", Vectors.With(Vectors.SliderProps(), ("showValue", false)));
        AddSlider("automationName", Vectors.With(Vectors.SliderProps(), ("automationName", "X")));
        cases.Add(("slider unit removed", "row", "duty", "main", "v4.slider",
            Vectors.Without(Vectors.SliderProps(), "unit"), "unit"));

        AddTrailingToggle("mode", Vectors.TrailingProps(false));
        AddTrailingToggle("glyph", Vectors.With(Vectors.TrailingProps(true), ("glyph", "\ue713")));
        AddTrailingToggle("automationName", Vectors.With(Vectors.TrailingProps(true), ("automationName", "X")));

        AddText("typography", Vectors.With(Vectors.TextProps(), ("typography", "title")));
        AddText("tone", Vectors.With(Vectors.TextProps(), ("tone", "danger")));
        AddText("maxLines", Vectors.With(Vectors.TextProps(), ("maxLines", 3)));
        AddText("automationName", Vectors.With(Vectors.TextProps(), ("automationName", "X")));
        cases.Add(("text typography removed", "row", "value", "value", "v4.text",
            Vectors.Without(Vectors.TextProps(), "typography"), "typography"));

        AddIcon("glyph", Vectors.With(Vectors.IconProps(), ("glyph", "\ue777")));
        AddIcon("size", Vectors.With(Vectors.IconProps(), ("size", "large")));
        AddIcon("tone", Vectors.With(Vectors.IconProps(), ("tone", "danger")));
        AddIcon("automationName", Vectors.With(Vectors.IconProps(), ("automationName", "X")));

        AddSpacer("width", Vectors.With(Vectors.SpacerProps(), ("width", 32)));
        AddSpacer("grow", Vectors.With(Vectors.SpacerProps(), ("grow", true)));
        cases.Add(("spacer width removed", "row", "gap", "spacer", "v4.spacer",
            Vectors.Without(Vectors.With(Vectors.SpacerProps(), ("grow", true)), "width"), "width"));

        foreach ((string name, string groupId, string itemId, string slot, string kind, Dictionary<string, object?> props, string field) in cases)
        {
            HubHttpResponse response = fx.Patch(
                "fan.provider", groupId, Vectors.Item(itemId, slot, kind, 2, props));
            T.Equal(response.StatusCode, 422, "static forbidden status: " + name);
            JsonElement error = T.Error(response);
            T.Equal(error.GetProperty("code").GetString(), "state_field_forbidden", "static forbidden code: " + name);
            T.Equal(error.GetProperty("field").GetString(), field, "static forbidden field: " + name);
            T.Equal(error.GetProperty("path").GetString(), "$.props." + field, "static forbidden path: " + name);
        }
        T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snapBefore), "static failures leave snapshot unchanged");
        T.Equal(fx.Runtime.SnapshotSeq, seqBefore, "static failures leave seq unchanged");

        // Static check precedes duplicate/stale authority decisions.
        Dictionary<string, object?> duplicateStatic = Vectors.ButtonProps("Tampered");
        HubHttpResponse dupStatic = fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 1, duplicateStatic));
        T.ExpectError(dupStatic, 422, "state_field_forbidden", "static change with duplicate rev rejected as forbidden");
        HubHttpResponse staleStatic = fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 0, duplicateStatic));
        T.ExpectError(staleStatic, 422, "state_field_forbidden", "static change with stale rev rejected as forbidden");
        T.Check(fx.Runtime.GetSnapshot(null).Body.SequenceEqual(snapBefore), "static/authority precedence leaves snapshot");

        // Adding a static prop that the deployment omitted is rejected too.
        using var slim = new Fixture(leaseTtl: 1000.0, start: 100.0);
        Dictionary<string, object?> slimSlider = Vectors.Without(Vectors.SliderProps(), "unit", "showValue");
        slim.Deploy("slim", "fan.provider", 1, 0, new object[]
        {
            Vectors.Group("row", "v4.slider_row",
                Vectors.Item("duty", "main", "v4.slider", 1, slimSlider)),
        });
        slim.Register("fan.provider");
        HubHttpResponse addedStatic = slim.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps()));
        T.ExpectError(addedStatic, 422, "state_field_forbidden", "adding omitted static prop rejected");
        T.Equal(T.Error(addedStatic).GetProperty("field").GetString(), "unit", "first added static field is unit");
        HubHttpResponse noStatic = slim.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, slimSlider));
        T.Equal(J.S(T.Json(noStatic), "result"), "accepted", "identical omitting static props accepted");
    }

    private static void SchemaAndPriorityErrors()
    {
        using var fx = SetupAllKinds();
        fx.SetNow(100.0);
        byte[] snapBefore = fx.Runtime.GetSnapshot(null).Body;
        long seqBefore = fx.Runtime.SnapshotSeq;

        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Vectors.Bytes(
            Vectors.With(Vectors.ButtonItem(), ("x", 1)))), 422, "unknown_field", "patch unknown top field");
        T.Equal(J.S(T.Error(fx.PatchRaw("fan.provider", "tile", Vectors.Bytes(
            Vectors.With(Vectors.ButtonItem(), ("x", 1))))), "path"), "$.x", "unknown top field path");
        Dictionary<string, object?> missingProps = Vectors.ButtonItem();
        missingProps.Remove("props");
        T.ExpectError(fx.Patch("fan.provider", "tile", missingProps), 422, "missing_field", "patch missing props");
        Dictionary<string, object?> stringRev = Vectors.ButtonItem();
        stringRev["stateRev"] = "2";
        T.ExpectError(fx.Patch("fan.provider", "tile", stringRev), 422, "invalid_number", "patch stateRev string");
        T.ExpectError(fx.Patch("fan.provider", "tile", Vectors.ButtonItem(rev: -1)), 422, "invalid_number",
            "patch negative stateRev");
        Dictionary<string, object?> unknownProp = Vectors.With(Vectors.ButtonProps(), ("bogus", 1));
        T.ExpectError(fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2, unknownProp)), 422, "unknown_field", "patch unknown prop");
        T.ExpectError(fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2, Vectors.With(Vectors.ButtonProps(), ("busy", true)))),
            422, "unknown_field", "button busy is schema unknown_field");
        T.ExpectError(fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2, Vectors.With(Vectors.ButtonProps(), ("status", "weird")))),
            422, "invalid_enum", "button invalid status enum");
        T.ExpectError(fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2,
                Vectors.With(Vectors.ButtonProps(), ("statusText", new string('x', 33))))),
            422, "text_too_long", "button statusText too long");
        T.ExpectError(fx.Patch("fan.provider", "tile",
            Vectors.Item("action", "action", "v4.button", 2,
                Vectors.With(Vectors.ButtonProps(), ("errorCode", "Bad!")))),
            422, "invalid_text", "button invalid errorCode");
        T.ExpectError(fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps(42))),
            422, "not_quantized", "slider not quantized");
        T.ExpectError(fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps(105))),
            422, "value_out_of_range", "slider out of range");
        T.ExpectError(fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2,
                Vectors.With(Vectors.SliderProps(), ("step", 0)))),
            422, "value_out_of_range", "slider step zero");
        T.ExpectError(fx.Patch("fan.provider", "row",
            Vectors.Item("gap", "spacer", "v4.spacer", 2, Vectors.Obj(("width", 0), ("grow", false)))),
            422, "invalid_spacer", "spacer width 0 grow false");
        T.ExpectError(fx.Patch("fan.provider", "row",
            Vectors.Item("value", "value", "v4.text", 2, Vectors.TextProps(new string('x', 513)))),
            422, "text_too_long", "text too long");

        byte[] validButtonRaw = Vectors.Bytes(Vectors.ButtonItem(2));
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Encoding.UTF8.GetBytes("{")), 422, "invalid_json",
            "patch malformed json");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Encoding.UTF8.GetBytes("{} {}")), 422, "invalid_json",
            "patch trailing data");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Array.Empty<byte>()), 422, "invalid_json",
            "patch empty body");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", new byte[] { 0xff, 0xfe }), 422, "invalid_json",
            "patch invalid utf8");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Encoding.UTF8.GetBytes("[]")), 422, "invalid_type",
            "patch array body");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile",
                Encoding.UTF8.GetBytes("\uFEFF" + Encoding.UTF8.GetString(validButtonRaw))),
            422, "invalid_json", "patch BOM rejected");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile",
                Encoding.UTF8.GetBytes("{\"id\":\"action\",\"id\":\"action\",\"slot\":\"action\",\"kind\":\"v4.button\",\"stateRev\":2,\"props\":{}}")),
            422, "duplicate_key", "patch duplicate key");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile",
                Encoding.UTF8.GetBytes("{\"id\":\"action\",\"slot\":\"action\",\"kind\":\"v4.button\",\"stateRev\":2,\"props\":{\"status\":NaN}}")),
            422, "non_finite_number", "patch NaN");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", new byte[ControlV4Validator.MaxFrameBytes + 1]),
            413, "frame_too_large", "patch oversized raw body");

        T.ExpectError(fx.Runtime.PatchItem("Bad Id", "tile", validButtonRaw, null), 422, "invalid_provider_id",
            "patch invalid provider id");
        T.ExpectError(fx.Runtime.PatchItem("ghost.provider", "tile", validButtonRaw, null), 404, "unknown_provider",
            "patch unknown provider");
        T.ExpectError(fx.Runtime.PatchItem("fan.provider", "tile", validButtonRaw, -1), 422, "invalid_epoch",
            "patch negative epoch");
        T.ExpectError(fx.Patch("fan.provider", "nope", Vectors.ButtonItem(2)), 404, "group_not_deployed",
            "patch unknown group");
        T.ExpectError(fx.PatchRaw("fan.provider", "nope", Encoding.UTF8.GetBytes("{")), 404, "group_not_deployed",
            "group check precedes schema parse");
        T.ExpectError(fx.Patch("fan.provider", "tile",
                Vectors.Item("ghost", "action", "v4.button", 2, Vectors.ButtonProps())),
            404, "unknown_item", "patch unknown item");
        Dictionary<string, object?> ghostInvalid = Vectors.Item("ghost", "action", "v4.button", 2, Vectors.ButtonProps());
        ghostInvalid.Remove("props");
        T.ExpectError(fx.Patch("fan.provider", "tile", ghostInvalid), 422, "missing_field",
            "schema validation precedes unknown_item");
        T.ExpectError(fx.Patch("fan.provider", "tile",
                Vectors.Item("action", "label", "v4.text", 2, Vectors.TextProps("hi"))),
            409, "slot_changed", "slot change rejected");
        T.ExpectError(fx.Patch("fan.provider", "tile",
                Vectors.Item("action", "action", "v4.state_button", 2, Vectors.StateButtonProps())),
            409, "kind_changed", "kind change rejected");
        T.ExpectError(fx.Patch("fan.provider", "tile",
                Vectors.Item("action", "label", "v4.button", 2, Vectors.ButtonProps())),
            422, "invalid_kind", "kind not valid for slot fails schema");
        T.ExpectError(fx.Patch("fan.provider", "tile",
                Vectors.Item("action", "nope", "v4.button", 2, Vectors.ButtonProps())),
            422, "unknown_slot", "unknown slot fails schema");

        // Registered but undeployed provider cannot touch another provider's groups.
        T.Equal(fx.Register("lonely.provider").StatusCode, 201, "lonely register");
        T.ExpectError(fx.Patch("lonely.provider", "tile", Vectors.ButtonItem(2)), 404, "group_not_deployed",
            "registered undeployed provider patch rejected");
        T.Equal(fx.Register("fan.provider").StatusCode, 200, "fan re-register refresh");

        // Authorize precedes schema parse; epoch precedes schema parse.
        fx.Online("fan.provider", "{\"online\":false}");
        T.ExpectError(fx.PatchRaw("fan.provider", "tile", Encoding.UTF8.GetBytes("{")), 409, "provider_offline",
            "offline precedes schema parse");
        fx.Online("fan.provider", "{\"online\":true}");
        T.ExpectError(fx.Runtime.PatchItem("fan.provider", "tile", Encoding.UTF8.GetBytes("{"), 1),
            409, "superseded", "stale epoch precedes schema parse");
        T.Equal(fx.Runtime.SnapshotSeq, seqBefore + 3, "lonely register plus offline/online bump seq three times");
        using (JsonDocument beforeDocument = JsonDocument.Parse(snapBefore))
        {
            T.Equal(fx.Snap().GetProperty("providers").GetRawText(),
                beforeDocument.RootElement.GetProperty("providers").GetRawText(),
                "all rejected patches leave snapshot providers unchanged");
        }

        // No Provider publish surface exists on the runtime contract.
        T.Check(typeof(IV4Runtime).GetMethods().All(m => !m.Name.Contains("Publish", StringComparison.Ordinal)),
            "IV4Runtime has no publish method");
        T.Check(typeof(V4Runtime).GetMethods().Where(m => m.DeclaringType == typeof(V4Runtime))
                .All(m => !m.Name.Contains("Publish", StringComparison.Ordinal) &&
                          !m.Name.Contains("Group", StringComparison.Ordinal)),
            "V4Runtime exposes no publish/group creation method");
    }

    private static void StateRevAckPendingInvalidation()
    {
        using var fx = new Fixture(leaseTtl: 1000.0, start: 100.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[]
        {
            Vectors.SliderWithState("sws"),
            Vectors.Group("row", "v4.slider_row", Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps())),
        });
        fx.Register("fan.provider");

        HubHttpResponse accepted = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(2, true));
        JsonElement acc = T.Json(accepted);
        T.Equal(accepted.StatusCode, 200, "new rev accepted status");
        T.Equal(J.KeyList(acc),
            "acked,applied,groupId,item,itemId,leaseEpoch,leaseExpiresAt,leaseTtlSec,ok,pending,provider,result,snapshotSeq,stateRev",
            "patch success response closed set");
        T.Equal(J.S(acc, "result"), "accepted", "new rev accepted");
        T.Equal(J.B(acc, "ok"), true, "new rev ok");
        T.Equal(J.B(acc, "applied"), true, "new rev applied");
        T.Equal(J.B(acc, "acked"), false, "new rev not acked");
        T.Equal(J.I(acc, "stateRev"), 2L, "new rev response stateRev");
        T.Equal(J.S(acc, "provider"), "fan.provider", "patch response provider");
        T.Equal(J.S(acc, "groupId"), "sws", "patch response groupId");
        T.Equal(J.S(acc, "itemId"), "wifi", "patch response itemId");
        T.Check(acc.GetProperty("pending").ValueKind == JsonValueKind.Null, "patch pending null");
        T.Equal(J.I(acc, "leaseEpoch"), 1L, "patch response lease epoch");
        T.Equal(J.D(acc, "leaseExpiresAt"), 1100.0, "patch response lease expiry refreshed");
        long seqAfterAccept = fx.Runtime.SnapshotSeq;

        HubHttpResponse duplicate = fx.Patch("fan.provider", "sws",
            Vectors.Item("wifi", "state", "v4.state_button", 2, Vectors.With(
                Vectors.StateButtonProps(true), ("status", "error"), ("errorCode", "dup.err"))));
        JsonElement dup = T.Json(duplicate);
        T.Equal(duplicate.StatusCode, 200, "duplicate status 200");
        T.Equal(J.S(dup, "result"), "duplicate", "duplicate result");
        T.Equal(J.B(dup, "ok"), true, "duplicate ok");
        T.Equal(J.B(dup, "applied"), false, "duplicate applied false");
        T.Equal(J.I(dup, "stateRev"), 2L, "duplicate stateRev current");
        T.Equal(J.B(J.O(J.O(dup, "item"), "props"), "checked"), true, "duplicate keeps current item");
        T.Equal(J.S(J.O(J.O(dup, "item"), "props"), "status"), "ok", "duplicate ignores conflicting content");
        T.Equal(fx.Runtime.SnapshotSeq, seqAfterAccept, "duplicate does not bump seq");

        HubHttpResponse stale = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(1, false, ack: "x:1"));
        JsonElement staleDoc = T.Json(stale);
        T.Equal(stale.StatusCode, 409, "stale status 409");
        T.Check(!staleDoc.TryGetProperty("error", out _), "stale uses normal body not error envelope");
        T.Equal(J.S(staleDoc, "result"), "stale", "stale result");
        T.Equal(J.B(staleDoc, "ok"), false, "stale ok false");
        T.Equal(J.B(staleDoc, "applied"), false, "stale applied false");
        T.Equal(J.I(staleDoc, "stateRev"), 2L, "stale reports current stateRev");
        T.Equal(J.B(staleDoc, "acked"), false, "stale acked false");
        T.Equal(J.B(J.O(J.O(staleDoc, "item"), "props"), "checked"), true, "stale returns current item");
        T.Equal(fx.Runtime.SnapshotSeq, seqAfterAccept, "stale does not bump seq");

        HubHttpResponse noPendingAck = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(3, false, ack: "no:such"));
        T.Equal(J.S(T.Json(noPendingAck), "result"), "accepted", "ack without pending is accepted");
        T.Equal(J.B(T.Json(noPendingAck), "acked"), false, "ack without pending not acked");
        JsonElement wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Equal(J.S(wifiSnap, "ackOpId"), "no:such", "non-matching ackOpId stored as protocol field");
        T.Check(!wifiSnap.TryGetProperty("pending", out _), "no pending created by ackOpId");

        HubHttpResponse dropAck = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(4, false));
        T.Equal(J.S(T.Json(dropAck), "result"), "accepted", "patch without ackOpId accepted");
        wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Check(!wifiSnap.TryGetProperty("ackOpId", out _), "ackOpId dropped when omitted on newer revision");

        // Pending flow
        long seqBeforeToggle = fx.Runtime.SnapshotSeq;
        HubHttpResponse toggleRes = fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "t1", true));
        T.Equal(toggleRes.StatusCode, 200, "toggle accepted");
        long seqAfterToggle = fx.Runtime.SnapshotSeq;
        T.Equal(seqAfterToggle, seqBeforeToggle + 1, "toggle bumps snapshot seq once");
        wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        JsonElement pending = J.O(wifiSnap, "pending");
        T.Equal(J.KeyList(pending), "deadline,desired,opId,type", "pending closed set");
        T.Equal(J.S(pending, "opId"), "t1", "pending opId");
        T.Equal(J.S(pending, "type"), "toggle", "pending type");
        T.Equal(J.B(pending, "desired"), true, "pending desired");
        T.Equal(J.D(pending, "deadline"), 110.0, "pending deadline at clock+10");

        HubHttpResponse wrongAck = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(5, true, ack: "t999"));
        JsonElement wrongDoc = T.Json(wrongAck);
        T.Equal(J.S(wrongDoc, "result"), "updated_pending", "wrong ack keeps pending");
        T.Equal(J.B(wrongDoc, "applied"), true, "wrong ack applied true");
        T.Equal(J.B(wrongDoc, "acked"), false, "wrong ack acked false");
        T.Equal(J.S(J.O(wrongDoc, "pending"), "opId"), "t1", "wrong ack response pending retained");
        wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Equal(J.S(J.O(wifiSnap, "pending"), "opId"), "t1", "snapshot pending retained after wrong ack");
        T.Equal(J.S(wifiSnap, "ackOpId"), "t999", "wrong ack stored as field");

        long seqBeforeDup = fx.Runtime.SnapshotSeq;
        HubHttpResponse dupWithAck = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(5, false, ack: "t1"));
        T.Equal(J.S(T.Json(dupWithAck), "result"), "duplicate", "duplicate with matching ack is still duplicate");
        T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "t1",
            "duplicate never clears pending");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeDup, "duplicate never bumps seq");

        HubHttpResponse staleWithAck = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(4, true, ack: "t1"));
        T.Equal(J.S(T.Json(staleWithAck), "result"), "stale", "stale with matching ack is stale");
        T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "pending"), "opId"), "t1",
            "stale never clears pending");

        // Matching ack wins over non-interactive invalidation in the same patch.
        Dictionary<string, object?> ackAndDisable = Vectors.With(
            Vectors.StateButtonProps(true), ("enabled", false));
        HubHttpResponse acked = fx.Patch("fan.provider", "sws",
            Vectors.Item("wifi", "state", "v4.state_button", 6, ackAndDisable, ack: "t1"));
        JsonElement ackedDoc = T.Json(acked);
        T.Equal(J.S(ackedDoc, "result"), "acked", "matching ack wins over disable");
        T.Equal(J.B(ackedDoc, "acked"), true, "acked true");
        T.Equal(J.B(ackedDoc, "applied"), true, "acked applied true");
        T.Check(ackedDoc.GetProperty("pending").ValueKind == JsonValueKind.Null, "acked clears pending");
        wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Equal(J.S(wifiSnap, "ackOpId"), "t1", "acked ackOpId stored");
        T.Equal(J.B(J.O(wifiSnap, "props"), "enabled"), false, "acked patch state saved");
        T.Check(!wifiSnap.TryGetProperty("pending", out _), "acked snapshot pending removed");
        HubHttpResponse again = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(6, true, ack: "t1"));
        T.Equal(J.S(T.Json(again), "result"), "duplicate", "resending acked rev is duplicate");

        // disabled -> invalidated (no ack), busy -> invalidated, status offline -> invalidated.
        T.Equal(J.S(T.Json(fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(7, true))), "result"),
            "accepted", "re-enable accepted");
        fx.SetNow(101.0);
        T.Equal(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "t2", false)).StatusCode, 200,
            "toggle t2 accepted");
        HubHttpResponse invDisabled = fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(8, true));
        // rev8 with default interactive props should keep pending (updated_pending)
        T.Equal(J.S(T.Json(invDisabled), "result"), "updated_pending", "interactive newer patch keeps pending");
        HubHttpResponse invalidated = fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 9,
            Vectors.With(Vectors.StateButtonProps(true), ("enabled", false))));
        JsonElement inv = T.Json(invalidated);
        T.Equal(J.S(inv, "result"), "invalidated", "disable invalidates pending");
        T.Equal(J.B(inv, "applied"), true, "invalidated applied true");
        T.Equal(J.B(inv, "acked"), false, "invalidated not acked");
        T.Check(inv.GetProperty("pending").ValueKind == JsonValueKind.Null, "invalidated clears pending");
        T.Equal(J.I(inv, "stateRev"), 9L, "invalidated stateRev");
        wifiSnap = Fixture.ItemIn(fx.Snap(), "sws", "wifi");
        T.Check(!wifiSnap.TryGetProperty("pending", out _), "invalidated snapshot pending cleared");
        T.Check(!wifiSnap.TryGetProperty("ackOpId", out _), "invalidated does not fabricate ack");

        fx.SetNow(102.0);
        T.Equal(J.S(T.Json(fx.Patch("fan.provider", "sws", Vectors.StateButtonItem(10, true))), "result"),
            "accepted", "re-enable after invalidated");
        fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "t3", false));
        HubHttpResponse invBusy = fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 11,
            Vectors.With(Vectors.StateButtonProps(true), ("busy", true))));
        T.Equal(J.S(T.Json(invBusy), "result"), "invalidated", "busy invalidates pending");
        fx.SetNow(102.5);
        fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 12,
            Vectors.With(Vectors.StateButtonProps(true), ("busy", false))));
        fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "t4", false));
        HubHttpResponse invStatus = fx.Patch("fan.provider", "sws", Vectors.Item("wifi", "state", "v4.state_button", 13,
            Vectors.With(Vectors.StateButtonProps(true), ("status", "offline"))));
        T.Equal(J.S(T.Json(invStatus), "result"), "invalidated", "status offline invalidates pending");

        // Slider commit invalidation clears pending and the item's lane.
        fx.SetNow(103.0);
        fx.Poll("fan.provider");
        fx.Ingress("fan.provider", Vectors.Change("row", "duty", "g1", 45));
        HubHttpResponse commitRes = fx.Ingress("fan.provider", Vectors.Commit("row", "duty", "g1", 45, "c1"));
        T.Equal(commitRes.StatusCode, 200, "commit accepted");
        JsonElement dutySnap = Fixture.ItemIn(fx.Snap(), "row", "duty");
        T.Equal(J.S(J.O(dutySnap, "pending"), "type"), "commit", "commit pending type");
        T.Equal(J.D(J.O(dutySnap, "pending"), "desired"), 45.0, "commit pending desired");
        T.Equal(J.I(dutySnap, "stateRev"), 1L, "commit does not optimistically change authoritative value");
        T.Equal(J.D(J.O(dutySnap, "props"), "value"), 40.0, "commit keeps authoritative value");
        HubHttpResponse sliderInvalidated = fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps(40, busy: true)));
        T.Equal(J.S(T.Json(sliderInvalidated), "result"), "invalidated", "slider busy invalidates pending");
        T.Check(T.Json(sliderInvalidated).GetProperty("pending").ValueKind == JsonValueKind.Null,
            "slider invalidated pending null");
        T.Equal(J.A(T.Json(fx.Poll("fan.provider")), "events").Length, 0, "invalidated commit clears slider lane");

        // Ack + disable wins for slider commit too.
        fx.Patch("fan.provider", "row", Vectors.Item("duty", "main", "v4.slider", 3, Vectors.SliderProps(40, busy: false)));
        fx.SetNow(104.0);
        fx.Poll("fan.provider");
        fx.Ingress("fan.provider", Vectors.Commit("row", "duty", "g2", 35, "c2"));
        Dictionary<string, object?> sliderAckDisable = Vectors.With(
            Vectors.SliderProps(35), ("enabled", false));
        HubHttpResponse sliderAcked = fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 4, sliderAckDisable, ack: "c2"));
        T.Equal(J.S(T.Json(sliderAcked), "result"), "acked", "slider ack wins over disable");
        T.Equal(J.A(T.Json(fx.Poll("fan.provider")), "events").Length, 1, "acked commit remains queued once");

        // Accepted non-interactive patch without pending clears a preview-only lane.
        fx.Patch("fan.provider", "row", Vectors.Item("duty", "main", "v4.slider", 5, Vectors.SliderProps(35)));
        fx.Ingress("fan.provider", Vectors.Change("row", "duty", "g3", 30));
        HubHttpResponse acceptedNonInteractive = fx.Patch("fan.provider", "row",
            Vectors.Item("duty", "main", "v4.slider", 6, Vectors.SliderProps(35, busy: true)));
        T.Equal(J.S(T.Json(acceptedNonInteractive), "result"), "accepted", "non-interactive accepted without pending");
        T.Equal(J.A(T.Json(fx.Poll("fan.provider")), "events").Length, 0,
            "accepted non-interactive clears preview lane");
    }

    private static void OfflineExpiredAndFencing()
    {
        using var fx = new Fixture(leaseTtl: 10.0, start: 100.0);
        fx.Deploy("dep", "fan.provider", 1, 0, new object[]
        {
            Vectors.SliderWithState("sws"),
            Vectors.ActionTile("tile"),
        });
        fx.Register("fan.provider");
        fx.SetNow(100.0);

        T.Equal(fx.Patch("fan.provider", "tile", Vectors.ButtonItem(2), 1).StatusCode, 200,
            "patch with current epoch ok");
        HubHttpResponse superseded = fx.Patch("fan.provider", "tile", Vectors.ButtonItem(3), 0);
        T.ExpectError(superseded, 409, "superseded", "patch stale epoch");
        T.Equal(J.I(T.Error(superseded), "leaseEpoch"), 1L, "superseded carries current leaseEpoch");
        T.ExpectError(fx.Patch("fan.provider", "tile", Vectors.ButtonItem(3), -1), 422, "invalid_epoch",
            "patch negative epoch");

        fx.SetNow(100.5);
        fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "o1", true));
        fx.Ingress("fan.provider", Vectors.Change("sws", "duty", "g1", 45));
        fx.Ingress("fan.provider", Vectors.Click("tile", "action", "cl1"));
        fx.SetNow(101.0);
        long seqBeforeOffline = fx.Runtime.SnapshotSeq;
        T.Equal(J.B(T.Json(fx.Online("fan.provider", "{\"online\":false}")), "changed"), true, "explicit offline changed");
        T.Equal(fx.Runtime.SnapshotSeq, seqBeforeOffline + 1, "offline bumps seq once");
        JsonElement snap = fx.Snap();
        T.Equal(J.B(Fixture.ProviderIn(snap, "fan.provider"), "online"), false, "snapshot offline");
        T.Check(!Fixture.ItemIn(snap, "sws", "wifi").TryGetProperty("pending", out _), "offline clears pending");
        T.Equal(fx.Poll("fan.provider").StatusCode, 409, "poll offline rejected");
        T.Equal(J.S(T.Error(fx.Poll("fan.provider")), "code"), "provider_offline", "poll offline code");
        HubHttpResponse offlinePatch = fx.Patch("fan.provider", "tile", Vectors.ButtonItem(4));
        T.ExpectError(offlinePatch, 409, "provider_offline", "patch offline");
        T.Equal(J.I(T.Error(offlinePatch), "leaseEpoch"), 1L, "offline patch carries epoch");
        T.ExpectError(fx.Ingress("fan.provider", Vectors.Toggle("sws", "wifi", "o2", true)), 409,
            "provider_offline", "ingress offline rejected");

        fx.SetNow(102.0);
        JsonElement on = T.Json(fx.Online("fan.provider", "{\"online\":true}"));
        T.Equal(J.I(on, "leaseEpoch"), 2L, "online after offline bumps epoch");
        T.Equal(J.B(on, "changed"), true, "online after offline changed");
        HubHttpResponse staleEpoch = fx.Patch("fan.provider", "tile", Vectors.ButtonItem(5), 1);
        T.ExpectError(staleEpoch, 409, "superseded", "old epoch fenced after re-online");
        T.Equal(J.I(T.Error(staleEpoch), "leaseEpoch"), 2L, "fenced epoch reports current");
        T.Equal(fx.Patch("fan.provider", "tile", Vectors.ButtonItem(6), 2).StatusCode, 200,
            "new epoch patch accepted");
        fx.SetNow(102.5);
        JsonElement pollAfter = T.Json(fx.Poll("fan.provider", null, 2));
        T.Equal(J.A(pollAfter, "events").Length, 0, "offline cleared all queued events and lanes");
        T.Equal(J.D(pollAfter, "leaseExpiresAt"), 112.5, "poll refreshes lease after offline recovery");

        // Lease expiry is lazy on patch: boundary allowed, just beyond -> lease_expired.
        fx.SetNow(112.0);
        T.Equal(fx.Patch("fan.provider", "tile", Vectors.ButtonItem(7), 2).StatusCode, 200,
            "patch at exact lease boundary allowed and refreshes");
        fx.SetNow(122.001);
        HubHttpResponse expired = fx.Patch("fan.provider", "tile", Vectors.ButtonItem(8), 2);
        T.ExpectError(expired, 409, "lease_expired", "expired lease rejected on patch");
        T.Equal(J.I(T.Error(expired), "leaseEpoch"), 2L, "lease_expired carries epoch");
        T.Equal(J.B(Fixture.ProviderIn(fx.Snap(), "fan.provider"), "online"), false,
            "snapshot offline after lazy expiry");
        HubHttpResponse nowOffline = fx.Patch("fan.provider", "tile", Vectors.ButtonItem(8), 2);
        T.ExpectError(nowOffline, 409, "provider_offline", "subsequent call reports provider_offline");
        T.Equal(J.I(T.Error(nowOffline), "leaseEpoch"), 2L, "provider_offline carries epoch");
        T.Equal(fx.Register("fan.provider").StatusCode, 200, "register re-leases expired provider");
        T.Equal(J.I(T.Json(fx.Register("fan.provider")), "leaseEpoch"), 3L, "register expired bumps epoch to 3");

        // online:true on an expired provider grants the next epoch.
        fx.SetNow(200.0);
        JsonElement reOnline = T.Json(fx.Online("fan.provider", "{\"online\":true}"));
        T.Equal(J.B(reOnline, "changed"), true, "online true after expiry changed");
        T.Equal(J.I(reOnline, "leaseEpoch"), 4L, "online true after register then expiry bumps epoch");
        T.Equal(J.D(reOnline, "leaseExpiresAt"), 210.0, "online true after expiry refreshes window");

        // Poll requires live lease and refreshes lastSeen.
        using var fx2 = new Fixture(leaseTtl: 10.0, start: 100.0);
        fx2.Deploy("dep", "fan.provider", 1, 0, new object[] { Vectors.SliderWithState("sws") });
        fx2.Register("fan.provider");
        fx2.SetNow(105.0);
        JsonElement poll1 = T.Json(fx2.Poll("fan.provider"));
        T.Equal(J.D(poll1, "leaseExpiresAt"), 115.0, "poll refreshes lease expiry");
        T.ExpectError(fx2.Poll("fan.provider", null, 0), 409, "superseded", "poll stale epoch");
        fx2.SetNow(115.001);
        T.ExpectError(fx2.Poll("fan.provider"), 409, "lease_expired", "poll expired lease rejected");
        T.Equal(J.B(Fixture.ProviderIn(fx2.Snap(), "fan.provider"), "online"), false, "poll expiry snapshot offline");
    }

    private static void DeploymentChangesResetRuntime()
    {
        // Upgrade and retire reset only the affected provider.
        using (var fx = new Fixture(leaseTtl: 1000.0, start: 100.0))
        {
            fx.Deploy("depA", "prov.a", 1, 0, new object[]
            {
                Vectors.SliderWithState("sws", 1, 40),
                Vectors.SliderRow("row", Vectors.Item("duty", "main", "v4.slider", 1, Vectors.SliderProps())),
            }, "A", 10);
            fx.Deploy("depB", "prov.b", 1, 0, new object[]
            {
                Vectors.SliderWithState("bsws", 1, 40),
                Vectors.Group("brow", "v4.slider_row",
                    Vectors.Item("bduty", "main", "v4.slider", 1, Vectors.SliderProps(30)),
                    Vectors.Item("btrail", "trail", "v4.slider_trailing_button", 1, Vectors.TrailingProps(false))),
            }, "B", 20);
            fx.Register("prov.a");
            fx.Register("prov.b");

            fx.Ingress("prov.a", Vectors.Toggle("sws", "wifi", "a1", true));
            fx.Ingress("prov.a", Vectors.Change("row", "duty", "ga", 45));

            fx.Ingress("prov.b", Vectors.Toggle("bsws", "wifi", "b1", true));
            fx.Ingress("prov.b", Vectors.Change("bsws", "duty", "gb", 45));
            fx.Ingress("prov.b", Vectors.Click("brow", "btrail", "b-click"));

            // Upgrade provider A: replaces groups; old group/item gone, tracker reset to new blueprint.
            fx.ManagerNow = 6000.0;
            DeploymentRecord rev2 = fx.Deploy("depA", "prov.a", 2, 1, new object[]
            {
                Vectors.Group("row2", "v4.slider_row",
                    Vectors.Item("duty2", "main", "v4.slider", 3, Vectors.SliderProps(55))),
                Vectors.ActionTile("tile", 4),
            }, "A2", 10);
            T.Equal(rev2.Revision, 2L, "upgrade persisted");
            JsonElement snapA = Fixture.ProviderIn(fx.Snap(), "prov.a");
            T.Equal(J.S(snapA, "title"), "A2", "upgrade snapshot title");
            string[] groupIds = J.A(snapA, "groups").Select(g => J.S(g, "id")).ToArray();
            T.Equal(string.Join(",", groupIds), "row2,tile", "upgrade replaces groups in blueprint order");
            JsonElement duty2 = Fixture.ItemIn(fx.Snap(), "row2", "duty2");
            T.Equal(J.I(duty2, "stateRev"), 3L, "upgrade resets to blueprint stateRev");
            T.Equal(J.D(J.O(duty2, "props"), "value"), 55.0, "upgrade resets to blueprint value");
            T.Check(!duty2.TryGetProperty("pending", out _), "new group has no pending");
            T.Check(!Fixture.ItemIn(fx.Snap(), "tile", "action").TryGetProperty("pending", out _),
                "new action tile no pending");

            T.Equal(J.A(T.Json(fx.Poll("prov.a")), "events").Length, 0, "upgrade clears provider A events and lanes");
            T.ExpectError(fx.Patch("prov.a", "sws", Vectors.StateButtonItem(2)), 404, "group_not_deployed",
                "removed group rejected after upgrade");
            T.ExpectError(fx.Patch("prov.a", "row", Vectors.Item("duty", "main", "v4.slider", 2, Vectors.SliderProps())),
                404, "group_not_deployed", "old group rejected after upgrade");
            T.ExpectError(fx.Patch("prov.a", "row2", Vectors.Item("duty", "main", "v4.slider", 4, Vectors.SliderProps())),
                404, "unknown_item", "removed item id rejected after upgrade");

            // Old static label from removed group can't be reintroduced on new tile baseline.
            T.Equal(fx.Patch("prov.a", "tile", Vectors.ButtonItem(5)).StatusCode, 200, "new tile patch accepted");
            T.Equal(J.I(Fixture.ItemIn(fx.Snap(), "tile", "action"), "stateRev"), 5L, "new tile state patched");
            fx.Deploy("depA", "prov.a", 3, 2, new object[]
            {
                Vectors.Group("row2", "v4.slider_row",
                    Vectors.Item("duty2", "main", "v4.slider", 3, Vectors.SliderProps(55))),
                Vectors.ActionTile("tile", 4),
            }, "A3", 10);
            T.Equal(J.I(Fixture.ItemIn(fx.Snap(), "tile", "action"), "stateRev"), 4L,
                "re-upgrade resets patched state to blueprint");
            T.ExpectError(fx.Patch("prov.a", "tile",
                    Vectors.Item("action", "action", "v4.button", 6, Vectors.ButtonProps("Renamed"))),
                422, "state_field_forbidden", "static baseline after re-upgrade is blueprint");

            // Provider B keeps pending/lane/events across every A change.
            T.Check(J.S(J.O(Fixture.ItemIn(fx.Snap(), "bsws", "wifi"), "pending"), "opId") == "b1",
                "provider B pending survives A upgrade");

            // Retire A: A groups/queue removed, registration stays, B untouched.
            long seqBeforeRetire = fx.Runtime.SnapshotSeq;
            fx.Manager.Retire("depA", new WinControlBar.Hub.Core.Models.RetireRequest { BaseRevision = 3 });
            T.Equal(fx.Runtime.SnapshotSeq, seqBeforeRetire + 1, "retire bumps seq once");
            JsonElement snapAfterRetire = fx.Snap();
            T.Check(snapAfterRetire.GetProperty("providers").EnumerateArray()
                    .All(p => p.GetProperty("id").GetString() != "prov.a"),
                "retired deployment provider removed from snapshot");
            T.Equal(snapAfterRetire.GetProperty("providers").GetArrayLength(), 1, "only B provider remains");
            T.ExpectError(fx.Patch("prov.a", "tile", Vectors.ButtonItem(7)), 404, "group_not_deployed",
                "retired deployment provider patch is group_not_deployed");
            T.ExpectError(fx.Runtime.PatchItem("prov.a", "tile", Vectors.Bytes(Vectors.ButtonItem(7)), null),
                404, "group_not_deployed", "retired provider still registered but undeployed");
            T.ExpectError(fx.Runtime.GetSnapshot("prov.a"), 404, "unknown_provider",
                "snapshot filter retired provider 404");
            V4ProviderStatus statusA = fx.Runtime.GetProviderStatuses().Single(s => s.Id == "prov.a");
            T.Equal(statusA.Registered, true, "retire keeps provider registration");
            T.Equal(statusA.Online, true, "retire keeps provider online");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "bsws", "wifi"), "pending"), "opId"), "b1",
                "B pending survives A retire");
            JsonElement bEvents = T.Json(fx.Poll("prov.b"));
            JsonElement[] bList = J.A(bEvents, "events");
            T.Equal(bList.Length, 3, "B queued events survive A upgrade and retire");
            T.Equal(string.Join(",", bList.Select(e => J.S(J.O(e, "event"), "type"))),
                "toggle,change,click", "B queued events keep original seq order");
            T.Equal(string.Join(",", bList.Select(e => J.I(e, "seq"))), "3,4,5", "B seqs unaffected by A events");
        }

        // Provider rebind on upgrade/rollback clears both old and new provider runtime state.
        using (var fx = new Fixture(leaseTtl: 1000.0, start: 100.0))
        {
            fx.Deploy("depA", "prov.a", 1, 0, new object[] { Vectors.SliderWithState("sws") }, "A", 10);
            fx.Deploy("depB", "prov.b", 1, 0, new object[] { Vectors.SliderWithState("bsws") }, "B", 20);
            fx.Register("prov.a", null, null);
            fx.Register("prov.b", null, null);
            fx.Register("prov.c", null, null);
            fx.Ingress("prov.a", Vectors.Toggle("sws", "wifi", "old-a", true));
            fx.Ingress("prov.b", Vectors.Toggle("bsws", "wifi", "keep-b", true));

            fx.ManagerNow = 6000.0;
            fx.Deploy("depA", "prov.c", 2, 1, new object[] { Vectors.SliderWithState("csws", 7, 55, true) }, "C", 10);
            T.Check(!Fixture.ItemIn(fx.Snap(), "csws", "wifi").TryGetProperty("pending", out _),
                "rebound provider starts with no pending");
            T.Equal(J.I(Fixture.ItemIn(fx.Snap(), "csws", "wifi"), "stateRev"), 7L,
                "rebound provider blueprint stateRev");
            T.Equal(J.B(J.O(Fixture.ItemIn(fx.Snap(), "csws", "wifi"), "props"), "checked"), true,
                "rebound provider blueprint initial checked");
            T.Equal(J.KeyList(Fixture.ProviderIn(fx.Snap(), "prov.c")), "groups,id,online,order,title",
                "rebound provider snapshot shape");
            T.Equal(J.B(Fixture.ProviderIn(fx.Snap(), "prov.c"), "online"), true, "rebound provider stays online");
            T.ExpectError(fx.Patch("prov.a", "sws", Vectors.StateButtonItem(2)), 404, "group_not_deployed",
                "old provider loses groups after rebind");
            T.Equal(fx.Poll("prov.a").StatusCode, 200, "old provider poll still authorized");
            T.Equal(J.A(T.Json(fx.Poll("prov.a")), "events").Length, 0, "old provider queue cleared on rebind");
            T.Equal(J.I(T.Json(fx.Poll("prov.c")), "leaseEpoch"), 1L, "new provider epoch unchanged by activation");
            T.Equal(J.A(T.Json(fx.Poll("prov.c")), "events").Length, 0, "new provider has no pending events");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "bsws", "wifi"), "pending"), "opId"), "keep-b",
                "third provider pending survives rebind");

            fx.ManagerNow = 7000.0;
            DeploymentRecord rolled = fx.Manager.Rollback("depA",
                new WinControlBar.Hub.Core.Models.RollbackRequest { BaseRevision = 2, ToRevision = 1 });
            T.Equal(rolled.Revision, 3L, "rebind rollback new revision");
            T.Equal(rolled.RollbackOf, 1L, "rebind rollback target");
            T.Equal(rolled.Blueprint.Provider.Id, "prov.a", "rollback returns to original provider");
            JsonElement snap = fx.Snap();
            T.Equal(J.I(Fixture.ItemIn(snap, "sws", "wifi"), "stateRev"), 1L,
                "rollback resets item to rev1 blueprint initial state");
            T.Check(!Fixture.ItemIn(snap, "sws", "wifi").TryGetProperty("pending", out _),
                "rollback clears pending");
            T.ExpectError(fx.Patch("prov.c", "csws", Vectors.StateButtonItem(8)), 404, "group_not_deployed",
                "rebound-away provider loses groups after rollback");
            T.Equal(J.A(T.Json(fx.Poll("prov.c")), "events").Length, 0, "rebound-away provider queue cleared");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "bsws", "wifi"), "pending"), "opId"), "keep-b",
                "other provider pending survives rebind rollback");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "sws", "wifi"), "props"), "label"), "WiFi",
                "static baseline restored on rollback");
            HubHttpResponse afterRollback = fx.Patch("prov.a", "sws", Vectors.StateButtonItem(2, true));
            T.Equal(J.S(T.Json(afterRollback), "result"), "accepted", "patch on original provider after rollback");
            T.Equal(J.S(J.O(Fixture.ItemIn(fx.Snap(), "bsws", "wifi"), "pending"), "opId"), "keep-b",
                "B pending still intact after later patches");
        }
    }
}
