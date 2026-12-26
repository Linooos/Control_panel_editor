"""Strict, one-shot catalog loader for deckhub v2.

The catalog is a readable JSON document that can only narrow the compile-time
kernel capability table.  It is read once per process.  Identity is the SHA-256
of the exact raw file bytes (lower-case hex); no canonical JSON is involved.
"""
from __future__ import annotations

from dataclasses import dataclass
from decimal import Decimal
import hashlib
import json
import os
import re
from types import MappingProxyType
from typing import Any, Mapping

from .constants import (
    CATALOG_VERSION_RE, FIXED_KIND, FLEX_KIND, KERNEL_FLEX_MAX_BUTTONS,
    KERNEL_FLEX_MAX_ITEMS, KERNEL_FLEX_MAX_SLIDER, KERNEL_FLEX_MIN_ITEMS,
    KERNEL_NAMES, MAX_CATALOG_BYTES, MAX_CATALOG_DEPTH, MAX_CATALOG_PRIMITIVES,
    MAX_CATALOG_TEMPLATES, MAX_ITEMS_PER_ROW, PRESET_ID_RE, SCHEMA_VERSION,
    SLIDER_LENGTH_ABS_MAX, SLIDER_LENGTH_ABS_MIN, SLIDER_LENGTH_KERNEL_DEFAULT,
    SLOT_RE, TEMPLATE_ID_RE,
)

_PRESET_ID = re.compile(PRESET_ID_RE)
_TEMPLATE_ID = re.compile(TEMPLATE_ID_RE)
_SLOT = re.compile(SLOT_RE)
_CATALOG_VERSION = re.compile(CATALOG_VERSION_RE)
_SIMPLE_KEY = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
_MAX_FLEX_ALLOWED = 128


class CatalogError(Exception):
    """Structured catalog rejection: stable code, JSON path, optional line."""

    def __init__(self, code, path="$", message="", line=None, catalog_hash=None):
        super().__init__(message or code)
        self.code = code
        self.path = path
        self.message = message or code
        self.line = line
        self.catalog_hash = catalog_hash

    def to_dict(self):
        d = {"code": self.code, "path": self.path, "message": self.message}
        if self.line is not None:
            d["line"] = self.line
        return d


@dataclass(frozen=True)
class CatalogSnapshot:
    """Immutable validated catalog snapshot (deep-frozen mappings/tuples)."""

    schema_version: int
    catalog_version: str
    catalog_hash: str
    primitives: Any
    templates: Any

    @property
    def identity(self):
        return {
            "schemaVersion": self.schema_version,
            "catalogVersion": self.catalog_version,
            "catalogHash": self.catalog_hash,
        }

    def document(self, include_hash=True):
        """Return a fresh plain-JSON document (read-only catalog view)."""
        d = {"schemaVersion": self.schema_version, "catalogVersion": self.catalog_version}
        if include_hash:
            d["catalogHash"] = self.catalog_hash
        d["primitives"] = _thaw(self.primitives)
        d["templates"] = _thaw(self.templates)
        return d


class _DuplicateKey(Exception):
    pass


def _pairs_hook(pairs):
    out = {}
    for k, v in pairs:
        if k in out:
            raise _DuplicateKey()
        out[k] = v
    return out


def _reject_constant(_name):
    raise ValueError("non-finite JSON constant")


def _freeze(v):
    if isinstance(v, Mapping):
        return MappingProxyType({k: _freeze(x) for k, x in v.items()})
    if isinstance(v, (list, tuple)):
        return tuple(_freeze(x) for x in v)
    return v


def _thaw(v):
    if isinstance(v, Mapping):
        return {k: _thaw(x) for k, x in v.items()}
    if isinstance(v, (list, tuple)):
        return [_thaw(x) for x in v]
    return v


def _jp(base, key):
    if isinstance(key, str) and _SIMPLE_KEY.match(key):
        return base + "." + key
    return base + "[" + ascii(key) + "]"


def _fail(code, path, message, catalog_hash=None, line=None):
    raise CatalogError(code, path, message, line=line, catalog_hash=catalog_hash)


def _depth_exceeded(root, max_depth):
    stack = [(root, 0)]
    while stack:
        v, d = stack.pop()
        if isinstance(v, dict):
            nd = d + 1
            if nd > max_depth:
                return True
            for x in v.values():
                stack.append((x, nd))
        elif isinstance(v, list):
            nd = d + 1
            if nd > max_depth:
                return True
            for x in v:
                stack.append((x, nd))
    return False


def _parse_raw(raw, catalog_hash):
    if len(raw) > MAX_CATALOG_BYTES:
        _fail("catalog_too_large", "$", f"catalog exceeds {MAX_CATALOG_BYTES} bytes")
    if raw.startswith(b"\xef\xbb\xbf"):
        _fail("catalog_bom", "$", "UTF-8 BOM is not allowed", catalog_hash)
    try:
        text = raw.decode("utf-8", "strict")
    except UnicodeDecodeError as e:
        _fail("catalog_invalid_utf8", "$", f"invalid UTF-8 at byte {e.start}", catalog_hash)
    try:
        doc = json.loads(
            text, object_pairs_hook=_pairs_hook, parse_float=Decimal,
            parse_constant=_reject_constant,
        )
    except _DuplicateKey:
        _fail("catalog_duplicate_key", "$", "duplicate object key", catalog_hash)
    except RecursionError:
        _fail("catalog_depth_exceeded", "$", f"nesting exceeds {MAX_CATALOG_DEPTH}", catalog_hash)
    except json.JSONDecodeError as e:
        _fail("catalog_invalid_json", "$", "invalid JSON", catalog_hash, line=e.lineno)
    except (ValueError, TypeError):
        _fail("catalog_invalid_json", "$", "invalid JSON", catalog_hash)
    if _depth_exceeded(doc, MAX_CATALOG_DEPTH):
        _fail("catalog_depth_exceeded", "$", f"nesting exceeds {MAX_CATALOG_DEPTH}", catalog_hash)
    return doc


def _unknown_and_missing(obj, allowed, required, path, ch):
    for k in obj:
        if k not in allowed:
            _fail("catalog_unknown_field", _jp(path, k), "unknown field", ch)
    for k in required:
        if k not in obj:
            _fail("catalog_missing_field", _jp(path, k), "missing required field", ch)


def _validate_length_cfg(cfg, path, ch):
    """Validate an explicit slider primitive ``length`` block (closed, all keys)."""
    if not isinstance(cfg, dict):
        _fail("catalog_invalid_type", path, "length must be an object", ch)
    allowed = {"default", "min", "max", "allowFixed"}
    for k in cfg:
        if k not in allowed:
            _fail("catalog_unknown_field", _jp(path, k), "unknown field", ch)
    for k in ("default", "min", "max", "allowFixed"):
        if k not in cfg:
            _fail("catalog_missing_field", _jp(path, k), "missing required field", ch)
    default = cfg["default"]
    if isinstance(default, str):
        if default != "fill":
            _fail("catalog_invalid_length", _jp(path, "default"), "default must be 'fill' or an integer", ch)
    elif type(default) is int:
        pass
    else:
        _fail("catalog_invalid_type", _jp(path, "default"), "default must be 'fill' or an integer", ch)
    for k in ("min", "max"):
        if type(cfg[k]) is not int:
            _fail("catalog_invalid_type", _jp(path, k), f"{k} must be an integer", ch)
    if type(cfg["allowFixed"]) is not bool:
        _fail("catalog_invalid_type", _jp(path, "allowFixed"), "allowFixed must be boolean", ch)
    mn, mx, af = cfg["min"], cfg["max"], cfg["allowFixed"]
    if mn < SLIDER_LENGTH_ABS_MIN or mx > SLIDER_LENGTH_ABS_MAX or mn > mx:
        _fail("catalog_invalid_length", path, f"slider length must satisfy {SLIDER_LENGTH_ABS_MIN} <= min <= max <= {SLIDER_LENGTH_ABS_MAX}", ch)
    if type(default) is int:
        if not af or not (mn <= default <= mx):
            _fail("catalog_invalid_length", _jp(path, "default"), "fixed default requires allowFixed and must lie within [min,max]", ch)
    return {"default": default, "min": mn, "max": mx, "allowFixed": af}


def _validate_primitives(prims, ch):
    path = "$.primitives"
    if not isinstance(prims, dict):
        _fail("catalog_invalid_type", path, "primitives must be an object", ch)
    if len(prims) > MAX_CATALOG_PRIMITIVES:
        _fail("catalog_limit_exceeded", path, f"at most {MAX_CATALOG_PRIMITIVES} primitives", ch)
    out = {}
    for key, desc in prims.items():
        if not isinstance(key, str) or not _PRESET_ID.fullmatch(key):
            _fail("catalog_invalid_id", path, "invalid primitive preset id", ch)
        p = _jp(path, key)
        if not isinstance(desc, dict):
            _fail("catalog_invalid_type", p, "primitive preset must be an object", ch)
        for k in desc:
            if k not in ("kernel", "length"):
                _fail("catalog_unknown_field", _jp(p, k), "unknown field", ch)
        if "kernel" not in desc:
            _fail("catalog_missing_field", _jp(p, "kernel"), "missing required field", ch)
        kernel = desc["kernel"]
        if not isinstance(kernel, str):
            _fail("catalog_invalid_type", _jp(p, "kernel"), "kernel must be a string", ch)
        if kernel not in KERNEL_NAMES:
            _fail("catalog_unknown_kernel", _jp(p, "kernel"), "unknown kernel", ch)
        if kernel == "slider":
            if "length" in desc:
                length = _validate_length_cfg(desc["length"], _jp(p, "length"), ch)
            else:
                length = dict(SLIDER_LENGTH_KERNEL_DEFAULT)
            out[key] = {"kernel": "slider", "length": length}
        else:
            if "length" in desc:
                _fail("catalog_invalid_length", _jp(p, "length"), "this kernel does not support length", ch)
            out[key] = {"kernel": kernel}
    return out


def _validate_fixed(desc, path, prims, ch):
    allowed = {"kind", "row"}
    for k in desc:
        if k not in allowed:
            _fail("catalog_unknown_field", _jp(path, k), "unknown field", ch)
    if "row" not in desc:
        _fail("catalog_missing_field", _jp(path, "row"), "missing required field", ch)
    row = desc["row"]
    rp = _jp(path, "row")
    if not isinstance(row, list):
        _fail("catalog_invalid_type", rp, "row must be an array", ch)
    if len(row) == 0:
        _fail("catalog_invalid_limits", rp, "a fixed template row must not be empty", ch)
    if len(row) > MAX_ITEMS_PER_ROW:
        _fail("catalog_limit_exceeded", rp, f"a row has at most {MAX_ITEMS_PER_ROW} slots", ch)
    seen = set()
    out = []
    for i, slot in enumerate(row):
        sp = f"{rp}[{i}]"
        if not isinstance(slot, dict):
            _fail("catalog_invalid_type", sp, "slot must be an object", ch)
        _unknown_and_missing(slot, {"slot", "primitive", "required", "length"}, ("slot", "primitive", "required"), sp, ch)
        name = slot["slot"]
        if not isinstance(name, str):
            _fail("catalog_invalid_type", _jp(sp, "slot"), "slot must be a string", ch)
        if not _SLOT.fullmatch(name):
            _fail("catalog_invalid_id", _jp(sp, "slot"), "invalid slot name", ch)
        if name in seen:
            _fail("catalog_duplicate_entry", _jp(sp, "slot"), "duplicate slot in fixed template", ch)
        seen.add(name)
        prim = slot["primitive"]
        if not isinstance(prim, str):
            _fail("catalog_invalid_type", _jp(sp, "primitive"), "primitive must be a string", ch)
        if prim not in prims:
            _fail("catalog_unknown_primitive", _jp(sp, "primitive"), "unknown primitive preset", ch)
        if type(slot["required"]) is not bool:
            _fail("catalog_invalid_type", _jp(sp, "required"), "required must be boolean", ch)
        entry = {"slot": name, "primitive": prim, "required": slot["required"]}
        if "length" in slot:
            preset = prims[prim]
            lp = _jp(sp, "length")
            if preset["kernel"] != "slider":
                _fail("catalog_invalid_length", lp, "only slider slots may pin a length", ch)
            lv = slot["length"]
            cfg = preset["length"]
            if isinstance(lv, str):
                if lv != "fill":
                    _fail("catalog_invalid_length", lp, "length must be 'fill' or an integer", ch)
            elif type(lv) is int:
                if not cfg["allowFixed"] or not (cfg["min"] <= lv <= cfg["max"]):
                    _fail("catalog_invalid_length", lp, "fixed length is not allowed by this preset", ch)
            else:
                _fail("catalog_invalid_length", lp, "length must be 'fill' or an integer", ch)
            entry["length"] = lv
        out.append(entry)
    return {"kind": FIXED_KIND, "row": out}


def _validate_flex(desc, path, prims, ch):
    allowed = {"kind", "allowed", "limits"}
    for k in desc:
        if k not in allowed:
            _fail("catalog_unknown_field", _jp(path, k), "unknown field", ch)
    for k in ("allowed", "limits"):
        if k not in desc:
            _fail("catalog_missing_field", _jp(path, k), "missing required field", ch)
    arr = desc["allowed"]
    ap = _jp(path, "allowed")
    if not isinstance(arr, list):
        _fail("catalog_invalid_type", ap, "allowed must be an array", ch)
    if len(arr) == 0:
        _fail("catalog_invalid_limits", ap, "allowed must not be empty", ch)
    if len(arr) > _MAX_FLEX_ALLOWED:
        _fail("catalog_limit_exceeded", ap, f"allowed has at most {_MAX_FLEX_ALLOWED} entries", ch)
    seen = set()
    out_allowed = []
    for i, pid in enumerate(arr):
        ep = f"{ap}[{i}]"
        if not isinstance(pid, str):
            _fail("catalog_invalid_type", ep, "allowed entries must be primitive ids", ch)
        if pid not in prims:
            _fail("catalog_unknown_primitive", ep, "unknown primitive preset", ch)
        if pid in seen:
            _fail("catalog_duplicate_entry", ep, "duplicate allowed primitive", ch)
        seen.add(pid)
        out_allowed.append(pid)
    lim = desc["limits"]
    lp = _jp(path, "limits")
    if not isinstance(lim, dict):
        _fail("catalog_invalid_type", lp, "limits must be an object", ch)
    keys = ("minItems", "maxItems", "maxSlider", "maxButtons")
    for k in lim:
        if k not in keys:
            _fail("catalog_unknown_field", _jp(lp, k), "unknown field", ch)
    for k in keys:
        if k not in lim:
            _fail("catalog_missing_field", _jp(lp, k), "missing required field", ch)
    for k in keys:
        if type(lim[k]) is not int:
            _fail("catalog_invalid_type", _jp(lp, k), f"{k} must be an integer", ch)
    mn, mx, ms, mb = lim["minItems"], lim["maxItems"], lim["maxSlider"], lim["maxButtons"]
    bad = (
        mn < KERNEL_FLEX_MIN_ITEMS or mx > KERNEL_FLEX_MAX_ITEMS or mn > mx
        or ms < 0 or ms > KERNEL_FLEX_MAX_SLIDER or ms > mx
        or mb < 0 or mb > KERNEL_FLEX_MAX_BUTTONS or mb > mx
        or ms + mb > mx
    )
    if bad:
        _fail("catalog_invalid_limits", lp, "flex limits are outside kernel bounds or inconsistent", ch)
    if ms > 0 and not any(prims[p]["kernel"] == "slider" for p in out_allowed):
        _fail("catalog_invalid_limits", lp, "maxSlider > 0 requires an allowed slider preset", ch)
    if mb > 0 and not any(prims[p]["kernel"] == "button.icon" for p in out_allowed):
        _fail("catalog_invalid_limits", lp, "maxButtons > 0 requires an allowed button.icon preset", ch)
    return {
        "kind": FLEX_KIND, "allowed": out_allowed,
        "limits": {"minItems": mn, "maxItems": mx, "maxSlider": ms, "maxButtons": mb},
    }


def _validate_templates(tpls, prims, ch):
    path = "$.templates"
    if not isinstance(tpls, dict):
        _fail("catalog_invalid_type", path, "templates must be an object", ch)
    if len(tpls) > MAX_CATALOG_TEMPLATES:
        _fail("catalog_limit_exceeded", path, f"at most {MAX_CATALOG_TEMPLATES} templates", ch)
    out = {}
    for key, desc in tpls.items():
        if not isinstance(key, str) or not _TEMPLATE_ID.fullmatch(key):
            _fail("catalog_invalid_id", path, "invalid template id", ch)
        p = _jp(path, key)
        if not isinstance(desc, dict):
            _fail("catalog_invalid_type", p, "template must be an object", ch)
        if "kind" not in desc:
            _fail("catalog_missing_field", _jp(p, "kind"), "missing required field", ch)
        kind = desc["kind"]
        if not isinstance(kind, str):
            _fail("catalog_invalid_type", _jp(p, "kind"), "kind must be a string", ch)
        if kind == FIXED_KIND:
            out[key] = _validate_fixed(desc, p, prims, ch)
        elif kind == FLEX_KIND:
            out[key] = _validate_flex(desc, p, prims, ch)
        else:
            _fail("catalog_invalid_kind", _jp(p, "kind"), "unknown template kind", ch)
    return out


def _validate(doc, ch):
    if not isinstance(doc, dict):
        _fail("catalog_invalid_type", "$", "catalog root must be an object", ch)
    _unknown_and_missing(doc, {"schemaVersion", "catalogVersion", "primitives", "templates"},
                         ("schemaVersion", "catalogVersion", "primitives", "templates"), "$", ch)
    sv = doc["schemaVersion"]
    if type(sv) is not int:
        _fail("catalog_invalid_type", "$.schemaVersion", "schemaVersion must be an integer", ch)
    if sv != SCHEMA_VERSION:
        _fail("catalog_invalid_schema_version", "$.schemaVersion", "schemaVersion must be 2", ch)
    cv = doc["catalogVersion"]
    if not isinstance(cv, str):
        _fail("catalog_invalid_type", "$.catalogVersion", "catalogVersion must be a string", ch)
    if not _CATALOG_VERSION.fullmatch(cv):
        _fail("catalog_invalid_version", "$.catalogVersion", "invalid catalogVersion label", ch)
    prims = _validate_primitives(doc["primitives"], ch)
    tpls = _validate_templates(doc["templates"], prims, ch)
    return {"schemaVersion": SCHEMA_VERSION, "catalogVersion": cv, "primitives": prims, "templates": tpls}


def _snapshot(normalized, ch):
    return CatalogSnapshot(
        schema_version=normalized["schemaVersion"], catalog_version=normalized["catalogVersion"],
        catalog_hash=ch, primitives=_freeze(normalized["primitives"]), templates=_freeze(normalized["templates"]),
    )


def load_catalog_bytes(raw):
    """Parse/validate raw catalog bytes (helper for tests and tooling)."""
    raw = bytes(raw)
    ch = hashlib.sha256(raw).hexdigest()
    doc = _parse_raw(raw, ch)
    return _snapshot(_validate(doc, ch), ch)


def load_catalog(path):
    """Read *path* once, hash the raw bytes, then strictly validate."""
    try:
        fpath = os.fspath(path)
    except TypeError:
        raise CatalogError("catalog_unreadable", "$", "catalog path is invalid") from None
    try:
        with open(fpath, "rb") as f:
            raw = f.read(MAX_CATALOG_BYTES + 1)
    except FileNotFoundError:
        raise CatalogError("catalog_missing", "$", "catalog file does not exist") from None
    except (OSError, ValueError):
        raise CatalogError("catalog_unreadable", "$", "catalog file could not be read") from None
    if len(raw) > MAX_CATALOG_BYTES:
        raise CatalogError("catalog_too_large", "$", f"catalog exceeds {MAX_CATALOG_BYTES} bytes")
    return load_catalog_bytes(raw)


def default_catalog_path():
    pf = os.environ.get("ProgramFiles") or os.environ.get("PROGRAMFILES") or r"C:\Program Files"
    return os.path.join(pf, "WinControlBar", "renderer", "catalog.json")
