"""Strict v2 manifest validation: rows, tiles, state patches, fixed-point milli."""
from __future__ import annotations

from decimal import Decimal, InvalidOperation, ROUND_HALF_UP
import math
import re

from .constants import (
    ApiError, KERNEL_PATCH_FIELDS, KERNEL_PROPS, KERNEL_REQUIRED_PROPS,
    MAX_ITEMS_PER_ROW, MAX_ROWS_PER_PROVIDER, MAX_TILES_PER_PROVIDER,
    ROW_ID_RE, SLOT_RE, TILE_ID_RE, TILE_KINDS, TOGGLE_KINDS,
)

ROW_ID = re.compile(ROW_ID_RE)
TILE_ID = re.compile(TILE_ID_RE)
SLOT = re.compile(SLOT_RE)
MILLI = Decimal(1000)
_ALLOWED_TILE_FIELDS = {"id", "kind", "glyph", "title", "active"}


def is_bool(v):
    return isinstance(v, bool)


def is_number(v):
    return not isinstance(v, bool) and isinstance(v, (int, float, Decimal))


def text_ok(s, min_cp=0, max_cp=None, max_bytes=None, allow_newline=False):
    if not isinstance(s, str):
        return False
    if len(s) < min_cp or (max_cp is not None and len(s) > max_cp):
        return False
    try:
        b = s.encode("utf-8", "strict")
    except UnicodeEncodeError:
        return False
    if max_bytes is not None and len(b) > max_bytes:
        return False
    for ch in s:
        o = ord(ch)
        if o == 0 or 0x7F <= o <= 0x9F:
            return False
        if o < 0x20 and not (allow_newline and ch in "\r\n\t"):
            return False
        if 0xD800 <= o <= 0xDFFF:
            return False
        if 0x202A <= o <= 0x202E or 0x2066 <= o <= 0x2069 or o in (0x200E, 0x200F):
            return False
    return True


def to_milli(v, field="value"):
    """Decimal/int/float -> integer milli-units, half-up, finite, bounded."""
    if not is_number(v):
        raise ApiError(422, "invalid_number", f"{field} must be a number")
    try:
        if isinstance(v, float) and not math.isfinite(v):
            raise ValueError("non-finite")
        d = v if isinstance(v, Decimal) else Decimal(str(v))
        if not d.is_finite():
            raise ValueError("non-finite")
        m = int((d * MILLI).quantize(Decimal("1"), rounding=ROUND_HALF_UP))
    except (InvalidOperation, ValueError, OverflowError):
        raise ApiError(422, "invalid_number", f"{field} must be finite")
    if abs(m) > 1_000_000_000:
        raise ApiError(422, "number_out_of_range", f"{field} out of range")
    return m


def milli_out(m):
    """Round-trippable JSON number (int when exact, else shortest decimal repr)."""
    m = int(m)
    if m % 1000 == 0:
        return m // 1000
    return m / 1000.0


def quantize_value(m, min_m, max_m, step_m):
    """Clamp into [min,max] and round half-up onto the integer step grid."""
    m = max(min_m, min(max_m, m))
    steps = (m - min_m) // step_m
    rem = (m - min_m) - steps * step_m
    if rem * 2 >= step_m:
        steps += 1
    return max(min_m, min(max_m, min_m + steps * step_m))


def validate_glyph(glyph, field="glyph"):
    if not isinstance(glyph, str) or len(glyph) != 1 or ord(glyph) < 0x20 or not text_ok(glyph, 1, 1, 8):
        raise ApiError(422, "invalid_glyph", f"{field} must be one non-control character")
    return glyph


def _props_object(props):
    if not isinstance(props, dict):
        raise ApiError(422, "invalid_props", "props must be an object")


def _closed_props(props, kernel):
    _props_object(props)
    allowed = KERNEL_PROPS[kernel]
    for k in props:
        if k not in allowed:
            raise ApiError(422, "unknown_props_field", f"field not allowed in {kernel} props: {k!r}")
    for k in KERNEL_REQUIRED_PROPS[kernel]:
        if k not in props:
            raise ApiError(422, "missing_field", f"{kernel} props require {k}")


def props_icon(props):
    _closed_props(props, "icon")
    return {"glyph": validate_glyph(props["glyph"])}


def props_button(props):
    _closed_props(props, "button.icon")
    glyph = validate_glyph(props["glyph"])
    label = props["label"]
    # Button label is its accessibility name; empty is tolerated (SDK default)
    # but control/bidi characters and overlong strings are not.
    if not isinstance(label, str) or not text_ok(label, 0, 32, 128):
        raise ApiError(422, "invalid_label", "button label must be <=32 chars")
    return {"glyph": glyph, "label": label}


def props_text(props):
    _closed_props(props, "text.detail")
    text = props["text"]
    if not isinstance(text, str) or not text_ok(text, 0, 64, 256):
        raise ApiError(422, "invalid_text", "text must be a string of at most 64 characters / 256 bytes")
    return {"text": text}


def props_slider(props, row_id):
    _closed_props(props, "slider")
    label = props.get("label", row_id)
    if label is None:
        label = row_id
    if not isinstance(label, str) or not text_ok(label, 1, 32, 128):
        raise ApiError(422, "invalid_label", "label must be 1..32 characters / 128 bytes")
    unit = props.get("unit", "")
    if unit is None:
        unit = ""
    if not isinstance(unit, str) or not text_ok(unit, 0, 8, 24):
        raise ApiError(422, "invalid_unit", "unit must be at most 8 characters / 24 bytes")
    min_m = to_milli(props["min"], "min")
    max_m = to_milli(props["max"], "max")
    step_m = to_milli(props["step"], "step")
    if max_m <= min_m:
        raise ApiError(422, "invalid_range", "max must exceed min")
    if step_m <= 0 or step_m > max_m - min_m:
        raise ApiError(422, "invalid_step", "bad step")
    if (max_m - min_m) % step_m != 0:
        raise ApiError(422, "range_not_step_aligned", "max-min must be a multiple of step")
    val_m = quantize_value(to_milli(props["value"], "value"), min_m, max_m, step_m)
    public = milli_out(val_m)
    return (
        {"label": label, "min": milli_out(min_m), "max": milli_out(max_m),
         "step": milli_out(step_m), "value": public, "unit": unit},
        {"value": public, "enabled": True},
    )


def _validate_length_value(lv, cfg):
    if isinstance(lv, str):
        if lv == "fill":
            return "fill"
        raise ApiError(422, "invalid_length", "length must be 'fill' or an integer DIP")
    if type(lv) is int:
        if not cfg["allowFixed"] or not (cfg["min"] <= lv <= cfg["max"]):
            raise ApiError(422, "invalid_length", "fixed length is not allowed by this preset")
        return lv
    raise ApiError(422, "invalid_length", "length must be 'fill' or an integer DIP")


def _length_equal(a, b):
    return type(a) is type(b) and a == b


def _resolve_item_length(raw, preset, has_pin=False, pin=None):
    has_raw = "length" in raw
    kernel = preset["kernel"]
    if kernel != "slider":
        if has_raw:
            raise ApiError(422, "length_not_supported", "this primitive does not accept a length")
        return None
    cfg = preset["length"]
    if has_pin:
        if has_raw and not _length_equal(raw["length"], pin):
            raise ApiError(422, "length_pinned", "template pins a different length for this slot")
        return pin
    if has_raw:
        return _validate_length_value(raw["length"], cfg)
    return cfg["default"]


def _item_envelope(catalog, raw):
    if not isinstance(raw, dict):
        raise ApiError(422, "invalid_item", "each row item must be an object")
    for k in raw:
        if k not in ("slot", "primitive", "props", "length"):
            raise ApiError(422, "unknown_item_field", f"unknown item field: {k!r}")
    for k in ("slot", "primitive", "props"):
        if k not in raw:
            raise ApiError(422, "missing_field", f"item requires {k}")
    slot = raw["slot"]
    if not isinstance(slot, str) or not SLOT.fullmatch(slot):
        raise ApiError(422, "invalid_slot", "slot must match ^[a-z][a-z0-9-]{0,15}$")
    prim = raw["primitive"]
    if not isinstance(prim, str) or prim not in catalog.primitives:
        raise ApiError(422, "unknown_primitive", "primitive preset is not declared by the catalog")
    return slot, prim, catalog.primitives[prim]


def _build_item(slot, prim, preset, raw, row_id, length):
    kernel = preset["kernel"]
    props = raw["props"]
    if kernel == "icon":
        item = {"slot": slot, "primitive": prim, "kernel": "icon", "props": props_icon(props)}
    elif kernel == "slider":
        p, s = props_slider(props, row_id)
        item = {"slot": slot, "primitive": prim, "kernel": "slider", "length": length,
                "props": p, "state": s}
    elif kernel == "text.detail":
        p = props_text(props)
        item = {"slot": slot, "primitive": prim, "kernel": "text.detail",
                "props": p, "state": {"text": p["text"]}}
    elif kernel == "button.icon":
        p = props_button(props)
        item = {"slot": slot, "primitive": prim, "kernel": "button.icon",
                "props": p, "state": {"enabled": True}}
    else:  # pragma: no cover - catalog validation prevents this
        raise ApiError(422, "unknown_kernel", "unsupported kernel")
    return item


def _items_fixed(catalog, tpl, items_raw, row_id):
    slots = {s["slot"]: s for s in tpl["row"]}
    by_slot = {}
    for raw in items_raw:
        slot, prim, preset = _item_envelope(catalog, raw)
        sdef = slots.get(slot)
        if sdef is None:
            raise ApiError(422, "unknown_slot", f"slot {slot!r} is not declared by template")
        if slot in by_slot:
            raise ApiError(422, "duplicate_slot", f"slot {slot!r} appears more than once")
        if prim != sdef["primitive"]:
            raise ApiError(422, "primitive_mismatch", f"slot {slot!r} requires primitive {sdef['primitive']!r}")
        has_pin = "length" in sdef
        length = _resolve_item_length(raw, preset, has_pin, sdef.get("length"))
        by_slot[slot] = _build_item(slot, prim, preset, raw, row_id, length)
    out = []
    for sdef in tpl["row"]:
        name = sdef["slot"]
        if name in by_slot:
            out.append(by_slot[name])
        elif sdef["required"]:
            raise ApiError(422, "missing_slot", f"required slot {name!r} is missing")
    return out


def _items_flex(catalog, tpl, items_raw, row_id):
    lim = tpl["limits"]
    n = len(items_raw)
    if n < lim["minItems"] or n > lim["maxItems"]:
        raise ApiError(422, "item_limit", f"flex template accepts {lim['minItems']}..{lim['maxItems']} items")
    allowed = set(tpl["allowed"])
    seen = set()
    out = []
    sliders = 0
    buttons = 0
    for raw in items_raw:
        slot, prim, preset = _item_envelope(catalog, raw)
        if slot in seen:
            raise ApiError(422, "duplicate_slot", f"slot {slot!r} appears more than once")
        seen.add(slot)
        if prim not in allowed:
            raise ApiError(422, "primitive_not_allowed", f"primitive {prim!r} is not allowed by template")
        kernel = preset["kernel"]
        if kernel == "slider":
            sliders += 1
            if sliders > lim["maxSlider"]:
                raise ApiError(422, "slider_limit", "too many sliders for this flex template")
        elif kernel == "button.icon":
            buttons += 1
            if buttons > lim["maxButtons"]:
                raise ApiError(422, "button_limit", "too many buttons for this flex template")
        length = _resolve_item_length(raw, preset)
        out.append(_build_item(slot, prim, preset, raw, row_id, length))
    return out


def normalize_rows(catalog, raw_rows):
    """Validate the whole rows manifest; raise before any mutation."""
    if not isinstance(raw_rows, list):
        raise ApiError(422, "invalid_rows", "rows must be an array")
    if len(raw_rows) > MAX_ROWS_PER_PROVIDER:
        raise ApiError(422, "row_limit", f"at most {MAX_ROWS_PER_PROVIDER} rows per provider")
    out = []
    seen = set()
    for raw in raw_rows:
        if not isinstance(raw, dict):
            raise ApiError(422, "invalid_row", "each row must be an object")
        for k in raw:
            if k not in ("id", "template", "items"):
                raise ApiError(422, "unknown_row_field", f"unknown row field: {k!r}")
        for k in ("id", "template", "items"):
            if k not in raw:
                raise ApiError(422, "missing_field", f"row requires {k}")
        rid = raw["id"]
        if not isinstance(rid, str) or not ROW_ID.fullmatch(rid):
            raise ApiError(422, "invalid_row_id", "row id must match ^[a-z0-9][a-z0-9._-]{0,47}$")
        if rid in seen:
            raise ApiError(422, "duplicate_row_id", f"duplicate row id {rid!r}")
        seen.add(rid)
        tplid = raw["template"]
        tpl = catalog.templates.get(tplid) if isinstance(tplid, str) else None
        if tpl is None:
            raise ApiError(422, "unknown_template", "template is not declared by the catalog")
        items_raw = raw["items"]
        if not isinstance(items_raw, list):
            raise ApiError(422, "invalid_items", "row items must be an array")
        if len(items_raw) > MAX_ITEMS_PER_ROW:
            raise ApiError(422, "item_limit", f"at most {MAX_ITEMS_PER_ROW} items per row")
        if tpl["kind"] == "fixed":
            items = _items_fixed(catalog, tpl, items_raw, rid)
        else:
            items = _items_flex(catalog, tpl, items_raw, rid)
        out.append({"id": rid, "template": tplid, "items": items})
    return out


def normalize_tiles(raw_tiles):
    if not isinstance(raw_tiles, list):
        raise ApiError(422, "invalid_tiles", "tiles must be an array")
    if len(raw_tiles) > MAX_TILES_PER_PROVIDER:
        raise ApiError(422, "tile_limit", f"at most {MAX_TILES_PER_PROVIDER} tiles per provider")
    out = []
    seen = set()
    for raw in raw_tiles:
        if not isinstance(raw, dict):
            raise ApiError(422, "invalid_tile", "each tile must be an object")
        for k in raw:
            if k not in _ALLOWED_TILE_FIELDS:
                raise ApiError(422, "unknown_tile_field", f"unknown tile field: {k!r}")
        for k in ("id", "kind", "glyph", "title"):
            if k not in raw:
                raise ApiError(422, "missing_field", f"tile requires {k}")
        tid = raw["id"]
        if not isinstance(tid, str) or not TILE_ID.fullmatch(tid):
            raise ApiError(422, "invalid_tile_id", "tile id must match ^[a-z0-9][a-z0-9._-]{0,47}$")
        if tid in seen:
            raise ApiError(422, "duplicate_tile_id", f"duplicate tile id {tid!r}")
        seen.add(tid)
        kind = raw["kind"]
        if not isinstance(kind, str) or kind not in TILE_KINDS:
            raise ApiError(422, "unsupported_tile_kind", "tile kind must be action, toggle or toggle-split")
        glyph = validate_glyph(raw["glyph"])
        title = raw["title"]
        if not isinstance(title, str) or not text_ok(title, 1, 32, 128):
            raise ApiError(422, "invalid_title", "tile title must be 1..32 characters / 128 bytes")
        tile = {"id": tid, "kind": kind, "glyph": glyph, "title": title}
        if kind == "action":
            if "active" in raw:
                raise ApiError(422, "invalid_active", "action tiles do not take active")
        else:
            if "active" not in raw:
                raise ApiError(422, "missing_field", f"{kind} tile requires active")
            if not isinstance(raw["active"], bool):
                raise ApiError(422, "invalid_bool", "active must be boolean")
            tile["state"] = {"active": raw["active"]}
        out.append(tile)
    return out


def find_item(row, slot):
    for item in row["items"]:
        if item["slot"] == slot:
            return item
    return None


def slider_bounds(item):
    props = item["props"]
    return to_milli(props["min"], "min"), to_milli(props["max"], "max"), to_milli(props["step"], "step")


def validate_state_patches(rows_state, tiles_state, rows_patch, tiles_patch):
    """Validate every field of a state request without mutating anything.

    Returns planned tuples (domain, id, slot, field, new_value) in request order.
    """
    planned = []
    for rid, slotmap in (rows_patch or {}).items():
        row = rows_state.get(rid) if isinstance(rid, str) else None
        if row is None:
            raise ApiError(404, "row_not_found", "unknown row id in patch")
        if not isinstance(slotmap, dict) or not slotmap:
            raise ApiError(422, "invalid_patch", "each row patch must be a non-empty object")
        for slot, fields in slotmap.items():
            item = find_item(row, slot) if isinstance(slot, str) else None
            if item is None:
                raise ApiError(404, "slot_not_found", "unknown slot in row patch")
            if not isinstance(fields, dict) or not fields:
                raise ApiError(422, "invalid_patch", "each slot patch must be a non-empty object")
            kernel = item["kernel"]
            allowed = KERNEL_PATCH_FIELDS[kernel]
            for field, val in fields.items():
                if field not in allowed:
                    raise ApiError(422, "unknown_patch_field", f"field {field!r} is not patchable for {kernel}")
                if kernel == "slider":
                    if field == "value":
                        mn, mx, st = slider_bounds(item)
                        q = quantize_value(to_milli(val, "value"), mn, mx, st)
                        planned.append(("rows", rid, slot, field, milli_out(q)))
                    else:  # enabled
                        if not isinstance(val, bool):
                            raise ApiError(422, "invalid_bool", "enabled must be boolean")
                        planned.append(("rows", rid, slot, field, val))
                elif kernel == "text.detail":
                    if not isinstance(val, str) or not text_ok(val, 0, 64, 256):
                        raise ApiError(422, "invalid_text", "text must be a string of at most 64 characters / 256 bytes")
                    planned.append(("rows", rid, slot, field, val))
                elif kernel == "button.icon":
                    if not isinstance(val, bool):
                        raise ApiError(422, "invalid_bool", "enabled must be boolean")
                    planned.append(("rows", rid, slot, field, val))
    for tid, fields in (tiles_patch or {}).items():
        tile = tiles_state.get(tid) if isinstance(tid, str) else None
        if tile is None:
            raise ApiError(404, "tile_not_found", "unknown tile id in patch")
        if not isinstance(fields, dict) or not fields:
            raise ApiError(422, "invalid_patch", "each tile patch must be a non-empty object")
        for field, val in fields.items():
            if tile["kind"] not in TOGGLE_KINDS or field != "active":
                raise ApiError(422, "unknown_patch_field", "only active on toggle tiles is patchable")
            if not isinstance(val, bool):
                raise ApiError(422, "invalid_bool", "active must be boolean")
            planned.append(("tiles", tid, None, field, val))
    return planned


def count_slider_slots(rows):
    return sum(1 for row in rows for item in row["items"] if item["kernel"] == "slider")


def count_row_discrete_slots(rows):
    return sum(1 for row in rows for item in row["items"] if item["kernel"] == "button.icon")


def count_tile_discrete_slots(tiles):
    n = 0
    for tile in tiles:
        n += 2 if tile["kind"] == "toggle-split" else 1
    return n
