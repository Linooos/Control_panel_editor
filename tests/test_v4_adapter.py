"""P2 tests for the pure legacy v2 snapshot -> v4 snapshot DTO adapter."""
from __future__ import annotations

import copy
import json
import os
import sys
import unittest
from unittest import mock

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "src"))

from deckhub2 import control_v4 as v4
from deckhub2 import control_v4_adapter as adapter
from deckhub2.control_v4_adapter import FALLBACK_GLYPH, legacy_snapshot_to_v4
from deckhub2.control_v4_runtime import ControlV4Runtime

GLYPH_FAN = "\ue9ca"
GLYPH_BOLT = "\ue945"
GLYPH_POWER = "\ue7e8"
GLYPH_BUTTON = "\ue768"
GLYPH_RESET = "\ue777"
GLYPH_QUIET = "\ue74f"   # legacy glyph not in the v4 compiled icon table
GLYPH_SYNC = "\ue72c"    # legacy glyph not in the v4 compiled icon table


# --------------------------------------------------------------------------- legacy v2 shapes
def l_icon(slot="lead", glyph=GLYPH_FAN):
    return {"slot": slot, "primitive": "icon.lead", "kernel": "icon", "props": {"glyph": glyph}}


def l_slider(slot="main", label="Fan", min=20, max=100, step=5, value=40, unit="%",
             state_value=None, enabled=True, length="fill"):
    return {"slot": slot, "primitive": "slider.main", "kernel": "slider", "length": length,
            "props": {"label": label, "min": min, "max": max, "step": step, "value": value, "unit": unit},
            "state": {"value": value if state_value is None else state_value, "enabled": enabled}}


def l_detail(slot="detail", text="40%", state_text=None):
    return {"slot": slot, "primitive": "text.detail", "kernel": "text.detail",
            "props": {"text": text}, "state": {"text": text if state_text is None else state_text}}


def l_button(slot="boost", glyph=GLYPH_BUTTON, label="Boost", enabled=True):
    return {"slot": slot, "primitive": "button.icon", "kernel": "button.icon",
            "props": {"glyph": glyph, "label": label}, "state": {"enabled": enabled}}


def l_row(provider="local.fan.v2", title="Fan v2", order=20, online=True, rid="fan",
          template="inline-slider", items=None, layout_rev=1):
    return {"provider": provider, "title": title, "order": order, "online": online,
            "id": rid, "template": template,
            "items": items if items is not None else [l_icon(), l_slider(), l_detail()],
            "layoutRev": layout_rev, "leaseEpoch": 1}


def l_tile(provider="local.fan.v2", provider_title="Fan v2", order=20, online=True,
           tid="fan.boost", kind="action", glyph=GLYPH_BOLT, title="Boost", active=None,
           layout_rev=1):
    d = {"provider": provider, "providerTitle": provider_title, "title": title, "order": order,
         "online": online, "id": tid, "kind": kind, "glyph": glyph, "layoutRev": layout_rev, "leaseEpoch": 1}
    if kind in ("toggle", "toggle-split"):
        d["active"] = False if active is None else active
    return d


def l_snap(rows=(), tiles=(), seq=7):
    return {"proto": 2, "schemaVersion": 2, "catalogVersion": "2026.12.26.2",
            "catalogHash": "0" * 64, "hubInstanceId": "0" * 32, "seq": seq, "connected": True,
            "rows": list(rows), "tiles": list(tiles)}


def find_provider(snap, pid):
    for prov in snap["providers"]:
        if prov["id"] == pid:
            return prov
    raise AssertionError(f"provider {pid!r} not found")


def find_group(snap, pid, gid):
    for group in find_provider(snap, pid)["groups"]:
        if group["id"] == gid:
            return group
    raise AssertionError(f"group {gid!r} not found in provider {pid!r}")


def by_slot(group):
    return {item["slot"]: item for item in group["items"]}


def codes(diags, severity=None):
    return [d["code"] for d in diags if severity is None or d["severity"] == severity]


def assert_valid_snapshot(test, snap):
    test.assertEqual(set(snap), {"schemaVersion", "seq", "providers", "truncated"})
    test.assertEqual(snap["schemaVersion"], 4)
    test.assertIsInstance(snap["seq"], int)
    test.assertIs(snap["truncated"], False)
    raw = json.dumps(snap, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
    test.assertLessEqual(len(raw), v4.MAX_FRAME_BYTES)
    test.assertEqual(json.loads(raw.decode("utf-8")), snap)
    for prov in snap["providers"]:
        test.assertEqual(set(prov), {"id", "title", "order", "online", "groups"})
        for group in prov["groups"]:
            v4.validate_group(group)  # raises on any schema problem


class AdapterRowMappingTests(unittest.TestCase):
    def test_inline_slider_row_and_fan_tiles(self):
        doc = l_snap(
            rows=[l_row(items=[
                l_icon("lead", GLYPH_FAN),
                l_slider("main", "Fan", 20, 100, 5, 40, "%", state_value=60, enabled=True),
                l_detail("detail", "40%", state_text="2400 RPM 转"),
            ])],
            tiles=[
                l_tile(tid="fan.boost", kind="action", glyph=GLYPH_BOLT, title="Boost"),
                l_tile(tid="fan.quiet", kind="toggle", glyph=GLYPH_QUIET, title="Quiet", active=False),
                l_tile(tid="fan.auto", kind="toggle-split", glyph=GLYPH_FAN, title="Auto", active=True),
            ],
        )
        original = copy.deepcopy(doc)
        out, diags = legacy_snapshot_to_v4(doc)
        self.assertEqual(doc, original)  # pure: input untouched
        assert_valid_snapshot(self, out)
        self.assertEqual(out["seq"], 7)
        self.assertEqual([p["id"] for p in out["providers"]], ["local.fan.v2"])
        prov = out["providers"][0]
        self.assertEqual((prov["title"], prov["order"], prov["online"]), ("Fan v2", 20, True))
        self.assertEqual([g["id"] for g in prov["groups"]], ["fan", "fan.boost", "fan.quiet", "fan.auto"])
        # inline-slider -> v4.slider_row: state overrides manifest values, slots remapped.
        fan = find_group(out, "local.fan.v2", "fan")
        self.assertEqual(fan["title"], "Fan v2")
        self.assertEqual(fan["template"], "v4.slider_row")
        self.assertEqual([it["slot"] for it in fan["items"]], ["main", "lead", "value"])
        self.assertEqual([it["id"] for it in fan["items"]], ["main", "lead", "detail"])
        slots = by_slot(fan)
        self.assertEqual(slots["main"]["kind"], "v4.slider")
        self.assertEqual(slots["main"]["props"], {
            "visible": True, "enabled": True, "busy": False, "min": 20, "max": 100, "step": 5,
            "value": 60, "unit": "%", "showValue": True, "automationName": "Fan",
        })
        self.assertEqual(slots["lead"]["kind"], "v4.icon")
        self.assertEqual(slots["lead"]["props"], {"visible": True, "glyph": GLYPH_FAN})
        self.assertEqual(slots["value"]["kind"], "v4.text")
        self.assertEqual(slots["value"]["props"], {"visible": True, "text": "2400 RPM 转"})
        # action tile -> v4.button inside v4.action_tile.
        boost = find_group(out, "local.fan.v2", "fan.boost")
        self.assertEqual((boost["title"], boost["template"]), ("Boost", "v4.action_tile"))
        self.assertEqual(len(boost["items"]), 1)
        self.assertEqual(boost["items"][0]["id"], "fan.boost")
        self.assertEqual(boost["items"][0]["slot"], "action")
        self.assertEqual(boost["items"][0]["kind"], "v4.button")
        self.assertEqual(boost["items"][0]["props"],
                         {"visible": True, "enabled": True, "glyph": GLYPH_BOLT, "label": "Boost"})
        # toggle tile -> state_button; disallowed legacy glyph substituted with a warning.
        quiet = find_group(out, "local.fan.v2", "fan.quiet")
        self.assertEqual((quiet["title"], quiet["template"]), ("Quiet", "v4.action_tile"))
        self.assertEqual(quiet["items"][0]["kind"], "v4.state_button")
        self.assertEqual(quiet["items"][0]["props"],
                         {"visible": True, "enabled": True, "glyph": FALLBACK_GLYPH, "label": "Quiet",
                          "checked": False})
        # toggle-split tile -> split_state_button; allowed glyph kept, active -> checked.
        auto = find_group(out, "local.fan.v2", "fan.auto")
        self.assertEqual((auto["title"], auto["template"]), ("Auto", "v4.split_tile"))
        self.assertEqual(auto["items"][0]["kind"], "v4.split_state_button")
        self.assertEqual(auto["items"][0]["props"],
                         {"visible": True, "enabled": True, "glyph": GLYPH_FAN, "label": "Auto",
                          "checked": True, "moreEnabled": True})
        # Diagnostics: exactly the glyph substitution warning; no errors.
        self.assertEqual([d for d in diags if d["severity"] == "error"], [])
        self.assertEqual(codes(diags), ["glyph_substituted"])
        sub = diags[0]
        self.assertEqual((sub["severity"], sub["provider"], sub["legacyId"], sub["original"], sub["replacement"]),
                         ("warning", "local.fan.v2", "fan.quiet", GLYPH_QUIET, FALLBACK_GLYPH))
        # Every projected stateRev is an int in 0..2^63-1 and stable across repeated calls.
        for grp in prov["groups"]:
            for item in grp["items"]:
                self.assertIs(type(item["stateRev"]), int)
                self.assertGreaterEqual(item["stateRev"], 0)
                self.assertLessEqual(item["stateRev"], (1 << 63) - 1)
                self.assertNotIn("ackOpId", item)
                self.assertNotIn("pending", item)
        out2, diags2 = legacy_snapshot_to_v4(copy.deepcopy(doc))
        self.assertEqual(out2, out)
        self.assertEqual(diags2, diags)
        # The runtime accepts every projected group unchanged.
        rt = ControlV4Runtime()
        rt.register_provider(prov["id"], title=prov["title"], order=prov["order"])
        for grp in prov["groups"]:
            self.assertEqual(rt.publish_group(prov["id"], grp)["result"], "created")
        self.assertEqual(len(rt.snapshot_v4(prov["id"])["providers"][0]["groups"]), 4)

    def test_flex_left_icon_slider_button_text_maps_to_slider_row(self):
        doc = l_snap(
            rows=[l_row(provider="local.compact.v2", title="Compact v2", order=30, rid="fan",
                        template="flex-left", items=[
                            l_icon("lead", GLYPH_FAN),
                            l_slider("duty", "Compact duty", 20, 100, 5, 40, "%", state_value=60, enabled=False),
                            l_button("reset", GLYPH_RESET, "Reset", enabled=True),
                            l_detail("info", "60%"),
                        ], layout_rev=3)],
            tiles=[l_tile(provider="local.compact.v2", provider_title="Compact v2", order=30,
                          tid="compact.reset", kind="action", glyph=GLYPH_RESET, title="Reset compact")],
        )
        out, diags = legacy_snapshot_to_v4(doc)
        assert_valid_snapshot(self, out)
        self.assertEqual([d for d in diags if d["severity"] == "error"], [])
        fan = find_group(out, "local.compact.v2", "fan")
        self.assertEqual(fan["template"], "v4.slider_row")
        self.assertEqual([it["slot"] for it in fan["items"]], ["main", "lead", "trail", "value"])
        self.assertEqual([it["id"] for it in fan["items"]], ["duty", "lead", "reset", "info"])
        slots = by_slot(fan)
        self.assertEqual(slots["main"]["kind"], "v4.slider")
        self.assertEqual((slots["main"]["props"]["value"], slots["main"]["props"]["enabled"]), (60, False))
        self.assertEqual(slots["main"]["props"]["automationName"], "Compact duty")
        self.assertEqual(slots["lead"]["props"], {"visible": True, "glyph": GLYPH_FAN})
        self.assertEqual(slots["trail"]["kind"], "v4.slider_trailing_button")
        self.assertEqual(slots["trail"]["props"], {"visible": True, "enabled": True, "mode": "click",
                                                   "glyph": GLYPH_RESET, "automationName": "Reset"})
        self.assertEqual(slots["value"]["props"], {"visible": True, "text": "60%"})
        # stateRev high 32 bits carry legacy layoutRev.
        for item in fan["items"]:
            self.assertEqual(item["stateRev"] >> 32, 3)
        # Runtime accepts the projected groups and keeps legacy slot names as item ids.
        rt = ControlV4Runtime()
        rt.register_provider("local.compact.v2", title="Compact v2", order=30)
        for grp in find_provider(out, "local.compact.v2")["groups"]:
            rt.publish_group("local.compact.v2", grp)
        snap = rt.snapshot_v4("local.compact.v2")
        duty = [it for g in snap["providers"][0]["groups"] if g["id"] == "fan"
                for it in g["items"] if it["id"] == "duty"][0]
        self.assertEqual(duty["slot"], "main")
        self.assertEqual((duty["props"]["value"], duty["props"]["enabled"]), (60, False))

    def test_flex_left_with_two_buttons_is_rejected_whole_group(self):
        # Equivalent to examples/fan_sim/provider_v2.py: icon + slider + TWO buttons.
        row = l_row(rid="fan", template="flex-left", items=[
            l_icon("lead", GLYPH_FAN),
            l_slider("duty", "Fan duty", 20, 100, 5, 40, "%", state_value=60),
            l_button("boost", GLYPH_BOLT, "Boost"),
            l_button("reset", GLYPH_RESET, "Reset"),
        ])
        doc = l_snap(
            rows=[row, l_row(provider="local.ok", title="OK", order=5, rid="ok")],
            tiles=[l_tile(tid="fan.quiet", kind="toggle", glyph=GLYPH_QUIET, title="Quiet", active=False),
                   l_tile(tid="fan.boost", kind="action", glyph=GLYPH_BOLT, title="Boost")],
        )
        out, diags = legacy_snapshot_to_v4(doc)
        assert_valid_snapshot(self, out)
        # The unsupported row is skipped entirely: no partial "fan" group from the fan provider.
        fan_prov = find_provider(out, "local.fan.v2")
        self.assertEqual([g["id"] for g in fan_prov["groups"]], ["fan.quiet", "fan.boost"])
        errors = [d for d in diags if d["severity"] == "error"]
        self.assertEqual([d["code"] for d in errors], ["unsupported_flex_shape"])
        err = errors[0]
        self.assertEqual((err["provider"], err["legacyId"], err["template"], err["sliders"],
                          err["buttons"], err["icons"], err["texts"]),
                         ("local.fan.v2", "fan", "flex-left", 1, 2, 1, 0))
        # Independent providers still project normally.
        ok_group = find_group(out, "local.ok", "ok")
        self.assertEqual(ok_group["template"], "v4.slider_row")
        self.assertEqual([it["slot"] for it in ok_group["items"]], ["main", "lead", "value"])
        # The warning is only for the quiet tile's legacy glyph.
        self.assertEqual([(d["code"], d["legacyId"]) for d in diags if d["severity"] == "warning"],
                         [("glyph_substituted", "fan.quiet")])

    def test_flex_left_without_slider_shapes(self):
        rows = [
            l_row(rid="readout", template="flex-left", items=[
                l_icon("lead", GLYPH_FAN),
                l_detail("status", "idle"),
                l_button("ack", GLYPH_BUTTON, "Ack"),
            ]),
            l_row(rid="info", template="flex-left", items=[
                l_icon("lead", GLYPH_BOLT),
                l_detail("status", "connected"),
            ]),
            l_row(rid="twobtn", template="flex-left", items=[
                l_button("a", GLYPH_BUTTON, "A"),
                l_button("b", GLYPH_RESET, "B"),
            ]),
            l_row(rid="dupeicon", template="flex-left", items=[
                l_icon("lead", GLYPH_FAN),
                l_icon("badge", GLYPH_BOLT),
                l_detail("status", "x"),
            ]),
        ]
        out, diags = legacy_snapshot_to_v4(l_snap(rows=rows))
        assert_valid_snapshot(self, out)
        prov = out["providers"][0]
        self.assertEqual([g["id"] for g in prov["groups"]], ["readout", "info"])
        readout = find_group(out, "local.fan.v2", "readout")
        self.assertEqual(readout["template"], "v4.action_tile")
        self.assertEqual([it["slot"] for it in readout["items"]], ["action", "badge", "label"])
        slots = by_slot(readout)
        self.assertEqual((slots["action"]["id"], slots["action"]["kind"]), ("ack", "v4.button"))
        self.assertEqual(slots["action"]["props"],
                         {"visible": True, "enabled": True, "glyph": GLYPH_BUTTON, "label": "Ack"})
        self.assertEqual((slots["badge"]["id"], slots["badge"]["kind"]), ("lead", "v4.icon"))
        self.assertEqual((slots["label"]["id"], slots["label"]["kind"]), ("status", "v4.text"))
        self.assertEqual(slots["label"]["props"], {"visible": True, "text": "idle"})
        info = find_group(out, "local.fan.v2", "info")
        self.assertEqual(info["template"], "v4.info_row")
        self.assertEqual([(it["slot"], it["id"], it["kind"]) for it in info["items"]],
                         [("lead", "lead", "v4.icon"), ("text", "status", "v4.text")])
        errors = [d for d in diags if d["severity"] == "error"]
        self.assertEqual([(d["legacyId"], d["code"]) for d in errors],
                         [("twobtn", "unsupported_flex_shape"), ("dupeicon", "unsupported_flex_shape")])
        self.assertEqual((errors[0]["buttons"], errors[1]["icons"]), (2, 2))

    def test_unsupported_template_and_v4_validation_failures(self):
        rows = [
            l_row(rid="mystery", template="mystery-template"),
            l_row(rid="badquant", items=[l_slider("main", "Fan", 20, 100, 5, 40, "%", state_value=42)]),
            l_row(rid="good", title="Fan v2"),
        ]
        out, diags = legacy_snapshot_to_v4(l_snap(rows=rows))
        assert_valid_snapshot(self, out)
        self.assertEqual([g["id"] for g in out["providers"][0]["groups"]], ["good"])
        errors = {d["legacyId"]: d for d in diags if d["severity"] == "error"}
        self.assertEqual(errors["mystery"]["code"], "unsupported_template")
        self.assertEqual(errors["mystery"]["template"], "mystery-template")
        self.assertEqual(errors["badquant"]["code"], "v4_validation_failed")
        self.assertEqual(errors["badquant"]["legacyCode"], "not_quantized")
        self.assertEqual(errors["badquant"]["path"], "$.items[0].props.value")
        # A legacy bidi/control character surfaces as a v4 validation failure (whole group skipped).
        badtext = l_row(rid="badtext", items=[l_icon(), l_slider(), l_detail("detail", "a\u202eb")])
        out2, diags2 = legacy_snapshot_to_v4(l_snap(rows=[badtext, l_row(rid="good")]))
        self.assertEqual([g["id"] for g in out2["providers"][0]["groups"]], ["good"])
        err = [d for d in diags2 if d["severity"] == "error"][0]
        self.assertEqual((err["code"], err["legacyCode"], err["legacyId"]),
                         ("v4_validation_failed", "invalid_text", "badtext"))


class AdapterTileAndIdTests(unittest.TestCase):
    def test_tile_shapes_errors_and_glyph_fallback(self):
        tiles = [
            l_tile(tid="p.ok", kind="action", glyph=GLYPH_BUTTON, title="Run"),
            l_tile(tid="p.tog", kind="toggle", glyph=GLYPH_SYNC, title="Sync", active=True),
            l_tile(tid="p.split", kind="toggle-split", glyph=GLYPH_POWER, title="Mode", active=False),
            l_tile(tid="p.badactive", kind="toggle", glyph=GLYPH_POWER, title="Bad", active="yes"),
            l_tile(tid="p.mystery", kind="wheel", glyph=GLYPH_POWER, title="Wheel"),
            l_tile(tid="9numeric", kind="action", glyph=GLYPH_POWER, title="Numeric"),
            l_tile(tid="p.badtitle", kind="action", glyph=GLYPH_POWER, title="bad\ntitle"),
        ]
        out, diags = legacy_snapshot_to_v4(l_snap(tiles=tiles))
        assert_valid_snapshot(self, out)
        prov = out["providers"][0]
        self.assertEqual([g["id"] for g in prov["groups"]], ["p.ok", "p.tog", "p.split"])
        ok = find_group(out, "local.fan.v2", "p.ok")
        self.assertEqual(ok["items"][0]["props"],
                         {"visible": True, "enabled": True, "glyph": GLYPH_BUTTON, "label": "Run"})
        tog = find_group(out, "local.fan.v2", "p.tog")
        self.assertEqual(tog["template"], "v4.action_tile")
        self.assertEqual(tog["items"][0]["props"]["checked"], True)
        self.assertEqual(tog["items"][0]["props"]["glyph"], FALLBACK_GLYPH)
        split = find_group(out, "local.fan.v2", "p.split")
        self.assertEqual(split["template"], "v4.split_tile")
        self.assertEqual(split["items"][0]["props"]["checked"], False)
        self.assertEqual(split["items"][0]["props"]["glyph"], GLYPH_POWER)
        errors = [(d["legacyId"], d["code"]) for d in diags if d["severity"] == "error"]
        self.assertEqual(errors, [
            ("p.badactive", "invalid_active"),
            ("p.mystery", "unsupported_tile_kind"),
            ("9numeric", "invalid_group_id"),
            ("p.badtitle", "invalid_tile_title"),
        ])
        warnings = [d for d in diags if d["severity"] == "warning"]
        self.assertEqual([(d["code"], d["legacyId"], d["original"]) for d in warnings],
                         [("glyph_substituted", "p.tog", GLYPH_SYNC)])

    def test_collision_remap_and_provider_metadata(self):
        rows = [l_row(rid="sync", items=[l_icon(), l_slider()])]
        tiles = [l_tile(tid="sync", kind="action", glyph=GLYPH_BOLT, title="Sync tile")]
        out, diags = legacy_snapshot_to_v4(l_snap(rows=rows, tiles=tiles))
        assert_valid_snapshot(self, out)
        prov = out["providers"][0]
        self.assertEqual([g["id"] for g in prov["groups"]], ["sync", "tile.sync"])
        remap = [d for d in diags if d["code"] == "group_id_remapped"]
        self.assertEqual(len(remap), 1)
        self.assertEqual((remap[0]["severity"], remap[0]["original"], remap[0]["remapped"]),
                         ("warning", "sync", "tile.sync"))
        self.assertEqual(find_group(out, "local.fan.v2", "tile.sync")["items"][0]["id"], "sync")
        # Tile-first snapshot still recovers the provider title from providerTitle.
        out2, diags2 = legacy_snapshot_to_v4(l_snap(tiles=[
            l_tile(tid="only.tile", provider="local.tilesonly", provider_title="Only Tiles",
                   order=4, online=False, kind="action", glyph=GLYPH_BOLT, title="Go")]))
        assert_valid_snapshot(self, out2)
        p2 = out2["providers"][0]
        self.assertEqual((p2["id"], p2["title"], p2["order"], p2["online"]),
                         ("local.tilesonly", "Only Tiles", 4, False))

    def test_provider_and_group_limits_and_provider_ordering(self):
        # 33 providers -> 32 projected, the rest reported with provider_limit.
        tiles = [l_tile(provider=f"p{i:02d}", provider_title=f"P{i}", order=i, tid="go",
                        kind="action", glyph=GLYPH_BOLT, title="Go") for i in range(33)]
        out, diags = legacy_snapshot_to_v4(l_snap(tiles=tiles))
        assert_valid_snapshot(self, out)
        self.assertEqual(len(out["providers"]), 32)
        self.assertEqual([p["id"] for p in out["providers"][:3]], ["p00", "p01", "p02"])
        lim = [d for d in diags if d["code"] == "provider_limit"]
        self.assertEqual([(d["provider"], d["legacyId"]) for d in lim], [("p32", "go")])
        # 17 rows in one provider -> 16 groups max, 17th reported with group_limit=16.
        rows = [l_row(rid=f"r{i:02d}", title="Many rows") for i in range(17)]
        out2, diags2 = legacy_snapshot_to_v4(l_snap(rows=rows))
        assert_valid_snapshot(self, out2)
        self.assertEqual(len(out2["providers"][0]["groups"]), 16)
        lim2 = [d for d in diags2 if d["code"] == "group_limit"]
        self.assertEqual([(d["legacyId"], d["limit"]) for d in lim2], [("r16", 16)])
        # 5 providers * 16 rows = 80 candidate groups -> capped at 64 in total.
        rows3 = [l_row(provider=f"q{p}", title=f"Q{p}", order=p, rid=f"r{i:02d}")
                 for p in range(5) for i in range(16)]
        out3, diags3 = legacy_snapshot_to_v4(l_snap(rows=rows3))
        assert_valid_snapshot(self, out3)
        self.assertEqual(sum(len(p["groups"]) for p in out3["providers"]), 64)
        lim3 = [d for d in diags3 if d["code"] == "group_limit"]
        self.assertEqual(len(lim3), 16)
        self.assertTrue(all(d["limit"] == 64 for d in lim3))
        # Providers are ordered by (order, id) like the runtime snapshot.
        self.assertEqual([p["id"] for p in out3["providers"]], ["q0", "q1", "q2", "q3", "q4"])


class AdapterStateRevAndInputTests(unittest.TestCase):
    def test_state_rev_is_deterministic_content_fingerprint(self):
        base = l_snap(rows=[l_row(rid="fan", items=[
            l_icon(), l_slider(state_value=40), l_detail("detail", "40%")], layout_rev=1)])
        out1, _ = legacy_snapshot_to_v4(copy.deepcopy(base))
        out1b, _ = legacy_snapshot_to_v4(copy.deepcopy(base))
        self.assertEqual(out1, out1b)
        fan1 = find_group(out1, "local.fan.v2", "fan")
        for item in fan1["items"]:
            self.assertEqual(item["stateRev"] >> 32, 1)
        # Same layoutRev, changed slider state -> only the slider's rev changes.
        changed = copy.deepcopy(base)
        changed["rows"][0]["items"][1] = l_slider(state_value=45)
        out2, _ = legacy_snapshot_to_v4(changed)
        fan2 = find_group(out2, "local.fan.v2", "fan")
        revs1 = {it["id"]: it["stateRev"] for it in fan1["items"]}
        revs2 = {it["id"]: it["stateRev"] for it in fan2["items"]}
        self.assertNotEqual(revs1["main"], revs2["main"])
        self.assertEqual(revs1["lead"], revs2["lead"])
        self.assertEqual(revs1["detail"], revs2["detail"])
        # layoutRev change moves the high word of every item.
        relayout = copy.deepcopy(base)
        relayout["rows"][0]["layoutRev"] = 9
        out3, _ = legacy_snapshot_to_v4(relayout)
        for item in find_group(out3, "local.fan.v2", "fan")["items"]:
            self.assertEqual(item["stateRev"] >> 32, 9)
        # Missing/invalid layoutRev degrades to high word 0 instead of failing.
        broken = copy.deepcopy(base)
        broken["rows"][0]["layoutRev"] = "oops"
        out4, diags4 = legacy_snapshot_to_v4(broken)
        self.assertEqual([d for d in diags4 if d["severity"] == "error"], [])
        for item in find_group(out4, "local.fan.v2", "fan")["items"]:
            self.assertEqual(item["stateRev"] >> 32, 0)

    def test_debug_wrapper_and_structural_errors(self):
        inner = l_snap(rows=[l_row(rid="fan")], tiles=[l_tile(tid="fan.go", kind="action",
                                                              glyph=GLYPH_BOLT, title="Go")], seq=12)
        plain, plain_diags = legacy_snapshot_to_v4(copy.deepcopy(inner))
        wrapped, wrapped_diags = legacy_snapshot_to_v4({"snapshot": copy.deepcopy(inner),
                                                        "providers": [{"id": "x"}], "snapshotSeq": 99})
        self.assertEqual(wrapped, plain)
        self.assertEqual(wrapped_diags, plain_diags)
        self.assertEqual(wrapped["seq"], 12)
        # Empty snapshot is valid v4 with no providers and no diagnostics.
        empty, empty_diags = legacy_snapshot_to_v4({"rows": [], "tiles": [], "seq": 0})
        self.assertEqual(empty, {"schemaVersion": 4, "seq": 0, "providers": [], "truncated": False})
        self.assertEqual(empty_diags, [])
        for bad in (None, [], "x", 5):
            with self.assertRaises(ValueError):
                legacy_snapshot_to_v4(bad)
        with self.assertRaises(ValueError):
            legacy_snapshot_to_v4({"schemaVersion": 3, "rows": [], "tiles": []})
        with self.assertRaises(ValueError):
            legacy_snapshot_to_v4({"proto": 1, "rows": [], "tiles": []})
        with self.assertRaises(ValueError):
            legacy_snapshot_to_v4({"schemaVersion": 2, "rows": "no", "tiles": []})
        # Invalid seq and malformed records become diagnostics, not crashes.
        out, diags = legacy_snapshot_to_v4({"schemaVersion": 2, "seq": -5, "rows": [7, {"provider": "Bad ID"}],
                                            "tiles": []})
        self.assertEqual(out["seq"], 0)
        self.assertIn("invalid_seq", codes(diags))
        self.assertIn("invalid_legacy_record", codes(diags))
        self.assertIn("invalid_provider_id", codes(diags))

    def test_frame_bound_truncation_is_deterministic(self):
        rows = [l_row(provider="a.prov", title="A", order=1, rid="r1"),
                l_row(provider="a.prov", title="A", order=1, rid="r2"),
                l_row(provider="b.prov", title="B", order=2, rid="r1"),
                l_row(provider="b.prov", title="B", order=2, rid="r2")]
        doc = l_snap(rows=rows)
        full, full_diags = legacy_snapshot_to_v4(doc)
        self.assertFalse(full["truncated"])
        self.assertEqual([d for d in full_diags if d["severity"] == "error"], [])
        size_full = len(json.dumps(full, ensure_ascii=False, separators=(",", ":")).encode("utf-8"))
        # Two bytes below full forces dropping at least the trailing group once truncated=True
        # shrinks the JSON by one byte ("false" -> "true").
        limit = size_full - 2
        with mock.patch.object(adapter, "MAX_FRAME_BYTES", limit):
            trimmed, diags = legacy_snapshot_to_v4(copy.deepcopy(doc))
            self.assertTrue(trimmed["truncated"])
            raw = json.dumps(trimmed, ensure_ascii=False, allow_nan=False,
                             separators=(",", ":")).encode("utf-8")
            self.assertLessEqual(len(raw), limit)
            self.assertEqual([p["id"] for p in trimmed["providers"]], ["a.prov", "b.prov"])
            self.assertEqual([g["id"] for g in trimmed["providers"][0]["groups"]], ["r1", "r2"])
            self.assertEqual([g["id"] for g in trimmed["providers"][1]["groups"]], ["r1"])
            trunc_diags = [d for d in diags if d["code"] == "snapshot_truncated"]
            self.assertEqual(len(trunc_diags), 1)
            self.assertEqual((trunc_diags[0]["severity"], trunc_diags[0]["originalGroups"],
                              trunc_diags[0]["keptGroups"]), ("warning", 4, 3))
            again, _ = legacy_snapshot_to_v4(copy.deepcopy(doc))
            self.assertEqual(again, trimmed)
        # With the normal bound restored the complete projection comes back.
        restored, _ = legacy_snapshot_to_v4(doc)
        self.assertEqual(restored, full)


if __name__ == "__main__":
    unittest.main()
