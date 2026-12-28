"""Host-side WinExe console/CTA verification harness (no VM, no HKCU writes)."""
from __future__ import annotations

import ctypes
import http.client
import json
import os
import shutil
import signal
import subprocess
import sys
import tempfile
import time
from ctypes import wintypes
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
EXE = REPO / "src" / "hub-native" / "WinControlBar.Hub" / "bin" / "Release" / "net10.0-windows" / "WinControlBar.Hub.exe"


class COORD(ctypes.Structure):
    _fields_ = [("X", wintypes.SHORT), ("Y", wintypes.SHORT)]


k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.AllocConsole.restype = wintypes.BOOL
k32.GetConsoleWindow.restype = wintypes.HWND
k32.CreateFileW.restype = wintypes.HANDLE
k32.CreateFileW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.LPVOID, wintypes.DWORD, wintypes.DWORD, wintypes.HANDLE]
k32.ReadConsoleOutputCharacterW.argtypes = [wintypes.HANDLE, wintypes.LPWSTR, wintypes.DWORD, COORD, ctypes.POINTER(wintypes.DWORD)]
k32.ReadConsoleOutputCharacterW.restype = wintypes.BOOL
k32.CloseHandle.argtypes = [wintypes.HANDLE]

def read_console_text() -> str:
    h = k32.CreateFileW("CONOUT$", 0xC0000000, 3, None, 3, 0, None)
    if h == wintypes.HANDLE(-1).value:
        raise OSError(ctypes.get_last_error(), "CONOUT$ open failed")
    try:
        out = []
        for y in range(12):
            buf = ctypes.create_unicode_buffer(160)
            got = wintypes.DWORD(0)
            coord = COORD(0, y)
            if not k32.ReadConsoleOutputCharacterW(h, buf, 160, coord, ctypes.byref(got)):
                break
            out.append(buf.value[: got.value].rstrip())
        return "\n".join(line for line in out if line)
    finally:
        k32.CloseHandle(h)


def main() -> int:
    os.chdir(tempfile.gettempdir())
    if not k32.GetConsoleWindow():
        if not k32.AllocConsole():
            err = ctypes.get_last_error()
            if err != 5:
                raise OSError(err, "AllocConsole failed")
    print(f"harness console hwnd={int(k32.GetConsoleWindow() or 0)}", flush=True)

    # 1) Interactive WinExe run with no redirection: attach parent console and show --version.
    r = subprocess.run([str(EXE), "--version"], cwd=str(REPO), timeout=20)
    print(f"interactive --version exit={r.returncode}", flush=True)
    screen = read_console_text()
    print("console screen excerpt:\n" + "\n".join(screen.splitlines()[:8]), flush=True)
    if "WinControlBar.Hub 1.0.0" not in screen:
        print("FAIL: interactive --version text not observed on parent console", flush=True)
        return 1

    # 2) smoke-release-style redirected foreground run with CTRL_BREAK graceful stop.
    state_dir = Path(tempfile.mkdtemp(prefix="wcb-hub-fix-fg-"))
    proc = None
    try:
        cmd = [str(EXE), "--state-dir", str(state_dir), "--no-hook", "--no-bridge", "--no-log-file"]
        proc = subprocess.Popen(
            cmd, cwd=str(state_dir), stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            text=True, encoding="utf-8", errors="replace", bufsize=1,
            creationflags=getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0),
        )
        ready = None
        deadline = time.monotonic() + 15
        while time.monotonic() < deadline:
            line = proc.stdout.readline()
            if line:
                print("hub line: " + line.strip(), flush=True)
                if line.startswith("WCB-HUB2-READY "):
                    ready = line.strip()
                    break
            elif proc.poll() is not None:
                break
            else:
                time.sleep(0.05)
        print(f"redirected ready line: {ready}", flush=True)
        if not ready:
            print("FAIL: redirected foreground Hub did not print ready line", flush=True)
            return 1
        hub_json = json.loads((state_dir / "hub.json").read_text(encoding="utf-8"))
        port = int(hub_json["port"])
        conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
        conn.request("GET", "/v2/health")
        resp = conn.getresponse()
        body = resp.read()
        conn.close()
        print(f"foreground health HTTP {resp.status} len={len(body)}", flush=True)
        if resp.status != 200:
            print("FAIL: foreground health", flush=True)
            return 1
        proc.send_signal(signal.CTRL_BREAK_EVENT)
        try:
            code = proc.wait(timeout=15)
            graceful = True
        except subprocess.TimeoutExpired:
            code = None
            graceful = False
            proc.kill()
        print(f"CTRL_BREAK graceful={graceful} exit={code} hub_json_remains={(state_dir / 'hub.json').exists()}", flush=True)
        if not graceful or code != 0 or (state_dir / "hub.json").exists():
            print("FAIL: CTRL_BREAK graceful shutdown", flush=True)
            return 1
        return 0
    finally:
        if proc is not None and proc.poll() is None:
            proc.kill()
        shutil.rmtree(state_dir, ignore_errors=True)


if __name__ == "__main__":
    raise SystemExit(main())
