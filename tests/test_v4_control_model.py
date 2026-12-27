"""P2 reference-vector tests for deckhub2.control_v4 (pure schema, no I/O)."""
from __future__ import annotations

import copy
import json
import os
import sys
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "src"))

from deckhub2 import control_v4 as c


def slider_item(**override):
    item = {
        "id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": 1,
        "props": {
            "visible": True, "enabled": True, "busy": False,
            "min": 0, "max": 100, "step": 5, "value": 40,
            "unit": "%", "showValue": True, "automationName": "Fan duty",
        },
    }
    item.update(override)
    return item


def icon_item(**override):
    item = {"id": "lead", "slot": "lead", "kind": "v4.icon", "stateRev": 1,
            "props": {"glyph": "\ue9ca", "size": "medium", "tone": "default"}}
    item.update(override)
    return item


def spacer_item(item_id="gap", slot="spacer", **props):
    return {"id": item_id, "slot": slot, "kind": "v4.spacer", "stateRev": 1,
            "props": dict(props)}


def group(template="v4.slider_row", items=None, **override):
    g = {"id": "fan", "title": "风扇控制", "template": template,
         "items": items if items is not None else [slider_item()]}
    g.update(override)
    return g


class V4ControlModelTests(unittest.TestCase):
    def assertCode(self, code, fn, *args, **kwargs):
        with self.assertRaises(c.ControlV4Error) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code, str(cm.exception))

    def test_valid_all_compiled_primitives_and_templates(self):
        c.validate_group(group())
        c.validate_group(group("v4.slider_row", [
            slider_item(), icon_item(),
            {"id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 2,
             "props": {"mode": "toggle", "checked": True, "glyph": "\ue767" if False else "\ue777", "enabled": True}},
            {"id": "value", "slot": "value", "kind": "v4.text", "stateRev": 3,
             "props": {"text": "Line1\nLine2", "typography": "value", "tone": "secondary", "maxLines": 2}},
        ]))
        c.validate_group(group("v4.slider_with_state", [
            slider_item(),
            {"id": "auto", "slot": "state", "kind": "v4.state_button", "stateRev": 4,
             "props": {"label": "Auto", "checked": True, "enabled": True, "busy": False, "variant": "standard"}},
        ]))
        c.validate_group(group("v4.action_tile", [
            {"id": "action", "slot": "action", "kind": "v4.button", "stateRev": 1,
             "props": {"glyph": "\ue777", "label": "Reset", "variant": "subtle", "status": "ok"}},
        ]))
        c.validate_group(group("v4.split_tile", [
            {"id": "boost", "slot": "action", "kind": "v4.split_state_button", "stateRev": 9,
             "ackOpId": "3:18",
             "props": {"glyph": "\ue945", "label": "Boost", "checked": False, "moreGlyph": "\ue70d" if False else "\ue70f",
                       "moreEnabled": True, "enabled": True, "busy": False}},
        ]))
        c.validate_group(group("v4.info_row", [
            icon_item(), 
            {"id": "txt", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "Connected", "typography": "body"}},
        ]))
        c.validate_groups([group(), group(id="fan2")])

    def test_strict_json_duplicate_nonfinite_depth_and_size(self):
        self.assertCode("duplicate_key", c.parse_group,
                        b'{"id":"fan","id":"fan2","title":"x","template":"v4.slider_row","items":[]}')
        self.assertCode("non_finite_number", c.parse_json, b'{"x":NaN}')
        self.assertCode("non_finite_number", c.parse_json, b'{"x":Infinity}')
        deep = "[" * 18 + "0" + "]" * 18
        self.assertCode("too_deep", c.parse_json, deep.encode())
        self.assertCode("frame_too_large", c.parse_group, b" " * (c.MAX_FRAME_BYTES + 1))
        self.assertCode("invalid_json", c.parse_group, b"\xff")

    def test_group_and_item_closed_fields(self):
        g = group(); g["xaml"] = "<x/>"
        self.assertCode("unknown_field", c.validate_group, g)
        g = group(); del g["template"]
        self.assertCode("missing_field", c.validate_group, g)
        g = group(); g["items"][0]["url"] = "http://x"
        self.assertCode("unknown_field", c.validate_group, g)
        g = group(); g["items"][0]["props"]["style"] = "x"
        self.assertCode("unknown_field", c.validate_group, g)
        g = group(); g["items"][0]["props"]["script"] = "x"
        self.assertCode("unknown_field", c.validate_group, g)
        self.assertCode("invalid_id", c.validate_group, group(id="Bad"))
        self.assertCode("invalid_id", c.validate_group, group(id="a" + "b" * 48))
        self.assertCode("invalid_number", c.validate_group, group(items=[slider_item(stateRev=-1)]))
        self.assertCode("invalid_number", c.validate_group, group(items=[slider_item(stateRev=True)]))
        self.assertCode("invalid_text", c.validate_group, group(items=[slider_item(ackOpId="bad id")]))

    def test_text_control_bidi_and_long_limits(self):
        self.assertCode("invalid_text", c.validate_group, group(title="a\nb"))
        self.assertCode("invalid_text", c.validate_group, group(title="a\u202eb"))
        self.assertCode("invalid_text", c.validate_group, group(title="a\x00b"))
        self.assertCode("invalid_text", c.validate_group, group(title="a\tb"))
        self.assertCode("text_too_long", c.validate_group, group(title="x" * 65))
        self.assertCode("invalid_text", c.validate_group, group(items=[slider_item(props={**slider_item()["props"], "automationName": "a\nb"})]))
        self.assertCode("invalid_text", c.validate_group, group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "a\rb"}}]))
        self.assertCode("invalid_text", c.validate_group, group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "a\tb"}}]))
        self.assertCode("text_too_long", c.validate_group, group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "x" * 513}}]))
        # Only text.text allows LF.
        c.validate_group(group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "a\nb"}}]))

    def test_glyph_enum_and_bool_strictness(self):
        self.assertCode("invalid_glyph", c.validate_group, group("v4.action_tile", [
            {"id": "a", "slot": "action", "kind": "v4.button", "stateRev": 1, "props": {"glyph": "C:\\font.ttf"}}]))
        self.assertCode("invalid_glyph", c.validate_group, group("v4.action_tile", [
            {"id": "a", "slot": "action", "kind": "v4.button", "stateRev": 1, "props": {"glyph": "\ue000"}}]))
        self.assertCode("missing_field", c.validate_group, group("v4.action_tile", [
            {"id": "a", "slot": "action", "kind": "v4.button", "stateRev": 1, "props": {"enabled": True}}]))
        self.assertCode("invalid_type", c.validate_group, group(items=[slider_item(props={**slider_item()["props"], "enabled": 1})]))
        self.assertCode("invalid_enum", c.validate_group, group(items=[slider_item(props={**slider_item()["props"], "status": "hacked"})]))
        self.assertCode("invalid_text", c.validate_group, group(items=[slider_item(props={**slider_item()["props"], "errorCode": "BAD CODE"})]))

    def test_slider_numeric_bounds_and_quantization(self):
        base = slider_item()["props"]
        for patch, code in [
            ({"min": 100, "max": 100}, "value_out_of_range"),
            ({"min": 100, "max": 0}, "value_out_of_range"),
            ({"step": 0}, "value_out_of_range"),
            ({"step": -5}, "value_out_of_range"),
            ({"value": 101}, "value_out_of_range"),
            ({"value": 42}, "not_quantized"),
            ({"min": "0"}, "invalid_number"),
            ({"max": True}, "invalid_number"),
            ({"value": 1e12}, "invalid_number"),
            ({"value": float("nan")}, "invalid_number"),
            ({"value": float("inf")}, "invalid_number"),
        ]:
            with self.subTest(patch=patch):
                self.assertCode(code, c.validate_group, group(items=[slider_item(props={**base, **patch})]))
        # Boundary values and decimal quantization tolerance.
        c.validate_group(group(items=[slider_item(props={**base, "min": 0.1, "max": 0.3, "step": 0.1, "value": 0.3})]))
        c.validate_group(group(items=[slider_item(props={**base, "min": -100, "max": 100, "step": 25, "value": -25})]))

    def test_template_slot_kind_cardinality_and_duplicates(self):
        self.assertCode("unknown_template", c.validate_group, group(template="xaml.custom"))
        self.assertCode("invalid_kind", c.validate_group, group(items=[icon_item(slot="main")]))
        self.assertCode("unknown_slot", c.validate_group, group(items=[slider_item(slot="oops")]))
        self.assertCode("invalid_slot", c.validate_group, group(items=[slider_item(slot="Bad")]))
        self.assertCode("duplicate_slot", c.validate_group, group(items=[slider_item(id="a"), slider_item(id="b")]))
        self.assertCode("duplicate_id", c.validate_group, group("v4.slider_row", [slider_item(id="x"), icon_item(id="x")]))
        self.assertCode("missing_slot", c.validate_group, group("v4.slider_with_state", [slider_item()]))
        self.assertCode("too_many_items", c.validate_group, group("v4.slider_row", [
            slider_item(), icon_item(id="l1"), icon_item(id="l2"), icon_item(id="l3"),
            icon_item(id="l4"), icon_item(id="l5")]))
        self.assertCode("invalid_kind", c.validate_group, group("v4.action_tile", [
            {"id": "a", "slot": "action", "kind": "v4.slider", "stateRev": 1, "props": slider_item()["props"]}]))
        self.assertCode("too_many_groups", c.validate_groups, [group(id=f"g{i}") for i in range(c.MAX_GROUPS_TOTAL + 1)])
        self.assertCode("duplicate_id", c.validate_groups, [group(), group()])

    def test_spacer_valid_shapes_all_templates_and_limits(self):
        self.assertEqual(c.PRIMITIVES["v4.spacer"], "spacer")
        for template_id, slots in c.TEMPLATES.items():
            with self.subTest(template=template_id):
                self.assertEqual(slots["spacer"], (("v4.spacer",), False))
        c.validate_group(group("v4.slider_row", [
            slider_item(), spacer_item(width=480)]))
        c.validate_group(group("v4.slider_with_state", [
            slider_item(),
            {"id": "auto", "slot": "state", "kind": "v4.state_button", "stateRev": 1,
             "props": {"label": "Auto", "checked": False}},
            spacer_item(width=0, grow=True),
        ]))
        c.validate_group(group("v4.action_tile", [
            {"id": "action", "slot": "action", "kind": "v4.button", "stateRev": 1,
             "props": {"label": "Reset"}},
            spacer_item(grow=True),
        ]))
        c.validate_group(group("v4.split_tile", [
            {"id": "boost", "slot": "action", "kind": "v4.split_state_button", "stateRev": 1,
             "props": {"label": "Boost", "checked": False}},
            spacer_item(width=1.5, grow=False, visible=False),
        ]))
        c.validate_group(group("v4.info_row", [
            icon_item(),
            {"id": "txt", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "OK"}},
            spacer_item(width=0, grow=True, visible=True),
        ]))
        # Five items are accepted (existing max-items vector used five before spacer).
        c.validate_group(group("v4.slider_row", [
            slider_item(), icon_item(id="lead"),
            {"id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 1,
             "props": {"mode": "click", "glyph": "\ue777"}},
            {"id": "value", "slot": "value", "kind": "v4.text", "stateRev": 1,
             "props": {"text": "x"}},
            spacer_item(grow=True),
        ]))

    def test_spacer_invalid_props_semantics_and_slots(self):
        def with_spacer(props, **override):
            return group("v4.slider_row", [slider_item(), spacer_item(**props)], **override)

        bad_props = [
            ({}, "invalid_spacer"),
            ({"width": 0}, "invalid_spacer"),
            ({"width": 0, "grow": False}, "invalid_spacer"),
            ({"width": -1}, "value_out_of_range"),
            ({"width": -0.001}, "value_out_of_range"),
            ({"width": 480.0001}, "value_out_of_range"),
            ({"width": 481}, "value_out_of_range"),
            ({"width": True}, "invalid_number"),
            ({"width": "8"}, "invalid_number"),
            ({"width": float("nan")}, "invalid_number"),
            ({"width": float("inf")}, "invalid_number"),
            ({"width": 1e12}, "invalid_number"),
            ({"grow": 1}, "invalid_type"),
            ({"grow": "true"}, "invalid_type"),
            ({"grow": None}, "invalid_type"),
            ({"width": 8, "glyph": "\ue777"}, "unknown_field"),
            ({"width": 8, "automationName": "gap"}, "unknown_field"),
            ({"width": 8, "enabled": True}, "unknown_field"),
            ({"width": 8, "busy": False}, "unknown_field"),
            ({"width": 8, "status": "ok"}, "unknown_field"),
            ({"width": 8, "checked": True}, "unknown_field"),
            ({"width": 8, "label": "gap"}, "unknown_field"),
        ]
        for props, code in bad_props:
            with self.subTest(props=props):
                self.assertCode(code, c.validate_group, with_spacer(props))
        # invalid_spacer path is the props object.
        with self.assertRaises(c.ControlV4Error) as cm:
            c.validate_group(with_spacer({"width": 0}))
        self.assertEqual((cm.exception.code, cm.exception.path), ("invalid_spacer", "$.items[1].props"))
        # Non-finite JSON literal is rejected at parse time.
        raw = (b'{"id":"fan","title":"x","template":"v4.slider_row","items":['
               b'{"id":"duty","slot":"main","kind":"v4.slider","stateRev":1,"props":'
               b'{"min":0,"max":100,"step":5,"value":40}},'
               b'{"id":"gap","slot":"spacer","kind":"v4.spacer","stateRev":1,"props":{"width":NaN}}]}')
        self.assertCode("non_finite_number", c.parse_group, raw)
        # Only the `spacer` slot accepts the spacer primitive.
        self.assertCode("invalid_kind", c.validate_group,
                        group("v4.slider_row", [slider_item(), spacer_item(slot="main", grow=True)]))
        self.assertCode("invalid_kind", c.validate_group,
                        group("v4.action_tile", [
                            {"id": "action", "slot": "action", "kind": "v4.button", "stateRev": 1,
                             "props": {"label": "Reset"}},
                            spacer_item(slot="badge", grow=True),
                        ]))
        self.assertCode("invalid_kind", c.validate_group,
                        group("v4.info_row", [
                            icon_item(slot="lead"), spacer_item(slot="text", grow=True),
                            {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1,
                             "props": {"text": "x"}},
                        ]))
        self.assertCode("duplicate_slot", c.validate_group, group("v4.slider_row", [
            slider_item(), spacer_item(item_id="gap1", grow=True), spacer_item(item_id="gap2", width=8)]))

    def test_trailing_mode_and_other_primitive_fields(self):
        base = {"id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 1}
        self.assertCode("missing_field", c.validate_group, group("v4.slider_row", [
            slider_item(), {**base, "props": {"mode": "toggle", "glyph": "\ue777"}}]))
        self.assertCode("unknown_field", c.validate_group, group("v4.slider_row", [
            slider_item(), {**base, "props": {"mode": "click", "checked": False, "glyph": "\ue777"}}]))
        self.assertCode("invalid_type", c.validate_group, group("v4.slider_row", [
            slider_item(), {**base, "props": {"mode": "toggle", "checked": 1, "glyph": "\ue777"}}]))
        self.assertCode("invalid_enum", c.validate_group, group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "x", "typography": "h1"}}]))
        self.assertCode("invalid_number", c.validate_group, group("v4.info_row", [
            icon_item(), {"id": "t", "slot": "text", "kind": "v4.text", "stateRev": 1, "props": {"text": "x", "maxLines": 0}}]))

    def test_events_closed_and_conditional(self):
        self.assertEqual(c.validate_event({"schemaVersion": 4, "type": "click", "groupId": "fan", "itemId": "reset", "opId": "1:2"})["type"], "click")
        c.validate_event({"schemaVersion": 4, "type": "more", "groupId": "fan", "itemId": "boost", "opId": "1:2"})
        c.validate_event({"schemaVersion": 4, "type": "toggle", "groupId": "fan", "itemId": "wifi", "opId": "1:2", "value": True})
        c.validate_event({"schemaVersion": 4, "type": "change", "groupId": "fan", "itemId": "duty", "gestureId": "g1", "value": 35.5})
        c.validate_event({"schemaVersion": 4, "type": "commit", "groupId": "fan", "itemId": "duty", "gestureId": "g1", "opId": "1:3", "value": 40})
        bad = [
            ({"schemaVersion": 4, "type": "toggle", "groupId": "fan", "itemId": "wifi", "opId": "1:2", "value": 1}, "invalid_type"),
            ({"schemaVersion": 4, "type": "toggle", "groupId": "fan", "itemId": "wifi", "opId": "1:2"}, "missing_field"),
            ({"schemaVersion": 4, "type": "click", "groupId": "fan", "itemId": "reset", "opId": "1:2", "value": True}, "unknown_field"),
            ({"schemaVersion": 4, "type": "change", "groupId": "fan", "itemId": "duty", "gestureId": "g1", "opId": "1:2", "value": 1}, "unknown_field"),
            ({"schemaVersion": 4, "type": "change", "groupId": "fan", "itemId": "duty", "opId": "1:2", "value": 1}, "missing_field"),
            ({"schemaVersion": 4, "type": "commit", "groupId": "fan", "itemId": "duty", "gestureId": "g1", "value": 1}, "missing_field"),
            ({"schemaVersion": 4, "type": "change", "groupId": "fan", "itemId": "duty", "gestureId": "g1", "value": float("nan")}, "invalid_number"),
            ({"schemaVersion": 3, "type": "click", "groupId": "fan", "itemId": "reset", "opId": "1:2"}, "invalid_version"),
            ({"schemaVersion": 4, "type": "script", "groupId": "fan", "itemId": "reset", "opId": "1:2"}, "invalid_enum"),
        ]
        for ev, code in bad:
            with self.subTest(code=code, ev=ev):
                self.assertCode(code, c.validate_event, ev)

    def test_catalog_closed_and_compiled_only(self):
        valid = {
            "schemaVersion": 4, "catalogVersion": "2026.12.27.1",
            "primitives": {"v4.slider": {"kernel": "slider"}, "v4.icon": {"kernel": "icon"}},
            "templates": {"v4.slider_row": {"slots": [
                {"slot": "main", "primitive": ["v4.slider"], "required": True},
                {"slot": "lead", "primitive": ["v4.icon"], "required": False},
            ]}},
        }
        c.validate_catalog(valid)
        raw = json.dumps(valid, ensure_ascii=False).encode()
        self.assertEqual(c.parse_catalog(raw)["schemaVersion"], 4)
        bad_cases = []
        x = copy.deepcopy(valid); x["xaml"] = "<x/>"; bad_cases.append((x, "unknown_field"))
        x = copy.deepcopy(valid); x["schemaVersion"] = 3; bad_cases.append((x, "invalid_version"))
        x = copy.deepcopy(valid); x["primitives"]["v4.evil"] = {"kernel": "evil"}; bad_cases.append((x, "unknown_primitive"))
        x = copy.deepcopy(valid); x["primitives"]["v4.slider"]["style"] = "x"; bad_cases.append((x, "unknown_field"))
        x = copy.deepcopy(valid); x["primitives"]["v4.slider"]["kernel"] = "icon"; bad_cases.append((x, "invalid_kind"))
        x = copy.deepcopy(valid); x["templates"]["v4.evil"] = {"slots": []}; bad_cases.append((x, "unknown_template"))
        x = copy.deepcopy(valid); x["templates"]["v4.slider_row"]["slots"][0]["required"] = False; bad_cases.append((x, "invalid_catalog"))
        x = copy.deepcopy(valid); x["templates"]["v4.slider_row"]["slots"] = x["templates"]["v4.slider_row"]["slots"][1:]; bad_cases.append((x, "missing_slot"))
        x = copy.deepcopy(valid); x["templates"]["v4.slider_row"]["slots"][1]["slot"] = "main"; bad_cases.append((x, "duplicate_slot"))
        x = copy.deepcopy(valid); x["templates"]["v4.slider_row"]["slots"][1]["primitive"] = ["v4.slider"]; bad_cases.append((x, "unknown_primitive"))
        for doc, code in bad_cases:
            with self.subTest(code=code):
                self.assertCode(code, c.validate_catalog, doc)
        self.assertCode("frame_too_large", c.parse_catalog, b" " * (c.MAX_CATALOG_BYTES + 1))

    def test_catalog_spacer_capability_and_slot_limit(self):
        cat = {
            "schemaVersion": 4, "catalogVersion": "2026.12.27.1",
            "primitives": {"v4.spacer": {"kernel": "spacer"}, "v4.slider": {"kernel": "slider"}},
            "templates": {"v4.slider_row": {"slots": [
                {"slot": "main", "primitive": ["v4.slider"], "required": True},
                {"slot": "spacer", "primitive": ["v4.spacer"], "required": False},
            ]}},
        }
        c.validate_catalog(cat)
        x = copy.deepcopy(cat)
        x["primitives"]["v4.spacer"]["kernel"] = "icon"
        self.assertCode("invalid_kind", c.validate_catalog, x)
        x = copy.deepcopy(cat)
        x["templates"]["v4.slider_row"]["slots"][1]["primitive"] = ["v4.slider"]
        self.assertCode("unknown_primitive", c.validate_catalog, x)
        x = copy.deepcopy(cat)
        x["templates"]["v4.slider_row"]["slots"][1]["required"] = True
        self.assertCode("invalid_catalog", c.validate_catalog, x)
        # Five slots are allowed; a sixth fails the compiled limit first.
        slots5 = [
            {"slot": "main", "primitive": ["v4.slider"], "required": True},
            {"slot": "lead", "primitive": ["v4.icon"], "required": False},
            {"slot": "trail", "primitive": ["v4.slider_trailing_button"], "required": False},
            {"slot": "value", "primitive": ["v4.text"], "required": False},
            {"slot": "spacer", "primitive": ["v4.spacer"], "required": False},
        ]
        self.assertEqual((c.MAX_ITEMS_PER_GROUP, c.MAX_SLOTS_PER_TEMPLATE), (5, 5))
        cat5 = {
            "schemaVersion": 4, "catalogVersion": "v",
            "primitives": {"v4.slider": {"kernel": "slider"}},
            "templates": {"v4.slider_row": {"slots": slots5}},
        }
        c.validate_catalog(cat5)
        cat6 = copy.deepcopy(cat5)
        cat6["templates"]["v4.slider_row"]["slots"].append(
            {"slot": "main", "primitive": ["v4.slider"], "required": True})
        self.assertCode("invalid_catalog", c.validate_catalog, cat6)

    def test_shared_cross_language_fixture(self):
        path = os.path.join(ROOT, "tests", "fixtures", "control_v4_shared.json")
        with open(path, "r", encoding="utf-8") as f:
            fx = json.load(f)
        self.assertEqual(fx["schemaVersion"], 1)
        c.validate_catalog(fx["catalog"])
        for g in fx["validGroups"]:
            self.assertEqual(c.validate_group(g), g)
        for case in fx["invalidGroups"]:
            with self.subTest(invalid_group=case["name"]):
                self.assertCode(case["code"], c.validate_group, case["group"])
        for ev in fx["validEvents"]:
            c.validate_event(ev)
        for case in fx["invalidEvents"]:
            with self.subTest(invalid_event=case["name"]):
                self.assertCode(case["code"], c.validate_event, case["event"])


if __name__ == "__main__":
    unittest.main()
