"""Pure P2 reference tracker for v4 pending/ack and Slider event ordering.

No I/O and no transport. Hub/outbox implementations must match these vectors.
Renderer local pending/preview is intentionally separate from provider `busy`.
"""
from __future__ import annotations

import math
from copy import deepcopy
from dataclasses import dataclass
from typing import Any

from . import control_v4 as v4


class AuthorityError(ValueError):
    def __init__(self, code: str):
        self.code = code
        super().__init__(code)


@dataclass
class Pending:
    item_id: str
    op_id: str
    event_type: str
    desired: Any
    deadline: float


class AuthorityTracker:
    """Authoritative model + one pending toggle/commit per item.

    Button click and Split more are ephemeral requests: they never create a
    blocking pending slot, so Split main/more do not block one another.
    """

    def __init__(self, group_id: str, *, timeout_sec: float = 10.0):
        self.group_id = group_id
        self.timeout_sec = timeout_sec
        self._items: dict[str, dict[str, Any]] = {}
        self._pending: dict[str, Pending] = {}
        self._offline: set[str] = set()

    def _require(self, item_id: str) -> dict[str, Any]:
        if item_id not in self._items:
            raise AuthorityError("unknown_item")
        return self._items[item_id]

    def apply_authoritative(self, item: dict[str, Any], now: float = 0.0) -> str:
        """Apply a Provider authoritative item.

        Returns one of: accepted, duplicate, stale, acked, updated_pending,
        invalidated. `stateRev` is per item. No ack is synthesized from
        matching values.

        Pending rules for a newer revision:
        * a matching ``ackOpId`` always wins and returns ``acked``, even when
          the same patch also makes the item non-interactive;
        * otherwise a new model that is not interactive (``visible=false``,
          ``enabled=false``, ``busy=true`` or ``status="offline"``) clears the
          pending op and returns ``invalidated`` (ADR 0004 invalidation edge);
        * any other newer model keeps the pending op (``updated_pending``).
        Duplicate/stale revisions never clear or ack anything.
        """
        item_id = item.get("id")
        if not isinstance(item_id, str):
            raise AuthorityError("invalid_id")
        rev = item.get("stateRev")
        if type(rev) is not int or rev < 0:
            raise AuthorityError("invalid_number")
        cur = self._items.get(item_id)
        if cur is not None:
            old_rev = cur["stateRev"]
            if rev < old_rev:
                return "stale"
            if rev == old_rev:
                # Idempotent duplicate: never re-apply partial/conflicting state.
                return "duplicate"
            if item.get("kind") != cur.get("kind"):
                raise AuthorityError("kind_changed")
        self._items[item_id] = deepcopy(item)
        self._offline.discard(item_id)
        p = self._pending.get(item_id)
        if p is None:
            return "accepted"
        if item.get("ackOpId") == p.op_id:
            del self._pending[item_id]
            return "acked"
        if not self._model_interactive(item):
            del self._pending[item_id]
            return "invalidated"
        return "updated_pending"

    @staticmethod
    def _model_interactive(item: dict[str, Any]) -> bool:
        """Whether a model item can still accept interactive input (ADR 0004)."""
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

    def set_offline(self, item_id: str, offline: bool = True) -> None:
        self._require(item_id)
        if offline:
            self._offline.add(item_id)
            self._pending.pop(item_id, None)
        else:
            self._offline.discard(item_id)

    def _interactive_props(self, item_id: str) -> tuple[dict[str, Any], dict[str, Any]]:
        item = self._require(item_id)
        props = item.get("props", {})
        if props.get("visible", True) is False:
            raise AuthorityError("not_visible")
        if props.get("enabled", True) is False:
            raise AuthorityError("disabled")
        if props.get("busy", False) is True:
            raise AuthorityError("busy")
        if props.get("status") == "offline" or item_id in self._offline:
            raise AuthorityError("offline")
        return item, props

    @staticmethod
    def _valid_slider_value(props: dict[str, Any], value: Any) -> float:
        if type(value) not in (int, float) or not math.isfinite(value) or abs(value) > v4.MAX_ABS_NUMBER:
            raise AuthorityError("invalid_number")
        mn, mx, step = float(props["min"]), float(props["max"]), float(props["step"])
        if not (mn <= value <= mx):
            raise AuthorityError("value_out_of_range")
        ratio = (value - mn) / step
        if abs(ratio - round(ratio)) > 1e-9:
            raise AuthorityError("not_quantized")
        return float(value)

    def _event(self, event_type: str, item_id: str, op_id: str, **extra: Any) -> dict[str, Any]:
        ev: dict[str, Any] = {
            "schemaVersion": 4, "type": event_type, "groupId": self.group_id,
            "itemId": item_id, "opId": op_id,
        }
        ev.update(extra)
        return v4.validate_event(ev)

    def request_toggle(self, item_id: str, desired: bool, op_id: str, now: float) -> dict[str, Any]:
        if type(desired) is not bool:
            raise AuthorityError("invalid_value")
        item, props = self._interactive_props(item_id)
        if item_id in self._pending:
            raise AuthorityError("pending")
        kind = item["kind"]
        if kind not in ("v4.state_button", "v4.split_state_button", "v4.slider_trailing_button"):
            raise AuthorityError("unsupported_event")
        if kind == "v4.slider_trailing_button" and props.get("mode") != "toggle":
            raise AuthorityError("unsupported_event")
        if props.get("checked", False) == desired:
            raise AuthorityError("no_change")
        ev = self._event("toggle", item_id, op_id, value=desired)
        self._pending[item_id] = Pending(item_id, op_id, "toggle", desired, now + self.timeout_sec)
        return ev

    def request_ephemeral(self, item_id: str, op_id: str, *, more: bool = False) -> dict[str, Any]:
        """Button click or Split more; never blocks a split main pending op."""
        item, props = self._interactive_props(item_id)
        kind = item["kind"]
        if more:
            if kind != "v4.split_state_button":
                raise AuthorityError("unsupported_event")
            if props.get("moreEnabled", True) is False:
                raise AuthorityError("disabled")
            return self._event("more", item_id, op_id)
        if kind not in ("v4.button", "v4.slider_trailing_button"):
            raise AuthorityError("unsupported_event")
        if kind == "v4.slider_trailing_button" and props.get("mode") != "click":
            raise AuthorityError("unsupported_event")
        return self._event("click", item_id, op_id)

    def preview_change(self, item_id: str, value: Any, gesture_id: str) -> dict[str, Any]:
        item, props = self._interactive_props(item_id)
        if item["kind"] != "v4.slider":
            raise AuthorityError("unsupported_event")
        v = self._valid_slider_value(props, value)
        return {
            "schemaVersion": 4, "type": "change", "groupId": self.group_id,
            "itemId": item_id, "gestureId": gesture_id, "value": v,
        }

    def request_commit(self, item_id: str, value: Any, gesture_id: str, op_id: str, now: float) -> dict[str, Any]:
        item, props = self._interactive_props(item_id)
        if item["kind"] != "v4.slider":
            raise AuthorityError("unsupported_event")
        if item_id in self._pending:
            raise AuthorityError("pending")
        v = self._valid_slider_value(props, value)
        ev = self._event("commit", item_id, op_id, gestureId=gesture_id, value=v)
        self._pending[item_id] = Pending(item_id, op_id, "commit", v, now + self.timeout_sec)
        return ev

    def tick(self, now: float) -> list[str]:
        """Expire pending after timeout. No automatic retry. Returns expired ids."""
        expired = sorted(item_id for item_id, p in self._pending.items() if now >= p.deadline)
        for item_id in expired:
            del self._pending[item_id]
        return expired

    def get_display(self, item_id: str) -> dict[str, Any]:
        item = deepcopy(self._require(item_id))
        p = self._pending.get(item_id)
        return {
            "authoritative": item,
            "pending": None if p is None else {
                "opId": p.op_id, "type": p.event_type, "desired": p.desired,
                "deadline": p.deadline,
            },
            "offline": item_id in self._offline,
        }


class SliderEventLane:
    """Per-slider ordered outbox lane.

    Consecutive changes of the current gesture coalesce, but a commit is never
    replaced by any change (same or later gesture). A later gesture's changes
    queue behind a pinned commit.
    """

    def __init__(self) -> None:
        self._events: list[dict[str, Any]] = []

    def push(self, ev: dict[str, Any]) -> None:
        v4.validate_event(ev)
        if ev["type"] not in ("change", "commit"):
            raise AuthorityError("unsupported_event")
        if ev["type"] == "change":
            if self._events and self._events[-1]["type"] == "change" and \
                    self._events[-1]["gestureId"] == ev["gestureId"]:
                self._events[-1] = deepcopy(ev)
            else:
                self._events.append(deepcopy(ev))
            return
        # commit: remove any queued preview changes from this gesture. Earlier
        # commits and other gesture events keep their relative order.
        self._events = [e for e in self._events
                        if not (e["type"] == "change" and e["gestureId"] == ev["gestureId"])]
        self._events.append(deepcopy(ev))

    def snapshot(self) -> list[dict[str, Any]]:
        return deepcopy(self._events)

    def drain(self) -> list[dict[str, Any]]:
        out, self._events = self._events, []
        return deepcopy(out)
