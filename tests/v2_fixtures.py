"""Fixtures and small builders shared by the deckhub2 host tests.

The base catalog is the DRAFT-2 shape from docs/PLAN-v2.md section 1.  All
builders return fresh plain dicts that tests may freely mutate.
"""
from __future__ import annotations

import copy
import hashlib
import json
import os

GLYPH_ICON = "\ue9ca"
GLYPH_BOLT = "\ue945"
GLYPH_POWER = "\ue7e8"
GLYPH_SYNC = "\ue72c"
GLYPH_SPLIT = "\ue7f4"
GLYPH_BUTTON = "\ue768"
GLYPH_RESET = "\ue777"

BASE_CATALOG = {
    "schemaVersion": 2,
    "catalogVersion": "2026.12.26.2",
    "primitives": {
        "icon.lead": {"kernel": "icon"},
        "slider.main": {
            "kernel": "slider",
            "length": {"default": "fill", "min": 96, "max": 480, "allowFixed": True},
        },
        "text.detail": {"kernel": "text.detail"},
        "button.icon": {"kernel": "button.icon"},
    },
    "templates": {
        "inline-slider": {
            "kind": "fixed",
            "row": [
                {"slot": "lead", "primitive": "icon.lead", "required": False},
                {"slot": "main", "primitive": "slider.main", "required": True, "length": "fill"},
                {"slot": "detail", "primitive": "text.detail", "required": False},
            ],
        },
        "flex-left": {
            "kind": "flex",
            "allowed": ["icon.lead", "slider.main", "button.icon", "text.detail"],
            "limits": {"minItems": 1, "maxItems": 4, "maxSlider": 1, "maxButtons": 2},
        },
    },
}

_OMIT = object()


def base_catalog():
    return copy.deepcopy(BASE_CATALOG)


def catalog_bytes(doc=None, *, indent=None):
    if doc is None:
        doc = BASE_CATALOG
    if indent is None:
        text = json.dumps(doc, ensure_ascii=True, separators=(",", ":"))
    else:
        text = json.dumps(doc, ensure_ascii=True, indent=indent)
    return text.encode("utf-8")


def write_catalog(directory, doc=None, *, name="catalog.json", raw=None, indent=None):
    os.makedirs(directory, exist_ok=True)
    if raw is None:
        raw = catalog_bytes(doc, indent=indent)
    path = os.path.join(directory, name)
    with open(path, "wb") as f:
        f.write(raw)
    return path, hashlib.sha256(raw).hexdigest()


# ----------------------------------------------------------------------- rows
def icon(glyph=GLYPH_ICON, slot="lead", primitive="icon.lead"):
    return {"slot": slot, "primitive": primitive, "props": {"glyph": glyph}}


def slider(min=20, max=100, step=5, value=40, label="Fan", unit="%", *,
           slot="main", primitive="slider.main", length=_OMIT):
    props = {"min": min, "max": max, "step": step, "value": value}
    if label is not _OMIT:
        props["label"] = label
    if unit is not _OMIT:
        props["unit"] = unit
    d = {"slot": slot, "primitive": primitive, "props": props}
    if length is not _OMIT:
        d["length"] = length
    return d


def detail(text="40%", *, slot="detail", primitive="text.detail"):
    return {"slot": slot, "primitive": primitive, "props": {"text": text}}


def button(slot="boost", glyph=GLYPH_BUTTON, label="Boost", *, primitive="button.icon"):
    return {"slot": slot, "primitive": primitive, "props": {"glyph": glyph, "label": label}}


def fixed_row(id="fan", items=None, template="inline-slider"):
    if items is None:
        items = [icon(), slider(), detail()]
    return {"id": id, "template": template, "items": items}


def flex_row(id="ctl", items=None, template="flex-left"):
    if items is None:
        items = [icon(), slider(), button()]
    return {"id": id, "template": template, "items": items}


# ----------------------------------------------------------------------- tiles
def tile(id="power", kind="toggle", glyph=GLYPH_POWER, title="Power", active=None):
    d = {"id": id, "kind": kind, "glyph": glyph, "title": title}
    if kind == "action":
        if active is not None:
            d["active"] = active
    else:
        d["active"] = False if active is None else active
    return d


def manifest(rows, tiles=None, title="Demo Provider", order=10):
    d = {"title": title, "order": order, "rows": rows}
    if tiles is not None:
        d["tiles"] = tiles
    return d


def demo_rows():
    """Two fixed slider rows, one flex row with two buttons, two detail texts."""
    return [
        fixed_row("fan", [
            icon(GLYPH_ICON, "lead"),
            slider(min=20, max=100, step=5, value=40, label="Fan", unit="%", slot="main"),
            detail("40%", slot="detail"),
        ]),
        fixed_row("pump", [
            icon(GLYPH_BOLT, "lead"),
            slider(min=0, max=10, step=1, value=5, label="Pump", unit="x", slot="main"),
        ]),
        flex_row("ctl", [
            icon(GLYPH_ICON, "kind"),
            slider(min=0, max=10, step=1, value=5, label="Level", unit="", slot="level", length=140),
            button("boost", GLYPH_BUTTON, "Boost"),
            button("reset", GLYPH_RESET, "Reset"),
        ]),
        flex_row("readout", [
            icon(GLYPH_ICON, "lead"),
            detail("idle", slot="status"),
            button("ack", GLYPH_BUTTON, "Ack"),
        ]),
    ]


def demo_tiles():
    return [
        tile("power", "toggle", GLYPH_POWER, "Power", active=False),
        tile("sync", "action", GLYPH_SYNC, "Sync"),
        tile("mode", "toggle-split", GLYPH_SPLIT, "Mode", active=False),
    ]
