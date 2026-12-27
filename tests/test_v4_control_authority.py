"""Pure P2 authority/pending and Slider lane vectors."""
from __future__ import annotations

import os
import sys
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "src"))

from deckhub2.control_v4_authority import AuthorityError, AuthorityTracker, SliderEventLane


def state_item(rev=1, checked=False, ack=None, **prop_override):
    props = {"label": "WiFi", "checked": checked, "enabled": True, "busy": False, "visible": True}
    props.update(prop_override)
    item = {"id": "wifi", "slot": "state", "kind": "v4.state_button", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


def slider_item(rev=1, value=40, ack=None, **prop_override):
    props = {"visible": True, "enabled": True, "busy": False, "min": 0, "max": 100, "step": 5,
             "value": value, "unit": "%", "showValue": True}
    props.update(prop_override)
    item = {"id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": rev, "props": props}
    if ack is not None:
        item["ackOpId"] = ack
    return item


class AuthorityTests(unittest.TestCase):
    def assertAuthority(self, code, fn, *args, **kwargs):
        with self.assertRaises(AuthorityError) as cm:
            fn(*args, **kwargs)
        self.assertEqual(cm.exception.code, code)

    def test_toggle_not_optimistic_and_ack_rules(self):
        t = AuthorityTracker("fan")
        self.assertEqual(t.apply_authoritative(state_item(rev=1)), "accepted")
        ev = t.request_toggle("wifi", True, "1:1", now=100.0)
        self.assertEqual(ev, {"schemaVersion": 4, "type": "toggle", "groupId": "fan", "itemId": "wifi", "opId": "1:1", "value": True})
        self.assertFalse(t.get_display("wifi")["authoritative"]["props"]["checked"])
        self.assertEqual(t.get_display("wifi")["pending"]["opId"], "1:1")
        self.assertAuthority("pending", t.request_toggle, "wifi", False, "1:2", 101.0)
        # Wrong ack / same value without ack never confirms.
        self.assertEqual(t.apply_authoritative(state_item(rev=2, checked=True, ack="1:999")), "updated_pending")
        self.assertEqual(t.get_display("wifi")["pending"]["opId"], "1:1")
        # stale and duplicate revisions do not mutate current state.
        self.assertEqual(t.apply_authoritative(state_item(rev=1, checked=False)), "stale")
        self.assertEqual(t.apply_authoritative(state_item(rev=2, checked=False, ack="1:1")), "duplicate")
        # Matching atomic ack at newer revision clears pending; different value still authoritative.
        self.assertEqual(t.apply_authoritative(state_item(rev=3, checked=False, ack="1:1")), "acked")
        self.assertIsNone(t.get_display("wifi")["pending"])
        self.assertFalse(t.get_display("wifi")["authoritative"]["props"]["checked"])
        # A later old ack does not create confirmation.
        self.assertEqual(t.apply_authoritative(state_item(rev=4, checked=False, ack="1:1")), "accepted")
        self.assertIsNone(t.get_display("wifi")["pending"])

    def test_pending_timeout_no_retry_and_reinput(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(state_item(rev=1), now=0)
        t.request_toggle("wifi", True, "1:1", now=1.0)
        self.assertEqual(t.tick(10.99), [])
        self.assertEqual(t.tick(11.0), ["wifi"])
        self.assertIsNone(t.get_display("wifi")["pending"])
        self.assertFalse(t.get_display("wifi")["authoritative"]["props"]["checked"])
        # No automatic retry produced any event; new explicit gesture is accepted.
        ev = t.request_toggle("wifi", True, "1:2", now=12.0)
        self.assertEqual(ev["opId"], "1:2")

    def test_disabled_busy_offline_visible_and_no_change(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(state_item(rev=1, enabled=False))
        self.assertAuthority("disabled", t.request_toggle, "wifi", True, "1:1", 0)
        t.apply_authoritative(state_item(rev=2, enabled=True, busy=True))
        self.assertAuthority("busy", t.request_toggle, "wifi", True, "1:2", 0)
        t.apply_authoritative(state_item(rev=3, enabled=True, busy=False, status="offline"))
        self.assertAuthority("offline", t.request_toggle, "wifi", True, "1:3", 0)
        t.apply_authoritative(state_item(rev=4, enabled=True, busy=False, status="ok"))
        self.assertAuthority("no_change", t.request_toggle, "wifi", False, "1:4", 0)
        self.assertAuthority("invalid_value", t.request_toggle, "wifi", 1, "1:5", 0)
        t.apply_authoritative(state_item(rev=5, visible=False))
        self.assertAuthority("not_visible", t.request_toggle, "wifi", True, "1:6", 0)
        # Offline/invalid transitions clear pending.
        t.apply_authoritative(state_item(rev=6, visible=True))
        t.request_toggle("wifi", True, "1:7", 10)
        t.set_offline("wifi", True)
        self.assertIsNone(t.get_display("wifi")["pending"])
        self.assertTrue(t.get_display("wifi")["offline"])
        self.assertAuthority("offline", t.request_toggle, "wifi", True, "1:8", 11)

    def test_split_more_and_button_do_not_block_or_get_pending(self):
        t = AuthorityTracker("fan")
        split = {"id": "boost", "slot": "action", "kind": "v4.split_state_button", "stateRev": 1,
                 "props": {"label": "Boost", "checked": False, "enabled": True, "busy": False, "moreEnabled": True}}
        t.apply_authoritative(split)
        t.request_toggle("boost", True, "1:1", 0)
        more = t.request_ephemeral("boost", "1:2", more=True)
        self.assertEqual(more["type"], "more")
        self.assertEqual(t.get_display("boost")["pending"]["opId"], "1:1")
        t.apply_authoritative({**split, "stateRev": 2, "ackOpId": "1:1", "props": {**split["props"], "checked": True}})
        self.assertIsNone(t.get_display("boost")["pending"])
        t.apply_authoritative({**split, "stateRev": 3, "props": {**split["props"], "moreEnabled": False}})
        self.assertAuthority("disabled", t.request_ephemeral, "boost", "1:3", more=True)
        btn = {"id": "reset", "slot": "action", "kind": "v4.button", "stateRev": 1, "props": {"label": "Reset", "enabled": True}}
        t.apply_authoritative(btn)
        self.assertEqual(t.request_ephemeral("reset", "1:4")["type"], "click")
        self.assertIsNone(t.get_display("reset")["pending"])

    def test_slider_commit_pending_quantization_and_ack(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(slider_item(rev=1, value=40))
        change = t.preview_change("duty", 35.0, "g1")
        self.assertEqual(change["type"], "change")
        self.assertNotIn("opId", change)
        self.assertIsNone(t.get_display("duty")["pending"])
        self.assertAuthority("not_quantized", t.preview_change, "duty", 42, "g1")
        ev = t.request_commit("duty", 45, "g1", "1:1", 100.0)
        self.assertEqual(ev["type"], "commit")
        self.assertEqual(ev["value"], 45.0)
        self.assertEqual(t.get_display("duty")["pending"]["desired"], 45.0)
        self.assertAuthority("pending", t.request_commit, "duty", 50, "g2", "1:2", 101.0)
        # Preview changes may still be generated locally but do not confirm/replace commit.
        self.assertEqual(t.preview_change("duty", 50, "g2")["value"], 50.0)
        self.assertEqual(t.get_display("duty")["pending"]["opId"], "1:1")
        self.assertEqual(t.apply_authoritative(slider_item(rev=2, value=45, ack="1:1")), "acked")
        self.assertEqual(t.get_display("duty")["pending"], None)
        self.assertEqual(t.get_display("duty")["authoritative"]["props"]["value"], 45.0)

    def test_slider_timeout_and_stale_patch(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(slider_item(rev=5, value=40))
        t.request_commit("duty", 60, "g1", "2:1", 0.0)
        self.assertEqual(t.tick(9.9), [])
        self.assertEqual(t.tick(10.0), ["duty"])
        self.assertIsNone(t.get_display("duty")["pending"])
        self.assertEqual(t.get_display("duty")["authoritative"]["props"]["value"], 40)
        # Older state revision is dropped even with value change/ack.
        self.assertEqual(t.apply_authoritative(slider_item(rev=4, value=99, ack="2:1")), "stale")
        self.assertEqual(t.get_display("duty")["authoritative"]["props"]["value"], 40)

    def test_kind_change_rejected(self):
        t = AuthorityTracker("fan")
        t.apply_authoritative(state_item(rev=1))
        bad = state_item(rev=2)
        bad["kind"] = "v4.button"
        self.assertAuthority("kind_changed", t.apply_authoritative, bad)

    def test_spacer_non_interactive_no_pending_or_events(self):
        t = AuthorityTracker("fan")
        spacer = {"id": "gap", "slot": "spacer", "kind": "v4.spacer", "stateRev": 1,
                  "props": {"visible": True, "width": 0, "grow": True}}
        self.assertEqual(t.apply_authoritative(spacer), "accepted")
        display = t.get_display("gap")
        self.assertIsNone(display["pending"])
        self.assertEqual(display["authoritative"]["props"], {"visible": True, "width": 0, "grow": True})
        self.assertAuthority("unsupported_event", t.request_toggle, "gap", True, "1:1", 0.0)
        self.assertAuthority("unsupported_event", t.request_ephemeral, "gap", "1:2")
        self.assertAuthority("unsupported_event", t.request_ephemeral, "gap", "1:3", more=True)
        self.assertAuthority("unsupported_event", t.preview_change, "gap", 10, "g1")
        self.assertAuthority("unsupported_event", t.request_commit, "gap", 10, "g1", "1:4", 0.0)
        self.assertIsNone(t.get_display("gap")["pending"])
        # Authoritative updates remain plain state updates (no ack is ever synthesized).
        self.assertEqual(t.apply_authoritative({**spacer, "stateRev": 2, "props": {"width": 32}}), "accepted")
        self.assertEqual(t.get_display("gap")["authoritative"]["props"], {"width": 32})
        self.assertIsNone(t.get_display("gap")["pending"])
        self.assertEqual(t.tick(100.0), [])


class SliderLaneTests(unittest.TestCase):
    def change(self, g, v):
        return {"schemaVersion": 4, "type": "change", "groupId": "fan", "itemId": "duty",
                "gestureId": g, "value": v}
    def commit(self, g, v, op):
        return {"schemaVersion": 4, "type": "commit", "groupId": "fan", "itemId": "duty",
                "gestureId": g, "opId": op, "value": v}

    def test_change_coalesces_within_gesture_only(self):
        lane = SliderEventLane()
        lane.push(self.change("g1", 10)); lane.push(self.change("g1", 15)); lane.push(self.change("g1", 20))
        self.assertEqual(lane.snapshot(), [self.change("g1", 20)])
        lane.push(self.change("g2", 25))
        self.assertEqual([e["value"] for e in lane.snapshot()], [20, 25])

    def test_commit_pinned_and_never_overwritten_by_change(self):
        lane = SliderEventLane()
        lane.push(self.change("g1", 10)); lane.push(self.change("g1", 20))
        c1 = self.commit("g1", 20, "1:1")
        lane.push(c1)
        self.assertEqual(lane.snapshot(), [c1])
        # New gesture preview append after commit, coalesces only with itself.
        lane.push(self.change("g2", 25)); lane.push(self.change("g2", 30))
        self.assertEqual([e["type"] for e in lane.snapshot()], ["commit", "change"])
        self.assertEqual(lane.snapshot()[0]["opId"], "1:1")
        self.assertEqual(lane.snapshot()[1]["value"], 30)
        c2 = self.commit("g2", 30, "1:2")
        lane.push(c2)
        self.assertEqual([e["type"] for e in lane.snapshot()], ["commit", "commit"])
        self.assertEqual([e["opId"] for e in lane.snapshot()], ["1:1", "1:2"])
        drained = lane.drain()
        self.assertEqual(len(drained), 2); self.assertEqual(lane.snapshot(), [])

    def test_drain_then_late_change_cannot_rewrite_past_commit(self):
        lane = SliderEventLane()
        c1 = self.commit("g1", 20, "1:1")
        lane.push(c1); out = lane.drain()
        self.assertEqual(out, [c1])
        lane.push(self.change("g2", 30))
        self.assertEqual(lane.drain(), [self.change("g2", 30)])

    def test_non_slider_event_rejected(self):
        lane = SliderEventLane()
        with self.assertRaises(AuthorityError) as cm:
            lane.push({"schemaVersion": 4, "type": "click", "groupId": "fan", "itemId": "reset", "opId": "1:1"})
        self.assertEqual(cm.exception.code, "unsupported_event")


if __name__ == "__main__":
    unittest.main()
