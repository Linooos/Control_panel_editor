"""Official MCP Python SDK interoperability probe for the App MCP endpoint.

Usage: python interop_mcp_sdk.py <handoff.json> <readonly|draft>

The handoff file is written by `McpTests --serve` into a private temp work dir
and deleted when the host exits. The bearer token is read from it only to set
the Authorization header; it is never printed or written to the report.
"""

from __future__ import annotations

import asyncio
import importlib.metadata
import json
import sys
from typing import Any

from mcp.client.session import ClientSession
from mcp.client.streamable_http import create_mcp_http_client, streamable_http_client
from mcp.shared.exceptions import MCPError

READ_TOOLS = ["wcb_status", "wcb_catalog_describe", "wcb_snapshot_read"]
DRAFT_TOOLS = [
    "control_group_draft_list",
    "control_group_draft_read",
    "control_group_draft_create",
    "control_group_draft_update",
    "control_group_draft_validate",
    "control_group_draft_request_review",
]
ALL_TOOLS = READ_TOOLS + DRAFT_TOOLS

_results: list[tuple[bool, str, str]] = []
_seen_text: list[str] = []


def check(ok: bool, name: str, detail: str = "") -> None:
    _results.append((bool(ok), name, detail))
    print(("PASS " if ok else "FAIL ") + name + ((" :: " + detail) if detail and not ok else ""))


def sanitize(text: Any, token: str) -> str:
    return str(text).replace(token, "<redacted>")


def attr(obj: Any, *names: str) -> Any:
    for name in names:
        if hasattr(obj, name):
            return getattr(obj, name)
    return None


def tool_schema(tools: list[Any], name: str) -> dict[str, Any]:
    for tool in tools:
        if attr(tool, "name") == name:
            schema = attr(tool, "input_schema", "inputSchema")
            return schema if isinstance(schema, dict) else {}
    return {}


def valid_envelope(title: str = "SDK probe draft") -> dict[str, Any]:
    return {
        "draftSchemaVersion": 1,
        "id": "sdk_fan",
        "title": title,
        "template": "v4.slider_row",
        "items": [
            {
                "id": "duty",
                "slot": "main",
                "kind": "v4.slider",
                "props": {
                    "visible": True,
                    "enabled": True,
                    "busy": False,
                    "min": 0,
                    "max": 100,
                    "step": 5,
                    "value": 40,
                    "unit": "%",
                    "showValue": True,
                    "automationName": "Fan duty",
                },
            }
        ],
    }


async def call(session: ClientSession, tool: str, arguments: dict[str, Any]):
    return await session.call_tool(tool, arguments)


def structured(result: Any) -> dict[str, Any]:
    value = attr(result, "structured_content", "structuredContent")
    return value if isinstance(value, dict) else {}


def is_error(result: Any) -> bool:
    return bool(attr(result, "is_error", "isError"))


def text_of(result: Any) -> str:
    content = attr(result, "content") or []
    parts = []
    for item in content:
        t = attr(item, "text")
        if isinstance(t, str):
            parts.append(t)
    return "|".join(parts)


def error_code(result: Any) -> str:
    return str((structured(result).get("error") or {}).get("code") or "")


def record_result(result: Any) -> None:
    _seen_text.append(json.dumps(structured(result), default=str, ensure_ascii=False))
    _seen_text.append(text_of(result))


async def expect_tool_error(session: ClientSession, tool: str, arguments: dict[str, Any], code: str, label: str) -> None:
    try:
        result = await call(session, tool, arguments)
        record_result(result)
        check(is_error(result) and error_code(result) == code, label,
              f"isError={is_error(result)} code={error_code(result)}")
    except Exception as ex:  # noqa: BLE001
        check(False, label, type(ex).__name__ + ": " + sanitize(ex, _TOKEN))


async def expect_rpc_error(session: ClientSession, tool: str, arguments: dict[str, Any], label: str) -> None:
    try:
        result = await call(session, tool, arguments)
        record_result(result)
        check(False, label, f"expected JSON-RPC error, got isError={is_error(result)}")
    except MCPError as ex:
        err = attr(ex, "error")
        code = getattr(err, "code", None)
        data = getattr(err, "data", None) or {}
        data_code = data.get("code") if isinstance(data, dict) else None
        check(code == -32602, label, f"code={code} data_code={data_code} message={sanitize(ex, _TOKEN)}")
    except Exception as ex:  # noqa: BLE001
        check(False, label, type(ex).__name__ + ": " + sanitize(ex, _TOKEN))


async def run_readonly(session: ClientSession) -> None:
    tools_result = await session.list_tools()
    tools = list(tools_result.tools)
    names = [t.name for t in tools]
    check(names == READ_TOOLS, "readonly tools/list is exactly the 3 wcb_* tools", ",".join(names))
    check(all(attr(t, "input_schema", "inputSchema") is not None for t in tools), "readonly tools carry inputSchema")

    status = await call(session, "wcb_status", {})
    record_result(status)
    status_struct = structured(status)
    check(not is_error(status) and status_struct.get("mcp", {}).get("enabled") is True,
          "readonly wcb_status call succeeds via SDK", json.dumps(status_struct)[:200])
    check(text_of(status) == "wcb_status_ok", "readonly wcb_status content text", text_of(status))
    check("level" in (status_struct.get("mcp") or {}), "readonly wcb_status reports level")

    await expect_rpc_error(session, "control_group_draft_list", {}, "readonly draft list rejected as unknown tool")
    await expect_rpc_error(session, "control_group_draft_create", {"envelope": valid_envelope()},
                           "readonly draft create rejected as unknown tool")
    await expect_rpc_error(session, "custom_control_create", {}, "readonly legacy tool rejected as unknown tool")


async def run_draft(session: ClientSession) -> None:
    tools_result = await session.list_tools()
    tools = list(tools_result.tools)
    names = [t.name for t in tools]
    check(names == ALL_TOOLS, "draft tools/list is 3 read + 6 control_group_draft_* tools in order", ",".join(names))
    check(not any(n.startswith("custom_control_") for n in names), "draft tools/list exposes no legacy custom_control_* tool")
    check(not any(word in n for n in names for word in ("approve", "install", "run", "enable", "start", "stop")),
          "draft tools/list exposes no execution/approval tool names")

    # Every tool schema must remain a closed object at the root.
    for tool in tools:
        schema = attr(tool, "input_schema", "inputSchema") or {}
        check(schema.get("type") == "object" and schema.get("additionalProperties") is False,
              f"schema root closed object: {tool.name}")

    # jsonschema semantic check of the published kind<->props conditionals.
    try:
        from jsonschema import Draft202012Validator
        schema = tool_schema(tools, "control_group_draft_create")
        valid_args = {"envelope": valid_envelope()}
        valid_errors = list(Draft202012Validator(schema).iter_errors(valid_args))
        check(not valid_errors, "jsonschema accepts a valid create(control_group_draft_create) argument",
              "; ".join(e.message for e in valid_errors[:2]))

        mismatched = valid_envelope()
        mismatched["items"] = [{"id": "duty", "slot": "main", "kind": "v4.icon",
                                "props": {"text": "only text, icon needs glyph"}}]
        mismatch_errors = list(Draft202012Validator(schema).iter_errors({"envelope": mismatched}))
        paths = ["/".join(str(p) for p in e.absolute_path) for e in mismatch_errors]
        check(bool(mismatch_errors) and any("props" in p for p in paths),
              "jsonschema rejects kind<->props mismatch (v4.icon with text-only props)",
              "paths=" + ",".join(paths) + " errs=" + "; ".join(e.message for e in mismatch_errors[:2]))

        unknown_field = valid_envelope()
        unknown_field["items"][0]["props"]["xaml"] = "x"
        unknown_errors = list(Draft202012Validator(schema).iter_errors({"envelope": unknown_field}))
        check(bool(unknown_errors), "jsonschema rejects unknown prop field (xaml) inside a closed props object",
              "; ".join(e.message for e in unknown_errors[:2]))

        extra_arg_errors = list(Draft202012Validator(schema).iter_errors(
            {"envelope": valid_envelope(), "unexpected": True}))
        check(bool(extra_arg_errors), "jsonschema rejects an unknown top-level argument")
        _seen_text.append("jsonschema_checks=executed")
    except ImportError:
        print("INFO jsonschema not installed; structural schema checks only")

    list0 = await call(session, "control_group_draft_list", {})
    record_result(list0)
    drafts0 = structured(list0).get("drafts")
    check(not is_error(list0) and isinstance(drafts0, list) and len(drafts0) == 0,
          "draft list starts empty on a fresh draft root", json.dumps(structured(list0))[:200])

    env1 = valid_envelope()
    create = await call(session, "control_group_draft_create", {"envelope": env1})
    record_result(create)
    created = structured(create).get("draft") or {}
    base1 = created.get("baseSha256", "")
    check(not is_error(create) and created.get("envelope", {}).get("id") == "sdk_fan" and
          created.get("status") == "draft" and len(base1) == 64,
          "draft create succeeds and returns draft envelope + sha", json.dumps(structured(create))[:240])
    check(text_of(create) == "control_group_draft_create_ok", "draft create content text token", text_of(create))

    read = await call(session, "control_group_draft_read", {"id": "sdk_fan"})
    record_result(read)
    read_draft = structured(read).get("draft") or {}
    check(not is_error(read) and read_draft.get("envelope") == created.get("envelope") and
          read_draft.get("baseSha256") == base1, "draft read round-trips the created envelope")

    env2 = valid_envelope("SDK probe updated")
    update = await call(session, "control_group_draft_update",
                        {"id": "sdk_fan", "envelope": env2, "baseSha256": base1})
    record_result(update)
    updated = structured(update).get("draft") or {}
    base2 = updated.get("baseSha256", "")
    check(not is_error(update) and base2 and base2 != base1 and
          updated.get("envelope", {}).get("title") == "SDK probe updated" and
          updated.get("status") == "draft" and updated.get("validation") is None,
          "draft update with current baseSha succeeds and returns new hash", json.dumps(structured(update))[:240])

    await expect_tool_error(session, "control_group_draft_update",
                            {"id": "sdk_fan", "envelope": valid_envelope("Stale"), "baseSha256": base1},
                            "base_sha_mismatch", "stale draft update -> isError base_sha_mismatch")

    validate = await call(session, "control_group_draft_validate", {"id": "sdk_fan", "baseSha256": base2})
    record_result(validate)
    validated = structured(validate).get("draft") or {}
    check(not is_error(validate) and (validated.get("validation") or {}).get("ok") is True and
          validated.get("baseSha256") == base2,
          "draft validate succeeds with validation.ok indicative", json.dumps(structured(validate))[:240])

    review = await call(session, "control_group_draft_request_review", {"id": "sdk_fan", "baseSha256": base2})
    record_result(review)
    reviewed = structured(review).get("draft") or {}
    check(not is_error(review) and reviewed.get("status") == "ready_for_review" and
          (reviewed.get("validation") or {}).get("ok") is True,
          "draft request_review reaches ready_for_review", json.dumps(structured(review))[:240])

    list1 = await call(session, "control_group_draft_list", {})
    record_result(list1)
    drafts1 = structured(list1).get("drafts") or []
    summary_ok = (len(drafts1) == 1 and drafts1[0].get("id") == "sdk_fan" and
                  drafts1[0].get("status") == "ready_for_review" and "envelope" not in drafts1[0])
    check(not is_error(list1) and summary_ok, "draft list is a summary without envelope/items",
          json.dumps(structured(list1))[:240])

    await expect_rpc_error(session, "control_group_draft_read", {"id": "../escape"},
                           "draft read traversal id -> JSON-RPC -32602 invalid_argument")
    await expect_rpc_error(session, "control_group_draft_read", {"id": "sdk_fan", "extra": 1},
                           "draft read unexpected argument -> JSON-RPC -32602")
    await expect_rpc_error(session, "control_group_draft_approve", {"id": "sdk_fan"},
                           "non-existent approve tool rejected as unknown tool")
    await expect_rpc_error(session, "custom_control_create", {},
                           "legacy custom_control_create rejected as unknown tool")


_TOKEN = ""


async def amain(handoff_path: str, mode: str) -> int:
    global _TOKEN
    with open(handoff_path, "r", encoding="utf-8") as f:
        handoff = json.load(f)
    endpoint = handoff["endpoint"]
    _TOKEN = handoff["token"]
    if handoff.get("mode") != mode:
        check(False, "host mode matches probe mode", f"{handoff.get('mode')} != {mode}")
        return 1
    print(f"INFO mcp_sdk_version={importlib.metadata.version('mcp')} endpoint_port={handoff.get('port')} mode={mode}")
    http_client = create_mcp_http_client(headers={"Authorization": "Bearer " + _TOKEN})
    try:
        async with http_client:
            async with streamable_http_client(endpoint, http_client=http_client) as streams:
                read_stream, write_stream = streams[0], streams[1]
                async with ClientSession(read_stream, write_stream) as session:
                    init = await session.initialize()
                    server_info = attr(init, "server_info", "serverInfo")
                    check(attr(server_info, "name") == "wincontrolbar-v4", "initialize serverInfo.name is wincontrolbar-v4",
                          str(attr(server_info, "name")))
                    check(attr(init, "protocol_version", "protocolVersion") == "2025-06-18",
                          "initialize negotiated protocol 2025-06-18",
                          str(attr(init, "protocol_version", "protocolVersion")))
                    caps = attr(init, "capabilities")
                    check(attr(caps, "tools") is not None, "initialize advertises tools capability")
                    if mode == "readonly":
                        await run_readonly(session)
                    elif mode == "draft":
                        await run_draft(session)
                    else:
                        check(False, "known mode", mode)
    except Exception as ex:  # noqa: BLE001
        check(False, "transport/session completed without unexpected exception",
              type(ex).__name__ + ": " + sanitize(ex, _TOKEN)[:300])

    blob = "\n".join(_seen_text)
    check(_TOKEN not in blob, "token never appears in tool results collected by the SDK client")
    passed = sum(1 for ok, _, _ in _results if ok)
    total = len(_results)
    print(f"SUMMARY mcp_sdk={importlib.metadata.version('mcp')} mode={mode} checks={total} passed={passed} failed={total - passed}")
    return 0 if passed == total and total > 0 else 1


def main() -> int:
    if len(sys.argv) != 3:
        print("usage: interop_mcp_sdk.py <handoff.json> <readonly|draft>")
        return 2
    return asyncio.run(amain(sys.argv[1], sys.argv[2]))


if __name__ == "__main__":
    raise SystemExit(main())
