"""Host-side tests for the stdlib-only ``wcb.v2`` SDK.

The tests use an isolated fake HTTP server that implements the frozen v2
wire, so they do not depend on the local Hub process or on v1 modules.
"""
from __future__ import annotations

import json
import os
import sys
import tempfile
import threading
import time
import unittest
from collections import defaultdict, deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [
    os.path.join(ROOT, "src"),
    os.path.join(ROOT, "src", "sdk"),
]

from wcb.v2 import (  # noqa: E402
    Button,
    DiscoveryError,
    Event,
    Hub,
    HubError,
    Icon,
    Row,
    Slider,
    Text,
    Tile,
)


class _Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, format, *args):
        return

    def _dispatch(self, method):
        fake = self.server.fake
        parts = urlsplit(self.path)
        try:
            length = int(self.headers.get("Content-Length", "0") or "0")
        except ValueError:
            length = 0
        raw = self.rfile.read(length) if length > 0 else b""
        body = None
        if raw:
            try:
                body = json.loads(raw.decode("utf-8"))
            except Exception:
                body = None
        record = {
            "method": method,
            "target": self.path,
            "path": parts.path,
            "query": parse_qs(parts.query),
            "headers": {k.lower(): v for k, v in self.headers.items()},
            "body": body,
            "raw": raw,
            "at": time.monotonic(),
        }
        status, payload = fake.route(record)
        data = json.dumps(
            payload, ensure_ascii=False, separators=(",", ":")
        ).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Connection", "close")
        self.end_headers()
        try:
            self.wfile.write(data)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
            pass
        self.close_connection = True

    def do_GET(self):
        self._dispatch("GET")

    def do_POST(self):
        self._dispatch("POST")

    def do_PUT(self):
        self._dispatch("PUT")

    def do_PATCH(self):
        self._dispatch("PATCH")

    def do_DELETE(self):
        self._dispatch("DELETE")


class FakeHub:
    """Small programmable HTTP fixture matching the frozen v2 wire."""

    HUB_ID = "a" * 32
    TOKEN = "test-v2-token"
    CATALOG_HASH = "c" * 64

    def __init__(self, ttl=1.2):
        self.ttl = float(ttl)
        self.lock = threading.RLock()
        self.cv = threading.Condition(self.lock)
        self.requests = []
        self.overrides = defaultdict(deque)
        self.events = []
        self.closed = False
        self.cursor = 0
        self.catalog_payload = {
            "schemaVersion": 2,
            "catalogVersion": "2026.12.26.2",
            "catalogHash": self.CATALOG_HASH,
            "primitives": {
                "icon.lead": {"kernel": "icon"},
                "slider.main": {
                    "kernel": "slider",
                    "length": {"default": "fill", "min": 96, "max": 480, "allowFixed": True},
                },
                "text.detail": {"kernel": "text.detail"},
                "button.icon": {"kernel": "button.icon"},
            },
            "templates": {
                "inline-slider": {"kind": "fixed"},
                "flex-left": {"kind": "flex", "allowed": ["icon.lead"]},
            },
        }
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), _Handler)
        self.httpd.daemon_threads = True
        self.httpd.fake = self
        self.port = int(self.httpd.server_address[1])
        self.url = f"http://127.0.0.1:{self.port}"
        self.thread = threading.Thread(
            target=self.httpd.serve_forever,
            name="fake-hub2",
            daemon=True,
        )
        self.thread.start()

    def close(self):
        with self.cv:
            self.closed = True
            self.cv.notify_all()
        self.httpd.shutdown()
        self.httpd.server_close()
        self.thread.join(timeout=2.0)

    def queue(self, action, status, payload):
        with self.cv:
            self.overrides[action].append((status, payload))

    def enqueue_event(self, event):
        with self.cv:
            self.events.append(dict(event))
            self.cv.notify_all()

    def health_payload(self):
        return {
            "ok": True,
            "name": "wincontrolbar-deck",
            "api": 2,
            "catalogAvailable": True,
            "schemaVersion": 2,
            "catalogVersion": "2026.12.26.2",
            "catalogHash": self.CATALOG_HASH,
        }

    def requests_for(self, action):
        with self.lock:
            records = list(self.requests)
        if action in ("health", "catalog"):
            want = "/v2/" + action
            return [r for r in records if r["path"] == want]
        result = []
        for r in records:
            parts = [p for p in r["path"].split("/") if p]
            if (
                len(parts) == 4
                and parts[0] == "v2"
                and parts[1] == "providers"
                and parts[3] == action
            ):
                result.append(r)
        return result

    def wait_for(self, predicate, timeout=2.5):
        deadline = time.monotonic() + timeout
        with self.cv:
            while True:
                if predicate():
                    return True
                left = deadline - time.monotonic()
                if left <= 0:
                    return False
                self.cv.wait(min(left, 0.02))

    @staticmethod
    def _error(code, message="", **extras):
        err = {"code": code, "message": message or code}
        err.update(extras)
        return {"error": err}

    def route(self, record):
        method = record["method"]
        path = record["path"]
        with self.cv:
            self.requests.append(record)
            self.cv.notify_all()

        if path == "/v2/health" and method == "GET":
            with self.cv:
                if self.overrides["health"]:
                    return self.overrides["health"].popleft()
            return 200, self.health_payload()

        if record["headers"].get("authorization") != "Bearer " + self.TOKEN:
            return 401, self._error("unauthorized", "bad bearer token")

        parts = [p for p in path.split("/") if p]
        action = None
        provider_id = None
        if len(parts) == 4 and parts[:2] == ["v2", "providers"]:
            provider_id, action = parts[2], parts[3]
        elif path == "/v2/catalog" and method == "GET":
            action = "catalog"

        if action is None:
            return 404, self._error("not_found", path)

        with self.cv:
            q = self.overrides[action]
            if q:
                return q.popleft()

        if action == "catalog" and method == "GET":
            return 200, self.catalog_payload
        if action == "publish" and method == "POST":
            body = record["body"] or {}
            return 201, {
                "ok": True,
                "provider": provider_id,
                "revision": 1,
                "layoutRevision": 1,
                "leaseEpoch": 1,
                "leaseTtlSec": self.ttl,
                "stateRev": 0,
                "acceptedRows": [r.get("id") for r in body.get("rows", [])],
                "acceptedTiles": [t.get("id") for t in body.get("tiles", [])],
            }
        if action == "state" and method == "POST":
            body = record["body"] or {}
            return 200, {
                "ok": True,
                "stateRev": body.get("stateRev", 1),
                "layoutRev": body.get("layoutRev", 1),
                "changed": [],
                "snapshotSeq": 1,
            }
        if action == "heartbeat" and method == "POST":
            return 200, {
                "ok": True,
                "online": True,
                "serverTime": time.time(),
                "leaseTtlSec": self.ttl,
                "leaseEpoch": 1,
            }
        if action == "retire" and method == "POST":
            return 200, {"ok": True, "provider": provider_id, "retired": True}
        if action == "events" and method == "GET":
            try:
                wait_s = float(record["query"].get("wait", ["0"])[0])
            except (TypeError, ValueError):
                wait_s = 0.0
            wait_s = max(0.0, min(25.0, wait_s))
            deadline = time.monotonic() + wait_s
            with self.cv:
                while not self.events and not self.closed:
                    left = deadline - time.monotonic()
                    if left <= 0:
                        break
                    self.cv.wait(min(left, 0.5))
                events = list(self.events)
                self.events.clear()
                if events:
                    self.cursor = int(events[-1].get("seq", self.cursor))
                cursor = self.cursor
            return 200, {
                "events": events,
                "cursor": cursor,
                "eventEpoch": 1,
                "dropped": 0,
            }
        return 405, self._error("method_not_allowed", path)


class ModelSerializationTests(unittest.TestCase):
    def test_primitives_use_v2_presets_and_wire_shapes(self):
        icon = Icon("lead", "\ue9ca")
        self.assertEqual(
            icon.to_dict(),
            {"slot": "lead", "primitive": "icon.lead", "props": {"glyph": "\ue9ca"}},
        )

        slider = Slider("main", "Fan", 20, 100, 5, 40, unit="%")
        self.assertEqual(
            slider.to_dict(),
            {
                "slot": "main",
                "primitive": "slider.main",
                "props": {
                    "label": "Fan",
                    "min": 20,
                    "max": 100,
                    "step": 5,
                    "value": 40,
                    "unit": "%",
                },
                "length": "fill",
            },
        )
        fixed = Slider("main", "Fan", 0, 100, 1, 12.5, length=240)
        wire = fixed.to_dict()
        self.assertEqual(wire["length"], 240)
        self.assertNotIn("length", wire["props"])
        self.assertNotIn("enabled", wire["props"])
        self.assertEqual(wire["props"]["unit"], "")

        button = Button("boost", "\ue945")
        self.assertEqual(
            button.to_dict(),
            {
                "slot": "boost",
                "primitive": "button.icon",
                "props": {"glyph": "\ue945", "label": ""},
            },
        )
        self.assertTrue(button.enabled)
        labelled = Button("boost", "\ue945", label="Boost")
        self.assertEqual(labelled.to_dict()["props"], {"glyph": "\ue945", "label": "Boost"})

        text = Text("detail", "2400 RPM")
        self.assertEqual(
            text.to_dict(),
            {"slot": "detail", "primitive": "text.detail", "props": {"text": "2400 RPM"}},
        )

    def test_fixed_flex_and_generic_rows(self):
        slider = Slider("duty", "Fan", 20, 100, 5, 40, unit="%")
        icon = Icon("fan-icon", "\ue9ca")
        detail = Text("fan-detail", "2400 RPM")
        row = Row.fixed("fan", slider, icon=icon, detail=detail)
        self.assertEqual(row.to_dict()["template"], "inline-slider")
        self.assertEqual(
            [(i["slot"], i["primitive"]) for i in row.to_dict()["items"]],
            [("lead", "icon.lead"), ("main", "slider.main"), ("detail", "text.detail")],
        )
        # Fixed slots are canonical on the wire without mutating caller models.
        self.assertEqual(row.items[1].slot, "main")
        self.assertEqual(slider.slot, "duty")
        self.assertEqual(icon.slot, "fan-icon")
        self.assertEqual(detail.slot, "fan-detail")
        self.assertEqual(row.to_dict()["items"][1], slider.to_dict() | {"slot": "main"})

        minimal = Row.fixed("fan-min", Slider("main", "Fan", 0, 10, 1, 3))
        self.assertEqual([i["slot"] for i in minimal.to_dict()["items"]], ["main"])
        self.assertEqual(minimal.to_dict()["template"], "inline-slider")

        flex = Row.flex(
            "fan-flex",
            [
                Icon("lead", "\ue9ca"),
                Slider("main", "Fan", 0, 100, 1, 40, length=180),
                Button("boost", "\ue945", "Boost"),
                Text("detail", "40%"),
            ],
        )
        flex_dict = flex.to_dict()
        self.assertEqual(flex_dict["id"], "fan-flex")
        self.assertEqual(flex_dict["template"], "flex-left")
        self.assertEqual(
            [i["slot"] for i in flex_dict["items"]],
            ["lead", "main", "boost", "detail"],
        )
        self.assertEqual(flex_dict["items"][1]["length"], 180)

        generic = Row(
            "fan-generic",
            template="inline-slider",
            items=[Icon("lead", "\ue9ca"), Slider("main", "Fan", 0, 10, 1, 1)],
        )
        self.assertEqual(generic.to_dict()["template"], "inline-slider")
        self.assertEqual(generic.to_dict()["items"][0]["slot"], "lead")

    def test_tiles_are_closed_by_kind(self):
        action = Tile("power", "action", "\ue7e8", "Power")
        self.assertEqual(
            action.to_dict(),
            {
                "id": "power",
                "kind": "action",
                "glyph": "\ue7e8",
                "title": "Power",
            },
        )
        self.assertNotIn("active", action.to_dict())
        toggle = Tile("lights", "toggle", "\ue793", "Lights", active=True)
        self.assertEqual(toggle.to_dict()["active"], True)
        split = Tile("fan", "toggle-split", "\ue9ca", "Fan", active=False)
        self.assertEqual(split.to_dict()["active"], False)

        bad = [
            lambda: Tile("x", "action", "g", "T", active=False),
            lambda: Tile("x", "toggle", "g", "T"),
            lambda: Tile("x", "toggle", "g", "T", active=1),
            lambda: Tile("x", "toggle-split", "g", "T", active=None),
            lambda: Tile("x", "slider", "g", "T"),
            lambda: Tile("", "action", "g", "T"),
        ]
        for make in bad:
            with self.subTest(make=make):
                with self.assertRaises((TypeError, ValueError)):
                    make()

    def test_model_validation(self):
        slider_base = dict(slot="main", label="Fan", min=0, max=100, step=1, value=5)
        for change in (
            {"min": 100, "max": 100},
            {"step": 0},
            {"value": float("nan")},
            {"value": True},
            {"length": "auto"},
            {"length": 0},
            {"length": True},
            {"slot": ""},
        ):
            args = dict(slider_base)
            args.update(change)
            with self.subTest(change=change):
                with self.assertRaises((TypeError, ValueError)):
                    Slider(**args)

        with self.assertRaises(ValueError):
            Row("r", "inline-slider", [])
        with self.assertRaises(TypeError):
            Row("r", "flex-left", [{"slot": "main"}])
        with self.assertRaises(ValueError):
            Row("r", "flex-left", [Text("a", "x"), Text("a", "y")])
        with self.assertRaises(TypeError):
            Row.fixed("r", Button("main", "g"))
        with self.assertRaises(TypeError):
            Row.fixed("r", Slider("main", "F", 0, 1, 1, 0), icon=Button("lead", "g"))


class FakeHubCase(unittest.TestCase):
    ttl = 1.2

    def setUp(self):
        self.fake = FakeHub(ttl=self.ttl)
        self._providers = []
        self._tempdir = tempfile.TemporaryDirectory(prefix="wcb-v2-sdk-")

    def tearDown(self):
        for p in reversed(self._providers):
            try:
                p.close()
            except Exception:
                pass
        self.fake.close()
        self._tempdir.cleanup()

    def make_hub(self, ttl=None):
        return Hub(
            self.fake.url,
            self.fake.TOKEN,
            self.fake.HUB_ID,
            self.fake.ttl if ttl is None else ttl,
        )

    def make_provider(self, provider_id="local.fan", title="Fan", order=7, instance="sdk-instance-1"):
        p = self.make_hub().provider(provider_id, title=title, order=order, instance=instance)
        self._providers.append(p)
        return p

    def write_discovery(self, name="hub.json", **overrides):
        data = {
            "api": 2,
            "proto": 2,
            "hubInstanceId": self.fake.HUB_ID,
            "url": self.fake.url,
            "port": self.fake.port,
            "token": self.fake.TOKEN,
            "pid": os.getpid(),
            "startedAt": "2026-12-26T00:00:00Z",
            "leaseTtlSec": self.fake.ttl,
            "schemaVersion": 2,
            "catalogVersion": "2026.12.26.2",
            "catalogHash": self.fake.CATALOG_HASH,
            "catalogAvailable": True,
        }
        data.update(overrides)
        path = os.path.join(self._tempdir.name, name)
        with open(path, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False)
        return path

    def publish_default(self, p, *, rows=None, tiles=None, wait_for_lease=1.0):
        if rows is None:
            rows = [Row.fixed("fan", Slider("main", "Fan", 0, 100, 1, 40))]
        return p.publish(rows=rows, tiles=tiles, wait_for_lease=wait_for_lease)

    def wait_until(self, predicate, timeout=2.5):
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            if predicate():
                return True
            time.sleep(0.01)
        return predicate()


class DiscoveryAndReadOnlyTests(FakeHubCase):
    def test_discover_reads_api2_file_and_health_without_auth(self):
        path = self.write_discovery()
        hub = Hub.discover(path)
        self.assertEqual(hub.url, self.fake.url)
        self.assertEqual(hub.token, self.fake.TOKEN)
        self.assertEqual(hub.hub_instance_id, self.fake.HUB_ID)
        self.assertEqual(hub.lease_ttl, self.fake.ttl)

        health_reqs = self.fake.requests_for("health")
        self.assertEqual(len(health_reqs), 1)
        self.assertEqual(health_reqs[0]["method"], "GET")
        self.assertNotIn("authorization", health_reqs[0]["headers"])
        self.assertEqual(hub.health()["api"], 2)

        catalog = hub.catalog()
        self.assertEqual(catalog, self.fake.catalog_payload)
        cat_reqs = self.fake.requests_for("catalog")
        self.assertEqual(len(cat_reqs), 1)
        self.assertEqual(cat_reqs[0]["method"], "GET")
        self.assertEqual(cat_reqs[0]["headers"]["authorization"], "Bearer " + self.fake.TOKEN)
        self.assertTrue(all(r["method"] == "GET" for r in self.fake.requests))

    def test_discover_env_override(self):
        path = self.write_discovery("env-hub.json")
        old = os.environ.get("WCB_V2_HUB_FILE")
        os.environ["WCB_V2_HUB_FILE"] = path
        try:
            hub = Hub.discover()
        finally:
            if old is None:
                os.environ.pop("WCB_V2_HUB_FILE", None)
            else:
                os.environ["WCB_V2_HUB_FILE"] = old
        self.assertEqual(hub.hub_instance_id, self.fake.HUB_ID)

    def test_discover_rejections(self):
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(os.path.join(self._tempdir.name, "missing.json"))
        self.assertEqual(cm.exception.code, "hub_not_found")

        before = len(self.fake.requests_for("health"))
        path = self.write_discovery("old.json", api=1)
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(path)
        self.assertEqual(cm.exception.code, "invalid_discovery")
        self.assertEqual(len(self.fake.requests_for("health")), before)

        path = self.write_discovery("remote.json", url="http://192.0.2.10:1234")
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(path)
        self.assertEqual(cm.exception.code, "invalid_discovery")

        path = self.write_discovery("badttl.json", leaseTtlSec=0)
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(path)
        self.assertEqual(cm.exception.code, "invalid_discovery")

        self.fake.queue("health", 200, {"ok": True, "name": "wincontrolbar-deck", "api": 1})
        path = self.write_discovery("api1.json")
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(path)
        self.assertEqual(cm.exception.code, "api_mismatch")

    def test_no_catalog_write_surface(self):
        self.assertEqual(
            {name for name in dir(Hub) if not name.startswith("_")},
            {"catalog", "discover", "health", "provider"},
        )
        hub = self.make_hub()
        provider = self.make_provider()
        forbidden = (
            "write_catalog",
            "upload_catalog",
            "publish_catalog",
            "reload_catalog",
            "set_catalog",
            "update_catalog",
            "delete_catalog",
            "catalog_write",
            "upload",
            "reload",
            "admin",
        )
        for obj in (hub, provider):
            for name in forbidden:
                with self.subTest(obj=type(obj).__name__, name=name):
                    self.assertFalse(hasattr(obj, name))
        self.assertFalse(hasattr(provider, "catalog"))

        self.assertEqual(hub.catalog(), self.fake.catalog_payload)
        records = list(self.fake.requests)
        self.assertEqual(len(records), 1)
        self.assertEqual((records[0]["method"], records[0]["path"]), ("GET", "/v2/catalog"))
        self.assertEqual(records[0]["headers"]["authorization"], "Bearer " + self.fake.TOKEN)

    def test_environment_proxy_is_bypassed(self):
        keys = ("HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY")
        old = {k: os.environ.get(k) for k in keys}
        try:
            for key in keys[:3]:
                os.environ[key] = "http://127.0.0.1:9"
            os.environ["NO_PROXY"] = ""
            hub = self.make_hub()
            self.assertEqual(hub.health()["api"], 2)
            self.assertEqual(hub.catalog()["schemaVersion"], 2)
        finally:
            for k, v in old.items():
                if v is None:
                    os.environ.pop(k, None)
                else:
                    os.environ[k] = v

    def test_catalog_unavailable_is_a_structured_hub_error(self):
        hub = self.make_hub()
        self.fake.queue(
            "catalog",
            503,
            {"error": {"code": "catalog_unavailable", "message": "catalog rejected"}},
        )
        with self.assertRaises(HubError) as cm:
            hub.catalog()
        self.assertEqual((cm.exception.status, cm.exception.code), (503, "catalog_unavailable"))

        # A missing catalog does not prevent discovery/health; publish/state would
        # surface the Hub's structured 503 when attempted.
        self.fake.queue(
            "health",
            200,
            {
                "ok": True,
                "name": "wincontrolbar-deck",
                "api": 2,
                "catalogAvailable": False,
                "schemaVersion": None,
                "catalogVersion": None,
                "catalogHash": None,
                "catalogError": {"code": "catalog_not_found", "path": "catalog.json"},
            },
        )
        found = Hub.discover(self.write_discovery("nocatalog.json"))
        self.assertEqual(found.hub_instance_id, self.fake.HUB_ID)


class PublishTests(FakeHubCase):
    def test_publish_wire_headers_and_already_claimed_retry(self):
        self.fake.queue(
            "publish",
            409,
            {"error": {"code": "already_claimed", "message": "busy", "retryAfterMs": 10}},
        )
        final = {
            "ok": True,
            "provider": "local.fan",
            "revision": 5,
            "layoutRevision": 5,
            "leaseEpoch": 3,
            "leaseTtlSec": 1.2,
            "stateRev": 0,
            "acceptedRows": ["fan", "fan-flex"],
            "acceptedTiles": ["power"],
        }
        self.fake.queue("publish", 201, final)
        p = self.make_provider(instance="sdk-instance-1")
        rows = [
            Row.fixed(
                "fan",
                Slider("main", "Fan", 20, 100, 5, 40, unit="%"),
                icon=Icon("lead", "\ue9ca"),
                detail=Text("detail", "2400 RPM"),
            ),
            Row.flex(
                "fan-flex",
                [
                    Slider("main", "Fan", 0, 100, 1, 30, length=180),
                    Button("boost", "\ue945", "Boost"),
                ],
            ),
        ]
        tiles = [Tile("power", "toggle", "\ue7e8", "Power", active=False)]
        res = p.publish(rows=rows, tiles=tiles, wait_for_lease=2.0)
        self.assertEqual(res, final)
        self.assertEqual(p.lease_epoch, 3)
        self.assertEqual(p.layout_revision, 5)
        self.assertEqual(p.state_rev, 0)
        self.assertIs(p.last_publish, res)

        reqs = self.fake.requests_for("publish")
        self.assertEqual(len(reqs), 2)
        expected_body = {
            "title": "Fan",
            "order": 7,
            "rows": [r.to_dict() for r in rows],
            "tiles": [t.to_dict() for t in tiles],
        }
        for req in reqs:
            self.assertEqual(req["method"], "POST")
            self.assertEqual(req["path"], "/v2/providers/local.fan/publish")
            self.assertEqual(req["headers"]["authorization"], "Bearer " + self.fake.TOKEN)
            self.assertEqual(req["headers"]["x-wcb-instance"], "sdk-instance-1")
            self.assertNotIn("x-wcb-epoch", req["headers"])
            self.assertEqual(req["headers"]["content-type"], "application/json")
            self.assertEqual(req["body"], expected_body)
            self.assertNotIn("instance", req["body"])

        self.assertTrue(self.fake.wait_for(lambda: len(self.fake.requests_for("heartbeat")) >= 1))
        hb = self.fake.requests_for("heartbeat")[0]
        self.assertEqual(hb["method"], "POST")
        self.assertEqual(hb["path"], "/v2/providers/local.fan/heartbeat")
        self.assertEqual(hb["headers"]["x-wcb-instance"], "sdk-instance-1")
        self.assertEqual(hb["headers"]["x-wcb-epoch"], "3")
        self.assertEqual(hb["body"], {})

        self.assertTrue(self.fake.wait_for(lambda: len(self.fake.requests_for("events")) >= 1))
        ev_req = self.fake.requests_for("events")[0]
        self.assertEqual(ev_req["method"], "GET")
        self.assertEqual(ev_req["headers"]["x-wcb-epoch"], "3")
        self.assertEqual(ev_req["headers"]["x-wcb-instance"], "sdk-instance-1")
        wait_s = float(ev_req["query"]["wait"][0])
        self.assertGreater(wait_s, 0.0)
        self.assertLessEqual(wait_s, 1.0)
        self.assertEqual(self.fake.requests_for("state"), [])

    def test_disabled_button_is_patched_after_publish_in_one_state_request(self):
        self.fake.queue(
            "publish",
            201,
            {
                "ok": True,
                "provider": "local.fan",
                "revision": 3,
                "layoutRevision": 3,
                "leaseEpoch": 1,
                "leaseTtlSec": 1.2,
                "stateRev": 0,
                "acceptedRows": ["fan-flex"],
                "acceptedTiles": [],
            },
        )
        self.fake.queue("state", 200, {"ok": True, "stateRev": 1, "layoutRev": 3})
        p = self.make_provider()
        row = Row.flex(
            "fan-flex",
            [
                Slider("main", "Fan", 0, 100, 1, 30),
                Button("boost", "\ue945", "Boost", enabled=False),
                Button("turbo", "\ue945", "Turbo", enabled=False),
            ],
        )
        res = p.publish(rows=[row], tiles=[], wait_for_lease=0.5)
        self.assertEqual(res["layoutRevision"], 3)
        # Manifest wire still never carries button enabled in props.
        pub = self.fake.requests_for("publish")[0]
        self.assertNotIn("enabled", json.dumps(pub["body"]["rows"], ensure_ascii=False))
        self.assertNotIn("enabled", pub["body"]["rows"][0]["items"][1]["props"])

        state_reqs = self.fake.requests_for("state")
        self.assertEqual(len(state_reqs), 1)
        self.assertEqual(
            state_reqs[0]["body"],
            {
                "layoutRev": 3,
                "stateRev": 1,
                "rows": {
                    "fan-flex": {
                        "boost": {"enabled": False},
                        "turbo": {"enabled": False},
                    }
                },
            },
        )
        self.assertEqual(state_reqs[0]["headers"]["x-wcb-instance"], "sdk-instance-1")
        self.assertEqual(state_reqs[0]["headers"]["x-wcb-epoch"], "1")
        self.assertEqual(p.state_rev, 1)
        self.assertEqual(p.total_patches, 1)

    def test_second_publish_sends_epoch_without_duplicating_threads(self):
        p = self.make_provider()
        first = self.publish_default(p)
        self.assertEqual(first["leaseEpoch"], 1)
        self.assertTrue(self.fake.wait_for(lambda: len(p._threads) >= 2))
        ids_before = [id(t) for t in p._threads]

        self.fake.queue(
            "publish",
            200,
            {
                "ok": True,
                "provider": "local.fan",
                "revision": 2,
                "layoutRevision": 2,
                "leaseEpoch": 1,
                "leaseTtlSec": 1.2,
                "stateRev": 0,
                "acceptedRows": ["fan"],
                "acceptedTiles": [],
            },
        )
        fixed = Row.fixed("fan", Slider("main", "Fan", 0, 100, 1, 60))
        p.publish(rows=[fixed], tiles=[], wait_for_lease=0.5)
        reqs = self.fake.requests_for("publish")
        self.assertEqual(len(reqs), 2)
        self.assertNotIn("x-wcb-epoch", reqs[0]["headers"])
        self.assertEqual(reqs[1]["headers"]["x-wcb-epoch"], "1")
        self.assertEqual(reqs[1]["body"]["rows"], [fixed.to_dict()])
        self.assertEqual(reqs[1]["body"]["tiles"], [])
        self.assertEqual(p.layout_revision, 2)
        self.assertEqual([id(t) for t in p._threads], ids_before)

    def test_publish_timeout_and_bad_manifest_types_do_not_start(self):
        self.fake.queue(
            "publish",
            409,
            {"error": {"code": "already_claimed", "retryAfterMs": 1}},
        )
        p = self.make_provider()
        with self.assertRaises(HubError) as cm:
            p.publish(rows=[], tiles=[], wait_for_lease=0.0)
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "already_claimed"))
        self.assertEqual(cm.exception.retry_after_ms, 1.0)
        self.assertEqual(p._threads, [])
        self.assertEqual(len(self.fake.requests_for("publish")), 1)

        q = self.make_provider(provider_id="local.bad", instance="sdk-instance-2")
        with self.assertRaises(TypeError):
            q.publish(rows=[{"id": "fan"}])
        with self.assertRaises(TypeError):
            q.publish(rows=Row.fixed("fan", Slider("main", "F", 0, 1, 1, 0)))
        with self.assertRaises(TypeError):
            q.publish(rows=[], tiles=[{"id": "power"}])
        self.assertEqual(len(self.fake.requests_for("publish")), 1)
        self.assertEqual(q._threads, [])


class StatePatchTests(FakeHubCase):
    def test_row_patch_conflict_retry_once_and_incrementing_revisions(self):
        self.fake.queue(
            "publish",
            201,
            {
                "ok": True,
                "provider": "local.fan",
                "revision": 4,
                "layoutRevision": 4,
                "leaseEpoch": 2,
                "leaseTtlSec": 1.2,
                "stateRev": 0,
                "acceptedRows": ["fan"],
                "acceptedTiles": [],
            },
        )
        p = self.make_provider(instance="sdk-instance-7")
        self.publish_default(p)

        self.fake.queue(
            "state",
            409,
            {
                "error": {
                    "code": "revision_conflict",
                    "message": "stale state",
                    "currentStateRev": 7,
                    "currentLayoutRevision": 4,
                }
            },
        )
        self.fake.queue(
            "state",
            200,
            {"ok": True, "stateRev": 8, "layoutRev": 4, "changed": ["rows.fan.main.value"], "snapshotSeq": 2},
        )
        res = p.patch("fan", "main", value=55, enabled=True)
        self.assertEqual(res["stateRev"], 8)
        self.assertEqual(p.state_rev, 8)
        self.assertEqual(p.total_patches, 1)

        reqs = self.fake.requests_for("state")
        self.assertEqual(len(reqs), 2)
        expected_first = {
            "layoutRev": 4,
            "stateRev": 1,
            "rows": {"fan": {"main": {"value": 55, "enabled": True}}},
        }
        expected_second = dict(expected_first, stateRev=8)
        for req, expected in zip(reqs, (expected_first, expected_second)):
            self.assertEqual(req["method"], "POST")
            self.assertEqual(req["path"], "/v2/providers/local.fan/state")
            self.assertEqual(req["headers"]["x-wcb-instance"], "sdk-instance-7")
            self.assertEqual(req["headers"]["x-wcb-epoch"], "2")
            self.assertEqual(req["headers"]["authorization"], "Bearer " + self.fake.TOKEN)
            self.assertEqual(req["headers"]["content-type"], "application/json")
            self.assertEqual(req["body"], expected)
            self.assertNotIn("tiles", req["body"])
            self.assertNotIn("layout_revision", req["body"])

        self.fake.queue("state", 200, {"ok": True, "stateRev": 9, "layoutRev": 4})
        p.patch("fan", "main", value=60)
        third = self.fake.requests_for("state")[2]
        self.assertEqual(
            third["body"], {"layoutRev": 4, "stateRev": 9, "rows": {"fan": {"main": {"value": 60}}}}
        )
        self.assertEqual(p.state_rev, 9)
        self.assertEqual(p.total_patches, 2)

    def test_revision_conflict_retries_only_once_and_reuses_updated_revision(self):
        p = self.make_provider()
        self.publish_default(p)
        self.fake.queue(
            "state",
            409,
            {"error": {"code": "stale_revision", "currentStateRev": 4, "currentLayoutRevision": 1}},
        )
        self.fake.queue(
            "state",
            200,
            {"ok": True, "stateRev": 5, "layoutRev": 1},
        )
        p.patch("fan", "main", value=45)
        reqs = self.fake.requests_for("state")
        self.assertEqual([r["body"]["stateRev"] for r in reqs], [1, 5])
        self.assertEqual(p.state_rev, 5)

        self.fake.queue(
            "state",
            409,
            {"error": {"code": "revision_conflict", "currentStateRev": 20, "currentLayoutRevision": 1}},
        )
        self.fake.queue(
            "state",
            409,
            {"error": {"code": "revision_conflict", "currentStateRev": 21, "currentLayoutRevision": 1}},
        )
        before = len(self.fake.requests_for("state"))
        with self.assertRaises(HubError) as cm:
            p.patch("fan", "main", value=50)
        self.assertEqual(cm.exception.code, "revision_conflict")
        self.assertEqual(cm.exception.current_state_rev, 21)
        self.assertEqual(cm.exception.current_layout_revision, 1)
        self.assertEqual(len(self.fake.requests_for("state")) - before, 2)
        self.assertEqual(p.state_rev, 21)
        self.assertEqual(p.total_patches, 1)

        self.fake.queue("state", 200, {"ok": True, "stateRev": 22, "layoutRev": 1})
        p.patch("fan", "main", value=55)
        self.assertEqual(self.fake.requests_for("state")[-1]["body"]["stateRev"], 22)
        self.assertEqual(p.state_rev, 22)

    def test_tile_patch_uses_tiles_key_and_conflict_retry(self):
        p = self.make_provider()
        self.publish_default(p, tiles=[Tile("power", "toggle", "\ue7e8", "Power", active=False)])
        self.fake.queue(
            "state",
            409,
            {"error": {"code": "revision_conflict", "currentStateRev": 2, "currentLayoutRevision": 1}},
        )
        self.fake.queue(
            "state",
            200,
            {"ok": True, "stateRev": 3, "layoutRev": 1, "changed": ["tiles.power.active"]},
        )
        p.patch_tile("power", active=True)
        reqs = self.fake.requests_for("state")
        self.assertEqual(len(reqs), 2)
        self.assertEqual(
            reqs[0]["body"],
            {"layoutRev": 1, "stateRev": 1, "tiles": {"power": {"active": True}}},
        )
        self.assertEqual(reqs[1]["body"]["stateRev"], 3)
        self.assertNotIn("rows", reqs[0]["body"])
        self.assertEqual(p.state_rev, 3)

        self.fake.queue("state", 200, {"ok": True, "stateRev": 4, "layoutRev": 1})
        p.patch_tile("power", active=False)
        self.assertEqual(
            self.fake.requests_for("state")[-1]["body"],
            {"layoutRev": 1, "stateRev": 4, "tiles": {"power": {"active": False}}},
        )

    def test_rate_limit_retry_keeps_same_body_and_patch_validation(self):
        p = self.make_provider()
        with self.assertRaises(RuntimeError):
            p.patch("fan", "main", value=1)
        self.assertEqual(self.fake.requests_for("state"), [])

        self.publish_default(p)
        with self.assertRaises(ValueError):
            p.patch("fan", "main")
        with self.assertRaises(ValueError):
            p.patch("", "main", value=1)
        with self.assertRaises(ValueError):
            p.patch_tile("power")

        self.fake.queue(
            "state",
            429,
            {"error": {"code": "rate_limited", "retryAfterMs": 10}},
        )
        self.fake.queue("state", 200, {"ok": True, "stateRev": 1, "layoutRev": 1})
        p.patch("fan", "main", value=41)
        reqs = self.fake.requests_for("state")
        self.assertEqual(len(reqs), 2)
        self.assertEqual(reqs[0]["body"], reqs[1]["body"])
        self.assertEqual(reqs[0]["body"]["stateRev"], 1)
        self.assertEqual(p.state_rev, 1)
        self.assertEqual(p.total_patches, 1)


class EventAndLifecycleTests(FakeHubCase):
    def test_events_are_dispatched_one_by_one_without_value_fabrication(self):
        p = self.make_provider()
        seen = []
        errors = []
        got_all = threading.Event()
        events = [
            {"seq": 1, "provider": "local.fan", "row": "fan", "slot": "main", "type": "change", "value": 45, "ts": 1.5},
            {"seq": 2, "provider": "local.fan", "row": "fan", "slot": "main", "type": "commit", "value": 60, "ts": 1.6},
            {"seq": 3, "provider": "local.fan", "row": "fan", "slot": "boost", "type": "click", "ts": 1.7},
            {"seq": 4, "provider": "local.fan", "row": "fan", "slot": "boost", "type": "click", "ts": 1.8},
            {"seq": 5, "provider": "local.fan", "tile": "power", "slot": "click", "type": "click", "ts": 1.9},
            {"seq": 6, "provider": "local.fan", "tile": "fan", "slot": "more", "type": "more", "ts": 2.0},
        ]
        for ev in events:
            self.fake.enqueue_event(ev)

        def callback(ev):
            seen.append(ev)
            if ev.seq == 1:
                raise RuntimeError("isolated callback failure")
            if len(seen) == len(events):
                got_all.set()

        p.on_event(callback)
        self.publish_default(p)
        self.assertTrue(got_all.wait(2.5), f"only got {len(seen)} events")
        self.assertEqual([e.seq for e in seen], [1, 2, 3, 4, 5, 6])
        self.assertEqual([e.type for e in seen], ["change", "commit", "click", "click", "click", "more"])
        self.assertEqual([e.value for e in seen], [45, 60, None, None, None, None])
        self.assertIsInstance(seen[0], Event)
        self.assertEqual((seen[0].provider, seen[0].row, seen[0].item, seen[0].slot), ("local.fan", "fan", "main", "main"))
        self.assertEqual(seen[0].ts, 1.5)
        self.assertIsNone(seen[0].tile)
        # Two separate clicks on one slot are each delivered, never coalesced.
        clicks = [e for e in seen if e.type == "click" and e.row == "fan"]
        self.assertEqual([e.seq for e in clicks], [3, 4])
        self.assertTrue(all(e.value is None for e in clicks))
        # Tile events have no row; tile id and slot survive parsing.
        self.assertEqual((seen[4].row, seen[4].tile, seen[4].item, seen[4].type), (None, "power", "click", "click"))
        self.assertEqual((seen[5].row, seen[5].tile, seen[5].item, seen[5].type), (None, "fan", "more", "more"))
        self.assertIsNone(p.lost_error)

        reqs = self.fake.requests_for("events")
        self.assertTrue(reqs)
        for req in reqs:
            self.assertEqual(req["method"], "GET")
            self.assertEqual(req["headers"]["x-wcb-instance"], "sdk-instance-1")
            self.assertEqual(req["headers"]["x-wcb-epoch"], "1")
            wait_s = float(req["query"]["wait"][0])
            self.assertGreater(wait_s, 0.0)
            self.assertLessEqual(wait_s, 1.0)

    def test_superseded_marks_lost_stops_threads_and_raises_on_patch(self):
        self.fake.queue(
            "heartbeat",
            409,
            {"error": {"code": "superseded", "message": "new epoch", "leaseEpoch": 4}},
        )
        p = self.make_provider()
        self.publish_default(p)
        self.assertTrue(self.wait_until(lambda: p.lost_error is not None))
        self.assertEqual(p.lost_error.status, 409)
        self.assertEqual(p.lost_error.code, "superseded")
        self.assertTrue(self.fake.wait_for(lambda: not any(t.is_alive() for t in p._threads), timeout=2.0))
        before = len(self.fake.requests_for("state"))
        with self.assertRaises(HubError) as cm:
            p.patch("fan", "main", value=50)
        self.assertEqual(cm.exception.code, "superseded")
        self.assertEqual(len(self.fake.requests_for("state")), before)
        hb_count = len(self.fake.requests_for("heartbeat"))
        time.sleep(0.35)
        self.assertEqual(len(self.fake.requests_for("heartbeat")), hb_count)

    def test_retire_is_idempotent_and_stops_background_work(self):
        p = self.make_provider()
        self.publish_default(p)
        res = p.retire()
        self.assertEqual(res, {"ok": True, "provider": "local.fan", "retired": True})
        self.assertTrue(p.retired)
        reqs = self.fake.requests_for("retire")
        self.assertEqual(len(reqs), 1)
        self.assertEqual(reqs[0]["method"], "POST")
        self.assertEqual(reqs[0]["path"], "/v2/providers/local.fan/retire")
        self.assertEqual(reqs[0]["headers"]["x-wcb-instance"], "sdk-instance-1")
        self.assertEqual(reqs[0]["headers"]["x-wcb-epoch"], "1")
        self.assertEqual(reqs[0]["body"], {})

        again = p.retire()
        self.assertEqual(again, res)
        self.assertEqual(len(self.fake.requests_for("retire")), 1)
        with self.assertRaises(RuntimeError):
            p.patch("fan", "main", value=42)
        self.assertTrue(self.fake.wait_for(lambda: not any(t.is_alive() for t in p._threads), timeout=2.0))
        p.close()
        p.close()
        with self.assertRaises(RuntimeError):
            p.retire()
        self.assertEqual(len(self.fake.requests_for("retire")), 1)

    def test_context_manager_close_is_idempotent_and_not_implicit_retire(self):
        p = self.make_provider(provider_id="local.ctx", instance="sdk-instance-ctx")
        with p as entered:
            self.assertIs(entered, p)
            self.publish_default(p)
        self.assertTrue(p._closed)
        p.close()
        with self.assertRaises(RuntimeError):
            p.patch("fan", "main", value=42)
        with self.assertRaises(RuntimeError):
            p.retire()
        self.assertEqual(self.fake.requests_for("retire"), [])

    def test_close_from_event_callback_is_rejected_without_deadlock(self):
        p = self.make_provider()
        errors = []
        done = threading.Event()

        def callback(ev):
            try:
                p.close()
            except Exception as e:
                errors.append(e)
            finally:
                done.set()

        p.on_event(callback)
        self.publish_default(p)
        self.fake.enqueue_event(
            {"seq": 1, "provider": "local.fan", "row": "fan", "slot": "boost", "type": "click", "ts": 1.0}
        )
        self.assertTrue(done.wait(2.5))
        self.assertEqual(len(errors), 1)
        self.assertIsInstance(errors[0], RuntimeError)
        p.close()
        self.assertTrue(p._closed)


if __name__ == "__main__":
    unittest.main(verbosity=2)
