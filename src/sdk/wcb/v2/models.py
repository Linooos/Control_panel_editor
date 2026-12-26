"""Typed, wire-shaped models for the WinControlDeck v2 SDK.

The SDK deliberately exposes only the catalog's declared primitive presets.
Callers choose rows/tiles and fill their typed business properties; layout,
style and catalog editing are outside this surface.
"""
from __future__ import annotations

import math
from dataclasses import dataclass, replace
from typing import Any, Optional, Union


def _text(value: Any, name: str, *, allow_empty: bool = True) -> str:
    if not isinstance(value, str):
        raise TypeError(f"{name} must be a string")
    if not allow_empty and not value:
        raise ValueError(f"{name} must not be empty")
    return value


def _number(value: Any, name: str) -> Union[int, float]:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise TypeError(f"{name} must be a finite number")
    if isinstance(value, float) and not math.isfinite(value):
        raise ValueError(f"{name} must be a finite number")
    return value


def _slot(value: Any) -> str:
    return _text(value, "slot", allow_empty=False)


@dataclass(frozen=True)
class Icon:
    """A lead icon rendered by the catalog's ``icon.lead`` kernel."""

    slot: str
    glyph: str

    def __post_init__(self) -> None:
        _slot(self.slot)
        _text(self.glyph, "glyph", allow_empty=False)

    def to_dict(self) -> dict[str, Any]:
        return {
            "slot": self.slot,
            "primitive": "icon.lead",
            "props": {"glyph": self.glyph},
        }


@dataclass(frozen=True)
class Slider:
    """A slider using the catalog's ``slider.main`` primitive.

    ``length`` is emitted at the item level (not inside ``props``), as the v2
    wire assigns it to the slider kernel.
    """

    slot: str
    label: str
    min: Union[int, float]
    max: Union[int, float]
    step: Union[int, float]
    value: Union[int, float]
    unit: str = ""
    length: Union[str, int] = "fill"

    def __post_init__(self) -> None:
        _slot(self.slot)
        _text(self.label, "label", allow_empty=False)
        lo = _number(self.min, "min")
        hi = _number(self.max, "max")
        step = _number(self.step, "step")
        value = _number(self.value, "value")
        if not lo < hi:
            raise ValueError("min must be less than max")
        if not step > 0:
            raise ValueError("step must be greater than zero")
        _text(self.unit, "unit")
        if isinstance(self.length, bool):
            raise TypeError("length must be 'fill' or a positive integer")
        if isinstance(self.length, str):
            if self.length != "fill":
                raise ValueError("length must be 'fill' or a positive integer")
        elif isinstance(self.length, int):
            if self.length <= 0:
                raise ValueError("length must be 'fill' or a positive integer")
        else:
            raise TypeError("length must be 'fill' or a positive integer")

    def to_dict(self) -> dict[str, Any]:
        return {
            "slot": self.slot,
            "primitive": "slider.main",
            "props": {
                "label": self.label,
                "min": self.min,
                "max": self.max,
                "step": self.step,
                "value": self.value,
                "unit": self.unit,
            },
            # The v2 wire carries length at the item level for the slider kernel.
            "length": self.length,
        }


@dataclass(frozen=True)
class Button:
    """An icon button using the catalog's ``button.icon`` primitive.

    ``Button.to_dict`` emits only the manifest props (``glyph``, ``label``).
    The initial ``enabled`` state is not a manifest prop on the v2 wire:
    ``Provider.publish`` applies ``enabled=False`` in one follow-up state patch.
    """

    slot: str
    glyph: str
    label: str = ""
    enabled: bool = True

    def __post_init__(self) -> None:
        _slot(self.slot)
        _text(self.glyph, "glyph", allow_empty=False)
        _text(self.label, "label")
        if not isinstance(self.enabled, bool):
            raise TypeError("enabled must be a bool")

    def to_dict(self) -> dict[str, Any]:
        return {
            "slot": self.slot,
            "primitive": "button.icon",
            "props": {
                "glyph": self.glyph,
                "label": self.label,
            },
        }


@dataclass(frozen=True)
class Text:
    """A read-only detail value using the catalog's ``text.detail`` primitive."""

    slot: str
    text: str

    def __post_init__(self) -> None:
        _slot(self.slot)
        _text(self.text, "text")

    def to_dict(self) -> dict[str, Any]:
        return {
            "slot": self.slot,
            "primitive": "text.detail",
            "props": {"text": self.text},
        }


Primitive = Union[Icon, Slider, Button, Text]
_PRIMITIVES = (Icon, Slider, Button, Text)


def _clone_with_slot(primitive: Primitive) -> Primitive:
    """Return a copy for the fixed template using its canonical slot."""
    if isinstance(primitive, Icon):
        return replace(primitive, slot="lead")
    if isinstance(primitive, Slider):
        return replace(primitive, slot="main")
    if isinstance(primitive, Text):
        return replace(primitive, slot="detail")
    raise TypeError("unsupported fixed-row primitive")


@dataclass(frozen=True)
class Row:
    """A bottom row: a catalog template plus an ordered list of primitives."""

    id: str
    template: str = "inline-slider"
    items: tuple[Primitive, ...] = ()

    def __post_init__(self) -> None:
        _text(self.id, "row id", allow_empty=False)
        _text(self.template, "template", allow_empty=False)
        if not isinstance(self.items, (list, tuple)):
            raise TypeError("items must be a sequence of primitives")
        items = tuple(self.items)
        if not items:
            raise ValueError("row items must not be empty")
        seen: set[str] = set()
        for item in items:
            if not isinstance(item, _PRIMITIVES):
                raise TypeError("row items must be Icon, Slider, Button or Text")
            if item.slot in seen:
                raise ValueError(f"duplicate row slot: {item.slot}")
            seen.add(item.slot)
        object.__setattr__(self, "items", items)

    @classmethod
    def fixed(
        cls,
        id: str,
        slider: Slider,
        icon: Optional[Icon] = None,
        detail: Optional[Text] = None,
    ) -> "Row":
        """Build an ``inline-slider`` row with canonical lead/main/detail slots.

        The convenient constructor assigns those fixed slots itself, so the
        slot names originally carried by the supplied primitives are replaced
        in copies and the caller's model objects are not mutated.
        """
        if not isinstance(slider, Slider):
            raise TypeError("slider must be a Slider")
        if icon is not None and not isinstance(icon, Icon):
            raise TypeError("icon must be an Icon or None")
        if detail is not None and not isinstance(detail, Text):
            raise TypeError("detail must be a Text or None")
        items: list[Primitive] = []
        if icon is not None:
            items.append(_clone_with_slot(icon))
        items.append(_clone_with_slot(slider))
        if detail is not None:
            items.append(_clone_with_slot(detail))
        return cls(id, "inline-slider", tuple(items))

    @classmethod
    def flex(cls, id: str, items: tuple[Primitive, ...] | list[Primitive]) -> "Row":
        """Build a ``flex-left`` row; order is preserved and catalog limits apply."""
        return cls(id, "flex-left", tuple(items))

    def to_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "template": self.template,
            "items": [item.to_dict() for item in self.items],
        }


_TILE_KINDS = ("action", "toggle", "toggle-split")


@dataclass(frozen=True)
class Tile:
    """A pinned top tile using one of the fixed native kinds."""

    id: str
    kind: str
    glyph: str
    title: str
    active: Optional[bool] = None

    def __post_init__(self) -> None:
        _text(self.id, "tile id", allow_empty=False)
        _text(self.kind, "kind", allow_empty=False)
        _text(self.glyph, "glyph", allow_empty=False)
        _text(self.title, "title", allow_empty=False)
        if self.kind not in _TILE_KINDS:
            raise ValueError("kind must be 'action', 'toggle' or 'toggle-split'")
        if self.kind == "action":
            if self.active is not None:
                raise ValueError("action tiles do not take active")
        elif not isinstance(self.active, bool):
            raise TypeError("toggle tiles require a bool active value")

    def to_dict(self) -> dict[str, Any]:
        d: dict[str, Any] = {
            "id": self.id,
            "kind": self.kind,
            "glyph": self.glyph,
            "title": self.title,
        }
        if self.kind != "action":
            d["active"] = self.active
        return d
