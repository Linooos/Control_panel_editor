"""Test-only compact Provider for narrowed catalog A/B (3 items, 1 button)."""
import argparse
import os
import signal
import sys
import threading
import time

ROOT = os.environ.get("WCB_APP_ROOT", r"C:\WCB\app")
sys.path.insert(0, os.path.join(ROOT, "src", "sdk"))
from wcb.v2 import Button, Hub, Icon, Row, Slider, Tile


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--hub-file", required=True)
    ap.add_argument("--duration", type=float, default=60)
    a = ap.parse_args()
    hub = Hub.discover(a.hub_file)
    p = hub.provider("local.compact.v2", title="Compact v2", order=30)
    gate = threading.RLock()
    state = {"duty": 40}
    stop = threading.Event()

    def emit():
        return Row.flex("fan", [
            Icon("lead", "\ue9ca"),
            Slider("duty", "Compact duty", 20, 100, 5, state["duty"], "%", "fill"),
            Button("reset", "\ue777", "Reset"),
        ])

    def on_event(ev):
        if ev.row == "fan" and ev.item == "duty" and ev.type == "commit":
            with gate:
                state["duty"] = min(100, max(20, round(ev.value / 5) * 5))
                p.patch("fan", "duty", value=state["duty"])
        elif ev.row == "fan" and ev.item == "reset" and ev.type == "click":
            with gate:
                state["duty"] = 40
                p.patch("fan", "duty", value=40)

    def _sig(_a, _b):
        stop.set()
    for sig in (signal.SIGINT, signal.SIGTERM):
        try:
            signal.signal(sig, _sig)
        except Exception:
            pass
    p.on_event(on_event)
    try:
        p.publish(rows=[emit()], tiles=[
            Tile("compact.reset", "action", "\ue777", "Reset compact"),
        ])
        end = time.monotonic() + a.duration
        while not stop.is_set() and time.monotonic() < end:
            stop.wait(0.1)
    finally:
        try:
            with gate:
                state["duty"] = 40
                p.patch("fan", "duty", value=40)
                p.retire()
        except Exception:
            pass
        p.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
