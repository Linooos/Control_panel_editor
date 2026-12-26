"""Host-side tests: model, API fencing, rate limits, bridge and SDK.
Run: python -m unittest discover -s tests -v
"""
import json
import os
import socket
import sys
import tempfile
import threading
import time
import unittest
from decimal import Decimal

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [os.path.join(ROOT, "src"), os.path.join(ROOT, "src", "sdk")]

from deckhub.api import Hub
from deckhub.model import normalize_manifest, format_milli, milli_out
from deckhub.constants import ApiError
from deckhub.state import HubState
import wcb
from wcb import HubError, Slider


def slider(**kw):
    d = dict(id="duty", type="slider", label="Fan", glyph="\ue9ca", min=20, max=100, step=5, value=40, unit="%", detail="2400 RPM")
    d.update(kw)
    return d


class ModelTests(unittest.TestCase):
    def test_normalize_and_fixed_point(self):
        w = normalize_manifest({"quick.sliders": [slider(value=57.56, detail=None)]}, 0)[0]
        self.assertEqual(w["value_m"], 60000)  # 57.56 rounds to nearest aligned step (60)
        self.assertEqual(w["detail"], "60%")
        self.assertTrue(w["detail_auto"])
        self.assertEqual(format_milli(-57500, "%"), "-57.5%")
        self.assertEqual(milli_out(57500), 57.5)

    def test_rejections(self):
        bad = [
            dict(id="Duty"), dict(max=100, min=20, step=7), dict(step=0), dict(type="toggle"),
            dict(label="\u202eabc"), dict(detail="x\x00y"), dict(id="a b"), dict(value=True),
            dict(glyph="ab"), dict(extra=1), dict(unit="123456789"),
        ]
        for patch in bad:
            w = slider(); w.update(patch)
            with self.assertRaises(ApiError, msg=str(patch)):
                normalize_manifest({"quick.sliders": [w]}, 0)
        with self.assertRaises(ApiError) as cm:
            normalize_manifest({"quick.sliders": [slider(), slider()]}, 0)
        self.assertEqual(cm.exception.code, "duplicate_widget_id")

    def test_limits(self):
        with self.assertRaises(ApiError) as cm:
            normalize_manifest({"quick.sliders": [slider(id=f"w{i}") for i in range(17)]}, 0)
        self.assertEqual(cm.exception.code, "widget_limit")


class StateTests(unittest.TestCase):
    def test_lease_fencing_layout_mailbox(self):
        s = HubState("a" * 32, ttl=6.0)
        st, r = s.publish("local.fan", "procA", None, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider()]}})
        self.assertEqual((st, r["leaseEpoch"], r["layoutRevision"]), (201, 1, 1))
        # Same-epoch same manifest no-op, same manifest changed rev bump clears state
        st, r2 = s.publish("local.fan", "procA", 1, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider()]}})
        self.assertEqual((st, r2["layoutRevision"], r2.get("noop")), (200, 1, True))
        # New instance while online rejected with retryAfterMs
        with self.assertRaises(ApiError) as cm:
            s.publish("local.fan", "procB", None, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider()]}})
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "already_claimed"))
        self.assertIn("retryAfterMs", cm.exception.extra)
        # Older epoch rejected
        with self.assertRaises(ApiError) as cm:
            s.heartbeat("local.fan", "procA", 0)
        self.assertEqual(cm.exception.code, "superseded")
        # State rev fencing + idempotence
        r = s.apply_state("local.fan", "procA", 1, {"layout_revision": 1, "revision": 1, "updates": {"duty": {"value": 65}}})
        # patch omitted detail keeps the custom detail string
        self.assertEqual(s.providers["local.fan"].widgets["duty"]["detail"], "2400 RPM")
        r_again = s.apply_state("local.fan", "procA", 1, {"layout_revision": 1, "revision": 1, "updates": {"duty": {"value": 65}}})
        self.assertEqual(r_again["revision"], 1)
        with self.assertRaises(ApiError) as cm:
            s.apply_state("local.fan", "procA", 1, {"layout_revision": 1, "revision": 1, "updates": {"duty": {"value": 70}}})
        self.assertEqual(cm.exception.code, "revision_conflict")
        r_auto = s.apply_state("local.fan", "procA", 1, {"layout_revision": 1, "revision": 2, "updates": {"duty": {"detail": None}}})
        self.assertEqual(s.providers["local.fan"].widgets["duty"]["detail"], "65%")
        with self.assertRaises(ApiError) as cm:
            s.apply_state("local.fan", "procA", 1, {"layout_revision": 99, "revision": 3, "updates": {"duty": {"value": 70}}})
        self.assertEqual(cm.exception.code, "stale_layout")
        # Event latest-wins overwrite
        ev = lambda typ, val: {"proto": 1, "op": "event", "hubInstanceId": s.hub_instance_id, "provider": "local.fan", "widget": "duty", "type": typ, "value": val, "layoutRev": 1, "leaseEpoch": 1}
        self.assertTrue(s.on_hook_event(ev("change", 45)))
        self.assertTrue(s.on_hook_event(ev("commit", 70)))
        out = s.poll_events("local.fan", "procA", 1, 0)
        self.assertEqual(len(out["events"]), 1)
        self.assertEqual((out["events"][0]["type"], out["events"][0]["value"]), ("commit", 70))
        # Layout replacement clears pending
        self.assertTrue(s.on_hook_event(ev("change", 45)))
        st, r = s.publish("local.fan", "procA", 1, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider(value=80)]}})
        self.assertEqual(r["layoutRevision"], 2)
        self.assertEqual(s.providers["local.fan"].pending_events, {})
        self.assertFalse(s.on_hook_event(dict(ev("change", 45), layoutRev=1)))
        # takeover after expiry, old epoch fenced
        s.providers["local.fan"].last_heartbeat = time.monotonic() - 7
        self.assertTrue(s.sweep())
        self.assertFalse(s.providers["local.fan"].online)
        st, r = s.publish("local.fan", "procB", None, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider()]}})
        self.assertEqual((st, r["leaseEpoch"], r["layoutRevision"]), (201, 2, 3))
        with self.assertRaises(ApiError) as cm:
            s.apply_state("local.fan", "procA", 1, {"layout_revision": 2, "revision": 2, "updates": {"duty": {"value": 50}}})
        self.assertEqual(cm.exception.code, "superseded")

    def test_rate_limit(self):
        s = HubState("b" * 32, ttl=30.0)
        s.publish("local.fan", "procA", None, {"title": "Fan", "order": 1, "slots": {"quick.sliders": [slider()]}})
        # drain initial 240 tokens quickly with idempotent state same rev (same rev returns cached)
        for i in range(2000):
            try:
                s.apply_state("local.fan", "procA", 1, {"layout_revision": 1, "revision": i + 1, "updates": {"duty": {"value": 40 + (i % 5) * 5}}})
            except ApiError as e:
                self.assertEqual((e.status, e.code), (429, "rate_limited"))
                self.assertIn("retryAfterMs", e.extra)
                break
        else:
            self.fail("rate limiter did not reject after cap")


class LiveAPITests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="wcb-test-")
        self.hub = Hub(self.tmp, lease_ttl=1.0, no_bridge=False, log_to_file=False)
        self.hub.start()

    def tearDown(self):
        self.hub.stop()

    def test_http_bridge_sdk_events(self):
        # Unauthorized
        s = socket.create_connection(("127.0.0.1", self.hub.port), timeout=2)
        s.sendall(b"GET /v1/snapshot HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n")
        resp = b""
        while True:
            c = s.recv(4096)
            if not c: break
            resp += c
        s.close()
        self.assertTrue(resp.startswith(b"HTTP/1.1 401"))
        # Bridge rejects bad hello and accepts good hello
        brfile = os.path.join(self.tmp, "bridge.json")
        br = json.load(open(brfile))
        def connect_hello(tok, hid):
            c = socket.create_connection((br["host"], br["port"]), timeout=2)
            c.settimeout(2)
            c.sendall(json.dumps({"proto": 1, "op": "hello", "hubInstanceId": hid, "token": tok}).encode() + b"\n")
            return c
        bad = connect_hello("0" * len(br["bridgeToken"]), br["hubInstanceId"])
        try:
            self.assertEqual(bad.recv(10), b"")
        except (ConnectionResetError, BrokenPipeError, OSError):
            pass
        bad.close()
        hub = wcb.Hub.discover(os.path.join(self.tmp, "hub.json"))
        self.assertEqual(hub.hub_instance_id, self.hub.hub_instance_id)
        self.assertEqual(hub.health()["providerCount"], 0)
        p = hub.provider("local.fan", "Fan", 3)
        events = []
        got = threading.Event()
        def cb(ev):
            events.append(ev); got.set()
        p.on_event(cb)
        # Second concurrent publisher waits for old lease to expire, then takes over new epoch
        p.publish({"quick.sliders": [Slider("duty", label="Fan", min=20, max=100, step=5, value=40, unit="%", detail="2400 RPM")]})
        self.assertEqual(p.lease_epoch, 1)
        snap = hub.snapshot()
        self.assertFalse(snap["hookConnected"])
        self.assertEqual(snap["snapshot"]["widgets"][0]["detail"], "2400 RPM")
        # Bridge connection was accepted; send hook events over the authenticated socket
        c = connect_hello(br["bridgeToken"], br["hubInstanceId"])
        c.settimeout(2)
        data = b""
        while b"\n" not in data:
            data += c.recv(65536)
        self.assertIn(b'"widgets"', data)
        self.assertTrue(hub.health()["hookConnected"])
        frame = {"proto": 1, "op": "event", "hubInstanceId": br["hubInstanceId"], "provider": "local.fan", "widget": "duty", "type": "commit", "value": 70, "layoutRev": p.layout_revision, "leaseEpoch": p.lease_epoch}
        c.sendall(json.dumps(frame).encode() + b"\n")
        self.assertTrue(got.wait(3.0))
        self.assertEqual((events[-1].type, events[-1].value), ("commit", 70))
        # Hook disconnect reflected
        c.close()
        for _ in range(40):
            if not hub.health()["hookConnected"]: break
            time.sleep(0.05)
        self.assertFalse(hub.health()["hookConnected"])
        # Patch preview detail only, then commit value and auto detail back
        p.patch("duty", detail="preview")
        self.assertEqual(hub.snapshot()["snapshot"]["widgets"][0]["detail"], "preview")
        p.patch("duty", value=70, detail=None)
        w = hub.snapshot()["snapshot"]["widgets"][0]
        self.assertEqual((w["value"], w["detail"], w["detailAuto"]), (70, "70%", True))
        # Snapshot updates over bridge for a fresh authenticated Hook
        c2 = connect_hello(br["bridgeToken"], br["hubInstanceId"])
        c2.settimeout(2)
        dat = b""
        while dat.count(b"\n") < 1:
            dat += c2.recv(65536)
        self.assertIn(b'"value":70', dat)
        c2.close()
        p.retire(); p.close()
        self.assertEqual(hub.health()["providerCount"], 0)

    def test_two_processes_and_ttl(self):
        hub = wcb.Hub.discover(os.path.join(self.tmp, "hub.json"))
        a = hub.provider("local.fan", "Fan", 1)
        a.on_event(lambda e: None)
        a.publish({"quick.sliders": [Slider("duty", label="Fan", min=20, max=100, step=5, value=40, unit="%", detail="2400 RPM")]})
        b = wcb.Hub(self.hub._dummy_url if hasattr(self.hub, "_dummy_url") else f"http://127.0.0.1:{self.hub.port}", self.hub.http_token).provider("local.fan", "Fan", 1)
        # while lease online, b cannot claim; use short wait and expect already_claimed
        with self.assertRaises(HubError) as cm:
            b.publish({"quick.sliders": [Slider("duty", label="Fan", min=20, max=100, step=5, value=60, unit="%", detail="x")]}, wait_for_lease=0.2)
        self.assertEqual(cm.exception.code, "already_claimed")
        # kill A without retire -> wait > TTL + sweep, B takes over epoch 2
        a._stop.set()
        a.close()
        time.sleep(1.6)
        res = b.publish({"quick.sliders": [Slider("duty", label="Fan", min=20, max=100, step=5, value=60, unit="%", detail="x")]}, wait_for_lease=3.0)
        self.assertEqual(res["leaseEpoch"], 2)
        self.assertEqual(hub.snapshot()["snapshot"]["widgets"][0]["value"], 60)
        b.retire(); b.close()


if __name__ == "__main__":
    unittest.main(verbosity=2)
