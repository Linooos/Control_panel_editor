#!/usr/bin/env python3
"""Example WinControlDeck Provider: a simulated fan slider (no real hardware).

Run after the Hub is started:
    python examples/fan_sim/provider.py [--hub-file ...] [--log fan.log]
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

from wcb import Hub, HubError, Slider  # noqa: E402

MIN_DUTY = 20
MAX_DUTY = 100
STEP = 5
BASE_RPM = 800
RPM_PER_DUTY = 40
LATENCY_S = 0.08


def quantize(v):
    v = min(MAX_DUTY, max(MIN_DUTY, v))
    return int(MIN_DUTY + round((v - MIN_DUTY) / STEP) * STEP)


class SimulatedFanBackend:
    """State of a fictional fan. All mutation happens under publish_gate."""

    def __init__(self, latency_s=LATENCY_S):
        self.latency_s = latency_s
        self.confirmed_duty = 40
        self.confirmed_rpm = BASE_RPM + RPM_PER_DUTY * 40
        self.preview_active = False
        self.preview_duty = 0
        self.preview_rpm = 0

    def rpm_for(self, duty):
        return BASE_RPM + RPM_PER_DUTY * duty

    def preview(self, value):
        duty = quantize(value)
        self.preview_active = True
        self.preview_duty = duty
        self.preview_rpm = self.rpm_for(duty)
        return duty, self.preview_rpm

    def commit(self, value):
        duty = quantize(value)
        # Simulated hardware latency outside the state lock is handled by caller.
        self.confirmed_duty = duty
        self.confirmed_rpm = self.rpm_for(duty)
        self.preview_active = False
        return duty, self.confirmed_rpm

    def restore_auto(self):
        self.confirmed_duty = 40
        self.confirmed_rpm = self.rpm_for(40)
        self.preview_active = False


class FanProvider:
    def __init__(self, hub, log_path=None, quiet=False, latency_s=LATENCY_S):
        self.hub = hub
        self.backend = SimulatedFanBackend(latency_s)
        self.gate = threading.RLock()
        self.provider = hub.provider("local.fan", title="风扇 (模拟)", order=20)
        self.log_path = log_path
        self.quiet = quiet
        self._log_lock = threading.Lock()
        self._log_file = None
        if log_path:
            os.makedirs(os.path.dirname(os.path.abspath(log_path)), exist_ok=True)
            self._log_file = open(log_path, "a", encoding="utf-8")

    def log(self, event, **kw):
        rec = {"ts": time.time(), "event": event}
        rec.update(kw)
        line = json.dumps(rec, ensure_ascii=False, separators=(",", ":"))
        with self._log_lock:
            if self._log_file:
                try:
                    if self._log_file.tell() > 1024 * 1024:
                        self._log_file.close()
                        try:
                            os.replace(self.log_path, self.log_path + ".1")
                        except OSError:
                            pass
                        self._log_file = open(self.log_path, "a", encoding="utf-8")
                    self._log_file.write(line + "\n")
                    self._log_file.flush()
                except Exception:
                    pass
            if not self.quiet:
                try:
                    sys.stdout.write(line + "\n")
                    sys.stdout.flush()
                except Exception:
                    pass

    def _slider(self, duty, rpm):
        return Slider(
            id="duty", label="风扇", glyph="\ue9ca", min=MIN_DUTY, max=MAX_DUTY,
            step=STEP, value=duty, unit="%", detail=f"{rpm} RPM",
        )

    def publish(self, wait_for_lease=12.0):
        with self.gate:
            duty, rpm = self.backend.confirmed_duty, self.backend.confirmed_rpm
        res = self.provider.publish({"quick.sliders": [self._slider(duty, rpm)]},
                                    wait_for_lease=wait_for_lease)
        self.log("published", provider="local.fan", duty=duty, rpm=rpm,
                 leaseEpoch=res.get("leaseEpoch"), layoutRevision=res.get("layoutRevision"))
        self.provider.on_event(self.on_event)
        return res

    def on_event(self, ev):
        if ev.widget != "duty":
            return
        try:
            if ev.type == "change":
                with self.gate:
                    duty, rpm = self.backend.preview(ev.value)
                    # Preview updates ONLY detail; never overwrite authoritative value.
                    self.provider.patch("duty", detail=f"预览 {rpm} RPM")
                self.log("preview", requested=ev.value, duty=duty, rpm=rpm)
            elif ev.type == "commit":
                requested = quantize(ev.value)
                time.sleep(self.backend.latency_s)
                with self.gate:
                    duty, rpm = self.backend.commit(requested)
                    self.provider.patch("duty", value=duty, detail=f"{rpm} RPM")
                self.log("commit", requested=requested, duty=duty, rpm=rpm)
        except HubError as e:
            self.log("provider_error", code=e.code, status=e.status)
        except Exception as e:
            self.log("provider_exception", message=repr(e))

    def periodic_once(self):
        with self.gate:
            if self.backend.preview_active:
                return None
            duty, rpm = self.backend.confirmed_duty, self.backend.confirmed_rpm
            return self.provider.patch("duty", value=duty, detail=f"{rpm} RPM")

    def shutdown(self, stop_flag):
        with self.gate:
            self.backend.restore_auto()
            duty, rpm = self.backend.confirmed_duty, self.backend.confirmed_rpm
            try:
                if self.provider.lease_epoch is not None:
                    self.provider.patch("duty", value=duty, detail=f"{rpm} RPM")
            except Exception:
                pass
            try:
                if self.provider.lease_epoch is not None:
                    self.provider.retire()
            except Exception:
                pass
        try:
            self.provider.close()
        except Exception:
            pass
        self.log("exit", restored_duty=duty, restored_rpm=rpm, reason=stop_flag)
        if self._log_file:
            try:
                self._log_file.close()
            except Exception:
                pass


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--hub-file", default=None)
    ap.add_argument("--log", default=None)
    ap.add_argument("--quiet", action="store_true")
    ap.add_argument("--duration", type=float, default=None)
    ap.add_argument("--latency-ms", type=float, default=LATENCY_S * 1000.0)
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args(argv)
    if args.self_test:
        b = SimulatedFanBackend()
        assert b.confirmed_rpm == 2400
        d, r = b.preview(63)
        assert d == 65 and r == 3400 and b.confirmed_duty == 40
        d, r = b.commit(65)
        assert d == 65 and r == 3400 and not b.preview_active
        b.restore_auto()
        assert b.confirmed_duty == 40 and b.confirmed_rpm == 2400
        print("fan_sim self-test ok")
        return 0
    hub = Hub.discover(args.hub_file)
    fp = FanProvider(hub, args.log, args.quiet, max(0.0, args.latency_ms / 1000.0))
    stop = threading.Event()
    reason = {"why": "duration"}

    def _sig(signum, frame):
        reason["why"] = "signal"
        stop.set()

    for sig in (signal.SIGINT, signal.SIGTERM):
        try:
            signal.signal(sig, _sig)
        except Exception:
            pass
    try:
        fp.publish()
        deadline = None if args.duration is None else time.monotonic() + args.duration
        next_sample = time.monotonic()
        while not stop.is_set():
            now = time.monotonic()
            if deadline is not None and now >= deadline:
                reason["why"] = "duration"
                break
            if now >= next_sample:
                try:
                    fp.periodic_once()
                except HubError as e:
                    fp.log("periodic_error", code=e.code, status=e.status)
                next_sample = now + 0.5
            stop.wait(0.05)
    except HubError as e:
        reason["why"] = f"hub_error:{e.code}"
        fp.log("fatal", code=e.code, status=e.status, message=e.message)
    except KeyboardInterrupt:
        reason["why"] = "keyboard"
    finally:
        fp.shutdown(reason["why"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
