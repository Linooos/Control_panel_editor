"""Control Model v4 closed-set validator (stdlib only).

This is the P2 reference implementation of docs/spec/control-model-v4.md.
It is deliberately separate from the frozen legacy v2 path and performs only
pure schema/resource checks: no code execution, I/O, network or mutation.
"""
from __future__ import annotations

import json
import math
import re
from typing import Any, Iterable

SCHEMA_VERSION = 4
MAX_FRAME_BYTES = 256 * 1024
MAX_CATALOG_BYTES = 128 * 1024
MAX_DEPTH = 16
MAX_GROUPS_PER_PROVIDER = 16
MAX_GROUPS_TOTAL = 64
MAX_ITEMS_PER_GROUP = 5
MAX_PRIMITIVES = 128
MAX_TEMPLATES = 64
MAX_SLOTS_PER_TEMPLATE = 5
MAX_ABS_NUMBER = 1_000_000_000.0

ID_RE = re.compile(r"^[a-z][a-z0-9_.-]{0,47}\Z", re.ASCII)
SLOT_RE = re.compile(r"^[a-z][a-z0-9_]{0,15}\Z", re.ASCII)
OP_RE = re.compile(r"^[A-Za-z0-9:_.-]{1,64}\Z", re.ASCII)
ERROR_CODE_RE = re.compile(r"^[a-z][a-z0-9_.-]{0,31}\Z", re.ASCII)

# The compiled renderer icon table deliberately contains only a small PUA set.
ALLOWED_GLYPHS = frozenset({
    "\ue713", "\ue777", "\ue768", "\ue7e8", "\ue945", "\ue9ca",
    "\ue8d8", "\ueb50", "\uece4", "\ue70f", "\ue721", "\ue735",
})

PRIMITIVES = {
    "v4.button": "button",
    "v4.state_button": "state_button",
    "v4.split_state_button": "split_state_button",
    "v4.icon": "icon",
    "v4.text": "text",
    "v4.slider": "slider",
    "v4.slider_trailing_button": "slider_trailing_button",
    "v4.spacer": "spacer",
}

TEMPLATES = {
    "v4.slider_row": {
        "main": (("v4.slider",), True),
        "lead": (("v4.icon",), False),
        "trail": (("v4.slider_trailing_button",), False),
        "value": (("v4.text",), False),
        "spacer": (("v4.spacer",), False),
    },
    "v4.slider_with_state": {
        "main": (("v4.slider",), True),
        "state": (("v4.state_button",), True),
        "lead": (("v4.icon",), False),
        "value": (("v4.text",), False),
        "spacer": (("v4.spacer",), False),
    },
    "v4.action_tile": {
        "action": (("v4.button", "v4.state_button"), True),
        "badge": (("v4.icon",), False),
        "label": (("v4.text",), False),
        "spacer": (("v4.spacer",), False),
    },
    "v4.split_tile": {
        "action": (("v4.split_state_button",), True),
        "badge": (("v4.icon",), False),
        "label": (("v4.text",), False),
        "spacer": (("v4.spacer",), False),
    },
    "v4.info_row": {
        "lead": (("v4.icon",), True),
        "text": (("v4.text",), True),
        "action": (("v4.button",), False),
        "spacer": (("v4.spacer",), False),
    },
}

STATUS = {"ok", "busy", "warning", "error", "offline"}
VARIANT = {"standard", "accent", "subtle", "danger"}
SIZE = {"small", "medium", "large"}
TONE = {"default", "secondary", "accent", "success", "warning", "danger"}
TYPOGRAPHY = {"title", "body", "caption", "value"}
MODE = {"click", "toggle"}
EVENT_TYPES = {"click", "toggle", "more", "change", "commit"}

COMMON_INTERACTIVE = {"visible", "enabled", "automationName", "status", "statusText", "errorCode"}
BUTTON_FIELDS = COMMON_INTERACTIVE | {"variant", "glyph", "label"}
STATE_FIELDS = BUTTON_FIELDS | {"checked", "busy"}
SPLIT_FIELDS = BUTTON_FIELDS | {"checked", "busy", "moreGlyph", "moreEnabled"}
PROPS_BY_KIND = {
    "v4.button": BUTTON_FIELDS,
    "v4.state_button": STATE_FIELDS,
    "v4.split_state_button": SPLIT_FIELDS,
    "v4.icon": {"visible", "glyph", "size", "tone", "automationName"},
    "v4.text": {"visible", "text", "typography", "tone", "maxLines", "automationName"},
    "v4.slider": COMMON_INTERACTIVE | {"busy", "min", "max", "step", "value", "unit", "showValue"},
    "v4.slider_trailing_button": COMMON_INTERACTIVE | {"mode", "checked", "glyph"},
    "v4.spacer": {"visible", "width", "grow"},
}

_BIDI = {"\u061c", "\u200e", "\u200f", *(chr(x) for x in range(0x202A, 0x202F)), *(chr(x) for x in range(0x2066, 0x206A))}


class ControlV4Error(ValueError):
    def __init__(self, code: str, path: str = "$", detail: str = ""):
        self.code = code
        self.path = path
        self.detail = detail
        super().__init__(f"{code} at {path}" + (f": {detail}" if detail else ""))


def _fail(code: str, path: str, detail: str = "") -> None:
    raise ControlV4Error(code, path, detail)


def _pairs(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    out: dict[str, Any] = {}
    for k, v in pairs:
        if k in out:
            _fail("duplicate_key", "$." + k)
        out[k] = v
    return out


def _bad_constant(token: str) -> None:
    _fail("non_finite_number", "$", token)


def _depth(value: Any, depth: int = 0) -> int:
    if depth > MAX_DEPTH:
        _fail("too_deep", "$")
    if isinstance(value, dict):
        return max([depth] + [_depth(v, depth + 1) for v in value.values()])
    if isinstance(value, list):
        return max([depth] + [_depth(v, depth + 1) for v in value])
    return depth


def parse_json(raw: bytes, *, catalog: bool = False) -> Any:
    """Strict UTF-8 JSON: bounded bytes/depth, no NaN/Infinity, no duplicate keys."""
    limit = MAX_CATALOG_BYTES if catalog else MAX_FRAME_BYTES
    if len(raw) > limit:
        _fail("frame_too_large", "$")
    try:
        text = raw.decode("utf-8", "strict")
    except UnicodeDecodeError:
        _fail("invalid_json", "$", "utf8")
    try:
        doc = json.loads(text, object_pairs_hook=_pairs, parse_constant=_bad_constant)
    except ControlV4Error:
        raise
    except (json.JSONDecodeError, ValueError):
        _fail("invalid_json", "$")
    _depth(doc)
    return doc


def _obj(value: Any, path: str, required: Iterable[str], allowed: Iterable[str]) -> dict[str, Any]:
    if not isinstance(value, dict):
        _fail("invalid_type", path)
    required = set(required)
    allowed = set(allowed)
    for key in required:
        if key not in value:
            _fail("missing_field", path + "." + key)
    for key in value:
        if key not in allowed:
            _fail("unknown_field", path + "." + key)
    return value


def _bool(value: Any, path: str) -> bool:
    if type(value) is not bool:
        _fail("invalid_type", path)
    return value


def _int(value: Any, path: str, lo: int, hi: int) -> int:
    if type(value) is not int or value < lo or value > hi:
        _fail("invalid_number", path)
    return value


def _number(value: Any, path: str) -> float:
    if type(value) not in (int, float):
        _fail("invalid_number", path)
    if abs(value) > MAX_ABS_NUMBER:
        _fail("invalid_number", path)
    try:
        out = float(value)
    except OverflowError:
        _fail("invalid_number", path)
    if not math.isfinite(out):
        _fail("invalid_number", path)
    return out


def _text(value: Any, path: str, limit: int, *, allow_lf: bool = False, empty: bool = True) -> str:
    if not isinstance(value, str):
        _fail("invalid_type", path)
    if not empty and not value:
        _fail("invalid_text", path)
    if len(value) > limit:
        _fail("text_too_long", path)
    for ch in value:
        cp = ord(ch)
        if 0xD800 <= cp <= 0xDFFF:
            _fail("invalid_text", path)
        if ch in _BIDI:
            _fail("invalid_text", path)
        if cp < 0x20:
            if allow_lf and ch == "\n":
                continue
            _fail("invalid_text", path)
        if 0x7F <= cp <= 0x9F or cp in (0x2028, 0x2029):
            _fail("invalid_text", path)
    return value


def _glyph(value: Any, path: str) -> str:
    if not isinstance(value, str) or value not in ALLOWED_GLYPHS:
        _fail("invalid_glyph", path)
    return value


def _enum(value: Any, path: str, allowed: set[str]) -> str:
    if not isinstance(value, str):
        _fail("invalid_type", path)
    if value not in allowed:
        _fail("invalid_enum", path)
    return value


def validate_catalog(doc: Any) -> dict[str, Any]:
    _depth(doc)
    _obj(doc, "$", ("schemaVersion", "catalogVersion", "primitives", "templates"),
         ("schemaVersion", "catalogVersion", "primitives", "templates"))
    if type(doc["schemaVersion"]) is not int or doc["schemaVersion"] != 4:
        _fail("invalid_version", "$.schemaVersion")
    _text(doc["catalogVersion"], "$.catalogVersion", 64, empty=False)
    prim = doc["primitives"]
    templates = doc["templates"]
    if not isinstance(prim, dict) or not 1 <= len(prim) <= MAX_PRIMITIVES:
        _fail("invalid_catalog", "$.primitives")
    if not isinstance(templates, dict) or not 1 <= len(templates) <= MAX_TEMPLATES:
        _fail("invalid_catalog", "$.templates")
    for pid, body in prim.items():
        path = "$.primitives." + str(pid)
        if pid not in PRIMITIVES:
            _fail("unknown_primitive", path)
        _obj(body, path, ("kernel",), ("kernel",))
        if not isinstance(body["kernel"], str) or body["kernel"] != PRIMITIVES[pid]:
            _fail("invalid_kind", path + ".kernel")
    for tid, body in templates.items():
        path = "$.templates." + str(tid)
        if tid not in TEMPLATES:
            _fail("unknown_template", path)
        _obj(body, path, ("slots",), ("slots",))
        slots = body["slots"]
        if not isinstance(slots, list) or len(slots) > MAX_SLOTS_PER_TEMPLATE:
            _fail("invalid_catalog", path + ".slots")
        seen: set[str] = set()
        expected = TEMPLATES[tid]
        for idx, entry in enumerate(slots):
            sp = f"{path}.slots[{idx}]"
            _obj(entry, sp, ("slot", "primitive", "required"), ("slot", "primitive", "required"))
            slot = entry["slot"]
            if not isinstance(slot, str) or slot not in expected:
                _fail("unknown_slot", sp + ".slot")
            if slot in seen:
                _fail("duplicate_slot", sp + ".slot")
            seen.add(slot)
            req = _bool(entry["required"], sp + ".required")
            allowed_kinds, compiled_required = expected[slot]
            if req != compiled_required:
                _fail("invalid_catalog", sp + ".required")
            allowed_list = entry["primitive"]
            if not isinstance(allowed_list, list) or not allowed_list:
                _fail("invalid_catalog", sp + ".primitive")
            for j, pid in enumerate(allowed_list):
                if pid not in allowed_kinds:
                    _fail("unknown_primitive", f"{sp}.primitive[{j}]")
        for slot, (_, required) in expected.items():
            if required and slot not in seen:
                _fail("missing_slot", path + ".slots." + slot)
    return doc


def parse_catalog(raw: bytes) -> dict[str, Any]:
    return validate_catalog(parse_json(raw, catalog=True))


def _validate_props(kind: str, props: Any, path: str) -> None:
    if not isinstance(props, dict):
        _fail("invalid_type", path)
    allowed = PROPS_BY_KIND[kind]
    for key in props:
        if key not in allowed:
            _fail("unknown_field", path + "." + str(key))

    # Common interactive fields.
    if "visible" in props:
        _bool(props["visible"], path + ".visible")
    if "enabled" in props:
        _bool(props["enabled"], path + ".enabled")
    if "busy" in props:
        _bool(props["busy"], path + ".busy")
    if "automationName" in props:
        _text(props["automationName"], path + ".automationName", 128)
    if "status" in props:
        _enum(props["status"], path + ".status", STATUS)
    if "statusText" in props:
        _text(props["statusText"], path + ".statusText", 32)
    if "errorCode" in props:
        if not isinstance(props["errorCode"], str) or not ERROR_CODE_RE.fullmatch(props["errorCode"]):
            _fail("invalid_text", path + ".errorCode")
    if "variant" in props:
        _enum(props["variant"], path + ".variant", VARIANT)

    if kind in ("v4.button", "v4.state_button", "v4.split_state_button"):
        if "glyph" in props:
            _glyph(props["glyph"], path + ".glyph")
        if "label" in props:
            _text(props["label"], path + ".label", 128, empty=False)
        if "glyph" not in props and "label" not in props:
            _fail("missing_field", path + ".label")
        if "checked" in props:
            _bool(props["checked"], path + ".checked")
        if kind == "v4.split_state_button":
            if "moreGlyph" in props:
                _glyph(props["moreGlyph"], path + ".moreGlyph")
            if "moreEnabled" in props:
                _bool(props["moreEnabled"], path + ".moreEnabled")

    elif kind == "v4.icon":
        if "glyph" not in props:
            _fail("missing_field", path + ".glyph")
        _glyph(props["glyph"], path + ".glyph")
        if "size" in props:
            _enum(props["size"], path + ".size", SIZE)
        if "tone" in props:
            _enum(props["tone"], path + ".tone", TONE)

    elif kind == "v4.text":
        if "text" not in props:
            _fail("missing_field", path + ".text")
        _text(props["text"], path + ".text", 512, allow_lf=True)
        if "typography" in props:
            _enum(props["typography"], path + ".typography", TYPOGRAPHY)
        if "tone" in props:
            _enum(props["tone"], path + ".tone", TONE)
        if "maxLines" in props:
            _int(props["maxLines"], path + ".maxLines", 1, 3)

    elif kind == "v4.slider":
        for key in ("min", "max", "step", "value"):
            if key not in props:
                _fail("missing_field", f"{path}.{key}")
        mn = _number(props["min"], path + ".min")
        mx = _number(props["max"], path + ".max")
        step = _number(props["step"], path + ".step")
        value = _number(props["value"], path + ".value")
        if not (mn < mx) or step <= 0:
            _fail("value_out_of_range", path)
        if not (mn <= value <= mx):
            _fail("value_out_of_range", path + ".value")
        ratio = (value - mn) / step
        if not math.isfinite(ratio) or abs(ratio - round(ratio)) > 1e-9:
            _fail("not_quantized", path + ".value")
        if "unit" in props:
            _text(props["unit"], path + ".unit", 32)
        if "showValue" in props:
            _bool(props["showValue"], path + ".showValue")

    elif kind == "v4.slider_trailing_button":
        if "mode" not in props:
            _fail("missing_field", path + ".mode")
        mode = _enum(props["mode"], path + ".mode", MODE)
        if "glyph" not in props:
            _fail("missing_field", path + ".glyph")
        _glyph(props["glyph"], path + ".glyph")
        if mode == "toggle":
            if "checked" not in props:
                _fail("missing_field", path + ".checked")
            _bool(props["checked"], path + ".checked")
        elif "checked" in props:
            _fail("unknown_field", path + ".checked")

    elif kind == "v4.spacer":
        width = 0.0
        if "width" in props:
            width = _number(props["width"], path + ".width")
            if not (0.0 <= width <= 480.0):
                _fail("value_out_of_range", path + ".width")
        grow = False
        if "grow" in props:
            grow = _bool(props["grow"], path + ".grow")
        if not (width > 0.0 or grow):
            _fail("invalid_spacer", path)


def validate_item(item: Any, template_id: str, path: str = "$.items") -> dict[str, Any]:
    _obj(item, path, ("id", "slot", "kind", "stateRev", "props"),
         ("id", "slot", "kind", "stateRev", "ackOpId", "props"))
    if not isinstance(item["id"], str) or not ID_RE.fullmatch(item["id"]):
        _fail("invalid_id", path + ".id")
    if not isinstance(item["slot"], str) or not SLOT_RE.fullmatch(item["slot"]):
        _fail("invalid_slot", path + ".slot")
    if not isinstance(item["kind"], str) or item["kind"] not in PRIMITIVES:
        _fail("invalid_kind", path + ".kind")
    rev = item["stateRev"]
    if type(rev) is not int or rev < 0 or rev > (1 << 63) - 1:
        _fail("invalid_number", path + ".stateRev")
    if "ackOpId" in item:
        ack = item["ackOpId"]
        if not isinstance(ack, str) or not OP_RE.fullmatch(ack):
            _fail("invalid_text", path + ".ackOpId")
    _validate_props(item["kind"], item["props"], path + ".props")
    if template_id not in TEMPLATES:
        _fail("unknown_template", "$.template")
    slot_spec = TEMPLATES[template_id].get(item["slot"])
    if slot_spec is None:
        _fail("unknown_slot", path + ".slot")
    if item["kind"] not in slot_spec[0]:
        _fail("invalid_kind", path + ".kind")
    return item


def validate_group(doc: Any) -> dict[str, Any]:
    _depth(doc)
    _obj(doc, "$", ("id", "title", "template", "items"), ("id", "title", "template", "items"))
    if not isinstance(doc["id"], str) or not ID_RE.fullmatch(doc["id"]):
        _fail("invalid_id", "$.id")
    _text(doc["title"], "$.title", 64, empty=False)
    template_id = doc["template"]
    if not isinstance(template_id, str) or template_id not in TEMPLATES:
        _fail("unknown_template", "$.template")
    items = doc["items"]
    if not isinstance(items, list) or not 1 <= len(items) <= MAX_ITEMS_PER_GROUP:
        _fail("too_many_items", "$.items")
    seen_ids: set[str] = set()
    seen_slots: set[str] = set()
    for idx, item in enumerate(items):
        p = f"$.items[{idx}]"
        validate_item(item, template_id, p)
        if item["id"] in seen_ids:
            _fail("duplicate_id", p + ".id")
        if item["slot"] in seen_slots:
            _fail("duplicate_slot", p + ".slot")
        seen_ids.add(item["id"])
        seen_slots.add(item["slot"])
    for slot, (_, required) in TEMPLATES[template_id].items():
        if required and slot not in seen_slots:
            _fail("missing_slot", "$.items." + slot)
    return doc


def parse_group(raw: bytes) -> dict[str, Any]:
    return validate_group(parse_json(raw))


def validate_groups(groups: list[Any]) -> list[Any]:
    if not isinstance(groups, list) or len(groups) > MAX_GROUPS_TOTAL:
        _fail("too_many_groups", "$.groups")
    ids: set[str] = set()
    for idx, group in enumerate(groups):
        validate_group(group)
        if group["id"] in ids:
            _fail("duplicate_id", f"$.groups[{idx}].id")
        ids.add(group["id"])
    return groups


def validate_event(ev: Any) -> dict[str, Any]:
    if not isinstance(ev, dict):
        _fail("invalid_type", "$")
    base = {"schemaVersion", "type", "groupId", "itemId", "opId"}
    if ev.get("type") == "change":
        allowed = (base - {"opId"}) | {"value", "gestureId"}
        required = ("schemaVersion", "type", "groupId", "itemId", "value", "gestureId")
    elif ev.get("type") == "commit":
        allowed = base | {"value", "gestureId"}
        required = tuple(allowed)
    elif ev.get("type") == "toggle":
        allowed = base | {"value"}
        required = tuple(allowed)
    elif ev.get("type") in ("click", "more"):
        allowed = base
        required = tuple(base)
    else:
        _fail("invalid_enum", "$.type")
    _obj(ev, "$", required, allowed)
    if type(ev["schemaVersion"]) is not int or ev["schemaVersion"] != 4:
        _fail("invalid_version", "$.schemaVersion")
    for key in ("groupId", "itemId"):
        if not isinstance(ev[key], str) or not ID_RE.fullmatch(ev[key]):
            _fail("invalid_id", "$." + key)
    if "opId" in ev and (not isinstance(ev["opId"], str) or not OP_RE.fullmatch(ev["opId"])):
        _fail("invalid_text", "$.opId")
    if "gestureId" in ev and (not isinstance(ev["gestureId"], str) or not OP_RE.fullmatch(ev["gestureId"])):
        _fail("invalid_text", "$.gestureId")
    if ev["type"] == "toggle":
        _bool(ev["value"], "$.value")
    elif ev["type"] in ("change", "commit"):
        _number(ev["value"], "$.value")
    return ev
