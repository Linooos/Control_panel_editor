"""Real-Hub integration tests for the stdlib-only ``wcb.v4`` Provider SDK.

Run from the repository root:
    python -m unittest tests.test_v4_sdk -v
"""
from __future__ import annotations

import copy
import http.client
import json
import os
import shutil
import socket
import sys
import tempfile
import threading
import time
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from unittest import mock
from urllib.parse import urlsplit

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path[:0] = [
    os.path.join(ROOT, "src"),
    os.path.join(ROOT, "src", "sdk"),
    os.path.join(ROOT, "tests"),
]

from deckhub2 import Hub as HubProcess  # noqa: E402
import deckhub2.control_v4_runtime as v4_runtime  # noqa: E402
import v2_fixtures as fx  # noqa: E402
import wcb.v4 as wcb4  # noqa: E402
import wcb.v4.transport as v4_transport  # noqa: E402
from wcb.v4 import (  # noqa: E402
    ConflictError,
    DiscoveryError,
    Hub,
    InvalidResponseError,
    ProviderError,
    QueueFullError,
    RateLimitError,
    RevisionConflictError,
    TransportError,
)


# --------------------------------------------------------------------------- events
def toggle_event(group_id, item_id, op_id, value):
    return {
        "schemaVersion": 4, "type": "toggle", "groupId": group_id,
        "itemId": item_id, "opId": op_id, "value": value,
    }


def click_event(group_id, item_id, op_id):
    return {
        "schemaVersion": 4, "type": "click", "groupId": group_id,
        "itemId": item_id, "opId": op_id,
    }


def change_event(group_id, item_id, gesture_id, value):
    return {
        "schemaVersion": 4, "type": "change", "groupId": group_id,
        "itemId": item_id, "gestureId": gesture_id, "value": value,
    }


def commit_event(group_id, item_id, gesture_id, value, op_id):
    return {
        "schemaVersion": 4, "type": "commit", "groupId": group_id,
        "itemId": item_id, "gestureId": gesture_id, "value": value, "opId": op_id,
    }


def find_item(snapshot, group_id, item_id):
    for prov in snapshot["providers"]:
        for group in prov["groups"]:
            if group["id"] == group_id:
                for item in group["items"]:
                    if item["id"] == item_id:
                        return item
    raise AssertionError(f"item {item_id!r} in group {group_id!r} not found")


def slider_group(group_id="fan", rev=1, value=40):
    return wcb4.group(
        group_id,
        title="Slider " + group_id,
        template="v4.slider_row",
        items=[
            wcb4.slider_item(
                "duty", min=0, max=100, step=5, value=value, unit="%",
                state_rev=rev, automationName="Fan duty",
            )
        ],
    )


def state_group(group_id="fan", slider_rev=1, state_rev=1, value=40, checked=False):
    return wcb4.group(
        group_id,
        title="State " + group_id,
        template="v4.slider_with_state",
        items=[
            wcb4.slider_item(
                "duty", min=0, max=100, step=5, value=value, unit="%",
                state_rev=slider_rev, automationName="Fan duty",
            ),
            wcb4.state_button_item(
                "wifi", label="WiFi", checked=checked, state_rev=state_rev,
                automationName="WiFi",
            ),
        ],
    )


def button_group(group_id="btn"):
    return wcb4.group(
        group_id,
        title="Buttons",
        template="v4.action_tile",
        items=[wcb4.button_item("action", label="Reset", state_rev=1)],
    )


# --------------------------------------------------------------------------- fakes
class _FakeHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):
        return

    def _send(self, status, body, content_type="application/json", headers=None):
        if isinstance(body, str):
            body = body.encode("utf-8")
        self.send_response(status)
        if content_type:
            self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        for key, value in (headers or {}).items():
            self.send_header(key, value)
        self.end_headers()
        try:
            self.wfile.write(body)
        except (BrokenPipeError, ConnectionResetError, OSError):
            pass
        self.close_connection = True

    def _handle(self, method):
        fixture = self.server.fixture
        parts = urlsplit(self.path)
        path = parts.path
        fixture.hits[path] = fixture.hits.get(path, 0) + 1
        try:
            length = int(self.headers.get("Content-Length", "0") or "0")
        except ValueError:
            length = 0
        body = self.rfile.read(length) if length > 0 else b""
        if path == "/v4/redirect":
            self._send(302, b"", headers={"Location": "/v4/ok"})
            return
        if path == "/v4/ok":
            self._send(200, '{"ok":true}')
            return
        if path == "/v4/dup":
            self._send(200, b'{"ok":true,"ok":false}')
            return
        if path == "/v4/nan":
            self._send(200, b'{"x":NaN}')
            return
        if path == "/v4/inf":
            self._send(200, b'{"x":1e400}')
            return
        if path == "/v4/deep":
            self._send(200, b"[" * 20 + b"0" + b"]" * 20)
            return
        if path == "/v4/badutf8":
            self._send(200, b"\xff\xfe")
            return
        if path == "/v4/array":
            self._send(200, b"[]")
            return
        if path == "/v4/empty":
            self._send(200, b"")
            return
        if path == "/v4/large":
            self._send(200, json.dumps({"padding": "x" * 200}))
            return
        if path == "/v4/slow":
            time.sleep(0.3)
            self._send(200, '{"ok":true}')
            return
        if path == "/v4/hangup":
            self.close_connection = True
            return
        if path == "/v4/html502":
            self._send(502, b"<html>bad gateway</html>", content_type="text/html")
            return
        if path == "/v4/rate":
            self._send(
                429,
                json.dumps({"error": {
                    "code": "rate_limited", "message": "slow down",
                    "retryAfterMs": 250,
                }}),
                headers={"Retry-After": "1"},
            )
            return
        if path == "/v4/echo":
            payload = {
                "method": method,
                "target": self.path,
                "headers": {k.lower(): v for k, v in self.headers.items()},
                "raw": body.decode("utf-8", "replace"),
            }
            self._send(200, json.dumps(payload, ensure_ascii=False).encode("utf-8"))
            return
        self._send(404, '{"error":{"code":"not_found","message":"fake route"}}')

    def do_GET(self):
        self._handle("GET")

    def do_POST(self):
        self._handle("POST")


class FakeResponseHub:
    def __init__(self):
        self.hits: dict[str, int] = {}
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), _FakeHandler)
        self.httpd.daemon_threads = True
        self.httpd.fixture = self
        self.port = int(self.httpd.server_address[1])
        self.url = f"http://127.0.0.1:{self.port}"
        self.thread = threading.Thread(
            target=self.httpd.serve_forever, name="fake-v4-sdk", daemon=True
        )
        self.thread.start()

    def close(self):
        self.httpd.shutdown()
        self.httpd.server_close()
        self.thread.join(timeout=2.0)

    def count(self, path):
        return self.hits.get(path, 0)


# --------------------------------------------------------------------------- real Hub
class V4SdkHubTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.mkdtemp(prefix="wcb2-v4-sdk-")
        cls.state_dir = os.path.join(cls.tmp, "state")
        cls.catalog_path, _ = fx.write_catalog(os.path.join(cls.tmp, "catalog"))
        cls.hub_proc = HubProcess(
            cls.state_dir,
            catalog_file=cls.catalog_path,
            lease_ttl=1.0,
            no_bridge=True,
            log_to_file=False,
        )
        cls.hub_proc.start()
        cls.hub_file = os.path.join(cls.state_dir, "hub.json")
        with open(cls.hub_file, "r", encoding="utf-8") as fh:
            cls.discovery = json.load(fh)
        cls.base_url = cls.discovery["url"]
        cls.token = cls.discovery["token"]
        cls.hub = Hub(cls.base_url, cls.token, timeout=4.0)
        cls._provider_counter = 0

    @classmethod
    def tearDownClass(cls):
        try:
            if getattr(cls, "hub_proc", None) is not None:
                cls.hub_proc.stop()
        finally:
            shutil.rmtree(getattr(cls, "tmp", ""), ignore_errors=True)

    def new_provider(self, title="SDK Provider", order=None, register=True):
        type(self)._provider_counter += 1
        pid = f"sdk{type(self)._provider_counter}"
        provider = self.hub.provider(pid, title=title, order=order)
        if register:
            provider.register()
        return provider

    def raw_request(self, method, path, body=None, raw=None, token=None):
        conn = http.client.HTTPConnection("127.0.0.1", self.hub_proc.port, timeout=5.0)
        headers = {
            "Accept": "application/json",
            "Authorization": "Bearer " + (self.token if token is None else token),
        }
        data = raw
        if data is None and body is not None:
            data = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
        if data is not None:
            headers["Content-Type"] = "application/json"
            headers["Content-Length"] = str(len(data))
        try:
            conn.request(method, path, body=data, headers=headers)
            resp = conn.getresponse()
            raw_resp = resp.read()
            status = int(resp.status)
        finally:
            conn.close()
        parsed = None
        if raw_resp:
            try:
                parsed = json.loads(raw_resp.decode("utf-8"))
            except Exception:
                parsed = None
        return status, parsed

    def post_event(self, provider_id, event):
        return self.raw_request("POST", f"/v4/providers/{provider_id}/events", body=event)

    # ------------------------------------------------------------------ discovery / connection
    def test_01_discover_catalog_explicit_connect_and_proxy_bypass(self):
        self.assertEqual(self.discovery["api"], 2)
        self.assertIn("token", self.discovery)
        self.assertIn("hubInstanceId", self.discovery)

        with mock.patch.dict(os.environ, {"WCB_V4_HUB_FILE": self.hub_file}, clear=False):
            self.assertEqual(wcb4.default_hub_file(), self.hub_file)
            discovered = wcb4.discover()
        self.assertEqual(discovered.base_url, self.base_url)
        self.assertEqual(discovered.hub_instance_id, self.discovery["hubInstanceId"])
        self.assertNotIn(self.token, repr(discovered))
        catalog = discovered.catalog()
        self.assertEqual(set(catalog), {"schemaVersion", "catalogVersion", "primitives", "templates"})
        self.assertEqual(catalog["schemaVersion"], 4)
        self.assertIn("v4.slider_with_state", catalog["templates"])
        self.assertIn("v4.slider_row", catalog["templates"])
        self.assertEqual(catalog["primitives"]["v4.slider"]["kernel"], "slider")

        verified = Hub.discover(self.hub_file, verify=True, timeout=4.0)
        snap = verified.snapshot()
        self.assertEqual(set(snap), {"schemaVersion", "seq", "providers", "truncated"})
        self.assertEqual(snap["schemaVersion"], 4)

        # Proxy environment variables must not affect the direct loopback transport.
        proxy_env = {
            "HTTP_PROXY": "http://127.0.0.1:9",
            "http_proxy": "http://127.0.0.1:9",
            "HTTPS_PROXY": "http://127.0.0.1:9",
            "ALL_PROXY": "http://127.0.0.1:9",
        }
        with mock.patch.dict(os.environ, proxy_env, clear=False):
            explicit = Hub(self.base_url, self.token, timeout=4.0)
            self.assertEqual(explicit.snapshot()["schemaVersion"], 4)

        with mock.patch.dict(
            os.environ,
            {"WCB_V4_HUB_FILE": "", "WCB_V2_HUB_FILE": self.hub_file},
            clear=False,
        ):
            self.assertEqual(wcb4.default_hub_file(), self.hub_file)

    def test_02_discovery_validation_errors(self):
        missing = os.path.join(self.tmp, "does-not-exist.json")
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(missing)
        self.assertEqual((cm.exception.status, cm.exception.code), (0, "hub_not_found"))
        self.assertIsNone(cm.exception.path)
        self.assertTrue(cm.exception.message)

        bad_dir = os.path.join(self.tmp, "bad-discovery")
        os.makedirs(bad_dir, exist_ok=True)
        base = {
            "api": 2,
            "url": self.base_url,
            "token": self.token,
            "hubInstanceId": self.discovery["hubInstanceId"],
        }
        cases = []
        for label, mutator in [
            ("api_1", lambda d: d.update(api=1)),
            ("api_bool", lambda d: d.update(api=True)),
            ("bad_url", lambda d: d.update(url="http://192.168.1.20:1234")),
            ("https_url", lambda d: d.update(url=self.base_url.replace("http://", "https://"))),
            ("no_token", lambda d: d.pop("token")),
            ("empty_token", lambda d: d.update(token="")),
            ("no_instance", lambda d: d.pop("hubInstanceId")),
            ("bad_port", lambda d: d.update(port=self.hub_proc.port + 1)),
            ("not_object", None),
        ]:
            if mutator is None:
                raw = b"[]"
            else:
                doc = copy.deepcopy(base)
                mutator(doc)
                raw = json.dumps(doc).encode("utf-8")
            cases.append((label, raw))
        cases.append(("duplicate_key", b'{"api":2,"api":2,"url":"http://127.0.0.1:1"}'))
        for label, raw in cases:
            with self.subTest(case=label):
                path = os.path.join(bad_dir, label + ".json")
                with open(path, "wb") as fh:
                    fh.write(raw)
                with self.assertRaises(DiscoveryError) as cm:
                    Hub.discover(path)
                self.assertEqual(cm.exception.code, "invalid_discovery")
                self.assertEqual(cm.exception.status, 0)
                self.assertIsNone(cm.exception.path)

        # Closing a freshly bound port gives a deterministic unreachable target.
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        sock.bind(("127.0.0.1", 0))
        dead_port = sock.getsockname()[1]
        sock.close()
        dead_file = os.path.join(bad_dir, "dead.json")
        with open(dead_file, "w", encoding="utf-8") as fh:
            json.dump({
                "api": 2, "url": f"http://127.0.0.1:{dead_port}",
                "token": "tok", "hubInstanceId": "a" * 32, "port": dead_port,
            }, fh)
        unverified = Hub.discover(dead_file, timeout=0.2)
        self.assertEqual(unverified.base_url, f"http://127.0.0.1:{dead_port}")
        with self.assertRaises(DiscoveryError) as cm:
            Hub.discover(dead_file, timeout=0.2, verify=True)
        self.assertEqual(cm.exception.code, "hub_unreachable")

    def test_03_connection_and_argument_validation(self):
        bad_urls = [
            "",
            "127.0.0.1:1234",
            "https://127.0.0.1:1234",
            "http://localhost:1234",
            "http://192.168.1.2:1234",
            "http://127.0.0.1",
            "http://127.0.0.1:0",
            "http://127.0.0.1:70000",
            "http://user:pass@127.0.0.1:1234",
            "http://127.0.0.1:1234/v4",
            "http://127.0.0.1:1234/?x=1",
            "http://127.0.0.1:1234/#frag",
        ]
        for url in bad_urls:
            with self.subTest(url=url):
                with self.assertRaises(ValueError):
                    Hub(url, "tok")
        for token in ("", " with-space", "line\nbreak", "tok\x00"):
            with self.subTest(token=token):
                with self.assertRaises(ValueError):
                    Hub(self.base_url, token)
        for timeout in (0, -1, True, float("nan"), float("inf"), "5"):
            with self.subTest(timeout=timeout):
                with self.assertRaises(ValueError):
                    Hub(self.base_url, "tok", timeout=timeout)

        hub = Hub(self.base_url + "/", "tok_ABC-123", timeout=4.0)
        self.assertEqual(hub.base_url, self.base_url)
        for bad_pid in ("", "Bad", "-bad", "a" * 49, "bad/id", 123, None):
            with self.subTest(provider_id=bad_pid):
                with self.assertRaises(ValueError):
                    hub.provider(bad_pid)
        provider = hub.provider("valid.id", title="x")
        with self.assertRaises(TypeError):
            provider.publish_group("{}")
        with self.assertRaises(TypeError):
            provider.publish_group(None)
        with self.assertRaises(TypeError):
            provider.patch_item("fan", ["not", "an", "item"])
        with self.assertRaises(ValueError):
            provider.patch_item("Bad", {})
        with self.assertRaises(ValueError):
            provider.poll_events(after=True)
        with self.assertRaises(ValueError):
            provider.poll_events(after=-1)
        with self.assertRaises(ValueError):
            provider.drain(max_rounds=0)
        with self.assertRaises(ValueError):
            provider.online(1)
        with self.assertRaises(ValueError):
            hub.request("GET", "http://127.0.0.1/v4/snapshot")
        with self.assertRaises(ValueError):
            hub.request("GET", "/v2/health")
        with self.assertRaises(ValueError):
            hub.request("BAD METHOD", "/v4/snapshot")

    # ------------------------------------------------------------------ register / publish
    def test_04_register_publish_dict_bytes_helpers_and_snapshot(self):
        provider = self.new_provider(title="SDK Fan", order=7, register=False)
        self.assertFalse(provider.registered)
        created = provider.register()
        self.assertEqual(
            (created["ok"], created["created"], created["provider"], created["title"],
             created["order"], created["online"]),
            (True, True, provider.id, "SDK Fan", 7, True),
        )
        self.assertTrue(provider.registered)
        self.assertEqual(provider.online_state, True)

        updated = provider.register(title="SDK Fan 2")
        self.assertFalse(updated["created"])
        self.assertEqual((updated["title"], updated["order"]), ("SDK Fan 2", 7))
        updated2 = provider.register(order=9)
        self.assertEqual((updated2["title"], updated2["order"]), ("SDK Fan 2", 9))

        snap = provider.snapshot()
        self.assertEqual(len(snap["providers"]), 1)
        prov = snap["providers"][0]
        self.assertEqual(set(prov), {"id", "title", "order", "online", "groups"})
        self.assertEqual((prov["id"], prov["title"], prov["order"], prov["online"]),
                         (provider.id, "SDK Fan 2", 9, True))
        self.assertEqual(prov["groups"], [])

        group = state_group("fan")
        group["title"] = "风扇控制"
        published = provider.publish_group(group)
        self.assertEqual((published["ok"], published["result"], published["noop"],
                          published["groupId"], published["template"]),
                         (True, "created", False, "fan", "v4.slider_with_state"))
        self.assertEqual(published["group"]["title"], "风扇控制")

        snap = provider.snapshot()
        groups = snap["providers"][0]["groups"]
        self.assertEqual([g["id"] for g in groups], ["fan"])
        self.assertEqual(groups[0]["title"], "风扇控制")
        self.assertEqual([i["id"] for i in groups[0]["items"]], ["duty", "wifi"])
        duty = find_item(snap, "fan", "duty")
        wifi = find_item(snap, "fan", "wifi")
        self.assertEqual(set(duty), {"id", "slot", "kind", "stateRev", "props"})
        self.assertEqual((duty["stateRev"], duty["props"]["value"], duty["props"]["unit"]),
                         (1, 40, "%"))
        self.assertEqual((wifi["stateRev"], wifi["props"]["checked"], wifi["props"]["label"]),
                         (1, False, "WiFi"))

        # Bytes are forwarded verbatim to the strict Hub parser.
        raw_group = json.dumps(
            wcb4.group(
                "row",
                title="Bytes row",
                template="v4.slider_row",
                items=[wcb4.slider_item("duty", min=0, max=10, step=2, value=4, state_rev=0)],
            ),
            ensure_ascii=False,
        ).encode("utf-8")
        pub_bytes = provider.publish_group(raw_group)
        self.assertEqual(pub_bytes["result"], "created")
        self.assertEqual(pub_bytes["group"]["items"][0]["stateRev"], 0)
        same = provider.publish_group(raw_group)
        self.assertEqual((same["result"], same["noop"]), ("unchanged", True))
        seq_before = provider.snapshot()["seq"]
        same2 = provider.publish_group(group)
        self.assertEqual((same2["result"], same2["noop"]), ("unchanged", True))
        self.assertEqual(provider.snapshot()["seq"], seq_before)

        # Spacer helper builds a non-interactive layout item accepted by the real Hub.
        spacer_group = wcb4.group(
            "rowspacer",
            title="Spacer row",
            template="v4.slider_row",
            items=[
                wcb4.slider_item("duty", min=0, max=10, step=2, value=4, state_rev=1),
                wcb4.spacer_item("gap", width=0, grow=True, state_rev=1),
            ],
        )
        spacer_pub = provider.publish_group(spacer_group)
        self.assertEqual(spacer_pub["result"], "created")
        gap = find_item(provider.snapshot(), "rowspacer", "gap")
        self.assertEqual((gap["kind"], gap["slot"], gap["stateRev"]), ("v4.spacer", "spacer", 1))
        self.assertEqual(gap["props"], {"width": 0, "grow": True})
        self.assertNotIn("pending", gap)
        with self.assertRaises(ValueError):
            wcb4.spacer_item("bad", width=0, grow=False)
        with self.assertRaises(ValueError):
            wcb4.spacer_item("bad")

    def test_05_publish_validation_and_revision_conflicts(self):
        provider = self.new_provider()
        provider.publish_group(slider_group("fan", rev=2, value=40))
        before = provider.snapshot()

        invalid = slider_group("fan", rev=2, value=40)
        invalid["xaml"] = "<x/>"
        with self.assertRaises(ProviderError) as cm:
            provider.publish_group(invalid)
        err = cm.exception
        self.assertNotIsInstance(err, ConflictError)
        self.assertEqual((err.status, err.code, err.path), (422, "unknown_field", "$.xaml"))
        self.assertTrue(err.message)
        self.assertEqual(err.to_dict()["status"], 422)
        self.assertEqual(provider.snapshot(), before)

        with self.assertRaises(ProviderError) as cm:
            provider.publish_group(
                b'{"id":"fan","id":"fan","title":"x","template":"v4.slider_row","items":[]}'
            )
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "duplicate_key"))
        self.assertEqual(provider.snapshot(), before)

        nan_group = (
            b'{"id":"nan","title":"x","template":"v4.slider_row","items":['
            b'{"id":"duty","slot":"main","kind":"v4.slider","stateRev":1,'
            b'"props":{"min":0,"max":100,"step":5,"value":NaN}}]}'
        )
        with self.assertRaises(ProviderError) as cm:
            provider.publish_group(nan_group)
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "non_finite_number"))
        self.assertEqual(provider.snapshot(), before)

        stale = slider_group("fan", rev=1, value=40)
        with self.assertRaises(RevisionConflictError) as cm:
            provider.publish_group(stale)
        err = cm.exception
        self.assertIsInstance(err, ConflictError)
        self.assertEqual((err.status, err.code, err.path), (409, "stale_revision", None))
        self.assertEqual(err.current_state_rev, 2)
        self.assertEqual(err.extras["itemId"], "duty")
        self.assertEqual(err.extras["currentStateRev"], 2)
        self.assertEqual(provider.snapshot(), before)

        conflict = slider_group("fan", rev=2, value=45)
        with self.assertRaises(RevisionConflictError) as cm:
            provider.publish_group(conflict)
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "revision_conflict"))
        self.assertEqual(cm.exception.current_state_rev, 2)
        self.assertEqual(provider.snapshot(), before)

        unchanged = provider.publish_group(slider_group("fan", rev=2, value=40))
        self.assertEqual((unchanged["result"], unchanged["noop"]), ("unchanged", True))
        replaced = provider.publish_group(slider_group("fan", rev=3, value=45))
        self.assertEqual(replaced["result"], "replaced")
        duty = find_item(provider.snapshot(), "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["props"]["value"]), (3, 45))

    # ------------------------------------------------------------------ events / ack
    def test_06_toggle_poll_ack_pending_and_revision_errors(self):
        provider = self.new_provider()
        provider.publish_group(state_group("fan"))
        initial = find_item(provider.snapshot(), "fan", "wifi")
        self.assertNotIn("pending", initial)

        status, accepted = self.post_event(
            provider.id, toggle_event("fan", "wifi", "op:1", True)
        )
        self.assertEqual(status, 200)
        self.assertEqual((accepted["accepted"], accepted["type"], accepted["opId"]),
                         (True, "toggle", "op:1"))
        events = provider.poll_events(after=0)
        self.assertEqual(len(events), 1)
        env = events[0]
        self.assertEqual(set(env), {"seq", "provider", "ts", "event"})
        self.assertEqual(env["provider"], provider.id)
        self.assertGreaterEqual(env["seq"], 1)
        self.assertEqual(env["event"], {
            "schemaVersion": 4, "type": "toggle", "groupId": "fan",
            "itemId": "wifi", "opId": "op:1", "value": True,
        })
        self.assertEqual(provider.cursor, env["seq"])
        self.assertEqual(provider.poll_events(), [])

        wifi = find_item(provider.snapshot(), "fan", "wifi")
        self.assertEqual(wifi["props"]["checked"], False)
        self.assertEqual(wifi["pending"]["opId"], "op:1")
        self.assertEqual(wifi["pending"]["type"], "toggle")
        self.assertEqual(wifi["pending"]["desired"], True)
        self.assertIsInstance(wifi["pending"]["deadline"], (int, float))

        # A mismatched ack still updates the model but never clears pending.
        wrong = provider.patch_item(
            "fan",
            wcb4.state_button_item(
                "wifi", label="WiFi", checked=True, state_rev=2, ack_op_id="op:999",
                automationName="WiFi",
            ),
        )
        self.assertEqual((wrong["result"], wrong["acked"], wrong["applied"]),
                         ("updated_pending", False, True))
        self.assertEqual(wrong["pending"]["opId"], "op:1")
        wifi = find_item(provider.snapshot(), "fan", "wifi")
        self.assertEqual((wifi["stateRev"], wifi["props"]["checked"], wifi["ackOpId"]),
                         (2, True, "op:999"))

        # A matching ack with a fresh revision is atomic.
        acked = provider.patch_item(
            "fan",
            wcb4.state_button_item(
                "wifi", label="WiFi", checked=True, state_rev=3, ack_op_id="op:1",
                automationName="WiFi",
            ),
        )
        self.assertEqual((acked["result"], acked["acked"], acked["pending"]),
                         ("acked", True, None))
        wifi = find_item(provider.snapshot(), "fan", "wifi")
        self.assertEqual((wifi["stateRev"], wifi["ackOpId"], wifi["props"]["checked"]),
                         (3, "op:1", True))
        self.assertNotIn("pending", wifi)

        duplicate = provider.patch_item(
            "fan",
            wcb4.state_button_item(
                "wifi", label="WiFi", checked=True, state_rev=3, ack_op_id="op:1",
                automationName="WiFi",
            ),
        )
        self.assertEqual((duplicate["result"], duplicate["applied"], duplicate["acked"]),
                         ("duplicate", False, False))

        before = provider.snapshot()
        with self.assertRaises(RevisionConflictError) as cm:
            provider.patch_item(
                "fan",
                wcb4.state_button_item(
                    "wifi", label="WiFi", checked=False, state_rev=2, ack_op_id="op:1",
                    automationName="WiFi",
                ),
            )
        err = cm.exception
        self.assertEqual((err.status, err.code, err.path, err.result),
                         (409, "stale_revision", None, "stale"))
        self.assertEqual(err.current_state_rev, 3)
        self.assertEqual(err.extras["itemId"], "wifi")
        self.assertEqual(provider.snapshot(), before)
        self.assertEqual(provider.poll_events(), [])

    def test_07_commit_change_preview_coalescing_and_ack(self):
        provider = self.new_provider()
        provider.publish_group(slider_group("fan"))

        self.assertEqual(self.post_event(
            provider.id, change_event("fan", "duty", "g1", 20)
        )[0], 200)
        self.assertEqual(self.post_event(
            provider.id, change_event("fan", "duty", "g1", 30)
        )[0], 200)
        duty = find_item(provider.snapshot(), "fan", "duty")
        self.assertEqual((duty["props"]["value"], duty["stateRev"]), (40, 1))
        self.assertNotIn("pending", duty)

        self.assertEqual(self.post_event(
            provider.id, commit_event("fan", "duty", "g1", 30, "sl:1")
        )[0], 200)
        self.assertEqual(self.post_event(
            provider.id, change_event("fan", "duty", "g2", 45)
        )[0], 200)
        self.assertEqual(self.post_event(
            provider.id, change_event("fan", "duty", "g2", 50)
        )[0], 200)

        events = provider.poll_events()
        summary = [
            (env["event"]["type"], env["event"].get("gestureId"),
             env["event"].get("opId"), env["event"]["value"])
            for env in events
        ]
        self.assertEqual(summary, [
            ("commit", "g1", "sl:1", 30.0),
            ("change", "g2", None, 50.0),
        ])
        self.assertEqual([env["seq"] for env in events], sorted(env["seq"] for env in events))
        self.assertEqual(provider.poll_events(), [])
        duty = find_item(provider.snapshot(), "fan", "duty")
        self.assertEqual(duty["pending"]["opId"], "sl:1")
        self.assertEqual(duty["pending"]["desired"], 30.0)
        self.assertEqual((duty["props"]["value"], duty["stateRev"]), (40, 1))

        acked = provider.patch_item(
            "fan", wcb4.slider_item(
                "duty", min=0, max=100, step=5, value=30, unit="%",
                state_rev=2, ack_op_id="sl:1", automationName="Fan duty",
            )
        )
        self.assertEqual((acked["result"], acked["acked"], acked["pending"]),
                         ("acked", True, None))
        duty = find_item(provider.snapshot(), "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["ackOpId"], duty["props"]["value"]),
                         (2, "sl:1", 30))

        self.assertEqual(self.post_event(
            provider.id, commit_event("fan", "duty", "g2", 50, "sl:2")
        )[0], 200)
        events = provider.poll_events()
        self.assertEqual([(e["event"]["type"], e["event"]["opId"], e["event"]["value"])
                          for e in events], [("commit", "sl:2", 50.0)])
        acked2 = provider.patch_item(
            "fan", wcb4.slider_item(
                "duty", min=0, max=100, step=5, value=50, unit="%",
                state_rev=3, ack_op_id="sl:2", automationName="Fan duty",
            )
        )
        self.assertEqual((acked2["result"], acked2["acked"]), ("acked", True))
        duty = find_item(provider.snapshot(), "fan", "duty")
        self.assertEqual((duty["stateRev"], duty["props"]["value"]), (3, 50))

        # A stale revision cannot overwrite the committed value or ack.
        before = provider.snapshot()
        with self.assertRaises(RevisionConflictError) as cm:
            provider.patch_item(
                "fan", wcb4.slider_item(
                    "duty", min=0, max=100, step=5, value=5,
                    state_rev=1, ack_op_id="sl:1",
                )
            )
        self.assertEqual((cm.exception.status, cm.exception.code,
                          cm.exception.current_state_rev), (409, "stale_revision", 3))
        self.assertEqual(provider.snapshot(), before)

    def test_08_poll_cursor_after_and_drain(self):
        provider = self.new_provider()
        provider.publish_group(button_group())
        self.assertEqual(self.post_event(
            provider.id, click_event("btn", "action", "c:0")
        )[0], 200)
        first = provider.poll_events()
        self.assertEqual([e["event"]["opId"] for e in first], ["c:0"])
        base_seq = first[0]["seq"]
        for op in ("c:1", "c:2", "c:3"):
            self.assertEqual(self.post_event(
                provider.id, click_event("btn", "action", op)
            )[0], 200)

        events = provider.poll_events(after=base_seq + 1)
        # Hub event seq is global; this provider's queued events only need to be ordered.
        self.assertEqual(len(events), 2)
        self.assertEqual([e["event"]["opId"] for e in events], ["c:2", "c:3"])
        self.assertLess(events[0]["seq"], events[1]["seq"])
        self.assertEqual(provider.cursor, events[1]["seq"])
        self.assertEqual(provider.poll_events(), [])

        self.post_event(provider.id, click_event("btn", "action", "c:4"))
        self.post_event(provider.id, click_event("btn", "action", "c:5"))
        high_water = provider.cursor + 100
        self.assertEqual(provider.poll_events(after=high_water), [])
        self.assertEqual(provider.cursor, high_water)
        self.assertEqual(provider.drain(), [])

        self.post_event(provider.id, click_event("btn", "action", "c:6"))
        self.post_event(provider.id, click_event("btn", "action", "c:7"))
        drained = provider.drain()
        self.assertEqual([e["event"]["opId"] for e in drained], ["c:6", "c:7"])
        self.assertLess(drained[0]["seq"], drained[1]["seq"])
        self.assertEqual(provider.cursor, high_water)  # cursor never moves backwards
        self.assertEqual(provider.drain(), [])
        for bad in (-1, True, 1.5, "1"):
            with self.subTest(after=bad):
                with self.assertRaises(ValueError):
                    provider.poll_events(after=bad)
        for bad in (0, -1, True, 1.5):
            with self.subTest(max_rounds=bad):
                with self.assertRaises(ValueError):
                    provider.drain(max_rounds=bad)

    def test_09_offline_online_queue_clear_errors_and_late_ack(self):
        provider = self.new_provider()
        group = state_group("fan")
        provider.publish_group(group)
        self.assertEqual(self.post_event(
            provider.id, toggle_event("fan", "wifi", "off:1", True)
        )[0], 200)
        self.assertEqual(
            find_item(provider.snapshot(), "fan", "wifi")["pending"]["opId"], "off:1"
        )

        off = provider.online(False)
        self.assertEqual((off["online"], off["changed"]), (False, True))
        self.assertEqual(provider.online_state, False)
        snap = provider.snapshot()
        self.assertFalse(snap["providers"][0]["online"])
        wifi = find_item(snap, "fan", "wifi")
        self.assertNotIn("pending", wifi)
        self.assertEqual(wifi["props"]["checked"], False)
        with self.assertRaises(ConflictError) as cm:
            provider.drain()
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "provider_offline"))

        with self.assertRaises(ConflictError) as cm:
            provider.publish_group(group)
        self.assertEqual((cm.exception.status, cm.exception.code), (409, "provider_offline"))
        self.assertNotIsInstance(cm.exception, RevisionConflictError)
        with self.assertRaises(ConflictError) as cm:
            provider.patch_item(
                "fan", wcb4.state_button_item("wifi", label="WiFi", checked=True, state_rev=2)
            )
        self.assertEqual(cm.exception.code, "provider_offline")

        off_again = provider.online(False)
        self.assertFalse(off_again["changed"])
        on = provider.online(True)
        self.assertEqual((on["online"], on["changed"]), (True, True))
        self.assertTrue(provider.snapshot()["providers"][0]["online"])

        late = provider.patch_item(
            "fan",
            wcb4.state_button_item(
                "wifi", label="WiFi", checked=True, state_rev=2, ack_op_id="off:1"
            ),
        )
        self.assertEqual((late["result"], late["acked"], late["pending"]),
                         ("accepted", False, None))
        wifi = find_item(provider.snapshot(), "fan", "wifi")
        self.assertEqual((wifi["stateRev"], wifi["props"]["checked"]), (2, True))
        self.assertNotIn("pending", wifi)

        status, replay = self.post_event(
            provider.id, toggle_event("fan", "wifi", "off:1", True)
        )
        self.assertEqual((status, replay["error"]["code"]), (409, "replay"))
        status, fresh = self.post_event(
            provider.id, toggle_event("fan", "wifi", "off:2", False)
        )
        self.assertEqual(status, 200)
        self.assertEqual(fresh["opId"], "off:2")
        events = provider.poll_events()
        self.assertEqual([e["event"]["opId"] for e in events], ["off:2"])

    def test_10_event_queue_full_maps_to_queue_error(self):
        provider = self.new_provider()
        provider.publish_group(button_group())
        with mock.patch.object(v4_runtime, "MAX_QUEUED_EVENTS", 2):
            for op in ("q:1", "q:2"):
                status, _ = self.post_event(
                    provider.id, click_event("btn", "action", op)
                )
                self.assertEqual(status, 200)
            third = click_event("btn", "action", "q:3")
            with self.assertRaises(QueueFullError) as cm:
                self.hub.request(
                    "POST", f"/v4/providers/{provider.id}/events", third
                )
            err = cm.exception
            self.assertIsInstance(err, RateLimitError)
            self.assertEqual((err.status, err.code, err.path), (429, "event_queue_full", None))
            self.assertEqual(err.limit, 2)
            self.assertIn("full", err.message)
            self.assertEqual(err.payload["error"]["code"], "event_queue_full")

            drained = provider.poll_events()
            self.assertEqual([e["event"]["opId"] for e in drained], ["q:1", "q:2"])
            accepted = self.hub.request(
                "POST", f"/v4/providers/{provider.id}/events", third
            )
            self.assertEqual((accepted["accepted"], accepted["opId"]), (True, "q:3"))
            with self.assertRaises(ConflictError) as cm:
                self.hub.request(
                    "POST", f"/v4/providers/{provider.id}/events", third
                )
            self.assertEqual((cm.exception.status, cm.exception.code), (409, "replay"))
            self.assertNotIsInstance(cm.exception, RevisionConflictError)

    # ------------------------------------------------------------------ error mapping
    def test_11_auth_validation_not_found_and_remote_error_mapping(self):
        bad_hub = Hub(self.base_url, "wrong-token", timeout=4.0)
        with self.assertRaises(ProviderError) as cm:
            bad_hub.snapshot()
        err = cm.exception
        self.assertEqual((err.status, err.code, err.path), (401, "unauthorized", None))
        self.assertTrue(err.message)
        self.assertNotIsInstance(err, ConflictError)

        # Unknown provider before registration.
        type(self)._provider_counter += 1
        ghost_id = f"ghost{type(self)._provider_counter}"
        with self.assertRaises(ProviderError) as cm:
            self.hub.request("GET", f"/v4/providers/{ghost_id}/events")
        self.assertEqual((cm.exception.status, cm.exception.code), (404, "unknown_provider"))

        provider = self.hub.provider(ghost_id, title="Ghost")
        with self.assertRaises(ProviderError) as cm:
            provider.register(title="bad\nline")
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "invalid_title"))
        with self.assertRaises(ProviderError) as cm:
            provider.register(order=True)
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "invalid_order"))
        provider.register(title="Good", order=4)
        provider.publish_group(slider_group("fan"))

        with self.assertRaises(ProviderError) as cm:
            provider.patch_item(
                "ghost", wcb4.slider_item("duty", min=0, max=100, step=5, value=40)
            )
        self.assertEqual((cm.exception.status, cm.exception.code), (404, "unknown_group"))

        bad_item = wcb4.slider_item("duty", min=0, max=100, step=5, value=40, state_rev=2)
        bad_item["extra"] = 1
        with self.assertRaises(ProviderError) as cm:
            provider.patch_item("fan", bad_item)
        self.assertEqual((cm.exception.status, cm.exception.code, cm.exception.path),
                         (422, "unknown_field", "$.extra"))

        unquantized = wcb4.slider_item("duty", min=0, max=100, step=5, value=42, state_rev=2)
        with self.assertRaises(ProviderError) as cm:
            provider.patch_item("fan", unquantized)
        self.assertEqual((cm.exception.status, cm.exception.code, cm.exception.path),
                         (422, "not_quantized", "$.props.value"))

        with self.assertRaises(ProviderError) as cm:
            provider.publish_group(wcb4.group(
                "bad", title="Bad", template="v4.slider_row",
                items=[wcb4.slider_item("duty", min=0, max=100, step=5, value=42)],
            ))
        self.assertEqual((cm.exception.status, cm.exception.code, cm.exception.path),
                         (422, "not_quantized", "$.items[0].props.value"))

        # Unknown fields on register/online are mapped with their server code.
        with self.assertRaises(ProviderError) as cm:
            self.hub.request("POST", f"/v4/providers/{provider.id}/online", {"online": True, "x": 1})
        self.assertEqual((cm.exception.status, cm.exception.code), (422, "unknown_field"))

    # ------------------------------------------------------------------ transport
    def test_12_transport_blocks_redirects_and_rejects_non_strict_json(self):
        fake = FakeResponseHub()
        try:
            hub = Hub(fake.url, "test-token", timeout=1.0)
            with self.assertRaises(InvalidResponseError) as cm:
                hub.request("GET", "/v4/redirect")
            err = cm.exception
            self.assertEqual((err.status, err.code), (302, "redirect_blocked"))
            self.assertEqual(err.extras["location"], "/v4/ok")
            self.assertEqual(fake.count("/v4/ok"), 0)

            for path, json_code in [
                ("/v4/dup", "duplicate_key"),
                ("/v4/nan", "non_finite_number"),
                ("/v4/inf", "non_finite_number"),
                ("/v4/deep", "too_deep"),
                ("/v4/badutf8", "invalid_json"),
            ]:
                with self.subTest(path=path):
                    with self.assertRaises(InvalidResponseError) as cm:
                        hub.request("GET", path)
                    self.assertEqual((cm.exception.status, cm.exception.code),
                                     (200, "invalid_response"))
                    self.assertEqual(cm.exception.extras["jsonCode"], json_code)

            for path in ("/v4/array", "/v4/empty"):
                with self.subTest(path=path):
                    with self.assertRaises(InvalidResponseError) as cm:
                        hub.request("GET", path)
                    self.assertEqual((cm.exception.status, cm.exception.code),
                                     (200, "invalid_response"))

            raw_body = b'{"b":2,"a":1}'
            echoed = hub.request("POST", "/v4/echo?x=1", raw_body)
            self.assertEqual(echoed["method"], "POST")
            self.assertEqual(echoed["target"], "/v4/echo?x=1")
            self.assertEqual(echoed["raw"], raw_body.decode("utf-8"))
            headers = echoed["headers"]
            self.assertEqual(headers["authorization"], "Bearer test-token")
            self.assertEqual(headers["accept"], "application/json")
            self.assertEqual(headers["content-type"], "application/json")
            self.assertEqual(headers["content-length"], str(len(raw_body)))
            self.assertEqual(headers["user-agent"], "wcb-sdk/4.0")
            self.assertNotIn("proxy-connection", headers)
        finally:
            fake.close()

    def test_13_transport_timeout_size_and_fallback_errors(self):
        fake = FakeResponseHub()
        try:
            slow = Hub(fake.url, "tok", timeout=0.05)
            with self.assertRaises(TransportError) as cm:
                slow.request("GET", "/v4/slow")
            self.assertEqual((cm.exception.status, cm.exception.code), (0, "timeout"))
            self.assertTrue(cm.exception.message)

            normal = Hub(fake.url, "tok", timeout=1.0)
            with self.assertRaises(ProviderError) as cm:
                normal.request("GET", "/v4/html502")
            err = cm.exception
            self.assertEqual((err.status, err.code, err.path), (502, "http_error", None))
            self.assertIn("502", err.message)
            self.assertEqual(type(err), ProviderError)

            with self.assertRaises(RateLimitError) as cm:
                normal.request("GET", "/v4/rate")
            err = cm.exception
            self.assertEqual((err.status, err.code), (429, "rate_limited"))
            self.assertEqual(err.retry_after_ms, 250.0)
            self.assertEqual(err.extras["retryAfterSec"], 1.0)

            with mock.patch.object(v4_transport, "MAX_RESPONSE_BYTES", 64):
                with self.assertRaises(InvalidResponseError) as cm:
                    normal.request("GET", "/v4/large")
                err = cm.exception
                self.assertEqual((err.status, err.code), (200, "response_too_large"))
                self.assertEqual(err.extras["limit"], 64)

            with self.assertRaises(TransportError) as cm:
                normal.request("GET", "/v4/hangup")
            self.assertEqual((cm.exception.status, cm.exception.code), (0, "network_error"))

            sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            sock.bind(("127.0.0.1", 0))
            dead_port = sock.getsockname()[1]
            sock.close()
            dead = Hub(f"http://127.0.0.1:{dead_port}", "tok", timeout=0.3)
            with self.assertRaises(TransportError) as cm:
                dead.request("GET", "/v4/catalog")
            self.assertEqual(cm.exception.status, 0)
            self.assertIn(cm.exception.code, ("network_error", "timeout"))
        finally:
            fake.close()


if __name__ == "__main__":
    unittest.main()
