"""Live integration smoke: native renderer-v2 bridge client vs. real deckhub2.

Run from the repository root after (or without) building the native test exe:
    python -m unittest tests.test_v2_bridge_integration -v
    # optional: WCB_V2_BRIDGE_EXE=C:\\path\\to\\v2_bridge.exe

The test compiles tests/native/v2_bridge_tests.cpp (+ production bridge/outbox)
into .runtime/v2_bridge.exe with the portable Zig driver when the exe is absent
and Zig is available; otherwise it is skipped. It then starts an in-process
deckhub2 Hub with a temporary state dir + catalog (never the real user state),
publishes a Provider, and launches the native client in `--live` mode against
the Hub's real proto2 BridgeServer. The native client must:
  * be accepted after the real hello + first snapshot identity confirmation;
  * deliver a slider commit, a row button click, a tile click and a tile "more"
    that the real HubState.on_hook_event admits without a single rejection;
  * stay on the same connection while idle for 2.3 s;
  * self-stop on its renderer epoch and clear its link/outbox.
The test also patches authoritative state so the Hub pushes a second snapshot.
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
import threading
import time
import unittest

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [os.path.join(ROOT, "src"), os.path.join(ROOT, "tests")]

import v2_fixtures as fx  # noqa: E402
from deckhub2 import Hub  # noqa: E402


def _resolve_or_build_exe() -> str:
    exe = os.environ.get("WCB_V2_BRIDGE_EXE") or os.path.join(ROOT, ".runtime", "v2_bridge.exe")
    if os.path.isfile(exe):
        return exe
    zig = os.path.join(ROOT, ".runtime", "pytools", "ziglang", "zig.exe")
    if not os.path.isfile(zig):
        raise unittest.SkipTest("v2_bridge.exe is not built and portable Zig is not available")
    os.makedirs(os.path.join(ROOT, ".runtime"), exist_ok=True)
    cmd = [
        zig, "c++", "-std=c++20", "-O2",
        os.path.join("tests", "native", "v2_bridge_tests.cpp"),
        os.path.join("src", "renderer-v2", "deck_bridge_v2.cpp"),
        os.path.join("src", "renderer-v2", "deck_outbox_v2.cpp"),
        "-lws2_32", "-lshell32", "-lole32", "-o", exe,
    ]
    res = subprocess.run(cmd, cwd=ROOT, capture_output=True, text=True)
    if res.returncode != 0:
        raise AssertionError(f"native bridge test build failed:\n{res.stderr}\n{res.stdout}")
    return exe


class V2BridgeRealHubSmoke(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.exe = _resolve_or_build_exe()

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="wcb2-bridge-it-")
        self.addCleanup(self.tmp.cleanup)
        self.state_dir = os.path.join(self.tmp.name, "state")
        cat_dir = os.path.join(self.tmp.name, "cat")
        self.catalog_path, self.catalog_hash = fx.write_catalog(cat_dir)
        self.hub = Hub(self.state_dir, catalog_file=self.catalog_path, log_to_file=False)
        self.hub.start()
        self.addCleanup(self._stop_hub)
        self.bridge_path = os.path.join(self.state_dir, "bridge.json")
        with open(self.bridge_path, "r", encoding="utf-8") as f:
            self.bridge_json = json.load(f)
        status, body = self.hub.state.publish(
            "local.smoke", "hookA", None, fx.manifest(fx.demo_rows(), fx.demo_tiles(), title="Bridge Smoke", order=5))
        self.assertEqual(status, 201, msg=str(body))

    def _stop_hub(self):
        try:
            self.hub.stop()
        except Exception:
            pass

    def _wait(self, pred, timeout=3.0):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if pred():
                return True
            time.sleep(0.02)
        return pred()

    def test_native_client_against_real_hub_bridge(self):
        br = self.bridge_json
        self.assertEqual((br["host"], br["api"], br["proto"], br["schemaVersion"]), ("127.0.0.1", 2, 2, 2))
        self.assertEqual(br["catalogVersion"], "2026.12.26.2")
        self.assertEqual(br["catalogHash"], self.catalog_hash)
        self.assertEqual(br["hubInstanceId"], self.hub.hub_instance_id)

        proc = subprocess.Popen(
            [self.exe, "--live", self.bridge_path, br["catalogVersion"], br["catalogHash"]],
            cwd=ROOT, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1)
        lines = []
        lock = threading.Lock()
        patched = {"done": False, "error": None}

        def reader():
            for raw in proc.stdout:
                line = raw.rstrip("\r\n")
                with lock:
                    lines.append(line)
                # After the client reports the four events were accepted into its outbox,
                # patch authoritative state so the real Hub pushes a fresh snapshot.
                if line.startswith("LIVE-OK enqueue_tile_more") and not patched["done"]:
                    patched["done"] = True
                    try:
                        self.hub.state.apply_state("local.smoke", "hookA", 1, {
                            "layoutRev": 1, "stateRev": 1,
                            "rows": {"fan": {"main": {"value": 60}}},
                            "tiles": {"power": {"active": True}}})
                    except Exception as e:  # pragma: no cover - surfaced below
                        patched["error"] = repr(e)

        th = threading.Thread(target=reader, daemon=True)
        th.start()
        try:
            rc = proc.wait(timeout=30)
        except subprocess.TimeoutExpired:
            proc.kill()
            rc = proc.wait(timeout=5)
        th.join(timeout=3)
        if proc.stdout is not None:
            proc.stdout.close()
        with lock:
            out = "\n".join(lines)
        self.assertIsNone(patched["error"], msg=out)
        self.assertTrue(patched["done"], msg="client never reached the event stage:\n" + out)
        self.assertEqual(rc, 0, msg=out)
        self.assertIn("LIVE-OK authenticated_first_snapshot", out)
        self.assertIn("LIVE-OK authoritative_update_received", out)
        self.assertIn("LIVE-OK outbox_drained", out)
        self.assertIn("LIVE-OK idle_2300ms_same_link", out)
        self.assertIn("LIVE-OK epoch_self_stop", out)
        self.assertIn("LIVE-OK epoch_stop_cleared", out)
        self.assertIn("LIVE-RESULT PASS", out)

        # The real Hub dropped the connection on epoch self-stop and kept the authoritative patch.
        self.assertTrue(self._wait(lambda: not self.hub.bridge.hook_connected, 2.0))
        snap = self.hub.state.snapshot_locked()
        power = [t for t in snap["tiles"] if t["id"] == "power"][0]
        fan = [r for r in snap["rows"] if r["id"] == "fan"][0]
        main = [it for it in fan["items"] if it.get("slot") == "main"][0]
        self.assertIs(power["active"], True)
        self.assertEqual(main["state"]["value"], 60)
        self.assertEqual(snap["catalogHash"], self.catalog_hash)

        # Every event the native client sent was admitted by the real HubState.
        polled = self.hub.state.poll_events("local.smoke", "hookA", 1, 0.0)
        events = polled["events"]
        dbg = self.hub.state.debug_snapshot()
        self.assertEqual(dbg["providers"][0]["rejectedEvents"], 0, msg=f"hub rejected a native event: {events!r}")
        core = []
        optional_after_idle = 0
        for e in events:
            if "tile" in e:
                self.assertNotIn("row", e)
                self.assertNotIn("value", e)  # click/more carry no value
                core.append((e["tile"], e["slot"], e["type"], "<absent>"))
            else:
                self.assertNotIn("tile", e)
                if e["row"] == "fan" and e["type"] == "change" and e.get("value") == 45:
                    optional_after_idle += 1  # may race the immediate epoch self-stop
                    continue
                core.append((e["row"], e["slot"], e["type"], str(e.get("value", "<absent>"))))
        expected = [
            ("fan", "main", "commit", "60"),      # slider 57.5 quantized half-up to the step-5 grid -> 60
            ("ctl", "boost", "click", "<absent>"),
            ("power", "click", "click", "<absent>"),
            ("mode", "more", "more", "<absent>"),
        ]
        self.assertEqual(sorted(core), sorted(expected), msg=f"events={events!r}\n{out}")
        self.assertLessEqual(optional_after_idle, 1)


if __name__ == "__main__":
    unittest.main(verbosity=2)
