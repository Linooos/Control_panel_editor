#!/usr/bin/env python3
"""v2 Provider example: one flex-left fan row plus three fixed-style native tiles.

Requires a running `python -m deckhub2` with `renderer/catalog/catalog.json`.
This is the application/provider layer: it only chooses catalog templates and
primitive business data, never layout/style/catalog files.
"""
import argparse
import json
import os
import signal
import sys
import threading
import time

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
sys.path.insert(0, os.path.join(ROOT, "src", "sdk"))

from wcb.v2 import Button, Hub, Icon, Row, Slider, Tile  # noqa: E402


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--hub-file")
    ap.add_argument("--duration", type=float, default=None)
    ap.add_argument("--event-log", default=None)
    args = ap.parse_args(argv)
    hub = Hub.discover(args.hub_file)
    provider = hub.provider("local.fan.v2", title="Fan v2", order=20)
    gate = threading.RLock()
    state = {"duty": 40, "rpm": 2400, "boost": False}
    stop = threading.Event()

    def emit_row():
        duty, rpm = state["duty"], state["rpm"]
        return Row.flex("fan", [
            Icon("lead", "\ue9ca"),
            Slider("duty", "Fan duty", 20, 100, 5, duty, "%", "fill"),
            Button("boost", "\ue945", "Boost"),
            Button("reset", "\ue777", "Reset"),
        ])

    def on_event(ev):
        if args.event_log:
            try:
                with open(args.event_log, "a", encoding="utf-8") as f:
                    f.write(json.dumps({"seq": ev.seq, "provider": ev.provider,
                                        "row": ev.row, "tile": ev.tile, "item": ev.item,
                                        "type": ev.type, "value": ev.value},
                                       ensure_ascii=False, separators=(",", ":")) + "\n")
            except OSError:
                pass
        if ev.row == "fan" and ev.item == "duty":
            if ev.type == "change":
                with gate:
                    duty = min(100, max(20, round(ev.value / 5) * 5))
                    rpm = 800 + 40 * duty
            elif ev.type == "commit":
                with gate:
                    state["duty"] = min(100, max(20, round(ev.value / 5) * 5))
                    state["rpm"] = 800 + 40 * state["duty"]
                    provider.patch("fan", "duty", value=state["duty"])
        elif ev.row == "fan" and ev.item == "boost" and ev.type == "click":
            with gate:
                state["duty"] = 100
                state["rpm"] = 4800
                provider.patch("fan", "duty", value=100)
        elif ev.row == "fan" and ev.item == "reset" and ev.type == "click":
            with gate:
                state["duty"], state["rpm"] = 40, 2400
                provider.patch("fan", "duty", value=40)
        elif ev.row is None and ev.tile in ("fan.quiet", "fan.auto"):
            if ev.type == "click":
                with gate:
                    active = ev.tile == "fan.quiet"
                    provider.patch_tile(ev.tile, active=not active)

    def _sig(_a, _b):
        stop.set()
    for s in (signal.SIGINT, signal.SIGTERM):
        try:
            signal.signal(s, _sig)
        except Exception:
            pass
    provider.on_event(on_event)
    try:
        provider.publish(
            rows=[emit_row()],
            tiles=[
                Tile("fan.boost", "action", "\ue945", "Boost"),
                Tile("fan.quiet", "toggle", "\ue74f", "Quiet", False),
                Tile("fan.auto", "toggle-split", "\ue9ca", "Auto", False),
            ],
        )
        deadline = None if args.duration is None else time.monotonic() + args.duration
        while not stop.is_set():
            if deadline is not None and time.monotonic() >= deadline:
                break
            stop.wait(0.1)
    except Exception as e:
        sys.stderr.write(f"provider_v2 error: {e}\n")
        return 1
    finally:
        try:
            with gate:
                state.update(duty=40, rpm=2400)
                if provider.lease_epoch is not None:
                    provider.patch("fan", "duty", value=40)
                    provider.retire()
        except Exception:
            pass
        provider.close()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
