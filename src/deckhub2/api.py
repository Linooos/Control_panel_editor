"""Localhost HTTP/JSON API (/v2/*) and Hub lifecycle for WinControlDeck v2."""
from __future__ import annotations

from decimal import Decimal
from datetime import datetime, timezone
import hmac
import json
import os
import re
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlsplit, parse_qs

from .bridge import BridgeServer
from .catalog import CatalogError, default_catalog_path, load_catalog
from . import control_v4
from .control_v4 import ControlV4Error
from .control_v4_authority import AuthorityError
from .control_v4_runtime import ControlV4Runtime, V4RuntimeError
from .constants import (
    API, ApiError, HUB_NAME, LEASE_TTL_DEFAULT, MAX_HTTP_BODY_BYTES,
    MAX_HTTP_CONNECTIONS, PROTO,
)
from .state import HubState

ROUTE_RE = re.compile(
    r"\A/v2/providers/([a-z0-9][a-z0-9._-]{1,47})/(publish|state|heartbeat|events|retire)\Z"
)
V4_PROVIDER_ROUTE_RE = re.compile(
    r"\A/v4/providers/([a-z0-9][a-z0-9._-]{0,47})/(register|publish|online|events)\Z"
)
V4_PATCH_ROUTE_RE = re.compile(
    r"\A/v4/providers/([a-z0-9][a-z0-9._-]{0,47})/patch/([a-z][a-z0-9_.-]{0,47})\Z"
)
APP_SNAPSHOT_SCHEMA = 1
APP_SNAPSHOT_MAX_BYTES = 256 * 1024
_V4_VALIDATION_CODES = frozenset({"invalid_number", "value_out_of_range", "not_quantized", "invalid_value"})


def _reject_constant(x):
    raise ValueError("non-finite JSON constant: " + x)


def _v4_api_error(exc):
    """Translate v4 runtime/validator/authority errors into the legacy ApiError shape."""
    if isinstance(exc, V4RuntimeError):
        return ApiError(exc.status, exc.code, exc.message, **exc.extra)
    if isinstance(exc, ControlV4Error):
        status = 413 if exc.code == "frame_too_large" else 422
        extra = {"path": exc.path} if exc.path else {}
        return ApiError(status, exc.code, exc.detail or exc.code, **extra)
    status = 422 if exc.code in _V4_VALIDATION_CODES else 409
    return ApiError(status, exc.code, exc.code)


class DeckHTTPServer(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True
    request_queue_size = 64

    def __init__(self, addr, handler, hub, sem):
        self.hub = hub
        self._sem = sem
        super().__init__(addr, handler)

    def process_request(self, request, client_address):
        if not self._sem.acquire(blocking=False):
            try:
                request.sendall(b"HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")
            except OSError:
                pass
            self.shutdown_request(request)
            return
        try:
            t = threading.Thread(target=self._process, args=(request, client_address), daemon=True)
            t.start()
        except Exception:
            self._sem.release()
            self.shutdown_request(request)

    def _process(self, request, client_address):
        try:
            self.process_request_thread(request, client_address)
        finally:
            self._sem.release()

    def handle_error(self, request, client_address):
        self.hub.log_exception("http_handler", "unhandled handler error")


class DeckHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "WinControlDeckHub/2.0"
    sys_version = ""

    def log_message(self, fmt, *args):
        pass

    @property
    def hub(self):
        return self.server.hub

    def _send_json(self, status, obj, headers=None):
        data = json.dumps(obj, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Connection", "close")
        if headers:
            for k, v in headers.items():
                self.send_header(k, str(v))
        self.end_headers()
        if self.command != "HEAD":
            try:
                self.wfile.write(data)
            except OSError:
                pass
        self.close_connection = True

    def _error(self, e):
        err = {"code": e.code, "message": e.message}
        err.update(e.extra)
        headers = {}
        allow = err.pop("allow", None)
        if allow:
            headers["Allow"] = allow
        if "retry_after" in err:
            headers["Retry-After"] = "1"
        self._send_json(e.status, {"error": err}, headers)

    def _check_auth(self):
        auth = self.headers.get("Authorization", "")
        expected = "Bearer " + self.hub.http_token
        if not isinstance(auth, str) or not hmac.compare_digest(auth, expected):
            raise ApiError(401, "unauthorized", "missing or invalid bearer token")

    def _check_read_auth(self, allow_write_legacy=False):
        """Read-only credential for app/snapshot and catalog.

        The publish/state token is never accepted by the app projection. Catalog
        keeps accepting the v2 write token for existing v2 clients only.
        """
        auth = self.headers.get("Authorization", "")
        if not isinstance(auth, str):
            raise ApiError(401, "unauthorized", "missing or invalid read token")
        ok = hmac.compare_digest(auth, "Bearer " + self.hub.read_token)
        if allow_write_legacy:
            ok = ok or hmac.compare_digest(auth, "Bearer " + self.hub.http_token)
        if not ok:
            raise ApiError(401, "unauthorized", "missing or invalid read token")

    def _check_bridge_auth(self):
        """Hook-side bridge credential for the additive v4 event route.

        The bridge token lives only in bridge.json. It is never accepted by
        legacy routes and never replaces the provider write bearer token.
        """
        tok = self.headers.get("X-WCB-Bridge-Token", "")
        if not isinstance(tok, str) or not hmac.compare_digest(tok, self.hub.bridge_token):
            raise ApiError(401, "unauthorized", "missing or invalid bridge token")

    def _instance(self):
        return HubState.check_instance(self.headers.get("X-WCB-Instance"))

    def _epoch(self):
        raw = self.headers.get("X-WCB-Epoch")
        if raw is None:
            return None
        try:
            n = int(raw, 10)
        except Exception:
            raise ApiError(422, "invalid_epoch", "X-WCB-Epoch must be integer")
        if n < 0:
            raise ApiError(422, "invalid_epoch", "X-WCB-Epoch must be >= 0")
        return n

    def _read_body(self, required=True):
        raw_len = self.headers.get("Content-Length")
        if raw_len is None:
            if not required:
                return b""
            raise ApiError(411, "length_required", "Content-Length required")
        try:
            n = int(raw_len)
        except (TypeError, ValueError):
            raise ApiError(400, "bad_request", "bad Content-Length")
        if n < 0:
            raise ApiError(400, "bad_request", "bad Content-Length")
        if n > MAX_HTTP_BODY_BYTES:
            raise ApiError(413, "payload_too_large", "body too large")
        return self.rfile.read(n) if n else b""

    def _json_body(self):
        ctype = self.headers.get("Content-Type", "")
        if ctype.lower().split(";")[0].strip() != "application/json":
            raise ApiError(415, "unsupported_media_type", "Content-Type must be application/json")
        data = self._read_body(required=True)
        try:
            txt = data.decode("utf-8", "strict")
            return json.loads(txt, parse_float=Decimal, parse_constant=_reject_constant)
        except Exception:
            raise ApiError(400, "invalid_json", "invalid JSON body")

    def _v4_raw_body(self):
        ctype = self.headers.get("Content-Type", "")
        if ctype.lower().split(";")[0].strip() != "application/json":
            raise ApiError(415, "unsupported_media_type", "Content-Type must be application/json")
        return self._read_body(required=True)

    def _dispatch_v4(self, method, path, parts):
        """Minimal /v4/* routes. Does not touch any legacy v2 state or constants."""
        runtime = self.hub.v4

        def call(fn, *args, **kwargs):
            try:
                return fn(*args, **kwargs)
            except (V4RuntimeError, ControlV4Error, AuthorityError) as exc:
                raise _v4_api_error(exc)

        if path == "/v4/catalog":
            if method != "GET":
                raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
            self._check_read_auth(allow_write_legacy=True)
            self._send_json(200, runtime.catalog_document())
            return 200
        if path == "/v4/snapshot":
            if method != "GET":
                raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
            self._check_read_auth(allow_write_legacy=True)
            q = parse_qs(parts.query, keep_blank_values=True)
            if set(q) - {"provider"}:
                raise ApiError(400, "bad_request", "unknown query parameter")
            provider = None
            if "provider" in q:
                if len(q["provider"]) != 1:
                    raise ApiError(400, "bad_request", "one provider value")
                provider = q["provider"][0]
            snap = call(runtime.snapshot_v4, provider)
            self._send_json(200, snap)
            return 200
        if path == "/v4/bridge/events":
            # Additive P3 ingress for the Hook renderer, which holds readToken
            # and the local bridgeToken but never the provider write token.
            if method != "POST":
                raise ApiError(405, "method_not_allowed", "POST only", allow="POST")
            self._check_bridge_auth()
            q = parse_qs(parts.query, keep_blank_values=True)
            if set(q) != {"provider"} or len(q["provider"]) != 1 or not q["provider"][0]:
                raise ApiError(400, "bad_request", "exactly one provider query parameter is required")
            res = call(runtime.handle_event, q["provider"][0], self._v4_raw_body(), epoch=None)
            self._send_json(200, res)
            return 200

        self._check_auth()
        match = V4_PROVIDER_ROUTE_RE.match(path)
        patch_match = V4_PATCH_ROUTE_RE.match(path) if match is None else None
        if match is None and patch_match is None:
            raise ApiError(404, "not_found", "no such route")
        epoch = self._epoch()

        if patch_match is not None:
            if method != "POST":
                raise ApiError(405, "method_not_allowed", "POST only", allow="POST")
            pid, gid = patch_match.group(1), patch_match.group(2)
            res = call(runtime.patch_item, pid, gid, self._v4_raw_body(), epoch=epoch)
            status = 200 if res.get("ok") else 409
            self._send_json(status, res)
            return status

        pid, action = match.group(1), match.group(2)
        if action == "events":
            if method == "GET":
                q = parse_qs(parts.query, keep_blank_values=True)
                if set(q) - {"after"}:
                    raise ApiError(400, "bad_request", "unknown query parameter")
                after = None
                if "after" in q:
                    if len(q["after"]) != 1 or not q["after"][0].isdigit():
                        raise ApiError(422, "invalid_after", "after must be a non-negative integer")
                    after = int(q["after"][0], 10)
                events = call(runtime.poll_provider_events, pid, after=after, epoch=epoch)
                lease = call(runtime.get_lease, pid)
                cursor = events[-1]["seq"] if events else after
                self._send_json(200, {"events": events, "cursor": cursor,
                                      "leaseEpoch": lease["leaseEpoch"],
                                      "leaseTtlSec": lease["leaseTtlSec"],
                                      "leaseExpiresAt": lease["leaseExpiresAt"]})
                return 200
            if method == "POST":
                res = call(runtime.handle_event, pid, self._v4_raw_body(), epoch=epoch)
                self._send_json(200, res)
                return 200
            raise ApiError(405, "method_not_allowed", "GET or POST only", allow="GET, POST")

        if method != "POST":
            raise ApiError(405, "method_not_allowed", "POST only", allow="POST")
        if action == "register":
            raw = self._read_body(required=False)
            body = {}
            if raw:
                body = call(control_v4.parse_json, raw)
                if not isinstance(body, dict):
                    raise ApiError(422, "invalid_type", "$")
                for key in body:
                    if key not in ("title", "order"):
                        raise ApiError(422, "unknown_field", f"unknown field: {key!r}")
            res = call(runtime.register_provider, pid, title=body.get("title"), order=body.get("order"),
                       epoch=epoch)
            status = 201 if res.get("created") else 200
            self._send_json(status, res)
            return status
        if action == "online":
            body = call(control_v4.parse_json, self._v4_raw_body())
            if not isinstance(body, dict):
                raise ApiError(422, "invalid_type", "$")
            for key in body:
                if key != "online":
                    raise ApiError(422, "unknown_field", f"unknown field: {key!r}")
            if "online" not in body:
                raise ApiError(422, "missing_field", "$.online")
            res = call(runtime.set_provider_online, pid, body["online"], epoch=epoch)
            self._send_json(200, res)
            return 200
        if action == "publish":
            res = call(runtime.publish_group, pid, self._v4_raw_body(), epoch=epoch)
            status = 201 if res.get("result") == "created" else 200
            self._send_json(status, res)
            return status
        raise ApiError(404, "not_found", "no such route")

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

    def do_OPTIONS(self):
        self._dispatch("OPTIONS")

    def do_HEAD(self):
        self._dispatch("HEAD")

    def do_TRACE(self):
        self._dispatch("TRACE")

    def _dispatch(self, method):
        started = time.monotonic()
        status_for_log = 0
        path_for_log = "?"
        try:
            parts = urlsplit(self.path)
            path = parts.path
            path_for_log = path
            if path.startswith("/v4/"):
                status_for_log = self._dispatch_v4(method, path, parts)
                return
            if path == "/v2/health":
                if method != "GET":
                    raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
                status_for_log = 200
                self._send_json(200, self.hub.health())
                return
            if path == "/v2/catalog":
                # Read-only: every non-GET verb is rejected before auth and never touches state.
                if method != "GET":
                    raise ApiError(405, "catalog_read_only", "catalog is read-only", allow="GET")
                self._check_read_auth(allow_write_legacy=True)
                status_for_log = 200
                self._send_json(200, self.hub.catalog_document())
                return
            if path == "/v2/app/snapshot":
                if method != "GET":
                    raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
                self._check_read_auth(allow_write_legacy=False)
                status_for_log = 200
                self._send_json(200, self.hub.app_snapshot())
                return
            self._check_auth()
            if path == "/v2/snapshot":
                if method != "GET":
                    raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
                obj = self.hub.state.debug_snapshot()
                obj["hookConnected"] = bool(self.hub.bridge and self.hub.bridge.hook_connected)
                obj["catalogAvailable"] = self.hub.catalog_available
                status_for_log = 200
                self._send_json(200, obj)
                return
            m = ROUTE_RE.match(path)
            if not m:
                raise ApiError(404, "not_found", "no such route")
            pid, action = m.group(1), m.group(2)
            if action == "events":
                if method != "GET":
                    raise ApiError(405, "method_not_allowed", "GET only", allow="GET")
                q = parse_qs(parts.query, keep_blank_values=True)
                if set(q) - {"wait"}:
                    raise ApiError(400, "bad_request", "unknown query parameter")
                if "wait" in q:
                    if len(q["wait"]) != 1:
                        raise ApiError(400, "bad_request", "one wait value")
                    try:
                        wait = float(q["wait"][0])
                    except ValueError:
                        raise ApiError(422, "invalid_wait", "wait must be a number")
                else:
                    wait = 0.0
                res = self.hub.state.poll_events(pid, self._instance(), self._epoch(), wait)
                status_for_log = 200
                self._send_json(200, res)
                return
            if method != "POST":
                raise ApiError(405, "method_not_allowed", "POST only", allow="POST")
            inst = self._instance()
            epoch = self._epoch()
            if action == "heartbeat":
                self._read_body(required=False)
                res = self.hub.state.heartbeat(pid, inst, epoch)
                status_for_log = 200
                self._send_json(200, res)
                return
            if action == "retire":
                self._read_body(required=False)
                res = self.hub.state.retire(pid, inst, epoch)
                status_for_log = 200
                self._send_json(200, res)
                return
            body = self._json_body()
            if action == "publish":
                status, res = self.hub.state.publish(pid, inst, epoch, body)
                status_for_log = status
                self._send_json(status, res)
                return
            if action == "state":
                res = self.hub.state.apply_state(pid, inst, epoch, body)
                status_for_log = 200
                self._send_json(200, res)
                return
            raise ApiError(404, "not_found", "no such route")
        except ApiError as e:
            status_for_log = e.status
            try:
                self._error(e)
            except OSError:
                pass
        except (BrokenPipeError, ConnectionResetError):
            status_for_log = 499
        except Exception as e:
            status_for_log = 500
            self.hub.log_exception("http_dispatch", type(e).__name__)
            try:
                self._send_json(500, {"error": {"code": "internal_error", "message": "internal error"}})
            except Exception:
                pass
        finally:
            self.hub.log_access(method, path_for_log, status_for_log, time.monotonic() - started)


class Hub:
    def __init__(self, state_dir, catalog_file=None, lease_ttl=LEASE_TTL_DEFAULT,
                 no_bridge=False, port=0, log_to_file=True):
        self.state_dir = os.path.abspath(os.path.expanduser(os.fspath(state_dir)))
        os.makedirs(self.state_dir, exist_ok=True)
        self.log_path = os.path.join(self.state_dir, "hub.log")
        self._log_lock = threading.Lock()
        self.log_to_file = log_to_file
        self.http_token = os.urandom(32).hex()
        self.read_token = os.urandom(32).hex()
        self.bridge_token = os.urandom(32).hex()
        self.hub_instance_id = os.urandom(16).hex()
        self.catalog_file = (os.path.abspath(os.fspath(catalog_file)) if catalog_file is not None
                             else default_catalog_path())
        self.catalog = None
        self.catalog_error = None
        try:
            # Startup is the one and only read: the immutable snapshot lives in memory.
            self.catalog = load_catalog(self.catalog_file)
        except CatalogError as e:
            self.catalog_error = e.to_dict()
        self.state = HubState(self.hub_instance_id, lease_ttl, notify=self._state_changed, catalog=self.catalog)
        # P2 v4 runtime: separate object and state, never reads or mutates legacy v2 state.
        self.v4 = ControlV4Runtime(lease_ttl=self.state.ttl)
        self.bridge = None
        self._sweeper = None
        self._stop = threading.Event()
        self._sem = threading.BoundedSemaphore(MAX_HTTP_CONNECTIONS)
        self.httpd = None
        self.http_thread = None
        self.port = 0
        self._bind_port = port
        self.no_bridge = no_bridge
        self.lock_fp = None
        self._discovery_written = False
        self._started = False

    @property
    def catalog_available(self):
        return self.catalog is not None

    # ------------------------------------------------------------------ logging
    def _sanitize(self, text):
        for secret in (self.http_token, self.read_token, self.bridge_token):
            if secret:
                text = text.replace(secret, "[redacted]")
        return text

    def _rotate_if_needed(self):
        if not self.log_to_file:
            return
        try:
            if os.path.exists(self.log_path) and os.path.getsize(self.log_path) > 1024 * 1024:
                try:
                    os.replace(self.log_path, self.log_path + ".1")
                except OSError:
                    pass
        except OSError:
            pass

    def log(self, event, **fields):
        line = {"ts": time.strftime("%Y-%m-%dT%H:%M:%S", time.gmtime()), "event": event}
        line.update(fields)
        try:
            txt = json.dumps(line, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
        except Exception:
            txt = json.dumps({"ts": line["ts"], "event": event, "detail": "log_fields_unserializable"})
        txt = self._sanitize(txt)
        try:
            sys.stderr.write("WCB-HUB2 " + txt + "\n")
            sys.stderr.flush()
        except Exception:
            pass
        if self.log_to_file:
            with self._log_lock:
                try:
                    self._rotate_if_needed()
                    with open(self.log_path, "a", encoding="utf-8") as f:
                        f.write(txt + "\n")
                except OSError:
                    pass

    def log_access(self, method, path, status, dt):
        self.log("http", method=method, path=str(path).split("?")[0], status=status, ms=round(dt * 1000, 1))

    def log_exception(self, where, *args):
        self.log("error", where=where, detail=self._sanitize(" ".join(str(a) for a in args))[:300])

    def _bridge_log(self, event, **fields):
        self.log(event, **fields)

    # ------------------------------------------------------------------ state -> bridge
    def _state_changed(self, snap, seq, force=False):
        if self.bridge is not None:
            self.bridge.submit_snapshot(snap, seq, force)

    def health(self):
        cat = self.catalog
        d = {"ok": True, "name": HUB_NAME, "api": API, "catalogAvailable": cat is not None,
             "schemaVersion": cat.schema_version if cat is not None else None,
             "catalogVersion": cat.catalog_version if cat is not None else None,
             "catalogHash": cat.catalog_hash if cat is not None else None}
        if cat is None and self.catalog_error is not None:
            d["catalogError"] = dict(self.catalog_error)
        return d

    def catalog_document(self):
        if self.catalog is None:
            raise ApiError(503, "catalog_unavailable", "no valid catalog snapshot is loaded")
        return self.catalog.document(include_hash=True)

    def app_snapshot(self):
        """Whitelisted read-only projection for App UI and MCP (never debug data)."""
        with self.state.lock:
            snap = self.state.snapshot_locked()
            providers = [
                {"provider": p.id, "title": p.title, "online": bool(p.online)}
                for p in sorted(self.state.providers.values(), key=lambda x: (x.order, x.id))
            ]
            rows = list(snap["rows"])
            tiles = list(snap["tiles"])
            seq = snap["seq"]
        cat = self.catalog
        hook_connected = bool(self.bridge and self.bridge.hook_connected)
        obj = {
            "schemaVersion": APP_SNAPSHOT_SCHEMA,
            "seq": seq,
            "capturedAt": datetime.now(timezone.utc).isoformat(timespec="milliseconds").replace("+00:00", "Z"),
            "hookConnected": hook_connected,
            "catalog": {
                "available": cat is not None,
                "version": cat.catalog_version if cat is not None else None,
                "hash": cat.catalog_hash if cat is not None else None,
            },
            "leaseTtlSec": self.state.ttl,
            "providers": providers,
            "rows": rows,
            "tiles": tiles,
            "truncated": False,
        }

        def encoded_size(value):
            return len(json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8"))

        # Deterministic bound: drop trailing Provider tiles first, then trailing
        # rows. Provider summaries and identity remain intact. Hook/Provider
        # leases and state are never modified by this read-only projection.
        if encoded_size(obj) > APP_SNAPSHOT_MAX_BYTES:
            obj["truncated"] = True
            while encoded_size(obj) > APP_SNAPSHOT_MAX_BYTES and obj["tiles"]:
                obj["tiles"].pop()
            while encoded_size(obj) > APP_SNAPSHOT_MAX_BYTES and obj["rows"]:
                obj["rows"].pop()
        if encoded_size(obj) > APP_SNAPSHOT_MAX_BYTES:
            raise ApiError(503, "app_snapshot_unavailable", "projection exceeds size bound")
        return obj

    # ------------------------------------------------------------------ lifecycle
    def _acquire_lock(self):
        lock_path = os.path.join(self.state_dir, "hub.lock")
        fd = os.open(lock_path, os.O_RDWR | os.O_CREAT, 0o600)
        try:
            if os.name == "nt":
                import msvcrt
                os.lseek(fd, 0, os.SEEK_SET)
                if os.fstat(fd).st_size == 0:
                    os.write(fd, b"1")
                    os.lseek(fd, 0, os.SEEK_SET)
                msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:
            os.close(fd)
            raise ApiError(409, "already_running", "another hub holds state_dir lock")
        self.lock_fp = fd

    @staticmethod
    def _atomic_write_json(path, obj):
        tmp = path + ".tmp." + str(os.getpid())
        data = json.dumps(obj, ensure_ascii=False, separators=(",", ":"), sort_keys=True).encode("utf-8")
        with open(tmp, "wb") as f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)

    def start(self):
        if self._started:
            return self
        self._acquire_lock()
        try:
            if not self.no_bridge:
                self.bridge = BridgeServer(self.state, self.hub_instance_id, self.bridge_token,
                                           catalog=self.catalog, port=0, log=self._bridge_log)
                bport = self.bridge.start()
            else:
                bport = 0
            self.httpd = DeckHTTPServer(("127.0.0.1", self._bind_port), DeckHandler, self, self._sem)
            self.port = self.httpd.server_address[1]
            self.http_thread = threading.Thread(target=self.httpd.serve_forever, kwargs={"poll_interval": 0.1},
                                                name="wcb2-http", daemon=True)
            self.http_thread.start()
            self._sweeper = threading.Thread(target=self._sweep_loop, name="wcb2-sweeper", daemon=True)
            self._sweeper.start()
            cat = self.catalog
            hub_file = {
                "api": API, "proto": PROTO, "hubInstanceId": self.hub_instance_id,
                "url": f"http://127.0.0.1:{self.port}", "port": self.port,
                "token": self.http_token, "readToken": self.read_token,
                "pid": os.getpid(), "startedAt": time.time(),
                "leaseTtlSec": self.state.ttl,
                "schemaVersion": cat.schema_version if cat is not None else None,
                "catalogVersion": cat.catalog_version if cat is not None else None,
                "catalogHash": cat.catalog_hash if cat is not None else None,
                "catalogAvailable": cat is not None,
            }
            self._atomic_write_json(os.path.join(self.state_dir, "hub.json"), hub_file)
            if self.bridge is not None:
                br_file = {
                    "proto": PROTO, "api": API, "hubInstanceId": self.hub_instance_id,
                    "host": "127.0.0.1", "port": bport, "bridgeToken": self.bridge_token,
                    "schemaVersion": cat.schema_version if cat is not None else None,
                    "catalogVersion": cat.catalog_version if cat is not None else None,
                    "catalogHash": cat.catalog_hash if cat is not None else None,
                }
                self._atomic_write_json(os.path.join(self.state_dir, "bridge.json"), br_file)
            self._discovery_written = True
            self._started = True
            self.log("hub_started", port=self.port, bridgePort=bport, hubInstanceId=self.hub_instance_id,
                     leaseTtlSec=self.state.ttl, providers=0, catalogAvailable=cat is not None,
                     catalogVersion=cat.catalog_version if cat is not None else None,
                     catalogHash=cat.catalog_hash if cat is not None else None,
                     catalogError=self.catalog_error.get("code") if self.catalog_error else None)
            return self
        except Exception:
            try:
                self.stop()
            except Exception:
                pass
            raise

    def _sweep_loop(self):
        while not self._stop.wait(0.25):
            try:
                if self.state.sweep():
                    self.log("provider_offline_sweep")
            except Exception as e:
                self.log_exception("sweeper", type(e).__name__)
            try:
                self.v4.tick()
            except Exception as e:
                self.log_exception("v4_sweeper", type(e).__name__)

    def _release_lock(self):
        if self.lock_fp is not None:
            try:
                if os.name == "nt":
                    import msvcrt
                    os.lseek(self.lock_fp, 0, os.SEEK_SET)
                    try:
                        msvcrt.locking(self.lock_fp, msvcrt.LK_UNLCK, 1)
                    except OSError:
                        pass
                os.close(self.lock_fp)
            except Exception:
                pass
            self.lock_fp = None

    def stop(self):
        if self._stop.is_set():
            return
        self._stop.set()
        with self.state.lock:
            self.state.stopping = True
            self.state.cond.notify_all()
        if self.httpd is not None:
            try:
                self.httpd.shutdown()
            except Exception:
                pass
            try:
                self.httpd.server_close()
            except Exception:
                pass
        if self.http_thread is not None:
            self.http_thread.join(timeout=2.0)
        if self.bridge is not None:
            try:
                self.bridge.stop()
            except Exception as e:
                self.log_exception("bridge_stop", type(e).__name__)
        if self._sweeper is not None:
            self._sweeper.join(timeout=1.0)
        if self._discovery_written:
            for name in ("hub.json", "bridge.json"):
                p = os.path.join(self.state_dir, name)
                try:
                    with open(p, "r", encoding="utf-8") as f:
                        d = json.load(f)
                    if isinstance(d, dict) and d.get("hubInstanceId") == self.hub_instance_id:
                        os.remove(p)
                except Exception:
                    pass
        self._release_lock()
        self.log("hub_stopped")
