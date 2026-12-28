"""Full-process host regression: WinExe Hub --background + legacy provider -> TCP bridge frames."""
from __future__ import annotations

import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
EXE = REPO / "src" / "hub-native" / "WinControlBar.Hub" / "bin" / "Release" / "net10.0-windows" / "WinControlBar.Hub.exe"
CATALOG = REPO / "renderer" / "catalog" / "catalog.json"
PROVIDER = REPO / "examples" / "fan_sim" / "provider_v2.py"


def read_line(sock: socket.socket, buf: bytearray, timeout: float):
    deadline = time.monotonic() + timeout
    while True:
        nl = buf.find(b"\n")
        if nl >= 0:
            line = bytes(buf[:nl])
            del buf[:nl + 1]
            return line
        rem = deadline - time.monotonic()
        if rem <= 0:
            return None
        sock.settimeout(rem)
        try:
            chunk = sock.recv(65536)
        except socket.timeout:
            return None
        if not chunk:
            return b""
        buf.extend(chunk)


def main() -> int:
    state = Path(tempfile.mkdtemp(prefix="wcb-hub-fix-cold-"))
    hub = None
    provider = None
    sock = None
    try:
        hub = subprocess.Popen(
            [str(EXE), "--background", "--state-dir", str(state), "--legacy-provider-publish",
             "--catalog-file", str(CATALOG), "--no-hook", "--no-log-file"],
            cwd=str(REPO), stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        deadline = time.monotonic() + 12
        hub_json = state / "hub.json"
        bridge_json = state / "bridge.json"
        while time.monotonic() < deadline and not (hub_json.exists() and bridge_json.exists()):
            if hub.poll() is not None:
                break
            time.sleep(0.05)
        if not hub_json.exists() or not bridge_json.exists():
            print(f"FAIL: discovery missing hub_exited={hub.poll()} hub_json={hub_json.exists()} bridge_json={bridge_json.exists()}")
            return 1
        hub_doc = json.loads(hub_json.read_text(encoding="utf-8"))
        br_doc = json.loads(bridge_json.read_text(encoding="utf-8"))
        print(f"background Hub pid={hub.pid} port={hub_doc['port']} bridgePort={br_doc['port']} catalogVersion={br_doc['catalogVersion']}")

        sock = socket.create_connection(("127.0.0.1", int(br_doc["port"])), timeout=3)
        hello = {
            "proto": 2, "op": "hello", "hubInstanceId": br_doc["hubInstanceId"],
            "token": br_doc["bridgeToken"], "contract": 2,
            "schemaVersion": br_doc["schemaVersion"], "catalogVersion": br_doc["catalogVersion"],
            "catalogHash": br_doc["catalogHash"],
        }
        sock.sendall((json.dumps(hello, separators=(",", ":")) + "\n").encode("utf-8"))
        buf = bytearray()
        first_line = read_line(sock, buf, 3.0)
        if not first_line:
            print("FAIL: no initial bridge snapshot after hello")
            return 1
        first = json.loads(first_line)
        print(f"frame seq={first['seq']} rows={len(first['rows'])} tiles={len(first['tiles'])} at=hello")
        if first["seq"] != 0 or len(first["rows"]) != 0:
            print("FAIL: unexpected initial snapshot")
            return 1

        provider = subprocess.Popen(
            [sys.executable, str(PROVIDER), "--hub-file", str(hub_json), "--duration", "3",
             "--event-log", str(state / "events.jsonl")],
            cwd=str(REPO), stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
            encoding="utf-8", errors="replace")
        frames = []
        start = time.monotonic()
        while time.monotonic() - start < 9:
            line = read_line(sock, buf, 0.25)
            if line is None:
                if provider.poll() is not None and frames and frames[-1]["rows"] == 0:
                    break
                continue
            if line == b"":
                break
            frame = json.loads(line)
            entry = {"seq": frame["seq"], "rows": len(frame["rows"]), "tiles": len(frame["tiles"]),
                     "t_s": round(time.monotonic() - start, 3)}
            frames.append(entry)
            print(f"frame seq={entry['seq']} rows={entry['rows']} tiles={entry['tiles']} t={entry['t_s']}s")
            if entry["rows"] > 0 and entry["tiles"] > 0:
                # This is the frame the Hook mailbox needs while the UI timer is live.
                pass
        ret = provider.wait(timeout=10)
        perr = provider.stderr.read()
        if ret != 0:
            print(f"FAIL: provider exit={ret} stderr={perr[:300]}")
            return 1
        if not frames:
            print("FAIL: bridge received no frames after cold provider publish")
            return 1
        seqs = [f["seq"] for f in frames]
        if seqs != sorted(seqs):
            print(f"FAIL: bridge sequence regressed seqs={seqs}")
            return 1
        if not any(f["rows"] > 0 and f["tiles"] > 0 for f in frames):
            print("FAIL: no non-empty legacy snapshot pushed before retire")
            return 1
        if frames[-1]["rows"] != 0 or frames[-1]["tiles"] != 0:
            print("FAIL: final retire snapshot was not empty")
            return 1
        active = [f for f in frames if f["rows"] > 0]
        retired = frames[-1]
        print(f"PASS: cold hello -> {len(active)} non-empty pushed frame(s) -> empty retire; active_to_retire_gap={retired['t_s'] - active[0]['t_s']}s")
        return 0
    finally:
        if provider is not None and provider.poll() is None:
            provider.kill()
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass
        if hub is not None and hub.poll() is None:
            hub.kill()
            try:
                hub.wait(timeout=5)
            except Exception:
                pass
        shutil.rmtree(state, ignore_errors=True)


if __name__ == "__main__":
    raise SystemExit(main())
