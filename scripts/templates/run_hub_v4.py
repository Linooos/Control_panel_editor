#!/usr/bin/env python3
"""Launch the v4-capable local Hub (deckhub2) from this release package.

This wrapper keeps the release directory relocatable: it adds ``hub/`` to
``sys.path`` and points the Hub at the bundled legacy v2 catalog resource
unless the caller supplies ``--catalog-file`` explicitly.
"""
from __future__ import annotations

import os
import sys

sys.dont_write_bytecode = True

if sys.version_info < (3, 10):
    sys.stderr.write("WinControlDeck v4 Hub requires Python 3.10 or newer.\n")
    raise SystemExit(2)

HERE = os.path.dirname(os.path.abspath(__file__))
HUB_DIR = os.path.join(HERE, "hub")
if HUB_DIR not in sys.path:
    sys.path.insert(0, HUB_DIR)

from deckhub2.__main__ import main  # noqa: E402


def build_argv(args):
    args = list(args)
    has_catalog = any(
        arg == "--catalog-file" or arg.startswith("--catalog-file=")
        for arg in args
    )
    if not has_catalog:
        catalog = os.path.join(HERE, "resources", "renderer", "catalog.json")
        args = ["--catalog-file", catalog] + args
    return args


if __name__ == "__main__":
    raise SystemExit(main(build_argv(sys.argv[1:])))
