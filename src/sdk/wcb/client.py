"""WinControlDeck client SDK: Hub discovery and Provider runtime."""
from __future__ import annotations
import json
import os
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid

from .errors import DiscoveryError, HubError
from .models import Event, Slider

_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def default_hub_file():
    p = os.environ.get("WCB_HUB_FILE")
    if p:
        return p
    base = os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local")
    return os.path.join(base, "WinControlBarDeck", "hub", "hub.json")


class _Transport:
    def __init__(self, url, token):
        self.url = url.rstrip("/")
        self.token = token

    def request(self, method, path, body=None, headers=None, timeout=5.0, auth=True):
        hdrs = {"Accept": "application/json", "User-Agent": "wcb-sdk/0.1"}
        if auth:
            hdrs["Authorization"] = "Bearer " + self.token
        if headers:
            hdrs.update(headers)
        data = None
        if body is not None:
            data = json.dumps(body, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")
            hdrs["Content-Type"] = "application/json"
        req = urllib.request.Request(self.url + path, data=data, headers=hdrs, method=method)
        try:
            with _OPENER.open(req, timeout=timeout) as resp:
                raw = resp.read()
                return json.loads(raw.decode("utf-8")) if raw else {}
        except urllib.error.HTTPError as e:
            raw = b""
            try:
                raw = e.read()
            except Exception:
                pass
            code = "http_error"
            msg = str(e)
            extras = {}
            try:
                j = json.loads(raw.decode("utf-8"))
                err = j.get("error", {})
                code = err.get("code", code)
                msg = err.get("message", msg)
                extras = {k: v for k, v in err.items() if k not in ("code", "message")}
            except Exception:
                pass
            raise HubError(e.code, code, msg, extras)
        except (urllib.error.URLError, TimeoutError, OSError) as e:
            raise HubError(0, "network_error", str(getattr(e, "reason", e)))


class Hub:
    def __init__(self, url, token, hub_instance_id=None, lease_ttl=6.0):
        self.url = url
        self.token = token
        self.hub_instance_id = hub_instance_id
        self.lease_ttl = lease_ttl
        self._t = _Transport(url, token)

    @classmethod
    def discover(cls, path=None):
        path = path or default_hub_file()
        try:
            with open(path, "r", encoding="utf-8") as f:
                d = json.load(f)
        except FileNotFoundError:
            raise DiscoveryError("hub_not_found", f"hub discovery file not found: {path}")
        except Exception as e:
            raise DiscoveryError("invalid_discovery", f"cannot read hub discovery file: {e}")
        url = d.get("url")
        token = d.get("token")
        if not isinstance(url, str) or not url.startswith("http://127.0.0.1:") or not isinstance(token, str):
            raise DiscoveryError("invalid_discovery", "hub discovery fields invalid")
        hub = cls(url, token, d.get("hubInstanceId"), float(d.get("leaseTtlSec", 6.0)))
        try:
            h = hub.health()
        except HubError as e:
            raise DiscoveryError("hub_unreachable", f"hub health failed: {e.code}")
        if h.get("hubInstanceId") != hub.hub_instance_id:
            raise DiscoveryError("hub_mismatch", "discovery file does not match running hub")
        hub.lease_ttl = float(h.get("leaseTtlSec", hub.lease_ttl))
        return hub

    def health(self):
        return self._t.request("GET", "/v1/health", timeout=3.0, auth=False)

    def snapshot(self):
        return self._t.request("GET", "/v1/snapshot", timeout=5.0)

    def provider(self, provider_id, title=None, order=100, instance=None):
        return Provider(self, provider_id, title or provider_id, order, instance or uuid.uuid4().hex)


class Provider:
    def __init__(self, hub: Hub, provider_id: str, title: str, order: int = 100, instance: str | None = None):
        self.hub = hub
        self.id = provider_id
        self.title = title
        self.order = order
        self.instance = instance or uuid.uuid4().hex
        self.lease_epoch = None
        self.layout_revision = 0
        self._state_rev = 0
        self._lease_ttl = hub.lease_ttl or 6.0
        self._send_lock = threading.RLock()
        self._publish_lock = threading.RLock()
        self._stop = threading.Event()
        self._threads = []
        self._on_event = None
        self.lost_error = None
        self._retired = False
        self._closed = False
        self.last_publish = None
        self.total_patches = 0

    def _headers(self, with_epoch=True):
        h = {"X-WCB-Instance": self.instance}
        if with_epoch and self.lease_epoch is not None:
            h["X-WCB-Epoch"] = str(self.lease_epoch)
        return h

    def _req(self, method, path, body=None, timeout=5.0, with_epoch=True):
        return self.hub._t.request(method, "/v1/providers/" + self.id + path, body=body,
                                   headers=self._headers(with_epoch), timeout=timeout)

    def _mark_lost(self, err):
        self.lost_error = err
        self._stop.set()

    def _is_lost_code(self, err):
        return err.status in (401, 404) or err.code in ("superseded", "provider_not_found", "unauthorized")

    def publish(self, slots, wait_for_lease=10.0):
        """Publish manifest. Retries already_claimed until lease becomes available."""
        with self._publish_lock:
            if self._closed:
                raise RuntimeError("provider closed")
            body = {"title": self.title, "order": self.order, "slots": {}}
            for slot, widgets in slots.items():
                body["slots"][slot] = [w.to_dict() if isinstance(w, Slider) else w for w in widgets]
            if self.lease_epoch is not None:
                body["instance"] = self.instance
            deadline = time.monotonic() + max(0.0, float(wait_for_lease))
            while True:
                try:
                    res = self._req("POST", "/publish", body, timeout=5.0,
                                    with_epoch=(self.lease_epoch is not None))
                    break
                except HubError as e:
                    if e.code == "already_claimed" and time.monotonic() < deadline and not self._stop.is_set():
                        wait_ms = e.retry_after_ms if isinstance(e.retry_after_ms, (int, float)) else 250
                        self._stop.wait(min(max(0.05, wait_ms / 1000.0 + 0.05), max(0.05, deadline - time.monotonic())))
                        continue
                    if self._is_lost_code(e):
                        self._mark_lost(e)
                    raise
            self.lease_epoch = int(res["leaseEpoch"])
            self.layout_revision = int(res.get("layoutRevision", res.get("revision", 1)))
            self._lease_ttl = float(res.get("leaseTtlSec", self._lease_ttl))
            self._state_rev = 0
            self.last_publish = res
            self._start_threads()
            return res

    def _start_threads(self):
        if self._threads or self._closed:
            return
        self._stop.clear()
        hb = threading.Thread(target=self._heartbeat_loop, name=f"wcb-hb-{self.id}", daemon=True)
        ev = threading.Thread(target=self._events_loop, name=f"wcb-ev-{self.id}", daemon=True)
        self._threads = [hb, ev]
        hb.start()
        ev.start()

    def on_event(self, fn):
        self._on_event = fn
        return fn

    def _sleep_or_stop(self, seconds):
        return self._stop.wait(max(0.0, seconds))

    def _heartbeat_loop(self):
        interval = max(0.1, min(1.5, self._lease_ttl / 4.0))
        while not self._stop.wait(interval):
            try:
                self._req("POST", "/heartbeat", {}, timeout=4.0)
            except HubError as e:
                if self._is_lost_code(e):
                    self._mark_lost(e)
                    return
                # transient: rate limit / network / etc.
                self._stop.wait(0.25)
            except Exception as e:
                self.lost_error = e

    def heartbeat_once(self):
        with self._send_lock:
            return self._req("POST", "/heartbeat", {}, timeout=4.0)

    def _events_loop(self):
        wait_s = max(0.05, min(1.0, self._lease_ttl / 6.0))
        backoff = 0.05
        while not self._stop.is_set():
            try:
                data = self._req("GET", f"/events?wait={wait_s:.3f}", timeout=wait_s + 3.0)
                backoff = 0.05
            except HubError as e:
                if self._is_lost_code(e):
                    self._mark_lost(e)
                    return
                self._stop.wait(backoff)
                backoff = min(0.5, backoff * 1.5)
                continue
            except Exception:
                self._stop.wait(0.25)
                continue
            for ev in data.get("events", []):
                cb = self._on_event
                if cb is None:
                    continue
                try:
                    cb(Event(seq=ev.get("seq", 0), provider=self.id, widget=ev.get("widget", ""),
                             type=ev.get("type", ""), value=ev.get("value"), ts=ev.get("ts", 0.0)))
                except Exception as e:
                    try:
                        sys.stderr.write(f"wcb event callback error: {e}\n")
                        sys.stderr.flush()
                    except Exception:
                        pass

    def _send_patch(self, updates):
        with self._send_lock:
            if self._closed:
                raise RuntimeError("provider closed")
            if self.lease_epoch is None:
                raise RuntimeError("publish first")
            conflict_retry = True
            rate_retries = 0
            while True:
                rev = self._state_rev + 1
                body = {"layout_revision": self.layout_revision, "revision": rev, "updates": updates}
                try:
                    res = self._req("POST", "/state", body, timeout=5.0)
                    self._state_rev = int(res["revision"])
                    self.total_patches += 1
                    return res
                except HubError as e:
                    if e.code == "rate_limited" and rate_retries < 2:
                        rate_retries += 1
                        ms = e.retry_after_ms if isinstance(e.retry_after_ms, (int, float)) else 1000
                        time.sleep(min(2.0, max(0.02, ms / 1000.0)))
                        continue
                    if e.code in ("revision_conflict", "stale_revision") and conflict_retry:
                        cur = e.current_state_rev
                        if isinstance(cur, int):
                            self._state_rev = cur
                            conflict_retry = False
                            continue
                    if self._is_lost_code(e):
                        self._mark_lost(e)
                    raise

    def patch(self, widget_id, **fields):
        if not fields:
            raise ValueError("patch needs fields")
        return self._send_patch({widget_id: fields})

    def update(self, updates):
        if not isinstance(updates, dict) or not updates:
            raise ValueError("updates must be non-empty dict")
        return self._send_patch(updates)

    def retire(self):
        with self._send_lock:
            res = self._req("POST", "/retire", {}, timeout=4.0)
            self._retired = True
        self._stop.set()
        return res

    def close(self):
        if self._closed:
            return
        cur = threading.current_thread()
        if cur in self._threads:
            raise RuntimeError("close() must not be called from a provider callback")
        self._stop.set()
        self._join_threads()
        self._closed = True

    def _join_threads(self):
        deadline = time.monotonic() + 5.0
        for th in list(self._threads):
            if th is threading.current_thread():
                continue
            left = deadline - time.monotonic()
            if left > 0:
                th.join(timeout=left)
        self._threads = [t for t in self._threads if t.is_alive()]

    def __enter__(self):
        return self

    def __exit__(self, exc_type, exc, tb):
        self.close()
        return False
