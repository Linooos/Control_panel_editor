"""Small builders for valid v4 control groups and items.

These helpers only assemble plain JSON-compatible dicts. The Hub remains the
authority for schema validation and all business/state checks.
"""
from __future__ import annotations

from typing import Any, Iterable, Mapping


def _item(
    item_id: str,
    slot: str,
    kind: str,
    state_rev: int,
    props: dict[str, Any],
    ack_op_id: str | None,
) -> dict[str, Any]:
    if type(state_rev) is not int or state_rev < 0:
        raise ValueError("state_rev must be a non-negative integer")
    item: dict[str, Any] = {
        "id": item_id,
        "slot": slot,
        "kind": kind,
        "stateRev": state_rev,
        "props": props,
    }
    if ack_op_id is not None:
        item["ackOpId"] = ack_op_id
    return item


def slider_item(
    item_id: str,
    *,
    min: int | float = 0,
    max: int | float = 100,
    step: int | float = 1,
    value: int | float = 0,
    slot: str = "main",
    state_rev: int = 0,
    ack_op_id: str | None = None,
    **props: Any,
) -> dict[str, Any]:
    """Build a ``v4.slider`` item; extra keyword args become closed-set props."""
    merged: dict[str, Any] = {"min": min, "max": max, "step": step, "value": value}
    merged.update(props)
    return _item(item_id, slot, "v4.slider", state_rev, merged, ack_op_id)


def state_button_item(
    item_id: str,
    *,
    label: str | None = None,
    glyph: str | None = None,
    checked: bool = False,
    slot: str = "state",
    state_rev: int = 0,
    ack_op_id: str | None = None,
    **props: Any,
) -> dict[str, Any]:
    """Build a ``v4.state_button`` item (requires a label or glyph)."""
    if label is None and glyph is None:
        raise ValueError("state_button_item requires label or glyph")
    merged: dict[str, Any] = {"checked": checked}
    if label is not None:
        merged["label"] = label
    if glyph is not None:
        merged["glyph"] = glyph
    merged.update(props)
    return _item(item_id, slot, "v4.state_button", state_rev, merged, ack_op_id)


def button_item(
    item_id: str,
    *,
    label: str | None = None,
    glyph: str | None = None,
    slot: str = "action",
    state_rev: int = 0,
    ack_op_id: str | None = None,
    **props: Any,
) -> dict[str, Any]:
    """Build a ``v4.button`` item (requires a label or glyph)."""
    if label is None and glyph is None:
        raise ValueError("button_item requires label or glyph")
    merged: dict[str, Any] = {}
    if label is not None:
        merged["label"] = label
    if glyph is not None:
        merged["glyph"] = glyph
    merged.update(props)
    return _item(item_id, slot, "v4.button", state_rev, merged, ack_op_id)


def text_item(
    item_id: str,
    text: str,
    *,
    slot: str = "value",
    state_rev: int = 0,
    **props: Any,
) -> dict[str, Any]:
    """Build a ``v4.text`` item."""
    merged = {"text": text}
    merged.update(props)
    return _item(item_id, slot, "v4.text", state_rev, merged, None)


def icon_item(
    item_id: str,
    glyph: str,
    *,
    slot: str = "lead",
    state_rev: int = 0,
    **props: Any,
) -> dict[str, Any]:
    """Build a ``v4.icon`` item."""
    merged = {"glyph": glyph}
    merged.update(props)
    return _item(item_id, slot, "v4.icon", state_rev, merged, None)


def group(
    group_id: str,
    *,
    title: str,
    template: str,
    items: Iterable[Mapping[str, Any]],
) -> dict[str, Any]:
    """Build the closed top-level group object."""
    return {
        "id": group_id,
        "title": title,
        "template": template,
        "items": [dict(item) for item in items],
    }
