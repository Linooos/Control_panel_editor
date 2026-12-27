"""Strict JSON helpers for v4 responses and request encoding."""
from __future__ import annotations

import json
import math
from typing import Any


class StrictJSONError(ValueError):
    """A strict JSON rejection with a stable code and JSON path."""

    def __init__(self, code: str, message: str = "", path: str = "$") -> None:
        self.code = code
        self.message = message or code
        self.path = path
        super().__init__(f"{self.code} at {self.path}: {self.message}")


def _pairs(pairs: list[tuple[str, Any]]) -> dict[str, Any]:
    out: dict[str, Any] = {}
    for key, value in pairs:
        if key in out:
            raise StrictJSONError("duplicate_key", f"duplicate key {key!r}")
        out[key] = value
    return out


def _bad_constant(token: str) -> Any:
    raise StrictJSONError("non_finite_number", f"non-finite constant {token!r}")


def _check_value(value: Any, depth: int, max_depth: int, path: str) -> None:
    if depth > max_depth:
        raise StrictJSONError("too_deep", f"JSON depth exceeds {max_depth}", path)
    if isinstance(value, float):
        if not math.isfinite(value):
            raise StrictJSONError("non_finite_number", "number is not finite", path)
    elif isinstance(value, dict):
        for key, child in value.items():
            _check_value(child, depth + 1, max_depth, f"{path}.{key}")
    elif isinstance(value, list):
        for idx, child in enumerate(value):
            _check_value(child, depth + 1, max_depth, f"{path}[{idx}]")


def decode_json(raw: bytes, *, max_bytes: int, max_depth: int = 16) -> Any:
    """Decode UTF-8 JSON, rejecting duplicates, non-finite numbers and excess depth."""
    if len(raw) > max_bytes:
        raise StrictJSONError("frame_too_large", f"JSON exceeds {max_bytes} bytes")
    try:
        text = raw.decode("utf-8", "strict")
    except UnicodeDecodeError as exc:
        raise StrictJSONError("invalid_json", f"invalid UTF-8: {exc}") from None
    try:
        value = json.loads(
            text,
            object_pairs_hook=_pairs,
            parse_constant=_bad_constant,
        )
    except StrictJSONError:
        raise
    except (json.JSONDecodeError, ValueError, RecursionError) as exc:
        raise StrictJSONError("invalid_json", str(exc)) from None
    _check_value(value, 0, max_depth, "$")
    return value


def encode_json(value: Any) -> bytes:
    """Encode compact UTF-8 JSON without NaN/Infinity."""
    try:
        text = json.dumps(
            value,
            ensure_ascii=False,
            separators=(",", ":"),
            allow_nan=False,
        )
    except (TypeError, ValueError, RecursionError) as exc:
        raise ValueError(f"request is not strict JSON: {exc}") from None
    return text.encode("utf-8")
