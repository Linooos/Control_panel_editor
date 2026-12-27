"""WinControlDeck v4 Provider SDK (stdlib only).

Typical workflow::

    import wcb.v4 as v4

    hub = v4.Hub.discover("/path/to/hub.json")       # or v4.Hub(url, token)
    provider = hub.provider("demo", title="Demo", order=10)
    provider.register()
    provider.publish_group(...)

    for envelope in provider.drain():
        event = envelope["event"]
        # handle event["type"] in change/commit/toggle/click/more, then:
        provider.patch_item(group_id, item)

The SDK is synchronous and has no background threads. ``Provider.poll_events``
returns Hub envelopes ``{"seq", "provider", "ts", "event"}``. Error classes and
helpers are documented in this package's README.md.
"""
from .client import Hub, Provider, connect, default_hub_file, discover
from .errors import (
    ConflictError,
    DiscoveryError,
    InvalidResponseError,
    ProviderError,
    QueueFullError,
    RateLimitError,
    RevisionConflictError,
    TransportError,
)
from .helpers import (
    button_item,
    group,
    icon_item,
    slider_item,
    spacer_item,
    state_button_item,
    text_item,
)

__all__ = [
    "Hub",
    "Provider",
    "connect",
    "discover",
    "default_hub_file",
    "ProviderError",
    "DiscoveryError",
    "TransportError",
    "InvalidResponseError",
    "ConflictError",
    "RevisionConflictError",
    "RateLimitError",
    "QueueFullError",
    "slider_item",
    "state_button_item",
    "button_item",
    "text_item",
    "icon_item",
    "spacer_item",
    "group",
]
__version__ = "4.0.0"
