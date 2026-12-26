"""Read-only Hub credential and App/MCP snapshot projection (PLAN-v3 §8.6)."""
from __future__ import annotations

from datetime import datetime
import http.client
import json
import os
import shutil
import tempfile
import unittest
from unittest import mock

import v2_fixtures as fx
from deckhub2 import Hub
from deckhub2.api import APP_SNAPSHOT_MAX_BYTES, APP_SNAPSHOT_SCHEMA


class AppProjectionTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.mkdtemp(prefix="wcb2-appproj-")
        self.state_dir = os.path.join(self.tmp, "state")
        self.catpath, self.cathash = fx.write_catalog(os.path.join(self.tmp, "catalog"))
        self.hub = Hub(self.state_dir, catalog_file=self.catpath, lease_ttl=6.0, no_bridge=False)
        self.hub.start()

    def tearDown(self):
        try:
            self.hub.stop()
        finally:
            shutil.rmtree(self.tmp, ignore_errors=True)

    def request(self, method, path, token=None, body=None, headers=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.hub.port, timeout=6)
        h = dict(headers or {})
        if token is not None:
            h["Authorization"] = "Bearer " + token
        data = None
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            h["Content-Type"] = "application/json"
            h["Content-Length"] = str(len(data))
        try:
            conn.request(method, path, body=data, headers=h)
            resp = conn.getresponse()
            raw = resp.read()
            return resp.status, raw, json.loads(raw) if raw else None
        finally:
            conn.close()

    def test_discovery_independent_read_credential_and_no_cross_role(self):
        hub = self.hub
        self.assertRegex(hub.read_token, r"^[0-9a-f]{64}$")
        self.assertEqual(len({hub.http_token, hub.bridge_token, hub.read_token}), 3)
        with open(os.path.join(self.state_dir, "hub.json"), encoding="utf-8") as f:
            discovery = json.load(f)
        self.assertEqual(discovery["token"], hub.http_token)
        self.assertEqual(discovery["readToken"], hub.read_token)
        self.assertNotIn(hub.read_token, json.dumps(discovery["token"]))

        # App projection accepts ONLY readToken.
        for bad in (None, hub.http_token, hub.bridge_token, "0" * 64):
            st, raw, obj = self.request("GET", "/v2/app/snapshot", token=bad)
            self.assertEqual((st, obj["error"]["code"]), (401, "unauthorized"), msg=str(bad))
            self.assertNotIn(hub.read_token.encode(), raw)
        st, raw, obj = self.request("GET", "/v2/app/snapshot", token=hub.read_token)
        self.assertEqual(st, 200)
        self.assertEqual(obj["schemaVersion"], APP_SNAPSHOT_SCHEMA)
        self.assertEqual(obj["seq"], 0)
        self.assertEqual(obj["providers"], [])
        self.assertEqual(obj["rows"], [])
        self.assertEqual(obj["tiles"], [])
        self.assertIs(obj["hookConnected"], False)
        self.assertIs(obj["truncated"], False)
        self.assertEqual(obj["leaseTtlSec"], 6.0)
        self.assertTrue(obj["capturedAt"].endswith("Z"))
        datetime.fromisoformat(obj["capturedAt"].replace("Z", "+00:00"))
        self.assertEqual(obj["catalog"], {"available": True, "version": "2026.12.26.2", "hash": self.cathash})
        for secret in (hub.read_token, hub.http_token, hub.bridge_token, hub.hub_instance_id):
            self.assertNotIn(secret, raw.decode("utf-8"))

        # Debug snapshot remains write-token-only; read token cannot read it or write.
        st, _, obj = self.request("GET", "/v2/snapshot", token=hub.read_token)
        self.assertEqual((st, obj["error"]["code"]), (401, "unauthorized"))
        body = fx.manifest([fx.fixed_row("fan")], title="Fan", order=3)
        st, _, obj = self.request("POST", "/v2/providers/local.fan/publish", token=hub.read_token,
                                  body=body, headers={"X-WCB-Instance": "procA"})
        self.assertEqual((st, obj["error"]["code"]), (401, "unauthorized"))
        # Compatibility: v2 catalog accepts both; debug snapshot accepts write token.
        for tok in (hub.read_token, hub.http_token):
            st, _, obj = self.request("GET", "/v2/catalog", token=tok)
            self.assertEqual(st, 200)
            self.assertEqual(obj["catalogHash"], self.cathash)
        st, _, obj = self.request("GET", "/v2/snapshot", token=hub.http_token)
        self.assertEqual(st, 200)
        self.assertIn("snapshot", obj)
        # Projection is GET-only before auth.
        for method in ("POST", "PUT", "DELETE", "PATCH"):
            st, _, obj = self.request(method, "/v2/app/snapshot", token=None)
            self.assertEqual((st, obj["error"]["code"]), (405, "method_not_allowed"), msg=method)
        # Secrets never appear in Hub's own log file.
        with open(os.path.join(self.state_dir, "hub.log"), encoding="utf-8") as f:
            log = f.read()
        for secret in (hub.read_token, hub.http_token, hub.bridge_token):
            self.assertNotIn(secret, log)

    def test_projection_whitelist_live_rows_tiles_and_offline_summary(self):
        hub = self.hub
        rows = [fx.fixed_row("pump", [fx.slider(min=0, max=10, step=1, value=5, label="Pump", unit="x", slot="main")])]
        tiles = [fx.tile("sync", "action", fx.GLYPH_SYNC, "Sync"),
                 fx.tile("mode", "toggle-split", fx.GLYPH_SPLIT, "Mode", active=False)]
        st, res = hub.state.publish("local.fan", "procSeCrEt-InStAnCe", None,
                                    fx.manifest(rows, tiles, title="Fan", order=3))
        self.assertEqual(st, 201)
        # Hook connection is reported independently and truthfully false here.
        self.assertIs(hub.bridge.hook_connected, False)
        st, raw, obj = self.request("GET", "/v2/app/snapshot", token=hub.read_token)
        self.assertEqual(st, 200)
        self.assertIs(obj["hookConnected"], False)
        self.assertEqual(obj["providers"], [{"provider": "local.fan", "title": "Fan", "online": True}])
        self.assertEqual(len(obj["rows"]), 1)
        self.assertEqual([t["id"] for t in obj["tiles"]], ["mode", "sync"])
        self.assertEqual(obj["rows"][0]["template"], "inline-slider")
        self.assertEqual(obj["rows"][0]["items"][0]["primitive"], "slider.main")
        self.assertEqual(obj["tiles"][1]["kind"], "action")
        self.assertIs(obj["tiles"][0]["active"], False)
        # No debug payload, instance or internal heartbeat fields leak.
        text = raw.decode("utf-8")
        for forbidden in ("procSeCrEt-InStAnCe", "instance", "lastHeartbeat", "eventEpoch",
                          "pendingSlider", "totalRejectedEvents", "hubInstanceId"):
            self.assertNotIn(forbidden, text)
        for secret in (hub.read_token, hub.http_token, hub.bridge_token):
            self.assertNotIn(secret, text)

        # Mark offline as the lease sweeper does; projection reports only online=false.
        with hub.state.lock:
            hub.state.providers["local.fan"].online = False
        st, _, obj = self.request("GET", "/v2/app/snapshot", token=hub.read_token)
        self.assertEqual(st, 200)
        self.assertIs(obj["providers"][0]["online"], False)
        self.assertTrue(all(r["online"] is False for r in obj["rows"]))
        self.assertTrue(all(t["online"] is False for t in obj["tiles"]))
        self.assertNotIn("reason", json.dumps(obj))

    def test_projection_truncates_deterministically_under_cap_and_does_not_mutate_state(self):
        hub = self.hub
        hub.state.publish("local.fan", "procA", None,
                          fx.manifest([fx.fixed_row("fan")], [fx.tile("sync", "action")], title="Fan"))
        before = hub.state.snapshot_locked()
        # Synthetic larger display payload exercises the byte bound without
        # creating thousands of real Provider leases.
        big = json.loads(json.dumps(before))
        big["rows"] = []
        for i in range(40):
            r = json.loads(json.dumps(before["rows"][0]))
            r["id"] = "row-%02d" % i
            r["items"][0]["props"]["detail"] = "x" * 8000
            big["rows"].append(r)
        with mock.patch.object(hub.state, "snapshot_locked", return_value=big):
            obj = hub.app_snapshot()
        encoded = json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
        self.assertLessEqual(len(encoded), APP_SNAPSHOT_MAX_BYTES)
        self.assertIs(obj["truncated"], True)
        self.assertGreater(len(obj["rows"]), 0)
        self.assertLess(len(obj["rows"]), 40)
        self.assertEqual([r["id"] for r in obj["rows"]], ["row-%02d" % i for i in range(len(obj["rows"]))])
        self.assertEqual(obj["providers"], [{"provider": "local.fan", "title": "Fan", "online": True}])
        # Read-only: real state still has original snapshot.
        self.assertEqual(hub.state.snapshot_locked(), before)


if __name__ == "__main__":
    unittest.main()
