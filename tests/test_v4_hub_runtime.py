"""P2 tests for ControlV4Runtime (isolated v4 Hub runtime) and minimal /v4 HTTP.

Run from the repository root:
    python -m unittest tests.test_v4_hub_runtime -v
"""
from __future__ import annotations

import copy
import hashlib
import http.client
import json
import os
import shutil
import sys
import tempfile
import unittest
from unittest import mock

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [os.path.join(ROOT, "src"), os.path.dirname(os.path.abspath(__file__))]

from deckhub2 import Hub
from deckhub2 import control_v4 as v4
from deckhub2.control_v4 import ControlV4Error
from deckhub2.control_v4_authority import AuthorityError, AuthorityTracker
from deckhub2.control_v4_runtime import (
    DEFAULT_CATALOG_VERSION, MAX_PROVIDERS, MAX_QUEUED_EVENTS, ControlV4Runtime, V4CatalogSnapshot,
    V4RuntimeError, compiled_default_catalog, load_v4_catalog,
)
import v2_fixtures as fx


# --------------------------------------------------------------------------- vectors
def slider_item(rev=1, value=40, ack=None, **prop_override):
    props = {"visible": True, "enabled": True, "busy": False, "min": 0, "max": 100, "step": 5,
             "value": value, "unit": "%", "showValue": True}
    props.update(prop_override)
    item = {"id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


def state_item(rev=1, checked=False, ack=None, **prop_override):
    props = {"label": "WiFi", "checked": checked, "enabled": True, "busy": False, "visible": True}
    props.update(prop_override)
    item = {"id": "wifi", "slot": "state", "kind": "v4.state_button", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


def split_item(rev=1, checked=False, ack=None, **prop_override):
    props = {"label": "Boost", "checked": checked, "enabled": True, "busy": False, "moreEnabled": True}
    props.update(prop_override)
    item = {"id": "boost", "slot": "action", "kind": "v4.split_state_button", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


def button_item(rev=1, ack=None, **prop_override):
    props = {"label": "Reset", "enabled": True}
    props.update(prop_override)
    item = {"id": "action", "slot": "action", "kind": "v4.button", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


def icon_item(rev=1, glyph="\ue9ca", **override):
    item = {"id": "lead", "slot": "lead", "kind": "v4.icon", "stateRev": rev, "props": {"glyph": glyph}}
    item.update(override)
    return item


def spacer_item(rev=1, item_id="gap", slot="spacer", **props):
    return {"id": item_id, "slot": slot, "kind": "v4.spacer", "stateRev": rev, "props": dict(props)}


def make_group(template="v4.slider_row", items=None, gid="fan", title="风扇控制", **override):
    group = {"id": gid, "title": title, "template": template,
             "items": items if items is not None else [slider_item()]}
    group.update(override)
    return group


def toggle_event(group_id="fan", item_id="wifi", op_id="1:1", value=True):
    return {"schemaVersion": 4, "type": "toggle", "groupId": group_id, "itemId": item_id,
            "opId": op_id, "value": value}


def click_event(group_id, item_id, op_id):
    return {"schemaVersion": 4, "type": "click", "groupId": group_id, "itemId": item_id, "opId": op_id}


def more_event(group_id, item_id, op_id):
    return {"schemaVersion": 4, "type": "more", "groupId": group_id, "itemId": item_id, "opId": op_id}


def change_event(group_id, item_id, gesture_id, value):
    return {"schemaVersion": 4, "type": "change", "groupId": group_id, "itemId": item_id,
            "gestureId": gesture_id, "value": value}


def commit_event(group_id, item_id, gesture_id, value, op_id):
    return {"schemaVersion": 4, "type": "commit", "groupId": group_id, "itemId": item_id,
            "gestureId": gesture_id, "value": value, "opId": op_id}


def encoded_size(obj):
    return len(json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8"))


def collect_keys(obj):
    if isinstance(obj, dict):
        for key, value in obj.items():
            yield key
            yield from collect_keys(value)
    elif isinstance(obj, list):
        for value in obj:
            yield from collect_keys(value)


# --------------------------------------------------------------------------- catalog
class V4CatalogRuntimeTests(unittest.TestCase):
    def test_compiled_default_catalog_is_closed_and_loaders_work(self):
        snap = load_v4_catalog()
        self.assertIsInstance(snap, V4CatalogSnapshot)
        self.assertEqual(snap.version, DEFAULT_CATALOG_VERSION)
        doc = snap.document()
        self.assertEqual(set(doc), {"schemaVersion", "catalogVersion", "primitives", "templates"})
        self.assertEqual(doc["schemaVersion"], 4)
        v4.validate_catalog(doc)
        self.assertEqual(set(doc["primitives"]), set(v4.PRIMITIVES))
        self.assertEqual(set(doc["templates"]), set(v4.TEMPLATES))
        # Returned document is a detached copy; the snapshot stays immutable.
        doc["templates"]["v4.slider_row"]["slots"].clear()
        self.assertEqual({s["slot"] for s in snap.document()["templates"]["v4.slider_row"]["slots"]},
                         {"main", "lead", "trail", "value", "spacer"})
        self.assertIn("v4.spacer", snap.document()["primitives"])
        # dict, bytes and path loaders all validate through control_v4.
        rt = ControlV4Runtime(compiled_default_catalog())
        self.assertEqual(rt.catalog_document(), snap.document())
        self.assertEqual(rt.catalog_version, DEFAULT_CATALOG_VERSION)
        raw = json.dumps(compiled_default_catalog(), ensure_ascii=False).encode("utf-8")
        from_bytes = load_v4_catalog(raw)
        self.assertEqual(from_bytes.document(), snap.document())
        self.assertEqual(from_bytes.digest, hashlib.sha256(raw).hexdigest())
        tmp = tempfile.mkdtemp(prefix="wcb2-v4cat-")
        try:
            path = os.path.join(tmp, "catalog_v4.json")
            with open(path, "wb") as fh:
                fh.write(raw)
            from_path = load_v4_catalog(path)
            self.assertEqual(from_path.document(), snap.document())
            self.assertEqual(from_path.digest, hashlib.sha256(raw).hexdigest())
        finally:
            shutil.rmtree(tmp, ignore_errors=True)
        with self.assertRaises(V4RuntimeError) as cm:
            load_v4_catalog(os.path.join(tmp, "missing.json"))
        self.assertEqual(cm.exception.code, "catalog_unreadable")

    def test_catalog_rejects_unknown_fields_bad_json_and_oversize(self):
        doc = compiled_default_catalog()
        doc["extra"] = True
        with self.assertRaises(ControlV4Error) as cm:
            load_v4_catalog(doc)
        self.assertEqual(cm.exception.code, "unknown_field")
        with self.assertRaises(ControlV4Error) as cm:
            load_v4_catalog(b" " * (v4.MAX_CATALOG_BYTES + 1))
        self.assertEqual(cm.exception.code, "frame_too_large")
        with self.assertRaises(ControlV4Error) as cm:
            load_v4_catalog(b"\xff")
        self.assertEqual(cm.exception.code, "invalid_json")
        doc = compiled_default_catalog()
        doc["templates"] = {"v4.unknown": {"slots": []}}
        with self.assertRaises(ControlV4Error) as cm:
            load_v4_catalog(doc)
        self.assertEqual(cm.exception.code, "unknown_template")

    def test_narrowed_catalog_restricts_runtime_groups(self):
        doc = compiled_default_catalog()
        doc["primitives"] = {"v4.button": {"kernel": "button"}}
        doc["templates"] = {"v4.action_tile": {"slots": [
            {"slot": "action", "primitive": ["v4.button"], "required": True},
        ]}}
        rt = ControlV4Runtime(doc)
        rt.register_provider("fan")
        with self.assertRaises(ControlV4Error) as cm:
            rt.publish_group("fan", make_group())  # slider_row not in narrowed catalog
        self.assertEqual(cm.exception.code, "unknown_template")
        self.assertEqual(rt.snapshot_v4()["providers"][0]["groups"], [])
        res = rt.publish_group("fan", make_group(template="v4.action_tile", items=[button_item()]))
        self.assertEqual(res["result"], "created")
        state_btn = state_item(rev=1)
        state_btn.update({"id": "action", "slot": "action", "kind": "v4.state_button"})
        seq = rt.snapshot_v4()["seq"]
        with self.assertRaises(ControlV4Error) as cm:
            rt.publish_group("fan", make_group(gid="tile2", template="v4.action_tile", items=[state_btn]))
        self.assertEqual(cm.exception.code, "unknown_primitive")
        self.assertEqual(rt.snapshot_v4()["seq"], seq)
        self.assertEqual([g["id"] for g in rt.snapshot_v4()["providers"][0]["groups"]], ["fan"])


# --------------------------------------------------------------------------- runtime
class RuntimeBase(unittest.TestCase):
    timeout_sec = 10.0
    # Existing fake-clock event tests should not trip provider lease expiry.
    lease_ttl = 1e12

    def setUp(self):
        self.rt = ControlV4Runtime(timeout_sec=self.timeout_sec, lease_ttl=self.lease_ttl)
        self.rt.register_provider("fan", title="Fan", order=1)

    def assertRuntimeError(self, code, fn, *args, **kwargs):
        with self.assertRaises(V4RuntimeError) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code, str(cm.exception))
        return cm.exception

    def assertControlError(self, code, fn, *args, **kwargs):
        with self.assertRaises(ControlV4Error) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code, str(cm.exception))
        return cm.exception

    def assertAuthorityError(self, code, fn, *args, **kwargs):
        with self.assertRaises(AuthorityError) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code, str(cm.exception))
        return cm.exception

    def item_dto(self, snap, group_id, item_id):
        for prov in snap["providers"]:
            for group in prov["groups"]:
                if group["id"] == group_id:
                    for item in group["items"]:
                        if item["id"] == item_id:
                            return item
        raise AssertionError(f"item {item_id!r} not found in group {group_id!r}")

    def group_dto(self, snap, group_id):
        for prov in snap["providers"]:
            for group in prov["groups"]:
                if group["id"] == group_id:
                    return group
        raise AssertionError(f"group {group_id!r} not found")

    def events_summary(self, events):
        return [(e["event"]["type"], e["event"].get("gestureId"), e["event"].get("opId"),
                 e["event"].get("value")) for e in events]


class ProviderAndGroupTests(RuntimeBase):
    def test_register_provider_and_publish_group(self):
        info = self.rt.register_provider("fan", title="Fan 2", order=5)
        self.assertFalse(info["created"])
        self.assertEqual((info["title"], info["order"]), ("Fan 2", 5))
        created = self.rt.register_provider("lamp", title="Lamp", order=2)
        self.assertTrue(created["created"])
        snap = self.rt.snapshot_v4()
        self.assertEqual([p["id"] for p in snap["providers"]], ["lamp", "fan"])  # order, then id
        self.assertEqual(snap["providers"][0]["order"], 2)
        res = self.rt.publish_group("fan", make_group())
        self.assertEqual((res["result"], res["ok"], res["noop"]), ("created", True, False))
        self.assertEqual(res["group"]["items"][0]["stateRev"], 1)
        # bytes payloads use control_v4.parse_group (strict UTF-8 JSON)
        raw = json.dumps(make_group(gid="fan2", items=[slider_item(rev=0)]), ensure_ascii=False).encode("utf-8")
        res_bytes = self.rt.publish_group("fan", raw)
        self.assertEqual(res_bytes["result"], "created")
        snap = self.rt.snapshot_v4("fan")
        self.assertEqual([g["id"] for g in snap["providers"][0]["groups"]], ["fan", "fan2"])
        self.assertEqual(self.item_dto(snap, "fan2", "duty")["stateRev"], 0)
        # Identical republish is a no-op: no seq bump, nothing replaced.
        seq = snap["seq"]
        noop = self.rt.publish_group("fan", make_group())
        self.assertEqual((noop["result"], noop["noop"]), ("unchanged", True))
        self.assertEqual(self.rt.snapshot_v4()["seq"], seq)
        # Real replacement bumps seq and keeps insertion order.
        replaced = self.rt.publish_group("fan", make_group(title="新标题"))
        self.assertEqual(replaced["result"], "replaced")
        snap = self.rt.snapshot_v4("fan")
        self.assertGreater(snap["seq"], seq)
        self.assertEqual([g["id"] for g in snap["providers"][0]["groups"]], ["fan", "fan2"])
        self.assertEqual(snap["providers"][0]["groups"][0]["title"], "新标题")
        # Unknown provider is rejected before any parsing/state change.
        before = self.rt.snapshot_v4()
        err = self.assertRuntimeError("unknown_provider", self.rt.publish_group, "ghost", make_group())
        self.assertEqual(err.status, 404)
        self.assertEqual(self.rt.snapshot_v4(), before)
        # Provider title/order validation and provider id validation.
        self.assertRuntimeError("invalid_provider_id", self.rt.register_provider, "Bad Id")
        self.assertRuntimeError("invalid_title", self.rt.register_provider, "x2", title="a\nb")
        self.assertRuntimeError("invalid_title", self.rt.register_provider, "x3", title="x" * 65)
        self.assertRuntimeError("invalid_order", self.rt.register_provider, "x4", order=True)
        retired = self.rt.unregister_provider("lamp")
        self.assertTrue(retired["retired"])
        self.assertEqual([p["id"] for p in self.rt.snapshot_v4()["providers"]], ["fan"])

    def test_invalid_group_rejected_with_zero_state_change(self):
        self.rt.publish_group("fan", make_group())
        before = self.rt.snapshot_v4()
        seq_before = before["seq"]
        cases = []

        g = make_group(title="x2")
        g["xaml"] = "<x/>"
        cases.append(("unknown_field", g, "unknown_field"))
        g = make_group(title="x2")
        del g["template"]
        cases.append(("missing_field", g, "missing_field"))
        cases.append(("bad_title", make_group(gid="g2", title="a\nb"), "invalid_text"))
        cases.append(("too_many_items", make_group(gid="g2", items=[slider_item()] * 6), "too_many_items"))
        cases.append(("bad_template", make_group(gid="g2", template="v4.nope"), "unknown_template"))
        second = slider_item()
        second["id"] = "duty2"
        cases.append(("dup_slot", make_group(gid="g2", items=[slider_item(), second]), "duplicate_slot"))
        cases.append(("neg_rev", make_group(gid="g2", items=[slider_item(rev=-1)]), "invalid_number"))
        cases.append(("missing_required_slot", make_group(gid="g2", template="v4.slider_with_state"),
                      "missing_slot"))
        bad_kind = {"id": "duty", "slot": "main", "kind": "v4.button", "stateRev": 1,
                    "props": {"label": "x"}}
        cases.append(("bad_kind", make_group(gid="g2", items=[bad_kind]), "invalid_kind"))
        bad_props = slider_item()
        bad_props["props"]["style"] = "x"
        cases.append(("unknown_props", make_group(gid="g2", items=[bad_props]), "unknown_field"))
        cases.append(("dup_item_id", make_group(gid="g2", items=[slider_item(), icon_item(id="duty")]),
                      "duplicate_id"))
        raw_dup = b'{"id":"fan","id":"fan","title":"x","template":"v4.slider_row","items":[]}'
        cases.append(("raw_dup_key", raw_dup, "duplicate_key"))
        raw_nan = (b'{"id":"g2","title":"x","template":"v4.slider_row","items":[{"id":"duty",'
                   b'"slot":"main","kind":"v4.slider","stateRev":1,"props":{"min":NaN,'
                   b'"max":100,"step":5,"value":40}}]}')
        cases.append(("raw_nan", raw_nan, "non_finite_number"))
        cases.append(("raw_utf8", b"\xff", "invalid_json"))
        cases.append(("oversize", b" " * (v4.MAX_FRAME_BYTES + 1), "frame_too_large"))
        # Replacing the existing group with an invalid payload must also change nothing.
        g = make_group()
        g["items"][0]["props"]["min"] = 500  # value 40 < min
        cases.append(("existing_bad_replace", g, "value_out_of_range"))

        for label, payload, code in cases:
            with self.subTest(case=label):
                before_case = self.rt.snapshot_v4()
                if isinstance(payload, bytes):
                    with self.assertRaises(ControlV4Error) as cm:
                        self.rt.publish_group("fan", payload)
                else:
                    with self.assertRaises(ControlV4Error) as cm:
                        self.rt.publish_group("fan", copy.deepcopy(payload))
                self.assertEqual(cm.exception.code, code, str(cm.exception))
                self.assertEqual(self.rt.snapshot_v4(), before_case)
        self.assertEqual(self.rt.snapshot_v4(), before)
        self.assertEqual(self.rt.snapshot_v4()["seq"], seq_before)
        self.assertEqual([g["id"] for g in self.rt.snapshot_v4("fan")["providers"][0]["groups"]], ["fan"])

    def test_publish_replace_revision_guards(self):
        self.rt.publish_group("fan", make_group(items=[slider_item(rev=5, value=40), icon_item(rev=1)]))
        before = self.rt.snapshot_v4()
        # Older stateRev for a retained item: stale, zero state change.
        stale = make_group(items=[slider_item(rev=4, value=40), icon_item(rev=1)])
        err = self.assertRuntimeError("stale_revision", self.rt.publish_group, "fan", stale)
        self.assertEqual((err.status, err.extra["itemId"]), (409, "duty"))
        self.assertEqual(self.rt.snapshot_v4(), before)
        # Equal revision with different content: conflict, zero state change.
        conflict = make_group(items=[slider_item(rev=5, value=45), icon_item(rev=1)])
        self.assertRuntimeError("revision_conflict", self.rt.publish_group, "fan", conflict)
        self.assertEqual(self.rt.snapshot_v4(), before)
        # Equal revision with identical content is an idempotent no-op.
        same = self.rt.publish_group("fan", make_group(items=[slider_item(rev=5, value=40), icon_item(rev=1)]))
        self.assertEqual((same["result"], same["noop"]), ("unchanged", True))
        self.assertEqual(self.rt.snapshot_v4(), before)
        # Newer revision replaces; dropping an item is allowed (clears its pending).
        newer = self.rt.publish_group("fan", make_group(items=[slider_item(rev=6, value=45)]))
        self.assertEqual(newer["result"], "replaced")
        snap = self.rt.snapshot_v4("fan")
        self.assertEqual([i["id"] for i in self.group_dto(snap, "fan")["items"]], ["duty"])
        duty = self.item_dto(snap, "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["props"]["value"]), (6, 45))

    def test_group_and_provider_limits(self):
        rt = ControlV4Runtime()
        for i in range(MAX_PROVIDERS):
            rt.register_provider(f"p{i:02d}")
        err = self.assertRuntimeError("provider_limit", rt.register_provider, "p99")
        self.assertEqual((err.status, err.extra["limit"]), (422, MAX_PROVIDERS))
        self.assertEqual(len(rt.snapshot_v4()["providers"]), MAX_PROVIDERS)
        # Re-registering an existing provider is still allowed at the limit.
        self.assertFalse(rt.register_provider("p00", title="P0")["created"])

        rt2 = ControlV4Runtime()
        for pid in ("p0", "p1", "p2", "p3", "p4"):
            rt2.register_provider(pid)
        for i in range(16):
            rt2.publish_group("p0", make_group(gid=f"g{i:02d}"))
        before = rt2.snapshot_v4()
        err = self.assertRuntimeError("too_many_groups", rt2.publish_group, "p0", make_group(gid="g16"))
        self.assertEqual(err.extra["limit"], 16)
        self.assertEqual(rt2.snapshot_v4(), before)
        for pid in ("p1", "p2", "p3"):
            for i in range(16):
                rt2.publish_group(pid, make_group(gid=f"g{i:02d}"))
        total = sum(len(p["groups"]) for p in rt2.snapshot_v4()["providers"])
        self.assertEqual(total, 64)
        before = rt2.snapshot_v4()
        err = self.assertRuntimeError("too_many_groups", rt2.publish_group, "p4", make_group(gid="g00"))
        self.assertEqual(err.extra["limit"], 64)
        self.assertEqual(rt2.snapshot_v4(), before)
        # Replacing an existing group does not consume a new slot.
        self.assertEqual(rt2.publish_group("p0", make_group(gid="g00", title="new"))["result"], "replaced")
        rt2.unregister_provider("p3")
        self.assertEqual(rt2.publish_group("p4", make_group(gid="g00"))["result"], "created")

    def test_spacer_publish_patch_full_group_and_no_events(self):
        res = self.rt.publish_group("fan", make_group(
            gid="spacer_demo", template="v4.slider_row",
            items=[slider_item(rev=1), spacer_item(rev=1, width=16, grow=False)]))
        self.assertEqual((res["result"], res["ok"]), ("created", True))
        snap = self.rt.snapshot_v4("fan")
        gap = self.item_dto(snap, "spacer_demo", "gap")
        self.assertEqual((gap["kind"], gap["slot"], gap["stateRev"]), ("v4.spacer", "spacer", 1))
        self.assertEqual(gap["props"], {"width": 16, "grow": False})
        self.assertNotIn("pending", gap)
        # Authoritative patches may adjust width/grow; width=0 + grow=true is valid.
        patched = self.rt.patch_item("fan", "spacer_demo", spacer_item(rev=2, width=0, grow=True))
        self.assertEqual((patched["result"], patched["pending"]), ("accepted", None))
        gap = self.item_dto(self.rt.snapshot_v4("fan"), "spacer_demo", "gap")
        self.assertEqual((gap["stateRev"], gap["props"]), (2, {"width": 0, "grow": True}))
        self.assertNotIn("ackOpId", gap)
        # Invalid spacer patches fail closed with zero state change.
        before = self.rt.snapshot_v4()
        for payload, code in [
            (spacer_item(rev=3, width=0, grow=False), "invalid_spacer"),
            (spacer_item(rev=3), "invalid_spacer"),
            (spacer_item(rev=3, width=-1), "value_out_of_range"),
            (spacer_item(rev=3, width=481), "value_out_of_range"),
            (spacer_item(rev=3, grow=1), "invalid_type"),
            (spacer_item(rev=3, width=8, glyph="\ue777"), "unknown_field"),
            (spacer_item(rev=3, width=8, enabled=True), "unknown_field"),
        ]:
            with self.subTest(code=code, payload=payload):
                self.assertControlError(code, self.rt.patch_item, "fan", "spacer_demo", payload)
                self.assertEqual(self.rt.snapshot_v4(), before)
        # Spacer is non-interactive: every event type is rejected without pending/queue/opId use.
        for ev in [
            toggle_event("spacer_demo", "gap", "sp:1", True),
            click_event("spacer_demo", "gap", "sp:2"),
            more_event("spacer_demo", "gap", "sp:3"),
            change_event("spacer_demo", "gap", "spg", 5),
            commit_event("spacer_demo", "gap", "spg", 5, "sp:4"),
        ]:
            with self.subTest(event=ev["type"]):
                self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan", ev, now=1.0)
        self.assertEqual(self.rt.poll_provider_events("fan", drain=False), [])
        self.assertNotIn("pending", self.item_dto(self.rt.snapshot_v4("fan"), "spacer_demo", "gap"))
        # Five items fill all five slots of slider_row and are accepted.
        five = make_group(gid="full_five", template="v4.slider_row", items=[
            slider_item(),
            icon_item(),
            {"id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 1,
             "props": {"mode": "click", "glyph": "\ue777"}},
            {"id": "value", "slot": "value", "kind": "v4.text", "stateRev": 1,
             "props": {"text": "40%"}},
            spacer_item(grow=True),
        ])
        self.assertEqual(self.rt.publish_group("fan", five)["result"], "created")
        self.assertEqual(len(self.group_dto(self.rt.snapshot_v4("fan"), "full_five")["items"]), 5)
        # A sixth item is rejected by the raised 5-item limit.
        six = make_group(gid="full_six", template="v4.slider_row", items=five["items"] + [spacer_item(grow=True)])
        self.assertControlError("too_many_items", self.rt.publish_group, "fan", six)


class PatchAndAckTests(RuntimeBase):
    def test_patch_item_revision_rules_and_zero_state_on_failure(self):
        self.rt.publish_group("fan", make_group(items=[slider_item(rev=1, value=40)]))
        res = self.rt.patch_item("fan", "fan", slider_item(rev=2, value=45))
        self.assertEqual((res["result"], res["ok"], res["applied"]), ("accepted", True, True))
        self.assertEqual((res["stateRev"], res["item"]["props"]["value"], res["pending"]), (2, 45, None))
        snap = self.rt.snapshot_v4("fan")
        duty = self.item_dto(snap, "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["props"]["value"]), (2, 45))
        applied = self.rt.snapshot_v4()
        # Older revision is stale even when carrying an ack/value; zero state change.
        stale = self.rt.patch_item("fan", "fan", slider_item(rev=1, value=60, ack="9:9"))
        self.assertEqual((stale["result"], stale["ok"], stale["applied"], stale["stateRev"]),
                         ("stale", False, False, 2))
        self.assertEqual(self.rt.snapshot_v4(), applied)
        # Equal revision never re-applies conflicting content: idempotent duplicate.
        dup = self.rt.patch_item("fan", "fan", slider_item(rev=2, value=100))
        self.assertEqual((dup["result"], dup["ok"], dup["applied"], dup["stateRev"]),
                         ("duplicate", True, False, 2))
        self.assertEqual(self.rt.snapshot_v4(), applied)
        # Bytes payload uses strict JSON + validate_item; revision 3 applies.
        raw = json.dumps(slider_item(rev=3, value=50)).encode("utf-8")
        res3 = self.rt.patch_item("fan", "fan", raw)
        self.assertEqual((res3["result"], res3["stateRev"]), ("accepted", 3))
        after = self.rt.snapshot_v4()
        # Unknown targets and invalid items never mutate state.
        self.assertRuntimeError("unknown_provider", self.rt.patch_item, "ghost", "fan", slider_item(rev=4))
        self.assertRuntimeError("unknown_group", self.rt.patch_item, "fan", "nogroup", slider_item(rev=4))
        other = slider_item(rev=4)
        other["id"] = "other"
        err = self.assertRuntimeError("unknown_item", self.rt.patch_item, "fan", "fan", other)
        self.assertEqual(err.status, 404)
        bad = slider_item(rev=4)
        bad["x"] = 1
        self.assertControlError("unknown_field", self.rt.patch_item, "fan", "fan", bad)
        self.assertControlError("not_quantized", self.rt.patch_item, "fan", "fan", slider_item(rev=4, value=42))
        self.assertControlError("value_out_of_range", self.rt.patch_item, "fan", "fan",
                                slider_item(rev=4, value=140))
        self.assertControlError("invalid_text", self.rt.patch_item, "fan", "fan",
                                slider_item(rev=4, value=50, ack="bad id"))
        self.assertControlError("duplicate_key", self.rt.patch_item, "fan", "fan",
                                b'{"id":"duty","id":"duty","slot":"main","kind":"v4.slider","stateRev":4,"props":{}}')
        self.assertEqual(self.rt.snapshot_v4(), after)

    def test_patch_forbids_kind_and_slot_changes(self):
        self.rt.publish_group("fan", make_group(gid="tile", title="Tile", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        before = self.rt.snapshot_v4()
        # state_button is allowed by the action slot in the template, but not for this existing item.
        bad_kind = {"id": "action", "slot": "action", "kind": "v4.state_button", "stateRev": 2,
                    "props": {"label": "Reset", "checked": False, "enabled": True}}
        err = self.assertRuntimeError("kind_changed", self.rt.patch_item, "fan", "tile", bad_kind)
        self.assertEqual(err.status, 409)
        self.assertEqual(self.rt.snapshot_v4(), before)
        # Moving the existing id into another slot is rejected before validation of the new layout.
        bad_slot = {"id": "action", "slot": "label", "kind": "v4.text", "stateRev": 2,
                    "props": {"text": "hi"}}
        self.assertRuntimeError("slot_changed", self.rt.patch_item, "fan", "tile", bad_slot)
        self.assertEqual(self.rt.snapshot_v4(), before)
        # A kind not allowed by the item's current slot fails schema validation even earlier.
        incompatible = button_item(rev=2)
        incompatible["slot"] = "label"
        self.assertControlError("invalid_kind", self.rt.patch_item, "fan", "tile", incompatible)
        self.assertEqual(self.rt.snapshot_v4(), before)
        # A valid newer revision still applies.
        ok = self.rt.patch_item("fan", "tile", button_item(rev=2, label="Restart"))
        self.assertEqual((ok["result"], ok["item"]["props"]["label"]), ("accepted", "Restart"))

    def test_toggle_pending_wrong_ack_and_atomic_ack(self):
        grp = make_group(template="v4.slider_with_state",
                         items=[slider_item(rev=1, value=40), state_item(rev=1, checked=False)])
        self.rt.publish_group("fan", grp)
        res = self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=100.0)
        self.assertEqual((res["type"], res["opId"], res["seq"]), ("toggle", "1:1", 1))
        snap = self.rt.snapshot_v4("fan")
        wifi = self.item_dto(snap, "fan", "wifi")
        self.assertEqual(wifi["props"]["checked"], False)
        self.assertEqual(wifi["pending"], {"opId": "1:1", "type": "toggle", "desired": True, "deadline": 110.0})
        # Duplicate input while pending is ignored, no second event, and opId is not consumed.
        self.assertAuthorityError("pending", self.rt.handle_event, "fan", toggle_event(op_id="1:2", value=False), now=101.0)
        # Identical republish is a pure no-op and keeps the pending slot alive.
        noop = self.rt.publish_group("fan", grp)
        self.assertEqual(noop["result"], "unchanged")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:1")
        # A patch without the matching ackOpId updates the model but keeps pending.
        wrong = self.rt.patch_item("fan", "fan", state_item(rev=2, checked=True, ack="1:999"))
        self.assertEqual((wrong["result"], wrong["acked"]), ("updated_pending", False))
        self.assertEqual(wrong["pending"]["opId"], "1:1")
        # Atomic newer patch with matching ackOpId clears pending.
        acked = self.rt.patch_item("fan", "fan", state_item(rev=3, checked=True, ack="1:1"))
        self.assertEqual((acked["result"], acked["acked"], acked["applied"], acked["pending"]),
                         ("acked", True, True, None))
        snap = self.rt.snapshot_v4("fan")
        wifi = self.item_dto(snap, "fan", "wifi")
        self.assertNotIn("pending", wifi)
        self.assertEqual((wifi["stateRev"], wifi["ackOpId"], wifi["props"]["checked"]), (3, "1:1", True))
        # Re-sending the same revision (even with the old ack) is a duplicate, never a second ack.
        again = self.rt.patch_item("fan", "fan", state_item(rev=3, checked=True, ack="1:1"))
        self.assertEqual((again["result"], again["applied"], again["pending"]), ("duplicate", False, None))
        # A newer authoritative patch that omits ackOpId drops the stale ack from the envelope.
        fresh = self.rt.patch_item("fan", "fan", state_item(rev=4, checked=True))
        self.assertEqual(fresh["result"], "accepted")
        self.assertNotIn("ackOpId", self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi"))
        # Only the accepted toggle ever entered the provider queue; wrong/stale acks never ack.
        events = self.rt.poll_provider_events("fan")
        self.assertEqual([e["event"]["opId"] for e in events], ["1:1"])
        self.assertEqual(events[0]["event"]["value"], True)

    def test_toggle_rejections_do_not_consume_opid(self):
        self.rt.publish_group("fan", make_group(template="v4.slider_with_state",
                                                items=[slider_item(rev=1), state_item(rev=1)]))
        self.rt.patch_item("fan", "fan", state_item(rev=2, enabled=False))
        seq = self.rt.snapshot_v4()["seq"]
        self.assertAuthorityError("disabled", self.rt.handle_event, "fan", toggle_event(op_id="1:1"), now=1.0)
        self.assertEqual(self.rt.snapshot_v4()["seq"], seq)
        self.rt.patch_item("fan", "fan", state_item(rev=3, enabled=True, busy=True))
        self.assertAuthorityError("busy", self.rt.handle_event, "fan", toggle_event(op_id="1:1"), now=2.0)
        self.rt.patch_item("fan", "fan", state_item(rev=4, enabled=True, busy=False, status="offline"))
        self.assertAuthorityError("offline", self.rt.handle_event, "fan", toggle_event(op_id="1:1"), now=3.0)
        self.rt.patch_item("fan", "fan", state_item(rev=5, status="ok", visible=False))
        self.assertAuthorityError("not_visible", self.rt.handle_event, "fan", toggle_event(op_id="1:1"), now=4.0)
        self.rt.patch_item("fan", "fan", state_item(rev=6, visible=True, checked=True))
        self.assertAuthorityError("no_change", self.rt.handle_event, "fan", toggle_event(op_id="1:1", value=True),
                                  now=5.0)
        self.assertControlError("invalid_type", self.rt.handle_event, "fan",
                                toggle_event(op_id="1:1", value=1), now=5.5)
        self.assertEqual(self.rt.poll_provider_events("fan", drain=False), [])
        snap = self.rt.snapshot_v4("fan")
        self.assertNotIn("pending", self.item_dto(snap, "fan", "wifi"))
        # None of the rejected attempts consumed opId "1:1"; a valid change now succeeds with it.
        res = self.rt.handle_event("fan", toggle_event(op_id="1:1", value=False), now=6.0)
        self.assertEqual(res["opId"], "1:1")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:1")
        # Accepted opIds are replayed-rejected forever (within the LRU window).
        self.assertRuntimeError("replay", self.rt.handle_event, "fan", toggle_event(op_id="1:1", value=False), now=7.0)

    def test_pending_timeout_no_retry_then_explicit_reinput(self):
        self.rt.publish_group("fan", make_group(template="v4.slider_with_state",
                                                items=[slider_item(rev=1), state_item(rev=1)]))
        self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=100.0)
        self.assertEqual(self.rt.tick(109.999), [])
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:1")
        seq_before = self.rt.snapshot_v4()["seq"]
        expired = self.rt.tick(110.0)
        self.assertEqual(expired, [{"provider": "fan", "groupId": "fan", "itemId": "wifi"}])
        snap = self.rt.snapshot_v4("fan")
        self.assertGreater(snap["seq"], seq_before)
        wifi = self.item_dto(snap, "fan", "wifi")
        self.assertNotIn("pending", wifi)
        self.assertEqual((wifi["stateRev"], wifi["props"]["checked"]), (1, False))
        # Timeout never generates a retry event; the original toggle is still queued once.
        events = self.rt.poll_provider_events("fan")
        self.assertEqual([(e["event"]["type"], e["event"]["opId"]) for e in events], [("toggle", "1:1")])
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        # Explicit re-input (new opId) works after timeout.
        res = self.rt.handle_event("fan", toggle_event(op_id="1:2", value=True), now=111.0)
        self.assertEqual(res["opId"], "1:2")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:2")
        self.assertRuntimeError("invalid_now", self.rt.tick, float("nan"))
        self.assertRuntimeError("invalid_now", self.rt.handle_event, "fan",
                                toggle_event("fan", "wifi", "1:3"), now=float("inf"))


class EphemeralAndSliderTests(RuntimeBase):
    def test_split_more_and_button_click_are_ephemeral(self):
        self.rt.publish_group("fan", make_group(gid="split", title="Split", template="v4.split_tile",
                                                items=[split_item(rev=1)]))
        self.rt.handle_event("fan", toggle_event("split", "boost", "1:1", True), now=0.0)
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "split", "boost")["pending"]["opId"], "1:1")
        # 'more' is independent: accepted while main is pending, never creates pending.
        r1 = self.rt.handle_event("fan", more_event("split", "boost", "1:2"), now=0.5)
        r2 = self.rt.handle_event("fan", more_event("split", "boost", "1:3"), now=0.6)
        self.assertEqual((r1["type"], r2["type"]), ("more", "more"))
        boost = self.item_dto(self.rt.snapshot_v4("fan"), "split", "boost")
        self.assertEqual(boost["pending"]["opId"], "1:1")
        self.assertEqual(boost["pending"]["type"], "toggle")
        # Split main is a toggle region, not a plain click button.
        self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan",
                                  click_event("split", "boost", "1:4"), now=0.7)
        events = self.rt.poll_provider_events("fan")
        self.assertEqual([(e["event"]["type"], e["event"]["opId"], e["seq"]) for e in events],
                         [("toggle", "1:1", 1), ("more", "1:2", 2), ("more", "1:3", 3)])
        # Ack main; then disable only the more region.
        ack = self.rt.patch_item("fan", "split", split_item(rev=2, checked=True, ack="1:1"))
        self.assertEqual((ack["result"], ack["pending"]), ("acked", None))
        self.rt.patch_item("fan", "split", split_item(rev=3, checked=True, moreEnabled=False))
        self.assertAuthorityError("disabled", self.rt.handle_event, "fan",
                                  more_event("split", "boost", "1:5"), now=1.0)
        # Main toggle still allowed because only moreEnabled is false.
        ok = self.rt.handle_event("fan", toggle_event("split", "boost", "1:6", False), now=1.1)
        self.assertEqual(ok["type"], "toggle")
        self.assertEqual([e["event"]["opId"] for e in self.rt.poll_provider_events("fan")], ["1:6"])

        # Plain action button: click is ephemeral and repeatable, never pending; more is invalid.
        self.rt.publish_group("fan", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        c1 = self.rt.handle_event("fan", click_event("btn", "action", "2:1"), now=2.0)
        c2 = self.rt.handle_event("fan", click_event("btn", "action", "2:2"), now=2.1)
        self.assertEqual((c1["type"], c2["type"]), ("click", "click"))
        self.assertNotIn("pending", self.item_dto(self.rt.snapshot_v4("fan"), "btn", "action"))
        self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan",
                                  more_event("btn", "action", "2:3"), now=2.2)
        self.rt.patch_item("fan", "btn", button_item(rev=2, enabled=False))
        self.assertAuthorityError("disabled", self.rt.handle_event, "fan",
                                  click_event("btn", "action", "2:4"), now=2.3)
        btn_events = self.rt.poll_provider_events("fan")
        self.assertEqual([e["event"]["opId"] for e in btn_events], ["2:1", "2:2"])

    def test_slider_change_preview_and_commit_lane_order(self):
        self.rt.publish_group("fan", make_group(items=[slider_item(rev=1, value=40)]))
        c = lambda g, v: change_event("fan", "duty", g, v)  # noqa: E731
        k = lambda g, v, op: commit_event("fan", "duty", g, v, op)  # noqa: E731
        # Previews coalesce within the current gesture and never change authoritative state or pending.
        self.rt.handle_event("fan", c("g1", 10), now=10.0)
        self.rt.handle_event("fan", c("g1", 20), now=10.1)
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual((duty["props"]["value"], duty["stateRev"]), (40, 1))
        self.assertNotIn("pending", duty)
        self.assertAuthorityError("value_out_of_range", self.rt.handle_event, "fan", c("g1", 120), now=10.2)
        self.assertAuthorityError("not_quantized", self.rt.handle_event, "fan", c("g1", 22), now=10.3)
        # Commit pins the gesture: the pending queued changes for g1 are folded into the commit itself.
        res = self.rt.handle_event("fan", k("g1", 20, "1:1"), now=10.4)
        self.assertEqual(res["type"], "commit")
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual(duty["pending"], {"opId": "1:1", "type": "commit", "desired": 20.0, "deadline": 20.4})
        self.assertEqual(duty["props"]["value"], 40)  # authoritative value waits for Provider ack
        # A second commit while one is pending is rejected before it can touch the lane/queue.
        self.assertAuthorityError("pending", self.rt.handle_event, "fan", k("g2", 35, "1:2"), now=10.5)
        # New gesture previews are accepted while commit g1 is pending; they must not replace pending or commit.
        self.rt.handle_event("fan", c("g2", 30), now=10.6)
        self.rt.handle_event("fan", c("g2", 35), now=10.7)
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual((duty["pending"]["opId"], duty["pending"]["desired"]), ("1:1", 20.0))
        # Queue order: commit g1 first, then coalesced latest preview of g2. No g1 preview can precede it.
        peek = self.rt.poll_provider_events("fan", drain=False)
        self.assertEqual(self.events_summary(peek),
                         [("commit", "g1", "1:1", 20.0), ("change", "g2", None, 35.0)])
        self.assertEqual([e["seq"] for e in peek], [3, 5])
        # Peek does not drain; drain returns the same two envelopes once.
        drained = self.rt.poll_provider_events("fan")
        self.assertEqual(drained, peek)
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        # Stale revision carrying the ack is dropped: value 5/ack never applied, pending remains.
        stale = self.rt.patch_item("fan", "fan", slider_item(rev=0, value=5, ack="1:1"))
        self.assertEqual((stale["result"], stale["applied"]), ("stale", False))
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual((duty["pending"]["opId"], duty["props"]["value"]), ("1:1", 40))
        # Newer authoritative patch with ackOpId atomically commits value and clears pending.
        acked = self.rt.patch_item("fan", "fan", slider_item(rev=2, value=20, ack="1:1"))
        self.assertEqual((acked["result"], acked["pending"]), ("acked", None))
        # Commit g2 now accepted as a new op; a late change g3 after it queues behind, never over it.
        self.rt.handle_event("fan", k("g2", 35, "1:2"), now=11.0)
        self.rt.handle_event("fan", c("g3", 95), now=11.1)
        events = self.rt.poll_provider_events("fan")
        self.assertEqual(self.events_summary(events),
                         [("commit", "g2", "1:2", 35.0), ("change", "g3", None, 95.0)])
        final = self.rt.patch_item("fan", "fan", slider_item(rev=3, value=35, ack="1:2"))
        self.assertEqual(final["result"], "acked")
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["props"]["value"], duty["ackOpId"]), (3, 35, "1:2"))
        self.assertNotIn("pending", duty)
        # Commit value must still be validated against the slider before entering any lane.
        self.assertAuthorityError("not_quantized", self.rt.handle_event, "fan", k("g4", 37, "1:3"), now=12.0)
        self.assertAuthorityError("value_out_of_range", self.rt.handle_event, "fan", k("g4", 105, "1:3"), now=12.0)
        self.assertEqual(self.rt.poll_provider_events("fan", drain=False), [])


class InvalidationAndQueueLimitTests(RuntimeBase):
    def test_toggle_pending_invalidated_by_disabled_busy_offline_and_visible(self):
        self.rt.publish_group("fan", make_group(template="v4.slider_with_state",
                                                items=[slider_item(rev=1), state_item(rev=1)]))
        # enabled=false clears the pending toggle and reports invalidated (not acked).
        self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=1.0)
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:1")
        res = self.rt.patch_item("fan", "fan", state_item(rev=2, enabled=False))
        self.assertEqual((res["result"], res["ok"], res["applied"], res["acked"], res["pending"]),
                         ("invalidated", True, True, False, None))
        wifi = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")
        self.assertNotIn("pending", wifi)
        self.assertNotIn("ackOpId", wifi)
        self.assertEqual((wifi["stateRev"], wifi["props"]["checked"], wifi["props"]["enabled"]), (2, False, False))
        # Re-enabled: a new opId is accepted (and pending works again).
        self.assertEqual(self.rt.patch_item("fan", "fan", state_item(rev=3, enabled=True))["result"], "accepted")
        res = self.rt.handle_event("fan", toggle_event(op_id="1:2", value=True), now=2.0)
        self.assertEqual(res["opId"], "1:2")
        # busy=true clears pending.
        res = self.rt.patch_item("fan", "fan", state_item(rev=4, enabled=True, busy=True))
        self.assertEqual((res["result"], res["applied"], res["pending"]), ("invalidated", True, None))
        self.assertNotIn("pending", self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi"))
        # status=offline clears pending.
        self.assertEqual(self.rt.patch_item("fan", "fan", state_item(rev=5, enabled=True, busy=False, status="ok"))["result"], "accepted")
        self.rt.handle_event("fan", toggle_event(op_id="1:3", value=True), now=3.0)
        res = self.rt.patch_item("fan", "fan", state_item(rev=6, enabled=True, busy=False, status="offline"))
        self.assertEqual((res["result"], res["applied"], res["pending"]), ("invalidated", True, None))
        self.assertNotIn("pending", self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi"))
        # visible=false clears pending.
        self.assertEqual(self.rt.patch_item("fan", "fan", state_item(rev=7, status="ok", visible=True))["result"], "accepted")
        self.rt.handle_event("fan", toggle_event(op_id="1:4", value=True), now=4.0)
        res = self.rt.patch_item("fan", "fan", state_item(rev=8, visible=False))
        self.assertEqual((res["result"], res["applied"], res["pending"]), ("invalidated", True, None))
        self.assertNotIn("pending", self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi"))
        # After making it interactive again, an explicit new op is accepted.
        self.assertEqual(self.rt.patch_item("fan", "fan", state_item(rev=9, visible=True))["result"], "accepted")
        res = self.rt.handle_event("fan", toggle_event(op_id="1:5", value=True), now=5.0)
        self.assertEqual(res["opId"], "1:5")
        # Ack and disable in the same authoritative patch: matching ack wins (acked, not invalidated).
        res = self.rt.patch_item("fan", "fan", state_item(rev=10, checked=True, enabled=False, ack="1:5"))
        self.assertEqual((res["result"], res["acked"], res["applied"], res["pending"]),
                         ("acked", True, True, None))
        wifi = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")
        self.assertEqual((wifi["stateRev"], wifi["ackOpId"], wifi["props"]["checked"], wifi["props"]["enabled"]),
                         (10, "1:5", True, False))
        self.assertNotIn("pending", wifi)
        # While disabled, a new toggle is rejected and its opId stays unused.
        self.assertAuthorityError("disabled", self.rt.handle_event, "fan",
                                  toggle_event(op_id="1:6", value=False), now=6.0)
        self.assertEqual(self.rt.patch_item("fan", "fan", state_item(rev=11, checked=True, enabled=True))["result"], "accepted")
        res = self.rt.handle_event("fan", toggle_event(op_id="1:6", value=False), now=7.0)
        self.assertEqual((res["opId"], self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"]),
                         ("1:6", "1:6"))
        # Only accepted ops were queued once each; invalidation never retries or fabricates events.
        events = self.rt.poll_provider_events("fan")
        self.assertEqual([e["event"]["opId"] for e in events], ["1:1", "1:2", "1:3", "1:4", "1:5", "1:6"])

    def test_commit_pending_invalidated_clears_slider_lane_and_ack_priority(self):
        self.rt.publish_group("fan", make_group(items=[slider_item(rev=1, value=40)]))
        # A pending commit with its gesture preview folded into the lane.
        self.rt.handle_event("fan", change_event("fan", "duty", "g1", 20), now=1.0)
        self.rt.handle_event("fan", commit_event("fan", "duty", "g1", 20, "2:1"), now=1.1)
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")["pending"]["opId"], "2:1")
        # busy=true without a matching ack -> invalidated: pending and the whole item lane are cleared.
        res = self.rt.patch_item("fan", "fan", slider_item(rev=2, value=40, busy=True))
        self.assertEqual((res["result"], res["ok"], res["applied"], res["acked"], res["pending"]),
                         ("invalidated", True, True, False, None))
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertNotIn("pending", duty)
        self.assertNotIn("ackOpId", duty)
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        # Busy cleared: a fresh commit op is accepted and queued again.
        self.assertEqual(self.rt.patch_item("fan", "fan", slider_item(rev=3, value=40, busy=False))["result"], "accepted")
        res = self.rt.handle_event("fan", commit_event("fan", "duty", "g2", 35, "2:2"), now=2.0)
        self.assertEqual((res["opId"], self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")["pending"]["opId"]),
                         ("2:2", "2:2"))
        self.assertEqual([e["event"]["opId"] for e in self.rt.poll_provider_events("fan")], ["2:2"])
        # Ack + enabled=false in the same patch: ack wins over invalidation.
        res = self.rt.patch_item("fan", "fan", slider_item(rev=4, value=35, enabled=False, ack="2:2"))
        self.assertEqual((res["result"], res["acked"], res["applied"], res["pending"]),
                         ("acked", True, True, None))
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["ackOpId"], duty["props"]["value"], duty["props"]["enabled"]),
                         (4, "2:2", 35, False))
        self.assertNotIn("pending", duty)
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        # Disabled slider rejects commits (opId not consumed); re-enabling accepts that same opId.
        self.assertAuthorityError("disabled", self.rt.handle_event, "fan",
                                  commit_event("fan", "duty", "g3", 40, "2:3"), now=3.0)
        self.assertEqual(self.rt.patch_item("fan", "fan", slider_item(rev=5, value=35, enabled=True))["result"], "accepted")
        res = self.rt.handle_event("fan", commit_event("fan", "duty", "g3", 40, "2:3"), now=4.0)
        self.assertEqual(res["opId"], "2:3")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")["pending"]["opId"], "2:3")
        # A pure preview lane on a non-interactive item is also cleared by an accepted patch.
        res = self.rt.patch_item("fan", "fan", slider_item(rev=6, value=35, enabled=True, busy=True, ack="2:3"))
        self.assertEqual(res["result"], "acked")
        self.assertEqual([e["event"]["opId"] for e in self.rt.poll_provider_events("fan")], ["2:3"])
        self.assertEqual(self.rt.patch_item("fan", "fan", slider_item(rev=7, value=35, enabled=True, busy=False))["result"], "accepted")
        self.rt.handle_event("fan", change_event("fan", "duty", "g4", 30), now=5.0)
        self.assertEqual(len(self.rt.poll_provider_events("fan", drain=False)), 1)
        res = self.rt.patch_item("fan", "fan", slider_item(rev=8, value=35, enabled=True, busy=True))
        self.assertEqual((res["result"], res["pending"]), ("accepted", None))
        self.assertEqual(self.rt.poll_provider_events("fan"), [])

    def test_authority_reference_invalidated_and_ack_priority(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(state_item(rev=1))
        t.request_toggle("wifi", True, "1:1", now=0.0)
        self.assertEqual(t.apply_authoritative(state_item(rev=2, enabled=False)), "invalidated")
        self.assertIsNone(t.get_display("wifi")["pending"])
        # Duplicate/stale revisions never invalidate or ack.
        t.apply_authoritative(state_item(rev=3, enabled=True))
        t.request_toggle("wifi", True, "1:2", now=1.0)
        self.assertEqual(t.apply_authoritative(state_item(rev=3, enabled=False, ack="1:2")), "duplicate")
        self.assertEqual(t.apply_authoritative(state_item(rev=2, enabled=False, ack="1:2")), "stale")
        self.assertEqual(t.get_display("wifi")["pending"]["opId"], "1:2")
        # Matching ack wins even when the same patch sets enabled=false / busy=true.
        self.assertEqual(t.apply_authoritative(state_item(rev=4, checked=True, enabled=False, ack="1:2")), "acked")
        self.assertIsNone(t.get_display("wifi")["pending"])
        self.assertEqual(t.apply_authoritative(state_item(rev=5, checked=True, enabled=True)), "accepted")
        t.request_toggle("wifi", False, "1:3", now=2.0)
        self.assertEqual(t.apply_authoritative(state_item(rev=6, checked=True, busy=True, ack="1:3")), "acked")
        self.assertIsNone(t.get_display("wifi")["pending"])
        # Slider commit: status=offline, visible=false and busy=true all invalidate.
        s = AuthorityTracker("fan")
        s.apply_authoritative(slider_item(rev=1, value=40))
        for rev, override in ((2, {"status": "offline"}), (4, {"visible": False}), (6, {"busy": True})):
            s.apply_authoritative(slider_item(rev=rev - 1, value=40))
            s.request_commit("duty", 45, f"g{rev}", f"2:{rev}", now=float(rev))
            self.assertEqual(s.apply_authoritative(slider_item(rev=rev, value=40, **override)), "invalidated")
            self.assertIsNone(s.get_display("duty")["pending"])
        s.apply_authoritative(slider_item(rev=7, value=40))
        s.request_commit("duty", 45, "g7", "2:7", now=7.0)
        self.assertEqual(s.apply_authoritative(slider_item(rev=8, value=45, busy=True, ack="2:7")), "acked")
        self.assertIsNone(s.get_display("duty")["pending"])

    def test_event_queue_limit_counts_events_and_rejects_without_side_effects(self):
        self.rt.publish_group("fan", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        self.rt.publish_group("fan", make_group(gid="fan", template="v4.slider_with_state",
                                                items=[slider_item(rev=1, value=40), state_item(rev=1)]))
        self.rt.register_provider("other", order=2)
        self.rt.publish_group("other", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                  items=[button_item(rev=1)]))
        for i in range(MAX_QUEUED_EVENTS):
            self.rt.handle_event("fan", click_event("btn", "action", f"q:{i}"), now=float(i))
        self.assertEqual(len(self.rt.poll_provider_events("fan", drain=False)), MAX_QUEUED_EVENTS)
        snap_before = self.rt.snapshot_v4()
        err = self.assertRuntimeError("event_queue_full", self.rt.handle_event, "fan",
                                      toggle_event("fan", "wifi", "full:1", True), now=2000.0)
        self.assertEqual((err.status, err.extra["limit"]), (429, MAX_QUEUED_EVENTS))
        # Every event type is rejected while full; nothing changes and no opId is consumed.
        for ev in (
            click_event("btn", "action", "full:2"),
            toggle_event("fan", "wifi", "full:3", True),
            change_event("fan", "duty", "gfull", 45),
            commit_event("fan", "duty", "gfull", 45, "full:4"),
            more_event("btn", "action", "full:5"),
        ):
            self.assertRuntimeError("event_queue_full", self.rt.handle_event, "fan", ev, now=2001.0)
        self.assertEqual(self.rt.snapshot_v4(), snap_before)
        self.assertNotIn("pending", self.item_dto(snap_before, "fan", "wifi"))
        self.assertNotIn("pending", self.item_dto(snap_before, "fan", "duty"))
        self.assertEqual(len(self.rt.poll_provider_events("fan", drain=False)), MAX_QUEUED_EVENTS)
        # The per-provider cap is independent: another provider still accepts events.
        self.rt.handle_event("other", click_event("btn", "action", "o:1"), now=2.0)
        # Draining frees capacity; previously rejected opIds are still unused.
        drained = self.rt.poll_provider_events("fan")
        self.assertEqual(len(drained), MAX_QUEUED_EVENTS)
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        res = self.rt.handle_event("fan", toggle_event("fan", "wifi", "full:1", True), now=3000.0)
        self.assertEqual(res["opId"], "full:1")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "full:1")
        self.rt.patch_item("fan", "fan", state_item(rev=2, checked=True, ack="full:1"))
        res = self.rt.handle_event("fan", commit_event("fan", "duty", "gfull", 45, "full:4"), now=3001.0)
        self.assertEqual(res["opId"], "full:4")
        # Accepted opIds then replay-reject as usual.
        self.assertRuntimeError("replay", self.rt.handle_event, "fan",
                                toggle_event("fan", "wifi", "full:1", True), now=3002.0)

    def test_event_queue_limit_counts_slider_lane_items(self):
        self.rt.publish_group("fan", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        self.rt.publish_group("fan", make_group(gid="fan", items=[slider_item(rev=1, value=40)]))
        clicks = MAX_QUEUED_EVENTS - 24
        for i in range(clicks):
            self.rt.handle_event("fan", click_event("btn", "action", f"e:{i}"), now=float(i))
        for i in range(24):
            self.rt.handle_event("fan", change_event("fan", "duty", f"lane{i}", 40), now=float(i) * 0.01)
        peek = self.rt.poll_provider_events("fan", drain=False)
        self.assertEqual(len(peek), MAX_QUEUED_EVENTS)
        self.assertEqual(sum(1 for e in peek if e["event"]["type"] == "click"), clicks)
        self.assertEqual(sum(1 for e in peek if e["event"]["type"] == "change"), 24)
        self.assertEqual(len({e["event"]["gestureId"] for e in peek if e["event"]["type"] == "change"}), 24)
        snap_before = self.rt.snapshot_v4()
        # events queue + lanes are capped together: a new change or commit is rejected, no side effects.
        err = self.assertRuntimeError("event_queue_full", self.rt.handle_event, "fan",
                                      change_event("fan", "duty", "g-new", 45), now=5.0)
        self.assertEqual(err.status, 429)
        err = self.assertRuntimeError("event_queue_full", self.rt.handle_event, "fan",
                                      commit_event("fan", "duty", "g-new", 45, "lane:1"), now=5.1)
        self.assertEqual((err.status, err.extra["limit"]), (429, MAX_QUEUED_EVENTS))
        self.assertEqual(self.rt.snapshot_v4(), snap_before)
        self.assertNotIn("pending", self.item_dto(snap_before, "fan", "duty"))
        self.assertEqual(len(self.rt.poll_provider_events("fan", drain=False)), MAX_QUEUED_EVENTS)
        # Draining both sources frees capacity; the rejected commit opId was not consumed.
        drained = self.rt.poll_provider_events("fan")
        self.assertEqual(len(drained), MAX_QUEUED_EVENTS)
        self.assertEqual(drained[-1]["event"]["gestureId"], "lane23")
        self.assertEqual(self.rt.poll_provider_events("fan", drain=False), [])
        res = self.rt.handle_event("fan", change_event("fan", "duty", "g-new", 45), now=6.0)
        self.assertEqual(res["event"]["value"], 45.0)
        res = self.rt.handle_event("fan", commit_event("fan", "duty", "g-new", 45, "lane:1"), now=6.1)
        self.assertEqual(res["opId"], "lane:1")
        duty = self.item_dto(self.rt.snapshot_v4("fan"), "fan", "duty")
        self.assertEqual(duty["pending"]["opId"], "lane:1")
        # The commit folded the just-queued g-new preview; one commit envelope remains.
        lane_events = self.rt.poll_provider_events("fan")
        self.assertEqual([(e["event"]["type"], e["event"].get("opId")) for e in lane_events], [("commit", "lane:1")])


class EventValidationAndQueueTests(RuntimeBase):
    def test_event_membership_validation_and_opid_replay(self):
        self.rt.publish_group("fan", make_group(template="v4.slider_with_state",
                                                items=[slider_item(rev=1), state_item(rev=1)]))
        good = toggle_event(op_id="9:1", value=True)
        self.assertControlError("unknown_field", self.rt.handle_event, "fan", {**good, "extra": 1})
        self.assertControlError("missing_field", self.rt.handle_event, "fan",
                                {k: v for k, v in good.items() if k != "value"})
        self.assertControlError("invalid_type", self.rt.handle_event, "fan", {**good, "value": 1})
        self.assertControlError("invalid_enum", self.rt.handle_event, "fan", {**good, "type": "hold"})
        self.assertControlError("non_finite_number", self.rt.handle_event, "fan",
                                b'{"schemaVersion":4,"type":"toggle","groupId":"fan","itemId":"wifi",'
                                b'"opId":"9:9","value":NaN}')
        self.assertControlError("duplicate_key", self.rt.handle_event, "fan",
                                b'{"schemaVersion":4,"type":"click","groupId":"fan","itemId":"wifi",'
                                b'"opId":"9:8","opId":"9:7"}')
        self.assertRuntimeError("unknown_provider", self.rt.handle_event, "ghost", good)
        self.assertRuntimeError("unknown_group", self.rt.handle_event, "fan", {**good, "groupId": "other"})
        self.assertRuntimeError("unknown_item", self.rt.handle_event, "fan", {**good, "itemId": "other"})
        # Well-formed events that do not fit the primitive kind are rejected with the tracker code.
        self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan",
                                  toggle_event(item_id="duty", op_id="9:2"), now=1.0)
        self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan",
                                  change_event("fan", "wifi", "g1", 1.0), now=1.1)
        self.assertEqual(self.rt.poll_provider_events("fan", drain=False), [])
        # First accepted event records its opId; any replay (same or different target) is rejected.
        res = self.rt.handle_event("fan", good, now=2.0)
        self.assertEqual((res["opId"], res["seq"], res["event"]["value"]), ("9:1", 1, True))
        self.assertRuntimeError("replay", self.rt.handle_event, "fan", good, now=2.1)
        self.assertRuntimeError("replay", self.rt.handle_event, "fan",
                                {"schemaVersion": 4, "type": "commit", "groupId": "fan", "itemId": "duty",
                                 "gestureId": "g1", "value": 40, "opId": "9:1"}, now=2.2)
        # Ack clears pending but does not forget the opId.
        self.rt.patch_item("fan", "fan", state_item(rev=2, checked=True, ack="9:1"))
        res2 = self.rt.handle_event("fan", {**good, "opId": "9:3", "value": False}, now=3.0)
        self.assertEqual(res2["opId"], "9:3")
        self.assertRuntimeError("replay", self.rt.handle_event, "fan", good, now=3.1)
        events = self.rt.poll_provider_events("fan")
        self.assertEqual(self.events_summary(events),
                         [("toggle", None, "9:1", True), ("toggle", None, "9:3", False)])
        # Ephemeral clicks also require unique opIds per provider.
        self.rt.publish_group("fan", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        self.rt.handle_event("fan", click_event("btn", "action", "3:1"), now=4.0)
        self.assertRuntimeError("replay", self.rt.handle_event, "fan", click_event("btn", "action", "3:1"), now=4.1)
        # Bytes payload is accepted through strict JSON parsing.
        raw = json.dumps(more_event("btn", "action", "3:2")).encode("utf-8")
        self.rt.handle_event("fan", click_event("btn", "action", "3:3"), now=4.2)
        self.assertAuthorityError("unsupported_event", self.rt.handle_event, "fan", raw, now=4.3)

    def test_provider_offline_clears_pending_queue_and_rejects_actions(self):
        grp = make_group(template="v4.slider_with_state",
                         items=[slider_item(rev=1, value=40), state_item(rev=1, checked=False)])
        self.rt.publish_group("fan", grp)
        self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=0.0)
        self.rt.handle_event("fan", change_event("fan", "duty", "g1", 45), now=0.1)
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:1")
        seq_before = self.rt.snapshot_v4()["seq"]
        off = self.rt.set_provider_online("fan", False)
        self.assertEqual((off["online"], off["changed"]), (False, True))
        snap = self.rt.snapshot_v4("fan")
        self.assertGreater(snap["seq"], seq_before)
        self.assertFalse(snap["providers"][0]["online"])
        wifi = self.item_dto(snap, "fan", "wifi")
        self.assertNotIn("pending", wifi)
        self.assertEqual(wifi["props"]["checked"], False)
        self.assertRuntimeError("provider_offline", self.rt.poll_provider_events, "fan")
        # Offline rejects events, patches and publishes; snapshot/seq stay unchanged.
        frozen = self.rt.snapshot_v4()
        err = self.assertRuntimeError("provider_offline", self.rt.handle_event, "fan",
                                      toggle_event(op_id="1:2", value=False), now=1.0)
        self.assertEqual(err.status, 409)
        self.assertRuntimeError("provider_offline", self.rt.patch_item, "fan", "fan",
                                state_item(rev=2, checked=True, ack="1:1"))
        self.assertRuntimeError("provider_offline", self.rt.publish_group, "fan", grp)
        self.assertEqual(self.rt.snapshot_v4(), frozen)
        # Same-value transition is a no-op.
        self.assertFalse(self.rt.set_provider_online("fan", False)["changed"])
        self.assertRuntimeError("unknown_provider", self.rt.set_provider_online, "ghost", False)
        # Back online: online flag restored, pending stays cleared; an old ack arriving later is just a patch.
        on = self.rt.set_provider_online("fan", True)
        self.assertEqual((on["online"], on["changed"]), (True, True))
        snap = self.rt.snapshot_v4("fan")
        self.assertTrue(snap["providers"][0]["online"])
        self.assertNotIn("pending", self.item_dto(snap, "fan", "wifi"))
        late_ack = self.rt.patch_item("fan", "fan", state_item(rev=2, checked=True, ack="1:1"))
        self.assertEqual((late_ack["result"], late_ack["acked"], late_ack["pending"]), ("accepted", False, None))
        # Previously accepted opIds are never forgotten across offline/reconnect.
        self.assertRuntimeError("replay", self.rt.handle_event, "fan", toggle_event(op_id="1:1", value=True), now=2.0)
        fresh = self.rt.handle_event("fan", toggle_event(op_id="1:3", value=False), now=2.1)
        self.assertEqual(fresh["opId"], "1:3")
        self.assertEqual(self.item_dto(self.rt.snapshot_v4("fan"), "fan", "wifi")["pending"]["opId"], "1:3")

    def test_poll_cursor_peek_and_drain(self):
        self.rt.publish_group("fan", make_group(gid="btn", title="Btn", template="v4.action_tile",
                                                items=[button_item(rev=1)]))
        for i in range(1, 4):
            self.rt.handle_event("fan", click_event("btn", "action", f"1:{i}"), now=float(i))
        peek = self.rt.poll_provider_events("fan", drain=False)
        self.assertEqual([e["seq"] for e in peek], [1, 2, 3])
        self.assertEqual([e["event"]["opId"] for e in peek], ["1:1", "1:2", "1:3"])
        for env in peek:
            self.assertEqual(set(env), {"seq", "provider", "ts", "event"})
            self.assertEqual(env["provider"], "fan")
        self.assertEqual([e["seq"] for e in self.rt.poll_provider_events("fan", after=1, drain=False)], [2, 3])
        # Non-draining reads never mutate the queue.
        self.assertEqual([e["seq"] for e in self.rt.poll_provider_events("fan", drain=False)], [1, 2, 3])
        drained = self.rt.poll_provider_events("fan", after=1, drain=True)
        self.assertEqual([e["seq"] for e in drained], [2, 3])
        self.assertEqual(self.rt.poll_provider_events("fan"), [])
        self.assertEqual(self.rt.poll_provider_events("fan", after=1), [])
        self.assertRuntimeError("invalid_after", self.rt.poll_provider_events, "fan", after=-1)
        self.assertRuntimeError("invalid_after", self.rt.poll_provider_events, "fan", after=True)
        self.assertRuntimeError("unknown_provider", self.rt.poll_provider_events, "ghost")
        self.assertRuntimeError("invalid_type", self.rt.poll_provider_events, "fan", drain=1)


class LeaseAndFencingTests(unittest.TestCase):
    def setUp(self):
        self.rt = ControlV4Runtime(lease_ttl=10.0)

    def assertRuntimeError(self, code, fn, *args, **kwargs):
        with self.assertRaises(V4RuntimeError) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code, str(cm.exception))
        return cm.exception

    def test_default_ttl_and_register_grant_fields(self):
        self.assertEqual(ControlV4Runtime().lease_ttl, 10.0)
        for bad in (0, -1, float("nan"), float("inf"), True, "10"):
            with self.assertRaises(ValueError):
                ControlV4Runtime(lease_ttl=bad)
        res = self.rt.register_provider("fan", title="Fan", order=3, now=100.0)
        self.assertEqual((res["online"], res["created"], res["leaseEpoch"], res["leaseTtlSec"],
                          res["leaseExpiresAt"]), (True, True, 1, 10.0, 110.0))
        lease = self.rt.get_lease("fan", now=100.5)
        self.assertEqual((lease["online"], lease["leaseEpoch"], lease["leaseTtlSec"], lease["leaseExpiresAt"]),
                         (True, 1, 10.0, 110.0))
        # Snapshot provider DTO stays whitelisted: only online, no lease internals.
        snap = self.rt.snapshot_v4("fan")
        self.assertEqual(set(snap["providers"][0]), {"id", "title", "order", "online", "groups"})
        self.assertTrue(snap["providers"][0]["online"])
        # Default Hub wiring passes its lease TTL through (covered again in HTTPV4Tests).
        r2 = ControlV4Runtime(lease_ttl=2.5).register_provider("p", now=0.0)
        self.assertEqual((r2["leaseTtlSec"], r2["leaseExpiresAt"]), (2.5, 2.5))

    def test_provider_writes_refresh_last_seen_but_event_ingress_does_not(self):
        self.rt.register_provider("fan", now=0.0)  # expires at 10.0
        g = make_group(template="v4.slider_with_state",
                       items=[slider_item(rev=1, value=40), state_item(rev=1)])
        pub = self.rt.publish_group("fan", g, now=9.0)  # refresh -> 19.0
        self.assertEqual((pub["leaseEpoch"], pub["leaseExpiresAt"]), (1, 19.0))
        # Event ingress at 18.0 is allowed but must NOT refresh (expiry stays 19.0).
        ev = self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=18.0)
        self.assertEqual(ev["opId"], "1:1")
        self.assertEqual(self.rt.get_lease("fan", now=18.1)["leaseExpiresAt"], 19.0)
        # Patch at 18.5 refreshes -> 28.5 and acks the pending toggle.
        patched = self.rt.patch_item("fan", "fan", state_item(rev=2, checked=True, ack="1:1"), now=18.5)
        self.assertEqual((patched["result"], patched["leaseEpoch"], patched["leaseExpiresAt"]),
                         ("acked", 1, 28.5))
        # Preview at 28.4 is still inside the refreshed window; still no refresh on ingress.
        self.rt.handle_event("fan", change_event("fan", "duty", "g1", 45), now=28.4)
        self.assertEqual(self.rt.get_lease("fan", now=28.45)["leaseExpiresAt"], 28.5)
        # Poll at 28.45 refreshes -> 38.45 and drains both queued envelopes.
        events = self.rt.poll_provider_events("fan", now=28.45)
        self.assertEqual([e["event"]["type"] for e in events], ["toggle", "change"])
        self.assertEqual(self.rt.get_lease("fan", now=28.5)["leaseExpiresAt"], 38.45)
        # Any successful publish refreshes the lease (here creating a second group).
        pub2 = self.rt.publish_group("fan", make_group(gid="g2"), now=38.0)
        self.assertEqual((pub2["result"], pub2["leaseEpoch"], pub2["leaseExpiresAt"]),
                         ("created", 1, 48.0))
        # Boundary: exactly at leaseExpiresAt is still alive; beyond it expiry is lazy on write.
        self.rt.patch_item("fan", "fan", state_item(rev=3, checked=True), now=48.0)  # at boundary, refresh -> 58
        self.assertEqual(self.rt.get_lease("fan", now=48.0)["online"], True)
        err = self.assertRuntimeError("lease_expired", self.rt.patch_item, "fan", "fan",
                                      state_item(rev=4, checked=True), now=58.01)
        self.assertEqual((err.status, err.extra["leaseEpoch"]), (409, 1))
        self.assertFalse(self.rt.snapshot_v4("fan")["providers"][0]["online"])

    def test_expiry_clears_pending_lanes_events_and_fences_old_epoch(self):
        self.rt.register_provider("fan", now=0.0)
        g = make_group(template="v4.slider_with_state",
                       items=[slider_item(rev=1, value=40), state_item(rev=1)])
        self.rt.publish_group("fan", g, now=1.0)  # expires at 11.0
        self.rt.handle_event("fan", toggle_event(op_id="1:1", value=True), now=2.0)
        self.rt.handle_event("fan", change_event("fan", "duty", "g1", 45), now=2.1)
        self.assertEqual(self.rt.get_lease("fan", now=11.0)["online"], True)
        seq_before = self.rt.snapshot_v4()["seq"]
        # Tick after expiry: online=false, pending/lane/queue cleared, snapshot seq bumped.
        self.assertEqual(self.rt.tick(11.0001), [])
        snap = self.rt.snapshot_v4("fan")
        self.assertGreater(snap["seq"], seq_before)
        self.assertFalse(snap["providers"][0]["online"])
        items = {it["id"]: it for it in snap["providers"][0]["groups"][0]["items"]}
        self.assertNotIn("pending", items["wifi"])
        self.assertNotIn("pending", items["duty"])
        # Offline/expired provider cannot publish, patch, poll or receive events.
        self.assertRuntimeError("provider_offline", self.rt.publish_group, "fan", g, now=12.0)
        self.assertRuntimeError("provider_offline", self.rt.patch_item, "fan", "fan", state_item(rev=2), now=12.0)
        self.assertRuntimeError("provider_offline", self.rt.poll_provider_events, "fan", now=12.0)
        self.assertRuntimeError("provider_offline", self.rt.handle_event, "fan",
                                toggle_event(op_id="1:2", value=True), now=12.0)
        # Granting a new lease bumps the epoch and fences the old one.
        on = self.rt.set_provider_online("fan", True, now=13.0)
        self.assertEqual((on["online"], on["changed"], on["leaseEpoch"], on["leaseExpiresAt"]),
                         (True, True, 2, 23.0))
        err = self.assertRuntimeError("superseded", self.rt.publish_group, "fan", g, now=14.0, epoch=1)
        self.assertEqual((err.status, err.extra["leaseEpoch"]), (409, 2))
        self.assertRuntimeError("superseded", self.rt.patch_item, "fan", "fan", state_item(rev=2),
                                now=14.0, epoch=1)
        self.assertRuntimeError("superseded", self.rt.poll_provider_events, "fan", now=14.0, epoch=1)
        self.assertRuntimeError("superseded", self.rt.handle_event, "fan",
                                toggle_event(op_id="1:2", value=True), now=14.0, epoch=1)
        # Old pending/queue/predviews stayed cleared; the new epoch works normally.
        self.assertEqual(self.rt.poll_provider_events("fan", now=14.1, epoch=2), [])
        self.assertEqual(self.rt.publish_group("fan", g, now=14.2, epoch=2)["result"], "unchanged")
        ev = self.rt.handle_event("fan", toggle_event(op_id="1:2", value=True), now=14.3, epoch=2)
        self.assertEqual(ev["opId"], "1:2")
        self.assertEqual(self.rt.poll_provider_events("fan", now=14.4, epoch=2)[0]["event"]["opId"], "1:2")

    def test_lazy_expiry_on_event_ingress_and_reonline_recovery(self):
        self.rt.register_provider("fan", now=50.0)  # expires 60.0
        g = make_group(items=[slider_item(rev=1, value=40)])
        self.rt.publish_group("fan", g, now=60.0)  # boundary allowed, refresh -> 70.0
        self.rt.handle_event("fan", change_event("fan", "duty", "g1", 45), now=69.9)
        self.assertTrue(self.rt.snapshot_v4("fan")["providers"][0]["online"])
        err = self.assertRuntimeError("lease_expired", self.rt.handle_event, "fan",
                                      change_event("fan", "duty", "g1", 50), now=70.1)
        self.assertEqual((err.status, err.extra["leaseEpoch"]), (409, 1))
        self.assertFalse(self.rt.snapshot_v4("fan")["providers"][0]["online"])
        on = self.rt.set_provider_online("fan", True, now=71.0)
        self.assertEqual((on["leaseEpoch"], on["leaseExpiresAt"]), (2, 81.0))
        # The preview queued before expiry was cleared and is not delivered after recovery.
        self.assertEqual(self.rt.poll_provider_events("fan", now=71.5), [])
        self.assertEqual(self.rt.patch_item("fan", "fan", slider_item(rev=2, value=45), now=72.0)["result"],
                         "accepted")

    def test_lease_epoch_increments_refresh_and_tombstones(self):
        r1 = self.rt.register_provider("fan", now=0.0)
        self.assertEqual(r1["leaseEpoch"], 1)
        # online=True on a live provider only refreshes; epoch unchanged.
        r2 = self.rt.set_provider_online("fan", True, now=5.0)
        self.assertEqual((r2["online"], r2["changed"], r2["leaseEpoch"], r2["leaseExpiresAt"]),
                         (True, False, 1, 15.0))
        off = self.rt.set_provider_online("fan", False, now=6.0)
        self.assertEqual((off["online"], off["changed"], off["leaseEpoch"], off["leaseExpiresAt"]),
                         (False, True, 1, None))
        # online=False when already offline is a no-op.
        again = self.rt.set_provider_online("fan", False, now=6.5)
        self.assertEqual((again["changed"], again["online"]), (False, False))
        on = self.rt.set_provider_online("fan", True, now=7.0, epoch=1)
        self.assertEqual((on["online"], on["changed"], on["leaseEpoch"], on["leaseExpiresAt"]),
                         (True, True, 2, 17.0))
        # A stale epoch cannot refresh or change the live lease.
        err = self.assertRuntimeError("superseded", self.rt.set_provider_online, "fan", True, now=8.0, epoch=1)
        self.assertEqual(err.extra["leaseEpoch"], 2)
        self.assertEqual(self.rt.get_lease("fan", now=8.0)["leaseEpoch"], 2)
        # tick expiry followed by online=True bumps again.
        self.assertEqual(self.rt.tick(17.0001), [])
        self.assertFalse(self.rt.get_lease("fan", now=17.1)["online"])
        on2 = self.rt.set_provider_online("fan", True, now=18.0)
        self.assertEqual((on2["leaseEpoch"], on2["leaseExpiresAt"]), (3, 28.0))
        # Re-registering a live provider refreshes the same epoch; after unregister the
        # tombstone keeps epochs strictly increasing for a new registration.
        live = self.rt.register_provider("fan", now=19.0)
        self.assertEqual((live["created"], live["leaseEpoch"], live["leaseExpiresAt"]), (False, 3, 29.0))
        self.rt.unregister_provider("fan")
        reg = self.rt.register_provider("fan", now=20.0)
        self.assertEqual((reg["created"], reg["leaseEpoch"], reg["leaseExpiresAt"]), (True, 4, 30.0))
        # Offline/expired re-register re-leases with a new epoch too.
        self.rt.set_provider_online("fan", False, now=21.0)
        reg2 = self.rt.register_provider("fan", now=22.0)
        self.assertEqual((reg2["online"], reg2["created"], reg2["leaseEpoch"], reg2["leaseExpiresAt"]),
                         (True, False, 5, 32.0))
        # Epoch arguments are validated.
        self.assertRuntimeError("invalid_epoch", self.rt.set_provider_online, "fan", True, now=23.0, epoch=True)
        self.assertRuntimeError("invalid_epoch", self.rt.set_provider_online, "fan", True, now=23.0, epoch=-1)
        self.assertRuntimeError("invalid_epoch", self.rt.publish_group, "fan", make_group(gid="never"),
                                now=23.0, epoch="1")
        # Stale epochs are also fenced on register and unregister.
        self.assertEqual(self.rt.register_provider("fan", now=23.1, epoch=5)["leaseEpoch"], 5)
        self.assertRuntimeError("superseded", self.rt.register_provider, "fan", now=23.2, epoch=4)
        self.assertRuntimeError("superseded", self.rt.unregister_provider, "fan", epoch=4)
        self.assertTrue(self.rt.unregister_provider("fan", epoch=5)["retired"])
        # A brand-new provider accepts epoch 0/absent only.
        self.assertRuntimeError("superseded", self.rt.register_provider, "fresh", now=23.3, epoch=1)
        fresh = self.rt.register_provider("fresh", now=23.4, epoch=0)
        self.assertEqual((fresh["created"], fresh["leaseEpoch"]), (True, 1))


class SnapshotTests(RuntimeBase):
    def test_snapshot_shape_whitelist_pending_and_determinism(self):
        self.rt.publish_group("fan", make_group(template="v4.slider_with_state",
                                                items=[slider_item(rev=2, value=45, ack="1:1"),
                                                       state_item(rev=1, checked=False)]))
        self.rt.handle_event("fan", toggle_event(op_id="2:1", value=True), now=100.0)
        snap = self.rt.snapshot_v4()
        self.assertEqual(set(snap), {"schemaVersion", "seq", "providers", "truncated"})
        self.assertEqual((snap["schemaVersion"], snap["truncated"]), (4, False))
        self.assertGreater(snap["seq"], 0)
        self.assertEqual(len(snap["providers"]), 1)
        prov = snap["providers"][0]
        self.assertEqual(set(prov), {"id", "title", "order", "online", "groups"})
        self.assertEqual((prov["id"], prov["title"], prov["order"], prov["online"]), ("fan", "Fan", 1, True))
        grp = prov["groups"][0]
        self.assertEqual(set(grp), {"id", "title", "template", "items"})
        self.assertEqual((grp["id"], grp["title"], grp["template"]), ("fan", "风扇控制", "v4.slider_with_state"))
        # Items follow template slot order: main, state, lead, value.
        self.assertEqual([it["id"] for it in grp["items"]], ["duty", "wifi"])
        duty, wifi = grp["items"]
        self.assertEqual(set(duty), {"id", "slot", "kind", "stateRev", "ackOpId", "props"})
        self.assertEqual((duty["stateRev"], duty["ackOpId"], duty["props"]["value"]), (2, "1:1", 45))
        self.assertEqual(set(wifi), {"id", "slot", "kind", "stateRev", "props", "pending"})
        self.assertEqual(set(wifi["pending"]), {"opId", "type", "desired", "deadline"})
        self.assertEqual(wifi["pending"], {"opId": "2:1", "type": "toggle", "desired": True, "deadline": 110.0})
        # Explicit whitelist: no tokens, instances, paths, hub identity or private Python internals.
        keys = set(collect_keys(snap))
        self.assertTrue(keys.isdisjoint({
            "token", "http_token", "read_token", "bridge_token", "instance", "hubInstanceId",
            "stateDir", "state_dir", "path", "leaseEpoch", "eventEpoch", "_items", "_pending",
            "_offline", "_events", "lane", "seenOpIds", "catalogError",
        }))
        raw = json.dumps(snap, ensure_ascii=False, allow_nan=False).encode("utf-8")
        self.assertEqual(json.loads(raw.decode("utf-8")), snap)
        self.assertNotIn(b"http_token", raw)
        self.assertNotIn(b"read_token", raw)
        # Returned snapshot is detached from runtime state.
        duty["props"]["value"] = 999
        self.assertEqual(self.item_dto(self.rt.snapshot_v4(), "fan", "duty")["props"]["value"], 45)
        # Repeated snapshots without mutations are identical.
        self.assertEqual(self.rt.snapshot_v4(), self.rt.snapshot_v4())
        # Single-provider projection.
        self.rt.register_provider("other", title="Other", order=2)
        self.rt.publish_group("other", make_group(gid="g2"))
        only = self.rt.snapshot_v4("other")
        self.assertEqual([p["id"] for p in only["providers"]], ["other"])
        self.assertEqual([p["id"] for p in self.rt.snapshot_v4()["providers"]], ["fan", "other"])
        self.assertRuntimeError("unknown_provider", self.rt.snapshot_v4, "ghost")

    def test_snapshot_truncation_is_bounded_and_deterministic(self):
        self.rt.register_provider("p2", title="P2", order=2)
        self.rt.publish_group("fan", make_group(gid="g1"))
        self.rt.publish_group("fan", make_group(gid="g2"))
        self.rt.publish_group("p2", make_group(gid="g3"))
        full = self.rt.snapshot_v4()
        self.assertFalse(full["truncated"])
        size_full = encoded_size(full)
        # Two bytes below the full snapshot: setting truncated=True shrinks the JSON by one
        # byte ("false" -> "true"), so this forces removal of the trailing group (p2/g3).
        limit = size_full - 2
        with mock.patch.object(v4, "MAX_FRAME_BYTES", limit):
            trimmed = self.rt.snapshot_v4()
            self.assertTrue(trimmed["truncated"])
            self.assertLessEqual(encoded_size(trimmed), limit)
            self.assertEqual([p["id"] for p in trimmed["providers"]], ["fan", "p2"])
            self.assertEqual([g["id"] for g in trimmed["providers"][0]["groups"]], ["g1", "g2"])
            self.assertEqual(trimmed["providers"][1]["groups"], [])
            self.assertEqual(self.rt.snapshot_v4(), trimmed)
        # A tight threshold deterministically drops trailing groups then trailing providers.
        with mock.patch.object(v4, "MAX_FRAME_BYTES", 220):
            tight = self.rt.snapshot_v4()
            self.assertTrue(tight["truncated"])
            self.assertLessEqual(encoded_size(tight), 220)
            self.assertEqual(tight, self.rt.snapshot_v4())
            self.assertLessEqual(len(tight["providers"]), 2)
        # Normal limit still returns the complete model after the patches.
        restored = self.rt.snapshot_v4()
        self.assertFalse(restored["truncated"])
        self.assertEqual(encoded_size(restored), size_full)


# --------------------------------------------------------------------------- HTTP
class HTTPV4Tests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="wcb2-v4-http-")
        self.state_dir = os.path.join(self.tmp, "state")
        self.catdir = os.path.join(self.tmp, "catalog")
        self.catpath, self.cathash = fx.write_catalog(self.catdir)
        self.hub = Hub(self.state_dir, catalog_file=self.catpath, lease_ttl=30.0,
                       no_bridge=True, log_to_file=False)
        self.hub.start()

    def tearDown(self):
        try:
            if getattr(self, "hub", None) is not None:
                self.hub.stop()
        finally:
            shutil.rmtree(getattr(self, "tmp", ""), ignore_errors=True)

    def request(self, method, path, body=None, raw_body=None, token="write", headers=None,
                content_type="application/json"):
        conn = http.client.HTTPConnection("127.0.0.1", self.hub.port, timeout=6)
        h = dict(headers or {})
        if token == "write":
            h["Authorization"] = "Bearer " + self.hub.http_token
        elif token == "read":
            h["Authorization"] = "Bearer " + self.hub.read_token
        elif isinstance(token, str) and token != "none":
            h["Authorization"] = "Bearer " + token
        data = raw_body if raw_body is not None else (
            json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None)
        if data is not None:
            h.setdefault("Content-Type", content_type)
            h["Content-Length"] = str(len(data))
        try:
            conn.request(method, path, body=data, headers=h)
            resp = conn.getresponse()
            raw = resp.read()
            status = resp.status
        finally:
            conn.close()
        parsed = None
        if raw:
            try:
                parsed = json.loads(raw.decode("utf-8"))
            except Exception:
                parsed = None
        return status, parsed, raw

    def test_http_auth_catalog_snapshot_and_legacy_isolation(self):
        status, body, _ = self.request("GET", "/v4/catalog", token="none")
        self.assertEqual(status, 401)
        status, body, raw = self.request("GET", "/v4/catalog", token="read")
        self.assertEqual(status, 200)
        self.assertEqual(set(body), {"schemaVersion", "catalogVersion", "primitives", "templates"})
        self.assertEqual(body["schemaVersion"], 4)
        v4.validate_catalog(body)
        status, _, _ = self.request("GET", "/v4/catalog", token="write")
        self.assertEqual(status, 200)
        status, body, _ = self.request("POST", "/v4/catalog", body={}, token="write")
        self.assertEqual(status, 405)
        # Empty whitelisted snapshot is readable with either read or write token.
        for token in ("read", "write"):
            status, body, _ = self.request("GET", "/v4/snapshot", token=token)
            self.assertEqual(status, 200)
            self.assertEqual(body, {"schemaVersion": 4, "seq": 0, "providers": [], "truncated": False})
        status, _, _ = self.request("GET", "/v4/snapshot", token="none")
        self.assertEqual(status, 401)
        status, body, _ = self.request("GET", "/v4/snapshot?provider=ghost", token="read")
        self.assertEqual(status, 404)
        self.assertEqual(body["error"]["code"], "unknown_provider")
        # V4 runtime is a separate object/state; legacy health/catalog/snapshot are untouched.
        self.assertEqual(self.hub.v4.snapshot_seq, 0)
        self.assertEqual(self.hub.state.snapshot_seq, 0)
        self.assertEqual(self.hub.state.providers, {})
        status, health, _ = self.request("GET", "/v2/health", token="none")
        self.assertEqual(status, 200)
        self.assertEqual((health["api"], health["schemaVersion"], health["catalogAvailable"]), (2, 2, True))
        status, cat, _ = self.request("GET", "/v2/catalog", token="read")
        self.assertEqual(status, 200)
        self.assertEqual(cat["schemaVersion"], 2)
        status, legacy_snap, _ = self.request("GET", "/v2/snapshot", token="write")
        self.assertEqual(status, 200)
        self.assertEqual((legacy_snap["snapshot"]["schemaVersion"], legacy_snap["providers"]), (2, []))
        status, _, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Fan"}, token="none")
        self.assertEqual(status, 401)

    def test_http_provider_publish_patch_events_and_snapshot(self):
        # Register -> publish -> idempotent republish.
        status, reg, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Fan", "order": 3})
        self.assertEqual((status, reg["created"], reg["title"], reg["order"]), (201, True, "Fan", 3))
        status, reg2, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Fan 2"})
        self.assertEqual((status, reg2["created"], reg2["title"], reg2["order"]), (200, False, "Fan 2", 3))
        slider_grp = make_group()
        raw_grp = json.dumps(slider_grp, ensure_ascii=False).encode("utf-8")
        status, pub, _ = self.request("POST", "/v4/providers/fan/publish", raw_body=raw_grp)
        self.assertEqual((status, pub["result"]), (201, "created"))
        status, pub2, _ = self.request("POST", "/v4/providers/fan/publish", raw_body=raw_grp)
        self.assertEqual((status, pub2["result"], pub2["noop"]), (200, "unchanged", True))
        # Invalid publish is rejected with validator code/path and zero state change.
        status, snap_before, _ = self.request("GET", "/v4/snapshot?provider=fan")
        bad_grp = make_group()
        bad_grp["xaml"] = "<x/>"
        status, err, _ = self.request("POST", "/v4/providers/fan/publish",
                                      raw_body=json.dumps(bad_grp).encode("utf-8"))
        self.assertEqual(status, 422)
        self.assertEqual((err["error"]["code"], err["error"]["path"]), ("unknown_field", "$.xaml"))
        status, snap_after, _ = self.request("GET", "/v4/snapshot?provider=fan")
        self.assertEqual(snap_after, snap_before)
        # Patch: accepted -> stale 409 -> duplicate 200 -> snapshot reflects only accepted state.
        item = slider_item(rev=2, value=45)
        status, patched, _ = self.request("POST", "/v4/providers/fan/patch/fan", body=item)
        self.assertEqual((status, patched["result"], patched["applied"]), (200, "accepted", True))
        status, stale, _ = self.request("POST", "/v4/providers/fan/patch/fan", body=slider_item(rev=1, value=95))
        self.assertEqual((status, stale["result"], stale["ok"], stale["stateRev"]), (409, "stale", False, 2))
        status, dup, _ = self.request("POST", "/v4/providers/fan/patch/fan", body=slider_item(rev=2, value=100))
        self.assertEqual((status, dup["result"], dup["applied"]), (200, "duplicate", False))
        status, snap, _ = self.request("GET", "/v4/snapshot?provider=fan")
        duty = snap["providers"][0]["groups"][0]["items"][0]
        self.assertEqual((duty["stateRev"], duty["props"]["value"]), (2, 45))
        status, err, _ = self.request("POST", "/v4/providers/fan/patch/ghost", body=slider_item(rev=3))
        self.assertEqual((status, err["error"]["code"]), (404, "unknown_group"))
        # Second group with a state button, then toggle event ingest -> pending -> ack via patch.
        state_grp = make_group(gid="gstate", template="v4.slider_with_state",
                               items=[slider_item(rev=1), state_item(rev=1)])
        status, pub3, _ = self.request("POST", "/v4/providers/fan/publish",
                                       raw_body=json.dumps(state_grp, ensure_ascii=False).encode("utf-8"))
        self.assertEqual((status, pub3["result"]), (201, "created"))
        ev = toggle_event(group_id="gstate", item_id="wifi", op_id="1:1", value=True)
        status, ev_res, _ = self.request("POST", "/v4/providers/fan/events", body=ev)
        self.assertEqual((status, ev_res["type"], ev_res["opId"], ev_res["seq"]), (200, "toggle", "1:1", 1))
        status, replay, _ = self.request("POST", "/v4/providers/fan/events", body=ev)
        self.assertEqual((status, replay["error"]["code"]), (409, "replay"))
        status, poll, _ = self.request("GET", "/v4/providers/fan/events?after=0")
        self.assertEqual(status, 200)
        self.assertEqual([e["event"]["opId"] for e in poll["events"]], ["1:1"])
        self.assertEqual(poll["cursor"], 1)
        status, poll2, _ = self.request("GET", "/v4/providers/fan/events")
        self.assertEqual((status, poll2["events"], poll2["cursor"]), (200, [], None))
        status, snap, _ = self.request("GET", "/v4/snapshot?provider=fan")
        wifi = [it for g in snap["providers"][0]["groups"] if g["id"] == "gstate"
                for it in g["items"] if it["id"] == "wifi"][0]
        self.assertEqual((wifi["pending"]["opId"], wifi["pending"]["type"]), ("1:1", "toggle"))
        status, ack, _ = self.request("POST", "/v4/providers/fan/patch/gstate",
                                      body=state_item(rev=2, checked=True, ack="1:1"))
        self.assertEqual((status, ack["result"], ack["acked"], ack["pending"]), (200, "acked", True, None))
        status, snap, _ = self.request("GET", "/v4/snapshot?provider=fan")
        wifi = [it for g in snap["providers"][0]["groups"] if g["id"] == "gstate"
                for it in g["items"] if it["id"] == "wifi"][0]
        self.assertEqual((wifi["stateRev"], wifi["ackOpId"], wifi["props"]["checked"]), (2, "1:1", True))
        self.assertNotIn("pending", wifi)
        # Offline transition clears work and rejects ingest; online restores it.
        status, off, _ = self.request("POST", "/v4/providers/fan/online", body={"online": False})
        self.assertEqual((status, off["online"], off["changed"]), (200, False, True))
        status, snap, _ = self.request("GET", "/v4/snapshot?provider=fan")
        self.assertFalse(snap["providers"][0]["online"])
        status, blocked, _ = self.request("POST", "/v4/providers/fan/events",
                                          body={**ev, "opId": "1:2", "value": False})
        self.assertEqual((status, blocked["error"]["code"]), (409, "provider_offline"))
        status, on, _ = self.request("POST", "/v4/providers/fan/online", body={"online": True})
        self.assertEqual((status, on["online"]), (200, True))
        status, err, _ = self.request("POST", "/v4/providers/fan/online", body={"online": 1})
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_type"))
        # Route/method/auth edges.
        status, err, _ = self.request("GET", "/v4/providers/fan/publish")
        self.assertEqual((status, err["error"]["code"]), (405, "method_not_allowed"))
        status, err, _ = self.request("GET", "/v4/snapshot?extra=1")
        self.assertEqual((status, err["error"]["code"]), (400, "bad_request"))
        status, err, _ = self.request("GET", "/v4/nope")
        self.assertEqual((status, err["error"]["code"]), (404, "not_found"))
        status, _, _ = self.request("GET", "/v4/nope", token="none")
        self.assertEqual(status, 401)
        status, err, _ = self.request("GET", "/v4/providers/ghost/events")
        self.assertEqual((status, err["error"]["code"]), (404, "unknown_provider"))
        # Legacy snapshot still reports only legacy providers, proving state isolation.
        status, legacy_snap, _ = self.request("GET", "/v2/snapshot", token="write")
        self.assertEqual((status, legacy_snap["providers"], legacy_snap["snapshot"]["rows"]), (200, [], []))
        self.assertEqual(self.hub.state.snapshot_seq, 0)
        self.assertGreater(self.hub.v4.snapshot_seq, 0)

    def test_http_lease_fields_and_epoch_fencing(self):
        self.assertEqual(self.hub.v4.lease_ttl, 30.0)
        status, reg, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Fan", "order": 3})
        self.assertEqual((status, reg["online"], reg["leaseEpoch"], reg["leaseTtlSec"]), (201, True, 1, 30.0))
        self.assertIsInstance(reg["leaseExpiresAt"], float)
        grp = make_group(template="v4.slider_with_state", items=[slider_item(rev=1), state_item(rev=1)])
        raw = json.dumps(grp, ensure_ascii=False).encode("utf-8")
        status, pub, _ = self.request("POST", "/v4/providers/fan/publish", raw_body=raw,
                                      headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, pub["result"], pub["leaseEpoch"]), (201, "created", 1))
        status, err, _ = self.request("POST", "/v4/providers/fan/publish", raw_body=raw,
                                      headers={"X-WCB-Epoch": "0"})
        self.assertEqual((status, err["error"]["code"], err["error"]["leaseEpoch"]), (409, "superseded", 1))
        status, err, _ = self.request("POST", "/v4/providers/fan/publish", raw_body=raw,
                                      headers={"X-WCB-Epoch": "abc"})
        self.assertEqual((status, err["error"]["code"]), (422, "invalid_epoch"))
        # Patch with the current epoch works; offline then online grants epoch 2.
        status, p1, _ = self.request("POST", "/v4/providers/fan/patch/fan",
                                     body=state_item(rev=2, checked=True), headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, p1["result"], p1["leaseEpoch"]), (200, "accepted", 1))
        status, off, _ = self.request("POST", "/v4/providers/fan/online", body={"online": False},
                                      headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, off["online"], off["leaseEpoch"], off["leaseExpiresAt"]), (200, False, 1, None))
        status, on, _ = self.request("POST", "/v4/providers/fan/online", body={"online": True})
        self.assertEqual((status, on["online"], on["leaseEpoch"], on["changed"]), (200, True, 2, True))
        status, err, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Stale"},
                                      headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, err["error"]["code"], err["error"]["leaseEpoch"]), (409, "superseded", 2))
        status, reg2, _ = self.request("POST", "/v4/providers/fan/register", body={"title": "Fan"},
                                       headers={"X-WCB-Epoch": "2"})
        self.assertEqual((status, reg2["created"], reg2["leaseEpoch"]), (200, False, 2))
        # Old epoch is fenced on patch, publish, event ingest and event poll.
        status, err, _ = self.request("POST", "/v4/providers/fan/patch/fan",
                                      body=state_item(rev=3, checked=False), headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, err["error"]["code"], err["error"]["leaseEpoch"]), (409, "superseded", 2))
        status, ok, _ = self.request("POST", "/v4/providers/fan/patch/fan",
                                     body=state_item(rev=3, checked=False), headers={"X-WCB-Epoch": "2"})
        self.assertEqual((status, ok["result"], ok["leaseEpoch"]), (200, "accepted", 2))
        status, err, _ = self.request("POST", "/v4/providers/fan/events",
                                      body=toggle_event("fan", "wifi", "5:1", True),
                                      headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, err["error"]["code"]), (409, "superseded"))
        status, ev, _ = self.request("POST", "/v4/providers/fan/events",
                                     body=toggle_event("fan", "wifi", "5:1", True),
                                     headers={"X-WCB-Epoch": "2"})
        self.assertEqual((status, ev["type"], ev["opId"]), (200, "toggle", "5:1"))
        status, err, _ = self.request("GET", "/v4/providers/fan/events", headers={"X-WCB-Epoch": "1"})
        self.assertEqual((status, err["error"]["code"]), (409, "superseded"))
        status, poll, _ = self.request("GET", "/v4/providers/fan/events", headers={"X-WCB-Epoch": "2"})
        self.assertEqual(status, 200)
        self.assertEqual([e["event"]["opId"] for e in poll["events"]], ["5:1"])
        self.assertEqual((poll["leaseEpoch"], poll["leaseTtlSec"]), (2, 30.0))
        self.assertIsInstance(poll["leaseExpiresAt"], float)
        # Snapshot provider DTO still exposes only online (no lease internals).
        status, snap, _ = self.request("GET", "/v4/snapshot?provider=fan")
        self.assertEqual(set(snap["providers"][0]), {"id", "title", "order", "online", "groups"})
        self.assertTrue(snap["providers"][0]["online"])


if __name__ == "__main__":
    unittest.main()
