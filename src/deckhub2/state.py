"""Authoritative v2 provider / row / tile state machine for deckhub2."""
from __future__ import annotations

from collections import OrderedDict, deque
from dataclasses import dataclass, field
from decimal import Decimal
import copy
import math
import re
import threading
import time
import uuid

from .catalog import CatalogSnapshot
from .constants import (
    ApiError, EVENT_WAIT_MAX, INSTANCE_RE, LEASE_TTL_DEFAULT, MAX_ACTIVE_POLLS_TOTAL,
    MAX_DISCRETE_PENDING, MAX_DISCRETE_SLOTS_TOTAL, MAX_DISCRETE_SLOT_FIFO,
    MAX_PRIMITIVES_TOTAL, MAX_PROVIDERS, MAX_ROWS_TOTAL, MAX_SLIDER_SLOTS_TOTAL,
    MAX_TILES_TOTAL, PROTO, RATE_CAP, RATE_REFILL, SCHEMA_VERSION, TOGGLE_KINDS,
)
from .model import (
    count_row_discrete_slots, count_slider_slots, count_tile_discrete_slots,
    find_item, is_number, milli_out, normalize_rows, normalize_tiles, quantize_value,
    slider_bounds, text_ok, to_milli, validate_state_patches,
)

INSTANCE_RE_C = re.compile(INSTANCE_RE)
_MAX_RETIRED_TOMBSTONES = 256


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
    rows: OrderedDict = field(default_factory=OrderedDict)
    tiles: OrderedDict = field(default_factory=OrderedDict)
    slider_pending: dict = field(default_factory=dict)
    discrete: OrderedDict = field(default_factory=OrderedDict)
    poll_owner: tuple | None = None
    last_state_sig: str | None = None
    last_state_response: dict | None = None
    rate_tokens: float = RATE_CAP
    rate_time: float = field(default_factory=time.monotonic)
    total_requests: int = 0
    total_dropped: int = 0
    rejected_events: int = 0


class HubState:
    def __init__(self, hub_instance_id=None, ttl=LEASE_TTL_DEFAULT, notify=None, catalog=None):
        self.hub_instance_id = hub_instance_id or uuid.uuid4().hex
        self.ttl = float(ttl)
        self.lock = threading.RLock()
        self.cond = threading.Condition(self.lock)
        self.providers: OrderedDict = OrderedDict()
        self.retired: OrderedDict = OrderedDict()
        self.snapshot_seq = 0
        self.event_seq = 0
        self.notify = notify
        self.stopping = False
        self.started = time.time()
        self.catalog: CatalogSnapshot | None = catalog if isinstance(catalog, CatalogSnapshot) else None
        self.total_rejected_events = 0

    @property
    def catalog_available(self):
        return self.catalog is not None

    # ------------------------------------------------------------------ snapshot
    @staticmethod
    def _public_item(item):
        return copy.deepcopy(item)

    def _public_row(self, p, row):
        return {
            "provider": p.id, "title": p.title, "order": p.order, "online": p.online,
            "id": row["id"], "template": row["template"],
            "items": [self._public_item(it) for it in row["items"]],
            "layoutRev": p.layout_revision, "leaseEpoch": p.lease_epoch,
        }

    def _public_tile(self, p, tile):
        d = {
            "provider": p.id, "providerTitle": p.title, "title": tile["title"],
            "order": p.order, "online": p.online, "id": tile["id"],
            "kind": tile["kind"], "glyph": tile["glyph"],
        }
        if tile["kind"] in TOGGLE_KINDS:
            d["active"] = bool(tile["state"]["active"])
        d["layoutRev"] = p.layout_revision
        d["leaseEpoch"] = p.lease_epoch
        return d

    def snapshot_locked(self):
        rows = []
        tiles = []
        for p in sorted(self.providers.values(), key=lambda x: (x.order, x.id)):
            for row in p.rows.values():
                rows.append(self._public_row(p, row))
            for tile in sorted(p.tiles.values(), key=lambda t: t["id"]):
                tiles.append(self._public_tile(p, tile))
        cat = self.catalog
        return {
            "proto": PROTO, "schemaVersion": SCHEMA_VERSION,
            "catalogVersion": cat.catalog_version if cat is not None else None,
            "catalogHash": cat.catalog_hash if cat is not None else None,
            "hubInstanceId": self.hub_instance_id, "seq": self.snapshot_seq,
            "connected": True, "rows": rows, "tiles": tiles,
        }

    def current_snapshot(self):
        with self.lock:
            return self.snapshot_locked(), self.snapshot_seq

    def _changed_locked(self, force=False):
        self.snapshot_seq += 1
        snap = self.snapshot_locked()
        if self.notify:
            self.notify(snap, self.snapshot_seq, force)
        return self.snapshot_seq

    # ------------------------------------------------------------------ helpers
    @staticmethod
    def _get_provider(providers, pid):
        p = providers.get(pid)
        if p is None:
            raise ApiError(404, "provider_not_found", "unknown provider")
        return p

    @staticmethod
    def _fence(p, instance, epoch):
        if instance != p.instance:
            raise ApiError(409, "superseded", "provider instance is not current", leaseEpoch=p.lease_epoch)
        if epoch != p.lease_epoch:
            raise ApiError(409, "superseded", "lease epoch is not current", leaseEpoch=p.lease_epoch)

    @staticmethod
    def check_instance(instance):
        if not isinstance(instance, str) or not INSTANCE_RE_C.fullmatch(instance):
            raise ApiError(422, "invalid_instance", "X-WCB-Instance must be 1..64 [A-Za-z0-9._-]")
        return instance

    def _consume_rate(self, p, now):
        elapsed = max(0.0, now - p.rate_time)
        p.rate_tokens = min(RATE_CAP, p.rate_tokens + elapsed * RATE_REFILL)
        p.rate_time = now
        if p.rate_tokens < 1.0:
            wait_ms = max(1, int(math.ceil((1.0 - p.rate_tokens) / RATE_REFILL * 1000)))
            raise ApiError(429, "rate_limited", "provider write rate exceeded",
                           retryAfterMs=wait_ms, retry_after=1)
        p.rate_tokens -= 1.0

    @staticmethod
    def _clear_pending_locked(p):
        p.slider_pending.clear()
        p.discrete.clear()

    def _discrete_total_locked(self):
        return sum(len(q) for p in self.providers.values() for q in p.discrete.values())

    @staticmethod
    def _provider_row_counts(p):
        rows = list(p.rows.values())
        return count_slider_slots(rows), count_row_discrete_slots(rows) + count_tile_discrete_slots(p.tiles.values())

    def _check_quotas_excluding(self, old, rows, tiles):
        others = [p for p in self.providers.values() if p is not old]
        other_rows = sum(len(p.rows) for p in others)
        other_items = sum(len(r["items"]) for p in others for r in p.rows.values())
        other_tiles = sum(len(p.tiles) for p in others)
        other_slider = sum(self._provider_row_counts(p)[0] for p in others)
        other_discrete = sum(self._provider_row_counts(p)[1] for p in others)
        new_rows = len(rows)
        new_items = sum(len(r["items"]) for r in rows)
        new_tiles = len(tiles)
        new_slider = count_slider_slots(rows)
        new_discrete = count_row_discrete_slots(rows) + count_tile_discrete_slots(tiles)
        if other_rows + new_rows > MAX_ROWS_TOTAL:
            raise ApiError(422, "row_limit", f"at most {MAX_ROWS_TOTAL} rows in total")
        if other_tiles + new_tiles > MAX_TILES_TOTAL:
            raise ApiError(422, "tile_limit", f"at most {MAX_TILES_TOTAL} tiles in total")
        if other_slider + new_slider > MAX_SLIDER_SLOTS_TOTAL:
            raise ApiError(422, "slider_slot_limit", f"at most {MAX_SLIDER_SLOTS_TOTAL} slider slots in total")
        if other_discrete + new_discrete > MAX_DISCRETE_SLOTS_TOTAL:
            raise ApiError(422, "discrete_slot_limit", f"at most {MAX_DISCRETE_SLOTS_TOTAL} discrete slots in total")
        if other_items + new_items > MAX_PRIMITIVES_TOTAL:
            raise ApiError(422, "primitive_limit", f"at most {MAX_PRIMITIVES_TOTAL} primitives in total")

    def _publish_response(self, p, noop=False):
        r = {
            "ok": True, "provider": p.id, "revision": p.layout_revision,
            "layoutRevision": p.layout_revision, "leaseEpoch": p.lease_epoch,
            "leaseTtlSec": self.ttl, "stateRev": p.state_rev,
            "acceptedRows": list(p.rows.keys()), "acceptedTiles": list(p.tiles.keys()),
        }
        if noop:
            r["noop"] = True
        return r

    # ------------------------------------------------------------------ lifecycle
    def publish(self, pid, instance, epoch, body):
        self.check_instance(instance)
        if self.catalog is None:
            raise ApiError(503, "catalog_unavailable", "no valid catalog snapshot is loaded")
        if not isinstance(body, dict):
            raise ApiError(422, "invalid_manifest", "body must be an object")
        for k in body:
            if k not in ("title", "order", "rows", "tiles", "instance"):
                raise ApiError(422, "unknown_field", f"unknown publish field: {k!r}")
        title = body.get("title", pid)
        if not isinstance(title, str) or not text_ok(title, 1, 32, 128):
            raise ApiError(422, "invalid_title", "title must be 1..32 characters / 128 bytes")
        order = body.get("order", 100)
        if isinstance(order, bool) or not isinstance(order, int) or not (-1000 <= order <= 1000):
            raise ApiError(422, "invalid_order", "order must be an integer in -1000..1000")
        if "instance" in body and body["instance"] != instance:
            raise ApiError(409, "superseded", "body instance mismatch")
        if "rows" not in body:
            raise ApiError(422, "missing_field", "rows is required")
        rows_raw = body["rows"]
        tiles_raw = body.get("tiles", [])
        now = time.monotonic()
        with self.lock:
            p = self.providers.get(pid)
            if p is None:
                if epoch not in (None, 0):
                    raise ApiError(409, "superseded", "no provider exists for epoch")
                if len(self.providers) >= MAX_PROVIDERS:
                    raise ApiError(422, "provider_limit", f"at most {MAX_PROVIDERS} providers")
                rows = normalize_rows(self.catalog, rows_raw)
                tiles = sorted(normalize_tiles(tiles_raw), key=lambda t: t["id"])
                self._check_quotas_excluding(None, rows, tiles)
                p = Provider(id=pid, title=title, order=order, instance=instance,
                             last_heartbeat=now, rate_time=now)
                p.rows = OrderedDict((r["id"], r) for r in rows)
                p.tiles = OrderedDict((t["id"], t) for t in tiles)
                self.providers[pid] = p
                self.retired.pop(pid, None)
                self._changed_locked()
                return 201, self._publish_response(p, noop=False)
            if instance != p.instance:
                if epoch not in (None, 0):
                    raise ApiError(409, "superseded", "wrong instance or epoch", leaseEpoch=p.lease_epoch)
                elapsed = now - p.last_heartbeat
                if elapsed <= self.ttl:
                    retry_ms = max(1, int(math.ceil((self.ttl - elapsed) * 1000)))
                    raise ApiError(409, "already_claimed", "provider is still online", retryAfterMs=retry_ms)
                # Atomic takeover of an expired lease: bump fencing and clear all old queues.
                self._consume_rate(p, now)
                rows = normalize_rows(self.catalog, rows_raw)
                tiles = sorted(normalize_tiles(tiles_raw), key=lambda t: t["id"])
                self._check_quotas_excluding(p, rows, tiles)
                p.instance = instance
                p.title = title
                p.order = order
                p.lease_epoch += 1
                p.layout_revision += 1
                p.state_rev = 0
                p.event_epoch += 1
                self._clear_pending_locked(p)
                p.poll_owner = None
                p.last_state_sig = None
                p.last_state_response = None
                p.rows = OrderedDict((r["id"], r) for r in rows)
                p.tiles = OrderedDict((t["id"], t) for t in tiles)
                p.online = True
                p.last_heartbeat = now
                self.cond.notify_all()
                self._changed_locked()
                return 201, self._publish_response(p, noop=False)
            # Same provider instance: epoch is mandatory and must be current.
            if epoch != p.lease_epoch:
                raise ApiError(409, "superseded", "lease epoch is not current", leaseEpoch=p.lease_epoch)
            self._consume_rate(p, now)
            rows = normalize_rows(self.catalog, rows_raw)
            tiles = sorted(normalize_tiles(tiles_raw), key=lambda t: t["id"])
            self._check_quotas_excluding(p, rows, tiles)
            same_meta = (
                p.title == title and p.order == order
                and list(p.rows.keys()) == [r["id"] for r in rows]
                and list(p.tiles.keys()) == [t["id"] for t in tiles]
                and all(p.rows[r["id"]] == r for r in rows)
                and all(p.tiles[t["id"]] == t for t in tiles)
            )
            p.last_heartbeat = now
            if same_meta:
                was_online = p.online
                p.online = True
                if not was_online:
                    self._changed_locked()
                return 200, self._publish_response(p, noop=True)
            p.title = title
            p.order = order
            p.layout_revision += 1
            p.state_rev = 0
            p.event_epoch += 1
            self._clear_pending_locked(p)
            p.last_state_sig = None
            p.last_state_response = None
            p.rows = OrderedDict((r["id"], r) for r in rows)
            p.tiles = OrderedDict((t["id"], t) for t in tiles)
            p.online = True
            self.cond.notify_all()
            self._changed_locked()
            return 200, self._publish_response(p, noop=False)

    def heartbeat(self, pid, instance, epoch):
        self.check_instance(instance)
        now = time.monotonic()
        with self.lock:
            p = self._get_provider(self.providers, pid)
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
            p = self.providers.get(pid)
            if p is None:
                tomb = self.retired.get(pid)
                if tomb is not None and tomb == (instance, epoch):
                    return {"ok": True, "provider": pid, "retired": True, "alreadyRetired": True}
                raise ApiError(404, "provider_not_found", "unknown provider")
            self._fence(p, instance, epoch)
            self.retired[pid] = (p.instance, p.lease_epoch)
            while len(self.retired) > _MAX_RETIRED_TOMBSTONES:
                self.retired.popitem(last=False)
            del self.providers[pid]
            self.cond.notify_all()
            self._changed_locked()
            return {"ok": True, "provider": pid, "retired": True}

    def sweep(self):
        """Mark expired providers offline, cancel their pending events. True if changed."""
        now = time.monotonic()
        with self.lock:
            changed = False
            for p in self.providers.values():
                if p.online and (now - p.last_heartbeat) > self.ttl:
                    p.online = False
                    p.event_epoch += 1
                    self._clear_pending_locked(p)
                    changed = True
            if changed:
                self._changed_locked()
            return changed

    # ------------------------------------------------------------------ state patches
    @staticmethod
    def _state_signature(payload):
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
        return repr(norm(payload))

    def apply_state(self, pid, instance, epoch, body):
        self.check_instance(instance)
        if self.catalog is None:
            raise ApiError(503, "catalog_unavailable", "no valid catalog snapshot is loaded")
        if not isinstance(body, dict):
            raise ApiError(422, "invalid_state", "body must be an object")
        for k in body:
            if k not in ("layoutRev", "stateRev", "rows", "tiles"):
                raise ApiError(422, "unknown_field", f"unknown state field: {k!r}")
        for k in ("layoutRev", "stateRev"):
            if k not in body:
                raise ApiError(422, "missing_field", f"{k} is required")
        lr, rev = body["layoutRev"], body["stateRev"]
        if type(lr) is not int or lr <= 0:
            raise ApiError(422, "invalid_layout_rev", "layoutRev must be a positive integer")
        if type(rev) is not int or rev <= 0:
            raise ApiError(422, "invalid_state_rev", "stateRev must be a positive integer")
        rows_patch = body.get("rows", {})
        tiles_patch = body.get("tiles", {})
        if not isinstance(rows_patch, dict):
            raise ApiError(422, "invalid_patch", "rows must be an object")
        if not isinstance(tiles_patch, dict):
            raise ApiError(422, "invalid_patch", "tiles must be an object")
        if not rows_patch and not tiles_patch:
            raise ApiError(422, "invalid_patch", "state needs at least one non-empty rows or tiles patch")
        sig = self._state_signature({"rows": rows_patch, "tiles": tiles_patch})
        now = time.monotonic()
        with self.lock:
            p = self._get_provider(self.providers, pid)
            self._fence(p, instance, epoch)
            self._consume_rate(p, now)
            extras = {"currentStateRev": p.state_rev, "currentLayoutRevision": p.layout_revision}
            if lr != p.layout_revision:
                raise ApiError(409, "stale_layout", "layoutRev does not match", **extras)
            if rev < p.state_rev:
                raise ApiError(409, "stale_revision", "stateRev is older than current state", **extras)
            if rev == p.state_rev:
                if p.last_state_sig == sig and p.last_state_response is not None:
                    return dict(p.last_state_response)
                raise ApiError(409, "revision_conflict", "stateRev already used with different content", **extras)
            # Validate the complete request against current state before any mutation.
            planned = validate_state_patches(p.rows, p.tiles, rows_patch, tiles_patch)
            changed = []
            for domain, tid, slot, field_name, value in planned:
                if domain == "rows":
                    item = find_item(p.rows[tid], slot)
                    before = item["state"][field_name]
                    if before != value:
                        item["state"][field_name] = value
                        changed.append(f"rows.{tid}.{slot}.{field_name}")
                else:
                    tile = p.tiles[tid]
                    before = tile["state"]["active"]
                    if before != value:
                        tile["state"]["active"] = value
                        changed.append(f"tiles.{tid}.active")
            p.state_rev = rev
            p.last_state_sig = sig
            seq = self._changed_locked()
            resp = {"ok": True, "stateRev": rev, "layoutRev": p.layout_revision,
                    "changed": changed, "snapshotSeq": seq}
            p.last_state_response = dict(resp)
            return resp

    # ------------------------------------------------------------------ events
    def _parse_event_frame(self, obj):
        if not isinstance(obj, dict):
            return None
        allowed = {"proto", "op", "hubInstanceId", "provider", "row", "tile", "slot", "type",
                   "value", "layoutRev", "leaseEpoch"}
        for k in obj:
            if k not in allowed:
                return None
        if type(obj.get("proto")) is not int or obj.get("proto") != PROTO or obj.get("op") != "event":
            return None
        if obj.get("hubInstanceId") != self.hub_instance_id:
            return None
        pid = obj.get("provider")
        if not isinstance(pid, str) or not pid:
            return None
        has_row, has_tile = "row" in obj, "tile" in obj
        if has_row == has_tile:
            return None
        target = obj.get("row") if has_row else obj.get("tile")
        if not isinstance(target, str) or not target:
            return None
        slot, typ = obj.get("slot"), obj.get("type")
        if not isinstance(slot, str) or not isinstance(typ, str):
            return None
        lr, ep = obj.get("layoutRev"), obj.get("leaseEpoch")
        if type(lr) is not int or type(ep) is not int:
            return None
        vm = None
        if typ in ("change", "commit"):
            if "value" not in obj or not is_number(obj["value"]):
                return None
            try:
                vm = to_milli(obj["value"], "value")
            except ApiError:
                return None
        elif typ in ("click", "more"):
            if "value" in obj:
                return None
        else:
            return None
        return (pid, "row" if has_row else "tile", target, slot, typ, vm, lr, ep)

    def _reject_parsed_locked(self, p=None):
        self.total_rejected_events += 1
        if p is not None:
            p.rejected_events += 1

    def _enqueue_discrete_locked(self, p, key, fields):
        q = p.discrete.get(key)
        if q is None:
            q = deque()
            p.discrete[key] = q
        total = self._discrete_total_locked()
        if len(q) >= MAX_DISCRETE_SLOT_FIFO:
            q.popleft()
            p.total_dropped += 1
        elif total >= MAX_DISCRETE_PENDING:
            if q:
                q.popleft()
                p.total_dropped += 1
            else:
                p.discrete.pop(key, None)
                p.total_dropped += 1
                return False
        self.event_seq += 1
        q.append({"seq": self.event_seq, **fields})
        self.cond.notify_all()
        return True

    def on_hook_event(self, obj):
        """Validate one proto2 event frame. True iff it was admitted to pending."""
        parsed = self._parse_event_frame(obj)
        if parsed is None:
            hint = None
            if isinstance(obj, dict) and isinstance(obj.get("provider"), str):
                hint = obj.get("provider")
            with self.lock:
                self._reject_parsed_locked(self.providers.get(hint) if hint else None)
            return False
        pid, domain, target, slot, typ, vm, lr, ep = parsed
        now = time.time()
        with self.lock:
            p = self.providers.get(pid)
            if p is None or not p.online or p.layout_revision != lr or p.lease_epoch != ep:
                self._reject_parsed_locked(p)
                return False
            if domain == "row":
                row = p.rows.get(target)
                item = find_item(row, slot) if row is not None else None
                if item is None:
                    self._reject_parsed_locked(p)
                    return False
                kernel = item["kernel"]
                if kernel == "slider":
                    if typ not in ("change", "commit"):
                        self._reject_parsed_locked(p)
                        return False
                    mn, mx, st = slider_bounds(item)
                    q = quantize_value(vm, mn, mx, st)
                    self.event_seq += 1
                    p.slider_pending[(target, slot)] = {
                        "seq": self.event_seq, "provider": pid, "row": target, "slot": slot,
                        "type": typ, "value": milli_out(q), "ts": now,
                    }
                    self.cond.notify_all()
                    return True
                if kernel == "button.icon":
                    if typ != "click":
                        self._reject_parsed_locked(p)
                        return False
                    fields = {"provider": pid, "row": target, "slot": slot, "type": "click", "ts": now}
                    return self._enqueue_discrete_locked(p, ("row", target, slot), fields)
                self._reject_parsed_locked(p)
                return False
            # tile domain
            tile = p.tiles.get(target)
            if tile is None:
                self._reject_parsed_locked(p)
                return False
            kind = tile["kind"]
            if kind in ("action", "toggle"):
                ok = typ == "click" and slot == "click"
            else:  # toggle-split: main click and arrow more are independent slots
                ok = typ in ("click", "more") and slot == typ
            if not ok:
                self._reject_parsed_locked(p)
                return False
            fields = {"provider": pid, "tile": target, "slot": slot, "type": typ, "ts": now}
            return self._enqueue_discrete_locked(p, ("tile", target, slot), fields)

    def _take_pending_locked(self, p):
        arr = list(p.slider_pending.values())
        for q in p.discrete.values():
            arr.extend(q)
        if not arr:
            return []
        p.slider_pending.clear()
        p.discrete.clear()
        arr.sort(key=lambda e: e["seq"])
        return [dict(e) for e in arr]

    def poll_events(self, pid, instance, epoch, wait):
        self.check_instance(instance)
        if isinstance(wait, bool) or not isinstance(wait, (int, float)) or not math.isfinite(wait) or not (0 <= wait <= EVENT_WAIT_MAX):
            raise ApiError(422, "invalid_wait", "wait must be 0..25 seconds")
        deadline = time.monotonic() + float(wait)
        token = uuid.uuid4().hex
        with self.lock:
            p = self._get_provider(self.providers, pid)
            self._fence(p, instance, epoch)
            if p.poll_owner is not None and p.poll_owner[0] == p.lease_epoch:
                raise ApiError(409, "poll_in_progress", "another events poll is active for this provider", retryAfterMs=100)
            active_polls = sum(1 for q in self.providers.values()
                               if q.poll_owner is not None and q.poll_owner[0] == q.lease_epoch)
            if active_polls >= MAX_ACTIVE_POLLS_TOTAL:
                raise ApiError(429, "too_many_polls", "too many active event polls", retryAfterMs=250, retry_after=1)
            p.poll_owner = (p.lease_epoch, token)
        try:
            while True:
                with self.lock:
                    p = self.providers.get(pid)
                    if p is None or p.instance != instance or p.lease_epoch != epoch:
                        raise ApiError(409, "superseded", "provider lease changed while polling",
                                       leaseEpoch=p.lease_epoch if p is not None else None)
                    events = self._take_pending_locked(p)
                    if events:
                        return {"events": events, "cursor": events[-1]["seq"],
                                "eventEpoch": p.event_epoch, "dropped": p.total_dropped}
                    now = time.monotonic()
                    if now >= deadline or self.stopping:
                        return {"events": [], "cursor": self.event_seq,
                                "eventEpoch": p.event_epoch, "dropped": p.total_dropped}
                    self.cond.wait(min(deadline - now, 0.25))
        finally:
            with self.lock:
                p = self.providers.get(pid)
                if p is not None and p.poll_owner == (p.lease_epoch, token):
                    p.poll_owner = None

    # ------------------------------------------------------------------ diagnostics
    def debug_snapshot(self):
        with self.lock:
            snap = self.snapshot_locked()
            providers = []
            for p in self.providers.values():
                pending_slider = len(p.slider_pending)
                pending_discrete = sum(len(q) for q in p.discrete.values())
                slider_slots, discrete_slots = self._provider_row_counts(p)
                providers.append({
                    "id": p.id, "title": p.title, "order": p.order, "online": p.online,
                    "instance": p.instance, "leaseEpoch": p.lease_epoch,
                    "layoutRevision": p.layout_revision, "stateRev": p.state_rev,
                    "eventEpoch": p.event_epoch, "pendingEvents": pending_slider + pending_discrete,
                    "pendingSlider": pending_slider, "pendingDiscrete": pending_discrete,
                    "dropped": p.total_dropped, "rejectedEvents": p.rejected_events,
                    "sliderSlots": slider_slots, "discreteSlots": discrete_slots,
                    "rows": list(p.rows.keys()), "tiles": list(p.tiles.keys()),
                })
            return {
                "snapshot": snap, "providers": providers, "snapshotSeq": self.snapshot_seq,
                "eventSeq": self.event_seq, "totalRejectedEvents": self.total_rejected_events,
                "ttl": self.ttl,
            }
