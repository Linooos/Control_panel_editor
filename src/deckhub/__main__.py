"""CLI entry: python -m deckhub [--state-dir DIR] [--lease-ttl SEC] [--no-bridge]."""
import argparse
import os
import signal
import sys
import time

from .api import Hub
from .constants import LEASE_TTL_DEFAULT, ApiError
from . import __version__


def default_state_dir():
    base = os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local")
    return os.path.join(base, "WinControlBarDeck", "hub")


def main(argv=None):
    ap = argparse.ArgumentParser(prog="python -m deckhub", description="WinControlDeck local widget hub")
    ap.add_argument("--version", action="version", version=__version__)
    ap.add_argument("--state-dir", default=default_state_dir())
    ap.add_argument("--lease-ttl", type=float, default=LEASE_TTL_DEFAULT)
    ap.add_argument("--no-bridge", action="store_true", help="disable TCP control bridge (tests)")
    ap.add_argument("--no-log-file", action="store_true")
    args = ap.parse_args(argv)
    if not (0.5 <= args.lease_ttl <= 300.0):
        ap.error("--lease-ttl must be 0.5..300")
    hub = None
    try:
        hub = Hub(args.state_dir, lease_ttl=args.lease_ttl, no_bridge=args.no_bridge,
                  log_to_file=not args.no_log_file)
        hub.start()
        print("WCB-HUB-READY " + hub.state_dir, flush=True)
        stop = False

        def _sig(_signum, _frame):
            nonlocal stop
            stop = True

        for sig in (signal.SIGINT, signal.SIGTERM):
            try:
                signal.signal(sig, _sig)
            except Exception:
                pass
        while not stop:
            time.sleep(0.2)
    except ApiError as e:
        sys.stderr.write(f"deckhub: {e.code}: {e.message}\n")
        return 2
    except KeyboardInterrupt:
        pass
    finally:
        if hub is not None:
            hub.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
