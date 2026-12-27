"""Stdlib-only Provider SDK for the Control Model v4 HTTP namespace."""
from __future__ import annotations

import os
import re
import urllib.parse
from collections.abc import Mapping
from typing import Any

from . import _json
from .errors import DiscoveryError, InvalidResponseError, ProviderError
from .transport import (
    DEFAULT_TIMEOUT,
    Transport,
    validate_timeout,
)

PROVIDER_ID_RE = re.compile(r"^[a-z0-9][a-z0-9._-]{0,47}\Z", re.ASCII)
GROUP_ID_RE = re.compile(r"^[a-z][a-z0-9_.-]{0,47}\Z", re.ASCII)
DISCOVERY_MAX_BYTES = 64 * 1024


def default_hub_file() -> str:
    """Return the default hub.json path, with v4/v2 env overrides."""
    for env_name in ("WCB_V4_HUB_FILE", "WCB_V2_HUB_FILE"):
        configured = os.environ.get(env_name)
        if configured:
            return configured
    base = os.environ.get("LOCALAPPDATA") or os.path.join(
        os.path.expanduser("~"), "AppData", "Local"
    )
    return os.path.join(base, "WinControlBarDeck", "v2", "hub.json")


def _require_provider_id(provider_id: Any) -> str:
    if not isinstance(provider_id, str) or not PROVIDER_ID_RE.fullmatch(provider_id):
        raise ValueError("provider_id must match ^[a-z0-9][a-z0-9._-]{0,47}$")
    return provider_id


def _require_group_id(group_id: Any) -> str:
    if not isinstance(group_id, str) or not GROUP_ID_RE.fullmatch(group_id):
        raise ValueError("group_id must match ^[a-z][a-z0-9_.-]{0,47}$")
    return group_id


def _document_payload(value: Any, name: str) -> bytes | Mapping[str, Any]:
    if isinstance(value, (bytes, bytearray)):
        return bytes(value)
    if isinstance(value, Mapping):
        return dict(value)
    raise TypeError(f"{name} must be a mapping or bytes")


class Hub:
    """Connection to one local Hub's v4 HTTP API.

    ``Hub(base_url, token)`` uses explicit parameters;
    ``Hub.discover(path)`` reads the Hub-written ``hub.json`` discovery file.
    The transport never uses proxies and never follows redirects.
    """

    def __init__(self, base_url: str, token: str, *, timeout: float = DEFAULT_TIMEOUT) -> None:
        self._transport = Transport(base_url, token, timeout=timeout)
        self.base_url = self._transport.base_url
        self.port = self._transport.port
        self.timeout = self._transport.timeout
        self.hub_instance_id: str | None = None

    def __repr__(self) -> str:
        return f"Hub(base_url={self.base_url!r})"

    @classmethod
    def discover(
        cls,
        path: str | os.PathLike[str] | None = None,
        *,
        timeout: float = DEFAULT_TIMEOUT,
        verify: bool = False,
    ) -> "Hub":
        """Load and validate ``hub.json``.

        With ``verify=True``, also perform ``GET /v4/catalog`` and require a
        live control-schema-4 Hub. Verification failures raise ``DiscoveryError``.
        """
        validate_timeout(timeout)
        file_path = os.fspath(path) if path is not None else default_hub_file()
        try:
            with open(file_path, "rb") as fh:
                raw = fh.read(DISCOVERY_MAX_BYTES + 1)
        except FileNotFoundError:
            raise DiscoveryError(
                "hub_not_found", f"hub discovery file not found: {file_path}"
            ) from None
        except OSError as exc:
            raise DiscoveryError(
                "invalid_discovery", f"cannot read hub discovery file: {exc}"
            ) from None
        if len(raw) > DISCOVERY_MAX_BYTES:
            raise DiscoveryError("invalid_discovery", "hub discovery file is too large")
        try:
            doc = _json.decode_json(
                raw, max_bytes=DISCOVERY_MAX_BYTES, max_depth=16
            )
        except _json.StrictJSONError as exc:
            raise DiscoveryError(
                "invalid_discovery", f"cannot parse hub discovery file: {exc.message}"
            ) from None
        if not isinstance(doc, dict):
            raise DiscoveryError("invalid_discovery", "discovery file must be a JSON object")
        api = doc.get("api")
        if type(api) is not int or api != 2:
            raise DiscoveryError("invalid_discovery", "discovery file api must be 2")
        url = doc.get("url")
        token = doc.get("token")
        hub_instance_id = doc.get("hubInstanceId")
        if not isinstance(url, str) or not url:
            raise DiscoveryError("invalid_discovery", "discovery url is invalid")
        if not isinstance(token, str) or not token:
            raise DiscoveryError("invalid_discovery", "discovery token is invalid")
        if not isinstance(hub_instance_id, str) or not hub_instance_id:
            raise DiscoveryError("invalid_discovery", "discovery hubInstanceId is invalid")
        try:
            hub = cls(url, token, timeout=timeout)
        except ValueError as exc:
            raise DiscoveryError("invalid_discovery", str(exc)) from None
        if "port" in doc:
            port = doc["port"]
            if type(port) is not int or port != hub.port:
                raise DiscoveryError(
                    "invalid_discovery", "discovery port does not match url"
                )
        hub.hub_instance_id = hub_instance_id
        if verify:
            try:
                catalog = hub.catalog()
            except ProviderError as exc:
                raise DiscoveryError(
                    "hub_unreachable", f"hub verification failed: {exc.code}"
                ) from None
            if catalog.get("schemaVersion") != 4:
                raise DiscoveryError(
                    "api_mismatch", "hub catalog schemaVersion must be 4"
                )
        return hub

    def request(
        self, method: str, path: str, body: Any = None
    ) -> dict[str, Any]:
        """Low-level authenticated v4 request returning a strict JSON object.

        ``path`` must be a local ``/v4/...`` path. This is also useful for
        diagnostic reads and for test fixtures that inject Renderer events.
        """
        return self._transport.request(method, path, body)

    def catalog(self) -> dict[str, Any]:
        return self.request("GET", "/v4/catalog")

    def snapshot(self, provider: str | None = None) -> dict[str, Any]:
        path = "/v4/snapshot"
        if provider is not None:
            provider_id = _require_provider_id(provider)
            path += "?" + urllib.parse.urlencode({"provider": provider_id})
        return self.request("GET", path)

    def provider(
        self,
        provider_id: str,
        title: str | None = None,
        order: int | None = None,
    ) -> "Provider":
        return Provider(self, provider_id, title=title, order=order)


class Provider:
    """One v4 Provider identity over a :class:`Hub` connection.

    The class is synchronous and has no background threads. The caller owns
    event handling and must increment each item's ``stateRev`` for every new
    authoritative patch. ``poll_events`` pulls and drains queued events;
    ``drain`` repeats polling until the queue is empty (bounded by max_rounds).
    """

    def __init__(
        self,
        hub: Hub,
        provider_id: str,
        title: str | None = None,
        order: int | None = None,
    ) -> None:
        if not isinstance(hub, Hub):
            raise TypeError("hub must be a wcb.v4.Hub")
        self.hub = hub
        self.id = _require_provider_id(provider_id)
        self.title = title
        self.order = order
        self.registered = False
        self.online_state: bool | None = None
        self.cursor: int | None = None
        self.last_result: Any = None

    def __repr__(self) -> str:
        return f"Provider(id={self.id!r}, hub={self.hub.base_url!r})"

    def _provider_path(self, action: str) -> str:
        return f"/v4/providers/{urllib.parse.quote(self.id, safe='')}/{action}"

    def register(self, title: str | None = None, order: int | None = None) -> dict[str, Any]:
        """Register (or update) this Provider; ``title``/``order`` override constructor defaults."""
        body: dict[str, Any] = {}
        send_title = self.title if title is None else title
        send_order = self.order if order is None else order
        if send_title is not None:
            body["title"] = send_title
        if send_order is not None:
            body["order"] = send_order
        result = self.hub.request("POST", self._provider_path("register"), body)
        self.title = result.get("title", send_title)
        self.order = result.get("order", send_order)
        self.online_state = result.get("online", self.online_state)
        self.registered = True
        self.last_result = result
        return result

    def publish_group(self, group: Mapping[str, Any] | bytes | bytearray) -> dict[str, Any]:
        """Create or replace one group; bytes are sent verbatim for strict Hub JSON parsing."""
        payload = _document_payload(group, "group")
        result = self.hub.request("POST", self._provider_path("publish"), payload)
        self.last_result = result
        return result

    def patch_item(
        self, group_id: str, item: Mapping[str, Any] | bytes | bytearray
    ) -> dict[str, Any]:
        """Apply one authoritative full item; raises ``RevisionConflictError`` on stale/conflict."""
        group = _require_group_id(group_id)
        payload = _document_payload(item, "item")
        path = self._provider_path(f"patch/{urllib.parse.quote(group, safe='')}")
        result = self.hub.request("POST", path, payload)
        self.last_result = result
        return result

    def poll_events(self, after: int | None = None) -> list[dict[str, Any]]:
        """Pull and drain queued events, optionally only those with ``seq > after``.

        Returns the Hub's event envelopes:
        ``{"seq", "provider", "ts", "event"}``. Updates ``self.cursor`` monotonically.
        """
        if after is not None and (type(after) is not int or after < 0):
            raise ValueError("after must be a non-negative integer or None")
        path = self._provider_path("events")
        if after is not None:
            path += "?" + urllib.parse.urlencode({"after": after})
        result = self.hub.request("GET", path)
        events = result.get("events")
        if not isinstance(events, list):
            raise InvalidResponseError(
                200,
                "invalid_response",
                "events response must contain a list",
                path="$.events",
                payload=result,
            )
        if "cursor" not in result:
            raise InvalidResponseError(
                200,
                "invalid_response",
                "events response must contain cursor",
                path="$.cursor",
                payload=result,
            )
        cursor = result.get("cursor")
        if cursor is not None and (type(cursor) is not int or cursor < 0):
            raise InvalidResponseError(
                200,
                "invalid_response",
                "events cursor must be a non-negative integer or null",
                path="$.cursor",
                payload=result,
            )
        for idx, envelope in enumerate(events):
            path_base = f"$.events[{idx}]"
            if not isinstance(envelope, dict):
                raise InvalidResponseError(
                    200, "invalid_response", "event envelope must be an object",
                    path=path_base, payload=result,
                )
            seq = envelope.get("seq")
            ts = envelope.get("ts")
            if type(seq) is not int or seq < 0:
                raise InvalidResponseError(
                    200, "invalid_response", "event envelope seq must be a non-negative integer",
                    path=path_base + ".seq", payload=result,
                )
            if not isinstance(envelope.get("provider"), str):
                raise InvalidResponseError(
                    200, "invalid_response", "event envelope provider must be a string",
                    path=path_base + ".provider", payload=result,
                )
            if isinstance(ts, bool) or not isinstance(ts, (int, float)):
                raise InvalidResponseError(
                    200, "invalid_response", "event envelope ts must be a number",
                    path=path_base + ".ts", payload=result,
                )
            if not isinstance(envelope.get("event"), dict):
                raise InvalidResponseError(
                    200, "invalid_response", "event envelope event must be an object",
                    path=path_base + ".event", payload=result,
                )
        if cursor is not None:
            self.cursor = cursor if self.cursor is None else max(self.cursor, cursor)
        return events

    def drain(self, *, max_rounds: int = 64) -> list[dict[str, Any]]:
        """Poll repeatedly until a poll returns no events; returns all envelopes."""
        if type(max_rounds) is not int or max_rounds < 1:
            raise ValueError("max_rounds must be a positive integer")
        collected: list[dict[str, Any]] = []
        seen: set[int] = set()
        for _ in range(max_rounds):
            batch = self.poll_events()
            if not batch:
                break
            for envelope in batch:
                seq = envelope["seq"]
                if seq not in seen:
                    seen.add(seq)
                    collected.append(envelope)
        return collected

    def online(self, online: bool = True) -> dict[str, Any]:
        """Set this Provider's Hub availability flag."""
        if type(online) is not bool:
            raise ValueError("online must be a bool")
        result = self.hub.request("POST", self._provider_path("online"), {"online": online})
        self.online_state = result.get("online", online)
        self.last_result = result
        return result

    def snapshot(self) -> dict[str, Any]:
        """Read the v4 snapshot projected to this Provider."""
        return self.hub.snapshot(self.id)


def connect(
    base_url: str, token: str, *, timeout: float = DEFAULT_TIMEOUT
) -> Hub:
    """Create a Hub connection from explicit ``base_url`` and Bearer ``token``."""
    return Hub(base_url, token, timeout=timeout)


def discover(
    path: str | os.PathLike[str] | None = None,
    *,
    timeout: float = DEFAULT_TIMEOUT,
    verify: bool = False,
) -> Hub:
    """Create a Hub connection from a hub.json discovery file."""
    return Hub.discover(path, timeout=timeout, verify=verify)
