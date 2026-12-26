"""Strict validation and fixed-point (milli) conversion."""
from decimal import Decimal, InvalidOperation, ROUND_HALF_UP
import math
import re
from .constants import ApiError, MAX_WIDGETS_PER_PROVIDER, PROVIDER_RE, WIDGET_RE

PROVIDER_ID = re.compile(PROVIDER_RE)
WIDGET_ID = re.compile(WIDGET_RE)
MILLI = Decimal(1000)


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
        if 0xD800 <= o <= 0xDFFF:  # Python str may carry lone surrogates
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


def format_milli(m, unit=""):
    m = int(m)
    sign = "-" if m < 0 else ""
    a = abs(m)
    whole, frac = divmod(a, 1000)
    if frac:
        ftxt = f"{frac:03d}".rstrip("0")
        s = f"{sign}{whole}.{ftxt}"
    else:
        s = f"{sign}{whole}"
    if unit == "%":
        return s + unit
    return s + (" " + unit if unit else "")


def quantize_value(m, min_m, max_m, step_m):
    m = max(min_m, min(max_m, m))
    n = (m - min_m) // step_m
    # integer step grid, floor((x-min)/step + .5)
    twice = (m - min_m) // step_m
    rem = (m - min_m) - twice * step_m
    if rem * 2 >= step_m:
        twice += 1
    q = min_m + twice * step_m
    return max(min_m, min(max_m, q))


def validate_widget(w, index):
    if not isinstance(w, dict):
        raise ApiError(422, "invalid_widget", f"widget {index} must be object")
    allowed = {"id", "type", "label", "glyph", "min", "max", "step", "value", "unit", "detail", "enabled", "visible"}
    unknown = set(w) - allowed
    if unknown:
        raise ApiError(422, "unknown_widget_field", f"unknown fields: {sorted(unknown)}")
    wid = w.get("id")
    if not isinstance(wid, str) or not WIDGET_ID.match(wid):
        raise ApiError(422, "invalid_widget_id", "bad widget id")
    if w.get("type") != "slider":
        raise ApiError(422, "unsupported_widget_type", "v1 supports only slider")
    label = w.get("label", wid)
    if not isinstance(label, str) or not text_ok(label, 1, 32, 128):
        raise ApiError(422, "invalid_label", "label 1..32 chars")
    glyph = w.get("glyph", "\uE713")
    if glyph is None:
        glyph = "\uE713"
    if not isinstance(glyph, str) or len(glyph) != 1 or not text_ok(glyph, 1, 1, 8) or ord(glyph) < 0x20:
        raise ApiError(422, "invalid_glyph", "glyph must be one non-control character")
    unit = w.get("unit", "")
    if unit is None:
        unit = ""
    if not isinstance(unit, str) or not text_ok(unit, 0, 8, 24):
        raise ApiError(422, "invalid_unit", "bad unit")
    for f in ("min", "max", "step", "value"):
        if f not in w:
            raise ApiError(422, "missing_field", f"slider requires {f}")
    min_m = to_milli(w["min"], "min")
    max_m = to_milli(w["max"], "max")
    step_m = to_milli(w["step"], "step")
    if max_m <= min_m:
        raise ApiError(422, "invalid_range", "max must exceed min")
    if step_m <= 0 or step_m > max_m - min_m:
        raise ApiError(422, "invalid_step", "bad step")
    if (max_m - min_m) % step_m != 0:
        raise ApiError(422, "range_not_step_aligned", "max-min must be a multiple of step")
    val_m = quantize_value(to_milli(w["value"], "value"), min_m, max_m, step_m)
    enabled = w.get("enabled", True)
    visible = w.get("visible", True)
    if not isinstance(enabled, bool) or not isinstance(visible, bool):
        raise ApiError(422, "invalid_bool", "enabled/visible must be bool")
    if "detail" in w and w["detail"] is not None:
        detail = w["detail"]
        if not isinstance(detail, str) or not text_ok(detail, 0, 64, 256):
            raise ApiError(422, "invalid_detail", "detail must be <=64 chars")
        detail_mode = "custom"
    else:
        detail = None
        detail_mode = "auto"
    detail_resolved = detail if detail_mode == "custom" else format_milli(val_m, unit)
    return {
        "id": wid, "type": "slider", "label": label, "glyph": glyph, "unit": unit,
        "detail_mode": detail_mode, "detail": detail_resolved, "detail_auto": detail_mode == "auto",
        "enabled": enabled, "visible": visible, "order_index": index,
        "min_m": min_m, "max_m": max_m, "step_m": step_m, "value_m": val_m,
    }


def normalize_manifest(slots, total_other):
    if not isinstance(slots, dict):
        raise ApiError(422, "invalid_slots", "slots must be object")
    for slot in slots:
        if slot != "quick.sliders":
            raise ApiError(422, "unsupported_slot", f"unsupported slot {slot}")
    arr = slots.get("quick.sliders", [])
    if arr is None:
        arr = []
    if not isinstance(arr, list):
        raise ApiError(422, "invalid_slots", "slot value must be array")
    if len(arr) > MAX_WIDGETS_PER_PROVIDER:
        raise ApiError(422, "widget_limit", "too many widgets for provider")
    if total_other + len(arr) > 64:
        raise ApiError(422, "widget_limit", "too many widgets total")
    out = []
    seen = set()
    for i, w in enumerate(arr):
        n = validate_widget(w, i)
        if n["id"] in seen:
            raise ApiError(422, "duplicate_widget_id", "duplicate widget id")
        seen.add(n["id"])
        out.append(n)
    return out


def validate_patch(p, fields, now):
    """Validate one widget's update fields in-place. Returns normalized field dict."""
    if not isinstance(fields, dict) or not fields:
        raise ApiError(422, "invalid_patch", "update must be non-empty object")
    unknown = set(fields) - {"value", "detail", "enabled", "visible"}
    if unknown:
        raise ApiError(422, "unknown_patch_field", f"unknown fields: {sorted(unknown)}")
    out = {}
    if "value" in fields:
        m = to_milli(fields["value"], "value")
        out["value_m"] = quantize_value(m, p["min_m"], p["max_m"], p["step_m"])
    if "detail" in fields:
        d = fields["detail"]
        if d is None:
            out["detail_mode"] = "auto"
            out["detail"] = None
        else:
            if not isinstance(d, str) or not text_ok(d, 0, 64, 256):
                raise ApiError(422, "invalid_detail", "detail must be <=64 chars")
            out["detail_mode"] = "custom"
            out["detail"] = d
    for k in ("enabled", "visible"):
        if k in fields:
            if not isinstance(fields[k], bool):
                raise ApiError(422, "invalid_bool", f"{k} must be bool")
            out[k] = fields[k]
    return out
