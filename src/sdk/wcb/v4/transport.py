"""Loopback-only HTTP transport for the v4 Provider SDK (stdlib only)."""
from __future__ import annotations

import http.client
import math
import urllib.parse
from typing import Any

from . import _json, errors

DEFAULT_TIMEOUT = 5.0
MAX_RESPONSE_BYTES = 1024 * 1024
MAX_RESPONSE_DEPTH = 16
USER_AGENT = "wcb-sdk/4.0"


def normalize_loopback_url(base_url: Any) -> str:
    """Validate and normalize an explicit ``http://127.0.0.1:<port>`` Hub URL."""
    if not isinstance(base_url, str) or not base_url:
        raise ValueError("base_url must be a non-empty string")
    try:
        parts = urllib.parse.urlsplit(base_url)
        port = parts.port
    except ValueError as exc:
        raise ValueError(f"invalid base_url: {exc}") from None
    if (
        parts.scheme != "http"
        or parts.hostname != "127.0.0.1"
        or port is None
        or not 1 <= port <= 65535
        or parts.username is not None
        or parts.password is not None
        or parts.path not in ("", "/")
        or parts.query
        or parts.fragment
    ):
        raise ValueError("base_url must be http://127.0.0.1:<port>")
    return f"http://127.0.0.1:{port}"


def validate_token(token: Any) -> str:
    """Require a non-empty printable-ASCII token safe for a Bearer header."""
    if not isinstance(token, str) or not token:
        raise ValueError("token must be a non-empty string")
    if token.strip() != token or any(ord(ch) < 0x21 or ord(ch) > 0x7E for ch in token):
        raise ValueError("token must be printable ASCII without whitespace")
    return token


def validate_timeout(timeout: Any) -> float:
    if (
        isinstance(timeout, bool)
        or not isinstance(timeout, (int, float))
        or not math.isfinite(timeout)
        or timeout <= 0
    ):
        raise ValueError("timeout must be a positive finite number")
    return float(timeout)


def _validate_path(path: Any) -> str:
    if (
        not isinstance(path, str)
        or not path.startswith("/v4/")
        or "://" in path
        or "#" in path
        or any(ord(ch) <= 0x20 or ord(ch) >= 0x7F for ch in path)
    ):
        raise ValueError("path must be a local ASCII /v4/... request path")
    return path


def _retry_after_seconds(headers: dict[str, str]) -> float | None:
    raw = headers.get("retry-after")
    if raw is None:
        return None
    try:
        seconds = float(raw)
    except (TypeError, ValueError):
        return None
    return seconds if math.isfinite(seconds) and seconds >= 0 else None


def _response_error(
    status: int,
    code: str,
    message: str,
    *,
    path: str | None = None,
    extras: dict[str, Any] | None = None,
    payload: Any = None,
    headers: dict[str, str] | None = None,
) -> errors.ProviderError:
    kwargs = {
        "path": path,
        "extras": extras,
        "payload": payload,
        "headers": headers,
    }
    if code in ("stale_revision", "revision_conflict"):
        return errors.RevisionConflictError(status, code, message, **kwargs)
    if code == "event_queue_full":
        return errors.QueueFullError(status, code, message, **kwargs)
    if status == 429:
        return errors.RateLimitError(status, code, message, **kwargs)
    if status == 409:
        return errors.ConflictError(status, code, message, **kwargs)
    return errors.ProviderError(status, code, message, **kwargs)


class Transport:
    """Direct ``http.client`` transport: no proxies, redirects, or pooling."""

    def __init__(self, base_url: str, token: str, *, timeout: float = DEFAULT_TIMEOUT) -> None:
        self.base_url = normalize_loopback_url(base_url)
        self._token = validate_token(token)
        self.timeout = validate_timeout(timeout)
        self.host = "127.0.0.1"
        self.port = urllib.parse.urlsplit(self.base_url).port

    def __repr__(self) -> str:
        return f"Transport(base_url={self.base_url!r}, timeout={self.timeout!r})"

    def request(self, method: str, path: str, body: Any = None) -> dict[str, Any]:
        """Perform one authenticated v4 request and return a parsed JSON object."""
        if not isinstance(method, str) or not method.isascii() or not method.isalpha():
            raise ValueError("method must be an ASCII HTTP method name")
        method = method.upper()
        path = _validate_path(path)
        data: bytes | None = None
        if body is not None:
            if isinstance(body, (bytes, bytearray)):
                data = bytes(body)
            else:
                data = _json.encode_json(body)
        headers = {
            "Accept": "application/json",
            "Authorization": "Bearer " + self._token,
            "Connection": "close",
            "User-Agent": USER_AGENT,
        }
        if data is not None:
            headers["Content-Type"] = "application/json"
            headers["Content-Length"] = str(len(data))

        conn: http.client.HTTPConnection | None = None
        status = 0
        reason = ""
        resp_headers: dict[str, str] = {}
        raw = b""
        try:
            conn = http.client.HTTPConnection(self.host, self.port, timeout=self.timeout)
            conn.request(method, path, body=data, headers=headers)
            resp = conn.getresponse()
            status = int(resp.status)
            reason = str(resp.reason or "")
            resp_headers = {str(k).lower(): str(v) for k, v in resp.getheaders()}
            cl_raw = resp_headers.get("content-length")
            if cl_raw is not None:
                try:
                    cl = int(cl_raw, 10)
                except ValueError:
                    cl = None
                if cl is not None and cl > MAX_RESPONSE_BYTES:
                    raise errors.InvalidResponseError(
                        status,
                        "response_too_large",
                        f"response Content-Length {cl} exceeds {MAX_RESPONSE_BYTES} bytes",
                        extras={"limit": MAX_RESPONSE_BYTES},
                        headers=resp_headers,
                    )
            raw = resp.read(MAX_RESPONSE_BYTES + 1)
        except errors.ProviderError:
            raise
        except TimeoutError:
            raise errors.TransportError(
                "timeout", f"request timed out after {self.timeout:g}s"
            ) from None
        except (OSError, http.client.HTTPException) as exc:
            raise errors.TransportError("network_error", str(exc) or type(exc).__name__) from None
        finally:
            if conn is not None:
                try:
                    conn.close()
                except Exception:
                    pass

        if len(raw) > MAX_RESPONSE_BYTES:
            raise errors.InvalidResponseError(
                status,
                "response_too_large",
                f"response exceeds {MAX_RESPONSE_BYTES} bytes",
                extras={"limit": MAX_RESPONSE_BYTES},
                headers=resp_headers,
            )
        if 300 <= status < 400:
            extras = {}
            if resp_headers.get("location"):
                extras["location"] = resp_headers["location"]
            raise errors.InvalidResponseError(
                status,
                "redirect_blocked",
                f"HTTP redirect {status} was not followed",
                extras=extras,
                headers=resp_headers,
                payload=raw[:1024].decode("utf-8", "replace"),
            )

        parsed: Any = None
        json_error: _json.StrictJSONError | None = None
        if raw:
            try:
                parsed = _json.decode_json(
                    raw,
                    max_bytes=MAX_RESPONSE_BYTES,
                    max_depth=MAX_RESPONSE_DEPTH,
                )
            except _json.StrictJSONError as exc:
                json_error = exc

        if 200 <= status < 300:
            if not raw:
                raise errors.InvalidResponseError(
                    status, "invalid_response", "empty JSON response", headers=resp_headers
                )
            if json_error is not None:
                raise errors.InvalidResponseError(
                    status,
                    "invalid_response",
                    f"invalid strict JSON response: {json_error.message}",
                    extras={"jsonCode": json_error.code, "jsonPath": json_error.path},
                    headers=resp_headers,
                )
            if not isinstance(parsed, dict):
                raise errors.InvalidResponseError(
                    status,
                    "invalid_response",
                    "response JSON must be an object",
                    path="$",
                    headers=resp_headers,
                )
            return parsed

        if isinstance(parsed, dict):
            err_obj = parsed.get("error")
            if isinstance(err_obj, dict):
                code = str(err_obj.get("code") or "http_error")
                message = str(err_obj.get("message") or code)
                err_path = err_obj.get("path")
                path = err_path if isinstance(err_path, str) and err_path else None
                extras = {
                    k: v for k, v in err_obj.items() if k not in ("code", "message", "path")
                }
                retry_sec = _retry_after_seconds(resp_headers)
                if retry_sec is not None and "retryAfterSec" not in extras:
                    extras["retryAfterSec"] = retry_sec
                raise _response_error(
                    status,
                    code,
                    message,
                    path=path,
                    extras=extras,
                    payload=parsed,
                    headers=resp_headers,
                )
            if status == 409 and parsed.get("ok") is False and parsed.get("result") == "stale":
                extras = dict(parsed)
                retry_sec = _retry_after_seconds(resp_headers)
                if retry_sec is not None and "retryAfterSec" not in extras:
                    extras["retryAfterSec"] = retry_sec
                item_id = parsed.get("itemId")
                current = parsed.get("stateRev")
                message = (
                    f"patch rejected as stale for item {item_id!r} "
                    f"(current stateRev {current})"
                )
                raise errors.RevisionConflictError(
                    status,
                    "stale_revision",
                    message,
                    extras=extras,
                    payload=parsed,
                    headers=resp_headers,
                )

        snippet = raw[:300].decode("utf-8", "replace").strip()
        if json_error is not None:
            message = f"HTTP {status} {reason}; response was not valid JSON ({json_error.code})"
        else:
            message = f"HTTP {status} {reason}".strip()
            if snippet:
                message += f": {snippet}"
        extras = {}
        retry_sec = _retry_after_seconds(resp_headers)
        if retry_sec is not None:
            extras["retryAfterSec"] = retry_sec
        if status == 409:
            raise errors.ConflictError(
                status,
                "http_error",
                message,
                extras=extras,
                payload=parsed,
                headers=resp_headers,
            )
        raise _response_error(
            status,
            "http_error",
            message,
            extras=extras,
            payload=parsed,
            headers=resp_headers,
        )
