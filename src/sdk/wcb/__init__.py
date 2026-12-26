"""WinControlDeck Python SDK (stdlib only)."""
from .client import Hub, Provider
from .errors import HubError, DiscoveryError
from .models import Slider, Event

__all__ = ["Hub", "Provider", "Slider", "Event", "HubError", "DiscoveryError"]
__version__ = "0.1.0"
