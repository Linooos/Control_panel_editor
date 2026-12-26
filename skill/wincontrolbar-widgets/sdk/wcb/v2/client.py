"""Stdlib-only HTTP client for the WinControlDeck v2 Hub.

Only discovery/health, the Provider manifest/state/heartbeat/events/retire
surface, and the optional read-only catalog helper are exposed. Catalog
contents and reloads cannot be written through this SDK.
"""
from __future__ import annotations

import http.client
import json
import math
import os
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from dataclasses import dataclass
from typing import Any, Callable, Mapping, Optional, Sequence

from .errors import DiscoveryError, HubError
from .models import Button, Row, Tile


class _NoRedirect(urllib.request.HTTPRedirectHandler):
    """Never forward a bearer token through a redirect."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


# ProxyHandler({}) disables environment and system proxies for every request.
_OPENER = urllib.request.build_opener(
    urllib.request.ProxyHandler({}),
    _NoRedirect(),
)
_USER_AGENT = "wcb-sdk/2.0"


def default_hub_file() -> str:
    """Return the v2 discovery file (separate from the frozen v1 directory)."""
    path = os.environ.get("WCB_V2_HUB_FILE")
    if path:
        return path
    base = os.environ.get("LOCALAPPDATA") or os.path.join(
        os.path.expanduser("~"), "AppData", "Local"
    )
    return os.path.join(base, "WinControlBarDeck", "v2", "hub.json")


def _is_int(value: Any) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def _is_number(value: Any) -> bool:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return False
    return not isinstance(value, float) or math.isfinite(value)


def _normalize_loopback_url(url: Any) -> str:
    if not isinstance(url, str) or not url:
        raise ValueError("url must be a non-empty string")
    try:
        p = urllib.parse.urlsplit(url)
        port = p.port
    except ValueError as e:
        raise ValueError(f"invalid hub url: {e}") from None
    if (
        p.scheme != "http"
        or p.hostname != "127.0.0.1"
        or port is None
        or p.username is not None
        or p.password is not None
        or p.path not in ("", "/")
        or p.query
        or p.fragment
    ):
        raise ValueError("hub url must be http://127.0.0.1:<port>")
    return f"http://127.0.0.1:{port}"


class _Transport:
    """Small JSON-over-HTTP transport with proxy bypass and structured errors."""

    def __init__(self, url: str, token: str) -> None:
        self.url = url.rstrip("/")
        self.token = token

    def request(
        self,
        method: str,
        path: str,
        body: Any = None,
        headers: Optional[Mapping[str, str]] = None,
        timeout: float = 5.0,
        auth: bool = True,
    ) -> Any:
        hdrs = {"Accept": "application/json", "User-Agent": _USER_AGENT}
        if auth:
            hdrs["Authorization"] = "Bearer " + self.token
        if headers:
            hdrs.update(headers)
        data: Optional[bytes] = None
        if body is not None:
            data = json.dumps(
                body,
                ensure_ascii=False,
                separators=(",", ":"),
                allow_nan=False,
            ).encode("utf-8")
            hdrs["Content-Type"] = "application/json"
        req = urllib.request.Request(
            self.url + path, data=data, headers=hdrs, method=method
        )
        try:
            with _OPENER.open(req, timeout=timeout) as resp:
                raw = resp.read()
                status = int(getattr(resp, "status", 200))
        except urllib.error.HTTPError as e:
            raw_err = b""
            try:
                raw_err = e.read()
            except Exception:
                pass
            finally:
                try:
                    e.close()
                except Exception:
                    pass
            code = "http_error"
            msg = str(e)
            extras: dict[str, Any] = {}
            try:
                parsed = json.loads(raw_err.decode("utf-8"))
                err = parsed.get("error") if isinstance(parsed, dict) else None
                if isinstance(err, dict):
                    code = str(err.get("code", code))
                    msg = str(err.get("message", msg))
                    extras = {
                        k: v for k, v in err.items() if k not in ("code", "message")
                    }
            except Exception:
                pass
            raise HubError(int(e.code or 0), code, msg, extras) from None
        except (
            urllib.error.URLError,
            TimeoutError,
            OSError,
            http.client.HTTPException,
        ) as e:
            reason = getattr(e, "reason", e)
            raise HubError(0, "network_error", str(reason)) from None
        if not raw:
            return {}
        try:
            return json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as e:
            raise HubError(status, "invalid_response", f"invalid JSON response: {e}") from None


@dataclass(frozen=True)
class Event:
    """One provider event; absent values remain ``None`` (never fabricated)."""

    seq: int
    provider: str
    row: Optional[str]
    item: str
    type: str
    value: Optional[float] = None
    ts: float = 0.0
    tile: Optional[str] = None

    @property
    def slot(self) -> str:
        """Alias for the row item/slot name used by some callers."""
        return self.item


class Hub:
    """Connection to one v2 Hub instance."""

    def __init__(
        self,
        url: str,
        token: str,
        hub_instance_id: Optional[str] = None,
        lease_ttl: float = 6.0,
    ) -> None:
        self.url = _normalize_loopback_url(url)
        if not isinstance(token, str) or not token:
            raise ValueError("token must be a non-empty string")
        if hub_instance_id is not None and (
            not isinstance(hub_instance_id, str) or not hub_instance_id
        ):
            raise ValueError("hub_instance_id must be a non-empty string or None")
        if not _is_number(lease_ttl) or float(lease_ttl) <= 0:
            raise ValueError("lease_ttl must be a positive number")
        self.token = token
        self.hub_instance_id = hub_instance_id
        self.lease_ttl = float(lease_ttl)
        self._t = _Transport(self.url, token)

    @classmethod
    def discover(cls, path: Optional[os.PathLike[str] | str] = None) -> "Hub":
        """Load an ``api: 2`` discovery file and verify the live Hub health."""
        file_path = os.fspath(path) if path is not None else default_hub_file()
        try:
            with open(file_path, "r", encoding="utf-8") as f:
                d = json.load(f)
        except FileNotFoundError:
            raise DiscoveryError(
                "hub_not_found", f"hub discovery file not found: {file_path}"
            ) from None
        except (OSError, UnicodeError, json.JSONDecodeError, ValueError) as e:
            raise DiscoveryError(
                "invalid_discovery", f"cannot read hub discovery file: {e}"
            ) from None
        if not isinstance(d, dict):
            raise DiscoveryError("invalid_discovery", "discovery file must be an object")
        if not _is_int(d.get("api")) or d.get("api") != 2:
            raise DiscoveryError("invalid_discovery", "discovery file api must be 2")
        url = d.get("url")
        token = d.get("token")
        hub_instance_id = d.get("hubInstanceId")
        if not isinstance(token, str) or not token:
            raise DiscoveryError("invalid_discovery", "discovery token is invalid")
        if not isinstance(hub_instance_id, str) or not hub_instance_id:
            raise DiscoveryError(
                "invalid_discovery", "discovery hubInstanceId is invalid"
            )
        lease_ttl = d.get("leaseTtlSec", 6.0)
        if not _is_number(lease_ttl) or float(lease_ttl) <= 0:
            raise DiscoveryError(
                "invalid_discovery", "discovery leaseTtlSec is invalid"
            )
        try:
            hub = cls(url, token, hub_instance_id, float(lease_ttl))
        except (TypeError, ValueError) as e:
            raise DiscoveryError("invalid_discovery", str(e)) from None
        try:
            h = hub.health()
        except HubError as e:
            raise DiscoveryError(
                "hub_unreachable", f"hub health failed: {e.code}"
            ) from None
        if not isinstance(h, dict):
            raise DiscoveryError("invalid_discovery", "health response must be an object")
        if not _is_int(h.get("api")) or h.get("api") != 2:
            raise DiscoveryError("api_mismatch", "hub health api must be 2")
        ttl = h.get("leaseTtlSec", hub.lease_ttl)
        if _is_number(ttl) and float(ttl) > 0:
            hub.lease_ttl = float(ttl)
        return hub

    def health(self) -> dict[str, Any]:
        """Unauthenticated ``GET /v2/health``."""
        return self._t.request("GET", "/v2/health", timeout=3.0, auth=False)

    def catalog(self) -> dict[str, Any]:
        """Read-only ``GET /v2/catalog`` (there is no catalog write helper)."""
        return self._t.request("GET", "/v2/catalog", timeout=5.0)

    def provider(
        self,
        provider_id: str,
        title: Optional[str] = None,
        order: int = 100,
        instance: Optional[str] = None,
    ) -> "Provider":
        if not isinstance(provider_id, str) or not provider_id:
            raise ValueError("provider_id must be a non-empty string")
        return Provider(
            self,
            provider_id,
            provider_id if title is None else title,
            order,
            instance or uuid.uuid4().hex,
        )


class Provider:
    """One publisher lease against a v2 Hub."""

    def __init__(
        self,
        hub: Hub,
        provider_id: str,
        title: str,
        order: int = 100,
        instance: Optional[str] = None,
    ) -> None:
        self.hub = hub
        self.id = provider_id
        self.title = title
        self.order = order
        self.instance = instance or uuid.uuid4().hex
        self.lease_epoch: Optional[int] = None
        self.layout_revision = 0
        self._state_rev = 0
        self._lease_ttl = hub.lease_ttl or 6.0
        self._send_lock = threading.RLock()
        self._publish_lock = threading.RLock()
        self._stop = threading.Event()
        self._threads: list[threading.Thread] = []
        self._on_event: Optional[Callable[[Event], Any]] = None
        self.lost_error: Optional[HubError] = None
        self._retired = False
        self._retire_result: Any = None
        self._closed = False
        self._closing = False
        self.last_publish: Any = None
        self.total_patches = 0

    @property
    def state_rev(self) -> int:
        return self._state_rev

    @property
    def retired(self) -> bool:
        return self._retired

    def _ensure_open(self) -> None:
        if self._closed or self._closing:
            raise RuntimeError("provider closed")
        if self._retired:
            raise RuntimeError("provider retired")

    def _headers(self, with_epoch: bool = True) -> dict[str, str]:
        h = {"X-WCB-Instance": self.instance}
        if with_epoch and self.lease_epoch is not None:
            h["X-WCB-Epoch"] = str(self.lease_epoch)
        return h

    def _req(
        self,
        method: str,
        path: str,
        body: Any = None,
        timeout: float = 5.0,
        with_epoch: bool = True,
    ) -> Any:
        provider_path = "/v2/providers/" + urllib.parse.quote(self.id, safe="") + path
        return self.hub._t.request(
            method,
            provider_path,
            body=body,
            headers=self._headers(with_epoch),
            timeout=timeout,
        )

    def _mark_lost(self, err: HubError) -> None:
        if self.lost_error is None:
            self.lost_error = err
        self._stop.set()

    def _is_lost_code(self, err: HubError) -> bool:
        return err.status in (401, 404) or err.code in (
            "superseded",
            "provider_not_found",
            "unauthorized",
        )

    def _start_threads(self) -> None:
        if self._closed or self._closing or self._retired or self.lost_error is not None:
            return
        if any(t.is_alive() for t in self._threads):
            return
        self._stop.clear()
        hb = threading.Thread(
            target=self._heartbeat_loop,
            name=f"wcb2-hb-{self.id}",
            daemon=True,
        )
        ev = threading.Thread(
            target=self._events_loop,
            name=f"wcb2-ev-{self.id}",
            daemon=True,
        )
        self._threads = [hb, ev]
        hb.start()
        ev.start()

    def on_event(self, fn: Optional[Callable[[Event], Any]]) -> Optional[Callable[[Event], Any]]:
        """Register (or clear) the event callback; usable as a decorator."""
        if fn is not None and not callable(fn):
            raise TypeError("event callback must be callable or None")
        self._on_event = fn
        return fn

    def publish(
        self,
        rows: Optional[Sequence[Row]] = None,
        tiles: Optional[Sequence[Tile]] = None,
        wait_for_lease: float = 10.0,
    ) -> dict[str, Any]:
        """Publish a v2 manifest, waiting through ``already_claimed`` as needed."""
        if rows is None:
            rows = []
        if tiles is None:
            tiles = []
        if not isinstance(rows, (list, tuple)):
            raise TypeError("rows must be a sequence of Row objects")
        if not isinstance(tiles, (list, tuple)):
            raise TypeError("tiles must be a sequence of Tile objects")
        row_wire = []
        for row in rows:
            if not isinstance(row, Row):
                raise TypeError("rows must contain Row objects")
            row_wire.append(row.to_dict())
        tile_wire = []
        for tile in tiles:
            if not isinstance(tile, Tile):
                raise TypeError("tiles must contain Tile objects")
            tile_wire.append(tile.to_dict())
        wait_for_lease = float(wait_for_lease)
        if not math.isfinite(wait_for_lease):
            raise ValueError("wait_for_lease must be finite")

        with self._publish_lock:
            self._ensure_open()
            if self.lost_error is not None:
                raise RuntimeError("provider lost")
            body = {
                "title": self.title,
                "order": self.order,
                "rows": row_wire,
                "tiles": tile_wire,
            }
            deadline = time.monotonic() + max(0.0, wait_for_lease)
            while True:
                self._ensure_open()
                try:
                    res = self._req(
                        "POST",
                        "/publish",
                        body,
                        timeout=5.0,
                        with_epoch=(self.lease_epoch is not None),
                    )
                    break
                except HubError as e:
                    if e.code == "already_claimed" and time.monotonic() < deadline:
                        remaining = deadline - time.monotonic()
                        retry_ms = e.retry_after_ms
                        if retry_ms is None:
                            retry_ms = 250.0
                        delay = max(0.05, retry_ms / 1000.0 + 0.05)
                        if self._stop.wait(min(delay, remaining)) and (
                            self._closed or self._closing or self._retired
                        ):
                            self._ensure_open()
                        continue
                    if self._is_lost_code(e):
                        self._mark_lost(e)
                    raise
            try:
                epoch = int(res["leaseEpoch"])
                layout_rev = int(
                    res.get("layoutRevision", res.get("layout_revision", 1))
                )
                state_rev = int(res.get("stateRev", res.get("state_revision", 0)))
                ttl = float(res.get("leaseTtlSec", self._lease_ttl))
            except (TypeError, ValueError, KeyError) as e:
                raise HubError(
                    self._last_status(res), "invalid_response", f"invalid publish response: {e}"
                ) from None
            if not math.isfinite(ttl) or ttl <= 0:
                ttl = self._lease_ttl
            self.lease_epoch = epoch
            self.layout_revision = layout_rev
            self._state_rev = state_rev
            self._lease_ttl = ttl
            self.last_publish = res
            # Button enabled is state rather than manifest props on the v2
            # wire. Apply initial disabled buttons in one atomic state patch.
            disabled_rows: dict[str, dict[str, dict[str, bool]]] = {}
            for row in rows:
                for item in row.items:
                    if isinstance(item, Button) and not item.enabled:
                        disabled_rows.setdefault(row.id, {})[item.slot] = {
                            "enabled": False
                        }
            if disabled_rows and not (isinstance(res, Mapping) and res.get("noop") is True):
                self._send_patch(rows=disabled_rows)
            self._start_threads()
            return res

    @staticmethod
    def _last_status(res: Any) -> int:
        return 200 if isinstance(res, dict) else 0

    def _sleep_or_stop(self, seconds: float) -> bool:
        return self._stop.wait(max(0.0, seconds))

    def heartbeat_once(self) -> Any:
        with self._send_lock:
            self._ensure_open()
            if self.lost_error is not None and self._stop.is_set():
                raise self.lost_error
            return self._req("POST", "/heartbeat", {}, timeout=4.0)

    def _heartbeat_loop(self) -> None:
        interval = max(0.1, min(1.5, self._lease_ttl / 4.0))
        while not self._stop.wait(interval):
            try:
                self.heartbeat_once()
            except HubError as e:
                if self._is_lost_code(e):
                    self._mark_lost(e)
                    return
                self._stop.wait(0.25)
            except RuntimeError:
                return
            except Exception as e:
                if self.lost_error is None:
                    self.lost_error = HubError(0, "heartbeat_error", str(e))
                self._stop.wait(0.25)

    def _events_loop(self) -> None:
        wait_s = max(0.05, min(1.0, self._lease_ttl / 6.0))
        backoff = 0.05
        while not self._stop.is_set():
            try:
                data = self._req(
                    "GET",
                    f"/events?wait={wait_s:.3f}",
                    timeout=wait_s + 3.0,
                )
                backoff = 0.05
            except HubError as e:
                if self._is_lost_code(e):
                    self._mark_lost(e)
                    return
                self._stop.wait(backoff)
                backoff = min(0.5, backoff * 1.5)
                continue
            except Exception as e:
                try:
                    sys.stderr.write(f"wcb.v2 events transport error: {e}\n")
                    sys.stderr.flush()
                except Exception:
                    pass
                self._stop.wait(0.25)
                continue
            raw_events = data.get("events", []) if isinstance(data, Mapping) else []
            if not isinstance(raw_events, list):
                continue
            for raw in raw_events:
                if self._stop.is_set():
                    return
                if not isinstance(raw, Mapping):
                    continue
                cb = self._on_event
                if cb is None:
                    continue
                try:
                    ev = self._parse_event(raw)
                    cb(ev)
                except Exception as e:
                    try:
                        sys.stderr.write(f"wcb.v2 event callback error: {e}\n")
                        sys.stderr.flush()
                    except Exception:
                        pass

    def _parse_event(self, raw: Mapping[str, Any]) -> Event:
        seq_raw = raw.get("seq", 0)
        seq = int(seq_raw) if _is_number(seq_raw) else 0
        ts_raw = raw.get("ts", 0.0)
        ts = float(ts_raw) if _is_number(ts_raw) else 0.0
        provider = raw.get("provider")
        if not isinstance(provider, str) or not provider:
            provider = self.id
        row_raw = raw.get("row")
        row = row_raw if isinstance(row_raw, str) else None
        tile_raw = raw.get("tile")
        tile = tile_raw if isinstance(tile_raw, str) else None
        item = raw.get("slot", raw.get("item", ""))
        if not isinstance(item, str):
            item = ""
        typ = raw.get("type", "")
        if not isinstance(typ, str):
            typ = ""
        value = raw.get("value") if "value" in raw else None
        if value is not None and not _is_number(value):
            value = None
        return Event(
            seq=seq,
            provider=provider,
            row=row,
            item=item,
            type=typ,
            value=value,
            ts=ts,
            tile=tile,
        )

    def _send_patch(
        self,
        rows: Optional[dict[str, Any]] = None,
        tiles: Optional[dict[str, Any]] = None,
    ) -> Any:
        with self._send_lock:
            self._ensure_open()
            if self.lease_epoch is None:
                raise RuntimeError("publish first")
            if self.lost_error is not None:
                raise self.lost_error
            conflict_retry = True
            rate_retries = 0
            while True:
                rev = self._state_rev + 1
                body: dict[str, Any] = {
                    "layoutRev": self.layout_revision,
                    "stateRev": rev,
                }
                if rows is not None:
                    body["rows"] = rows
                if tiles is not None:
                    body["tiles"] = tiles
                try:
                    res = self._req("POST", "/state", body, timeout=5.0)
                    new_rev = rev
                    if isinstance(res, Mapping):
                        if "stateRev" in res:
                            new_rev = int(res["stateRev"])
                    self._state_rev = new_rev
                    self.total_patches += 1
                    return res
                except HubError as e:
                    if e.code == "rate_limited" and rate_retries < 2:
                        rate_retries += 1
                        ms = e.retry_after_ms
                        if ms is None:
                            ms = 1000.0
                        time.sleep(min(2.0, max(0.02, ms / 1000.0)))
                        continue
                    if e.code in ("revision_conflict", "stale_revision"):
                        cur = e.current_state_rev
                        if cur is not None and cur >= 0:
                            self._state_rev = cur
                            if conflict_retry:
                                conflict_retry = False
                                continue
                    if self._is_lost_code(e):
                        self._mark_lost(e)
                    raise

    def patch(self, row_id: str, slot: str, **fields: Any) -> Any:
        """Patch one row slot; e.g. slider ``value``/``enabled`` or text ``text``."""
        if not isinstance(row_id, str) or not row_id:
            raise ValueError("row_id must be a non-empty string")
        if not isinstance(slot, str) or not slot:
            raise ValueError("slot must be a non-empty string")
        if not fields:
            raise ValueError("patch needs fields")
        return self._send_patch(rows={row_id: {slot: dict(fields)}})

    def patch_tile(self, tile_id: str, **fields: Any) -> Any:
        """Patch a toggle tile's authoritative ``active`` state."""
        if not isinstance(tile_id, str) or not tile_id:
            raise ValueError("tile_id must be a non-empty string")
        if not fields:
            raise ValueError("patch needs fields")
        return self._send_patch(tiles={tile_id: dict(fields)})

    def retire(self) -> Any:
        """Retire the active lease; repeated calls return the stored result."""
        with self._send_lock:
            if self._closed or self._closing:
                raise RuntimeError("provider closed")
            if self._retired:
                return self._retire_result
            self._ensure_open()
            if self.lease_epoch is None:
                raise RuntimeError("publish first")
            if self.lost_error is not None:
                raise self.lost_error
            try:
                res = self._req("POST", "/retire", {}, timeout=4.0)
            except HubError as e:
                if self._is_lost_code(e):
                    self._mark_lost(e)
                raise
            self._retire_result = res
            self._retired = True
        self._stop.set()
        return res

    def close(self) -> None:
        """Stop local threads without retiring the provider; safe to repeat."""
        if self._closed:
            return
        if threading.current_thread() in self._threads:
            raise RuntimeError("close() must not be called from a provider callback")
        self._closing = True
        self._stop.set()
        self._join_threads()
        self._closed = True

    def _join_threads(self) -> None:
        deadline = time.monotonic() + 5.0
        for th in list(self._threads):
            if th is threading.current_thread():
                continue
            left = deadline - time.monotonic()
            if left > 0:
                th.join(timeout=left)
        self._threads = [t for t in self._threads if t.is_alive()]

    def __enter__(self) -> "Provider":
        return self

    def __exit__(self, exc_type, exc, tb) -> bool:
        self.close()
        return False
