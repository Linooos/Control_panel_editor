"""Control Model v4 Hub runtime (isolated from the frozen legacy v2 state).

This module is the P2 Hub-side runtime for docs/spec/control-model-v4.md and
ADR 0004. It owns only v4 objects and never reads or mutates ``HubState``:

* a validated v4 catalog snapshot (built-in compiled default or caller bytes);
* provider registry (id / title / order / online) with bounded groups and
  TTL leases (``leaseEpoch`` fencing, refresh on provider calls, expiry on tick
  or lazily on the next call); snapshot providers expose only ``online``;
* per-group ``AuthorityTracker`` instances for authoritative state, pending
  toggle/commit slots and ack clearing;
* per-slider ``SliderEventLane`` outboxes so a later ``change`` preview can
  never overwrite or reorder a ``commit``;
* per-provider event queues drained by ``poll_provider_events``;
* a whitelisted DTO from ``snapshot_v4`` with deterministic 256 KiB trimming.

Errors:
* schema problems raise ``control_v4.ControlV4Error`` (code + JSON path);
* authority problems raise ``control_v4_authority.AuthorityError`` (code);
* runtime/state problems raise ``V4RuntimeError`` (code + HTTP-like status).
"""
from __future__ import annotations

import hashlib
import json
import math
import os
import re
import threading
import time
from collections import OrderedDict
from copy import deepcopy
from dataclasses import dataclass, field
from typing import Any

from . import control_v4 as v4
from .control_v4_authority import AuthorityError, AuthorityTracker, SliderEventLane

__all__ = [
    "ControlV4Runtime", "V4RuntimeError", "V4CatalogSnapshot", "load_v4_catalog",
    "compiled_default_catalog", "SCHEMA_VERSION", "MAX_PROVIDERS",
    "MAX_GROUPS_PER_PROVIDER", "MAX_GROUPS_TOTAL", "MAX_ITEMS_PER_GROUP",
    "MAX_FRAME_BYTES", "MAX_QUEUED_EVENTS", "DEFAULT_TIMEOUT_SEC", "DEFAULT_LEASE_TTL",
    "DEFAULT_CATALOG_VERSION",
]

SCHEMA_VERSION = 4
MAX_PROVIDERS = 32
MAX_GROUPS_PER_PROVIDER = v4.MAX_GROUPS_PER_PROVIDER
MAX_GROUPS_TOTAL = v4.MAX_GROUPS_TOTAL
MAX_ITEMS_PER_GROUP = v4.MAX_ITEMS_PER_GROUP
MAX_FRAME_BYTES = v4.MAX_FRAME_BYTES
MAX_QUEUED_EVENTS = 1024
MAX_SEEN_OP_IDS = 4096
DEFAULT_TIMEOUT_SEC = 10.0
DEFAULT_LEASE_TTL = 10.0
DEFAULT_ORDER = 100
DEFAULT_CATALOG_VERSION = "2026.12.27.1"

# Same shape as the legacy provider id, but 1..48 characters so short test ids work.
PROVIDER_ID_RE = re.compile(r"^[a-z0-9][a-z0-9._-]{0,47}\Z", re.ASCII)
_BIDI_CHARS = frozenset({
    "\u061c", "\u200e", "\u200f",
    *(chr(x) for x in range(0x202A, 0x202F)),
    *(chr(x) for x in range(0x2066, 0x206A)),
})


class V4RuntimeError(ValueError):
    """Runtime-level rejection carrying a stable code and an HTTP-like status."""

    def __init__(self, code: str, message: str = "", *, status: int = 422,
                 extra: dict[str, Any] | None = None):
        self.code = code
        self.message = message or code
        self.status = int(status)
        self.extra = dict(extra or {})
        super().__init__(f"{self.code}: {self.message}" if self.message != self.code else self.code)


# --------------------------------------------------------------------------- catalog
class V4CatalogSnapshot:
    """Immutable validated v4 catalog. A catalog may narrow compiled capabilities."""

    __slots__ = ("_doc", "version", "digest", "template_ids", "primitive_ids")

    def __init__(self, doc: dict[str, Any], digest: str | None = None):
        copy = deepcopy(doc)
        v4.validate_catalog(copy)
        self._doc = copy
        self.version = copy["catalogVersion"]
        self.template_ids = frozenset(copy["templates"].keys())
        self.primitive_ids = frozenset(copy["primitives"].keys())
        if digest is None:
            canonical = json.dumps(copy, ensure_ascii=False, separators=(",", ":"),
                                   sort_keys=True).encode("utf-8")
            digest = hashlib.sha256(canonical).hexdigest()
        self.digest = digest

    def document(self) -> dict[str, Any]:
        """Fresh copy of the closed-set catalog document (no live references)."""
        return deepcopy(self._doc)

    def allows_template(self, template_id: str) -> bool:
        return template_id in self.template_ids

    def allows_primitive(self, primitive_id: str) -> bool:
        return primitive_id in self.primitive_ids


def compiled_default_catalog() -> dict[str, Any]:
    """Build the default v4 catalog from the compiled closed-set tables."""
    primitives = {pid: {"kernel": kernel} for pid, kernel in v4.PRIMITIVES.items()}
    templates: dict[str, Any] = {}
    for tid, slots in v4.TEMPLATES.items():
        entries = []
        for slot, (kinds, required) in slots.items():
            entries.append({"slot": slot, "primitive": list(kinds), "required": bool(required)})
        templates[tid] = {"slots": entries}
    doc = {
        "schemaVersion": v4.SCHEMA_VERSION,
        "catalogVersion": DEFAULT_CATALOG_VERSION,
        "primitives": primitives,
        "templates": templates,
    }
    return v4.validate_catalog(doc)


def load_v4_catalog(source: Any = None) -> V4CatalogSnapshot:
    """Load and validate a v4 catalog.

    ``source`` may be ``None`` (compiled built-in default), an existing
    ``V4CatalogSnapshot``, raw UTF-8 JSON ``bytes``, a ``dict``, or a filesystem
    path. Bytes/paths go through ``control_v4.parse_catalog`` (strict JSON,
    duplicate keys / non-finite numbers / depth / 128 KiB limit enforced).
    """
    if isinstance(source, V4CatalogSnapshot):
        return source
    if source is None:
        doc = compiled_default_catalog()
        return V4CatalogSnapshot(doc)
    if isinstance(source, (bytes, bytearray)):
        raw = bytes(source)
        doc = v4.parse_catalog(raw)
        return V4CatalogSnapshot(doc, hashlib.sha256(raw).hexdigest())
    if isinstance(source, dict):
        doc = v4.validate_catalog(deepcopy(source))
        return V4CatalogSnapshot(doc)
    if isinstance(source, (str, os.PathLike)):
        path = os.fspath(source)
        try:
            with open(path, "rb") as fh:
                raw = fh.read(v4.MAX_CATALOG_BYTES + 1)
        except OSError:
            raise V4RuntimeError("catalog_unreadable", f"cannot read v4 catalog: {path!r}", status=500)
        if len(raw) > v4.MAX_CATALOG_BYTES:
            raise v4.ControlV4Error("frame_too_large", "$.catalog")
        doc = v4.parse_catalog(raw)
        return V4CatalogSnapshot(doc, hashlib.sha256(raw).hexdigest())
    raise v4.ControlV4Error("invalid_type", "$.catalog")


# --------------------------------------------------------------------------- helpers
def _plain_text(value: Any, limit: int, field_name: str) -> str:
    """Validate a single-line plain-text runtime field (provider/group titles)."""
    if not isinstance(value, str):
        raise V4RuntimeError("invalid_title", f"{field_name} must be a string", status=422)
    if not value or len(value) > limit:
        raise V4RuntimeError("invalid_title", f"{field_name} must be 1..{limit} characters", status=422)
    for ch in value:
        cp = ord(ch)
        if (cp < 0x20 or 0x7F <= cp <= 0x9F or cp in (0x2028, 0x2029)
                or ch in _BIDI_CHARS or 0xD800 <= cp <= 0xDFFF):
            raise V4RuntimeError("invalid_title", f"{field_name} contains a control character", status=422)
    return value


def _validate_order(value: Any) -> int:
    if type(value) is not int or not (-1000 <= value <= 1000):
        raise V4RuntimeError("invalid_order", "order must be an integer in -1000..1000", status=422)
    return value


def _coerce_now(now: Any) -> float:
    if now is None:
        return time.monotonic()
    if isinstance(now, bool) or not isinstance(now, (int, float)) or not math.isfinite(now):
        raise V4RuntimeError("invalid_now", "now must be a finite number", status=422)
    return float(now)


def _envelope(provider_id: str, event: dict[str, Any], seq: int, ts: float) -> dict[str, Any]:
    return {"seq": seq, "provider": provider_id, "ts": ts, "event": deepcopy(event)}


def _encoded_size(value: Any) -> int:
    return len(json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8"))


class _LaneOutbox:
    """``SliderEventLane`` plus aligned delivery metadata (seq / ts / provider).

    Every push is mirrored on ``items`` using the same two lane rules: a
    same-gesture consecutive ``change`` replaces the previous preview, and a
    ``commit`` drops only queued previews of its own gesture then appends
    itself. A commit is therefore never overwritten or reordered by a later
    change; the lane object remains the authority for accepting events.
    """

    def __init__(self) -> None:
        self.lane = SliderEventLane()
        self.items: list[dict[str, Any]] = []

    def push(self, provider_id: str, event: dict[str, Any], seq: int, ts: float) -> None:
        self.lane.push(event)  # validates and applies the authoritative lane rules
        if event["type"] == "change":
            last = self.items[-1] if self.items else None
            if (last is not None and last["event"]["type"] == "change"
                    and last["event"]["gestureId"] == event["gestureId"]):
                self.items[-1] = _envelope(provider_id, event, seq, ts)
            else:
                self.items.append(_envelope(provider_id, event, seq, ts))
            return
        gesture = event["gestureId"]
        self.items = [x for x in self.items
                      if not (x["event"]["type"] == "change" and x["event"]["gestureId"] == gesture)]
        self.items.append(_envelope(provider_id, event, seq, ts))

    def clear(self) -> None:
        self.lane.drain()
        self.items.clear()


@dataclass
class _GroupState:
    id: str
    title: str
    template: str
    item_ids: tuple[str, ...]
    tracker: AuthorityTracker
    lanes: dict[str, _LaneOutbox] = field(default_factory=dict)


@dataclass
class _ProviderState:
    id: str
    title: str
    order: int
    online: bool = True
    last_seen: float = 0.0
    lease_epoch: int = 1
    groups: "OrderedDict[str, _GroupState]" = field(default_factory=OrderedDict)
    events: list[dict[str, Any]] = field(default_factory=list)
    seen_op_ids: "OrderedDict[str, None]" = field(default_factory=OrderedDict)


def _same_group_content(state: _GroupState, group: dict[str, Any]) -> bool:
    if state.title != group["title"] or state.template != group["template"]:
        return False
    old_items = {iid: state.tracker.get_display(iid)["authoritative"] for iid in state.item_ids}
    new_items = {item["id"]: item for item in group["items"]}
    return old_items == new_items


def _item_effectively_interactive(item: dict[str, Any]) -> bool:
    """Mirror AuthorityTracker's invalidation edge for a model item."""
    props = item.get("props", {})
    if props.get("visible", True) is False:
        return False
    if props.get("enabled", True) is False:
        return False
    if props.get("busy", False) is True:
        return False
    if props.get("status") == "offline":
        return False
    return True


def _queued_event_count(provider: _ProviderState) -> int:
    """Total pending envelopes for one provider: events queue + all slider lanes."""
    total = len(provider.events)
    for group in provider.groups.values():
        for lane in group.lanes.values():
            total += len(lane.items)
    return total


# --------------------------------------------------------------------------- runtime
class ControlV4Runtime:
    """Thread-safe v4 authority runtime. Independent from legacy v2 ``HubState``."""

    def __init__(self, catalog: Any = None, *, timeout_sec: float = DEFAULT_TIMEOUT_SEC,
                 lease_ttl: float = DEFAULT_LEASE_TTL):
        if (isinstance(timeout_sec, bool) or not isinstance(timeout_sec, (int, float))
                or not math.isfinite(timeout_sec) or timeout_sec <= 0):
            raise ValueError("timeout_sec must be a positive finite number")
        if (isinstance(lease_ttl, bool) or not isinstance(lease_ttl, (int, float))
                or not math.isfinite(lease_ttl) or lease_ttl <= 0):
            raise ValueError("lease_ttl must be a positive finite number")
        self.lock = threading.RLock()
        self.catalog = load_v4_catalog(catalog)
        self.timeout_sec = float(timeout_sec)
        self.lease_ttl = float(lease_ttl)
        self.providers: "OrderedDict[str, _ProviderState]" = OrderedDict()
        self._retired_epochs: "OrderedDict[str, int]" = OrderedDict()
        self.snapshot_seq = 0
        self.event_seq = 0

    # ------------------------------------------------------------------ catalog
    @property
    def catalog_version(self) -> str:
        return self.catalog.version

    @property
    def catalog_hash(self) -> str:
        return self.catalog.digest

    def catalog_document(self) -> dict[str, Any]:
        return self.catalog.document()

    # ------------------------------------------------------------------ provider lifecycle
    def _changed(self) -> int:
        self.snapshot_seq += 1
        return self.snapshot_seq

    @staticmethod
    def _validate_provider_id(provider_id: Any) -> str:
        if not isinstance(provider_id, str) or not PROVIDER_ID_RE.fullmatch(provider_id):
            raise V4RuntimeError("invalid_provider_id",
                                 "provider id must match ^[a-z0-9][a-z0-9._-]{0,47}$", status=422)
        return provider_id

    def _require_provider(self, provider_id: Any) -> _ProviderState:
        if not isinstance(provider_id, str):
            raise V4RuntimeError("invalid_provider_id", "provider id must be a string", status=422)
        provider = self.providers.get(provider_id)
        if provider is None:
            raise V4RuntimeError("unknown_provider", f"unknown provider: {provider_id!r}", status=404)
        return provider

    # ------------------------------------------------------------------ leases / fencing
    @staticmethod
    def _validate_epoch_arg(epoch: Any) -> None:
        if epoch is not None and (isinstance(epoch, bool) or not isinstance(epoch, int) or epoch < 0):
            raise V4RuntimeError("invalid_epoch", "lease epoch must be a non-negative integer", status=422)

    def _lease_fields(self, provider: _ProviderState) -> dict[str, Any]:
        return {
            "leaseEpoch": provider.lease_epoch,
            "leaseTtlSec": self.lease_ttl,
            "leaseExpiresAt": (provider.last_seen + self.lease_ttl) if provider.online else None,
        }

    def _drop_provider_online_locked(self, provider: _ProviderState) -> None:
        """Mark offline (explicit or lease expiry), clearing pending, previews and queue."""
        provider.online = False
        for group in provider.groups.values():
            for item_id in group.item_ids:
                group.tracker.set_offline(item_id, True)
            for lane in group.lanes.values():
                lane.clear()
            group.lanes.clear()
        provider.events.clear()

    def _grant_provider_lease_locked(self, provider: _ProviderState, ts: float,
                                     *, bump_epoch: bool) -> None:
        """Bring a provider online for a fresh lease window (new epoch when fencing)."""
        if bump_epoch:
            provider.lease_epoch += 1
        provider.online = True
        provider.last_seen = ts
        for group in provider.groups.values():
            for item_id in group.item_ids:
                group.tracker.set_offline(item_id, False)
            for lane in group.lanes.values():
                lane.clear()
            group.lanes.clear()
        provider.events.clear()

    def _expire_if_needed_locked(self, provider: _ProviderState, ts: float) -> bool:
        if provider.online and ts > provider.last_seen + self.lease_ttl:
            self._drop_provider_online_locked(provider)
            return True
        return False

    def _authorize_provider_locked(self, provider_id: Any, *, now: Any = None, epoch: Any = None,
                                   refresh: bool) -> tuple[_ProviderState, float]:
        provider = self._require_provider(provider_id)
        ts = _coerce_now(now)
        self._validate_epoch_arg(epoch)
        just_expired = self._expire_if_needed_locked(provider, ts)
        if just_expired:
            self._changed()
        if epoch is not None and epoch != provider.lease_epoch:
            raise V4RuntimeError("superseded", "lease epoch is not current", status=409,
                                 extra={"leaseEpoch": provider.lease_epoch})
        if not provider.online:
            if just_expired:
                raise V4RuntimeError("lease_expired", "provider lease expired", status=409,
                                     extra={"leaseEpoch": provider.lease_epoch})
            raise V4RuntimeError("provider_offline", "provider is offline", status=409,
                                 extra={"leaseEpoch": provider.lease_epoch})
        if refresh:
            provider.last_seen = ts
        return provider, ts

    def register_provider(self, provider_id: str, *, title: str | None = None,
                          order: int | None = None, now: float | None = None,
                          epoch: int | None = None) -> dict[str, Any]:
        """Register a provider, updating title/order and granting/refreshing its lease.

        New providers get ``leaseEpoch=1``. Re-registering an existing offline or
        expired provider re-leases it with a strictly higher epoch (fencing);
        re-registering an online provider only refreshes ``last_seen``.
        Optional ``epoch`` fences stale instances: it must be 0/absent for a
        brand-new provider or equal to the current lease epoch otherwise.
        """
        pid = self._validate_provider_id(provider_id)
        ts = _coerce_now(now)
        self._validate_epoch_arg(epoch)
        checked_title = None if title is None else _plain_text(title, 64, "title")
        checked_order = None if order is None else _validate_order(order)
        with self.lock:
            provider = self.providers.get(pid)
            if provider is None:
                if epoch not in (None, 0):
                    raise V4RuntimeError("superseded", "no provider exists for this lease epoch",
                                         status=409, extra={"leaseEpoch": self._retired_epochs.get(pid, 0)})
                if len(self.providers) >= MAX_PROVIDERS:
                    raise V4RuntimeError("provider_limit", f"at most {MAX_PROVIDERS} providers",
                                         status=422, extra={"limit": MAX_PROVIDERS})
                new_title = pid if checked_title is None else checked_title
                new_order = DEFAULT_ORDER if checked_order is None else checked_order
                initial_epoch = self._retired_epochs.pop(pid, 0) + 1
                provider = _ProviderState(id=pid, title=new_title, order=new_order,
                                          online=True, last_seen=ts, lease_epoch=initial_epoch)
                self.providers[pid] = provider
                self._changed()
                created = True
            else:
                created = False
                changed = False
                if self._expire_if_needed_locked(provider, ts):
                    changed = True
                if epoch is not None and epoch != provider.lease_epoch:
                    if changed:
                        self._changed()
                    raise V4RuntimeError("superseded", "lease epoch is not current", status=409,
                                         extra={"leaseEpoch": provider.lease_epoch})
                if checked_title is not None and checked_title != provider.title:
                    provider.title = checked_title
                    changed = True
                if checked_order is not None and checked_order != provider.order:
                    provider.order = checked_order
                    changed = True
                if not provider.online:
                    self._grant_provider_lease_locked(provider, ts, bump_epoch=True)
                    changed = True
                else:
                    provider.last_seen = ts
                if changed:
                    self._changed()
            result = {"ok": True, "provider": provider.id, "title": provider.title,
                      "order": provider.order, "online": bool(provider.online),
                      "created": created, "snapshotSeq": self.snapshot_seq}
            result.update(self._lease_fields(provider))
            return result

    def unregister_provider(self, provider_id: str, *, epoch: int | None = None) -> dict[str, Any]:
        with self.lock:
            provider = self._require_provider(provider_id)
            self._validate_epoch_arg(epoch)
            if epoch is not None and epoch != provider.lease_epoch:
                raise V4RuntimeError("superseded", "lease epoch is not current", status=409,
                                     extra={"leaseEpoch": provider.lease_epoch})
            self._retired_epochs[provider.id] = provider.lease_epoch
            while len(self._retired_epochs) > 256:
                self._retired_epochs.popitem(last=False)
            del self.providers[provider.id]
            self._changed()
            return {"ok": True, "provider": provider.id, "retired": True,
                    "snapshotSeq": self.snapshot_seq}

    retire_provider = unregister_provider

    def set_provider_online(self, provider_id: str, online: bool = True, *,
                            now: float | None = None, epoch: int | None = None) -> dict[str, Any]:
        """Toggle availability and manage the lease/fencing epoch.

        ``online=True`` on a currently online, unexpired provider only refreshes
        ``last_seen`` (same epoch). From explicit offline or lease expiry it
        grants a new lease with ``leaseEpoch + 1``. ``online=False`` clears
        pending/previews/queue. A supplied ``epoch`` must equal the current
        lease epoch or the call is rejected as ``superseded``.
        """
        if type(online) is not bool:
            raise V4RuntimeError("invalid_type", "online must be a boolean", status=422)
        ts = _coerce_now(now)
        with self.lock:
            provider = self._require_provider(provider_id)
            self._validate_epoch_arg(epoch)
            expired_now = self._expire_if_needed_locked(provider, ts)
            if epoch is not None and epoch != provider.lease_epoch:
                if expired_now:
                    self._changed()
                raise V4RuntimeError("superseded", "lease epoch is not current", status=409,
                                     extra={"leaseEpoch": provider.lease_epoch})
            changed = expired_now
            if online:
                if provider.online:
                    provider.last_seen = ts
                else:
                    self._grant_provider_lease_locked(provider, ts, bump_epoch=True)
                    changed = True
            elif provider.online:
                self._drop_provider_online_locked(provider)
                changed = True
            if changed:
                self._changed()
            result = {"ok": True, "provider": provider.id, "online": bool(provider.online),
                      "changed": changed, "snapshotSeq": self.snapshot_seq}
            result.update(self._lease_fields(provider))
            return result

    def get_lease(self, provider_id: str, *, now: float | None = None) -> dict[str, Any]:
        """Provider-facing lease status. Lazily expires a lapsed lease."""
        ts = _coerce_now(now)
        with self.lock:
            provider = self._require_provider(provider_id)
            if self._expire_if_needed_locked(provider, ts):
                self._changed()
            result = {"provider": provider.id, "online": bool(provider.online)}
            result.update(self._lease_fields(provider))
            return result

    # ------------------------------------------------------------------ groups
    def _check_catalog_group(self, group: dict[str, Any]) -> None:
        if group["template"] not in self.catalog.template_ids:
            raise v4.ControlV4Error("unknown_template", "$.template")
        for idx, item in enumerate(group["items"]):
            if item["kind"] not in self.catalog.primitive_ids:
                raise v4.ControlV4Error("unknown_primitive", f"$.items[{idx}].kind")

    def publish_group(self, provider_id: str, group_payload: Any, *,
                      now: float | None = None, epoch: int | None = None) -> dict[str, Any]:
        """Validate and publish one group (full replacement by group id).

        The entire payload is validated before any state mutation. Republishing
        an existing group requires every retained item id to keep a
        non-decreasing ``stateRev``; equal revisions must carry identical model
        content, lower revisions are rejected as stale.
        Published groups use fresh trackers, so in-flight pending/preview from a
        prior group definition is discarded.

        Requires a live lease (online and not expired); a successful call
        refreshes ``last_seen``. Optional ``epoch`` fences stale providers.
        """
        with self.lock:
            provider, _ts = self._authorize_provider_locked(provider_id, now=now, epoch=epoch, refresh=True)
            if isinstance(group_payload, (bytes, bytearray)):
                group = v4.parse_group(bytes(group_payload))
            elif isinstance(group_payload, dict):
                group = v4.validate_group(deepcopy(group_payload))
            else:
                raise v4.ControlV4Error("invalid_type", "$")
            self._check_catalog_group(group)
            gid = group["id"]
            template = group["template"]
            existing = provider.groups.get(gid)
            if existing is None:
                if len(provider.groups) >= MAX_GROUPS_PER_PROVIDER:
                    raise V4RuntimeError(
                        "too_many_groups", f"at most {MAX_GROUPS_PER_PROVIDER} groups per provider",
                        status=422, extra={"limit": MAX_GROUPS_PER_PROVIDER})
                total = sum(len(p.groups) for p in self.providers.values())
                if total >= MAX_GROUPS_TOTAL:
                    raise V4RuntimeError(
                        "too_many_groups", f"at most {MAX_GROUPS_TOTAL} groups in total",
                        status=422, extra={"limit": MAX_GROUPS_TOTAL})
            else:
                if _same_group_content(existing, group):
                    result = {"ok": True, "result": "unchanged", "noop": True,
                              "provider": provider.id, "groupId": gid, "template": template,
                              "snapshotSeq": self.snapshot_seq, "group": deepcopy(group)}
                    result.update(self._lease_fields(provider))
                    return result
                old_items = {iid: existing.tracker.get_display(iid)["authoritative"]
                             for iid in existing.item_ids}
                new_items = {item["id"]: item for item in group["items"]}
                for iid, old_item in old_items.items():
                    new_item = new_items.get(iid)
                    if new_item is None:
                        continue
                    if new_item["stateRev"] < old_item["stateRev"]:
                        raise V4RuntimeError(
                            "stale_revision", f"item {iid!r} stateRev is older than current state",
                            status=409, extra={"itemId": iid, "currentStateRev": old_item["stateRev"]})
                    if new_item["stateRev"] == old_item["stateRev"] and new_item != old_item:
                        raise V4RuntimeError(
                            "revision_conflict", f"item {iid!r} reused stateRev with different content",
                            status=409, extra={"itemId": iid, "stateRev": new_item["stateRev"]})
            slot_rank = {slot: idx for idx, slot in enumerate(v4.TEMPLATES[template].keys())}
            ordered_items = sorted(group["items"], key=lambda item: slot_rank[item["slot"]])
            tracker = AuthorityTracker(gid, timeout_sec=self.timeout_sec)
            for item in ordered_items:
                tracker.apply_authoritative(deepcopy(item), 0.0)
            state = _GroupState(id=gid, title=group["title"], template=template,
                                item_ids=tuple(item["id"] for item in ordered_items),
                                tracker=tracker, lanes={})
            provider.groups[gid] = state
            self._changed()
            result = {"ok": True, "result": "replaced" if existing is not None else "created",
                      "noop": False, "provider": provider.id, "groupId": gid,
                      "template": template, "snapshotSeq": self.snapshot_seq,
                      "group": deepcopy(group)}
            result.update(self._lease_fields(provider))
            return result

    # ------------------------------------------------------------------ authoritative patches
    def patch_item(self, provider_id: str, group_id: str, item_payload: Any, *,
                   now: float | None = None, epoch: int | None = None) -> dict[str, Any]:
        """Apply one Provider authoritative full item.

        The item must already exist in the group; id, slot and kind are
        immutable here (template is immutable because groups are only replaced
        by ``publish_group``). ``stateRev`` is strictly increasing for
        application; equal revisions are idempotent duplicates and older ones
        are stale, matching ``AuthorityTracker.apply_authoritative``. Only this
        authoritative path can echo ``ackOpId`` to clear a matching pending op.

        ``invalidated`` (a newer model made the item non-interactive, clearing
        any pending op without a matching ack) counts as applied and also drops
        any queued preview/commit lane for that item.

        Requires a live lease (online and not expired); a successful call
        refreshes ``last_seen``. Optional ``epoch`` fences stale providers.
        """
        with self.lock:
            provider, _ts = self._authorize_provider_locked(provider_id, now=now, epoch=epoch, refresh=True)
            group = provider.groups.get(group_id)
            if group is None:
                raise V4RuntimeError("unknown_group", f"unknown group: {group_id!r}", status=404)
            if isinstance(item_payload, (bytes, bytearray)):
                raw_item = v4.parse_json(bytes(item_payload))
            elif isinstance(item_payload, dict):
                raw_item = deepcopy(item_payload)
            else:
                raise v4.ControlV4Error("invalid_type", "$")
            item = v4.validate_item(raw_item, group.template, "$")
            item_id = item["id"]
            if item_id not in group.item_ids:
                raise V4RuntimeError("unknown_item", f"unknown item: {item_id!r}", status=404)
            current = group.tracker.get_display(item_id)["authoritative"]
            if item["slot"] != current["slot"]:
                raise V4RuntimeError("slot_changed", "patch cannot change an item's slot", status=409)
            if item["kind"] != current["kind"]:
                raise V4RuntimeError("kind_changed", "patch cannot change an item's kind", status=409)
            outcome = group.tracker.apply_authoritative(item)
            display = group.tracker.get_display(item_id)
            applied = outcome in ("accepted", "acked", "updated_pending", "invalidated")
            if outcome == "invalidated" or (outcome == "accepted" and not _item_effectively_interactive(item)):
                lane = group.lanes.pop(item_id, None)
                if lane is not None:
                    lane.clear()
            if applied:
                self._changed()
            result = {"ok": outcome != "stale", "applied": applied, "result": outcome,
                      "provider": provider.id, "groupId": group.id, "itemId": item_id,
                      "stateRev": display["authoritative"]["stateRev"],
                      "acked": outcome == "acked",
                      "item": deepcopy(display["authoritative"]),
                      "pending": deepcopy(display["pending"]),
                      "snapshotSeq": self.snapshot_seq}
            result.update(self._lease_fields(provider))
            return result

    # ------------------------------------------------------------------ events
    def handle_event(self, provider_id: str, event_payload: Any, *,
                     now: float | None = None, epoch: int | None = None) -> dict[str, Any]:
        """Validate one Hook/Renderer event and enqueue it for the provider.

        ``opId`` is unique per provider: once an event has been accepted its
        ``opId`` is retained in a bounded LRU and any replay is rejected, even
        after ack, timeout or reconnect. Rejected events do not consume their
        ``opId``. Toggle/commit create one pending slot through
        ``AuthorityTracker``; click/more stay ephemeral and never block Split
        main operations. Slider change/commit go through ``SliderEventLane``.
        Each provider may hold at most ``MAX_QUEUED_EVENTS`` envelopes across
        its event queue and all slider lanes; a full queue rejects every event
        type with ``event_queue_full`` before mutating pending/opId/seq state.

        Events are accepted only while the provider holds a live lease. Event
        ingress does not refresh ``last_seen`` (only provider-originated calls
        do); an optional ``epoch`` rejects frames from a fenced provider.
        """
        with self.lock:
            if isinstance(event_payload, (bytes, bytearray)):
                ev = v4.validate_event(v4.parse_json(bytes(event_payload)))
            elif isinstance(event_payload, dict):
                ev = v4.validate_event(deepcopy(event_payload))
            else:
                raise v4.ControlV4Error("invalid_type", "$")
            provider, ts = self._authorize_provider_locked(provider_id, now=now, epoch=epoch, refresh=False)
            group = provider.groups.get(ev["groupId"])
            if group is None:
                raise V4RuntimeError("unknown_group", f"unknown group: {ev['groupId']!r}", status=404)
            item_id = ev["itemId"]
            if item_id not in group.item_ids:
                raise V4RuntimeError("unknown_item", f"unknown item: {item_id!r}", status=404)
            op_id = ev.get("opId")
            if op_id is not None and op_id in provider.seen_op_ids:
                raise V4RuntimeError("replay", f"opId {op_id!r} was already accepted",
                                     status=409, extra={"opId": op_id})
            if _queued_event_count(provider) >= MAX_QUEUED_EVENTS:
                raise V4RuntimeError(
                    "event_queue_full",
                    f"provider queue is full ({MAX_QUEUED_EVENTS} events); poll events first",
                    status=429, extra={"limit": MAX_QUEUED_EVENTS})
            etype = ev["type"]
            if etype == "toggle":
                out = group.tracker.request_toggle(item_id, ev["value"], op_id, ts)
            elif etype == "click":
                out = group.tracker.request_ephemeral(item_id, op_id, more=False)
            elif etype == "more":
                out = group.tracker.request_ephemeral(item_id, op_id, more=True)
            elif etype == "change":
                out = group.tracker.preview_change(item_id, ev["value"], ev["gestureId"])
            elif etype == "commit":
                out = group.tracker.request_commit(item_id, ev["value"], ev["gestureId"], op_id, ts)
            else:  # pragma: no cover - validate_event already closed the set
                raise AuthorityError("unsupported_event")
            if op_id is not None:
                provider.seen_op_ids[op_id] = None
                while len(provider.seen_op_ids) > MAX_SEEN_OP_IDS:
                    provider.seen_op_ids.popitem(last=False)
            self.event_seq += 1
            seq = self.event_seq
            if etype in ("change", "commit"):
                lane = group.lanes.get(item_id)
                if lane is None:
                    lane = _LaneOutbox()
                    group.lanes[item_id] = lane
                lane.push(provider.id, out, seq, ts)
            else:
                provider.events.append(_envelope(provider.id, out, seq, ts))
            if etype in ("toggle", "commit"):
                self._changed()
            result: dict[str, Any] = {
                "ok": True, "accepted": True, "provider": provider.id, "groupId": group.id,
                "itemId": item_id, "type": etype, "seq": seq, "event": deepcopy(out),
            }
            if op_id is not None:
                result["opId"] = op_id
            return result

    def poll_provider_events(self, provider_id: str, *, after: int | None = None,
                             drain: bool = True, now: float | None = None,
                             epoch: int | None = None) -> list[dict[str, Any]]:
        """Return queued events in global seq order.

        ``after`` keeps only envelopes with ``seq > after``; with ``drain=True``
        every queued envelope (acknowledged by ``after`` or returned) is
        removed. ``drain=False`` is a pure peek. Each envelope is
        ``{"seq", "provider", "ts", "event"}``.

        Requires a live lease and refreshes ``last_seen``; optional ``epoch``
        fences stale providers.
        """
        if type(drain) is not bool:
            raise V4RuntimeError("invalid_type", "drain must be a boolean", status=422)
        if after is not None and (isinstance(after, bool) or not isinstance(after, int) or after < 0):
            raise V4RuntimeError("invalid_after", "after must be a non-negative integer", status=422)
        with self.lock:
            provider, _ts = self._authorize_provider_locked(provider_id, now=now, epoch=epoch, refresh=True)
            pending: list[dict[str, Any]] = list(provider.events)
            for group in provider.groups.values():
                for lane in group.lanes.values():
                    pending.extend(lane.items)
            pending.sort(key=lambda env: env["seq"])
            if after is not None:
                pending = [env for env in pending if env["seq"] > after]
            result = deepcopy(pending)
            if drain:
                provider.events.clear()
                for group in provider.groups.values():
                    for lane in group.lanes.values():
                        lane.clear()
            return result

    # ------------------------------------------------------------------ pending timeout
    def tick(self, now: float | None = None) -> list[dict[str, str]]:
        """Expire lapsed provider leases and timed-out pending toggle/commit slots.

        Lease expiry behaves like going offline: snapshot ``online=false``,
        pending/previews/events cleared. No event is retried. Returns the
        expired pending item descriptors (lease expiry is reflected in snapshot).
        """
        ts = _coerce_now(now)
        with self.lock:
            changed = False
            for provider in self.providers.values():
                if self._expire_if_needed_locked(provider, ts):
                    changed = True
            expired: list[dict[str, str]] = []
            for provider in sorted(self.providers.values(), key=lambda p: (p.order, p.id)):
                for group in provider.groups.values():
                    for item_id in group.tracker.tick(ts):
                        expired.append({"provider": provider.id, "groupId": group.id, "itemId": item_id})
            if expired:
                changed = True
            if changed:
                self._changed()
            return expired

    # ------------------------------------------------------------------ snapshot DTO
    def snapshot_v4(self, provider: str | None = None) -> dict[str, Any]:
        """Whitelisted v4 snapshot DTO (never tokens, instances, paths or internals).

        Top-level: ``schemaVersion`` (4), ``seq``, ``providers``, ``truncated``.
        When the encoded JSON exceeds 256 KiB, trailing groups (then trailing
        providers) are dropped deterministically and ``truncated`` is true.
        """
        with self.lock:
            if provider is not None:
                selected = [self._require_provider(provider)]
            else:
                selected = sorted(self.providers.values(), key=lambda p: (p.order, p.id))
            providers_dto = []
            for prov in selected:
                groups_dto = []
                for group in prov.groups.values():
                    items_dto = []
                    for item_id in group.item_ids:
                        display = group.tracker.get_display(item_id)
                        item = display["authoritative"]
                        dto: dict[str, Any] = {
                            "id": item["id"], "slot": item["slot"], "kind": item["kind"],
                            "stateRev": item["stateRev"],
                        }
                        if "ackOpId" in item:
                            dto["ackOpId"] = item["ackOpId"]
                        dto["props"] = deepcopy(item["props"])
                        if display["pending"] is not None:
                            dto["pending"] = deepcopy(display["pending"])
                        items_dto.append(dto)
                    groups_dto.append({"id": group.id, "title": group.title,
                                       "template": group.template, "items": items_dto})
                providers_dto.append({"id": prov.id, "title": prov.title, "order": prov.order,
                                      "online": bool(prov.online), "groups": groups_dto})
            snap: dict[str, Any] = {"schemaVersion": SCHEMA_VERSION, "seq": self.snapshot_seq,
                                    "providers": providers_dto, "truncated": False}
            if _encoded_size(snap) > v4.MAX_FRAME_BYTES:
                snap["truncated"] = True
                self._trim_snapshot(snap)
            return snap

    @staticmethod
    def _trim_snapshot(snap: dict[str, Any]) -> None:
        """Drop trailing groups first, then trailing providers (deterministic)."""
        while _encoded_size(snap) > v4.MAX_FRAME_BYTES:
            removed = False
            for prov in reversed(snap["providers"]):
                if prov["groups"]:
                    prov["groups"].pop()
                    removed = True
                    break
            if removed:
                continue
            if snap["providers"]:
                snap["providers"].pop()
                continue
            break
