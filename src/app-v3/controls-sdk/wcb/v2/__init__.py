"""WinControlDeck v2 Provider SDK (stdlib only)."""
from .client import Event, Hub, Provider
from .errors import DiscoveryError, HubError
from .models import Button, Icon, Row, Slider, Text, Tile

__all__ = [
    "Hub",
    "Provider",
    "Row",
    "Slider",
    "Icon",
    "Button",
    "Text",
    "Tile",
    "Event",
    "HubError",
    "DiscoveryError",
]
__version__ = "2.0.0"
