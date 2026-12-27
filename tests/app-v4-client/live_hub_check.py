"""Real-Hub smoke check for the C# read-only v4 App client.

Starts deckhub2 Hub with a real v4 runtime, publishes a group through the
``wcb.v4`` Python SDK, queues one toggle pending and one commit pending, then
runs the built C# test binary in ``--live <hub.json>`` mode. The C# client
under test only reads hub.json's readToken.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
import tempfile


ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path[:0] = [
    os.path.join(ROOT, "src"),
    os.path.join(ROOT, "src", "sdk"),
    os.path.join(ROOT, "tests"),
]

from deckhub2 import Hub as HubProcess  # noqa: E402
import v2_fixtures as fx  # noqa: E402
import wcb.v4 as wcb4  # noqa: E402


def command_prefix() -> list[str]:
    if len(sys.argv) > 1:
        return sys.argv[1:]
    test_dir = os.path.join(ROOT, "tests", "app-v4-client", "bin", "Release", "net10.0")
    exe = os.path.join(test_dir, "AppV4ClientTests.exe")
    if os.path.exists(exe):
        return [exe]
    dll = os.path.join(test_dir, "AppV4ClientTests.dll")
    dotnet = os.path.join(ROOT, ".runtime", "dotnet", "dotnet.exe")
    if not os.path.exists(dotnet):
        dotnet = "dotnet"
    return [dotnet, dll]


def main() -> int:
    tmp = tempfile.mkdtemp(prefix="wcb-v4-csharp-live-")
    state_dir = os.path.join(tmp, "state")
    catalog_path, _ = fx.write_catalog(os.path.join(tmp, "catalog"))
    hub = HubProcess(
        state_dir,
        catalog_file=catalog_path,
        lease_ttl=1.0,
        no_bridge=True,
        log_to_file=True,
    )
    try:
        hub.start()
        hub_file = os.path.join(state_dir, "hub.json")
        with open(hub_file, "r", encoding="utf-8") as fh:
            discovery = json.load(fh)

        sdk_hub = wcb4.Hub(discovery["url"], discovery["token"], timeout=4.0)
        provider = sdk_hub.provider("live", title="Live Provider", order=7)
        provider.register()
        provider.publish_group(
            wcb4.group(
                "fan",
                title="Fan",
                template="v4.slider_with_state",
                items=[
                    wcb4.slider_item(
                        "duty", min=0, max=100, step=5, value=40,
                        unit="%", state_rev=3, automationName="Fan duty",
                    ),
                    wcb4.state_button_item("wifi", label="WiFi", checked=False, state_rev=2),
                ],
            )
        )
        provider.hub.request(
            "POST", "/v4/providers/live/events",
            {"schemaVersion": 4, "type": "toggle", "groupId": "fan",
             "itemId": "wifi", "opId": "live:1", "value": True},
        )
        provider.hub.request(
            "POST", "/v4/providers/live/events",
            {"schemaVersion": 4, "type": "commit", "groupId": "fan",
             "itemId": "duty", "gestureId": "g-live", "opId": "live:2", "value": 55},
        )

        proc = subprocess.run(
            command_prefix() + ["--live", hub_file],
            capture_output=True,
            text=True,
            timeout=60,
        )
        sys.stdout.write(proc.stdout)
        if proc.stderr:
            sys.stderr.write(proc.stderr)
        if proc.returncode != 0:
            print("LIVE HUB CHECK FAILED: C# --live exited %d" % proc.returncode)
            return 1

        read_token = discovery["readToken"]
        write_token = discovery["token"]
        if read_token in proc.stdout or write_token in proc.stdout:
            print("LIVE HUB CHECK FAILED: token leaked to stdout")
            return 1

        log_path = os.path.join(state_dir, "hub.log")
        with open(log_path, "r", encoding="utf-8") as fh:
            log_text = fh.read()
        accesses = []
        for line in log_text.splitlines():
            try:
                entry = json.loads(line)
            except ValueError:
                continue
            if entry.get("event") == "http":
                accesses.append((entry.get("method"), entry.get("path"), entry.get("status")))
        if ("GET", "/v4/catalog", 200) not in accesses or ("GET", "/v4/snapshot", 200) not in accesses:
            print("LIVE HUB CHECK FAILED: expected read-only GETs missing from hub.log: %r" % (accesses,))
            return 1
        if read_token in log_text or write_token in log_text:
            print("LIVE HUB CHECK FAILED: raw token found in hub.log")
            return 1
        print("LIVE HUB CHECK PASSED: catalog+snapshot reads via readToken, pending toggle+commit parsed")
        return 0
    finally:
        try:
            hub.stop()
        except Exception:
            pass
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    raise SystemExit(main())
