"""Trusted App launcher for approved custom controls.

Run with: python -I -B -X utf8 -u launcher.py --sdk <payload> --control <id>
          --revision-dir <installed> --entry provider.py --hub-file <hub.json>
The payload is added explicitly because -I ignores PYTHONPATH/user site.
"""
import argparse
import os
import runpy
import sys


def main() -> int:
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("--sdk", required=True)
    parser.add_argument("--control", required=True)
    parser.add_argument("--revision-dir", required=True)
    parser.add_argument("--entry", required=True)
    parser.add_argument("--hub-file", required=True)
    args = parser.parse_args()
    if args.entry != "provider.py":
        raise SystemExit("unsupported entry")
    sdk = os.path.abspath(args.sdk)
    rev = os.path.abspath(args.revision_dir)
    if not os.path.isdir(sdk) or not os.path.isdir(rev):
        raise SystemExit("missing installed payload")
    sys.path.insert(0, sdk)
    # Do not let imports resolve silently from the Agent-writable cwd ahead of
    # the installed revision directory.
    if rev not in sys.path:
        sys.path.insert(1, rev)
    os.chdir(rev)
    os.environ["WCB_CONTROL_ID"] = args.control
    os.environ["WCB_CONTROL_REVISION_DIR"] = rev
    os.environ["WCB_V2_HUB_FILE"] = os.path.abspath(args.hub_file)
    runpy.run_path(os.path.join(rev, args.entry), run_name="__main__")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
