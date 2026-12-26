"""Exceptions raised by the WinControlDeck v2 SDK."""
from __future__ import annotations

from typing import Any, Optional


class HubError(Exception):
    """A structured error returned by the v2 Hub or its transport."""

    def __init__(
        self,
        status: int,
        code: str,
        message: str = "",
        extras: Optional[dict[str, Any]] = None,
    ) -> None:
        self.status = int(status)
        self.code = str(code)
        self.message = str(message)
        self.extras = dict(extras or {})
        super().__init__(f"{self.status} {self.code}: {self.message}")

    @property
    def current_state_rev(self) -> Optional[int]:
        value = self.extras.get("currentStateRev")
        if isinstance(value, int) and not isinstance(value, bool):
            return value
        return None

    @property
    def current_layout_revision(self) -> Optional[int]:
        value = self.extras.get("currentLayoutRevision")
        if isinstance(value, int) and not isinstance(value, bool):
            return value
        return None

    @property
    def retry_after_ms(self) -> Optional[float]:
        value = self.extras.get("retryAfterMs")
        if isinstance(value, (int, float)) and not isinstance(value, bool):
            return float(value)
        return None


class DiscoveryError(HubError):
    """The v2 discovery file or health handshake was not usable."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(0, code, message)
