"""Authoritative provider/widget state machine for WinControlDeck Hub."""
from collections import OrderedDict, deque
from dataclasses import dataclass, field
from decimal import Decimal
import math
import re
import threading
import time
import uuid

from .constants import (ApiError, LEASE_TTL_DEFAULT, MAX_PROVIDERS, MAX_WIDGETS_TOTAL,
                        MAX_ACTIVE_POLLS_TOTAL, RATE_CAP, RATE_REFILL, EVENT_WAIT_MAX)
from .model import normalize_manifest, validate_patch, quantize_value, format_milli, milli_out, text_ok, is_number

INSTANCE_RE = re.compile(r"^[A-Za-z0-9._-]{1,64}$")
HUB_ID_RE = re.compile(r"^[0-9a-f]{32}$")


@dataclass
class Provider:
    id: str
    title: str
    order: int
    instance: str
    lease_epoch: int = 1
    layout_revision: int = 1
    state_rev: int = 0
    event_epoch: int = 1
    online: bool = True
    last_heartbeat: float = field(default_factory=time.monotonic)
    widgets: OrderedDict = field(default_factory=OrderedDict)
    pending_events: dict = field(default_factory=dict)
    poll_owner: tuple | None = None
    last_state_sig: str | None = None
    last_state_response: dict | None = None
    rate_tokens: float = RATE_CAP
    rate_time: float = field(default_factory=time.monotonic)
    total_requests: int = 0


class HubState:
    def __init__(self, hub_instance_id=None, ttl=LEASE_TTL_DEFAULT, notify=None):
        self.hub_instance_id = hub_instance_id or uuid.uuid4().hex
        self.ttl = float(ttl)
        self.lock = threading.RLock()
        self.cond = threading.Condition(self.lock)
        self.providers = OrderedDict()
        self.snapshot_seq = 0
        self.event_seq = 0
        self.notify = notify
        self.stopping = False
        self.started = time.time()

    # ---------- snapshot / notifications ----------
    def snapshot_locked(self):
        ws = []
        for p in sorted(self.providers.values(), key=lambda x: (x.order, x.id)):
            for w in p.widgets.values():
                if not w["visible"]:
                    continue
                ws.append({
                    "key": f"{p.id}/{w['id']}", "provider": p.id, "title": p.title,
                    "order": p.order, "online": p.online, "id": w["id"], "type": w["type"],
                    "label": w["label"], "glyph": w["glyph"],
                    "min": milli_out(w["min_m"]), "max": milli_out(w["max_m"]),
                    "step": milli_out(w["step_m"]), "value": milli_out(w["value_m"]),
                    "unit": w["unit"], "detail": w["detail"], "detailAuto": w["detail_auto"],
                    "enabled": w["enabled"], "layoutRev": p.layout_revision,
                    "leaseEpoch": p.lease_epoch,
                })
            ws.sort(key=lambda d: (d["provider"], d["id"]))
        return {
            "proto": 1, "hubInstanceId": self.hub_instance_id, "seq": self.snapshot_seq,
            "connected": True, "widgets": ws,
        }

    def _changed_locked(self, force=False):
        self.snapshot_seq += 1
        snap = self.snapshot_locked()
        if self.notify:
            self.notify(snap, self.snapshot_seq, force)
        return self.snapshot_seq

    def _refresh_detail(self, w):
        if w["detail_mode"] == "auto":
            w["detail"] = format_milli(w["value_m"], w["unit"])
            w["detail_auto"] = True
        else:
            w["detail_auto"] = False

    # ---------- auth helpers ----------
    def _get(self, pid):
        p = self.providers.get(pid)
        if p is None:
            raise ApiError(404, "provider_not_found", f"unknown provider {pid}")
        return p

    def _fence(self, p, instance, epoch):
        if instance != p.instance:
            raise ApiError(409, "superseded", "provider instance is not current", leaseEpoch=p.lease_epoch)
        if epoch != p.lease_epoch:
            raise ApiError(409, "superseded", "lease epoch is not current", leaseEpoch=p.lease_epoch)

    @staticmethod
    def check_instance(instance):
        if not isinstance(instance, str) or not INSTANCE_RE.match(instance):
            raise ApiError(422, "invalid_instance", "X-WCB-Instance must be 1..64 [A-Za-z0-9._-]")
        return instance

    def _consume_rate(self, p, now):
        elapsed = max(0.0, now - p.rate_time)
        p.rate_tokens = min(RATE_CAP, p.rate_tokens + elapsed * RATE_REFILL)
        p.rate_time = now
        if p.rate_tokens < 1.0:
            wait_ms = max(1, int(math.ceil((1.0 - p.rate_tokens) / RATE_REFILL * 1000)))
            raise ApiError(429, "rate_limited", "provider write rate exceeded", retryAfterMs=wait_ms, retry_after=1)
        p.rate_tokens -= 1.0

    # ---------- lifecycle ----------
    def publish(self, pid, instance, epoch, body):
        self.check_instance(instance)
        if not isinstance(body, dict):
            raise ApiError(422, "invalid_manifest", "body must be object")
        title = body.get("title", pid)
        if not isinstance(title, str) or not text_ok(title, 1, 32, 128):
            raise ApiError(422, "invalid_title", "title 1..32 chars")
        order = body.get("order", 100)
        if isinstance(order, bool) or not isinstance(order, int) or not (-1000 <= order <= 1000):
            raise ApiError(422, "invalid_order", "order int -1000..1000")
        if "instance" in body and body["instance"] != instance:
            raise ApiError(409, "superseded", "body instance mismatch")
        now = time.monotonic()
        with self.lock:
            p = self.providers.get(pid)
            if p is None:
                if epoch not in (None, 0):
                    raise ApiError(409, "superseded", "no provider exists for epoch")
                if len(self.providers) >= MAX_PROVIDERS:
                    raise ApiError(422, "provider_limit", "provider limit reached")
                widgets = normalize_manifest(body.get("slots", {}), self._total_widgets())
                p = Provider(id=pid, title=title, order=order, instance=instance,
                             last_heartbeat=now, rate_time=now)
                p.widgets = OrderedDict((w["id"], w) for w in widgets)
                self.providers[pid] = p
                self._changed_locked()
                return 201, {"ok": True, "provider": pid, "revision": p.layout_revision,
                             "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
                             "leaseTtlSec": self.ttl, "acceptedWidgets": [w["id"] for w in widgets]}
            if instance != p.instance:
                if epoch not in (None, 0):
                    raise ApiError(409, "superseded", "wrong instance or epoch")
                if p.online or (now - p.last_heartbeat) <= self.ttl:
                    retry_ms = max(1, int(math.ceil((self.ttl - (now - p.last_heartbeat)) * 1000)))
                    raise ApiError(409, "already_claimed", "provider is still online", retryAfterMs=retry_ms)
                # Atomic takeover of expired offline provider.
                self._consume_rate(p, now)
                widgets = normalize_manifest(body.get("slots", {}), self._total_widgets() - len(p.widgets))
                p.instance = instance
                p.title = title
                p.order = order
                p.lease_epoch += 1
                p.layout_revision += 1
                p.state_rev = 0
                p.event_epoch += 1
                p.pending_events.clear()
                p.poll_owner = None
                p.last_state_sig = None
                p.last_state_response = None
                p.widgets = OrderedDict((w["id"], w) for w in widgets)
                p.online = True
                p.last_heartbeat = now
                self.cond.notify_all()
                self._changed_locked()
                return 201, {"ok": True, "provider": pid, "revision": p.layout_revision,
                             "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
                             "leaseTtlSec": self.ttl, "acceptedWidgets": [w["id"] for w in widgets]}
            # same instance
            if epoch != p.lease_epoch:
                raise ApiError(409, "superseded", "lease epoch is not current", leaseEpoch=p.lease_epoch)
            self._consume_rate(p, now)
            widgets = normalize_manifest(body.get("slots", {}), self._total_widgets() - len(p.widgets))
            same_meta = (p.title == title and p.order == order and
                         list(p.widgets.keys()) == [w["id"] for w in widgets] and
                         all(self._widget_def_equal(p.widgets[w["id"]], w) for w in widgets))
            p.last_heartbeat = now
            if same_meta:
                was_online = p.online
                p.online = True
                if was_online:
                    return 200, {"ok": True, "provider": pid, "revision": p.layout_revision,
                                 "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
                                 "leaseTtlSec": self.ttl, "acceptedWidgets": list(p.widgets.keys()), "noop": True}
                self._changed_locked()
                return 200, {"ok": True, "provider": pid, "revision": p.layout_revision,
                             "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
                             "leaseTtlSec": self.ttl, "acceptedWidgets": list(p.widgets.keys()), "noop": True}
            p.title, p.order = title, order
            p.layout_revision += 1
            p.state_rev = 0
            p.event_epoch += 1
            p.last_state_sig = None
            p.last_state_response = None
            p.pending_events.clear()
            p.widgets = OrderedDict((w["id"], w) for w in widgets)
            p.online = True
            self.cond.notify_all()
            self._changed_locked()
            return 200, {"ok": True, "provider": pid, "revision": p.layout_revision,
                         "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
                         "leaseTtlSec": self.ttl, "acceptedWidgets": list(p.widgets.keys())}

    @staticmethod
    def _widget_def_equal(a, b):
        keys = ("id", "type", "label", "glyph", "unit", "detail_mode", "detail", "enabled",
                "visible", "order_index", "min_m", "max_m", "step_m", "value_m")
        return all(a.get(k) == b.get(k) for k in keys)

    def _total_widgets(self):
        return sum(len(p.widgets) for p in self.providers.values())

    def heartbeat(self, pid, instance, epoch):
        self.check_instance(instance)
        now = time.monotonic()
        with self.lock:
            p = self._get(pid)
            self._fence(p, instance, epoch)
            was = p.online
            p.online = True
            p.last_heartbeat = now
            if not was:
                self._changed_locked()
            return {"ok": True, "online": True, "serverTime": time.time(),
                    "leaseTtlSec": self.ttl, "leaseEpoch": p.lease_epoch}

    def retire(self, pid, instance, epoch):
        self.check_instance(instance)
        with self.lock:
            p = self._get(pid)
            self._fence(p, instance, epoch)
            del self.providers[pid]
            self.cond.notify_all()
            self._changed_locked()
            return {"ok": True, "provider": pid, "retired": True}

    def sweep(self):
        """Return True if state changed. Called periodically."""
        now = time.monotonic()
        with self.lock:
            changed = False
            for p in self.providers.values():
                if p.online and (now - p.last_heartbeat) > self.ttl:
                    p.online = False
                    changed = True
            if changed:
                self._changed_locked()
            return changed

    # ---------- state writes ----------
    def apply_state(self, pid, instance, epoch, body):
        self.check_instance(instance)
        if not isinstance(body, dict):
            raise ApiError(422, "invalid_state", "body must be object")
        allowed = {"layout_revision", "revision", "updates"}
        unk = set(body) - allowed
        if unk:
            raise ApiError(422, "unknown_field", f"unknown fields: {sorted(unk)}")
        for k in ("layout_revision", "revision", "updates"):
            if k not in body:
                raise ApiError(422, "missing_field", f"missing {k}")
        lr, rev, updates = body["layout_revision"], body["revision"], body["updates"]
        if isinstance(lr, bool) or not isinstance(lr, int) or lr <= 0:
            raise ApiError(422, "invalid_layout_revision", "layout_revision int > 0")
        if isinstance(rev, bool) or not isinstance(rev, int) or rev <= 0:
            raise ApiError(422, "invalid_revision", "revision int > 0")
        if not isinstance(updates, dict) or not updates:
            raise ApiError(422, "invalid_patch", "updates must be non-empty object")
        now = time.monotonic()
        with self.lock:
            p = self._get(pid)
            self._fence(p, instance, epoch)
            self._consume_rate(p, now)
            if lr != p.layout_revision:
                raise ApiError(409, "stale_layout", "layout_revision does not match",
                               currentStateRev=p.state_rev, currentLayoutRevision=p.layout_revision)
            sig = self._state_signature(updates)
            if rev < p.state_rev:
                raise ApiError(409, "stale_revision", "revision is older than state",
                               currentStateRev=p.state_rev, currentLayoutRevision=p.layout_revision)
            if rev == p.state_rev:
                if p.last_state_sig == sig and p.last_state_response is not None:
                    return dict(p.last_state_response)
                raise ApiError(409, "revision_conflict", "revision already used with different updates",
                               currentStateRev=p.state_rev, currentLayoutRevision=p.layout_revision)
            # Validate all first against copies
            planned = {}
            for wid, fields in updates.items():
                if not isinstance(wid, str) or wid not in p.widgets:
                    raise ApiError(404, "widget_not_found", f"unknown widget {wid}")
                w = p.widgets[wid]
                n = validate_patch(w, fields, now)
                planned[wid] = n
            # Apply atomically
            changed = []
            for wid, n in planned.items():
                w = p.widgets[wid]
                before = (w["value_m"], w["detail"], w["detail_mode"], w["enabled"], w["visible"])
                if "value_m" in n:
                    w["value_m"] = n["value_m"]
                    if w["detail_mode"] == "auto":
                        self._refresh_detail(w)
                if "detail_mode" in n:
                    w["detail_mode"] = n["detail_mode"]
                    w["detail"] = n["detail"] if n["detail"] is not None else format_milli(w["value_m"], w["unit"])
                    w["detail_auto"] = n["detail_mode"] == "auto"
                if "enabled" in n:
                    w["enabled"] = n["enabled"]
                if "visible" in n:
                    w["visible"] = n["visible"]
                self._refresh_detail(w)
                after = (w["value_m"], w["detail"], w["detail_mode"], w["enabled"], w["visible"])
                if before != after:
                    changed.append(wid)
            p.state_rev = rev
            p.last_state_sig = sig
            seq = self._changed_locked()
            resp = {"ok": True, "revision": rev, "changed": changed, "snapshotSeq": seq}
            p.last_state_response = dict(resp)
            return resp

    @staticmethod
    def _state_signature(updates):
        def norm(v):
            if isinstance(v, bool):
                return ("b", v)
            if isinstance(v, (int, float, Decimal)):
                if isinstance(v, Decimal) and not v.is_finite():
                    return ("bad", "nan")
                try:
                    return ("n", str(Decimal(str(v)).normalize()))
                except Exception:
                    return ("bad", "num")
            if v is None:
                return ("null",)
            if isinstance(v, str):
                return ("s", v)
            if isinstance(v, dict):
                return ("o", tuple(sorted((k, norm(x)) for k, x in v.items())))
            return ("x", str(v))
        return repr(norm(updates))

    # ---------- hooks / events ----------
    def on_hook_event(self, obj):
        if not isinstance(obj, dict):
            return False
        if obj.get("proto") != 1 or obj.get("op") != "event":
            return False
        # bool is not valid proto but bool == 1 in Python; exclude explicitly
        if isinstance(obj.get("proto"), bool):
            return False
        hid = obj.get("hubInstanceId")
        pid = obj.get("provider")
        wid = obj.get("widget")
        typ = obj.get("type")
        lr = obj.get("layoutRev")
        ep = obj.get("leaseEpoch")
        val = obj.get("value")
        if hid != self.hub_instance_id or not isinstance(pid, str) or not isinstance(wid, str):
            return False
        if typ not in ("change", "commit") or isinstance(lr, bool) or isinstance(ep, bool):
            return False
        if not isinstance(lr, int) or not isinstance(ep, int):
            return False
        if not is_number(val):
            return False
        # Validate number finite / range through decimal helper
        try:
            from .model import to_milli
            vm = to_milli(val, "value")
        except ApiError:
            return False
        now = time.monotonic()
        with self.lock:
            p = self.providers.get(pid)
            if p is None or p.layout_revision != lr or p.lease_epoch != ep or not p.online:
                return False
            w = p.widgets.get(wid)
            if w is None or w["type"] != "slider":
                return False
            vm = quantize_value(vm, w["min_m"], w["max_m"], w["step_m"])
            self.event_seq += 1
            p.pending_events[wid] = {
                "seq": self.event_seq, "widget": wid, "type": typ,
                "value": milli_out(vm), "valueMilli": vm, "ts": time.time(),
            }
            self.cond.notify_all()
            return True

    def poll_events(self, pid, instance, epoch, wait):
        self.check_instance(instance)
        if not isinstance(wait, (int, float)) or isinstance(wait, bool) or not math.isfinite(wait) or not (0 <= wait <= EVENT_WAIT_MAX):
            raise ApiError(422, "invalid_wait", "wait must be 0..25 seconds")
        deadline = time.monotonic() + float(wait)
        token = uuid.uuid4().hex
        with self.lock:
            p = self._get(pid)
            self._fence(p, instance, epoch)
            if p.poll_owner is not None and p.poll_owner[0] == p.lease_epoch:
                raise ApiError(409, "poll_in_progress", "another events poll is active for this provider", retryAfterMs=100)
            if sum(1 for q in self.providers.values() if q.poll_owner is not None and q.poll_owner[0] == q.lease_epoch) >= MAX_ACTIVE_POLLS_TOTAL:
                raise ApiError(429, "too_many_polls", "too many active event polls", retryAfterMs=250, retry_after=1)
            p.poll_owner = (p.lease_epoch, token)
        try:
            while True:
                with self.lock:
                    p = self.providers.get(pid)
                    if p is None or p.instance != instance or p.lease_epoch != epoch:
                        raise ApiError(409, "superseded", "provider lease changed while polling")
                    if p.pending_events:
                        arr = sorted(p.pending_events.values(), key=lambda e: e["seq"])
                        p.pending_events.clear()
                        cursor = arr[-1]["seq"]
                        out_events = [{"seq": e["seq"], "widget": e["widget"], "type": e["type"],
                                       "value": e["value"], "ts": e["ts"]} for e in arr]
                        return {"events": out_events, "cursor": cursor, "eventEpoch": p.event_epoch}
                    now = time.monotonic()
                    if now >= deadline or self.stopping:
                        return {"events": [], "cursor": self.event_seq, "eventEpoch": p.event_epoch}
                    self.cond.wait(min(deadline - now, 0.25))
        finally:
            with self.lock:
                p = self.providers.get(pid)
                if p is not None and p.poll_owner == (p.lease_epoch, token):
                    p.poll_owner = None

    def force_hook_events_none(self):
        pass

    def debug_snapshot(self):
        with self.lock:
            snap = self.snapshot_locked()
            providers = []
            for p in self.providers.values():
                providers.append({"id": p.id, "title": p.title, "order": p.order,
                                  "online": p.online, "instance": p.instance,
                                  "leaseEpoch": p.lease_epoch, "layoutRevision": p.layout_revision,
                                  "stateRev": p.state_rev, "eventEpoch": p.event_epoch,
                                  "pendingEvents": len(p.pending_events),
                                  "widgets": list(p.widgets.keys())})
            return {"snapshot": snap, "providers": providers, "snapshotSeq": self.snapshot_seq,
                    "eventSeq": self.event_seq, "ttl": self.ttl}
