using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinControlBar.App.Validation;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        RunValidTemplates();
        RunSpacerRules();
        RunTypedDefaults();
        RunStrictJson();
        RunGroupAndItemClosure();
        RunTextRules();
        RunGlyphEnumAndBool();
        RunSliderNumbers();
        RunTemplateSlotsAndCardinality();
        RunTrailingAndPrimitiveFields();
        RunEvents();
        RunCatalog();
        RunSharedFixture();

        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed, {_passed + _failed} total");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunValidTemplates()
    {
        Run("valid.all_compiled_templates_and_primitives", () =>
        {
            var sliderRow = Group("v4.slider_row", new JsonArray(
                SliderItem(),
                IconItem(),
                TrailingItem(new JsonObject
                {
                    ["mode"] = "toggle",
                    ["checked"] = true,
                    ["glyph"] = "\ue777",
                    ["enabled"] = true,
                }),
                Item("value", "value", "v4.text", new JsonObject
                {
                    ["text"] = "Line1\nLine2",
                    ["typography"] = "value",
                    ["tone"] = "secondary",
                    ["maxLines"] = 2,
                }, 3)));
            var parsed = ControlV4Validator.ParseGroup(Json(sliderRow));
            Check(parsed.Items.Count == 4, "slider_row item count");
            Check(parsed.Items[3].Props.Text == "Line1\nLine2", "text preserved");
            Check(parsed.Items[3].Props.MaxLines == 2, "maxLines parsed");

            var sliderState = ControlV4Validator.ParseGroup(Json(Group("v4.slider_with_state", new JsonArray(
                SliderItem(),
                Item("auto", "state", "v4.state_button", new JsonObject
                {
                    ["label"] = "Auto",
                    ["checked"] = true,
                    ["enabled"] = true,
                    ["busy"] = false,
                    ["variant"] = "standard",
                }, 4)))));
            Check(sliderState.Items[1].Props.Checked == true, "state button checked");

            var actionTile = ControlV4Validator.ParseGroup(Json(Group("v4.action_tile", new JsonArray(
                Item("action", "action", "v4.button", new JsonObject
                {
                    ["glyph"] = "\ue777",
                    ["label"] = "Reset",
                    ["variant"] = "subtle",
                    ["status"] = "ok",
                })))));
            Check(actionTile.Items[0].Props.Label == "Reset", "action button label");

            var splitItem = Item("boost", "action", "v4.split_state_button", new JsonObject
            {
                ["glyph"] = "\ue945",
                ["label"] = "Boost",
                ["checked"] = false,
                ["moreGlyph"] = "\ue70f",
                ["moreEnabled"] = true,
                ["enabled"] = true,
                ["busy"] = false,
            }, 9);
            splitItem["ackOpId"] = "3:18";
            var splitTile = ControlV4Validator.ParseGroup(Json(Group("v4.split_tile", new JsonArray(splitItem))));
            Check(splitTile.Items[0].StateRev == 9, "stateRev parsed");
            Check(splitTile.Items[0].AckOpId == "3:18", "ackOpId parsed");

            var info = ControlV4Validator.ParseGroup(Json(Group("v4.info_row", new JsonArray(
                IconItem(),
                Item("txt", "text", "v4.text", new JsonObject
                {
                    ["text"] = "Connected",
                    ["typography"] = "body",
                })))));
            Check(info.Items.Count == 2, "info_row count");

            var groups = ControlV4Validator.ParseGroups(Json(new JsonArray(Group(), Group(id: "fan2"))));
            Check(groups.Count == 2 && groups[1].Id == "fan2", "groups parse");
            try
            {
                ControlV4Validator.ValidateEvent(JsonDocument.Parse("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}").RootElement);
            }
            catch (Exception ex)
            {
                throw new Exception("ValidateEvent(JsonElement) failed", ex);
            }
        });
    }

    private static void RunTypedDefaults()
    {
        Run("typed.minimal_slider_defaults", () =>
        {
            var item = SliderItem(mutateProps: p =>
            {
                p.Remove("visible");
                p.Remove("enabled");
                p.Remove("busy");
                p.Remove("unit");
                p.Remove("showValue");
                p.Remove("automationName");
            });
            var parsed = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(item))));
            var props = parsed.Items[0].Props;
            Check(props.Visible == null && props.EffectiveVisible, "visible default");
            Check(props.Enabled == null && props.EffectiveEnabled, "enabled default");
            Check(props.Busy == null && !props.EffectiveBusy, "busy default");
            Check(props.ShowValue == null && props.EffectiveShowValue, "showValue default");
            Check(props.Min == 0 && props.Max == 100 && props.Step == 5 && props.Value == 40, "slider numbers");
        });

        Run("typed.trailing_moreEnabled_default", () =>
        {
            var trail = TrailingItem(new JsonObject
            {
                ["mode"] = "click",
                ["glyph"] = "\ue777",
            });
            var parsed = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(SliderItem(), trail))));
            Check(parsed.Items[1].Props.MoreEnabled == null && parsed.Items[1].Props.EffectiveMoreEnabled,
                "moreEnabled default");
        });
    }

    private static void RunSpacerRules()
    {
        Run("spacer.valid_width_grow_defaults_and_all_templates", () =>
        {
            var fixedRow = Group("v4.slider_row", new JsonArray(
                SliderItem(),
                SpacerItem(new JsonObject { ["width"] = 24 })));
            var parsed = ControlV4Validator.ParseGroup(Json(fixedRow));
            var gap = parsed.Items[1];
            Check(gap.Kind == "v4.spacer" && gap.Slot == "spacer", "spacer identity");
            Check(gap.Props.Width == 24 && gap.Props.EffectiveWidth == 24, "fixed width");
            Check(gap.Props.Grow == null && !gap.Props.EffectiveGrow, "grow default false");
            Check(gap.Props.Visible == null && gap.Props.EffectiveVisible, "visible default true");
            Check(gap.Props.Enabled == null && gap.Props.AutomationName == null, "no interactive/default fields");

            var growOnly = ControlV4Validator.ParseGroup(Json(Group("v4.action_tile", new JsonArray(
                Item("action", "action", "v4.button", new JsonObject { ["label"] = "Reset" }),
                SpacerItem(new JsonObject { ["grow"] = true })))));
            var fill = growOnly.Items[1];
            Check(fill.Props.Grow == true && fill.Props.EffectiveGrow, "grow true");
            Check(fill.Props.Width == null && fill.Props.EffectiveWidth == 0, "width optional default 0");

            var zeroGrow = ControlV4Validator.ParseGroup(Json(Group("v4.slider_row", new JsonArray(
                SliderItem(),
                SpacerItem(new JsonObject { ["width"] = 0, ["grow"] = true, ["visible"] = false })))));
            Check(zeroGrow.Items[1].Props.Width == 0 && zeroGrow.Items[1].Props.Grow == true &&
                  zeroGrow.Items[1].Props.EffectiveVisible == false, "width 0 + grow true accepted");

            var maxWidth = ControlV4Validator.ParseGroup(Json(Group("v4.slider_row", new JsonArray(
                SliderItem(),
                SpacerItem(new JsonObject { ["width"] = 480, ["grow"] = false })))));
            Check(maxWidth.Items[1].Props.Width == 480 && !maxWidth.Items[1].Props.EffectiveGrow, "width 480 max");

            var withState = ControlV4Validator.ParseGroup(Json(Group("v4.slider_with_state", new JsonArray(
                SliderItem(),
                Item("auto", "state", "v4.state_button", new JsonObject { ["label"] = "Auto", ["checked"] = false }),
                SpacerItem(new JsonObject { ["width"] = 1.5, ["visible"] = true })))));
            Check(withState.Items[2].Props.Width == 1.5, "slider_with_state spacer");

            var split = ControlV4Validator.ParseGroup(Json(Group("v4.split_tile", new JsonArray(
                Item("boost", "action", "v4.split_state_button", new JsonObject { ["label"] = "Boost", ["checked"] = false }),
                SpacerItem(new JsonObject { ["grow"] = true })))));
            Check(split.Items[1].Props.Grow == true, "split_tile spacer");

            var info = ControlV4Validator.ParseGroup(Json(Group("v4.info_row", new JsonArray(
                IconItem(),
                TextItem("t", "text", "OK"),
                SpacerItem(new JsonObject { ["width"] = 0, ["grow"] = true })))));
            Check(info.Items[2].Kind == "v4.spacer" && info.Items[2].Props.Grow == true, "info_row spacer");

            var five = Group("v4.slider_row", new JsonArray(
                SliderItem(),
                IconItem(),
                TrailingItem(new JsonObject { ["mode"] = "click", ["glyph"] = "\ue777" }),
                TextItem("value", "value", "40%"),
                SpacerItem(new JsonObject { ["grow"] = true })));
            var parsedFive = ControlV4Validator.ParseGroup(Json(five));
            Check(parsedFive.Items.Count == 5, "five items accepted");
            var six = Group("v4.slider_row", new JsonArray(
                SliderItem(), IconItem(id: "l1"), IconItem(id: "l2"), IconItem(id: "l3"),
                IconItem(id: "l4"), IconItem(id: "l5")));
            ExpectCode("too_many_items", () => ControlV4Validator.ParseGroup(Json(six)), "$.items");
        });

        Run("spacer.invalid_props_semantics_and_slots", () =>
        {
            JsonObject WithSpacer(JsonObject props, string slot = "spacer", string? template = null, JsonArray? items = null)
                => template == null
                    ? Group("v4.slider_row", items ?? new JsonArray(SliderItem(), SpacerItem(props, slot: slot)))
                    : Group(template, items ?? new JsonArray(SliderItem(), SpacerItem(props, slot: slot)));

            ExpectCode("invalid_spacer", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject()))),
                "$.items[1].props");
            ExpectCode("invalid_spacer", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject
            {
                ["width"] = 0,
                ["grow"] = false,
            }))), "$.items[1].props");
            ExpectCode("invalid_spacer", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject
            {
                ["width"] = 0,
            }))), "$.items[1].props");
            foreach (double width in new[] { -1.0, 480.0001, 481.0 })
            {
                ExpectCode("value_out_of_range", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject
                {
                    ["width"] = width,
                }))), "$.items[1].props.width");
            }
            foreach (JsonNode? width in new JsonNode?[] { true, "8" })
            {
                ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject
                {
                    ["width"] = width,
                }))), "$.items[1].props.width");
            }
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(WithSpacer(new JsonObject { ["width"] = 8 })).Replace("\"width\":8", "\"width\":1e400")),
                "$.items[1].props.width");
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup(
                Json(WithSpacer(new JsonObject { ["width"] = 8 })).Replace("\"width\":8", "\"width\":NaN")), "$");
            foreach (JsonNode? grow in new JsonNode?[] { 1, "true", null })
            {
                ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(WithSpacer(new JsonObject
                {
                    ["width"] = 8,
                    ["grow"] = grow,
                }))), "$.items[1].props.grow");
            }
            foreach (var (key, value) in new (string, JsonNode?)[]
            {
                ("glyph", "\ue777"), ("automationName", "gap"), ("enabled", true), ("busy", false),
                ("status", "ok"), ("checked", true), ("label", "gap"),
            })
            {
                var props = new JsonObject { ["width"] = 8 };
                props[key] = value;
                ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(WithSpacer(props))),
                    "$.items[1].props." + key);
            }
            // Spacer only fits the optional `spacer` slot.
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group("v4.slider_row",
                new JsonArray(SliderItem(), SpacerItem(new JsonObject { ["grow"] = true }, slot: "main"))))),
                "$.items[1].kind");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group("v4.action_tile",
                new JsonArray(
                    Item("action", "action", "v4.button", new JsonObject { ["label"] = "Reset" }),
                    SpacerItem(new JsonObject { ["grow"] = true }, slot: "badge"))))), "$.items[1].kind");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), SpacerItem(new JsonObject { ["grow"] = true }, slot: "text"))))),
                "$.items[1].kind");
            ExpectCode("duplicate_slot", () => ControlV4Validator.ParseGroup(Json(Group("v4.slider_row",
                new JsonArray(SliderItem(), SpacerItem(new JsonObject { ["grow"] = true }, id: "gap1"),
                    SpacerItem(new JsonObject { ["width"] = 8 }, id: "gap2"))))), "$.items[2].slot");
        });
    }

    private static void RunStrictJson()
    {
        Run("json.duplicate_key_top_level", () =>
            ExpectCode("duplicate_key", () => ControlV4Validator.ParseGroup(
                "{\"id\":\"fan\",\"id\":\"fan2\",\"title\":\"x\",\"template\":\"v4.slider_row\",\"items\":[]}"),
                "$.id"));

        Run("json.duplicate_key_nested_reports_key_path", () =>
            ExpectCode("duplicate_key", () => ControlV4Validator.ParseGroup(
                "{\"id\":\"fan\",\"title\":\"x\",\"template\":\"v4.slider_row\",\"items\":[{\"id\":\"duty\",\"slot\":\"main\",\"kind\":\"v4.slider\",\"stateRev\":1,\"props\":{\"min\":0,\"min\":1,\"max\":100,\"step\":5,\"value\":40}}]}"),
                "$.min"));

        Run("json.duplicate_key_after_escape_decode", () =>
            ExpectCode("duplicate_key", () => ControlV4Validator.ParseGroup(
                "{\"id\":\"fan\",\"\\u0069d\":\"fan2\"}"), "$.id"));

        Run("json.nan_literal", () =>
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup("{\"x\":NaN}"), "$"));
        Run("json.infinity_literal", () =>
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup("{\"x\":Infinity}"), "$"));
        Run("json.negative_infinity_literal", () =>
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup("{\"x\":-Infinity}"), "$"));

        Run("json.invalid_utf8", () =>
            ExpectCode("invalid_json", () => ControlV4Validator.ParseGroup(new byte[] { 0xff }), "$"));

        Run("json.utf8_bom_rejected", () =>
            ExpectCode("invalid_json", () => ControlV4Validator.ParseGroup(
                new byte[] { 0xef, 0xbb, 0xbf, (byte)'{', (byte)'}' }), "$"));

        Run("json.bad_syntax_variants", () =>
        {
            string[] bad =
            {
                "",
                " ",
                "{\"a\":1,}",
                "[1,]",
                "{\"a\":01}",
                "{\"a\":.5}",
                "{\"a\":1.}",
                "{\"a\":1e}",
                "{\"a\":+1}",
                "{\"a\":\"x\" \"b\":1}",
                "{\"a\":'x'}",
                "{\"a\":\"line\nbreak\"}",
                "{\"a\":\"\\q\"}",
                "{\"a\":\"\\u12\"}",
                "{\"a\":true} trailing",
                "// comment\n{}",
            };
            foreach (string item in bad)
                ExpectCode("invalid_json", () => ControlV4Validator.ParseGroup(item), "$");
        });

        Run("json.depth16_boundary_allowed_then_schema_checked", () =>
        {
            string nested16 = new string('[', 16) + "0" + new string(']', 16);
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(nested16), "$");
        });

        Run("json.depth17_scalar", () =>
            ExpectCode("too_deep", () => ControlV4Validator.ParseGroup(
                new string('[', 17) + "0" + new string(']', 17)), "$"));

        Run("json.depth18_like_reference", () =>
            ExpectCode("too_deep", () => ControlV4Validator.ParseGroup(
                new string('[', 18) + "0" + new string(']', 18)), "$"));

        Run("json.empty_arrays_nested18", () =>
            ExpectCode("too_deep", () => ControlV4Validator.ParseGroup(
                new string('[', 18) + new string(']', 18)), "$"));

        Run("json.very_deep_fails_closed_without_overflow", () =>
            ExpectCode("too_deep", () => ControlV4Validator.ParseGroup(
                new string('[', 5000) + "0" + new string(']', 5000)), "$"));

        Run("json.group_frame_limit_plus_one", () =>
            ExpectCode("frame_too_large", () => ControlV4Validator.ParseGroup(
                new byte[ControlV4Validator.MaxFrameBytes + 1]), "$"));

        Run("json.group_frame_limit_exact_is_not_size_error", () =>
            ExpectCode("invalid_json", () => ControlV4Validator.ParseGroup(
                new byte[ControlV4Validator.MaxFrameBytes]), "$"));

        Run("json.catalog_limit_plus_one", () =>
            ExpectCode("frame_too_large", () => ControlV4Validator.ParseCatalog(
                new byte[ControlV4Validator.MaxCatalogBytes + 1]), "$"));

        Run("json.catalog_exact_limit_valid_padding", () =>
        {
            string raw = Json(ValidCatalog());
            int pad = ControlV4Validator.MaxCatalogBytes - Encoding.UTF8.GetByteCount(raw);
            Check(pad > 0, "catalog padding positive");
            var parsed = ControlV4Validator.ParseCatalog(raw + new string(' ', pad));
            Check(parsed.SchemaVersion == 4, "catalog at exact limit parsed");
            ExpectCode("frame_too_large", () => ControlV4Validator.ParseCatalog(
                raw + new string(' ', pad + 1)), "$");
        });

        Run("json.string_overload_rejects_lone_surrogate", () =>
        {
            string bad = "{\"id\":\"" + new string('\ud800', 1) + "\"}";
            ExpectCode("invalid_json", () => ControlV4Validator.ParseGroup(bad), "$");
        });
    }

    private static void RunGroupAndItemClosure()
    {
        Run("group.unknown_fields", () =>
        {
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g["xaml"] = "<x/>"))), "$.xaml");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g =>
                ((JsonObject)((JsonArray)g["items"]!)[0]!)["url"] = "http://x"))), "$.items[0].url");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g =>
                ((JsonObject)((JsonObject)((JsonArray)g["items"]!)[0]!)["props"]!)["style"] = "x"))), "$.items[0].props.style");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g =>
                ((JsonObject)((JsonObject)((JsonArray)g["items"]!)[0]!)["props"]!)["script"] = "x"))), "$.items[0].props.script");
        });

        Run("group.missing_fields", () =>
        {
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g.Remove("template")))), "$.template");
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g.Remove("title")))), "$.title");
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g.Remove("items")))), "$.items");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup("[]"), "$");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup("null"), "$");
        });

        Run("group.ids_and_stateRev", () =>
        {
            ExpectCode("invalid_id", () => ControlV4Validator.ParseGroup(Json(Group(id: "Bad"))), "$.id");
            ExpectCode("invalid_id", () => ControlV4Validator.ParseGroup(Json(Group(id: "a" + new string('b', 48)))), "$.id");
            ExpectCode("invalid_id", () => ControlV4Validator.ParseGroup(Json(Group(id: "a\nb"))), "$.id");
            ExpectCode("invalid_id", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g["id"] = 7))), "$.id");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["stateRev"] = -1))))), "$.items[0].stateRev");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["stateRev"] = true))))), "$.items[0].stateRev");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"stateRev\":1", "\"stateRev\":1.0")), "$.items[0].stateRev");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["stateRev"] = "1"))))), "$.items[0].stateRev");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"stateRev\":1", "\"stateRev\":9223372036854775808")), "$.items[0].stateRev");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"stateRev\":1", "\"stateRev\":9223372036854775807.0")), "$.items[0].stateRev");
        });

        Run("item.ids_slots_kind_ackOpId", () =>
        {
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["ackOpId"] = "bad id"))))), "$.items[0].ackOpId");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["ackOpId"] = 3))))), "$.items[0].ackOpId");
            ExpectCode("invalid_id", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(id: "Duty"))))), "$.items[0].id");
            ExpectCode("invalid_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(slot: "Bad"))))), "$.items[0].slot");
            ExpectCode("invalid_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(slot: "main2_extra_long_slot"))))), "$.items[0].slot");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["kind"] = "v4.evil"))))), "$.items[0].kind");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateItem: i => i["kind"] = 1))))), "$.items[0].kind");
        });

        Run("item.stateRev_max_long_valid", () =>
        {
            var parsed = ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"stateRev\":1", "\"stateRev\":9223372036854775807"));
            Check(parsed.Items[0].StateRev == long.MaxValue, "max stateRev");
        });

        Run("item.ackOpId_valid_charset", () =>
        {
            var item = SliderItem(mutateItem: i => i["ackOpId"] = "Az09:_.-x");
            var parsed = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(item))));
            Check(parsed.Items[0].AckOpId == "Az09:_.-x", "ack charset");
        });
    }

    private static void RunTextRules()
    {
        Run("text.title_rejects_controls_and_bidi", () =>
        {
            string[] bad =
            {
                "a\nb", "a\tb", "a\rb", "a\0b", "a" + '\u202e' + "b",
                "a" + '\u061c' + "b", "a" + '\u200e' + "b", "a" + '\u200f' + "b",
                "a" + '\u202a' + "b", "a" + '\u2066' + "b", "a" + '\u2069' + "b",
                "a" + '\u0085' + "b", "a" + '\u2028' + "b", "a" + '\u2029' + "b",
            };
            foreach (string title in bad)
                ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(title: title))), "$.title");
        });

        Run("text.title_length_limit_codepoints", () =>
        {
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(Json(Group(title: new string('x', 65)))), "$.title");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(title: ""))), "$.title");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(
                Json(Group(title: new string('x', 65) + "\n"))), "$.title");
            var okAscii = ControlV4Validator.ParseGroup(Json(Group(title: new string('x', 64))));
            Check(okAscii.Title.Length == 64, "64 title");
            var okSpace = ControlV4Validator.ParseGroup(Json(Group(title: " ")));
            Check(okSpace.Title == " ", "space title allowed");
        });

        Run("text.surrogate_pair_counts_as_one_scalar", () =>
        {
            string emoji = char.ConvertFromUtf32(0x1F600);
            var parsed = ControlV4Validator.ParseGroup(Json(Group(title: string.Concat(Enumerable.Repeat(emoji, 64)))));
            Check(parsed.Title.Length > 64, "typed string uses UTF-16");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(
                Json(Group(title: string.Concat(Enumerable.Repeat(emoji, 65))))), "$.title");
        });

        Run("text.lone_surrogate_escape_rejected_as_text", () =>
        {
            string raw = Json(Group(title: "x")).Replace("\"title\":\"x\"", "\"title\":\"\\ud800\"");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(raw), "$.title");
        });

        Run("text.automationName_newline_and_limit", () =>
        {
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["automationName"] = "a\nb"))))), "$.items[0].props.automationName");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["automationName"] = new string('x', 129)))))), "$.items[0].props.automationName");
            var ok = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["automationName"] = new string('x', 128))))));
            Check(ok.Items[0].Props.AutomationName!.Length == 128, "128 automationName");
        });

        Run("text.text_allows_only_lf_inside_text_prop", () =>
        {
            JsonObject InfoText(string content) => Group("v4.info_row", new JsonArray(
                IconItem(),
                Item("t", "text", "v4.text", new JsonObject { ["text"] = content })));
            var ok = ControlV4Validator.ParseGroup(Json(InfoText("a\nb")));
            Check(ok.Items[1].Props.Text == "a\nb", "LF allowed");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(InfoText("a\rb"))), "$.items[1].props.text");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(InfoText("a\r\nb"))), "$.items[1].props.text");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(InfoText("a\tb"))), "$.items[1].props.text");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(Json(InfoText(new string('x', 513)))), "$.items[1].props.text");
            var ok512 = ControlV4Validator.ParseGroup(Json(InfoText(new string('x', 512))));
            Check(ok512.Items[1].Props.Text!.Length == 512, "512 text");
        });

        Run("text.statusText_and_unit_limits", () =>
        {
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["statusText"] = new string('x', 33)))))), "$.items[0].props.statusText");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["unit"] = new string('x', 33)))))), "$.items[0].props.unit");
        });
    }

    private static void RunGlyphEnumAndBool()
    {
        Run("glyph.allowed_and_invalid", () =>
        {
            var ok = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(), IconItem(mutateProps: p => p["glyph"] = "\ue735")))));
            Check(ok.Items[1].Props.Glyph == "\ue735", "glyph parsed");
            foreach (string glyph in new[] { "C:\\font.ttf", "\ue000", "", "\ue9ca\ue9ca", "A" })
            {
                ExpectCode("invalid_glyph", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                    IconItem(mutateProps: p => p["glyph"] = glyph))))), "$.items[0].props.glyph");
            }
            ExpectCode("invalid_glyph", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                IconItem(mutateProps: p => p["glyph"] = 123))))), "$.items[0].props.glyph");
        });

        Run("button.requires_label_or_glyph", () =>
        {
            JsonObject Button(JsonObject props) => Group("v4.action_tile", new JsonArray(
                Item("a", "action", "v4.button", props)));
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Button(new JsonObject
            {
                ["enabled"] = true,
            }))), "$.items[0].props.label");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Button(new JsonObject
            {
                ["label"] = "",
            }))), "$.items[0].props.label");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Button(new JsonObject
            {
                ["glyph"] = "\ue777",
                ["label"] = "",
            }))), "$.items[0].props.label");
            var glyphOnly = ControlV4Validator.ParseGroup(Json(Button(new JsonObject { ["glyph"] = "\ue777" })));
            Check(glyphOnly.Items[0].Props.Glyph == "\ue777" && glyphOnly.Items[0].Props.Label == null, "glyph only");
            var labelOnly = ControlV4Validator.ParseGroup(Json(Button(new JsonObject { ["label"] = "OK" })));
            Check(labelOnly.Items[0].Props.Label == "OK", "label only");
        });

        Run("bool.strict_no_numeric_masquerade", () =>
        {
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["enabled"] = 1))))), "$.items[0].props.enabled");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["visible"] = 0))))), "$.items[0].props.visible");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["busy"] = "false"))))), "$.items[0].props.busy");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["showValue"] = 1))))), "$.items[0].props.showValue");
        });

        Run("enum.status_variant_and_errorCode", () =>
        {
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["status"] = "hacked"))))), "$.items[0].props.status");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["status"] = 1))))), "$.items[0].props.status");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["errorCode"] = "BAD CODE"))))), "$.items[0].props.errorCode");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["errorCode"] = new string('a', 33)))))), "$.items[0].props.errorCode");
            var ok = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["status"] = "warning";
                    p["statusText"] = "限速";
                    p["errorCode"] = "fan.busy-1";
                })))));
            Check(ok.Items[0].Props.ErrorCode == "fan.busy-1", "errorCode parsed");
        });
    }

    private static void RunSliderNumbers()
    {
        Run("slider.reference_bad_vectors", () =>
        {
            var bad = new (Action<JsonObject> patch, string code)[]
            {
                (p => { p["min"] = 100; p["max"] = 100; }, "value_out_of_range"),
                (p => { p["min"] = 100; p["max"] = 0; }, "value_out_of_range"),
                (p => p["step"] = 0, "value_out_of_range"),
                (p => p["step"] = -5, "value_out_of_range"),
                (p => p["value"] = 101, "value_out_of_range"),
                (p => p["value"] = 42, "not_quantized"),
                (p => p["min"] = "0", "invalid_number"),
                (p => p["max"] = true, "invalid_number"),
                (p => p["value"] = 1e12, "invalid_number"),
            };
            foreach (var (patch, code) in bad)
            {
                ExpectCode(code, () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                    SliderItem(mutateProps: patch))))));
            }
        });

        Run("slider.missing_required_numeric_fields", () =>
        {
            foreach (string key in new[] { "min", "max", "step", "value" })
                ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                    SliderItem(mutateProps: p => p.Remove(key)))))), "$.items[0].props." + key);
        });

        Run("slider.nonfinite_and_overflow_numeric_values", () =>
        {
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"value\":40", "\"value\":NaN")), "$");
            ExpectCode("non_finite_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"value\":40", "\"value\":Infinity")), "$");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"value\":40", "\"value\":1e400")), "$.items[0].props.value");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["value"] = 1_000_000_001))))), "$.items[0].props.value");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p => p["min"] = -1_000_000_001))))), "$.items[0].props.min");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"min\":0", "\"min\":true")), "$.items[0].props.min");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(
                Json(Group()).Replace("\"step\":5", "\"step\":null")), "$.items[0].props.step");
        });

        Run("slider.boundaries_and_decimal_quantization", () =>
        {
            var decimalOk = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = 0.1;
                    p["max"] = 0.3;
                    p["step"] = 0.1;
                    p["value"] = 0.3;
                })))));
            Check(decimalOk.Items[0].Props.Value == 0.3, "decimal 0.3");
            var negativeOk = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = -100;
                    p["max"] = 100;
                    p["step"] = 25;
                    p["value"] = -25;
                })))));
            Check(negativeOk.Items[0].Props.Min == -100, "negative min");
            var nearTolerance = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = 0;
                    p["max"] = 1;
                    p["step"] = 1e8;
                    p["value"] = 1e-7;
                })))));
            Check(nearTolerance.Items[0].Props.Value == 1e-7, "within quantization tolerance");
        });

        Run("slider.subnormal_step_fails_closed", () =>
        {
            ExpectCode("not_quantized", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = 0;
                    p["max"] = 1;
                    p["step"] = double.Epsilon;
                    p["value"] = 0.5;
                }))))));
        });

        Run("slider.quantization_ratio_tolerance", () =>
        {
            var ok = ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = 0;
                    p["max"] = 100;
                    p["step"] = 1e9;
                    p["value"] = 0.5;
                })))));
            Check(ok.Items[0].Props.Value == 0.5, "within 1e-9 ratio tolerance");
            ExpectCode("not_quantized", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["min"] = 0;
                    p["max"] = 1;
                    p["step"] = 1e8;
                    p["value"] = 0.5;
                }))))));
        });
    }

    private static void RunTemplateSlotsAndCardinality()
    {
        Run("template.unknown_invalid_slot_and_invalid_kind", () =>
        {
            ExpectCode("unknown_template", () => ControlV4Validator.ParseGroup(Json(Group(template: "xaml.custom"))), "$.template");
            ExpectCode("unknown_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(slot: "oops"))))), "$.items[0].slot");
            ExpectCode("invalid_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(slot: "Bad"))))), "$.items[0].slot");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                IconItem(slot: "main"))))), "$.items[0].kind");
            ExpectCode("unknown_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                IconItem(slot: "badslot"))))), "$.items[0].slot");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseGroup(Json(Group("v4.action_tile", new JsonArray(
                SliderItem(id: "a", slot: "action"))))), "$.items[0].kind");
        });

        Run("template.missing_and_duplicate_slots_ids", () =>
        {
            ExpectCode("missing_slot", () => ControlV4Validator.ParseGroup(Json(Group("v4.slider_with_state",
                new JsonArray(SliderItem())))), "$.items.state");
            ExpectCode("duplicate_slot", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(id: "a"), SliderItem(id: "b"))))), "$.items[1].slot");
            ExpectCode("duplicate_id", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(id: "x"), IconItem(id: "x"))))), "$.items[1].id");
            ExpectCode("duplicate_id", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(id: "duty"), SliderItem(id: "duty", slot: "main"))))), "$.items[1].id");
        });

        Run("template.item_cardinality", () =>
        {
            ExpectCode("too_many_items", () => ControlV4Validator.ParseGroup(Json(Group("v4.slider_row", new JsonArray(
                SliderItem(), IconItem(id: "l1"), IconItem(id: "l2"), IconItem(id: "l3"), IconItem(id: "l4"),
                IconItem(id: "l5"))))), "$.items");
            ExpectCode("too_many_items", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray()))), "$.items");
            ExpectCode("too_many_items", () => ControlV4Validator.ParseGroup(Json(Group(mutate: g => g["items"] = "x"))), "$.items");
        });

        Run("template.groups_count_duplicate_and_empty", () =>
        {
            var groups = new JsonArray();
            for (int i = 0; i < ControlV4Validator.MaxGroupsTotal + 1; i++)
                groups.Add(Group(id: "g" + i));
            ExpectCode("too_many_groups", () => ControlV4Validator.ParseGroups(Json(groups)), "$.groups");

            var groups64 = new JsonArray();
            for (int i = 0; i < ControlV4Validator.MaxGroupsTotal; i++)
                groups64.Add(Group(id: "g" + i));
            var parsed64 = ControlV4Validator.ParseGroups(Json(groups64));
            Check(parsed64.Count == 64, "64 groups accepted");

            ExpectCode("duplicate_id", () => ControlV4Validator.ParseGroups(Json(new JsonArray(Group(), Group()))), "$.groups[1].id");
            Check(ControlV4Validator.ParseGroups("[]").Count == 0, "empty groups accepted");
            ExpectCode("too_many_groups", () => ControlV4Validator.ParseGroups("{}"), "$.groups");
        });

        Run("api.validate_groups_and_item_jsonElement", () =>
        {
            using var groupsDoc = JsonDocument.Parse(Json(new JsonArray(Group(), Group(id: "fan2"))));
            var groups = ControlV4Validator.ValidateGroups(groupsDoc.RootElement);
            Check(groups.Count == 2 && groups[1].Id == "fan2", "ValidateGroups(JsonElement)");
            using var badGroupsDoc = JsonDocument.Parse("{}");
            ExpectCode("too_many_groups", () => ControlV4Validator.ValidateGroups(badGroupsDoc.RootElement), "$.groups");

            using var itemDoc = JsonDocument.Parse(Json(SliderItem()));
            var item = ControlV4Validator.ValidateItem(itemDoc.RootElement, "v4.slider_row", "$.item");
            Check(item.Id == "duty" && item.StateRev == 1, "ValidateItem(JsonElement)");
            ExpectCode("unknown_slot",
                () => ControlV4Validator.ValidateItem(itemDoc.RootElement, "v4.info_row", "$.item"), "$.item.slot");
        });
    }

    private static void RunTrailingAndPrimitiveFields()
    {
        Run("trailing.mode_and_checked_rules", () =>
        {
            JsonObject GroupWithTrailing(JsonObject trailing)
                => Group(items: new JsonArray(SliderItem(), IconItem(id: "lead"), trailing, TextItem("value", "value", "Line1\nLine2")));
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["mode"] = "toggle", ["glyph"] = "\ue777" })))), "$.items[2].props.checked");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["mode"] = "click", ["checked"] = false, ["glyph"] = "\ue777" })))), "$.items[2].props.checked");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["mode"] = "toggle", ["checked"] = 1, ["glyph"] = "\ue777" })))), "$.items[2].props.checked");
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["mode"] = "toggle", ["checked"] = true })))), "$.items[2].props.glyph");
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["checked"] = true, ["glyph"] = "\ue777" })))), "$.items[2].props.mode");
            var click = ControlV4Validator.ParseGroup(Json(GroupWithTrailing(
                TrailingItem(new JsonObject { ["mode"] = "click", ["glyph"] = "\ue777" }))));
            Check(click.Items[2].Props.Mode == "click" && click.Items[2].Props.Checked == null, "click trailing");
        });

        Run("text_and_icon.props_rules", () =>
        {
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), Item("t", "text", "v4.text", new JsonObject()))))), "$.items[1].props.text");
            ExpectCode("missing_field", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(Item("lead", "lead", "v4.icon", new JsonObject()), TextItem("t", "text", "x"))))), "$.items[0].props.glyph");
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), TextItem("t", "text", "x", typography: "h1"))))), "$.items[1].props.typography");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), TextItem("t", "text", "x", maxLines: 0))))), "$.items[1].props.maxLines");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), TextItem("t", "text", "x", maxLines: 4))))), "$.items[1].props.maxLines");
            ExpectCode("invalid_number", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(), TextItem("t", "text", "x", maxLines: true))))), "$.items[1].props.maxLines");
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(mutateProps: p => p["size"] = "huge"), TextItem("t", "text", "x"))))), "$.items[0].props.size");
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseGroup(Json(Group("v4.info_row",
                new JsonArray(IconItem(mutateProps: p => p["tone"] = "neon"), TextItem("t", "text", "x"))))), "$.items[0].props.tone");
            var ok = ControlV4Validator.ParseGroup(Json(Group("v4.info_row", new JsonArray(
                IconItem(mutateProps: p =>
                {
                    p["size"] = "large";
                    p["tone"] = "accent";
                    p["automationName"] = "Lead";
                }),
                TextItem("t", "text", "x", typography: "caption", maxLines: 3)))));
            Check(ok.Items[1].Props.MaxLines == 3, "maxLines parsed");
        });

        Run("props.unknown_field_precedes_known_type_checks", () =>
        {
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group(items: new JsonArray(
                SliderItem(mutateProps: p =>
                {
                    p["visible"] = "bad";
                    p["style"] = "x";
                }))))), "$.items[0].props.style");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseGroup(Json(Group("v4.action_tile", new JsonArray(
                Item("a", "action", "v4.button", new JsonObject
                {
                    ["label"] = "A",
                    ["busy"] = true,
                }))))), "$.items[0].props.busy");
        });
    }

    private static void RunEvents()
    {
        Run("events.valid_all_types", () =>
        {
            var click = ControlV4Validator.ParseEvent("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}");
            Check(click.Type == "click" && click.OpId == "1:2" && click.ToggleValue == null && click.NumericValue == null, "click");
            var more = ControlV4Validator.ParseEvent("{\"schemaVersion\":4,\"type\":\"more\",\"groupId\":\"fan\",\"itemId\":\"boost\",\"opId\":\"1:2\"}");
            Check(more.Type == "more", "more");
            var toggle = ControlV4Validator.ParseEvent("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"fan\",\"itemId\":\"wifi\",\"opId\":\"1:2\",\"value\":true}");
            Check(toggle.ToggleValue == true, "toggle");
            var change = ControlV4Validator.ParseEvent("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"value\":35.5}");
            Check(change.NumericValue == 35.5 && change.OpId == null && change.GestureId == "g1", "change");
            var commit = ControlV4Validator.ParseEvent("{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"opId\":\"1:3\",\"value\":40}");
            Check(commit.NumericValue == 40 && commit.OpId == "1:3", "commit");
        });

        Run("events.reference_invalid_vectors", () =>
        {
            var bad = new (string json, string code)[]
            {
                ("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"fan\",\"itemId\":\"wifi\",\"opId\":\"1:2\",\"value\":1}", "invalid_type"),
                ("{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"fan\",\"itemId\":\"wifi\",\"opId\":\"1:2\"}", "missing_field"),
                ("{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\",\"value\":true}", "unknown_field"),
                ("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"opId\":\"1:2\",\"value\":1}", "unknown_field"),
                ("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"opId\":\"1:2\",\"value\":1}", "missing_field"),
                ("{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"value\":1}", "missing_field"),
                ("{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"value\":1e400}", "invalid_number"),
                ("{\"schemaVersion\":3,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}", "invalid_version"),
                ("{\"schemaVersion\":4,\"type\":\"script\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}", "invalid_enum"),
            };
            foreach (var (json, code) in bad)
                ExpectCode(code, () => ControlV4Validator.ParseEvent(json), PathForEvent(code));
        });

        Run("events.type_and_shape_errors", () =>
        {
            ExpectCode("invalid_type", () => ControlV4Validator.ParseEvent("[]"), "$");
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseEvent("{\"schemaVersion\":4}"), "$.type");
            ExpectCode("invalid_enum", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":1,\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}"), "$.type");
            ExpectCode("missing_field", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\"}"), "$.opId");
            ExpectCode("invalid_version", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4.0,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}"), "$.schemaVersion");
            ExpectCode("invalid_version", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":true,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\"}"), "$.schemaVersion");
        });

        Run("events.ids_opid_gesture_and_extra_fields", () =>
        {
            ExpectCode("invalid_id", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"Bad\",\"itemId\":\"reset\",\"opId\":\"1:2\"}"), "$.groupId");
            ExpectCode("invalid_id", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"Bad\",\"opId\":\"1:2\"}"), "$.itemId");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"bad id\"}"), "$.opId");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"change\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g 1\",\"value\":1}"), "$.gestureId");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"toggle\",\"groupId\":\"fan\",\"itemId\":\"wifi\",\"opId\":\"1:2\",\"value\":true,\"gestureId\":\"g1\"}"), "$.gestureId");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseEvent(
                "{\"schemaVersion\":4,\"type\":\"click\",\"groupId\":\"fan\",\"itemId\":\"reset\",\"opId\":\"1:2\",\"extra\":1}"), "$.extra");
        });

        Run("events.numeric_value_rules", () =>
        {
            CheckNumericEvents();
        });
    }

    private static string? PathForEvent(string code) => code switch
    {
        "missing_field" => null,
        "invalid_number" => "$.value",
        "invalid_version" => "$.schemaVersion",
        "invalid_enum" => "$.type",
        _ => null,
    };

    private static void CheckNumericEvents()
    {
        foreach (string value in new[] { "true", "\"40\"", "null", "1e400", "-1e400", "1000000001" })
        {
            string json = "{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"opId\":\"1:3\",\"value\":" + value + "}";
            ExpectCode("invalid_number", () => ControlV4Validator.ParseEvent(json), "$.value");
        }
        ExpectCode("non_finite_number", () => ControlV4Validator.ParseEvent(
            "{\"schemaVersion\":4,\"type\":\"commit\",\"groupId\":\"fan\",\"itemId\":\"duty\",\"gestureId\":\"g1\",\"opId\":\"1:3\",\"value\":NaN}"), "$");
    }

    private static void RunCatalog()
    {
        Run("catalog.valid_minimal_and_full", () =>
        {
            var min = ControlV4Validator.ParseCatalog(Json(ValidCatalog()));
            Check(min.SchemaVersion == 4 && min.CatalogVersion == "2026.12.27.1", "catalog header");
            Check(min.Primitives.ContainsKey("v4.slider") && min.Templates.ContainsKey("v4.slider_row"), "catalog tables");
            var full = Json(ValidCatalog(c =>
            {
                var prim = (JsonObject)c["primitives"]!;
                prim["v4.button"] = new JsonObject { ["kernel"] = "button" };
                prim["v4.state_button"] = new JsonObject { ["kernel"] = "state_button" };
                prim["v4.split_state_button"] = new JsonObject { ["kernel"] = "split_state_button" };
                prim["v4.text"] = new JsonObject { ["kernel"] = "text" };
                prim["v4.slider_trailing_button"] = new JsonObject { ["kernel"] = "slider_trailing_button" };
                prim["v4.spacer"] = new JsonObject { ["kernel"] = "spacer" };
                var templates = (JsonObject)c["templates"]!;
                templates["v4.action_tile"] = TemplateNode(("action", true, new[] { "v4.button", "v4.state_button" }));
                templates["v4.split_tile"] = TemplateNode(("action", true, new[] { "v4.split_state_button" }));
                templates["v4.info_row"] = TemplateNode(("lead", true, new[] { "v4.icon" }), ("text", true, new[] { "v4.text" }));
                templates["v4.slider_with_state"] = TemplateNode(("main", true, new[] { "v4.slider" }), ("state", true, new[] { "v4.state_button" }));
            }));
            var parsedFull = ControlV4Validator.ParseCatalog(full);
            Check(parsedFull.Primitives.Count == 8 && parsedFull.Templates.Count == 5, "full catalog");
            var viaElement = ControlV4Validator.ValidateCatalog(JsonDocument.Parse(full).RootElement);
            Check(viaElement.Primitives.Count == 8, "catalog via JsonElement");
        });

        Run("catalog.closed_fields_and_version", () =>
        {
            ExpectCode("unknown_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["xaml"] = "<x/>"))), "$.xaml");
            ExpectCode("missing_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c.Remove("catalogVersion")))), "$.catalogVersion");
            ExpectCode("invalid_version", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["schemaVersion"] = 3))), "$.schemaVersion");
            ExpectCode("invalid_version", () => ControlV4Validator.ParseCatalog(
                Json(ValidCatalog()).Replace("\"schemaVersion\":4", "\"schemaVersion\":4.0")), "$.schemaVersion");
            ExpectCode("invalid_version", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["schemaVersion"] = true))), "$.schemaVersion");
            ExpectCode("invalid_text", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["catalogVersion"] = ""))), "$.catalogVersion");
            ExpectCode("text_too_long", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["catalogVersion"] = new string('v', 65)))), "$.catalogVersion");
            ExpectCode("invalid_type", () => ControlV4Validator.ParseCatalog("[]"), "$");
        });

        Run("catalog.primitive_table_rules", () =>
        {
            ExpectCode("unknown_primitive", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)c["primitives"]!)["v4.evil"] = new JsonObject { ["kernel"] = "evil" }))), "$.primitives.v4.evil");
            ExpectCode("unknown_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)((JsonObject)c["primitives"]!)["v4.slider"]!)["style"] = "x"))), "$.primitives.v4.slider.style");
            ExpectCode("missing_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)c["primitives"]!)["v4.slider"] = new JsonObject { ["style"] = "x" }))), "$.primitives.v4.slider.kernel");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)((JsonObject)c["primitives"]!)["v4.slider"]!)["kernel"] = "icon"))), "$.primitives.v4.slider.kernel");
            ExpectCode("invalid_kind", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)((JsonObject)c["primitives"]!)["v4.slider"]!)["kernel"] = 1))), "$.primitives.v4.slider.kernel");
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["primitives"] = new JsonObject()))), "$.primitives");
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["primitives"] = new JsonArray()))), "$.primitives");
            var tooManyPrimitives = new JsonObject();
            for (int i = 0; i < ControlV4Validator.MaxPrimitives + 1; i++)
                tooManyPrimitives["p" + i] = new JsonObject { ["kernel"] = "x" };
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["primitives"] = tooManyPrimitives))), "$.primitives");
        });

        Run("catalog.template_table_rules", () =>
        {
            ExpectCode("unknown_template", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)c["templates"]!)["v4.evil"] = new JsonObject { ["slots"] = new JsonArray() }))), "$.templates.v4.evil");
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["templates"] = new JsonObject()))), "$.templates");
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["templates"] = new JsonArray()))), "$.templates");
            var tooManyTemplates = new JsonObject();
            for (int i = 0; i < ControlV4Validator.MaxTemplates + 1; i++)
                tooManyTemplates["t" + i] = new JsonObject { ["slots"] = new JsonArray() };
            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c => c["templates"] = tooManyTemplates))), "$.templates");

            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(
                    Slot("main", true, "v4.slider"), Slot("lead", false, "v4.icon"),
                    Slot("trail", false, "v4.slider_trailing_button"), Slot("value", false, "v4.text"),
                    Slot("spacer", false, "v4.spacer"), Slot("extra", false, "v4.icon")))))),
                "$.templates.v4.slider_row.slots");

            // Five compiled slots are accepted; the spacer slot only allows v4.spacer.
            var fiveSlots = ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
            {
                ((JsonObject)c["primitives"]!)["v4.spacer"] = new JsonObject { ["kernel"] = "spacer" };
                SetSlots(c, "v4.slider_row", new JsonArray(
                    Slot("main", true, "v4.slider"), Slot("lead", false, "v4.icon"),
                    Slot("trail", false, "v4.slider_trailing_button"), Slot("value", false, "v4.text"),
                    Slot("spacer", false, "v4.spacer")));
            })));
            Check(fiveSlots.Templates["v4.slider_row"].Slots.Count == 5, "five slots accepted");
            Check(fiveSlots.Templates["v4.slider_row"].Slots[4].Primitives.SequenceEqual(new[] { "v4.spacer" }),
                "spacer slot primitive");
            ExpectCode("unknown_primitive", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(
                    Slot("main", true, "v4.slider"), Slot("spacer", false, "v4.icon")))))),
                "$.templates.v4.slider_row.slots[1].primitive[0]");

            ExpectCode("unknown_slot", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", true, "v4.slider"), Slot("oops", false, "v4.icon")))))),
                "$.templates.v4.slider_row.slots[1].slot");

            ExpectCode("duplicate_slot", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", true, "v4.slider"), Slot("main", false, "v4.icon")))))),
                "$.templates.v4.slider_row.slots[1].slot");

            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", false, "v4.slider")))))),
                "$.templates.v4.slider_row.slots[0].required");

            ExpectCode("invalid_type", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(SlotRaw("main", "yes", "v4.slider")))))),
                "$.templates.v4.slider_row.slots[0].required");

            ExpectCode("unknown_primitive", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", true, "v4.icon")))))),
                "$.templates.v4.slider_row.slots[0].primitive[0]");

            ExpectCode("missing_slot", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("lead", false, "v4.icon")))))),
                "$.templates.v4.slider_row.slots.main");

            ExpectCode("missing_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(new JsonObject { ["slot"] = "main", ["primitive"] = new JsonArray("v4.slider") }))))),
                "$.templates.v4.slider_row.slots[0].required");

            ExpectCode("unknown_field", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(new JsonObject
                {
                    ["slot"] = "main",
                    ["primitive"] = new JsonArray("v4.slider"),
                    ["required"] = true,
                    ["style"] = "x",
                }))))), "$.templates.v4.slider_row.slots[0].style");

            ExpectCode("invalid_catalog", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", true)))))),
                "$.templates.v4.slider_row.slots[0].primitive");

            ExpectCode("unknown_primitive", () => ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(SlotRaw("main", true, 1)))))),
                "$.templates.v4.slider_row.slots[0].primitive[0]");
        });

        Run("catalog.narrowing_and_duplicate_primitive_entries_allowed", () =>
        {
            var narrow = ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                ((JsonObject)c["templates"]!)["v4.action_tile"] = TemplateNode(("action", true, new[] { "v4.button" })))));
            Check(narrow.Templates.ContainsKey("v4.action_tile"), "narrowed template accepted");
            var dup = ControlV4Validator.ParseCatalog(Json(ValidCatalog(c =>
                SetSlots(c, "v4.slider_row", new JsonArray(Slot("main", true, "v4.slider", "v4.slider"))))));
            Check(dup.Templates["v4.slider_row"].Slots[0].Primitives.Count == 2, "duplicate primitive entry preserved");
        });
    }

    private static void RunSharedFixture()
    {
        string root = FindRepositoryRoot();
        string fixturePath = Path.Combine(root, "tests", "fixtures", "control_v4_shared.json");
        using var fixtureDoc = JsonDocument.Parse(File.ReadAllBytes(fixturePath));
        var fixture = fixtureDoc.RootElement;

        Run("fixture.header", () =>
        {
            Check(fixture.GetProperty("schemaVersion").GetInt32() == 1, "fixture schemaVersion");
            Check(fixture.GetProperty("validGroups").GetArrayLength() == 8, "fixture validGroups count");
            Check(fixture.GetProperty("invalidGroups").GetArrayLength() == 42, "fixture invalidGroups count");
            Check(fixture.GetProperty("validEvents").GetArrayLength() == 5, "fixture validEvents count");
            Check(fixture.GetProperty("invalidEvents").GetArrayLength() == 8, "fixture invalidEvents count");
        });

        Run("fixture.catalog", () =>
        {
            string raw = fixture.GetProperty("catalog").GetRawText();
            var catalog = ControlV4Validator.ParseCatalog(raw);
            Check(catalog.SchemaVersion == 4, "fixture catalog version");
            Check(catalog.Primitives.Count == 8, "fixture catalog primitives");
            Check(catalog.Templates.Count == 5, "fixture catalog templates");
            var viaElement = ControlV4Validator.ValidateCatalog(fixture.GetProperty("catalog"));
            Check(viaElement.Templates.Count == 5, "fixture catalog via JsonElement");
        });

        int idx = 0;
        foreach (var group in fixture.GetProperty("validGroups").EnumerateArray())
        {
            string raw = group.GetRawText();
            int captured = idx++;
            Run($"fixture.validGroups[{captured}]", () =>
            {
                var parsed = ControlV4Validator.ParseGroup(raw);
                Check(parsed.Id == group.GetProperty("id").GetString(), "fixture valid group id");
                Check(parsed.Title == group.GetProperty("title").GetString(), "fixture valid group title");
                Check(parsed.Template == group.GetProperty("template").GetString(), "fixture valid template");
                Check(parsed.Items.Count == group.GetProperty("items").GetArrayLength(), "fixture valid item count");
                var viaElement = ControlV4Validator.ValidateGroup(group);
                Check(viaElement.Id == parsed.Id, "fixture valid group via JsonElement");
            });
        }

        idx = 0;
        foreach (var item in fixture.GetProperty("invalidGroups").EnumerateArray())
        {
            string raw = item.GetProperty("group").GetRawText();
            string code = item.GetProperty("code").GetString()!;
            string label = item.GetProperty("name").GetString()!;
            int captured = idx++;
            Run($"fixture.invalidGroups[{captured}] {label}", () =>
                ExpectCode(code, () => ControlV4Validator.ParseGroup(raw)));
        }

        idx = 0;
        foreach (var ev in fixture.GetProperty("validEvents").EnumerateArray())
        {
            string raw = ev.GetRawText();
            int captured = idx++;
            Run($"fixture.validEvents[{captured}]", () =>
            {
                var parsed = ControlV4Validator.ParseEvent(raw);
                Check(parsed.Type == ev.GetProperty("type").GetString(), "fixture valid event type");
                Check(parsed.GroupId == ev.GetProperty("groupId").GetString(), "fixture valid groupId");
                var viaElement = ControlV4Validator.ValidateEvent(ev);
                Check(viaElement.ItemId == parsed.ItemId, "fixture valid event via JsonElement");
            });
        }

        idx = 0;
        foreach (var item in fixture.GetProperty("invalidEvents").EnumerateArray())
        {
            string raw = item.GetProperty("event").GetRawText();
            string code = item.GetProperty("code").GetString()!;
            string label = item.GetProperty("name").GetString()!;
            int captured = idx++;
            Run($"fixture.invalidEvents[{captured}] {label}", () =>
                ExpectCode(code, () => ControlV4Validator.ParseEvent(raw)));
        }
    }

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "tests", "fixtures", "control_v4_shared.json")))
                    return dir.FullName;
                dir = dir.Parent;
            }
        }
        throw new DirectoryNotFoundException("tests/fixtures/control_v4_shared.json not found");
    }

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + ex);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void ExpectCode(string expected, Action action, string? expectedPath = null)
    {
        try
        {
            action();
        }
        catch (ControlV4Exception ex)
        {
            if (ex.Code != expected)
                throw new Exception($"expected {expected}, got {ex.Code} at {ex.Path}");
            if (expectedPath != null && ex.Path != expectedPath)
                throw new Exception($"expected path {expectedPath}, got {ex.Path} for {ex.Code}");
            return;
        }
        throw new Exception("expected " + expected + ", but validation succeeded");
    }

    private static string Json(JsonNode node) => node.ToJsonString();

    private static JsonObject Group(
        string template = "v4.slider_row",
        JsonArray? items = null,
        string id = "fan",
        string title = "风扇控制",
        Action<JsonObject>? mutate = null)
    {
        var group = new JsonObject
        {
            ["id"] = id,
            ["title"] = title,
            ["template"] = template,
            ["items"] = items ?? new JsonArray(SliderItem()),
        };
        mutate?.Invoke(group);
        return group;
    }

    private static JsonObject SliderItem(
        string id = "duty",
        string slot = "main",
        Action<JsonObject>? mutateItem = null,
        Action<JsonObject>? mutateProps = null)
    {
        var props = new JsonObject
        {
            ["visible"] = true,
            ["enabled"] = true,
            ["busy"] = false,
            ["min"] = 0,
            ["max"] = 100,
            ["step"] = 5,
            ["value"] = 40,
            ["unit"] = "%",
            ["showValue"] = true,
            ["automationName"] = "Fan duty",
        };
        mutateProps?.Invoke(props);
        var item = new JsonObject
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = "v4.slider",
            ["stateRev"] = 1,
            ["props"] = props,
        };
        mutateItem?.Invoke(item);
        return item;
    }

    private static JsonObject IconItem(
        string id = "lead",
        string slot = "lead",
        Action<JsonObject>? mutateItem = null,
        Action<JsonObject>? mutateProps = null)
    {
        var props = new JsonObject
        {
            ["glyph"] = "\ue9ca",
            ["size"] = "medium",
            ["tone"] = "default",
        };
        mutateProps?.Invoke(props);
        var item = new JsonObject
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = "v4.icon",
            ["stateRev"] = 1,
            ["props"] = props,
        };
        mutateItem?.Invoke(item);
        return item;
    }

    private static JsonObject TextItem(
        string id = "value",
        string slot = "value",
        string text = "x",
        string? typography = null,
        object? maxLines = null)
    {
        var props = new JsonObject { ["text"] = text };
        if (typography != null)
            props["typography"] = typography;
        if (maxLines != null)
            props["maxLines"] = JsonSerializer.SerializeToNode(maxLines);
        return Item(id, slot, "v4.text", props);
    }

    private static JsonObject TrailingItem(JsonObject props, string id = "trail", string slot = "trail")
        => Item(id, slot, "v4.slider_trailing_button", props);

    private static JsonObject SpacerItem(JsonObject props, string id = "gap", string slot = "spacer")
        => Item(id, slot, "v4.spacer", props);

    private static JsonObject Item(string id, string slot, string kind, JsonObject props, long stateRev = 1)
        => new()
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = kind,
            ["stateRev"] = stateRev,
            ["props"] = props,
        };

    private static JsonObject ValidCatalog(Action<JsonObject>? mutate = null)
    {
        var catalog = new JsonObject
        {
            ["schemaVersion"] = 4,
            ["catalogVersion"] = "2026.12.27.1",
            ["primitives"] = new JsonObject
            {
                ["v4.slider"] = new JsonObject { ["kernel"] = "slider" },
                ["v4.icon"] = new JsonObject { ["kernel"] = "icon" },
            },
            ["templates"] = new JsonObject
            {
                ["v4.slider_row"] = new JsonObject
                {
                    ["slots"] = new JsonArray(
                        Slot("main", true, "v4.slider"),
                        Slot("lead", false, "v4.icon")),
                },
            },
        };
        mutate?.Invoke(catalog);
        return catalog;
    }

    private static JsonObject TemplateNode(params (string slot, bool required, string[] primitives)[] slots)
    {
        var array = new JsonArray();
        foreach (var (slot, required, primitives) in slots)
            array.Add(Slot(slot, required, primitives));
        return new JsonObject { ["slots"] = array };
    }

    private static JsonObject Slot(string slot, bool required, params string[] primitives)
    {
        var array = new JsonArray();
        foreach (string primitive in primitives)
            array.Add(primitive);
        return new JsonObject
        {
            ["slot"] = slot,
            ["primitive"] = array,
            ["required"] = required,
        };
    }

    private static JsonObject SlotRaw(string slot, object required, params object[] primitives)
    {
        var array = new JsonArray();
        foreach (object primitive in primitives)
            array.Add(JsonSerializer.SerializeToNode(primitive));
        return new JsonObject
        {
            ["slot"] = slot,
            ["primitive"] = array,
            ["required"] = JsonSerializer.SerializeToNode(required),
        };
    }

    private static void SetSlots(JsonObject catalog, string templateId, JsonArray slots)
    {
        var templates = (JsonObject)catalog["templates"]!;
        templates[templateId] = new JsonObject { ["slots"] = slots };
    }
}
