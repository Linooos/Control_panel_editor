"""CLI entry: python -m deckhub2 [--state-dir DIR] [--catalog-file FILE] [--lease-ttl SEC]."""
from __future__ import annotations

import argparse
import os
import signal
import sys
import time

from . import __version__
from .api import Hub
from .catalog import default_catalog_path
from .constants import LEASE_TTL_DEFAULT, ApiError


def default_state_dir():
    base = os.environ.get("LOCALAPPDATA") or os.path.join(os.path.expanduser("~"), "AppData", "Local")
    return os.path.join(base, "WinControlBarDeck", "v2")


def main(argv=None):
    ap = argparse.ArgumentParser(prog="python -m deckhub2", description="WinControlDeck v2 local hub (proto2 / API v2)")
    ap.add_argument("--version", action="version", version=__version__)
    ap.add_argument("--state-dir", default=default_state_dir(), help="state directory (must be separate from v1)")
    ap.add_argument("--catalog-file", default=None,
                    help="operator-only catalog path; default: ProgramFiles\\WinControlBar\\renderer\\catalog.json")
    ap.add_argument("--lease-ttl", type=float, default=LEASE_TTL_DEFAULT)
    ap.add_argument("--no-bridge", action="store_true", help="disable the proto2 TCP bridge (tests)")
    ap.add_argument("--no-log-file", action="store_true")
    args = ap.parse_args(argv)
    if not (0.5 <= args.lease_ttl <= 300.0):
        ap.error("--lease-ttl must be 0.5..300")
    catalog_file = args.catalog_file if args.catalog_file is not None else default_catalog_path()
    hub = None
    try:
        hub = Hub(args.state_dir, catalog_file=catalog_file, lease_ttl=args.lease_ttl,
                  no_bridge=args.no_bridge, log_to_file=not args.no_log_file)
        hub.start()
        status = "available" if hub.catalog_available else "unavailable"
        print(f"WCB-HUB2-READY {hub.state_dir} port={hub.port} catalog={status}", flush=True)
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
        sys.stderr.write(f"deckhub2: {e.code}: {e.message}\n")
        return 2
    except KeyboardInterrupt:
        pass
    finally:
        if hub is not None:
            hub.stop()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
