"""Typed widget models for wcb SDK."""
from dataclasses import dataclass
from typing import Optional


@dataclass
class Slider:
    id: str
    label: Optional[str] = None
    glyph: Optional[str] = "\ue9ca"
    min: float = 0
    max: float = 100
    step: float = 1
    value: float = 0
    unit: str = ""
    detail: Optional[str] = None
    enabled: bool = True
    visible: bool = True

    def to_dict(self):
        d = {
            "id": self.id, "type": "slider",
            "label": self.label if self.label is not None else self.id,
            "glyph": self.glyph, "min": self.min, "max": self.max,
            "step": self.step, "value": self.value, "unit": self.unit,
            "enabled": bool(self.enabled), "visible": bool(self.visible),
        }
        if self.detail is not None:
            d["detail"] = self.detail
        return d


@dataclass
class Event:
    seq: int
    provider: str
    widget: str
    type: str
    value: float
    ts: float = 0.0
