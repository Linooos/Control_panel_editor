"""Pure legacy v2 snapshot -> v4 snapshot DTO compatibility projection.

This adapter reads a legacy ``/v2/snapshot`` document (either the inner
snapshot ``{proto,schemaVersion,rows,tiles,...}`` or the debug wrapper
``{snapshot:{...}, ...}``) and projects it into the whitelisted v4 snapshot
DTO consumed by v4 Hook/App readers. It never calls the network, never mutates
its input, and never reads Hub internals beyond the given dict.

Mapping (fail-closed per legacy row or tile -> one v4 group):

* ``inline-slider`` rows (lead icon / main slider / detail text)
  -> ``v4.slider_row`` (main slider, lead icon, value text).
* ``flex-left`` rows with a slider: exactly one icon / one slider / at most one
  button / at most one text fit ``v4.slider_row`` (button -> trail
  ``v4.slider_trailing_button`` in ``click`` mode, text -> value ``v4.text``).
  Two buttons or additional icons/texts are NOT representable and the whole
  group is skipped with an ``unsupported_flex_shape`` diagnostic.
* ``flex-left`` rows without a slider: one button (+ optional icon/text) maps
  to ``v4.action_tile``; icon + text (no button) maps to ``v4.info_row``.
* tiles: ``action`` -> ``v4.action_tile``/``v4.button``; ``toggle`` ->
  ``v4.action_tile``/``v4.state_button`` (``checked=active``); ``toggle-split``
  -> ``v4.split_tile``/``v4.split_state_button`` (``checked=active``).

Legacy glyphs outside ``control_v4.ALLOWED_GLYPHS`` are substituted with the
compiled fallback glyph (``FALLBACK_GLYPH``) and reported as a warning, so
semantic state (title/checked/enabled) is preserved without rendering a glyph
the v4 renderer cannot draw. Legacy fixed ``length`` attributes have no v4
equivalent and are dropped with an informational diagnostic.

``stateRev`` for projected items is a deterministic projection fingerprint,
not a Provider authority counter: high 32 bits are the legacy ``layoutRev``
(0 when absent/invalid), low 32 bits are CRC32 of the canonical projected
item payload. Identical input always yields the identical revision; changed
content yields a different revision. ``ackOpId``/pending are never fabricated.

Every emitted group is validated with ``control_v4.validate_group``; any
failure skips that group with a diagnostic (zero partial groups). Structural
limits (providers/groups) and the 256 KiB frame bound are enforced with
deterministic truncation and diagnostics.
"""
from __future__ import annotations

import json
import zlib
from typing import Any

from . import control_v4 as v4
from .control_v4_runtime import (
    MAX_FRAME_BYTES, MAX_GROUPS_PER_PROVIDER, MAX_GROUPS_TOTAL, MAX_PROVIDERS,
    PROVIDER_ID_RE, SCHEMA_VERSION,
)

__all__ = ["legacy_snapshot_to_v4", "FALLBACK_GLYPH", "LEGACY_TEMPLATE_MAP"]

#: Compiled v4 glyph used when a legacy glyph is not in the v4 icon table.
FALLBACK_GLYPH = "\ue713"

#: Informational mapping table for callers/tests.
LEGACY_TEMPLATE_MAP = {
    "inline-slider": {"slider": "v4.slider_row", "media": None},
    "flex-left": {"slider": "v4.slider_row", "no_slider_button": "v4.action_tile",
                  "no_slider_icon_text": "v4.info_row"},
    "tile:action": "v4.action_tile",
    "tile:toggle": "v4.action_tile",
    "tile:toggle-split": "v4.split_tile",
}

_BIDI_CHARS = frozenset({
    "\u061c", "\u200e", "\u200f",
    *(chr(x) for x in range(0x202A, 0x202F)),
    *(chr(x) for x in range(0x2066, 0x206A)),
})


def _diag(diags: list[dict[str, Any]], severity: str, code: str, message: str, **fields: Any) -> None:
    entry: dict[str, Any] = {"severity": severity, "code": code, "message": message}
    for key, value in fields.items():
        if value is not None:
            entry[key] = value
    diags.append(entry)


def _valid_title(value: Any, limit: int = 64) -> bool:
    if not isinstance(value, str) or not (1 <= len(value) <= limit):
        return False
    for ch in value:
        cp = ord(ch)
        if (cp < 0x20 or 0x7F <= cp <= 0x9F or cp in (0x2028, 0x2029)
                or ch in _BIDI_CHARS or 0xD800 <= cp <= 0xDFFF):
            return False
    return True


def _encoded_size(value: Any) -> int:
    return len(json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8"))


def _state_rev(layout_rev: Any, payload: dict[str, Any]) -> int:
    layout = layout_rev if type(layout_rev) is int and 0 <= layout_rev <= 0x7FFFFFFF else 0
    try:
        canonical = json.dumps(payload, ensure_ascii=False, separators=(",", ":"),
                               sort_keys=True, allow_nan=False).encode("utf-8")
    except (TypeError, ValueError):
        # Invalid payload values are rejected later by control_v4 validation.
        canonical = repr(payload).encode("utf-8", "backslashreplace")
    return (layout << 32) | (zlib.crc32(canonical) & 0xFFFFFFFF)


def _map_glyph(glyph: Any, diags: list[dict[str, Any]], **ctx: Any) -> str:
    if isinstance(glyph, str) and glyph in v4.ALLOWED_GLYPHS:
        return glyph
    _diag(diags, "warning", "glyph_substituted",
          "legacy glyph is not in the v4 compiled glyph table; using fallback glyph",
          original=glyph if isinstance(glyph, str) else None, replacement=FALLBACK_GLYPH, **ctx)
    return FALLBACK_GLYPH


def _item(item_id: str, slot: str, kind: str, props: dict[str, Any], layout_rev: Any,
          context: dict[str, Any]) -> dict[str, Any]:
    payload = {"provider": context.get("provider"), "group": context.get("group"),
               "legacy": context.get("legacy"), "item": item_id, "slot": slot,
               "kind": kind, "props": props}
    return {"id": item_id, "slot": slot, "kind": kind,
            "stateRev": _state_rev(layout_rev, payload), "props": props}


def _slider_props(raw_props: dict[str, Any], raw_state: dict[str, Any]) -> dict[str, Any]:
    props: dict[str, Any] = {
        "visible": True,
        "enabled": raw_state.get("enabled", True) if isinstance(raw_state.get("enabled", True), bool) else True,
        "busy": False,
        "min": raw_props.get("min"),
        "max": raw_props.get("max"),
        "step": raw_props.get("step"),
        "value": raw_state.get("value", raw_props.get("value")),
        "unit": raw_props.get("unit", ""),
        "showValue": True,
    }
    if props["unit"] is None:
        props["unit"] = ""
    label = raw_props.get("label")
    if isinstance(label, str) and label:
        props["automationName"] = label
    return props


def _icon_props(raw_props: dict[str, Any], diags: list[dict[str, Any]], **ctx: Any) -> dict[str, Any]:
    return {"visible": True, "glyph": _map_glyph(raw_props.get("glyph"), diags, **ctx)}


def _text_props(raw_props: dict[str, Any], raw_state: dict[str, Any]) -> dict[str, Any]:
    return {"visible": True, "text": raw_state.get("text", raw_props.get("text", ""))}


def _button_parts(raw_props: dict[str, Any], raw_state: dict[str, Any]) -> tuple[Any, str, bool]:
    enabled = raw_state.get("enabled", True)
    label = raw_props.get("label", "")
    return raw_props.get("glyph"), label if isinstance(label, str) else "", enabled if isinstance(enabled, bool) else True


def _row_group(row: dict[str, Any], provider_title: str, diags: list[dict[str, Any]],
               provider_id: Any) -> dict[str, Any] | None:
    rid = row.get("id")
    legacy_template = row.get("template")
    raw_items = row.get("items")
    layout_rev = row.get("layoutRev")
    ctx_base = {"provider": provider_id, "legacyId": rid, "source": "row"}

    if not isinstance(rid, str) or not v4.ID_RE.fullmatch(rid):
        _diag(diags, "error", "invalid_group_id", "legacy row id cannot be a v4 group id", **ctx_base)
        return None
    if not isinstance(raw_items, list) or not raw_items:
        _diag(diags, "error", "unsupported_row_shape", "legacy row has no items", **ctx_base)
        return None

    parts: list[dict[str, Any]] = []
    for raw in raw_items:
        if not isinstance(raw, dict):
            _diag(diags, "error", "invalid_row_item", "legacy row item is not an object", **ctx_base)
            return None
        legacy_slot = raw.get("slot")
        kernel = raw.get("kernel")
        raw_props = raw.get("props")
        raw_state = raw.get("state", {})
        if raw_state is None:
            raw_state = {}
        if not isinstance(legacy_slot, str) or not v4.ID_RE.fullmatch(legacy_slot):
            _diag(diags, "error", "invalid_item_id", "legacy slot cannot be a v4 item id",
                  item=str(legacy_slot) if legacy_slot is not None else None, **ctx_base)
            return None
        if not isinstance(raw_props, dict) or not isinstance(raw_state, dict):
            _diag(diags, "error", "invalid_row_item", "legacy item props/state must be objects",
                  item=legacy_slot, **ctx_base)
            return None
        if kernel not in ("icon", "slider", "text.detail", "button.icon"):
            _diag(diags, "error", "unsupported_primitive", "legacy kernel has no v4 mapping",
                  kernel=str(kernel) if kernel is not None else None, item=legacy_slot, **ctx_base)
            return None
        if "length" in raw and raw.get("length") != "fill":
            _diag(diags, "info", "length_ignored", "legacy fixed length has no v4 equivalent",
                  item=legacy_slot, length=raw.get("length") if isinstance(raw.get("length"), int) else str(raw.get("length")),
                  **ctx_base)
        parts.append({"kernel": kernel, "id": legacy_slot, "props": raw_props, "state": raw_state})

    def pick(kernel: str) -> list[dict[str, Any]]:
        return [p for p in parts if p["kernel"] == kernel]

    icons = pick("icon")
    sliders = pick("slider")
    buttons = pick("button.icon")
    texts = pick("text.detail")

    assignments: list[tuple[str, str, str, dict[str, Any]]] = []
    template: str
    if legacy_template == "inline-slider":
        if len(sliders) != 1 or len(buttons) != 0 or len(icons) > 1 or len(texts) > 1:
            _diag(diags, "error", "unsupported_row_shape",
                  "inline-slider must contain exactly one slider, at most one icon and one text",
                  template=legacy_template, **ctx_base)
            return None
        template = "v4.slider_row"
        assignments.append(("main", sliders[0]["id"], "v4.slider", _slider_props(sliders[0]["props"], sliders[0]["state"])))
        if icons:
            assignments.append(("lead", icons[0]["id"], "v4.icon",
                                _icon_props(icons[0]["props"], diags, provider=provider_id, legacyId=rid,
                                            item=icons[0]["id"], source="row")))
        if texts:
            assignments.append(("value", texts[0]["id"], "v4.text", _text_props(texts[0]["props"], texts[0]["state"])))
    elif legacy_template == "flex-left":
        if len(sliders) == 1 and len(buttons) <= 1 and len(icons) <= 1 and len(texts) <= 1:
            template = "v4.slider_row"
            assignments.append(("main", sliders[0]["id"], "v4.slider",
                                _slider_props(sliders[0]["props"], sliders[0]["state"])))
            if icons:
                assignments.append(("lead", icons[0]["id"], "v4.icon",
                                    _icon_props(icons[0]["props"], diags, provider=provider_id, legacyId=rid,
                                                item=icons[0]["id"], source="row")))
            if buttons:
                b = buttons[0]
                glyph, label, enabled = _button_parts(b["props"], b["state"])
                trail = {"visible": True, "enabled": enabled, "mode": "click",
                         "glyph": _map_glyph(glyph, diags, provider=provider_id, legacyId=rid,
                                             item=b["id"], source="row")}
                if label:
                    trail["automationName"] = label
                assignments.append(("trail", b["id"], "v4.slider_trailing_button", trail))
            if texts:
                assignments.append(("value", texts[0]["id"], "v4.text",
                                    _text_props(texts[0]["props"], texts[0]["state"])))
        elif len(sliders) == 0 and len(buttons) == 1 and len(icons) <= 1 and len(texts) <= 1:
            template = "v4.action_tile"
            b = buttons[0]
            glyph, label, enabled = _button_parts(b["props"], b["state"])
            action_props: dict[str, Any] = {"visible": True, "enabled": enabled,
                                            "glyph": _map_glyph(glyph, diags, provider=provider_id,
                                                                legacyId=rid, item=b["id"], source="row")}
            if label:
                action_props["label"] = label
            assignments.append(("action", b["id"], "v4.button", action_props))
            if icons:
                assignments.append(("badge", icons[0]["id"], "v4.icon",
                                    _icon_props(icons[0]["props"], diags, provider=provider_id, legacyId=rid,
                                                item=icons[0]["id"], source="row")))
            if texts:
                assignments.append(("label", texts[0]["id"], "v4.text",
                                    _text_props(texts[0]["props"], texts[0]["state"])))
        elif len(sliders) == 0 and len(buttons) == 0 and len(icons) == 1 and len(texts) == 1:
            template = "v4.info_row"
            assignments.append(("lead", icons[0]["id"], "v4.icon",
                                _icon_props(icons[0]["props"], diags, provider=provider_id, legacyId=rid,
                                            item=icons[0]["id"], source="row")))
            assignments.append(("text", texts[0]["id"], "v4.text",
                                _text_props(texts[0]["props"], texts[0]["state"])))
        else:
            _diag(diags, "error", "unsupported_flex_shape",
                  "flex-left composition has no lossless v4 template mapping",
                  template=legacy_template, icons=len(icons), sliders=len(sliders),
                  buttons=len(buttons), texts=len(texts), **ctx_base)
            return None
    else:
        _diag(diags, "error", "unsupported_template", "legacy row template has no v4 mapping",
              template=str(legacy_template) if legacy_template is not None else None, **ctx_base)
        return None

    rank = {slot: idx for idx, slot in enumerate(v4.TEMPLATES[template].keys())}
    assignments.sort(key=lambda entry: rank[entry[0]])
    items = [_item(item_id, slot, kind, props, layout_rev,
                   {"provider": provider_id, "group": rid, "legacy": "row"})
             for slot, item_id, kind, props in assignments]
    return {"id": rid, "title": provider_title, "template": template, "items": items}


def _tile_group(tile: dict[str, Any], diags: list[dict[str, Any]], provider_id: Any) -> dict[str, Any] | None:
    tid = tile.get("id")
    ctx = {"provider": provider_id, "legacyId": tid, "source": "tile"}
    if not isinstance(tid, str) or not v4.ID_RE.fullmatch(tid):
        _diag(diags, "error", "invalid_group_id", "legacy tile id cannot be a v4 group id", **ctx)
        return None
    legacy_kind = tile.get("kind")
    title = tile.get("title")
    if not _valid_title(title):
        _diag(diags, "error", "invalid_tile_title", "legacy tile title is not a valid v4 label",
              tileKind=str(legacy_kind) if legacy_kind is not None else None, **ctx)
        return None
    layout_rev = tile.get("layoutRev")
    glyph = _map_glyph(tile.get("glyph"), diags, **ctx)
    if legacy_kind == "action":
        template, kind = "v4.action_tile", "v4.button"
        props: dict[str, Any] = {"visible": True, "enabled": True, "glyph": glyph, "label": title}
    elif legacy_kind == "toggle":
        active = tile.get("active")
        if type(active) is not bool:
            _diag(diags, "error", "invalid_active", "legacy toggle tile requires boolean active", **ctx)
            return None
        template, kind = "v4.action_tile", "v4.state_button"
        props = {"visible": True, "enabled": True, "glyph": glyph, "label": title, "checked": active}
    elif legacy_kind == "toggle-split":
        active = tile.get("active")
        if type(active) is not bool:
            _diag(diags, "error", "invalid_active", "legacy toggle-split tile requires boolean active", **ctx)
            return None
        template, kind = "v4.split_tile", "v4.split_state_button"
        props = {"visible": True, "enabled": True, "glyph": glyph, "label": title,
                 "checked": active, "moreEnabled": True}
    else:
        _diag(diags, "error", "unsupported_tile_kind", "legacy tile kind has no v4 mapping",
              tileKind=str(legacy_kind) if legacy_kind is not None else None, **ctx)
        return None
    item = _item(tid, "action", kind, props, layout_rev, {"provider": provider_id, "group": tid, "legacy": "tile"})
    return {"id": tid, "title": title, "template": template, "items": [item]}


def _provider_title_from_record(record: dict[str, Any], source: str) -> Any:
    # Legacy rows carry the provider title in "title"; tiles carry their own
    # title there and the provider title in "providerTitle".
    return record.get("providerTitle") if source == "tile" else record.get("title")


def legacy_snapshot_to_v4(v2_snapshot: dict[str, Any]) -> tuple[dict[str, Any], list[dict[str, Any]]]:
    """Project a legacy v2 snapshot into a validated v4 snapshot DTO.

    Returns ``(snapshot_v4, diagnostics)``. Diagnostics are plain dicts with
    ``severity`` (``error``/``warning``/``info``), ``code``, ``message`` and
    optional context fields (``provider``, ``legacyId``, ``item``, ...).
    Invalid/unsupported legacy groups are skipped whole (never partially
    rendered) while independent valid groups continue to project.
    """
    if not isinstance(v2_snapshot, dict):
        raise ValueError("v2 snapshot must be a JSON object")
    doc: Any = v2_snapshot
    if isinstance(doc.get("snapshot"), dict) and "rows" not in doc and "tiles" not in doc:
        doc = doc["snapshot"]
    if not isinstance(doc, dict):
        raise ValueError("v2 snapshot.snapshot must be an object")
    if "schemaVersion" in doc and doc.get("schemaVersion") != 2:
        raise ValueError("expected legacy snapshot schemaVersion 2")
    if "proto" in doc and doc.get("proto") != 2:
        raise ValueError("expected legacy snapshot proto 2")
    rows = doc.get("rows", [])
    tiles = doc.get("tiles", [])
    if not isinstance(rows, list) or not isinstance(tiles, list):
        raise ValueError("legacy snapshot rows/tiles must be arrays")

    diags: list[dict[str, Any]] = []
    seq = doc.get("seq", 0)
    if type(seq) is not int or seq < 0:
        _diag(diags, "warning", "invalid_seq", "legacy snapshot seq is not a non-negative integer; using 0")
        seq = 0

    providers: dict[str, dict[str, Any]] = {}
    total_groups = 0

    def ensure_provider(record: dict[str, Any], source: str) -> dict[str, Any] | None:
        pid = record.get("provider")
        if not isinstance(pid, str) or not PROVIDER_ID_RE.fullmatch(pid):
            _diag(diags, "error", "invalid_provider_id", "legacy provider id cannot be a v4 provider id",
                  provider=str(pid) if pid is not None else None, source=source,
                  legacyId=str(record.get("id")) if isinstance(record.get("id"), str) else None)
            return None
        existing = providers.get(pid)
        if existing is not None:
            return existing
        if len(providers) >= MAX_PROVIDERS:
            _diag(diags, "error", "provider_limit", f"at most {MAX_PROVIDERS} providers can be projected",
                  provider=pid, source=source,
                  legacyId=str(record.get("id")) if isinstance(record.get("id"), str) else None)
            return None
        title = _provider_title_from_record(record, source)
        if not _valid_title(title):
            _diag(diags, "warning", "provider_title_remapped",
                  "legacy provider title is not a valid v4 title; using provider id",
                  provider=pid, source=source)
            title = pid
        order = record.get("order", 100)
        if type(order) is not int or not (-1000 <= order <= 1000):
            _diag(diags, "warning", "provider_order_defaulted",
                  "legacy provider order is invalid; using 100", provider=pid, source=source)
            order = 100
        online = record.get("online", True)
        if type(online) is not bool:
            online = True
        entry = {"id": pid, "title": title, "order": order, "online": online,
                 "groups": [], "group_ids": set()}
        providers[pid] = entry
        return entry

    for source, records in (("row", rows), ("tile", tiles)):
        for record in records:
            if not isinstance(record, dict):
                _diag(diags, "error", "invalid_legacy_record",
                      f"legacy {source} record is not an object", source=source)
                continue
            provider = ensure_provider(record, source)
            if provider is None:
                continue
            pid = provider["id"]
            legacy_id = record.get("id")
            if source == "row":
                group = _row_group(record, provider["title"], diags, pid)
            else:
                group = _tile_group(record, diags, pid)
            if group is None:
                continue
            ctx = {"provider": pid, "source": source,
                   "legacyId": legacy_id if isinstance(legacy_id, str) else None}
            # Resolve group-id collisions inside one provider before validation.
            if group["id"] in provider["group_ids"]:
                remapped = ("row." if source == "row" else "tile.") + group["id"]
                if len(remapped) <= 48 and v4.ID_RE.fullmatch(remapped) and remapped not in provider["group_ids"]:
                    _diag(diags, "warning", "group_id_remapped",
                          "legacy id collides with another group in this provider; using a prefixed v4 group id",
                          original=group["id"], remapped=remapped, **ctx)
                    group["id"] = remapped
                else:
                    _diag(diags, "error", "duplicate_group_id",
                          "legacy group id collides with an existing v4 group in this provider", **ctx)
                    continue
            try:
                v4.validate_group(group)
            except v4.ControlV4Error as exc:
                _diag(diags, "error", "v4_validation_failed",
                      "projected group fails v4 validation and was skipped",
                      legacyCode=exc.code, path=exc.path, **ctx)
                continue
            if len(provider["groups"]) >= MAX_GROUPS_PER_PROVIDER:
                _diag(diags, "error", "group_limit",
                      f"at most {MAX_GROUPS_PER_PROVIDER} groups per provider can be projected",
                      limit=MAX_GROUPS_PER_PROVIDER, **ctx)
                continue
            if total_groups >= MAX_GROUPS_TOTAL:
                _diag(diags, "error", "group_limit",
                      f"at most {MAX_GROUPS_TOTAL} groups in total can be projected",
                      limit=MAX_GROUPS_TOTAL, **ctx)
                continue
            provider["groups"].append(group)
            provider["group_ids"].add(group["id"])
            total_groups += 1

    ordered = sorted(providers.values(), key=lambda item: (item["order"], item["id"]))
    snapshot: dict[str, Any] = {
        "schemaVersion": SCHEMA_VERSION,
        "seq": seq,
        "providers": [
            {"id": p["id"], "title": p["title"], "order": p["order"], "online": p["online"],
             "groups": p["groups"]}
            for p in ordered
        ],
        "truncated": False,
    }
    if _encoded_size(snapshot) > MAX_FRAME_BYTES:
        snapshot["truncated"] = True
        original_groups = sum(len(p["groups"]) for p in snapshot["providers"])
        while _encoded_size(snapshot) > MAX_FRAME_BYTES:
            removed = False
            for prov in reversed(snapshot["providers"]):
                if prov["groups"]:
                    prov["groups"].pop()
                    removed = True
                    break
            if removed:
                continue
            if snapshot["providers"]:
                snapshot["providers"].pop()
                continue
            break
        kept_groups = sum(len(p["groups"]) for p in snapshot["providers"])
        _diag(diags, "warning", "snapshot_truncated",
              "v4 projection exceeded the 256 KiB frame bound; trailing groups/providers were dropped",
              originalGroups=original_groups, keptGroups=kept_groups)
    return snapshot, diags
