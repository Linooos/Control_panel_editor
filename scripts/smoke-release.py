#!/usr/bin/env python3
"""Native Hub runtime smoke test for a built WinControlDeck v4 release package.

The test starts the packaged C# Hub (app/WinControlBar.Hub.exe) on a temporary
state directory outside the package, with Hook/bridge/log-file disabled and an
ephemeral loopback port. It uses only Python's standard library HTTP client as
the test harness; the package under test does not need Python at runtime.

Checks:
  * the packaged Hub starts with the App-shared .NET runtime (DOTNET_ROOT cleared)
    and prints the WCB-HUB2-READY line;
  * discovery fields and 64-hex role tokens exist in hub.json (values never printed);
  * GET /v4/catalog returns the compiled v4 catalog (schema 4, 8 primitives, 5 templates);
  * GET /control/v1/status is management-only, reports runtime=csharp and providers [];
  * Provider register succeeds, Provider publish is permanently 403, and a Provider
    token cannot call /control/v1/*;
  * an App-only PUT /control/v1/deployments creates revision 1 (201) and the v4
    snapshot shows the deployed provider online with the closed-shape group/item;
  * Ctrl+Break stops the Hub gracefully, removes its discovery file and the package
    directory remains byte-for-byte unchanged.

No token value is ever printed.
"""
from __future__ import annotations

import argparse
import hashlib
import http.client
import json
import os
import queue
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

sys.dont_write_bytecode = True

REPO_ROOT = Path(__file__).resolve().parent.parent

EXPECTED_HUB_FILES = (
    "WinControlBar.Hub.exe",
    "WinControlBar.Hub.dll",
    "WinControlBar.Hub.Core.dll",
    "WinControlBar.Hub.deps.json",
    "WinControlBar.Hub.runtimeconfig.json",
)

EXPECTED_PRIMITIVES = {
    "v4.button",
    "v4.state_button",
    "v4.split_state_button",
    "v4.icon",
    "v4.text",
    "v4.slider",
    "v4.slider_trailing_button",
    "v4.spacer",
}

EXPECTED_TEMPLATES = {
    "v4.slider_row",
    "v4.slider_with_state",
    "v4.action_tile",
    "v4.split_tile",
    "v4.info_row",
}

HEX64 = re.compile(r"^[0-9a-f]{64}$")
HEX32 = re.compile(r"^[0-9a-f]{32}$")


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def snapshot_package_files(pkg: Path):
    result = {}
    for root, _dirs, files in os.walk(pkg):
        for name in files:
            p = Path(root) / name
            st = p.stat()
            result[p.relative_to(pkg).as_posix()] = (st.st_size, sha256_file(p))
    return result


def enqueue_output(stream, q):
    try:
        for line in iter(stream.readline, ""):
            q.put(line)
    finally:
        try:
            stream.close()
        except Exception:
            pass


def build_env() -> dict:
    env = os.environ.copy()
    for key in list(env.keys()):
        if key.startswith("DOTNET_ROOT") or key in ("PYTHONPATH", "PYTHONHOME"):
            env.pop(key, None)
    env["DOTNET_MULTILEVEL_LOOKUP"] = "0"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    env["PYTHONNOUSERSITE"] = "1"
    return env


def http_request(port: int, method: str, path: str, token: str | None = None, body=None,
                 extra_headers: dict | None = None):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    try:
        headers = {"Accept": "application/json"}
        if token is not None:
            headers["Authorization"] = "Bearer " + token
        payload = None
        if body is not None:
            if isinstance(body, (dict, list)):
                payload = json.dumps(body, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
            elif isinstance(body, str):
                payload = body.encode("utf-8")
            else:
                payload = body
            headers["Content-Type"] = "application/json"
            headers["Content-Length"] = str(len(payload))
        if extra_headers:
            headers.update(extra_headers)
        conn.request(method, path, body=payload, headers=headers)
        resp = conn.getresponse()
        raw = resp.read()
        hdrs = {k.lower(): v for k, v in resp.getheaders()}
        return resp.status, raw, hdrs
    finally:
        conn.close()


def parse_json(raw: bytes) -> dict:
    return json.loads(raw.decode("utf-8"))


def main(argv=None):
    ap = argparse.ArgumentParser(description="Native Hub release runtime smoke test")
    ap.add_argument("--package-dir", default=".runtime/release-v4")
    args = ap.parse_args(argv)

    raw_pkg = Path(args.package_dir)
    pkg = raw_pkg if raw_pkg.is_absolute() else (REPO_ROOT / raw_pkg)
    pkg = pkg.resolve()
    manifest_path = pkg / "RELEASE-MANIFEST.json"
    if not manifest_path.is_file():
        print(f"FAIL: manifest not found: {manifest_path}")
        return 2
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    before = snapshot_package_files(pkg)
    state_dir = Path(tempfile.mkdtemp(prefix="wcb-native-hub-smoke-"))
    env = build_env()
    hub_proc = None
    reader = None
    hub_lines: list[str] = []
    checks = 0
    tokens: dict[str, str] = {}
    app_dir = pkg / "app"
    hub_exe = app_dir / "WinControlBar.Hub.exe"

    def ok(cond, label):
        nonlocal checks
        checks += 1
        if not cond:
            raise AssertionError(label)
        print(f"  [PASS] {label}")

    def assert_no_tokens(value, where: str):
        text = value.decode("utf-8", errors="replace") if isinstance(value, (bytes, bytearray)) else str(value)
        for name, secret in tokens.items():
            if secret and secret in text:
                raise AssertionError(f"{where} leaked {name}")

    def require_status(status: int, expected: int, label: str, raw: bytes = b""):
        ok(status == expected, f"{label} (HTTP {status})")
        if raw:
            assert_no_tokens(raw, label)

    try:
        print(f"=== native Hub release smoke: {pkg} ===")
        print(f"state dir: {state_dir}")

        hub_version = str((manifest.get("hub") or {}).get("version") or "")
        ok(bool(hub_version), "manifest declares native Hub version")
        ok((manifest.get("hub") or {}).get("runtime") == "csharp", "manifest.hub.runtime == csharp")
        ok((manifest.get("hub") or {}).get("deployment") == "app-only", "manifest.hub.deployment == app-only")

        for name in EXPECTED_HUB_FILES:
            p = app_dir / name
            ok(p.is_file() and p.stat().st_size > 0, f"packaged native Hub file present: app/{name}")
        ok((app_dir / "coreclr.dll").is_file() and (app_dir / "hostfxr.dll").is_file(),
           "App self-contained .NET runtime present next to native Hub")
        ok(hub_exe.is_file(), "app/WinControlBar.Hub.exe exists")

        ver = subprocess.run([str(hub_exe), "--version"], cwd=str(app_dir), env=env,
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                             encoding="utf-8", errors="replace", timeout=20)
        ok(ver.returncode == 0, "packaged Hub --version exits 0 without DOTNET_ROOT")
        ok(ver.stdout.strip() == f"WinControlBar.Hub {hub_version}",
           f"packaged Hub --version reports {hub_version}")
        assert_no_tokens(ver.stdout + ver.stderr, "Hub --version output")

        hlp = subprocess.run([str(hub_exe), "--help"], cwd=str(app_dir), env=env,
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                             encoding="utf-8", errors="replace", timeout=20)
        ok(hlp.returncode == 0 and "--state-dir" in hlp.stdout and "--no-hook" in hlp.stdout
           and "--legacy-provider-publish" in hlp.stdout and "--background" in hlp.stdout,
           "packaged Hub --help lists runtime options")

        hub_cmd = [
            str(hub_exe),
            "--state-dir", str(state_dir),
            "--no-hook",
            "--no-bridge",
            "--no-log-file",
            "--port", "0",
            "--catalog-file", str(app_dir / "renderer" / "catalog.json"),
        ]
        creationflags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
        hub_proc = subprocess.Popen(
            hub_cmd, cwd=str(state_dir), env=env,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            text=True, encoding="utf-8", errors="replace", bufsize=1,
            creationflags=creationflags,
        )
        q: "queue.Queue[str]" = queue.Queue()
        reader = threading.Thread(target=enqueue_output, args=(hub_proc.stdout, q), daemon=True)
        reader.start()

        ready_line = None
        deadline = time.monotonic() + 25.0
        while time.monotonic() < deadline:
            remaining = max(0.05, deadline - time.monotonic())
            try:
                line = q.get(timeout=min(0.5, remaining)).rstrip("\r\n")
            except queue.Empty:
                if hub_proc.poll() is not None:
                    break
                continue
            hub_lines.append(line)
            if line.startswith("WCB-HUB2-READY "):
                ready_line = line
                break
        ok(ready_line is not None, "native Hub started and printed WCB-HUB2-READY")
        print(f"  ready line: {ready_line}")

        m_port = re.search(r"\bport=(\d+)\b", ready_line or "")
        ok(m_port is not None, "ready line carries loopback port")
        ready_port = int(m_port.group(1))
        ok(1 <= ready_port <= 65535, "Hub bound a non-zero loopback port")
        ok("catalog=available" in ready_line, "Hub loaded the packaged legacy v2 catalog for compatibility")

        hub_doc_path = state_dir / "hub.json"
        ok(hub_doc_path.is_file(), "Hub wrote hub.json in the temporary state directory")
        hub_doc = json.loads(hub_doc_path.read_text(encoding="utf-8"))
        required_hub_keys = {
            "api", "proto", "hubInstanceId", "url", "port", "token", "readToken", "manageToken",
            "pid", "startedAt", "leaseTtlSec", "schemaVersion", "catalogVersion", "catalogHash",
            "catalogAvailable", "runtime", "runtimeVersion",
        }
        ok(required_hub_keys.issubset(set(hub_doc.keys())),
           "hub.json has all discovery fields including manageToken/runtime/runtimeVersion")
        ok(hub_doc.get("api") == 2 and hub_doc.get("proto") == 2, "hub.json api/proto are 2")
        ok(hub_doc.get("runtime") == "wincontrolbar-hub-native",
           "hub.json runtime is wincontrolbar-hub-native")
        ok(hub_doc.get("runtimeVersion") == hub_version, "hub.json runtimeVersion matches manifest.hub.version")
        ok(hub_doc.get("port") == ready_port and hub_doc.get("url") == f"http://127.0.0.1:{ready_port}",
           "hub.json url/port match the ready line")
        ok(hub_doc.get("pid") == hub_proc.pid, "hub.json pid equals the spawned Hub process")
        ok(bool(HEX32.fullmatch(str(hub_doc.get("hubInstanceId", "")))), "hubInstanceId is 32 lowercase hex")
        for key in ("token", "readToken", "manageToken"):
            tokens[key] = str(hub_doc.get(key, ""))
            ok(bool(HEX64.fullmatch(tokens[key])), f"hub.json {key} is a 64-hex secret (value not printed)")
        ok(len(set(tokens.values())) == 3, "Provider write, read and manage tokens are distinct")
        ok(hub_doc.get("catalogAvailable") is True, "hub.json catalogAvailable is true")
        legacy_meta = manifest["protocols"]["legacyV2"]
        ok(hub_doc.get("catalogVersion") == legacy_meta["catalogVersion"],
           "hub.json catalogVersion matches manifest.protocols.legacyV2.catalogVersion")
        ok(str(hub_doc.get("catalogHash", "")).lower() == str(legacy_meta["catalogSha256"]).lower(),
           "hub.json catalogHash matches packaged app/renderer/catalog.json hash")
        ok(not (state_dir / "bridge.json").exists(), "--no-bridge wrote no bridge.json")
        ok(not (state_dir / "hub.log").exists(), "--no-log-file wrote no hub.log")
        port = ready_port
        provider_token = tokens["token"]
        read_token = tokens["readToken"]
        manage_token = tokens["manageToken"]

        # --- v4 catalog ------------------------------------------------------
        st, raw, hdrs = http_request(port, "GET", "/v4/catalog", read_token)
        require_status(st, 200, "GET /v4/catalog with readToken")
        ok(hdrs.get("content-type", "").lower().startswith("application/json"), "catalog content-type is application/json")
        ok(hdrs.get("cache-control") == "no-store", "catalog Cache-Control is no-store")
        catalog = parse_json(raw)
        ok(set(catalog.keys()) == {"schemaVersion", "catalogVersion", "primitives", "templates"},
           "v4 catalog top-level shape is closed")
        ok(catalog.get("schemaVersion") == 4, "v4 catalog schemaVersion == 4")
        ok(catalog.get("catalogVersion") == manifest["protocols"]["v4"]["catalogVersion"],
           "v4 catalogVersion matches manifest")
        ok(set(catalog.get("primitives", {}).keys()) == EXPECTED_PRIMITIVES,
           "v4 catalog has the 8 expected primitives")
        ok(len(catalog["primitives"]) == manifest["models"]["v4"]["primitives"] == 8,
           "v4 catalog primitive count matches manifest (8)")
        ok(set(catalog.get("templates", {}).keys()) == EXPECTED_TEMPLATES,
           "v4 catalog has the 5 expected templates")
        ok(len(catalog["templates"]) == manifest["models"]["v4"]["templates"] == 5,
           "v4 catalog template count matches manifest (5)")
        ok(manifest["models"]["v4"].get("maxItemsPerGroup") == 5
           and manifest["models"]["v4"].get("maxSlotsPerTemplate") == 5,
           "manifest model limits are maxItemsPerGroup=5 and maxSlotsPerTemplate=5")
        action_slots = catalog["templates"]["v4.action_tile"].get("slots", [])
        ok(any(s.get("slot") == "action" and s.get("required") is True
               and "v4.button" in s.get("primitive", []) for s in action_slots),
           "v4.action_tile requires action slot supporting v4.button")

        # --- initial snapshot ------------------------------------------------
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", read_token)
        require_status(st, 200, "GET /v4/snapshot with readToken")
        snap0 = parse_json(raw)
        ok(set(snap0.keys()) == {"schemaVersion", "seq", "providers", "truncated"},
           "v4 snapshot top-level shape is closed")
        ok(snap0.get("schemaVersion") == 4, "v4 snapshot schemaVersion == 4")
        ok(snap0.get("providers") == [], "initial v4 snapshot has no providers")
        ok(snap0.get("truncated") is False, "initial v4 snapshot truncated is false")
        ok(isinstance(snap0.get("seq"), int) and snap0["seq"] >= 0, "initial v4 snapshot seq is a non-negative integer")
        seq0 = snap0["seq"]

        # --- management status (manageToken only) ----------------------------
        st, raw, _ = http_request(port, "GET", "/control/v1/status", manage_token)
        require_status(st, 200, "GET /control/v1/status with manageToken")
        status0 = parse_json(raw)
        expected_status_keys = {
            "ok", "name", "runtime", "runtimeVersion", "runtimeApiVersion", "hubInstanceId", "pid",
            "startedAt", "uptimeSec", "stateDir", "port", "leaseTtlSec", "legacyProviderPublish",
            "bridge", "hook", "deployments", "providers", "catalog",
        }
        ok(set(status0.keys()) == expected_status_keys, "control status response shape is closed")
        ok(status0.get("ok") is True, "control status ok is true")
        ok(status0.get("name") == "wincontrolbar-hub-native", "control status name is wincontrolbar-hub-native")
        ok(status0.get("runtime") == "csharp", "control status runtime is csharp")
        ok(status0.get("runtimeVersion") == hub_version, "control status runtimeVersion matches manifest")
        ok(status0.get("runtimeApiVersion") == 1, "control status runtimeApiVersion is 1")
        ok(status0.get("pid") == hub_proc.pid and status0.get("port") == ready_port,
           "control status pid/port match the spawned Hub")
        ok(status0.get("providers") == [], "control status providers is [] before registration")
        ok(status0.get("deployments", {}).get("active") == 0, "control status active deployments is 0 initially")
        ok(status0.get("legacyProviderPublish") is False, "legacy provider publish is off by default")
        ok(status0.get("bridge") == {"enabled": False, "port": 0, "hookConnected": False},
           "control status bridge disabled under --no-bridge")
        ok(status0.get("hook") == {"enabled": False, "injected": False, "targetPid": None, "lastError": None},
           "control status hook disabled under --no-hook")
        ok(status0.get("catalog", {}).get("v4Available") is True
           and status0.get("catalog", {}).get("v4Version") == manifest["protocols"]["v4"]["catalogVersion"],
           "control status reports the compiled v4 catalog available")
        ok(status0.get("catalog", {}).get("legacyAvailable") is True,
           "control status reports legacy v2 catalog available from packaged catalog")
        assert_no_tokens(json.dumps(status0), "control status JSON")

        # --- role gates before mutation --------------------------------------
        st, raw, _ = http_request(port, "GET", "/v4/catalog", None)
        ok(st == 401 and parse_json(raw).get("error", {}).get("code") == "unauthorized",
           "GET /v4/catalog without token returns 401 unauthorized")
        st, raw, _ = http_request(port, "GET", "/v4/catalog", manage_token)
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "GET /v4/catalog with manageToken returns 403 token_role_forbidden")
        st, raw, _ = http_request(port, "GET", "/control/v1/status", read_token)
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "GET /control/v1/status with readToken returns 403 token_role_forbidden")
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", None)
        ok(st == 401, "GET /v4/snapshot without token returns 401")
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", manage_token)
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "GET /v4/snapshot with manageToken returns 403 token_role_forbidden")

        # --- Provider register ----------------------------------------------
        st, raw, hdrs = http_request(port, "POST", "/v4/providers/smoke.provider/register", provider_token, {})
        require_status(st, 201, "POST /v4/providers/smoke.provider/register with provider token returns 201")
        ok(hdrs.get("content-type", "").lower().startswith("application/json"), "register content-type is application/json")
        reg = parse_json(raw)
        ok(set(reg.keys()) == {"ok", "provider", "online", "created", "snapshotSeq",
                               "leaseEpoch", "leaseTtlSec", "leaseExpiresAt"},
           "register response shape is closed")
        ok(reg.get("ok") is True and reg.get("provider") == "smoke.provider", "register ok for smoke.provider")
        ok(reg.get("online") is True and reg.get("created") is True, "register reports online and created")
        ok(isinstance(reg.get("leaseEpoch"), int) and reg["leaseEpoch"] == 1, "fresh register grants leaseEpoch 1")
        ok(reg.get("leaseTtlSec") == 6.0, "register uses default leaseTtlSec 6.0")
        ok(isinstance(reg.get("leaseExpiresAt"), (int, float)) and reg["leaseExpiresAt"] > 0,
           "register returns leaseExpiresAt")
        ok("title" not in reg and "order" not in reg, "register response carries no title/order metadata")

        # --- Provider publish is permanently forbidden ----------------------
        forbidden_group = {
            "id": "injected", "title": "Injected", "template": "v4.action_tile",
            "items": [{"id": "go", "slot": "action", "kind": "v4.button", "stateRev": 0,
                       "props": {"label": "Go", "glyph": "\ue713"}}],
        }
        st, raw, _ = http_request(port, "POST", "/v4/providers/smoke.provider/publish",
                                  provider_token, forbidden_group)
        require_status(st, 403, "Provider POST /v4/providers/smoke.provider/publish returns 403")
        ok(parse_json(raw).get("error", {}).get("code") == "provider_publish_forbidden",
           "Provider publish error code is provider_publish_forbidden")
        st, raw, _ = http_request(port, "POST", "/v4/providers/smoke.provider/publish",
                                  provider_token, {})
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "provider_publish_forbidden",
           "Provider publish with empty object is also 403 provider_publish_forbidden")
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", read_token)
        ok(st == 200 and parse_json(raw).get("providers") == [],
           "registered but undeployed Provider is absent from v4 snapshot")
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", provider_token)
        ok(st == 200 and parse_json(raw).get("providers") == [],
           "Provider token read of snapshot also shows no undeployed controls")

        # --- Provider cannot use management API ------------------------------
        st, raw, _ = http_request(port, "GET", "/control/v1/status", provider_token)
        require_status(st, 403, "Provider token GET /control/v1/status returns 403")
        ok(parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "Provider token status error code is token_role_forbidden")

        # --- App-only deployment via manageToken ------------------------------
        deployment_id = "smoke.deploy"
        approved_at = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
        blueprint = {
            "provider": {"id": "smoke.provider", "title": "Smoke Provider", "order": 100},
            "groups": [{
                "id": "smoke",
                "title": "Smoke",
                "template": "v4.action_tile",
                "items": [{
                    "id": "go",
                    "slot": "action",
                    "kind": "v4.button",
                    "stateRev": 0,
                    "props": {"label": "Go", "glyph": "\ue713"},
                }],
            }],
        }
        deploy_body = {
            "deploymentId": deployment_id,
            "revision": 1,
            "baseRevision": 0,
            "approvedAt": approved_at,
            "approvedBy": "release-smoke",
            "blueprint": blueprint,
        }
        st, raw, _ = http_request(port, "PUT", "/control/v1/deployments/other.deploy",
                                  provider_token, dict(deploy_body, deploymentId="other.deploy"))
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "Provider token PUT /control/v1/deployments is 403 token_role_forbidden")
        st, raw, _ = http_request(port, "PUT", "/control/v1/deployments/other.deploy",
                                  read_token, dict(deploy_body, deploymentId="other.deploy"))
        ok(st == 403 and parse_json(raw).get("error", {}).get("code") == "token_role_forbidden",
           "readToken PUT /control/v1/deployments is 403 token_role_forbidden")

        st, raw, hdrs = http_request(port, "PUT", f"/control/v1/deployments/{deployment_id}",
                                     manage_token, deploy_body)
        require_status(st, 201, "manageToken PUT /control/v1/deployments/smoke.deploy rev1 returns 201")
        ok(hdrs.get("content-type", "").lower().startswith("application/json"), "deploy content-type is application/json")
        deploy_doc = parse_json(raw)
        ok(set(deploy_doc.keys()) == {"ok", "deployment"}, "deploy envelope shape is closed")
        ok(deploy_doc.get("ok") is True, "deploy response ok is true")
        record = deploy_doc.get("deployment", {})
        ok(set(record.keys()) == {"deploymentId", "revision", "status", "approvedAt", "approvedBy",
                                  "digest", "activatedAt", "blueprint"},
           "deployment record shape is closed (no rollbackOf on first deploy)")
        ok(record.get("deploymentId") == deployment_id and record.get("revision") == 1
           and record.get("status") == "active", "deployment record is active revision 1")
        ok(record.get("approvedAt") == approved_at and record.get("approvedBy") == "release-smoke",
           "deployment record keeps approval metadata")
        ok(isinstance(record.get("digest"), str) and bool(HEX64.fullmatch(record["digest"])),
           "deployment record carries a 64-hex digest")
        ok(isinstance(record.get("activatedAt"), (int, float)) and record["activatedAt"] > 0,
           "deployment record carries activatedAt")
        ok(record.get("blueprint") == blueprint, "deployment record blueprint equals the approved blueprint")

        # --- snapshot after deployment ---------------------------------------
        st, raw, _ = http_request(port, "GET", "/v4/snapshot", read_token)
        require_status(st, 200, "GET /v4/snapshot after App-only deployment")
        snap = parse_json(raw)
        ok(set(snap.keys()) == {"schemaVersion", "seq", "providers", "truncated"},
           "deployed v4 snapshot top-level shape is closed")
        ok(snap.get("schemaVersion") == 4 and snap.get("truncated") is False,
           "deployed v4 snapshot schema 4 and not truncated")
        ok(isinstance(snap.get("seq"), int) and snap["seq"] > seq0, "deployed snapshot seq advanced")
        ok(isinstance(snap.get("providers"), list) and len(snap["providers"]) == 1,
           "deployed v4 snapshot lists exactly one provider")
        provider = snap["providers"][0]
        ok(set(provider.keys()) == {"id", "title", "order", "online", "groups"},
           "snapshot provider shape is closed")
        ok(provider.get("id") == "smoke.provider" and provider.get("title") == "Smoke Provider"
           and provider.get("order") == 100 and provider.get("online") is True,
           "snapshot provider comes from deployment and is online (registered)")
        ok(isinstance(provider.get("groups"), list) and len(provider["groups"]) == 1,
           "snapshot provider has one group")
        group = provider["groups"][0]
        ok(set(group.keys()) == {"id", "title", "template", "items"}, "snapshot group shape is closed")
        ok(group.get("id") == "smoke" and group.get("title") == "Smoke"
           and group.get("template") == "v4.action_tile", "snapshot group uses v4.action_tile")
        ok(isinstance(group.get("items"), list) and len(group["items"]) == 1,
           "snapshot group has one item")
        item = group["items"][0]
        ok(set(item.keys()) == {"id", "slot", "kind", "stateRev", "props"}, "snapshot item shape is closed (no pending/ackOpId)")
        ok(item.get("id") == "go" and item.get("slot") == "action" and item.get("kind") == "v4.button"
           and item.get("stateRev") == 0, "snapshot item is deployed v4.button in action slot")
        ok(item.get("props") == {"label": "Go", "glyph": "\ue713"},
           "snapshot item props equal the approved blueprint props")
        assert_no_tokens(json.dumps(snap), "deployed snapshot JSON")

        st, raw, _ = http_request(port, "GET", "/v4/snapshot?provider=smoke.provider", provider_token)
        ok(st == 200 and len(parse_json(raw).get("providers", [])) == 1,
           "Provider token can read the deployed provider through filtered snapshot")

        # --- deployment listing and status after deployment -------------------
        st, raw, _ = http_request(port, "GET", "/control/v1/deployments", manage_token)
        require_status(st, 200, "GET /control/v1/deployments with manageToken")
        deployments_doc = parse_json(raw)
        ok(set(deployments_doc.keys()) == {"deployments"}, "deployments list envelope is closed")
        active_list = deployments_doc.get("deployments", [])
        ok(isinstance(active_list, list) and len(active_list) == 1
           and active_list[0].get("deploymentId") == deployment_id
           and active_list[0].get("status") == "active"
           and active_list[0].get("revision") == 1,
           "deployments list has one active smoke.deploy revision 1")

        st, raw, _ = http_request(port, "GET", "/control/v1/status", manage_token)
        require_status(st, 200, "GET /control/v1/status after deployment")
        status1 = parse_json(raw)
        ok(status1.get("deployments") == {"active": 1, "retired": 0, "revisionsRetained": 1},
           "control status reports one active deployment/revision")
        status_providers = status1.get("providers", [])
        ok(isinstance(status_providers, list) and len(status_providers) == 1,
           "control status lists one provider after deployment")
        if status_providers:
            sp = status_providers[0]
            ok(set(sp.keys()) == {"id", "online", "registered", "leaseEpoch", "leaseExpiresAt"},
               "control status provider shape is closed")
            ok(sp.get("id") == "smoke.provider" and sp.get("online") is True
               and sp.get("registered") is True and sp.get("leaseEpoch") == 1
               and isinstance(sp.get("leaseExpiresAt"), (int, float)) and sp["leaseExpiresAt"] > 0,
               "control status provider smoke.provider is registered online with lease")
        assert_no_tokens(json.dumps(status1), "control status JSON after deployment")

        # --- graceful shutdown via Ctrl+Break ---------------------------------
        graceful = False
        exit_code = None
        if hub_proc.poll() is None:
            try:
                hub_proc.send_signal(signal.CTRL_BREAK_EVENT)
            except Exception as exc:
                print(f"  note: could not send CTRL_BREAK_EVENT: {type(exc).__name__}")
            try:
                exit_code = hub_proc.wait(timeout=15)
                graceful = True
            except subprocess.TimeoutExpired:
                pass
        else:
            exit_code = hub_proc.returncode
        ok(graceful, "Hub handled CTRL_BREAK_EVENT and exited")
        ok(exit_code == 0, f"Hub graceful exit code is 0 (actual {exit_code})")
        ok(not (state_dir / "hub.json").exists(), "Hub removed its own hub.json discovery on graceful shutdown")

        if reader is not None:
            reader.join(timeout=2)
        while True:
            try:
                hub_lines.append(q.get_nowait().rstrip("\r\n"))
            except queue.Empty:
                break
        hub_output = "\n".join(hub_lines)
        ok(all(secret not in hub_output for secret in tokens.values() if secret),
           "Hub stdout/stderr output contains none of the token values")
        assert_no_tokens(hub_output, "Hub output")

        print(f"  package files before/after: {len(before)}")
        return 0
    except Exception as exc:
        if isinstance(exc, AssertionError):
            print(f"FAIL: assertion failed: {exc}")
        else:
            print(f"FAIL: {type(exc).__name__}: {exc}")
        if hub_proc is not None and hub_proc.poll() is None:
            try:
                hub_proc.kill()
            except Exception:
                pass
        if hub_lines:
            tail = "\n".join(hub_lines[-12:])
            for secret in tokens.values():
                if secret:
                    tail = tail.replace(secret, "[redacted]")
            print("  hub output tail (sanitized):\n" + tail)
        return 1
    finally:
        if hub_proc is not None and hub_proc.poll() is None:
            try:
                hub_proc.send_signal(signal.CTRL_BREAK_EVENT)
            except Exception:
                try:
                    hub_proc.terminate()
                except Exception:
                    pass
            try:
                hub_proc.wait(timeout=5)
            except Exception:
                try:
                    hub_proc.kill()
                    hub_proc.wait(timeout=5)
                except Exception:
                    pass
        if reader is not None:
            try:
                reader.join(timeout=1)
            except Exception:
                pass
        shutil.rmtree(state_dir, ignore_errors=True)
        after = snapshot_package_files(pkg)
        if after != before:
            added = sorted(set(after) - set(before))
            removed = sorted(set(before) - set(after))
            changed = sorted(k for k in set(before) & set(after) if before[k] != after[k])
            print(f"FAIL: package directory changed during smoke: added={added[:5]} removed={removed[:5]} changed={changed[:5]}")
            sys.stdout.flush()
            sys.stderr.flush()
            os._exit(1)


if __name__ == "__main__":
    raise SystemExit(main())
