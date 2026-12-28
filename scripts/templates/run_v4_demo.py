#!/usr/bin/env python3
"""Run the bundled wcb.v4 demo Provider with the bundled v4-only SDK."""
from __future__ import annotations

import os
import runpy
import sys

sys.dont_write_bytecode = True

HERE = os.path.dirname(os.path.abspath(__file__))
SDK_DIR = os.path.join(HERE, "sdk-v4")
DEMO_PATH = os.path.join(HERE, "examples", "v4_demo", "provider.py")

if SDK_DIR not in sys.path:
    sys.path.insert(0, SDK_DIR)

if __name__ == "__main__":
    runpy.run_path(DEMO_PATH, run_name="__main__")
