"""Structured errors raised by the stdlib-only v4 Provider SDK."""
from __future__ import annotations

from typing import Any, Mapping, Optional


class ProviderError(Exception):
    """Base error for Hub responses and local transport failures.

    Attributes:
        status: HTTP status code, or ``0`` for discovery/transport errors.
        code: Stable machine-readable error code.
        path: JSON path reported by the Hub validator, when available.
        message: Human-readable explanation.
        extras: Additional structured fields from the Hub error object.
        payload: Parsed response body, when one was available.
    """

    def __init__(
        self,
        status: int,
        code: str,
        message: str = "",
        *,
        path: Optional[str] = None,
        extras: Optional[Mapping[str, Any]] = None,
        payload: Any = None,
        headers: Optional[Mapping[str, str]] = None,
    ) -> None:
        self.status = int(status)
        self.code = str(code)
        self.path = path if isinstance(path, str) and path else None
        self.message = str(message or code)
        self.extras: dict[str, Any] = dict(extras or {})
        self.payload = payload
        self.headers = {str(k).lower(): str(v) for k, v in (headers or {}).items()}
        text = f"{self.status} {self.code}: {self.message}"
        if self.path:
            text += f" at {self.path}"
        super().__init__(text)

    @property
    def result(self) -> Any:
        """The patch ``result`` field for a rejected stale patch, if present."""
        return self.extras.get("result")

    @property
    def current_state_rev(self) -> Optional[int]:
        """Authoritative revision reported by conflict errors, when known."""
        for key in ("currentStateRev", "stateRev"):
            value = self.extras.get(key)
            if type(value) is int:
                return value
        return None

    @property
    def limit(self) -> Optional[int]:
        """Queue/provider limit reported by the Hub, when present."""
        value = self.extras.get("limit")
        return value if type(value) is int else None

    @property
    def retry_after_ms(self) -> Optional[float]:
        """Retry delay in milliseconds, when the Hub supplied one."""
        value = self.extras.get("retryAfterMs")
        if isinstance(value, (int, float)) and not isinstance(value, bool):
            return float(value)
        seconds = self.extras.get("retryAfterSec")
        if isinstance(seconds, (int, float)) and not isinstance(seconds, bool):
            return float(seconds) * 1000.0
        return None

    def to_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "code": self.code,
            "path": self.path,
            "message": self.message,
            "extras": dict(self.extras),
        }


class DiscoveryError(ProviderError):
    """The hub.json discovery file was missing, invalid, or unusable."""

    def __init__(self, code: str, message: str = "") -> None:
        super().__init__(0, code, message)


class TransportError(ProviderError):
    """A loopback HTTP request failed before a valid response arrived."""

    def __init__(self, code: str, message: str = "") -> None:
        super().__init__(0, code, message)


class InvalidResponseError(ProviderError):
    """The Hub response was not a valid strict-JSON v4 response."""


class ConflictError(ProviderError):
    """An HTTP 409 response (offline, replay, superseded, ...)."""


class RevisionConflictError(ConflictError):
    """A stale or conflicting ``stateRev`` (409 stale/revision_conflict)."""


class RateLimitError(ProviderError):
    """An HTTP 429 response indicating temporary backpressure."""


class QueueFullError(RateLimitError):
    """HTTP 429 ``event_queue_full`` for a Provider event queue."""
